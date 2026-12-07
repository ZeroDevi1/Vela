namespace Vela.Core;

/// <summary>媒体条目类型。</summary>
public enum MediaItemKind
{
    Movie, Series, Season, Episode, Video, MusicVideo,
    CollectionFolder, Folder, BoxSet, Playlist,
    Person, Audio, Other
}

/// <summary>服务器图片类型；<see cref="MediaImageKindExtensions.ApiName"/> 给出接口路径中的写法。</summary>
public enum MediaImageKind { Primary, Backdrop, Thumb, Logo }

public static class MediaItemKindExtensions
{
    /// <summary>可直接进入播放流程的条目类型。</summary>
    public static bool IsPlayable(this MediaItemKind kind) =>
        kind is MediaItemKind.Movie or MediaItemKind.Episode or MediaItemKind.Video or MediaItemKind.MusicVideo;
}

public static class MediaImageKindExtensions
{
    /// <summary>Jellyfin / Emby 图片接口使用的类型名，与枚举成员名一致。</summary>
    public static string ApiName(this MediaImageKind kind) => kind.ToString();
}

/// <summary>
/// 与后端无关的媒体条目。网络层把 Jellyfin / Emby 的 <c>BaseItemDto</c> 映射到这里，界面只依赖此模型。
/// 不可变；需要修改时用 <c>with</c> 生成副本。
/// </summary>
public sealed record MediaItem
{
    /// <summary>服务器内条目 id；跨服务器唯一性由 <see cref="ServerId"/> 保证。</summary>
    public required string Id { get; init; }
    /// <summary>所属 <see cref="SavedServer.Id"/>。</summary>
    public required string ServerId { get; init; }
    public required string Name { get; init; }
    public required MediaItemKind Kind { get; init; }
    public string? Overview { get; init; }
    public int? ProductionYear { get; init; }
    public string? SeriesId { get; init; }
    public string? SeriesName { get; init; }
    /// <summary>剧集集号。</summary>
    public int? IndexNumber { get; init; }
    /// <summary>剧集季号。</summary>
    public int? ParentIndexNumber { get; init; }
    /// <summary>总时长，单位为 Jellyfin tick（100 ns）。</summary>
    public long? RunTimeTicks { get; init; }
    /// <summary>已播放位置，单位为 tick。</summary>
    public long? PlaybackPositionTicks { get; init; }
    public bool IsPlayed { get; init; }
    public bool IsFavorite { get; init; }
    public double? CommunityRating { get; init; }
    public string? OfficialRating { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    /// <summary>图片类型 → 服务器图片 tag，用于构造可缓存的图片 URL。</summary>
    public IReadOnlyDictionary<MediaImageKind, string> ImageTags { get; init; } = new Dictionary<MediaImageKind, string>();
    public IReadOnlyList<string> BackdropImageTags { get; init; } = [];
    /// <summary>剧集没有自己的背景图时，回退到父级（剧）的图片。</summary>
    public string? ParentBackdropItemId { get; init; }
    public IReadOnlyList<string> ParentBackdropImageTags { get; init; } = [];
    /// <summary>TMDB / IMDb 等外部 id（键为小写，如 <c>tmdb</c>），跨服务器匹配同一作品时使用；不能用标题模糊匹配替代。</summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>();
    /// <summary>章节（含 Emby 片头 / 片尾标记）；列表接口不返回，只有单条目详情才有。</summary>
    public IReadOnlyList<MediaChapter> Chapters { get; init; } = [];
    /// <summary>剧集 / 季没有自己的 Logo 时，回退到所属剧的 Logo。</summary>
    public string? ParentLogoItemId { get; init; }
    public string? ParentLogoImageTag { get; init; }
    public string? SeasonId { get; init; }
    public DateTimeOffset? PremiereDate { get; init; }
    /// <summary>剧：季数；季：集数（服务器提供时）。</summary>
    public int? ChildCount { get; init; }
    /// <summary>剧 / 季内未看集数。</summary>
    public int? UnplayedItemCount { get; init; }
    /// <summary>媒体库类型（<c>movies</c> / <c>tvshows</c> / <c>boxsets</c> / <c>music</c> / <c>mixed</c> 等），只有媒体库条目才有。</summary>
    public string? CollectionType { get; init; }
    /// <summary>服务器已合并的版本数（Jellyfin <c>MediaSourceCount</c>）；单版本或服务器未提供时为 null。</summary>
    public int? MediaSourceCount { get; init; }
    /// <summary>客户端按 provider id 合并进来的其他条目（同一部电影的其他文件），见 <see cref="MediaItemMerger"/>。</summary>
    public IReadOnlyList<string> MergedItemIds { get; init; } = [];
    /// <summary>最近一次播放时间；跨服务器继续观看按它排序。</summary>
    public DateTimeOffset? LastPlayedAt { get; init; }
    /// <summary>服务器上的文件路径（单条目接口带 Path 字段时才有，普通用户可能为空）。</summary>
    public string? Path { get; init; }
    /// <summary>用户 / 刮削器标签；VR 识别会参考（例如 <c>vr180</c>、<c>sbs</c>）。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>服务器识别的 3D 格式（<c>HalfSideBySide</c> / <c>FullTopAndBottom</c> …）。</summary>
    public string? Video3DFormat { get; init; }
    /// <summary>多段文件（CD1 / CD2 …）的段数；单文件为 null。</summary>
    public int? PartCount { get; init; }

    /// <summary>可选版本总数：服务器合并的版本 + 客户端合并的条目。</summary>
    public int VersionCount => Math.Max(MediaSourceCount ?? 1, 1) + MergedItemIds.Count;

    /// <summary>已播放比例 0...1；缺少时长或进度时为 null，界面据此决定是否显示进度条。</summary>
    public double? PlayedFraction =>
        RunTimeTicks is > 0 and var total && PlaybackPositionTicks is > 0 and var position
            ? Math.Min(1, (double)position / total)
            : null;

    /// <summary>剧集显示为 <c>S01E02</c>，其余为 null。</summary>
    public string? EpisodeLabel
    {
        get
        {
            if (Kind != MediaItemKind.Episode || IndexNumber is not { } episode) return null;
            var season = ParentIndexNumber is { } number ? $"S{number:00}" : "";
            return $"{season}E{episode:00}";
        }
    }
}

/// <summary>Jellyfin / Emby 时间单位换算：1 tick = 100 ns。</summary>
public static class Ticks
{
    public const long PerSecond = 10_000_000;

    public static double Seconds(long ticks) => (double)ticks / PerSecond;

    public static long FromSeconds(double seconds) => (long)(seconds * PerSecond);
}
