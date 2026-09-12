namespace Vela.Domain;

public enum SeerrDiscovery { Trending, PopularMovies, PopularSeries, UpcomingMovies, UpcomingSeries }

/// <summary>Seerr 目录身份与来源状态，不能将 TMDB ID 或可用标记直接用于媒体服务器播放。</summary>
public sealed record SeerrTitle(int TmdbId, CatalogMediaType MediaType, string Name, string Date, double? Rating,
    Uri? Poster, string Overview, int? MediaStatus, int? Status4K, bool Requested)
{
    public string Key => $"{MediaType}:{TmdbId}";
    public string Summary => $"{(MediaType == CatalogMediaType.Movie ? "电影" : "剧集")} · {(Date.Length > 0 ? Date : "日期未定")} · {(Rating is { } rating ? $"{rating:0.0} 分" : "评分未知")}";
    public string Availability => $"Seerr：{StatusLabel(MediaStatus)} · 4K：{StatusLabel(Status4K)}{(Requested ? " · 已请求" : "")}";
    private static string StatusLabel(int? status) => status switch
    {
        2 => "待处理", 3 => "处理中", 4 => "部分可用", 5 => "可用", 6 => "已屏蔽", 7 => "已删除", _ => "状态未知"
    };
}
/// <summary>来源分页；总页数缺失时不猜测下一页，Skipped 表示非影视或无有效身份的来源条目数。</summary>
public sealed record SeerrTitlePage(IReadOnlyList<SeerrTitle> Items, int Page, int? TotalPages, int? TotalResults, int Skipped)
{
    public bool HasNext => TotalPages is { } count && Page < count;
}
public sealed record SeerrSeason(int Number, int? Episodes, int? Status);
public sealed record SeerrPerson(int Id, string Name, string Role);
public sealed record SeerrTitleDetail(SeerrTitle Title, string OriginalName, string Tagline, int? RuntimeMinutes,
    IReadOnlyList<string> Genres, IReadOnlyList<string> Studios, IReadOnlyList<SeerrSeason> Seasons,
    IReadOnlyList<SeerrPerson> People, Uri? Backdrop);
