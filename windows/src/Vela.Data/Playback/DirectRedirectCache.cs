using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Vela.Data;

/// <summary>
/// 进程内共享的 302 直链目标缓存（面向 115 / 网盘挂载直放与 STRM）。
///
/// - 缓存键按规范化后的原始 URL（剔除 <c>DeviceId</c> / <c>PlaySessionId</c> / <c>api_key</c> 等会话参数）+ <c>User-Agent</c> 组合；
/// - 发送 <c>X-Accept-Redirect-UA: 1</c> 做单跳非跟随探测：若服务端返回 302 且附带 <c>X-Redirect-User-Agent</c>
///   （例如 CloudDrive2 绑定的 115 CDN UA），则缓存目标地址与覆写后的请求头并跨主机剥离鉴权头；
/// - 播放中断或重试时由会话调用 <see cref="Invalidate"/> 立即清除，确保重新向服务器获取最新直链。
/// </summary>
public static class DirectRedirectCache
{
    public const string AcceptRedirectUaHeader = "X-Accept-Redirect-UA";
    public const string RedirectUaHeader = "X-Redirect-User-Agent";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private const int MaxEntries = 128;

    private static readonly HashSet<string> VolatileQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "deviceid",
        "playsessionid",
        "api_key",
        "apikey"
    };

    private static readonly HashSet<string> AuthHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "X-Emby-Authorization",
        "X-Emby-Token",
        "X-MediaBrowser-Token"
    };

    private static readonly HttpClient ProbeHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(3),
        AutomaticDecompression = DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private sealed record CacheEntry(Uri TargetUrl, string? OverrideUserAgent, DateTimeOffset ExpiresAt);

    public sealed record ResolvedRedirect(
        Uri TargetUrl,
        string? OverrideUserAgent,
        IReadOnlyDictionary<string, string> Headers);

    private static readonly ConcurrentDictionary<string, CacheEntry> Entries = new(StringComparer.Ordinal);

    public static ResolvedRedirect? Lookup(Uri originalUrl, IReadOnlyDictionary<string, string> headers)
    {
        if (!IsHttp(originalUrl)) return null;
        var key = MakeKey(originalUrl, headers);
        var now = DateTimeOffset.UtcNow;
        if (!Entries.TryGetValue(key, out var entry)) return null;
        if (entry.ExpiresAt > now)
        {
            return new ResolvedRedirect(
                entry.TargetUrl,
                entry.OverrideUserAgent,
                ApplyHeaders(headers, originalUrl, entry.TargetUrl, entry.OverrideUserAgent));
        }
        Entries.TryRemove(key, out _);
        return null;
    }

    public static void Remember(
        Uri originalUrl,
        IReadOnlyDictionary<string, string> headers,
        Uri targetUrl,
        string? overrideUserAgent = null)
    {
        if (!IsHttp(originalUrl) || !IsHttp(targetUrl) || Equals(originalUrl, targetUrl)) return;
        var key = MakeKey(originalUrl, headers);
        var cleanedUa = string.IsNullOrWhiteSpace(overrideUserAgent) ? null : overrideUserAgent.Trim();
        var now = DateTimeOffset.UtcNow;
        if (Entries.Count >= MaxEntries)
        {
            foreach (var kv in Entries)
            {
                if (kv.Value.ExpiresAt <= now) Entries.TryRemove(kv.Key, out _);
            }
            if (Entries.Count >= MaxEntries) Entries.Clear();
        }
        Entries[key] = new CacheEntry(targetUrl, cleanedUa, now + CacheTtl);
    }

    public static void Invalidate(Uri originalUrl, IReadOnlyDictionary<string, string> headers)
    {
        if (!IsHttp(originalUrl)) return;
        Entries.TryRemove(MakeKey(originalUrl, headers), out _);
    }

    /// <summary>构造跳转目标的请求头：移除探测能力头、跨主机剥离鉴权头，并在存在 <paramref name="overrideUserAgent"/> 时覆写 User-Agent。</summary>
    public static IReadOnlyDictionary<string, string> ApplyHeaders(
        IReadOnlyDictionary<string, string> headers,
        Uri originalUrl,
        Uri targetUrl,
        string? overrideUserAgent)
    {
        var crossHost = !string.Equals(originalUrl.Host, targetUrl.Host, StringComparison.OrdinalIgnoreCase)
            || originalUrl.Port != targetUrl.Port;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in headers)
        {
            if (key.Equals(AcceptRedirectUaHeader, StringComparison.OrdinalIgnoreCase)) continue;
            if (crossHost && AuthHeaderNames.Contains(key)) continue;
            result[key] = value;
        }
        if (!string.IsNullOrWhiteSpace(overrideUserAgent))
        {
            result["User-Agent"] = overrideUserAgent.Trim();
        }
        return result;
    }

    /// <summary>
    /// 发送单跳非跟随探测（带 <c>X-Accept-Redirect-UA: 1</c>）；
    /// 命中 301/302/303/307/308 时缓存并返回跳转目标与有效请求头，否则返回 null。
    /// </summary>
    public static async Task<ResolvedRedirect?> ProbeDirectRedirectAsync(
        Uri originalUrl,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        if (!IsHttp(originalUrl)) return null;
        if (Lookup(originalUrl, headers) is { } cached) return cached;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, originalUrl);
            foreach (var (key, value) in headers)
            {
                req.Headers.TryAddWithoutValidation(key, value);
            }
            req.Headers.TryAddWithoutValidation(AcceptRedirectUaHeader, "1");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            req.Headers.Range = new RangeHeaderValue(0, 0);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await ProbeHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is not (301 or 302 or 303 or 307 or 308)) return null;

            var location = response.Headers.Location;
            if (location is null && response.Headers.TryGetValues("Location", out var locValues))
            {
                var raw = locValues.FirstOrDefault()?.Trim();
                if (!string.IsNullOrEmpty(raw)) Uri.TryCreate(raw, UriKind.RelativeOrAbsolute, out location);
            }
            if (location is null) return null;
            var targetUrl = location.IsAbsoluteUri ? location : new Uri(originalUrl, location);
            if (!IsHttp(targetUrl) || Equals(targetUrl, originalUrl)) return null;

            string? redirectUa = null;
            if (response.Headers.TryGetValues(RedirectUaHeader, out var uaValues))
            {
                redirectUa = uaValues.FirstOrDefault()?.Trim();
                if (string.IsNullOrEmpty(redirectUa)) redirectUa = null;
            }
            Remember(originalUrl, headers, targetUrl, redirectUa);
            return new ResolvedRedirect(targetUrl, redirectUa, ApplyHeaders(headers, originalUrl, targetUrl, redirectUa));
        }
        catch
        {
            return null;
        }
    }

    internal static string NormalizeKeyUrl(Uri url)
    {
        var builder = new UriBuilder(url) { Fragment = string.Empty };
        var query = url.Query;
        if (string.IsNullOrEmpty(query) || query == "?")
        {
            builder.Query = string.Empty;
            return builder.Uri.AbsoluteUri;
        }
        var pairs = query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var eq = part.IndexOf('=');
                var name = eq >= 0 ? part[..eq] : part;
                var val = eq >= 0 ? part[(eq + 1)..] : string.Empty;
                return (Name: Uri.UnescapeDataString(name), Value: val);
            })
            .Where(p => !VolatileQueryKeys.Contains(p.Name))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Value, StringComparer.Ordinal)
            .Select(p => $"{p.Name.ToLowerInvariant()}={p.Value}");
        builder.Query = string.Join("&", pairs);
        return builder.Uri.AbsoluteUri;
    }

    private static string MakeKey(Uri url, IReadOnlyDictionary<string, string> headers)
    {
        var ua = string.Empty;
        foreach (var (key, value) in headers)
        {
            if (key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
            {
                ua = value.Trim();
                break;
            }
        }
        return $"{NormalizeKeyUrl(url)}|ua={ua}";
    }

    private static bool IsHttp(Uri url) =>
        url.IsAbsoluteUri && url.Scheme is "http" or "https";
}
