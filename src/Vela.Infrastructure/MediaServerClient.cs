using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>单一服务器、设备与令牌绑定的客户端；切账号必须创建新实例，所有请求支持取消。</summary>
public sealed partial class MediaServerClient : IDisposable
{
    /// <summary>本实例独占的连接池；禁止自动重定向，防止认证头被带往其他服务器。</summary>
    private readonly HttpClient _http;
    /// <summary>当前连接的内存令牌；匿名客户端为 null，不写日志或磁盘。</summary>
    private readonly string? _token;
    /// <summary>规范化 API 根地址，尾部包含斜杠。</summary>
    public Uri BaseUri { get; }
    /// <summary>用于认证 scheme 的协议族，在实例生命周期内固定。</summary>
    public ServerKind Kind { get; }
    /// <summary>取流查询凭据遵循服务协议；Jellyfin 不依赖 legacy authorization。</summary>
    private string TokenQueryParameter => Kind == ServerKind.Emby ? "api_key" : "ApiKey";
    /// <summary>稳定设备身份，登录前后必须一致。</summary>
    public string DeviceId { get; }
    private long _readConnectionFailures;
    /// <summary>JSON GET 因连接/网关失败或内部超时中断的次数；不含调用方取消、认证错误和写请求，不暴露请求地址。</summary>
    public long ReadConnectionFailures => Interlocked.Read(ref _readConnectionFailures);

    /// <summary>建立固定身份连接；不连接网络，不保存令牌，非法地址或头值立即拒绝。</summary>
    /// <param name="address">HTTP(S) 根地址，支持端口、IPv6 和反代子路径，不含查询、片段或 userinfo。</param>
    /// <param name="kind">明确选择的 Jellyfin 或 Emby 协议。</param>
    /// <param name="deviceId">本地生成并持久化的非空设备 ID。</param>
    /// <param name="token">登录前为 null；登录后只在内存中持有的访问令牌。</param>
    /// <param name="handler">可选传输实现，供契约测试；调用后由本实例负责释放。</param>
    public MediaServerClient(string address, ServerKind kind, string deviceId, string? token = null,
        HttpMessageHandler? handler = null)
    {
        BaseUri = NormalizeAddress(address);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        Kind = kind;
        DeviceId = ValidateHeaderValue(deviceId);
        var scheme = kind == ServerKind.Emby ? "Emby" : "MediaBrowser";
        var header = $"{scheme} Client=\"Vela for Windows\", Device=\"Windows\", DeviceId=\"{DeviceId}\", Version=\"0.1.0\"";
        _token = token is null ? null : ValidateHeaderValue(token);
        if (_token is not null) header += $", Token=\"{_token}\"";
        // 默认传输只接受有效 TLS 证书，不跟随重定向，不读取系统浏览器 Cookie。
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = BaseUri, Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Add("Authorization", header);
        _http.DefaultRequestHeaders.Add("X-Emby-Authorization", header);
    }

