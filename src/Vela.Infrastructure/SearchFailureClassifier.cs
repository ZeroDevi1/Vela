using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>仅在来源隔离的 catch 内分类；调用方须先传播整轮取消，不能将其作为超时。</summary>
public static class SearchFailureClassifier
{
    /// <summary>只提取状态码或异常类型名，不读取异常消息或响应内容。</summary>
    public static SearchFailure Classify(Exception error) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => new(SearchFailureKind.Unauthorized),
        HttpRequestException { StatusCode: { } code } => new(SearchFailureKind.Http, (int)code),
        HttpRequestException => new(SearchFailureKind.Network),
        OperationCanceledException => new(SearchFailureKind.Timeout),
        System.Security.Cryptography.CryptographicException => new(SearchFailureKind.CredentialDecrypt),
        FileNotFoundException => new(SearchFailureKind.CredentialMissing),
        InvalidDataException => new(SearchFailureKind.InvalidData),
        _ => new(SearchFailureKind.Unknown, ExceptionType: error.GetType().Name)
    };
}
