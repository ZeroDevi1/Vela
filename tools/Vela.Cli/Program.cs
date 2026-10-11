using System.Text;
using Vela.Core;
using Vela.Data;
using Vela.Network;

// 不含界面的联调工具：登录真实服务器并拉取首页数据，用于验证 Core / Network / Data 三层。
// 任何输出都不包含 token 与带鉴权参数的 URL。

Console.OutputEncoding = Encoding.UTF8;
var arguments = args.ToList();
var dataDirectory = TakeOption(arguments, "--data-dir") ?? VelaPaths.Root;
var legacyDirectory = TakeOption(arguments, "--legacy");
var serverFilter = TakeOption(arguments, "--server");
if (!Path.IsPathFullyQualified(dataDirectory)) dataDirectory = Path.GetFullPath(dataDirectory);

// 设备 id 与服务器列表按需初始化：probe 等匿名命令不读写数据目录。
var credentialDirectory = Path.Combine(dataDirectory, "credentials");
var lazyIdentity = new Lazy<ClientIdentity>(() => DeviceIdentity.Current(new ProtectedDataStore(credentialDirectory, "app.vela.device")));
var lazyStore = new Lazy<ServerStore>(() =>
{
    var created = new ServerStore(lazyIdentity.Value, new ProtectedDataStore(credentialDirectory), dataDirectory);
    if (created.PersistenceError is { } loadError) Console.Error.WriteLine($"服务器列表读取失败：{loadError}");
    return created;
});

try
{
    switch (arguments.FirstOrDefault())
    {
        case "servers":
            ListServers();
            return 0;
        case "probe" when arguments.Count == 2:
            await ProbeAsync(arguments[1]);
            return 0;
        case "migrate" when legacyDirectory is not null:
            Migrate(legacyDirectory);
            return 0;
        case "login" when arguments.Count == 3:
            await LoginAsync(arguments[1], arguments[2]);
            return 0;
        case "search" when arguments.Count == 2:
            await SearchAsync(arguments[1]);
            return 0;
        case "home":
            return await HomeAsync();
        default:
            Console.Error.WriteLine("""
                用法：
                  vela-cli servers                          列出已保存的服务器
                  vela-cli probe <地址>                     探测地址并识别服务器类型（不登录）
                  vela-cli login <地址> <用户名>            登录并保存（密码从标准输入读取，不回显）
                  vela-cli home [--server <服务器 id>]      拉取首页数据（媒体库、继续观看、接下来、最近添加）
                  vela-cli search <关键词>                  聚合搜索所有非私密服务器，按相关度分类列出
                  vela-cli migrate --legacy <旧数据目录>    从重做前的账号库迁移（只读取旧文件）
                通用选项：
                  --data-dir <目录>                         数据目录，默认 %LOCALAPPDATA%\Vela
                """);
            return 2;
    }
}
catch (ApiException error)
{
    Console.Error.WriteLine($"失败：{error.Message}");
    return 1;
}

static string? TakeOption(List<string> arguments, string name)
{
    var index = arguments.IndexOf(name);
    if (index < 0 || index + 1 >= arguments.Count) return null;
    var value = arguments[index + 1];
    arguments.RemoveRange(index, 2);
    return value;
}

void ListServers()
{
    var store = lazyStore.Value;
    if (store.Servers.Count == 0) Console.WriteLine("没有已保存的服务器");
    foreach (var server in store.Servers)
    {
        var active = server.Id == store.ActiveServer?.Id ? "*" : " ";
        Console.WriteLine($"{active} {server.DisplayName}（{server.Kind.DisplayName()}，{server.Username}）{(server.IsPrivate ? " [私密]" : "")}");
        Console.WriteLine($"    id：{server.Id}");
        foreach (var line in server.Lines)
        {
            var current = line.Id == server.ActiveLineId ? "当前" : "    ";
            Console.WriteLine($"    {current} {LineRouting.DisplayName(line)}：{line.Url}");
        }
    }
}

async Task ProbeAsync(string address)
{
    var result = await MediaServerProbe.ProbeAsync(address);
    Console.WriteLine($"{result.Kind.DisplayName()} {result.Info.Version}：{result.Info.ServerName}");
    Console.WriteLine($"  地址：{result.BaseUrl}");
    Console.WriteLine($"  实例 id：{result.Info.Id}");
    var line = await MediaServerProbe.ProbeLineAsync(result.BaseUrl, result.Info.Id!);
    Console.WriteLine(line is LineProbeResult.Reachable reachable ? $"  线路延迟：{reachable.Latency.TotalMilliseconds:F0} ms" : $"  线路探测：{line}");
}

async Task SearchAsync(string term)
{
    var store = lazyStore.Value;
    var sources = new List<FederatedSearchSource>();
    foreach (var server in store.Servers.Where(server => !server.IsPrivate))
    {
        try
        {
            sources.Add(new FederatedSearchSource(server.Id, server.DisplayName, store.Client(server)));
        }
        catch (ApiException)
        {
            Console.WriteLine($"跳过 {server.DisplayName}：需要重新登录");
        }
    }
    var sections = await new FederatedSearchService().SearchAsync(term, sources);
    foreach (var section in sections.Where(section => section.Error is not null)) Console.WriteLine($"{section.SourceName}：{section.Error}");
    var ranked = SearchResults.Ranked(sections, term);
    foreach (var kind in Enum.GetValues<SearchKind>())
    {
        var items = ranked.Where(item => kind.Matches(item)).ToList();
        if (items.Count == 0) continue;
        Console.WriteLine($"{kind.Title()}（{items.Count}）");
        foreach (var item in items.Take(5)) Console.WriteLine($"  {MediaPresentation.SeriesOrName(item)}  {SearchResults.Subtitle(item, sections)}");
    }
    Console.WriteLine($"联想：{string.Join("、", SearchResults.Completions(ranked, term))}");
}

