using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Vela.ContentProbe.Tests")]

namespace Vela.ContentProbe;

/// <summary>单本书的匿名 HTTP Range 会话；固定文件版本并拒绝重定向、响应拼接歧义和静默降级。</summary>
public sealed class HttpBookRangeSource : IAsyncDisposable
{
    /// <summary>本会话独占 HTTP 客户端；关闭时释放，不借用正式客户端账号状态。</summary>
    private readonly HttpClient _client;
    /// <summary>固定媒体 URI，不写入日志；只允许 http/https 且无 URI 用户信息。</summary>
    private readonly Uri _resource;
    /// <summary>避免多个响应竞争建立首个版本快照。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>关闭信号，终止正在进行的请求和排队读取。</summary>
    private readonly CancellationTokenSource _shutdown = new();
    /// <summary>已成功读取响应的总长度；首次完整响应前为空。</summary>
    private long? _total;
    /// <summary>强 ETag 或 Last-Modified 的类型化 If-Range 条件；首个成功响应前为空。</summary>
    private RangeConditionHeaderValue? _validator;
    /// <summary>版本或长度变化后永久失效，防止后续读把不同文件片段拼接。</summary>
    private bool _invalidated;
    /// <summary>客户端是否已经关闭；gate 内读写。</summary>
    private bool _disposed;

    /// <summary>创建不自动重定向/解压的真实 Range 会话，整个读取限制为 30 秒。</summary>
    /// <param name="resource">固定 http/https 地址；本原型不接受媒体服务器凭据。</param>
    public HttpBookRangeSource(Uri resource) : this(resource, new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(6)
    }) { }

    /// <summary>为协议测试注入 HTTP handler；仅测试程序集可使用，生产默认始终禁止自动跳转。</summary>
    /// <param name="resource">固定文件地址。</param><param name="handler">由本会话接管并释放的测试处理器。</param>
    internal HttpBookRangeSource(Uri resource, HttpMessageHandler handler)
    {
        if (!resource.IsAbsoluteUri || resource.Scheme is not ("http" or "https") || resource.UserInfo.Length != 0 || resource.Fragment.Length != 0)
            throw new ArgumentException("Range 地址必须是不含凭据/片段的 HTTP(S) URI。", nameof(resource));
        _resource = resource;
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>读取精确区间或文件后缀，建立并校验同一资源版本；不自动完整下载。</summary>
    /// <param name="start">起始字节偏移；null 表示后缀读取。</param>
    /// <param name="count">请求长度，1–33 MiB；显式区间不得越过 EOF。</param>
    /// <param name="cancellationToken">调用方取消信号，同时受本会话关闭及 30 秒超时约束。</param>
    /// <returns>完整且同版本的范围；200/重定向/未知版本/错误长度/版本变化均抛异常。</returns>
    public async Task<BookByteRange> ReadAsync(long? start, int count, CancellationToken cancellationToken = default)
    {
        if (count is < 1 or > BookLimits.MaxRangeBytes || start is < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Range 长度或起点无效。");
        var end = start is { } first ? checked(first + count - 1) : (long?)null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await _gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_invalidated) throw new InvalidDataException("书籍版本已失效，请重新打开。");
            using var request = new HttpRequestMessage(HttpMethod.Get, _resource);
            request.Headers.Range = new RangeHeaderValue(start, start is null ? count : end);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            request.Headers.IfRange = _validator;
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.OK && _total is null)
                throw new BookRangeUnavailableException("服务器不支持分段读取，需明确改用完整下载。");
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                if (_total is not null) _invalidated = true;
                throw new InvalidDataException($"分段读取要求 HTTP 206，实际为 {(int)response.StatusCode}。");
            }
            if (response.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Range 响应不能使用传输内容压缩。");
            var range = response.Content.Headers.ContentRange;
            if (range is not { Unit: "bytes", From: { } actualStart, To: { } actualEnd, Length: { } total }
                || total is <= 0 or > BookLimits.MaxBookBytes)
                throw new InvalidDataException("Content-Range 缺失、格式错误或总长度超限。");
            var expectedStart = start ?? Math.Max(0, total - count);
            var expectedEnd = end ?? total - 1;
            if (actualStart != expectedStart || actualEnd != expectedEnd || actualStart > actualEnd || actualEnd >= total)
                throw new InvalidDataException("服务器返回了不同于请求的字节范围。");
            var version = GetValidator(response);
            if (_total is not null && (_total != total || _validator?.ToString() != version?.ToString()))
            {
                _invalidated = true;
                throw new InvalidDataException("书籍的长度或版本已发生变化，请重新打开。");
            }
            if (version is null) throw new BookRangeUnavailableException("服务器没有稳定版本标记，不能安全拼接分段；需明确改用完整下载。");

            // 只有正文精确读完才提交会话版本；取消/截断不能把不完整片段当作成功快照。
            var expectedLength = checked((int)(actualEnd - actualStart + 1));
            if (response.Content.Headers.ContentLength is { } declaredLength && declaredLength != expectedLength)
                throw new InvalidDataException("Content-Length 与 Content-Range 不一致。");
            var bytes = new byte[expectedLength];
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await input.ReadExactlyAsync(bytes, token);
            var extra = new byte[1];
            if (await input.ReadAsync(extra, token) != 0) throw new InvalidDataException("Range 正文超过请求范围。");
            token.ThrowIfCancellationRequested();
            _total = total;
            _validator = version;
            return new BookByteRange { Bytes = bytes, Start = actualStart, Total = total };
        }
        finally { _gate.Release(); }
    }

    /// <summary>优先使用强 ETag，否则使用 Last-Modified；弱 ETag 不足以保证字节等价。</summary>
    /// <param name="response">当前 206 响应。</param>
    /// <returns>可用的 If-Range 条件，完全缺少可靠标记时返回 null。</returns>
    private static RangeConditionHeaderValue? GetValidator(HttpResponseMessage response)
    {
        if (response.Headers.ETag is { IsWeak: false } etag) return new RangeConditionHeaderValue(etag);
        return response.Content.Headers.LastModified is { } modified ? new RangeConditionHeaderValue(modified) : null;
    }

    /// <summary>取消当前请求，等待读取收尾后释放客户端；重复关闭无额外副作用。</summary>
    /// <returns>所有网络资源已关闭时完成；取消对读取调用方以异常可见。</returns>
    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            _client.Dispose();
        }
        finally { _gate.Release(); }
    }
}
