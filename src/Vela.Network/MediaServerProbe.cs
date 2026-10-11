using System.Diagnostics;
using Vela.Core;

namespace Vela.Network;

/// <summary>线路探测结果。</summary>
public abstract record LineProbeResult
{
    private LineProbeResult() { }

    /// <summary>可达，附带往返耗时。</summary>
    public sealed record Reachable(TimeSpan Latency) : LineProbeResult;
    /// <summary>可达但不是同一台服务器（例如局域网地址被分配给了另一台设备）。</summary>
    public sealed record Mismatch : LineProbeResult;
    public sealed record Unreachable : LineProbeResult;
}

/// <summary>匿名接口（登录前）。</summary>
public static class MediaServerProbe
{
    public sealed record Result(Uri BaseUrl, PublicSystemInfo Info, MediaServerKind Kind);

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    /// <summary>依次尝试候选地址，返回第一个能识别为 Jellyfin / Emby 的服务器。</summary>
    /// <exception cref="ApiException">输入无法构成地址，或所有候选都失败（抛出最后一个错误）。</exception>
    public static async Task<Result> ProbeAsync(string input, HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        http ??= new HttpApiClient();
        var lastError = ApiException.InvalidUrl(input);
        foreach (var url in ServerDiscovery.Candidates(input))
        {
            try
            {
                var response = await http.DataAsync(
                    new ApiRequest("/System/Info/Public") { Timeout = TimeSpan.FromSeconds(8) }, url, NoHeaders, cancellationToken).ConfigureAwait(false);
                var info = ServerJson.Decode<PublicSystemInfo>(response.Data);
                // 没有实例 id 的响应不是媒体服务器（例如反代的默认页恰好返回了 JSON）。
                if (info.Id is null) continue;
                var header = response.Headers.TryGetValues("X-Application", out var values) ? values.FirstOrDefault() : null;
                return new Result(url, info, ServerDiscovery.DetectKind(info, header) ?? MediaServerKind.Jellyfin);
            }
            catch (ApiException error)
            {
                lastError = error;
            }
        }
        throw lastError;
    }

    /// <summary>探测某条线路：请求 <c>/System/Info/Public</c> 并核对服务器实例 id，只有同一台服务器才算可达。不抛出网络错误。</summary>
    /// <param name="timeout">null 为 4 秒。</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public static async Task<LineProbeResult> ProbeLineAsync(
        Uri baseUrl, string expectedServerId, TimeSpan? timeout = null, HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        http ??= new HttpApiClient();
        var start = Stopwatch.GetTimestamp();
        try
        {
            var response = await http.DataAsync(
                new ApiRequest("/System/Info/Public") { Timeout = timeout ?? TimeSpan.FromSeconds(4) }, baseUrl, NoHeaders, cancellationToken).ConfigureAwait(false);
            var info = ServerJson.Decode<PublicSystemInfo>(response.Data);
            return info.Id == expectedServerId ? new LineProbeResult.Reachable(Stopwatch.GetElapsedTime(start)) : new LineProbeResult.Mismatch();
        }
        catch (ApiException)
        {
            return new LineProbeResult.Unreachable();
        }
    }

    /// <summary>用户名密码登录。</summary>
    /// <exception cref="ApiException">用户名或密码错误时为 <see cref="ApiErrorKind.InvalidCredentials"/>。</exception>
    public static async Task<AuthenticationResult> AuthenticateAsync(
        Uri baseUrl, MediaServerKind kind, string username, string password, ClientIdentity identity,
        HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        http ??= new HttpApiClient();
        try
        {
            return await http.DecodeAsync<AuthenticationResult>(
                ApiRequest.Post("/Users/AuthenticateByName", new AuthenticateByNameBody(username, password)),
                baseUrl, new AuthorizationHeader(kind, identity).Headers, cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException error) when (error.Kind == ApiErrorKind.Unauthorized)
        {
            throw ApiException.InvalidCredentials();
        }
    }
}
