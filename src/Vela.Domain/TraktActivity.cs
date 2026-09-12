namespace Vela.Domain;

public enum TraktActivityKind { History, Playback, Watching }
/// <summary>Trakt 本人活动快照；目录身份只属于电影或父剧集，不把单集 TMDB 编号作为剧集编号。</summary>
public sealed record TraktActivityEntry(string Key, string Title, TraktActivityKind Kind, CatalogIdentity? Catalog,
    int? Season, int? Episode, string EpisodeName, DateTimeOffset? Time, double? Progress)
{
    public string Summary => (Kind switch { TraktActivityKind.History => "已看历史", TraktActivityKind.Playback => "未看完", _ => "正在观看" })
        + (Season is { } season ? $" · 第 {season} 季" : "") + (Episode is { } episode ? $" · 第 {episode} 集" : "")
        + (EpisodeName.Length > 0 ? " · " + EpisodeName : "")
        + (Kind != TraktActivityKind.History ? Progress is { } progress ? $" · {progress:0.#}%" : " · 进度未知" : "")
        + (Time is { } time ? $" · {time.LocalDateTime:yyyy-MM-dd HH:mm}" : " · 时间未知");
}
public sealed record TraktActivityPage(TraktActivityKind Kind, int Page, IReadOnlyList<TraktActivityEntry> Entries, bool HasNext, int? TotalPages);
public sealed record TraktCommunityRating(double? Rating, int? Votes);
