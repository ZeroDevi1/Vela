namespace Vela.ContentProbe;

/// <summary>只能由宿主安全策略产生的 WebView 资源响应。</summary>
public sealed record BookWebResponse
{
    /// <summary>HTTP 状态码，成功为 200；拒绝/缺失不能伪装为空的成功响应。</summary>
    public required int StatusCode { get; init; }
    /// <summary>固定映射得到的 MIME 类型，不取自不可信文件中的声明。</summary>
    public required string ContentType { get; init; }
    /// <summary>有界资源字节；错误响应包含固定说明，不包含磁盘路径或 token。</summary>
    public required byte[] Content { get; init; }
}