    /// <summary>校验并规范化用户输入；不猜测协议，不丢弃反代路径；非法输入抛 ArgumentException。</summary>
    /// <param name="address">用户输入的服务器 API 根地址，允许两侧空白。</param>
    /// <returns>可安全追加相对 API 路径的绝对 URI。</returns>
    public static Uri NormalizeAddress(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("请输入完整的 http:// 或 https:// 服务器地址，不能包含账号、查询参数或片段。", nameof(address));
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    /// <summary>读取公开实例身份并核对产品类型；不兼容、缺少实例 ID 或网络失败时抛异常。</summary>
    /// <param name="cancellationToken">连接页离开或用户取消时停止请求。</param>
    /// <returns>已核验的实例标识、名称及版本；不代表认证成功。</returns>
    public async Task<ServerIdentity> GetIdentityAsync(CancellationToken cancellationToken)
    {
        using var json = await SendAsync(HttpMethod.Get, "System/Info/Public", null, cancellationToken);
        var root = json.RootElement;
        var product = Text(root, "ProductName");
        // 部分 Emby 版本不返回 ProductName；有明确标识时必须匹配，不能静默改认证协议。
        if (product.Length != 0 && !product.Contains(Kind.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("服务器产品类型与选择不一致，请检查地址和服务器类型。");
        return new ServerIdentity(Required(root, "Id"), Text(root, "ServerName"), Text(root, "Version"));
    }

    /// <summary>用用户名密码认证；仅返回已通过实例与用户校验的会话，不写磁盘，不保存密码。</summary>
    /// <param name="identity">本客户端刚获取的公开实例信息。</param>
    /// <param name="username">非空用户名，按原样发送。</param>
    /// <param name="password">用户输入密码，允许空密码账号，不写日志或文件。</param>
    /// <param name="note">本地账号备注，允许空字符串。</param>
    /// <param name="isPrivate">是否排除于聚合。</param>
    /// <param name="cancellationToken">用户取消登录时中断请求。</param>
    /// <returns>独立本地账号与访问令牌；认证失败抛异常，不产生假账号。</returns>
    public async Task<(ServerAccount Account, string Token)> LoginAsync(ServerIdentity identity, string username,
        string password, string note, bool isPrivate, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        using var json = await SendAsync(HttpMethod.Post, "Users/AuthenticateByName",
            new { Username = username, Pw = password }, cancellationToken);
        return ReadLoginResult(identity, json.RootElement, note, isPrivate);
    }

    /// <summary>密码与配对登录共享的身份校验；只有真实实例、用户和访问令牌完整时才生成本地账号。</summary>
    private (ServerAccount Account, string Token) ReadLoginResult(ServerIdentity identity, JsonElement root, string note, bool isPrivate)
    {
        var returnedId = Text(root, "ServerId");
        if (returnedId.Length != 0 && returnedId != identity.Id)
            throw new InvalidDataException("认证结果属于另一个服务器实例，未保存账号。");
        var user = root.GetProperty("User");
        var account = new ServerAccount(Guid.NewGuid(), BaseUri, Kind, identity.Id, identity.Name,
            Required(user, "Id"), Required(user, "Name"), DeviceId, note, isPrivate);
        return (account, ValidateHeaderValue(Required(root, "AccessToken")));
    }

    /// <summary>重连时核验服务器实例与用户；令牌失效或错服直接失败，调用方显示重新登录。</summary>
    /// <param name="account">与本客户端绑定的已存账号。</param>
    /// <param name="cancellationToken">取消账号切换或启动恢复。</param>
    /// <returns>身份和用户均通过时完成；不会修改保存的数据。</returns>
    public async Task ValidateSessionAsync(ServerAccount account, CancellationToken cancellationToken)
    {
        if (account.BaseUri != BaseUri || account.Kind != Kind || account.DeviceId != DeviceId)
            throw new InvalidOperationException("客户端与账号身份不匹配。");
        var identity = await GetIdentityAsync(cancellationToken);
        if (identity.Id != account.ServerId) throw new InvalidDataException("地址对应的服务器实例已改变，请重新添加服务器。");
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(account.UserId)}", null, cancellationToken);
        if (Required(json.RootElement, "Id") != account.UserId) throw new InvalidDataException("返回用户与保存账号不匹配。");
    }

    /// <summary>读取当前用户可见媒体库；失败不转换为空列表。</summary>
    /// <param name="userId">当前绑定账号的服务端用户 ID。</param>
    /// <param name="cancellationToken">页面离开时取消。</param>
    /// <returns>按服务端 OrderedViews 排序并排除 MyMediaExcludes 的媒体库；总数为过滤后数量。</returns>
    public async Task<MediaPage> GetLibrariesAsync(string userId, CancellationToken cancellationToken)
    {
        var configuration = await ReadLibraryConfigurationAsync(userId, cancellationToken);
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Views", null, cancellationToken);
        var hidden = LibraryIds(configuration, "MyMediaExcludes").ToHashSet(StringComparer.Ordinal);
        var items = OrderLibraries(ReadPage(json.RootElement).Items.Where(item => !hidden.Contains(item.Id)), configuration);
        return new MediaPage(items, items.Length);
    }

    /// <summary>分页浏览直接子项，搜索时递归当前范围；所有查询值逐项编码。</summary>
    /// <param name="userId">绑定用户 ID。</param>
    /// <param name="parentId">媒体库、季或文件夹 ID；全库搜索为 null。</param>
    /// <param name="search">搜索词，空白表示普通非递归浏览。</param>
    /// <param name="startIndex">零起点服务端偏移，必须非负。</param>
    /// <param name="cancellationToken">取消当前页面请求。</param>
    /// <param name="favorites">仅查询当前账号的收藏，递归所选范围；默认 false。</param>
    /// <returns>最多 60 条及服务端总数；失败抛异常。</returns>
    public async Task<MediaPage> GetItemsAsync(string userId, string? parentId, string? search, int startIndex,
        CancellationToken cancellationToken, bool favorites = false)
    {
        return await GetItemsAsync(userId, new MediaQuery
        {
            ParentId = parentId, Search = search, Start = startIndex, Favorites = favorites
        }, cancellationToken);
    }

    /// <summary>按固定用户身份获取详情与进度，不使用全局当前用户。</summary>
    /// <param name="userId">绑定用户 ID。</param>
    /// <param name="itemId">当前用户所选条目 ID。</param>
    /// <param name="cancellationToken">页面取消信号。</param>
    /// <returns>包含简介与用户状态的条目；404 等错误抛异常。</returns>
    public async Task<MediaItem> GetItemAsync(string userId, string itemId, CancellationToken cancellationToken)
    {
        // Trickplay 是 Jellyfin 详情字段；不向 Emby 提交未声明的协议字段。
        var fields = Kind == ServerKind.Jellyfin ? MetadataFields + ",Trickplay" : MetadataFields;
        using var json = await SendAsync(HttpMethod.Get,
            $"Users/{Segment(userId)}/Items/{Segment(itemId)}?{Query(new() { ["Fields"] = fields })}", null, cancellationToken);
        return ReadItem(json.RootElement);
    }

    /// <summary>发送 JSON API 请求；只报告脱敏状态码，禁止服务器响应正文或请求 URL 进入错误信息。</summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">由本类构建的相对 API 路径，不接受外部 URL。</param>
    /// <param name="body">可序列化请求体；GET 为 null。</param>
    /// <param name="cancellationToken">调用链取消信号。</param>
    /// <returns>调用方必须释放的 JSON 文档；网络、超时、非 2xx 和坏 JSON 均抛异常。</returns>
    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        try { return await SendJsonRequestAsync(method, path, body, cancellationToken); }
        catch (HttpRequestException error) when (method == HttpMethod.Get && !cancellationToken.IsCancellationRequested &&
            error.HttpRequestError != HttpRequestError.ConfigurationLimitExceeded &&
            error.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        {
            Interlocked.Increment(ref _readConnectionFailures);
            throw;
        }
        catch (OperationCanceledException) when (method == HttpMethod.Get && !cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _readConnectionFailures);
            throw;
        }
    }

    private async Task<JsonDocument> SendJsonRequestAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // ResponseHeadersRead 的 HttpClient.Timeout 不覆盖响应正文，因此对整个读取过程施加同一时限。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonSerializerOptions.Default);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "认证失败或没有访问权限，请检查账号或重新登录。"
                : $"服务器请求失败（HTTP {(int)response.StatusCode}）。";
            throw new HttpRequestException(message, null, response.StatusCode);
        }
        // 分页 JSON 只允许有限体积；同时限制无 Content-Length 的分块响应，避免服务器耗尽内存。
        await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
    }

    /// <summary>解析服务端分页 DTO；缺少 Items 或类型错误直接拒绝。</summary>
    /// <param name="root">当前响应 JSON 对象。</param>
    /// <returns>映射后的领域分页结果。</returns>
    private static MediaPage ReadPage(JsonElement root) => new(
        root.GetProperty("Items").EnumerateArray().Select(ReadItem).ToArray(),
        root.TryGetProperty("TotalRecordCount", out var count) && count.TryGetInt32(out var number) ? number : null);

    /// <summary>把媒体 DTO 映射为领域条目，保留未知用户状态。</summary>
    /// <param name="item">单个服务端媒体对象。</param>
    /// <returns>与 JSON 文档生命周期无关的条目。</returns>
    private static MediaItem ReadItem(JsonElement item)
    {
        item.TryGetProperty("UserData", out var user);
        item.TryGetProperty("ImageTags", out var tags);
        // 背景图可以由当前条目或其父剧集提供，始终保留服务端明确给出的所属 ID。
        var backdropTag = FirstImageTag(item, "BackdropImageTags");
        var backdropId = backdropTag is null ? null : Required(item, "Id");
        if (backdropTag is null && Text(item, "ParentBackdropItemId") is { Length: > 0 } parentId)
        {
            backdropTag = FirstImageTag(item, "ParentBackdropImageTags");
            backdropId = backdropTag is null ? null : parentId;
        }
        return new MediaItem(Required(item, "Id"), Text(item, "Name"), Text(item, "Type"),
            Boolean(item, "IsFolder") == true, Text(item, "Overview"),
            item.TryGetProperty("ProductionYear", out var year) && year.TryGetInt32(out var y) ? y : null,
            Number(item, "RunTimeTicks"), Number(user, "PlaybackPositionTicks") ?? 0,
            Boolean(user, "IsFavorite"), Boolean(user, "Played"),
            Text(tags, "Primary") is { Length: > 0 } tag ? tag : null, backdropTag, backdropId) { Metadata = ReadMetadata(item) };
    }

    /// <summary>读取背景图索引 0 的标签；不跳过空项，确保标签与请求图片索引一致。</summary>
    /// <param name="item">当前媒体 JSON 对象。</param>
    /// <param name="property">固定的背景图标签属性名。</param>
    /// <returns>第一张图的版本标签，缺失或空数组时为 null。</returns>
    private static string? FirstImageTag(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var tags) || tags.ValueKind == JsonValueKind.Null) return null;
        var values = tags.EnumerateArray();
        if (!values.MoveNext()) return null;
        var tag = values.Current.GetString();
        return string.IsNullOrWhiteSpace(tag) ? null : tag;
    }

    /// <summary>读取可选文本；缺失和 null 返回空字符串，错误类型不伪造值。</summary>
    /// <param name="root">可能缺失的 JSON 对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>文本或空字符串。</returns>
    private static string Text(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    /// <summary>读取必填身份文本；缺失拒绝整个响应。</summary>
    /// <param name="root">JSON 对象。</param>
    /// <param name="name">必填属性名。</param>
    /// <returns>非空文本；缺失抛 InvalidDataException。</returns>
    private static string Required(JsonElement root, string name) => Text(root, name) is { Length: > 0 } text
        ? text : throw new InvalidDataException($"服务器响应缺少 {name}。");

    /// <summary>读取可选布尔状态，缺失或 null 保留为未知。</summary>
    /// <param name="root">可能缺失的对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>布尔状态或 null。</returns>
    private static bool? Boolean(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetBoolean() : null;

    /// <summary>读取可选 64 位数值，保留未知时长。</summary>
    /// <param name="root">可能缺失的对象。</param>
    /// <param name="name">属性名。</param>
    /// <returns>整数或 null。</returns>
    private static long? Number(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt64() : null;

    /// <summary>编码服务端 ID 为一个路径段，空值直接拒绝。</summary>
    /// <param name="value">非空服务端 ID。</param>
    /// <returns>编码后的路径段。</returns>
    private static string Segment(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return Uri.EscapeDataString(value);
    }

    /// <summary>逐项编码查询，阻止搜索词改变其他查询参数。</summary>
    /// <param name="values">固定键与用户/服务器提供的值。</param>
    /// <returns>不含问号的查询字符串。</returns>
    private static string Query(Dictionary<string, string> values) => string.Join("&",
        values.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

    /// <summary>验证认证头引用值，拒绝引号、反斜杠及控制字符，不回显敏感输入。</summary>
    /// <param name="value">设备 ID 或访问令牌。</param>
    /// <returns>校验后的原值；非法值抛 ArgumentException。</returns>
    private static string ValidateHeaderValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(c => char.IsControl(c) || c is '"' or '\\'))
            throw new ArgumentException("服务器认证信息格式不合法。");
        return value;
    }

    /// <summary>释放本实例连接池并取消未结束的请求；不撤销服务端账号。</summary>
    public void Dispose() => _http.Dispose();
}
