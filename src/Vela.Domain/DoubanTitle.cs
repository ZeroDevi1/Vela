namespace Vela.Domain;

/// <summary>MoviePilot 返回的豆瓣资料；未知类型或身份不据名称推断，评分保留来源。</summary>
public sealed record DoubanTitle(string Id, string Title, string Overview, string Date, CatalogMediaType? MediaType,
    int? TmdbId, string? ImdbId, double? Rating)
{
    public Uri Website => new($"https://movie.douban.com/subject/{Id}/");
    public string Summary => $"{(MediaType == CatalogMediaType.Movie ? "电影" : MediaType == CatalogMediaType.Tv ? "剧集" : "类型未知")} · {Date} · 豆瓣 {(Rating is { } rating ? $"{rating:0.0} 分" : "暂无评分")}";
}
