using System.Globalization;

namespace Vela.Core;

public enum CatalogMediaType { Movie, Tv }

/// <summary>TMDB 目录条目。目录条目不是库条目：它只描述一部作品，是否在某台服务器上有资源需另行按 provider id 精确匹配。</summary>
public sealed record CatalogTitle
{
    public required int TmdbId { get; init; }
    public required CatalogMediaType MediaType { get; init; }
    public required string Title { get; init; }
    public string? OriginalTitle { get; init; }
    public string? Overview { get; init; }
    /// <summary>TMDB 图片相对路径，例如 <c>/abc.jpg</c>；用 <see cref="CatalogImage.Url"/> 拼完整地址。</summary>
    public string? PosterPath { get; init; }
    public string? BackdropPath { get; init; }
    /// <summary>上映 / 首播日期，<c>yyyy-MM-dd</c>。</summary>
    public string? Date { get; init; }
    public double? VoteAverage { get; init; }
    public IReadOnlyList<int> GenreIds { get; init; } = [];

    /// <summary>跨类型唯一：TMDB 的电影与剧集 id 空间独立。</summary>
    public string Id => $"{MediaType.ApiName()}/{TmdbId}";

    public int? Year => Date is { Length: >= 4 } && int.TryParse(Date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
        ? year
        : null;
}

/// <summary>TMDB 图片尺寸。</summary>
public enum CatalogImageSize { Poster, PosterLarge, Backdrop, Profile, Original }

/// <summary>TMDB 图片地址。</summary>
public static class CatalogImage
{
    /// <returns>路径为空或不是以 <c>/</c> 开头的相对路径时为 null。</returns>
    public static Uri? Url(string? path, CatalogImageSize size)
    {
        if (path is null || !path.StartsWith('/')) return null;
        var segment = size switch
        {
            CatalogImageSize.Poster => "w342",
            CatalogImageSize.PosterLarge => "w500",
            CatalogImageSize.Backdrop => "w1280",
            CatalogImageSize.Profile => "w185",
            CatalogImageSize.Original => "original",
            _ => throw new ArgumentOutOfRangeException(nameof(size))
        };
        return new Uri($"https://image.tmdb.org/t/p/{segment}{path}");
    }
}

public enum CatalogCategory { Recommended, Movies, Series, Animation }

/// <summary>发现页分区。</summary>
public enum CatalogShelf
{
    Day, Week,
    PopularMovies, TopMovies, NowPlaying, Upcoming, RecentTop, Classics,
    PopularTV, TopTV, AiringToday, OnAir, NewTV,
    AnimationMovies, AnimationTV, AnimationTop
}

public static class CatalogExtensions
{
    /// <summary>TMDB 接口路径中的类型名（<c>movie</c> / <c>tv</c>）。</summary>
    public static string ApiName(this CatalogMediaType type) => type == CatalogMediaType.Movie ? "movie" : "tv";

