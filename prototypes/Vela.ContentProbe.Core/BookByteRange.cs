namespace Vela.ContentProbe;

/// <summary>经过范围、版本和长度校验的连续文件字节。</summary>
public sealed record BookByteRange
{
    /// <summary>完整响应字节，长度等于已验证的 Content-Range 长度。</summary>
    public required byte[] Bytes { get; init; }
    /// <summary>该字节块在整个文件中的起始偏移，单位字节。</summary>
    public required long Start { get; init; }
    /// <summary>当前固定文件版本的总长度，单位字节。</summary>
    public required long Total { get; init; }
}

/// <summary>服务器无法提供可安全拼接的分段读取；调用方可明确选择完整下载，不能拼接本响应。</summary>
public sealed class BookRangeUnavailableException : IOException
{
    /// <summary>创建明确的能力错误，不伪装为成功的范围数据。</summary>
    /// <param name="message">不含凭据/URL 的原因。</param>
    public BookRangeUnavailableException(string message) : base(message) { }
}
