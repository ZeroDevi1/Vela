using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vela.Core;

namespace Vela.Network;

public enum TraktErrorKind
{
    /// <summary>用户尚未在 Trakt 网站上确认授权。</summary>
    Pending,
    SlowDown,
    Expired,
    Denied,
    Unauthorized,
    Http,
    /// <summary>响应缺少必要字段。</summary>
    Malformed
}

/// <summary>Trakt 请求失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class TraktException(TraktErrorKind kind, int? statusCode = null) : Exception(Describe(kind, statusCode))
{
    public TraktErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;

    private static string Describe(TraktErrorKind kind, int? statusCode) => kind switch
    {
        TraktErrorKind.Pending => "等待在 Trakt 网站上确认授权",
        TraktErrorKind.SlowDown => "请求过于频繁",
        TraktErrorKind.Expired => "授权码已过期，请重新开始",
        TraktErrorKind.Denied => "授权被拒绝",
        TraktErrorKind.Unauthorized => "Trakt 授权已失效，请重新连接",
        TraktErrorKind.Malformed => "无法解析 Trakt 响应",
        _ => $"Trakt 返回错误（HTTP {statusCode}）"
    };
}

/// <param name="ExpiresIn">设备码有效期。</param>
/// <param name="Interval">轮询间隔。</param>
public sealed record TraktDeviceCode(string DeviceCode, string UserCode, Uri VerificationUrl, TimeSpan ExpiresIn, TimeSpan Interval);

public sealed record TraktTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
    /// <summary>剩余有效期不足 60 秒即视为过期，留出刷新的余量。</summary>
    public bool IsExpired => ExpiresAt - DateTimeOffset.UtcNow < TimeSpan.FromSeconds(60);
}

/// <summary>
/// Trakt API v2：设备码授权（无需内嵌网页）与 scrobble。不可变，可并发使用。
/// Client ID / Secret 由用户在 trakt.tv/oauth/applications 注册应用后填写，客户端不内置。
/// 请求失败抛出 <see cref="TraktException"/>（连接失败为 <see cref="ApiException"/>）。
/// </summary>
public sealed class TraktClient(string clientId, string clientSecret, HttpApiClient? http = null)
{
    private static readonly Uri BaseUrl = new("https://api.trakt.tv");

    private readonly HttpApiClient _http = http ?? new HttpApiClient();

    // 授权

    public async Task<TraktDeviceCode> RequestDeviceCodeAsync(CancellationToken cancellationToken = default)
    {
        var result = await PostAsync("oauth/device/code", new JsonObject { ["client_id"] = clientId }, null, cancellationToken).ConfigureAwait(false);
        if (LooseJson.String(result, "device_code") is not { } code || LooseJson.String(result, "user_code") is not { } user
            || !Uri.TryCreate(LooseJson.String(result, "verification_url"), UriKind.Absolute, out var url))
        {
            throw new TraktException(TraktErrorKind.Malformed);
        }
        return new TraktDeviceCode(
            code, user, url,
            TimeSpan.FromSeconds(LooseJson.Double(result, "expires_in") ?? 600),
            TimeSpan.FromSeconds(LooseJson.Double(result, "interval") ?? 5));
    }

    /// <summary>轮询一次。</summary>
    /// <exception cref="TraktException">用户尚未确认时为 <see cref="TraktErrorKind.Pending"/>；过快、过期、被拒各有对应类别。</exception>
    public async Task<TraktTokens> PollTokenAsync(string deviceCode, CancellationToken cancellationToken = default)
    {
        try
        {
            return Tokens(await PostAsync(
                "oauth/device/token",
                new JsonObject { ["code"] = deviceCode, ["client_id"] = clientId, ["client_secret"] = clientSecret },
                null, cancellationToken).ConfigureAwait(false));
        }
        catch (TraktException error) when (error.Kind == TraktErrorKind.Http)
        {
            // 设备码轮询用状态码表达授权进度（Trakt 文档 Authentication - Devices）。
            throw error.StatusCode switch
            {
                400 => new TraktException(TraktErrorKind.Pending),
                429 => new TraktException(TraktErrorKind.SlowDown),
                410 => new TraktException(TraktErrorKind.Expired),
                418 => new TraktException(TraktErrorKind.Denied),
                _ => error
            };
        }
    }

    public async Task<TraktTokens> RefreshAsync(TraktTokens tokens, CancellationToken cancellationToken = default) =>
        Tokens(await PostAsync(
            "oauth/token",
            new JsonObject
            {
                ["refresh_token"] = tokens.RefreshToken, ["client_id"] = clientId, ["client_secret"] = clientSecret,
                ["redirect_uri"] = "urn:ietf:wg:oauth:2.0:oob", ["grant_type"] = "refresh_token"
            },
            null, cancellationToken).ConfigureAwait(false));

    private static TraktTokens Tokens(JsonElement result)
    {
        if (LooseJson.String(result, "access_token") is not { } access || LooseJson.String(result, "refresh_token") is not { } refresh)
        {
            throw new TraktException(TraktErrorKind.Malformed);
        }
        // Trakt 的 access token 默认 90 天有效；响应缺少 expires_in 时按此计。
        var expiresIn = LooseJson.Double(result, "expires_in") ?? 7_776_000;
        return new TraktTokens(access, refresh, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
    }

    // Scrobble

    /// <summary>上报播放状态。条目没有可用的外部 id 时不发请求。</summary>
    /// <param name="progress">进度百分比（0–100）。</param>
    public async Task ScrobbleAsync(TraktScrobbleAction action, MediaItem item, double progress, string accessToken, CancellationToken cancellationToken = default)
    {
        if (TraktScrobble.Body(item) is not { } body) return;
        var payload = new JsonObject { ["progress"] = Math.Round(progress * 100) / 100 };
        foreach (var (key, value) in body)
        {
            var ids = new JsonObject();
            foreach (var (provider, id) in value["ids"])
            {
                // Trakt 的 tmdb / tvdb id 为整数，imdb 为字符串。
                ids[provider] = int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : id;
            }
            payload[key] = new JsonObject { ["ids"] = ids };
        }
        await PostAsync($"scrobble/{action.ApiName()}", payload, accessToken, cancellationToken).ConfigureAwait(false);
    }

    // 请求

    /// <returns>响应体；没有正文或不是 JSON 对象时为未定义值（<see cref="JsonValueKind.Undefined"/>）。</returns>
    private async Task<JsonElement> PostAsync(string path, JsonObject body, string? token, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string> { ["trakt-api-version"] = "2", ["trakt-api-key"] = clientId };
        if (token is not null) headers["Authorization"] = $"Bearer {token}";
        var response = await _http.RawAsync(
            new ApiRequest($"/{path}") { Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(body), Timeout = TimeSpan.FromSeconds(15) },
            BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccess) return LooseJson.Parse(response.Data) ?? default;
        if (response.Status == 401 && token is not null) throw new TraktException(TraktErrorKind.Unauthorized);
        // 重复 scrobble（例如连续两次 stop）：Trakt 视为已处理。
        if (response.Status == 409) return default;
        throw new TraktException(TraktErrorKind.Http, response.Status);
    }
}