    public static string Title(this CatalogCategory category) => category switch
    {
        CatalogCategory.Recommended => "推荐",
        CatalogCategory.Movies => "电影",
        CatalogCategory.Series => "剧集",
        CatalogCategory.Animation => "动画",
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    public static IReadOnlyList<CatalogShelf> Shelves(this CatalogCategory category) =>
        [.. Enum.GetValues<CatalogShelf>().Where(shelf => shelf.Category() == category)];

    public static CatalogCategory Category(this CatalogShelf shelf) => shelf switch
    {
        CatalogShelf.Day or CatalogShelf.Week => CatalogCategory.Recommended,
        CatalogShelf.PopularMovies or CatalogShelf.TopMovies or CatalogShelf.NowPlaying or CatalogShelf.Upcoming
            or CatalogShelf.RecentTop or CatalogShelf.Classics => CatalogCategory.Movies,
        CatalogShelf.PopularTV or CatalogShelf.TopTV or CatalogShelf.AiringToday or CatalogShelf.OnAir
            or CatalogShelf.NewTV => CatalogCategory.Series,
        _ => CatalogCategory.Animation
    };

    /// <summary>条目类型；null 表示电影与剧集混合（趋势榜）。</summary>
    public static CatalogMediaType? MediaType(this CatalogShelf shelf) => shelf switch
    {
        CatalogShelf.Day or CatalogShelf.Week => null,
        CatalogShelf.PopularMovies or CatalogShelf.TopMovies or CatalogShelf.NowPlaying or CatalogShelf.Upcoming
            or CatalogShelf.RecentTop or CatalogShelf.Classics or CatalogShelf.AnimationMovies => CatalogMediaType.Movie,
        _ => CatalogMediaType.Tv
    };

    public static string Title(this CatalogShelf shelf) => shelf switch
    {
        CatalogShelf.Day => "今日趋势",
        CatalogShelf.Week => "本周趋势",
        CatalogShelf.PopularMovies => "热门电影",
        CatalogShelf.TopMovies => "高分电影",
        CatalogShelf.NowPlaying => "正在上映",
        CatalogShelf.Upcoming => "即将上映",
        CatalogShelf.RecentTop => "近年高分",
        CatalogShelf.Classics => "经典电影",
        CatalogShelf.PopularTV => "热门剧集",
        CatalogShelf.TopTV => "高分剧集",
        CatalogShelf.AiringToday => "今日播出",
        CatalogShelf.OnAir => "正在播出",
        CatalogShelf.NewTV => "新剧",
        CatalogShelf.AnimationMovies => "动画电影",
        CatalogShelf.AnimationTV => "热门动画",
        CatalogShelf.AnimationTop => "高分动画",
        _ => throw new ArgumentOutOfRangeException(nameof(shelf))
    };

    /// <summary>趋势榜与按日期的榜单不支持筛选（TMDB 对应接口没有筛选参数）。</summary>
    public static bool IsFilterable(this CatalogShelf shelf) =>
        shelf is not (CatalogShelf.Day or CatalogShelf.Week or CatalogShelf.NowPlaying or CatalogShelf.Upcoming);

    public static string Title(this CatalogSort sort) => sort switch
    {
        CatalogSort.Popularity => "热度",
        CatalogSort.Rating => "评分",
        CatalogSort.Newest => "最新",
        _ => throw new ArgumentOutOfRangeException(nameof(sort))
    };
}

public enum CatalogSort { Popularity, Rating, Newest }

/// <summary>「查看全部」的筛选条件；全部为空表示使用分区默认排序。</summary>
public sealed record CatalogFilter(int? GenreId = null, int? Year = null, CatalogSort? Sort = null)
{
    public bool IsEmpty => GenreId is null && Year is null && Sort is null;
}

/// <summary>分区 + 筛选 → TMDB 接口路径与参数。</summary>
public sealed class CatalogRequest
{
    /// <summary>TMDB 动画类型 id。</summary>
    public const int AnimationGenreId = 16;
    /// <summary>按评分排序时的最少投票数，过滤只有几票的条目。</summary>
    internal const string RatingVoteFloor = "300";

    /// <summary>相对 TMDB API v3 根的路径，不带前导 <c>/</c>。</summary>
    public string Path { get; }
    public IReadOnlyDictionary<string, string> Parameters { get; }

    private CatalogRequest(string path, Dictionary<string, string> parameters)
    {
        Path = path;
        Parameters = parameters;
    }

    /// <param name="page">页码，限制在 TMDB 允许的 1–500。</param>
    /// <param name="today">相对日期的基准；null 为当前时间。日期按 UTC 日历计算。</param>
    public static CatalogRequest Make(CatalogShelf shelf, CatalogFilter? filter = null, int page = 1, DateTimeOffset? today = null)
    {
        var (path, parameters) = Base(shelf, (today ?? DateTimeOffset.UtcNow).UtcDateTime);
        if (shelf.IsFilterable() && filter is { IsEmpty: false } && shelf.MediaType() is { } type)
        {
            (path, parameters) = Discover(path, parameters, type, filter);
        }
        parameters["page"] = Math.Clamp(page, 1, 500).ToString(CultureInfo.InvariantCulture);
        return new CatalogRequest(path, parameters);
    }

