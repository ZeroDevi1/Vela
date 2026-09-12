using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Infrastructure;

/// <summary>磁盘上已提交的进度；TotalBytes 为 null 表示服务器没有提供总大小。</summary>
public sealed record DownloadTransferProgress(long DownloadedBytes, long? TotalBytes);

/// <summary>旧分片不可安全续传；调用方应提示用户明确选择重新开始，不自动覆盖已有文件。</summary>
public sealed class DownloadRestartRequiredException(string message) : IOException(message);

/// <summary>下载到独立任务目录，成功后才发布 media 文件。实例可并行处理不同目录；同一目录由文件锁排他保护。</summary>
/// <remarks>本层仅传输单个 HTTP 表示，不把 HLS 清单当作视频，也不拼接两个独立转码会话。
/// 不保存 URL/认证头；调用方负责重新验证账号、下载权限、版本并生成当前请求。不得用播放许可代替下载许可。</remarks>
public sealed class DownloadFileTransfer : IDisposable
{
    private readonly HttpClient _http;
    private sealed record Checkpoint(
        [property: JsonRequired] int Schema,
        [property: JsonRequired] string Identity,
        [property: JsonRequired] long Bytes,
        [property: JsonRequired] long? Total,
        [property: JsonRequired] string? ETag,
        [property: JsonRequired] bool Finished);

    /// <param name="handler">测试传输可注入；生产默认禁止重定向、Cookie 与自动解压，保留字节范围语义。</param>
    public DownloadFileTransfer(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>执行或恢复单个文件；取消/网络/磁盘失败保留已提交分片，成功返回无凭据的绝对本地路径。</summary>
    /// <param name="directory">调用方拥有的独立任务绝对目录，不能与其他文件共用；不接受重解析点。</param>
    /// <param name="representationIdentity">稳定的账号、用户、条目、版本、质量与轨道组合身份，不得包含令牌或 URL。磁盘只保存其 SHA256。</param>
    /// <param name="requestFactory">每次调用创建新的 GET 请求；本层接管并释放请求，禁止预设 Range/If-Range。</param>
    /// <param name="canResume">仅对字节表示稳定的来源设为 true；重新生成的转码来源通常为 false。</param>
    /// <param name="progress">在分片及检查点刷盘后通知；回调失败中止传输，不报告成功。</param>
    /// <param name="token">取消信号；每次 HTTP 读取另有五分钟无响应上限。</param>
    public async Task<string> RunAsync(string directory, string representationIdentity, Func<HttpRequestMessage> requestFactory,
        bool canResume, Action<DownloadTransferProgress>? progress, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(representationIdentity);
        ArgumentNullException.ThrowIfNull(requestFactory);
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("下载任务目录必须为绝对路径。", nameof(directory));
        token.ThrowIfCancellationRequested();
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        RejectLinks(directory);
        var partial = Path.Combine(directory, "media.partial");
        var completed = Path.Combine(directory, "media");
        var manifest = Path.Combine(directory, "transfer.json");
        var lockPath = Path.Combine(directory, "transfer.lock");
        foreach (var path in new[] { partial, completed, manifest, lockPath }) RejectLinks(path);
        using var exclusive = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(representationIdentity)));
        var checkpoint = await LoadAsync(manifest, token);
        if (checkpoint is not null && checkpoint.Identity != identity)
            throw new DownloadRestartRequiredException("下载身份已变化，请创建新的下载任务。");
        if (checkpoint?.Finished == true)
        {
            Publish(partial, completed, checkpoint.Bytes);
            progress?.Invoke(new(checkpoint.Bytes, checkpoint.Total));
            return completed;
        }
        if (File.Exists(completed)) throw new InvalidDataException("下载目录已有未确认的完成文件。");
        var offset = checkpoint?.Bytes ?? 0;
        if (File.Exists(partial))
        {
            var length = new FileInfo(partial).Length;
            if (checkpoint is null && length > 0 || length < offset)
                throw new DownloadRestartRequiredException("下载分片与记录不一致，请重新开始。");
            // 崩溃可能留下尚未提交到检查点的尾部，只从已刷盘的检查点恢复。
            if (length > offset)
            {
                using var recovery = new FileStream(partial, FileMode.Open, FileAccess.Write, FileShare.None);
                recovery.SetLength(offset); recovery.Flush(true);
            }
        }
        else if (offset > 0) throw new DownloadRestartRequiredException("下载分片已丢失，请重新开始。");
        if (offset > 0 && (!canResume || !IsStrongETag(checkpoint!.ETag)))
            throw new DownloadRestartRequiredException("此来源无法验证断点续传，请重新开始下载。");

