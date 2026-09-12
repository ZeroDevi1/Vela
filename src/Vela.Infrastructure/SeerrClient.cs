using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>固定 Seerr 地址和会话的客户端；禁止重定向与系统 Cookie，所有响应限制大小及总读取时间。</summary>
public sealed partial class SeerrClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly SeerrConnection? _connection;
    public Uri BaseUri { get; }
    public static Uri NormalizeAddress(string address)
    {
        var root = MediaServerClient.NormalizeAddress(address);
        if (root.AbsolutePath.TrimEnd('/').EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请输入 Seerr 网页根地址，不包含 /api/v1。", nameof(address));
        return root;
    }
    private SeerrClient(string address, SeerrConnection? connection, HttpMessageHandler? handler)
    {
        BaseUri = NormalizeAddress(address); _connection = connection;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = new Uri(BaseUri, "api/v1/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }
    public SeerrClient(SeerrConnection connection, HttpMessageHandler? handler = null)
        : this(connection.BaseUri.AbsoluteUri, connection, handler) { }

    /// <summary>使用本地邮箱或媒体账号登录，再通过 auth/me 校验会话；失败/取消不保存配置，不保留密码。</summary>
    /// <param name="mediaServerAddress">媒体账号登录时使用的根地址；本地邮箱登录可为 null。</param>
    /// <remarks>只在服务端明确返回 hostname already configured 时去掉 hostname 重试一次；其他失败不重试。</remarks>
    public static async Task<SeerrConnection> LoginAsync(Guid accountId, string address, string userName, string password,
        bool localLogin, string? mediaServerAddress, CancellationToken token, HttpMessageHandler? handler = null)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("请选择媒体服务器账号。");
        ArgumentException.ThrowIfNullOrWhiteSpace(userName); ArgumentException.ThrowIfNullOrWhiteSpace(password);
        using var client = new SeerrClient(address, null, handler);
        using var status = await client.ReadAsync("status", token);
        var version = Text(status.RootElement, "version");
        var hostname = localLogin ? null : MediaServerClient.NormalizeAddress(mediaServerAddress ?? "").AbsoluteUri.TrimEnd('/');
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        string? cookie = null; DateTimeOffset? expires = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, localLogin ? "auth/local" : "auth/jellyfin");
            request.Content = localLogin ? JsonContent.Create(new { email = userName.Trim(), password })
                : JsonContent.Create(attempt == 0 ? new Dictionary<string, string> { ["username"] = userName.Trim(), ["password"] = password, ["hostname"] = hostname! }
                    : new Dictionary<string, string> { ["username"] = userName.Trim(), ["password"] = password });
            using var response = await client._http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!localLogin && attempt == 0 && response.StatusCode == HttpStatusCode.InternalServerError)
            {
                using var error = await ReadJsonAsync(response, timeout.Token);
                if (Text(error.RootElement, "error").Contains("hostname already configured", StringComparison.OrdinalIgnoreCase)) continue;
            }
            EnsureSuccess(response);
            var jar = new CookieContainer();
            if (response.Headers.TryGetValues("Set-Cookie", out var headers))
                foreach (var value in headers)
                    try { jar.SetCookies(new Uri(client.BaseUri, "api/v1/auth/me"), value); }
                    catch (CookieException) { throw new InvalidDataException("Seerr 返回了无效会话。"); }
            var session = jar.GetCookies(new Uri(client.BaseUri, "api/v1/auth/me"))["connect.sid"];
            if (session is null || session.Expired || session.Value.Length == 0)
                throw new InvalidDataException("Seerr 未返回可用会话。");
            cookie = "connect.sid=" + session.Value;
            expires = session.Expires == DateTime.MinValue ? null : new DateTimeOffset(session.Expires.ToUniversalTime());
            break;
        }
        if (cookie is null) throw new InvalidDataException("Seerr 登录未完成。");
        // 校验前先使用构造器验证 Cookie，避免把非法头值传给 HTTP 栈。
        var provisional = new SeerrConnection(accountId, client.BaseUri.AbsoluteUri, 1, userName.Trim(), version, cookie, expires);
        using var me = await client.ReadAsync("auth/me", token, provisional.Cookie);
        var user = ReadUser(me.RootElement);
        return new SeerrConnection(accountId, client.BaseUri.AbsoluteUri, user.Id, user.Name, version, cookie, expires);
    }

    /// <summary>读取当前会话用户并验证保存的 ID；到期、401/403 或身份变化直接失败，不回退匿名访问。</summary>
    public async Task<SeerrUser> GetCurrentUserAsync(CancellationToken token)
    {
        using var json = await ReadAsync("auth/me", token);
        var user = ReadUser(json.RootElement);
        if (_connection is null || user.Id != _connection.UserId) throw new SeerrSessionIdentityException();
        return user;
    }
    private static SeerrUser ReadUser(JsonElement root)
    {
        if (!root.TryGetProperty("id", out var id) || !id.TryGetInt32(out var value) || value <= 0)
            throw new InvalidDataException("Seerr 用户身份无效。");
        long? permissions = null;
        if (root.TryGetProperty("permissions", out var rights) && rights.ValueKind != JsonValueKind.Null)
            permissions = rights.TryGetInt64(out var number) && number >= 0 ? number : throw new InvalidDataException("Seerr 权限格式无效。");
        var name = Text(root, "displayName"); if (name.Length == 0) name = Text(root, "username");
        if (name.Length == 0) name = Text(root, "email");
        return new(value, name.Length == 0 ? $"用户 {value}" : name, permissions);
    }
    private async Task<JsonDocument> ReadAsync(string path, CancellationToken token, string? cookie = null)
    {
        token.ThrowIfCancellationRequested();
        if (_connection?.Expires is { } expiry && expiry <= DateTimeOffset.UtcNow)
            throw new HttpRequestException("Seerr 会话已到期，请重新登录。", null, HttpStatusCode.Unauthorized);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if ((cookie ?? _connection?.Cookie) is { } session) request.Headers.Add("Cookie", session);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        EnsureSuccess(response);
        return await ReadJsonAsync(response, timeout.Token);
    }
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }
    private static string Text(JsonElement root, string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Seerr 请求失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
    }
    public void Dispose() => _http.Dispose();
}
