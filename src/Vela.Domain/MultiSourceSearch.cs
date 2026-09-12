namespace Vela.Domain;

/// <summary>目录源的单页结果；RawCount 是类型筛选前条数，错误不等同于成功空页。豆瓣绑定地址/用户名不含凭据。</summary>
public sealed record ExternalSearchPage(string Source, IReadOnlyList<CatalogTitle> Catalog, IReadOnlyList<DoubanTitle> Douban,
    int RawCount, bool HasNext, string? Error, Uri? ConnectionUri = null, string? ConnectionUser = null);

/// <summary>服务器与独立目录来源的一次搜索快照；null 外部来源表示未选择，而非请求失败。</summary>
public sealed record MultiSourceSearchPage(FederatedMediaPage Library, ExternalSearchPage? Tmdb, ExternalSearchPage? Douban, string? LibraryError = null);
