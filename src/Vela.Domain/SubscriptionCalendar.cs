namespace Vela.Domain;

/// <summary>来源给出的播出日，不含时分或时区；不得视为入库、下载完成或已观看。</summary>
public sealed record SubscriptionCalendarEntry(string Key, string Title, DateOnly Date, CatalogIdentity Catalog,
    int? Season, int? Episode, string EpisodeName, string EpisodeGroup, IReadOnlyList<int> SubscriptionIds)
{
    public string Summary => $"{Date:yyyy-MM-dd} · {Date.ToDateTime(TimeOnly.MinValue):dddd}"
        + (Catalog.MediaType == CatalogMediaType.Tv ? $" · 第 {Season} 季 · {(Episode is { } episode ? $"第 {episode} 集" : "集号未知")}" : " · 电影上映")
        + (EpisodeName.Length > 0 ? " · " + EpisodeName : "");
}
public sealed record SubscriptionCalendarIssue(int SubscriptionId, string Title, string Message, bool Failed);
public sealed record SubscriptionCalendarFeed(DateOnly Today, int SubscriptionCount, IReadOnlyList<SubscriptionCalendarEntry> Entries, IReadOnlyList<SubscriptionCalendarIssue> Issues);
public enum SubscriptionCalendarRange { Today, Next7Days, Next30Days, Past7Days, SelectedDay }

public static class SubscriptionCalendarQuery
{
    /// <summary>未来窗口包含今天；过去一周不含今天。weekday 为 1=周一至 7=周日，null 不限制。</summary>
    public static IReadOnlyList<SubscriptionCalendarEntry> Apply(SubscriptionCalendarFeed feed, SubscriptionCalendarRange range, DateOnly selectedDay, int? weekday)
    {
        if (!Enum.IsDefined(range) || weekday is < 1 or > 7) throw new ArgumentException("日历筛选无效。");
        var start = range switch { SubscriptionCalendarRange.Past7Days => feed.Today.AddDays(-7), SubscriptionCalendarRange.SelectedDay => selectedDay, _ => feed.Today };
        var end = range switch { SubscriptionCalendarRange.Next7Days => feed.Today.AddDays(6), SubscriptionCalendarRange.Next30Days => feed.Today.AddDays(29), SubscriptionCalendarRange.Past7Days => feed.Today.AddDays(-1), _ => start };
        return feed.Entries.Where(entry => entry.Date >= start && entry.Date <= end && (weekday is null || ((int)entry.Date.DayOfWeek + 6) % 7 + 1 == weekday))
            .OrderBy(entry => entry.Date).ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Season).ThenBy(entry => entry.Episode).ToArray();
    }
}
