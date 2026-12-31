using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Data;

/// <summary>
/// 本地回环 HTTP Range 代理：把可随机读取的远程（或本地）ISO 镜像按 <see cref="IsoDiscParser"/> 解析出的主片
/// <c>.m2ts</c> / <c>.vob</c> 字节区间透出为标准可 seek 流，供 mpv 无损直放与任意拖拽。
/// </summary>
public sealed class IsoHttpProxy : IDisposable
{
    private const int StreamBufferSize = 64 * 1024;
    private const int ProbeBlockSize = 64 * 1024;
    private const int ProbeCacheBlocks = 64;

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly TcpListener _listener;
    private readonly string _tokenPath;
    private readonly IsoResolvedStream _stream;
    private readonly IUpstreamBackend _backend;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    public Uri PlaybackUrl { get; }
    public string Container => _stream.Container;
    public string MimeType => _stream.MimeType;
    public double? DurationSeconds => _stream.DurationSeconds;
    public long TotalLength => _stream.TotalLength;

    private IsoHttpProxy(TcpListener listener, string tokenPath, IsoResolvedStream stream, IUpstreamBackend backend)
    {
        _listener = listener;
        _tokenPath = tokenPath;
        _stream = stream;
        _backend = backend;
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        PlaybackUrl = new Uri($"http://127.0.0.1:{port}{tokenPath}");
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>
    /// 探测并解析 ISO 镜像，成功时启动本地 127.0.0.1 HTTP Range 代理；
    /// 不支持 Range、非标准 ISO 或已加密原盘时返回 null，交由调用方回退到服务器转码。
    /// </summary>
    public static async Task<IsoHttpProxy?> TryOpenAsync(
        Uri isoUrl, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var backend = await OpenBackendAsync(isoUrl, headers, cancellationToken).ConfigureAwait(false);
            if (backend is null) return null;

            var resolved = await IsoDiscParser.ParseAsync(new BlockCachedSource(backend), cancellationToken).ConfigureAwait(false);
            if (resolved is null)
            {
                backend.Dispose();
                return null;
            }
            cancellationToken.ThrowIfCancellationRequested();

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(32);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var tokenPath = $"/{token}/main.{resolved.Container}";
            return new IsoHttpProxy(listener, tokenPath, resolved, backend);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var netStream = client.GetStream();
                var headerText = await ReadHttpHeaderAsync(netStream, _cts.Token).ConfigureAwait(false);
                if (headerText is null) return;

                var lines = headerText.Split("\r\n");
                if (lines.Length == 0) return;
                var parts = lines[0].Split(' ');
                if (parts.Length < 2)
                {
                    await WriteSimpleResponseAsync(netStream, 400, "Bad Request", _cts.Token).ConfigureAwait(false);
                    return;
                }
                var method = parts[0].ToUpperInvariant();
                var targetPath = parts[1].Split('?', 2)[0];
                if (!string.Equals(targetPath, _tokenPath, StringComparison.Ordinal))
                {
                    await WriteSimpleResponseAsync(netStream, 404, "Not Found", _cts.Token).ConfigureAwait(false);
                    return;
                }
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteSimpleResponseAsync(netStream, 405, "Method Not Allowed", _cts.Token).ConfigureAwait(false);
                    return;
                }

                string? rangeHeader = null;
                for (var i = 1; i < lines.Length; i++)
                {
                    var colon = lines[i].IndexOf(':');
                    if (colon > 0 && lines[i][..colon].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase))
                    {
                        rangeHeader = lines[i][(colon + 1)..].Trim();
                        break;
                    }
                }

                var range = ParseRangeHeader(rangeHeader, _stream.TotalLength);
                if (range is null)
                {
                    var text = $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{_stream.TotalLength}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await netStream.WriteAsync(Encoding.ASCII.GetBytes(text), _cts.Token).ConfigureAwait(false);
                    return;
                }

