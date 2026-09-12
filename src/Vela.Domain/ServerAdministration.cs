namespace Vela.Domain;

/// <summary>管理页系统字段白名单，不包含配置路径、密钥或完整原始服务器响应。</summary>
public sealed record ServerSystemInfo(string Id, string Name, string Version, string OperatingSystem, bool? HasUpdateAvailable);

/// <summary>服务器当前可见会话的只读快照；时长与位置为 100ns ticks，缺失保持 null。</summary>
public sealed record ServerSessionInfo(string Id, string UserName, string Client, string DeviceName, string ApplicationVersion,
    string RemoteEndPoint, string? MediaName, string SeriesName, long? DurationTicks, long? PositionTicks, bool? IsPaused, string PlayMethod, string MediaDetails)
{
    public string Title => $"{(UserName.Length > 0 ? UserName : "未知用户")} · {(DeviceName.Length > 0 ? DeviceName : "未知设备")}";
    public string ClientSummary => $"{Client} {ApplicationVersion}".Trim() + (RemoteEndPoint.Length > 0 ? $" · {RemoteEndPoint}" : "");
    public string PlaybackSummary => MediaName is null ? "当前未在播放" : string.Join(" · ", new[] { SeriesName, MediaName,
        IsPaused is null ? "播放状态未知" : IsPaused.Value ? "已暂停" : "播放中", PlayMethod }.Where(value => value.Length > 0))
        + $" · {Time(PositionTicks)} / {Time(DurationTicks)}";
    private static string Time(long? ticks) => ticks is { } value ? $"{(long)TimeSpan.FromTicks(value).TotalHours}:{TimeSpan.FromTicks(value):mm\\:ss}" : "未知";
}

/// <summary>活动日志只读条目；保留 64 位记录 ID 和明确时区的时间，缺字段不补造。</summary>
public sealed record ServerActivityEntry(long? Id, string Name, DateTimeOffset? Date, string Summary)
{
    public string TimeLabel => Date?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "时间未知";
}
public sealed record ServerActivityPage(int Start, IReadOnlyList<ServerActivityEntry> Items, int? TotalCount, bool HasNext);
