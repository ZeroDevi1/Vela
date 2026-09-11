using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>从固定账号读取完整书籍到调用方临时流；不重定向、不接受部分响应，不提交不完整文件。</summary>
    /// <param name="item">已读取详情的 Book，格式必须为 epub、pdf、cbz、zip 或 txt。</param>
    /// <param name="output">调用方独占的可写临时流；失败时调用方必须丢弃文件，本方法不释放该流。</param>
    /// <param name="token">关闭阅读窗口或用户取消时中止。</param>
    /// <returns>完整写入的字节数；认证、格式、大小、空文件或长度不一致均抛异常。</returns>
    public async Task<long> ReadBookAsync(MediaItem item, Stream output, CancellationToken token)
    {
        if (item.Type != "Book" || item.Metadata.BookFormat is not ("epub" or "pdf" or "cbz" or "zip" or "txt"))
            throw new NotSupportedException("仅支持 EPUB、PDF、CBZ、ZIP 和 TXT 书籍。");
        if (!output.CanWrite) throw new ArgumentException("书籍目标不可写。", nameof(output));
        var limit = item.Metadata.BookFormat == "txt" ? 16L * 1024 * 1024 : 512L * 1024 * 1024;
        // 请求和响应均只使用当前客户端的认证，不把令牌传给书籍渲染器。
        using var request = new HttpRequestMessage(HttpMethod.Get, $"Items/{Segment(item.Id)}/File");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
            throw new HttpRequestException($"书籍读取失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        var length = response.Content.Headers.ContentLength;
        if (length is 0 || length > limit) throw new InvalidDataException("书籍为空或超过大小限制。");
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[64 * 1024];
        long received = 0;
        // 无长度的分块传输也逐块计数；完成之前文件只属于当前未完成的阅读操作。
        while (true)
        {
            var count = await input.ReadAsync(buffer, token);
            if (count == 0) break;
            received += count;
            if (received > limit) throw new InvalidDataException("书籍超过大小限制。");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        if (received == 0 || length is { } expected && received != expected)
            throw new InvalidDataException("书籍传输不完整。");
        token.ThrowIfCancellationRequested();
        return received;
    }
}
