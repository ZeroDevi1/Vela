using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Network;

/// <summary>URL 查询参数；同名参数可重复出现。</summary>
public readonly record struct QueryItem(string Name, string Value);

/// <summary>发往服务器的请求描述。路径相对于服务器 base URL（含 <c>/emby</c> 前缀时也只写其后的部分）。</summary>
public sealed record ApiRequest(string Path)
{
    public HttpMethod Method { get; init; } = HttpMethod.Get;
    public IReadOnlyList<QueryItem> Query { get; init; } = [];
    /// <summary>请求体；null 为无正文。</summary>
    public byte[]? Body { get; init; }
    /// <summary>请求体的媒体类型，默认 JSON。</summary>
    public string ContentType { get; init; } = "application/json";
    /// <summary>整个请求（含读完正文）的超时；默认沿用 <see cref="HttpApiClient.DefaultTimeout"/>（可在「设置 → 通用」调整）。</summary>
    public TimeSpan Timeout { get; init; } = HttpApiClient.DefaultTimeout;
    /// <summary>传输失败时是否通知多线路路由触发重探测；长耗时探测/刮削请求设为 false，避免把服务端慢响应误判为线路故障。</summary>
    public bool ReportsTransportFailure { get; init; } = true;

    public static ApiRequest Post<T>(string path, T json, IReadOnlyList<QueryItem>? query = null) => new(path)
    {
        Method = HttpMethod.Post,
        Query = query ?? [],
        Body = JsonSerializer.SerializeToUtf8Bytes(json, ServerJson.Options)
    };
}

/// <summary>成功响应的正文与响应头。</summary>
public sealed record ApiResponse(byte[] Data, HttpResponseHeaders Headers);

/// <summary>未按状态码分类的原始响应。</summary>
public sealed record RawApiResponse(int Status, byte[] Data, HttpResponseHeaders Headers)
{
    public bool IsSuccess => Status is >= 200 and < 300;

    /// <summary>响应头的第一个值；不存在时为 null。</summary>
    public string? Header(string name) => Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}