    private static (string Path, Dictionary<string, string> Parameters) Base(CatalogShelf shelf, DateTime today)
    {
        static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var animation = AnimationGenreId.ToString(CultureInfo.InvariantCulture);
        return shelf switch
        {
            CatalogShelf.Day => ("trending/all/day", []),
            CatalogShelf.Week => ("trending/all/week", []),
            CatalogShelf.PopularMovies => ("movie/popular", []),
            CatalogShelf.TopMovies => ("movie/top_rated", []),
            CatalogShelf.NowPlaying => ("movie/now_playing", []),
            CatalogShelf.Upcoming => ("movie/upcoming", []),
            CatalogShelf.RecentTop => ("discover/movie", new()
            {
                ["sort_by"] = "vote_average.desc", ["vote_count.gte"] = RatingVoteFloor,
                ["primary_release_date.gte"] = Day(today.AddYears(-3))
            }),
            CatalogShelf.Classics => ("discover/movie", new()
            {
                ["sort_by"] = "vote_average.desc", ["vote_count.gte"] = "2000", ["primary_release_date.lte"] = "1999-12-31"
            }),
            CatalogShelf.PopularTV => ("tv/popular", []),
            CatalogShelf.TopTV => ("tv/top_rated", []),
            CatalogShelf.AiringToday => ("tv/airing_today", []),
            CatalogShelf.OnAir => ("tv/on_the_air", []),
            CatalogShelf.NewTV => ("discover/tv", new()
            {
                ["sort_by"] = "popularity.desc", ["vote_count.gte"] = "20", ["first_air_date.gte"] = Day(today.AddMonths(-3))
            }),
            CatalogShelf.AnimationMovies => ("discover/movie", new() { ["sort_by"] = "popularity.desc", ["with_genres"] = animation }),
            CatalogShelf.AnimationTV => ("discover/tv", new() { ["sort_by"] = "popularity.desc", ["with_genres"] = animation }),
            CatalogShelf.AnimationTop => ("discover/tv", new()
            {
                ["sort_by"] = "vote_average.desc", ["vote_count.gte"] = RatingVoteFloor, ["with_genres"] = animation
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(shelf))
        };
    }

    /// <summary>带筛选时统一走 discover 接口：保留分区原有的 discover 条件，榜单类分区换算成等价排序。</summary>
    private static (string Path, Dictionary<string, string> Parameters) Discover(
        string basePath, Dictionary<string, string> baseParameters, CatalogMediaType type, CatalogFilter filter)
    {
        var parameters = basePath.StartsWith("discover/", StringComparison.Ordinal) ? baseParameters : [];
        if (!parameters.ContainsKey("sort_by"))
        {
            parameters["sort_by"] = basePath.EndsWith("top_rated", StringComparison.Ordinal) ? "vote_average.desc" : "popularity.desc";
        }
        if (filter.Sort is { } sort)
        {
            parameters["sort_by"] = sort switch
            {
                CatalogSort.Popularity => "popularity.desc",
                CatalogSort.Rating => "vote_average.desc",
                _ => type == CatalogMediaType.Movie ? "primary_release_date.desc" : "first_air_date.desc"
            };
        }
        if (parameters["sort_by"] == "vote_average.desc") parameters.TryAdd("vote_count.gte", RatingVoteFloor);
        if (filter.GenreId is { } genre)
        {
            // 动画分区再选类型时两者同时满足。
            var existing = parameters.TryGetValue("with_genres", out var value) ? value + "," : "";
            parameters["with_genres"] = existing + genre.ToString(CultureInfo.InvariantCulture);
        }
        if (filter.Year is { } year)
        {
            parameters[type == CatalogMediaType.Movie ? "primary_release_year" : "first_air_date_year"] =
                year.ToString(CultureInfo.InvariantCulture);
        }
        return ($"discover/{type.ApiName()}", parameters);
    }
}

/// <summary>
/// 目录条目的身份：TMDB id（必有）+ IMDb id（可选）。用于在服务器库中找同一作品。
/// 只认 provider id，不比较标题：同名作品很多，标题相似不能作为可播放的依据。
/// </summary>
public sealed record CatalogIdentity
{
    public CatalogMediaType MediaType { get; }
    public int TmdbId { get; }
    /// <summary>空字符串归一为 null。</summary>
    public string? ImdbId { get; }

    public CatalogIdentity(CatalogMediaType mediaType, int tmdbId, string? imdbId = null)
    {
        MediaType = mediaType;
        TmdbId = tmdbId;
        ImdbId = string.IsNullOrEmpty(imdbId) ? null : imdbId;
    }

    /// <summary>发给服务器的 <c>AnyProviderIdEquals</c> 值，例如 <c>Tmdb.123</c>、<c>Imdb.tt456</c>。</summary>
    public IReadOnlyList<string> ProviderQuery =>
        ImdbId is null ? [$"Tmdb.{TmdbId}"] : [$"Tmdb.{TmdbId}", $"Imdb.{ImdbId}"];

    /// <summary>服务器可能忽略过滤参数，返回结果需逐条核对类型与 provider id。</summary>
    public bool Matches(MediaItem item)
    {
        var expectedKind = MediaType == CatalogMediaType.Movie ? MediaItemKind.Movie : MediaItemKind.Series;
        if (item.Kind != expectedKind) return false;
        if (item.ProviderIds.TryGetValue("tmdb", out var tmdb) && tmdb == TmdbId.ToString(CultureInfo.InvariantCulture)) return true;
        return ImdbId is not null && item.ProviderIds.TryGetValue("imdb", out var imdb)
            && string.Equals(imdb, ImdbId, StringComparison.OrdinalIgnoreCase);
    }
}
