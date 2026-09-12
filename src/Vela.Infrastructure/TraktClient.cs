using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>OAuth 固定 auth.trakt.tv，数据固定 api.trakt.tv；不跟随重定向，不传递媒体服务凭据。</summary>
public sealed partial class TraktClient : IDisposable
{
    private readonly TraktAppCredentials _credentials;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    public TraktClient(TraktAppCredentials credentials, HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        _credentials = credentials; _clock = clock ?? TimeProvider.System;
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.Add("trakt-api-version", "2"); _http.DefaultRequestHeaders.Add("trakt-api-key", credentials.ClientId);
    }
    /// <summary>按来源 interval 轮询；429 增加五秒并遵守 Retry-After；过期/拒绝/取消停止，不保存设备秘密。</summary>
    public async Task<TraktTokens> AuthorizeAsync(Action<TraktDevicePrompt> showCode, CancellationToken token)
    {
        var started = _clock.GetTimestamp();
        using var response = await SendAsync("https://auth.trakt.tv/oauth/device/code", new { client_id = _credentials.ClientId }, null, token);
        EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        var root = json.RootElement;
        var secret = Required(root, "device_code"); TraktAppCredentials.Validate(secret);
        var code = Required(root, "user_code");
        if (code.Length is < 4 or > 32 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new InvalidDataException("Trakt 用户码无效。");
        var verification = new Uri(Required(root, "verification_url"), UriKind.Absolute);
        if (verification.Scheme != "https" || verification.UserInfo.Length > 0 || !verification.IsDefaultPort || verification.Host is not ("auth.trakt.tv" or "trakt.tv" or "app.trakt.tv"))
            throw new InvalidDataException("Trakt 验证地址不受信任。");
        var intervalSeconds = root.GetProperty("interval").GetInt32(); var expiresSeconds = root.GetProperty("expires_in").GetInt32();
        if (intervalSeconds is < 1 or > 3600 || expiresSeconds is < 1 or > 86400) throw new InvalidDataException("Trakt 轮询期限无效。");
        var lifetime = TimeSpan.FromSeconds(expiresSeconds); var interval = TimeSpan.FromSeconds(intervalSeconds);
        var remaining = lifetime - _clock.GetElapsedTime(started);
        if (remaining <= TimeSpan.Zero) throw new TimeoutException("Trakt 用户码已过期。");
        showCode(new(code, verification, _clock.GetUtcNow() + remaining));
        while (true)
        {
            remaining = lifetime - _clock.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("Trakt 用户码已过期，请重新授权。");
            await Task.Delay(interval < remaining ? interval : remaining, _clock, token);
            if (_clock.GetElapsedTime(started) >= lifetime) throw new TimeoutException("Trakt 用户码已过期，请重新授权。");
            using var poll = await SendAsync("https://auth.trakt.tv/oauth/device/token", new { code = secret, client_id = _credentials.ClientId, client_secret = _credentials.ClientSecret }, null, token);
            if (poll.IsSuccessStatusCode) { using var tokens = await ReadAsync(poll, token); return ReadTokens(tokens.RootElement); }
            if ((int)poll.StatusCode == 400) continue;
            if ((int)poll.StatusCode == 429)
            { var retry = RetryAfter(poll); interval = interval + TimeSpan.FromSeconds(5); if (retry > interval) interval = retry.Value; continue; }
            EnsureSuccess(poll);
        }
    }
    /// <summary>只交换一次刷新令牌；调用方必须先持久化未决标记，并在成功后原子替换两枚令牌。</summary>
    public async Task<TraktTokens> RefreshAsync(TraktTokens tokens, CancellationToken token)
    {
        using var response = await SendAsync("https://auth.trakt.tv/oauth/token", new { refresh_token = tokens.RefreshToken, client_id = _credentials.ClientId,
            client_secret = _credentials.ClientSecret, redirect_uri = _credentials.RedirectUri, grant_type = "refresh_token" }, null, token);
        EnsureSuccess(response); using var json = await ReadAsync(response, token); return ReadTokens(json.RootElement);
    }
    public async Task<TraktUser> GetUserAsync(TraktTokens tokens, CancellationToken token)
    {
        using var response = await SendAsync("https://api.trakt.tv/users/settings", null, tokens.AccessToken, token);
        EnsureSuccess(response); using var json = await ReadAsync(response, token);
        var user = json.RootElement.GetProperty("user"); var ids = user.GetProperty("ids");
        var subject = ids.TryGetProperty("uuid", out var uuid) && uuid.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(uuid.GetString()) ? uuid.GetString()! : Required(ids, "slug");
        var name = Required(user, "username");
        if (name.Length > 256 || subject.Length > 512 || name.Any(char.IsControl) || subject.Any(char.IsControl)) throw new InvalidDataException("Trakt 账号字段无效。");
        return new(name, subject);
    }
    private TraktTokens ReadTokens(JsonElement root)
    {
        if (!Required(root, "token_type").Equals("bearer", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Trakt 令牌类型无效。");
        var created = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("created_at").GetInt64()); var lifetime = root.GetProperty("expires_in").GetInt64();
        if (lifetime is <= 0 or > 31536000 || created > _clock.GetUtcNow().AddMinutes(5)) throw new InvalidDataException("Trakt 令牌期限无效。");
        var expires = created.AddSeconds(lifetime);
        if (expires <= _clock.GetUtcNow()) throw new InvalidDataException("Trakt 返回的令牌已过期。");
        return new(Required(root, "access_token"), Required(root, "refresh_token"), expires);
    }
    private async Task<HttpResponseMessage> SendAsync(string uri, object? payload, string? access, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, uri);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        if (access is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        var value = retry?.Delta ?? (retry?.Date is { } date ? date - _clock.GetUtcNow() : (TimeSpan?)null);
        return value is { } span && span > TimeSpan.Zero ? span : null;
    }
    private void EnsureSuccess(HttpResponseMessage response)
    { if (!response.IsSuccessStatusCode) throw new TraktHttpException((int)response.StatusCode, RetryAfter(response)); }
    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
    }
    private static string Required(JsonElement root, string property) => root.GetProperty(property).GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : throw new InvalidDataException("Trakt 必需字段缺失。");
    public void Dispose() => _http.Dispose();
}
