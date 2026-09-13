namespace Vela.Domain;

/// <summary>聚合来源的稳定失败分类；展示语言由界面决定。</summary>
public enum SearchFailureKind
{
    AccountList, PageLimit, TmdbMissing, MoviePilotDisabled, MoviePilotChanged,
    Unauthorized, Http, Network, Timeout, CredentialDecrypt, CredentialMissing, IdentityMismatch, InvalidData, Unknown
}

/// <summary>可本地化的脱敏错误元数据。仅失败时提供，不替代现有 Error 的成功/失败语义。</summary>
/// <param name="Kind">失败分类。</param>
/// <param name="HttpStatus">HTTP 失败的数字状态码；其他失败为 null。</param>
/// <param name="ExceptionType">未知失败的异常类型短名称；禁止传入 Message、URL、响应正文或凭据。</param>
public sealed record SearchFailure(SearchFailureKind Kind, int? HttpStatus = null, string? ExceptionType = null);
