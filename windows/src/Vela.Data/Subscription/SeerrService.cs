using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Network;

namespace Vela.Data;

/// <summary>某台媒体服务器的 Seerr 连接。<see cref="Url"/> 为规范化后的 Seerr 地址。</summary>
public sealed record SeerrConnection(string Url, string? Version, string Username);

/// <summary>
/// Seerr（Jellyseerr / Overseerr）连接。与 macOS / Android 一致，每台媒体服务器单独连接（Seerr 用媒体服务器账号登录）。
/// 地址与版本存偏好；会话 Cookie 存 DPAPI 凭据；密码不保存（会话失效后需重新连接）。只在界面线程使用。
/// </summary>
public sealed partial class SeerrService : ObservableObject
{
    private const string StorageKey = "seerr.connections";

    private readonly PreferencesStore _preferences;
    private readonly ProtectedDataStore _store;
    private readonly HttpApiClient? _http;
    private readonly Dictionary<string, SeerrConnection> _connections;

    /// <param name="http">测试用的 HTTP 层；null 为默认。</param>
    public SeerrService(PreferencesStore preferences, ProtectedDataStore store, HttpApiClient? http = null)
    {
        _preferences = preferences;
        _store = store;
        _http = http;
        // 连接表以 JSON 字符串保存（偏好存储只直接支持标量值）。损坏时按没有连接处理。
        // Cookie 丢失或无法解密（换了设备 / 用户）的连接视为未连接。
        Dictionary<string, SeerrConnection>? stored = null;
        try
        {
            if (preferences.GetString(StorageKey) is { } json) stored = JsonSerializer.Deserialize<Dictionary<string, SeerrConnection>>(json);
        }
        catch (JsonException)
        {
            // 见上：按没有连接处理，用户重新连接后覆盖。
        }
        _connections = (stored ?? [])
            .Where(pair => pair.Value?.Url is not null && ReadCookie(pair.Value.Url) is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>已连接的服务器：媒体服务器 id → 连接信息。</summary>
    public IReadOnlyDictionary<string, SeerrConnection> Connections => _connections;

    private static string CookieAccount(string url) => $"seerr-cookie:{url}";

    private string? ReadCookie(string url)
    {
        try
        {
            return _store.GetString(CookieAccount(url));
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            return null;
        }
    }

    public SeerrConnection? Connection(string? serverId) => serverId is not null && _connections.TryGetValue(serverId, out var connection) ? connection : null;

    /// <summary>登录并读取当前用户确认可用后保存。</summary>
    /// <param name="mediaServerUrl">当前媒体服务器地址（Seerr 尚未配置媒体服务器时使用）。</param>
    /// <exception cref="SeerrException">地址无效、账号被拒或服务端错误。</exception>
    /// <exception cref="ApiException">无法连接。</exception>
    /// <exception cref="IOException">会话无法写入凭据目录。</exception>
    public async Task ConnectAsync(string serverId, string rawUrl, string username, string password, string mediaServerUrl, CancellationToken cancellationToken = default)
    {
        var anonymous = new SeerrClient(rawUrl, http: _http);
        var status = await anonymous.StatusAsync(cancellationToken);
        var name = username.Trim();
        var cookie = await anonymous.SignInAsync(name, password, mediaServerUrl, cancellationToken);
        var normalized = anonymous.BaseUrl.AbsoluteUri.TrimEnd('/');
        await new SeerrClient(normalized, cookie, _http).CurrentUserAsync(cancellationToken);
        _store.Set(CookieAccount(normalized), cookie);
        _connections[serverId] = new SeerrConnection(normalized, status.Version, name);
        Save();
    }

    public void Disconnect(string serverId)
    {
        if (!_connections.Remove(serverId, out var connection)) return;
        // 其他服务器仍在使用同一 Seerr 时保留会话。
        if (!_connections.Values.Any(other => other.Url == connection.Url))
        {
            try
            {
                _store.Remove(CookieAccount(connection.Url));
            }
            catch (IOException)
            {
                // 文件被占用：连接已从列表移除，残留的会话文件只能由本用户解密，下次连接时会被覆盖。
            }
        }
        Save();
    }

    /// <summary>已连接服务器的客户端；未连接为 null。会话失效（401 / 403）时请求抛出 <see cref="SeerrException"/>，界面提示重新连接。</summary>
    public SeerrClient? Client(string? serverId) =>
        Connection(serverId) is { } connection && ReadCookie(connection.Url) is { } cookie ? new SeerrClient(connection.Url, cookie, _http) : null;

    private void Save()
    {
        _preferences.Set(StorageKey, JsonSerializer.Serialize(_connections));
        OnPropertyChanged(nameof(Connections));
    }
}
