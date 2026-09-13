namespace Vela.Domain;

/// <summary>一个独立账号的聚合结果；同服同用户的不同本地账号仍保持独立。</summary>
/// <param name="Account">结果所属账号，打开媒体时必须沿用该身份。</param>
/// <param name="Page">成功分页；失败为 null，不能冒充空结果。</param>
/// <param name="Error">脱敏错误；成功为 null。</param>
public sealed record FederatedSourcePage(ServerAccount Account, MediaPage? Page, string? Error)
{
    /// <summary>失败的可选结构化分类；旧生产者可不提供，界面此时仍显示 Error 原文。</summary>
    public SearchFailure? Failure { get; init; }
}

/// <summary>一次聚合查询的有序结果，包括成功空结果与失败源。</summary>
/// <param name="Sources">只包含用户选择的非私密账号，按保存列表顺序。</param>
public sealed record FederatedMediaPage(IReadOnlyList<FederatedSourcePage> Sources);