                var (start, end, isPartial) = range.Value;
                var contentLength = end - start + 1;
                var sb = new StringBuilder();
                sb.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: ").Append(_stream.MimeType).Append("\r\n");
                sb.Append("Accept-Ranges: bytes\r\n");
                sb.Append("Content-Length: ").Append(contentLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                if (isPartial)
                {
                    sb.Append("Content-Range: bytes ").Append(start.ToString(CultureInfo.InvariantCulture))
                        .Append('-').Append(end.ToString(CultureInfo.InvariantCulture))
                        .Append('/').Append(_stream.TotalLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                }
                sb.Append("Connection: close\r\n\r\n");
                await netStream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), _cts.Token).ConfigureAwait(false);

                if (method == "HEAD") return;
                await StreamVirtualRangeAsync(start, contentLength, netStream, _cts.Token).ConfigureAwait(false);
                await netStream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 播放器快速拖拽时会主动断开旧连接，忽略即可。
            }
        }
    }

    private async Task StreamVirtualRangeAsync(long virtualStart, long length, Stream output, CancellationToken cancellationToken)
    {
        var remaining = length;
        var cursor = virtualStart;
        var extentIndex = FindExtentIndex(cursor);
        var buffer = new byte[StreamBufferSize];

        while (remaining > 0 && extentIndex < _stream.Extents.Count && !cancellationToken.IsCancellationRequested)
        {
            var extent = _stream.Extents[extentIndex];
            var offsetInside = cursor - extent.VirtualOffset;
            if (offsetInside < 0 || offsetInside >= extent.Length)
            {
                extentIndex++;
                continue;
            }
            var chunkLen = Math.Min(remaining, extent.Length - offsetInside);
            var isoStart = extent.IsoOffset + offsetInside;
            var isoEnd = isoStart + chunkLen - 1;
            await _backend.StreamRangeAsync(isoStart, isoEnd, buffer, output, cancellationToken).ConfigureAwait(false);
            cursor += chunkLen;
            remaining -= chunkLen;
            extentIndex++;
        }
    }

    private int FindExtentIndex(long virtualOffset)
    {
        var low = 0;
        var high = _stream.Extents.Count - 1;
        while (low <= high)
        {
            var mid = (low + high) >>> 1;
            var ext = _stream.Extents[mid];
            if (virtualOffset < ext.VirtualOffset) high = mid - 1;
            else if (virtualOffset >= ext.VirtualOffset + ext.Length) low = mid + 1;
            else return mid;
        }
        return _stream.Extents.Count;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }
        try { _listener.Stop(); }
        catch (SocketException) { }
        _backend.Dispose();
        _cts.Dispose();
    }

    // 上游后端

    private interface IUpstreamBackend : IDisposable
    {
        long TotalSize { get; }
        Task<byte[]> ReadExactAsync(long offset, int length, CancellationToken cancellationToken);
        Task StreamRangeAsync(long isoStart, long isoEnd, byte[] buffer, Stream output, CancellationToken cancellationToken);
    }

    private static async Task<IUpstreamBackend?> OpenBackendAsync(
        Uri isoUrl, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        if (isoUrl.IsFile)
        {
            var info = new FileInfo(isoUrl.LocalPath);
            return info.Exists && info.Length > 0 ? new LocalFileBackend(info.FullName, info.Length) : null;
        }
        if (isoUrl.Scheme is not ("http" or "https")) return null;

        using var request = new HttpRequestMessage(HttpMethod.Get, isoUrl);
        if (headers is not null)
        {
            foreach (var (key, value) in headers) request.Headers.TryAddWithoutValidation(key, value);
        }
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        request.Headers.Range = new RangeHeaderValue(0, 0);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await SharedHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent) return null;
        if (response.Content.Headers.ContentEncoding.Any(enc => !enc.Equals("identity", StringComparison.OrdinalIgnoreCase))) return null;
        var totalSize = response.Content.Headers.ContentRange?.Length;
        if (totalSize is not > 0) return null;
        var resolvedUrl = response.RequestMessage?.RequestUri ?? isoUrl;
        return new HttpBackend(isoUrl, resolvedUrl, headers ?? new Dictionary<string, string>(), totalSize.Value);
    }

    private sealed class HttpBackend(Uri originalUrl, Uri initialResolvedUrl, IReadOnlyDictionary<string, string> headers, long totalSize)
        : IUpstreamBackend
    {
        private Uri _resolvedUrl = initialResolvedUrl;
        public long TotalSize => totalSize;

        public async Task<byte[]> ReadExactAsync(long offset, int length, CancellationToken cancellationToken)
        {
            if (length <= 0 || offset < 0 || offset >= totalSize) return [];
            var end = Math.Min(offset + length - 1, totalSize - 1);
            var expected = (int)(end - offset + 1);
            using var response = await SendRangeAsync(offset, end, cancellationToken).ConfigureAwait(false);
            if (response is null) return [];
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var outBuf = new byte[expected];
            var totalRead = 0;
            while (totalRead < expected)
            {
                var n = await input.ReadAsync(outBuf.AsMemory(totalRead, expected - totalRead), cancellationToken).ConfigureAwait(false);
                if (n <= 0) break;
                totalRead += n;
            }
            return totalRead == expected ? outBuf : outBuf[..totalRead];
        }

        public async Task StreamRangeAsync(long isoStart, long isoEnd, byte[] buffer, Stream output, CancellationToken cancellationToken)
        {
            using var response = await SendRangeAsync(isoStart, isoEnd, cancellationToken).ConfigureAwait(false);
            if (response is null) throw new IOException("Upstream range failed");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var remaining = isoEnd - isoStart + 1;
            while (remaining > 0 && !cancellationToken.IsCancellationRequested)
            {
                var toRead = (int)Math.Min(remaining, buffer.Length);
                var read = await input.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                remaining -= read;
            }
        }

        private static readonly HashSet<string> AuthHeaderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Authorization",
            "X-Emby-Authorization",
            "X-Emby-Token",
            "X-MediaBrowser-Token"
        };

        private async Task<HttpResponseMessage?> SendRangeAsync(long start, long end, CancellationToken cancellationToken)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var target = Volatile.Read(ref _resolvedUrl);
                var usedResolved = !Equals(target, originalUrl);
                var isCrossHost = usedResolved
                    && (!string.Equals(originalUrl.Host, target.Host, StringComparison.OrdinalIgnoreCase) || originalUrl.Port != target.Port);
                using var req = new HttpRequestMessage(HttpMethod.Get, target);
                foreach (var (key, value) in headers)
                {
                    if (!isCrossHost || !AuthHeaderNames.Contains(key))
                    {
                        req.Headers.TryAddWithoutValidation(key, value);
                    }
                }
                req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                req.Headers.Range = new RangeHeaderValue(start, end);

                var response = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var code = (int)response.StatusCode;
                if (usedResolved && attempt == 0 && code is 401 or 403 or 410)
                {
                    response.Dispose();
                    Interlocked.CompareExchange(ref _resolvedUrl, originalUrl, target);
                    continue;
                }
                if (code != 206 && !(code == 200 && start == 0))
                {
                    response.Dispose();
                    return null;
                }
                if (response.RequestMessage?.RequestUri is { } finalUrl && finalUrl.Scheme is "http" or "https" && !Equals(finalUrl, originalUrl))
                {
                    Volatile.Write(ref _resolvedUrl, finalUrl);
                }
                return response;
            }
            return null;
        }

        public void Dispose() { }
    }

    private sealed class LocalFileBackend(string path, long totalSize) : IUpstreamBackend
    {
        public long TotalSize => totalSize;

        public async Task<byte[]> ReadExactAsync(long offset, int length, CancellationToken cancellationToken)
        {
            if (length <= 0 || offset < 0 || offset >= totalSize) return [];
            var toRead = (int)Math.Min(length, totalSize - offset);
            var outBuf = new byte[toRead];
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            fs.Seek(offset, SeekOrigin.Begin);
            var total = 0;
            while (total < toRead)
            {
                var n = await fs.ReadAsync(outBuf.AsMemory(total, toRead - total), cancellationToken).ConfigureAwait(false);
                if (n <= 0) break;
                total += n;
            }
            return total == toRead ? outBuf : outBuf[..total];
        }

        public async Task StreamRangeAsync(long isoStart, long isoEnd, byte[] buffer, Stream output, CancellationToken cancellationToken)
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, StreamBufferSize, useAsync: true);
            fs.Seek(isoStart, SeekOrigin.Begin);
            var remaining = isoEnd - isoStart + 1;
            while (remaining > 0 && !cancellationToken.IsCancellationRequested)
            {
                var toRead = (int)Math.Min(remaining, buffer.Length);
                var read = await fs.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                remaining -= read;
            }
        }

        public void Dispose() { }
    }

    private sealed class BlockCachedSource(IUpstreamBackend backend) : IIsoRandomAccessSource
    {
        private readonly Dictionary<long, byte[]> _cache = new(ProbeCacheBlocks);
        private readonly Queue<long> _order = new(ProbeCacheBlocks);

        public long TotalSize => backend.TotalSize;

        public async Task<byte[]> ReadAtAsync(long offset, int length, CancellationToken cancellationToken = default)
        {
            if (length <= 0 || offset < 0 || offset >= TotalSize) return [];
            var clamped = (int)Math.Min(length, TotalSize - offset);
            var result = new byte[clamped];
            var destPos = 0;
            var cursor = offset;
            while (destPos < clamped)
            {
                var blockIdx = cursor / ProbeBlockSize;
                var blockOff = (int)(cursor % ProbeBlockSize);
                if (!_cache.TryGetValue(blockIdx, out var block))
                {
                    block = await backend.ReadExactAsync(blockIdx * ProbeBlockSize, ProbeBlockSize, cancellationToken).ConfigureAwait(false);
                    if (block.Length > 0)
                    {
                        _cache[blockIdx] = block;
                        _order.Enqueue(blockIdx);
                        if (_order.Count > ProbeCacheBlocks) _cache.Remove(_order.Dequeue());
                    }
                }
                if (blockOff >= block.Length) break;
                var copyLen = Math.Min(clamped - destPos, block.Length - blockOff);
                Buffer.BlockCopy(block, blockOff, result, destPos, copyLen);
                destPos += copyLen;
                cursor += copyLen;
            }
            return destPos == clamped ? result : result[..destPos];
        }
    }

    // HTTP 请求解析辅助

    private static async Task<string?> ReadHttpHeaderAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var ms = new MemoryStream();
        while (ms.Length < 16_384)
        {
            var n = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (n <= 0) return null;
            ms.Write(buffer, 0, n);
            var text = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var idx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (idx >= 0) return text[..idx];
        }
        return null;
    }

    private static Task WriteSimpleResponseAsync(NetworkStream stream, int code, string reason, CancellationToken cancellationToken)
    {
        var text = $"HTTP/1.1 {code} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        return stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken).AsTask();
    }

    private static (long Start, long End, bool IsPartial)? ParseRangeHeader(string? header, long totalLength)
    {
        if (totalLength <= 0) return null;
        if (string.IsNullOrWhiteSpace(header)) return (0, totalLength - 1, false);
        var first = header.Split(',', 2)[0].Trim();
        if (!first.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = first[6..].Split('-', 2);
        if (parts.Length != 2) return null;
        var startStr = parts[0].Trim();
        var endStr = parts[1].Trim();
        if (startStr.Length == 0 && endStr.Length == 0) return null;
        if (startStr.Length == 0)
        {
            if (!long.TryParse(endStr, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0) return null;
            return (Math.Max(0, totalLength - suffix), totalLength - 1, true);
        }
        if (!long.TryParse(startStr, NumberStyles.None, CultureInfo.InvariantCulture, out var start) || start < 0 || start >= totalLength) return null;
        long end;
        if (endStr.Length == 0)
        {
            end = totalLength - 1;
        }
        else
        {
            if (!long.TryParse(endStr, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedEnd) || parsedEnd < start) return null;
            end = Math.Min(parsedEnd, totalLength - 1);
        }
        return (start, end, true);
    }
}
