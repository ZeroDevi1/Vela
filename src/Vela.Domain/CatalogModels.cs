namespace Vela.Domain;

public enum CatalogMediaType { Movie, Tv }
public enum CatalogCategory { Recommended, Movies, Series, Animation }
public enum CatalogShelf
{
    Day, Week, PopularMovies, TopMovies, NowPlaying, Upcoming, RecentTop, Classics,
    PopularTv, TopTv, AiringToday, OnAir, NewTv, AnimationMovies, AnimationTv, AnimationTop
}
public enum CatalogSort { Default, Popularity, Rating, Date }

/// <summary>目录查询条件，不能包含库内条目或服务器用户 ID。</summary>
public sealed record CatalogFilter(int? Genre = null, int? Year = null, string Country = "", CatalogSort Sort = CatalogSort.Default);

public sealed record CatalogShelfInfo(CatalogShelf Shelf, string Name, CatalogCategory Category, CatalogMediaType? MediaType, bool Filterable = true)
{
    public static IReadOnlyList<CatalogShelfInfo> All { get; } = Array.AsReadOnly(new[]
    {
        new CatalogShelfInfo(CatalogShelf.Day, "今日趋势", CatalogCategory.Recommended, null, false),
        new(CatalogShelf.Week, "本周趋势", CatalogCategory.Recommended, null, false),
        new(CatalogShelf.PopularMovies, "热门电影", CatalogCategory.Movies, CatalogMediaType.Movie),
        new(CatalogShelf.TopMovies, "高分电影", CatalogCategory.Movies, CatalogMediaType.Movie),
        new(CatalogShelf.NowPlaying, "正在上映", CatalogCategory.Movies, CatalogMediaType.Movie, false),
        new(CatalogShelf.Upcoming, "即将上映", CatalogCategory.Movies, CatalogMediaType.Movie, false),
        new(CatalogShelf.RecentTop, "近期佳作", CatalogCategory.Movies, CatalogMediaType.Movie),
        new(CatalogShelf.Classics, "经典电影", CatalogCategory.Movies, CatalogMediaType.Movie),
        new(CatalogShelf.PopularTv, "热门剧集", CatalogCategory.Series, CatalogMediaType.Tv),
        new(CatalogShelf.TopTv, "高分剧集", CatalogCategory.Series, CatalogMediaType.Tv),
        new(CatalogShelf.AiringToday, "今日播出", CatalogCategory.Series, CatalogMediaType.Tv),
        new(CatalogShelf.OnAir, "未来七天播出", CatalogCategory.Series, CatalogMediaType.Tv),
        new(CatalogShelf.NewTv, "本季新剧", CatalogCategory.Series, CatalogMediaType.Tv),
        new(CatalogShelf.AnimationMovies, "动画电影", CatalogCategory.Animation, CatalogMediaType.Movie),
        new(CatalogShelf.AnimationTv, "动画剧集", CatalogCategory.Animation, CatalogMediaType.Tv),
        new(CatalogShelf.AnimationTop, "高分动画剧集", CatalogCategory.Animation, CatalogMediaType.Tv)
    });
    public override string ToString() => Name;
}

/// <summary>类型与 TMDB ID 共同标识目录作品；不包含可直接播放的服务器资源身份。</summary>
public sealed record CatalogTitle(int TmdbId, CatalogMediaType MediaType, string Name, string Overview, string Date,
    double? Rating, int VoteCount, Uri? Poster, IReadOnlyList<int> GenreIds)
{
    public string Key => $"{MediaType}:{TmdbId}";
    public string Summary => $"{(MediaType == CatalogMediaType.Movie ? "电影" : "剧集")} · {(Date.Length >= 4 ? Date[..4] : "日期未定")} · {(Rating is { } value && VoteCount > 0 ? $"{value:0.0} 分" : "暂无评分")}";
    public Uri Website => new($"https://www.themoviedb.org/{(MediaType == CatalogMediaType.Movie ? "movie" : "tv")}/{TmdbId}");
    public string? ImdbId { get; init; }
    public int? CollectionId { get; init; }
    public IReadOnlyList<CatalogGenre> Genres { get; init; } = [];
    public IReadOnlyList<CatalogTitle> Similar { get; init; } = [];
}
public sealed record CatalogGenre(int Id, string Name)
{
    public override string ToString() => Name;
}
public sealed record CatalogPage(IReadOnlyList<CatalogTitle> Items, int Page, int TotalPages);

/// <summary>TMDB 电影合集；成员保持来源顺序，不能作为库内播放队列使用。</summary>
public sealed record CatalogCollection(int Id, string Name, string Overview, IReadOnlyList<CatalogTitle> Items);
