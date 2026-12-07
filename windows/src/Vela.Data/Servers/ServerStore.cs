using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>
/// 已登录服务器的唯一真相源：服务器列表落盘为 JSON（不含敏感字段），token 存 <see cref="ProtectedDataStore"/>。
/// 生命周期与应用相同，构造时同步读取已保存的列表。
/// 非线程安全：只在界面线程读写；网络请求通过 <see cref="Client(SavedServer)"/> 拿到的不可变 client 在任意线程执行。
/// 持久化失败不阻断内存中的状态，原因记录在 <see cref="PersistenceError"/>。
/// </summary>
public sealed partial class ServerStore : ObservableObject
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly ProtectedDataStore _credentials;
    private readonly string _filePath;
    private readonly HttpMessageHandler? _handler;

    /// <summary>不变量：元素的 <see cref="SavedServer.Id"/> 互不相同。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveServer))]
    public partial IReadOnlyList<SavedServer> Servers { get; private set; } = [];

    /// <summary>当前服务器；null 或指向已删除的服务器时 <see cref="ActiveServer"/> 回退到列表第一项。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveServer))]
    public partial string? ActiveServerId { get; private set; }

    /// <summary>最近一次读取或保存失败的原因；成功保存后清除。界面可提示，但不阻断内存中的状态。</summary>
    [ObservableProperty]
    public partial string? PersistenceError { get; private set; }

    public ClientIdentity Identity { get; }

    /// <summary>
    /// client 请求遇到连接层失败时回调（服务器 id、请求的线路地址），由多线路路由器设置；可能在任意线程调用。
    /// 须在创建 client 之前设置：已创建的 client 不会更新。
    /// </summary>
    public Action<string, Uri>? TransportFailureHandler { get; set; }

    /// <summary>是否已有保存的服务器列表文件；首次运行（尚未保存过）时为 false，用于判断是否需要迁移旧数据。</summary>
    public bool HasPersistedState => File.Exists(_filePath);

    /// <param name="directory">保存 <c>servers.json</c> 的目录（绝对路径）。</param>
    /// <param name="handler">HTTP 测试桩；null 时使用共享连接池。</param>
    public ServerStore(ClientIdentity identity, ProtectedDataStore credentials, string directory, HttpMessageHandler? handler = null)
    {
        Identity = identity;
        _credentials = credentials;
        _filePath = Path.Combine(directory, "servers.json");
        _handler = handler;
        Load();
    }

    public SavedServer? ActiveServer => Servers.FirstOrDefault(server => server.Id == ActiveServerId) ?? Servers.FirstOrDefault();

    /// <summary>新增或覆盖同一身份（服务器实例 + 用户）的账号，并设为当前服务器。</summary>
    /// <exception cref="IOException">token 无法写入凭据存储；此时列表不变。</exception>
    public void Upsert(SavedServer server, string accessToken)
    {
        _credentials.Set(server.Id, accessToken);
        var index = IndexOf(server.Id);
        if (index < 0)
        {
            Servers = [.. Servers, server];
        }
        else
        {
            // 重新登录同一账号时保留用户已有的线路与偏好，只合并新地址。
            var existing = Servers[index];
            var newLines = server.Lines.Where(line => existing.Lines.All(known => known.Url != line.Url));
            Replace(index, existing with
            {
                Lines = [.. existing.Lines, .. newLines],
                ServerName = server.ServerName,
                Kind = server.Kind,
                LastUsedAt = DateTimeOffset.Now
            });
        }
        ActiveServerId = server.Id;
        Save();
    }

    /// <summary>整体替换已有服务器的设置（备注、私密、自动路由等）；服务器不存在时忽略。</summary>
    public void Update(SavedServer server)
    {
        var index = IndexOf(server.Id);
        if (index < 0) return;
        Replace(index, server);
        Save();
    }

    /// <summary>移除服务器及其 token。token 文件删除失败时记录在 <see cref="PersistenceError"/>，列表仍然移除。</summary>
    public void Remove(string serverId)
    {
        Servers = [.. Servers.Where(server => server.Id != serverId)];
        if (ActiveServerId == serverId) ActiveServerId = Servers.FirstOrDefault()?.Id;
        Save();
        try
        {
            _credentials.Remove(serverId);
        }
        catch (IOException error)
        {
            PersistenceError = error.Message;
        }
    }

    public void Activate(string serverId)
    {
        var index = IndexOf(serverId);
        if (index < 0) return;
        Replace(index, Servers[index] with { LastUsedAt = DateTimeOffset.Now });
        ActiveServerId = serverId;
        Save();
    }

    // 线路

    /// <summary>切换当前线路；服务器或线路不存在、或已是当前线路时忽略。</summary>
    public void SetActiveLine(string serverId, string lineId)
    {
        var index = IndexOf(serverId);
        if (index < 0 || Servers[index].ActiveLineId == lineId || Servers[index].Lines.All(line => line.Id != lineId)) return;
        Replace(index, Servers[index] with { ActiveLineId = lineId });
        Save();
    }

    /// <summary>新增线路；同一地址已存在时返回已有线路。</summary>
    /// <returns>服务器不存在时为 null。</returns>
    public ServerLine? AddLine(string serverId, Uri url, string name)
    {
        var index = IndexOf(serverId);
        if (index < 0) return null;
        if (Servers[index].Lines.FirstOrDefault(known => known.Url == url) is { } existing) return existing;
        var line = ServerLine.Create(url, name.Trim());
        Replace(index, Servers[index] with { Lines = [.. Servers[index].Lines, line] });
        Save();
        return line;
    }

    public void RenameLine(string serverId, string lineId, string name)
    {
        var index = IndexOf(serverId);
        if (index < 0 || Servers[index].Lines.All(line => line.Id != lineId)) return;
        Replace(index, Servers[index] with
        {
            Lines = [.. Servers[index].Lines.Select(line => line.Id == lineId ? line with { Name = name.Trim() } : line)]
        });
        Save();
    }

    /// <summary>删除线路。至少保留一条；删除当前线路时切到剩余的第一条。</summary>
    public void RemoveLine(string serverId, string lineId)
    {
        var index = IndexOf(serverId);
        if (index < 0 || Servers[index].Lines.Count <= 1) return;
        var server = Servers[index];
        IReadOnlyList<ServerLine> remaining = [.. server.Lines.Where(line => line.Id != lineId)];
        if (remaining.Count == server.Lines.Count) return;
        Replace(index, server with
        {
            Lines = remaining,
            ActiveLineId = server.ActiveLineId == lineId ? remaining[0].Id : server.ActiveLineId
        });
        Save();
    }

    // client

    /// <summary>为指定服务器的当前线路构造 API client。</summary>
    /// <exception cref="ApiException">
    /// token 缺失或无法解密（凭据文件被清空、换了 Windows 用户）时为 <see cref="ApiErrorKind.Unauthorized"/>，界面应引导重新登录。
    /// </exception>
    public MediaServerClient Client(SavedServer server)
    {
        string? token;
        try
        {
            token = _credentials.GetString(server.Id);
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            token = null;
        }
        if (string.IsNullOrEmpty(token)) throw ApiException.Unauthorized();
        var serverId = server.Id;
        var handler = TransportFailureHandler;
        return new MediaServerClient(
            serverId, server.BaseUrl, server.Kind, server.UserId, token, Identity,
            new HttpApiClient(_handler, handler is null ? null : url => handler(serverId, url)));
    }

    /// <exception cref="ApiException">服务器不存在或 token 缺失时为 <see cref="ApiErrorKind.Unauthorized"/>。</exception>
    public MediaServerClient Client(string serverId) =>
        Client(Servers.FirstOrDefault(server => server.Id == serverId) ?? throw ApiException.Unauthorized());

    // 持久化

    private sealed record Snapshot(IReadOnlyList<SavedServer> Servers, string? ActiveServerId);

    private int IndexOf(string serverId)
    {
        for (var index = 0; index < Servers.Count; index++)
        {
            if (Servers[index].Id == serverId) return index;
        }
        return -1;
    }

    private void Replace(int index, SavedServer server)
    {
        var copy = Servers.ToArray();
        copy[index] = server;
        Servers = copy;
    }

    /// <summary>文件不存在视为空列表；内容损坏时保持空列表并记录原因，文件本身不动，留待用户处理。</summary>
    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(_filePath), Json);
            Servers = snapshot?.Servers ?? [];
            ActiveServerId = snapshot?.ActiveServerId;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            PersistenceError = error.Message;
        }
    }

    /// <summary>先写临时文件再替换，避免写到一半崩溃留下损坏的列表。</summary>
    internal void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temporary = _filePath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Snapshot(Servers, ActiveServerId), Json));
            File.Move(temporary, _filePath, overwrite: true);
            PersistenceError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PersistenceError = error.Message;
        }
    }
}