void Migrate(string legacy)
{
    var store = lazyStore.Value;
    var result = LegacyAccountMigration.RunIfNeeded(store, Path.GetFullPath(legacy));
    if (result is null)
    {
        Console.WriteLine("未执行迁移：数据目录已有服务器列表，或旧账号库不存在");
        return;
    }
    Console.WriteLine($"已迁入 {result.Migrated} 个账号");
    foreach (var failure in result.Failures) Console.WriteLine($"未迁入：{failure}");
    if (store.PersistenceError is { } error) Console.Error.WriteLine($"保存失败：{error}");
}

async Task LoginAsync(string address, string username)
{
    var store = lazyStore.Value;
    Console.Error.Write("密码：");
    var password = ReadPassword();
    var output = await new ServerLoginService(lazyIdentity.Value).LoginAsync(address, username, password);
    store.Upsert(output.Server, output.AccessToken);
    if (store.PersistenceError is { } error) Console.Error.WriteLine($"保存失败：{error}");
    Console.WriteLine($"已登录 {output.Server.DisplayName}（{output.Server.Kind.DisplayName()}），线路 {output.Server.BaseUrl}");
}

// 交互终端下不回显；输入被重定向（管道、脚本）时按整行读取。
static string ReadPassword()
{
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var builder = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (builder.Length > 0) builder.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
        {
            builder.Append(key.KeyChar);
        }
    }
    Console.Error.WriteLine();
    return builder.ToString();
}

async Task<int> HomeAsync()
{
    var store = lazyStore.Value;
    var server = serverFilter is null ? store.ActiveServer : store.Servers.FirstOrDefault(candidate => candidate.Id == serverFilter);
    if (server is null)
    {
        Console.Error.WriteLine("没有可用的服务器，请先 login 或 migrate");
        return 1;
    }
    Console.WriteLine($"服务器：{server.DisplayName}（{server.Kind.DisplayName()}）");

    // 先探测各线路并核对实例 id，选出当前网络下应使用的线路。
    var probes = await Task.WhenAll(server.Lines.Select(line => MediaServerProbe.ProbeLineAsync(line.Url, server.ServerInstanceId)));
    var reachable = new HashSet<string>();
    for (var index = 0; index < server.Lines.Count; index++)
    {
        var line = server.Lines[index];
        var status = probes[index] switch
        {
            LineProbeResult.Reachable result => $"可达，{result.Latency.TotalMilliseconds:F0} ms",
            LineProbeResult.Mismatch => "可达，但不是同一台服务器",
            _ => "不可达"
        };
        if (probes[index] is LineProbeResult.Reachable) reachable.Add(line.Id);
        Console.WriteLine($"  线路 {LineRouting.DisplayName(line)}（{line.Url.Host}）：{status}");
    }
    switch (LineRouting.Decide(server.Lines, reachable, NetworkAccess.LanCapable, server.ActiveLineId, new LineCooldown()))
    {
        case LineDecision.Unreachable:
            Console.Error.WriteLine("所有线路都不可达");
            return 1;
        case LineDecision.SwitchTo decision:
            Console.WriteLine($"  切换到线路 {LineRouting.DisplayName(decision.Line)}");
            store.SetActiveLine(server.Id, decision.Line.Id);
            server = store.Servers.First(candidate => candidate.Id == server.Id);
            break;
    }

    var client = store.Client(server);
    var views = await client.UserViewsAsync();
    Console.WriteLine($"媒体库（{views.Count}）：");
    foreach (var view in views) Console.WriteLine($"  {view.Name}  [{view.CollectionType ?? "mixed"}]  {view.ChildCount?.ToString() ?? "?"} 项");

    var resume = await client.ResumeAsync(limit: 5);
    Console.WriteLine($"继续观看（共 {resume.Total}）：");
    foreach (var item in resume.Items) Console.WriteLine($"  {Describe(item)}  已看 {item.PlayedFraction:P0}");

    var nextUp = await client.NextUpAsync(limit: 5);
    Console.WriteLine($"接下来（共 {nextUp.Total}）：");
    foreach (var item in nextUp.Items) Console.WriteLine($"  {Describe(item)}");

    foreach (var view in views.Where(view => view.CollectionType is "movies" or "tvshows").Take(2))
    {
        var latest = await client.LatestItemsAsync(view.Id, limit: 5);
        Console.WriteLine($"最近添加 · {view.Name}：");
        foreach (var item in latest)
        {
            var poster = client.ImageUrl(item, MediaImageKind.Primary, 300) is null ? "无海报" : "有海报";
            Console.WriteLine($"  {Describe(item)}  {item.ProductionYear?.ToString() ?? "----"}  {poster}  版本 {item.VersionCount}");
        }
    }
    return 0;
}

static string Describe(MediaItem item) =>
    item.Kind == MediaItemKind.Episode ? $"{item.SeriesName} {item.EpisodeLabel} {item.Name}" : item.Name;