/// <summary>
/// 无状态 HTTP 执行器，可在任意线程并发使用。鉴权头由调用方传入，便于同一实例并发服务多台服务器。
/// </summary>
/// <param name="handler">自定义消息处理器（测试桩）；null 时使用进程内共享的连接池。</param>
/// <param name="onTransportFailure">
/// 连接层失败（超时、无法连接主机等）时回调，参数为请求的 base URL；多线路路由据此触发重新探测。
/// 用户取消、TLS 证书错误与 HTTP 状态码错误不会回调。可能在任意线程调用。
/// </param>
public sealed class HttpApiClient(HttpMessageHandler? handler = null, Action<Uri>? onTransportFailure = null)
{
    /// <summary>全局默认网络请求超时（默认 30 秒，覆盖弱网或挂载盘慢响应；由「设置 → 通用 → 网络请求超时」更新）。</summary>
    public static TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>共享连接池；超时由每个请求自己的取消令牌控制，这里不设全局超时。</summary>
    private static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        // 定期重建连接，避免 DNS 变化后长连接一直指向旧地址。
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        // 会话 Cookie（Seerr）由调用方显式携带并保存在受保护的凭据文件里，不进进程级 Cookie 容器，也不自动发送。
        UseCookies = false
    })
    { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    private readonly HttpClient _http = handler is null
        ? Shared
        : new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>按底层传输池隔离缓存作用域：生产共用 <see cref="Shared"/>，单测注入独立 handler 时天然隔离。</summary>
    internal object CacheScope => _http;

    /// <summary>发送请求并读完正文；非 2xx 状态码按类别抛出。</summary>
    /// <exception cref="ApiException">地址无效、连接失败、401 或其他非 2xx 状态码。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<ApiResponse> DataAsync(
        ApiRequest request, Uri baseUrl, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        var response = await RawAsync(request, baseUrl, headers, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccess) return new ApiResponse(response.Data, response.Headers);
        if (response.Status == 401) throw ApiException.Unauthorized();
        throw ApiException.Http(response.Status, Encoding.UTF8.GetString(response.Data.AsSpan(0, Math.Min(response.Data.Length, 512))));
    }

    /// <summary>发送请求并读完正文，不对状态码做判断；供错误体与响应头有自己约定的服务（MoviePilot、Seerr、Trakt）使用。</summary>
    /// <exception cref="ApiException">地址无效或连接失败。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<RawApiResponse> RawAsync(
        ApiRequest request, Uri baseUrl, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(request.Method, MakeUrl(baseUrl, request.Path, request.Query));
        if (!headers.ContainsKey("Accept")) message.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (request.Body is not null)
        {
            message.Content = new ByteArrayContent(request.Body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue(request.ContentType);
        }
        // 鉴权头不是标准的 scheme + token 形式，跳过 HttpClient 的格式校验。
        foreach (var (key, value) in headers) message.Headers.TryAddWithoutValidation(key, value);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        try
        {
            using var response = await _http.SendAsync(message, timeout.Token).ConfigureAwait(false);
            var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            return new RawApiResponse((int)response.StatusCode, data, response.Headers);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 调用方没有取消，说明是本请求的超时。
            if (request.ReportsTransportFailure) onTransportFailure?.Invoke(baseUrl);
            throw ApiException.Transport("请求超时");
        }
        catch (HttpRequestException error)
        {
            if (request.ReportsTransportFailure && IsConnectivityFailure(error)) onTransportFailure?.Invoke(baseUrl);
            throw ApiException.Transport(TransportMessage(error), error);
        }
    }

    /// <summary>发送请求并把 JSON 正文解码为 <typeparamref name="T"/>。</summary>
    /// <exception cref="ApiException">同 <see cref="DataAsync"/>；正文不是预期结构时为 <see cref="ApiErrorKind.Decoding"/>。</exception>
    public async Task<T> DecodeAsync<T>(
        ApiRequest request, Uri baseUrl, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        var response = await DataAsync(request, baseUrl, headers, cancellationToken).ConfigureAwait(false);
        return ServerJson.Decode<T>(response.Data);
    }

    /// <summary>说明线路本身不可达的错误；TLS 证书等问题不代表换线路能解决。</summary>
    internal static bool IsConnectivityFailure(HttpRequestException error) => error.HttpRequestError is
        HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded
        or HttpRequestError.ProxyTunnelError;

    private static string TransportMessage(HttpRequestException error) => error.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => "找不到服务器（域名解析失败）",
        HttpRequestError.ConnectionError => "无法连接到服务器",
        HttpRequestError.SecureConnectionError => "无法建立安全连接（TLS 证书或协议错误）",
        HttpRequestError.ResponseEnded => "连接中断",
        _ => "网络请求失败"
    };

    /// <summary>拼接 base URL 与相对路径，保留 base 自身的路径前缀（例如反代下的 <c>/jellyfin</c>、Emby 的 <c>/emby</c>）。</summary>
    /// <exception cref="ApiException"><paramref name="baseUrl"/> 不是绝对地址或结果不是合法 URL。</exception>
    public static Uri MakeUrl(Uri baseUrl, string path, IEnumerable<QueryItem> query)
    {
        if (!baseUrl.IsAbsoluteUri) throw ApiException.InvalidUrl(baseUrl.OriginalString);
        var builder = new StringBuilder(baseUrl.GetLeftPart(UriPartial.Authority));
        builder.Append(baseUrl.AbsolutePath.TrimEnd('/'));
        if (!path.StartsWith('/')) builder.Append('/');
        builder.Append(path);
        var separator = '?';
        foreach (var item in query)
        {
            builder.Append(separator).Append(Uri.EscapeDataString(item.Name)).Append('=').Append(Uri.EscapeDataString(item.Value));
            separator = '&';
        }
        return Uri.TryCreate(builder.ToString(), UriKind.Absolute, out var url)
            ? url
            : throw ApiException.InvalidUrl(baseUrl.OriginalString + path);
    }
}

/// <summary>Jellyfin / Emby 的 JSON 约定：属性名为 PascalCase，与 DTO 属性名一致；写出时省略 null。</summary>
public static class ServerJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ServerDateConverter() }
    };

    /// <exception cref="ApiException">正文不是合法 JSON、缺少必需字段或结果为 null。</exception>
    public static T Decode<T>(ReadOnlySpan<byte> data)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(data, Options) ?? throw ApiException.Decoding("响应为空");
        }
        catch (JsonException error)
        {
            throw ApiException.Decoding(error.Message, error);
        }
    }

    /// <summary>Jellyfin / Emby 的日期可能不带时区（视为 UTC），小数秒位数不定，统一按字符串宽松解析。</summary>
    private sealed class ServerDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var raw = reader.GetString();
            return ServerDate.Parse(raw) ?? throw new JsonException($"日期格式无法识别：{raw}");
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture));
    }
}

public static class ServerDate
{
    /// <summary>解析服务器日期；未带时区的按 UTC 处理。无法识别时为 null。</summary>
    public static DateTimeOffset? Parse(string? raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;
}
