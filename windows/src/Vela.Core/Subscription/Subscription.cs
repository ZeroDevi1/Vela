using System.Globalization;

namespace Vela.Core;

/// <summary>MoviePilot 的一条订阅。订阅列表每次从服务端读取，客户端不缓存第二份真相源。</summary>
public sealed record SubscriptionRecord
{
    /// <summary>MoviePilot 订阅行 id；删除按行 id，避免电影 / 剧集 TMDB id 空间冲突。</summary>
    public required int Id { get; init; }
    public required string Name { get; init; }
    public Uri? PosterUrl { get; init; }
    public CatalogMediaType? MediaType { get; init; }
    /// <summary>剧集订阅的季号；电影为 null。</summary>
    public int? Season { get; init; }
    public int? TmdbId { get; init; }
    public string? Year { get; init; }
    /// <summary>MoviePilot 状态：<c>N</c> 新建、<c>R</c> 订阅中、<c>P</c> 待定、<c>S</c> 暂停等。</summary>
    public string? State { get; init; }
    public int? TotalEpisodes { get; init; }
    /// <summary>尚缺集数（MoviePilot <c>lack_episode</c>）。</summary>
    public int? LackEpisodes { get; init; }
    public string? EpisodeGroup { get; init; }

    /// <summary>对应的目录条目（有 TMDB 身份时）；用于进入目录详情与匹配库资源。</summary>
    public CatalogTitle? CatalogTitle => TmdbId is { } tmdbId && MediaType is { } mediaType
        ? new CatalogTitle { TmdbId = tmdbId, MediaType = mediaType, Title = Name, Date = Year is null ? null : $"{Year}-01-01" }
        : null;

    /// <summary>状态的显示文字；未知状态原样显示，缺失为空串。</summary>
    public string StateText => State switch
    {
        "N" => "新建",
        "R" => "订阅中",
        "P" => "待定",
        "S" => "已暂停",
        _ => State ?? ""
    };

    /// <summary>MoviePilot 用中文类型名；无法识别时为 null。</summary>
    public static CatalogMediaType? MediaTypeFromMoviePilot(string? raw) => raw switch
    {
        "电影" or "movie" => CatalogMediaType.Movie,
        "电视剧" or "tv" => CatalogMediaType.Tv,
        _ => null
    };
}

/// <summary>日历中的一条：某部作品在某天播出 / 上映。</summary>
public sealed record CalendarEntry
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? OriginalTitle { get; init; }
    public Uri? PosterUrl { get; init; }
    /// <summary>播出日（当地日历日）。</summary>
    public required DateOnly Date { get; init; }
    public CatalogTitle? Catalog { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public string? EpisodeName { get; init; }
    /// <summary>Bangumi 条目页等外部地址。</summary>
    public Uri? SourceUrl { get; init; }

    /// <summary>「S01E05 · 标题」；电影 / Bangumi 条目为 null。</summary>
    public string? EpisodeLabel
    {
        get
        {
            if (Episode is not { } episode) return null;
            var code = (Season is { } season ? $"S{season:00}" : "") + $"E{episode:00}";
            return EpisodeName is null ? code : $"{code} · {EpisodeName}";
        }
    }
}

/// <param name="Source">「MoviePilot」或「Bangumi」。</param>
/// <param name="Warning">部分失败或回退时的说明。</param>
public sealed record CalendarFeed(string Source, IReadOnlyList<CalendarEntry> Entries, string? Warning = null);

/// <summary>日历的日期规则。日期一律是当地日历日（<see cref="DateOnly"/>），与时区换算无关。</summary>
public static class CalendarRules
{
    /// <summary>MoviePilot 日历展示窗口：过去 7 天到未来 30 天。</summary>
    public const int PastDays = 7;
    public const int FutureDays = 30;

    /// <summary>解析 <c>yyyy-MM-dd</c>（可带时间部分）为日历日；格式不符为 null。</summary>
    public static DateOnly? Day(string? raw)
    {
        if (raw is not { Length: >= 10 }) return null;
        return DateOnly.TryParseExact(raw.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;
    }

    public static bool IsInWindow(DateOnly date, DateOnly today) =>
        date >= today.AddDays(-PastDays) && date <= today.AddDays(FutureDays);

    /// <summary>Bangumi 公开日历只给星期（1 = 周一 … 7 = 周日）：映射到从今天起的 7 天内，不伪造过去的播出历史。</summary>
    /// <returns>星期超出 1–7 时为 null。</returns>
    public static DateOnly? NextDate(int bangumiWeekday, DateOnly today)
    {
        if (bangumiWeekday is < 1 or > 7) return null;
        // DayOfWeek：0 = 周日 … 6 = 周六；换算为 1 = 周一 … 7 = 周日。
        var todayWeekday = ((int)today.DayOfWeek + 6) % 7 + 1;
        return today.AddDays((bangumiWeekday - todayWeekday + 7) % 7);
    }
}
