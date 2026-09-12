namespace Vela.Domain;

/// <summary>公开星期安排在基准日起七天内的下一次日期；不是已确认播出历史或季集进度。</summary>
public sealed record BangumiCalendarEntry(int SubjectId, string Title, string OriginalTitle, DateOnly Date)
{
    public Uri SourceUri => new($"https://bgm.tv/subject/{SubjectId}");
    public string Summary => $"{Date:yyyy-MM-dd} · {Date.ToDateTime(TimeOnly.MinValue):dddd} · 公开星期安排";
}
public sealed record BangumiCalendarFeed(DateOnly Today, IReadOnlyList<BangumiCalendarEntry> Entries, int SkippedRows);
