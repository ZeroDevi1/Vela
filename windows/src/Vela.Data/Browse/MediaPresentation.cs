using Vela.Core;

namespace Vela.Data;

/// <summary>海报角标：右上角未看集数或已看勾，右下角评分，左上角版本数。</summary>
/// <param name="VersionCount">大于 1 时显示「N 版本」。</param>
public sealed record PosterBadges(int? UnplayedCount = null, bool IsPlayed = false, double? Rating = null, int VersionCount = 1)
{
    /// <summary>剧集显示未看集数，其余显示已看勾；右下角社区评分。</summary>
    public static PosterBadges For(MediaItem item) => new(
        item.Kind == MediaItemKind.Series ? item.UnplayedItemCount : null,
        item.Kind != MediaItemKind.Series && item.IsPlayed,
        item.CommunityRating,
        item.VersionCount);

    /// <summary>未看集数的显示文字：超过 99 显示「99+」；没有未看集数时为 null。</summary>
    public string? UnplayedText => UnplayedCount is > 0 and var count ? (count > 99 ? "99+" : count.ToString()) : null;
}

/// <summary>卡片上的文字规则，各页面共用，保证同一条目在不同页面显示一致。</summary>
public static class MediaPresentation
{
    /// <summary>「S01 E05 - 英雄」；缺少季集号时为单集名；非单集为年份（没有年份为 null）。</summary>
    public static string? EpisodeSubtitle(MediaItem item)
    {
        if (item.Kind != MediaItemKind.Episode) return item.ProductionYear?.ToString();
        var parts = new List<string>();
        if (item.ParentIndexNumber is { } season) parts.Add($"S{season:00}");
        if (item.IndexNumber is { } episode) parts.Add($"E{episode:00}");
        return parts.Count == 0 ? item.Name : $"{string.Join(' ', parts)} - {item.Name}";
    }

    /// <summary>「剩余 15 分钟」「剩余 1 小时 5 分钟」；没有进度或已看完时为 null。不足 1 分钟按 1 分钟。</summary>
    public static string? RemainingCaption(MediaItem item)
    {
        if (item.PlaybackPositionTicks is not { } position || position <= 0) return null;
        if (item.RunTimeTicks is not { } total || total <= position) return null;
        var minutes = Math.Max(1, (int)Math.Round(Ticks.Seconds(total - position) / 60, MidpointRounding.AwayFromZero));
        return minutes >= 60 ? $"剩余 {minutes / 60} 小时 {minutes % 60} 分钟" : $"剩余 {minutes} 分钟";
    }

    /// <summary>海报卡的标题：单集、季显示所属剧名，其余显示自己的名称。</summary>
    public static string SeriesOrName(MediaItem item) => item.SeriesName ?? item.Name;

    /// <summary>集号（<c>S01E02</c>）或年份。</summary>
    public static string? LabelOrYear(MediaItem item) => item.EpisodeLabel ?? item.ProductionYear?.ToString();
}
