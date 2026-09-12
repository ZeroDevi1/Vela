using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>固定 MoviePilot API 根地址的独立客户端，禁止重定向、Cookie 和跨服务认证复用。</summary>
public sealed partial class MoviePilotClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _authenticated;
    public Uri ApiUri { get; }
    public MoviePilotClient(string address, HttpMessageHandler? handler = null) : this(NormalizeAddress(address), null, handler) { }
    public MoviePilotClient(MoviePilotConnection connection, HttpMessageHandler? handler = null) : this(connection.ApiUri, connection.Enabled ? connection.Token : throw new InvalidOperationException("MoviePilot 连接已停用。"), handler) { }
    private MoviePilotClient(Uri apiUri, string? token, HttpMessageHandler? handler)
    {
        ApiUri = apiUri; _authenticated = token is not null;
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = ApiUri, Timeout = TimeSpan.FromSeconds(12) };
        if (token is not null) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
    /// <summary>接受站点根或以 /api/v1 结尾的 API 根；保留代理前缀，拒绝 userinfo、查询和片段。</summary>
    public static Uri NormalizeAddress(string address)
    {
        var root = MediaServerClient.NormalizeAddress(address);
        return root.AbsolutePath.EndsWith("/api/v1/", StringComparison.Ordinal) ? root : new Uri(root, "api/v1/");
    }
    /// <summary>发送一次密码/可选 OTP 登录；仅返回内存凭据，调用方验证访问能力后保存。不会保存密码或自动重试。</summary>
    public async Task<MoviePilotConnection> LoginAsync(string userName, string password, string? otp, CancellationToken token)
    {
        if (_authenticated) throw new InvalidOperationException("登录需要独立匿名客户端。");
        ArgumentException.ThrowIfNullOrWhiteSpace(userName); ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var fields = new Dictionary<string, string> { ["username"] = userName.Trim(), ["password"] = password };
        if (!string.IsNullOrWhiteSpace(otp)) fields["otp_password"] = otp.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Post, "login/access-token") { Content = new FormUrlEncodedContent(fields) };
        using var response = await SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized && response.Headers.TryGetValues("X-MFA-Required", out var values) && values.Any(value => value.Equals("true", StringComparison.OrdinalIgnoreCase)))
            throw new MoviePilotMfaRequiredException();
        EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        var root = json.RootElement;
        if (root.TryGetProperty("token_type", out var type) && !string.Equals(type.GetString(), "bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("MoviePilot 认证类型不受支持。");
        var access = root.GetProperty("access_token").GetString() ?? throw new InvalidDataException("MoviePilot 未返回访问令牌。");
        var name = root.TryGetProperty("user_name", out var user) && user.ValueKind == JsonValueKind.String ? user.GetString() : userName.Trim();
        return new(ApiUri.AbsoluteUri, name ?? userName.Trim(), access);
    }
    /// <summary>通过受认证的订阅列表验证访问能力；返回完整列表条数，不写订阅。对象包装等不兼容格式明确失败。</summary>
    public async Task<int> ValidateAsync(CancellationToken token) => (await GetSubscriptionsAsync(token)).Count;

    /// <summary>获取当前用户可访问的完整订阅快照，不缓存为第二份真相源；行 ID 缺失/重复或格式无效时整次读取失败。</summary>
    public async Task<IReadOnlyList<Vela.Domain.SubscriptionRecord>> GetSubscriptionsAsync(CancellationToken token)
    {
        if (!_authenticated) throw new InvalidOperationException("尚未登录 MoviePilot。");
        using var request = new HttpRequestMessage(HttpMethod.Get, "subscribe/");
        using var response = await SendAsync(request, token);
        EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object))
            throw new InvalidDataException("MoviePilot 订阅接口格式不兼容。");
        var rows = json.RootElement.EnumerateArray().Select(ReadSubscription).ToArray();
        if (rows.Select(row => row.Id).Distinct().Count() != rows.Length) throw new InvalidDataException("MoviePilot 订阅记录 ID 重复。");
        return rows;
    }
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (token.IsCancellationRequested) { response.Dispose(); token.ThrowIfCancellationRequested(); }
        return response;
    }
    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("MoviePilot 请求失败。", null, response.StatusCode);
    }
    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
    }
    public void Dispose() => _http.Dispose();
}
