namespace Vela.Domain;

/// <summary>目录源的单页结果；RawCount 是类型筛选前条数，错误不等同于成功空页。豆瓣绑定地址/用户名不含凭据。</summary>
public sealed record ExternalSearchPage(string Source, IReadOnlyList<CatalogTitle> Catalog, IReadOnlyList<DoubanTitle> Douban,
    int RawCount, bool HasNext, string? Error, Uri? ConnectionUri = null, string? ConnectionUser = null)
{
    /// <summary>失败时的可选脱敏分类；成功或旧生产者未提供时为 null。</summary>
    public SearchFailure? Failure { get; init; }
}

/// <summary>服务器与独立目录来源的一次搜索快照；null 外部来源表示未选择，而非请求失败。</summary>
public sealed record MultiSourceSearchPage(FederatedMediaPage Library, ExternalSearchPage? Tmdb, ExternalSearchPage? Douban, string? LibraryError = null)
{
    /// <summary>账号列表整体读取失败的可选分类；逐账号错误仍位于 Library.Sources。</summary>
    public SearchFailure? LibraryFailure { get; init; }
}