        using var request = requestFactory();
        if (request.Method != HttpMethod.Get || request.Content is not null || request.RequestUri is not { IsAbsoluteUri: true } uri ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            request.Headers.Contains("Range") || request.Headers.Contains("If-Range") || request.Headers.Contains("Accept-Encoding"))
            throw new ArgumentException("下载请求必须是未预设范围和编码的 HTTP GET。");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(checkpoint!.ETag!));
        }
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token);
        if (offset > 0 && response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable)
            throw new DownloadRestartRequiredException("服务器无法续传旧分片或资源已变化，请重新开始。");
        if (response.StatusCode != (offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK))
            throw new HttpRequestException("服务器没有返回所需的下载响应。", null, response.StatusCode);
        if (response.Content.Headers.ContentEncoding.Any(x => !x.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("下载响应使用了不支持的内容编码。");
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) || mediaType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Equals("application/dash+xml", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("服务器返回了清单或文本，不能作为媒体下载完成。");
        var etag = response.Headers.ETag?.ToString();
        var total = response.Content.Headers.ContentLength;
        if (offset > 0)
        {
            var range = response.Content.Headers.ContentRange;
            if (range is null || range.Unit != "bytes" || range.From != offset || range.To is not { } end ||
                range.Length is not { } full || full <= offset || end != full - 1 ||
                total is { } size && size != full - offset || checkpoint!.Total is { } prior && prior != full ||
                !IsStrongETag(etag) || etag != checkpoint!.ETag)
                throw new DownloadRestartRequiredException("服务器续传范围或文件标识与旧分片不一致，请重新开始。");
            total = full;
        }
        else if (response.Content.Headers.ContentRange is not null)
            throw new InvalidDataException("完整下载响应意外包含分片范围。");
        checkpoint = new(1, identity, offset, total, IsStrongETag(etag) ? etag : null, false);
        await SaveAsync(manifest, checkpoint, token);
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using (var output = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 128 * 1024, true))
        {
            output.Position = offset;
            var bytes = offset;
            var timer = Stopwatch.StartNew();
            var buffer = new byte[128 * 1024];
            async Task CommitAsync(bool finished)
            {
                await output.FlushAsync(CancellationToken.None); output.Flush(true);
                var next = checkpoint with { Bytes = bytes, Finished = finished };
                await SaveAsync(manifest, next, CancellationToken.None);
                checkpoint = next;
            }
            try
            {
                progress?.Invoke(new(bytes, total));
                while (true)
                {
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readTimeout.CancelAfter(TimeSpan.FromMinutes(5));
                    var count = await input.ReadAsync(buffer, readTimeout.Token);
                    if (count == 0) break;
                    if (total is { } expected && count > expected - bytes) throw new InvalidDataException("下载响应超过声明的文件大小。");
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    bytes = checked(bytes + count);
                    if (timer.Elapsed >= TimeSpan.FromMilliseconds(1500))
                    {
                        await CommitAsync(false); progress?.Invoke(new(bytes, total)); timer.Restart();
                    }
                }
                token.ThrowIfCancellationRequested();
                if (total is { } expectedTotal && bytes != expectedTotal) throw new EndOfStreamException("下载响应提前结束，保留分片供恢复。");
                if (bytes == 0) throw new InvalidDataException("服务器返回空媒体文件。");
                await CommitAsync(true);
            }
            catch
            {
                // 只提交完整完成 WriteAsync 的前缀；失败写入可能留下额外尾部，恢复时按检查点截去。
                await CommitAsync(false);
                throw;
            }
        }
        Publish(partial, completed, checkpoint.Bytes);
        progress?.Invoke(new(checkpoint.Bytes, total));
        return completed;
    }

    private static bool IsStrongETag(string? value) => value is not null &&
        EntityTagHeaderValue.TryParse(value, out var tag) && !tag.IsWeak && tag.Tag != "*";

    private static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("下载任务路径不能经过链接或重解析点。");
        }
    }

    private static void Publish(string partial, string completed, long bytes)
    {
        var source = File.Exists(completed) ? completed : partial;
        if (!File.Exists(source) || new FileInfo(source).Length != bytes || bytes <= 0)
            throw new InvalidDataException("已完成下载的文件缺失或大小不一致。");
        if (source == partial) File.Move(partial, completed, false);
    }

    private static async Task<Checkpoint?> LoadAsync(string path, CancellationToken token)
    {
        byte[] bytes;
        try
        {
            if (new FileInfo(path).Length > 16 * 1024) throw new InvalidDataException("下载检查点过大。");
            bytes = await File.ReadAllBytesAsync(path, token);
        }
        catch (FileNotFoundException) { return null; }
        var value = JsonSerializer.Deserialize<Checkpoint>(bytes);
        if (value is null || value.Schema != 1 || value.Identity is null || value.Identity.Length != 64 || value.Bytes < 0 ||
            value.Total is < 0 || value.Total is { } total && value.Bytes > total ||
            value.ETag is not null && !IsStrongETag(value.ETag) ||
            value.Finished && (value.Bytes == 0 || value.Total is { } size && size != value.Bytes))
            throw new InvalidDataException("下载检查点无效，已保留原文件。");
        return value;
    }

    private static async Task SaveAsync(string path, Checkpoint checkpoint, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await JsonSerializer.SerializeAsync(file, checkpoint, cancellationToken: token);
                await file.FlushAsync(token); file.Flush(true);
            }
            token.ThrowIfCancellationRequested(); File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Dispose() => _http.Dispose();
}
