using System.Text.Json.Serialization;

namespace Vela.Network;

// 服务器管理（仅管理员账号可用）：系统信息、活动会话、计划任务、媒体库扫描。Jellyfin / Emby 接口一致。

public sealed record ServerSystemInfo
{
    public string? ServerName { get; init; }
    public string? Version { get; init; }
    public string? OperatingSystem { get; init; }
    public string? OperatingSystemDisplayName { get; init; }
    public string? LocalAddress { get; init; }
    public bool? HasPendingRestart { get; init; }
    public bool? HasUpdateAvailable { get; init; }
}

public sealed record ServerSession
{
    public sealed record NowPlayingInfo
    {
        public string? Name { get; init; }
        public string? SeriesName { get; init; }
        public long? RunTimeTicks { get; init; }
    }

    public sealed record PlayStateInfo
    {
        public bool? IsPaused { get; init; }
        public string? PlayMethod { get; init; }
        public long? PositionTicks { get; init; }
    }

    public sealed record TranscodingInfo
    {
        public string? VideoCodec { get; init; }
        public string? AudioCodec { get; init; }
        public bool? IsVideoDirect { get; init; }
        public int? Bitrate { get; init; }
        public IReadOnlyList<string>? TranscodeReasons { get; init; }
    }

    public required string Id { get; init; }
    public string? UserName { get; init; }
    public string? Client { get; init; }
    public string? DeviceName { get; init; }
    public string? ApplicationVersion { get; init; }
    public string? RemoteEndPoint { get; init; }
    [JsonPropertyName("NowPlayingItem")]
    public NowPlayingInfo? NowPlaying { get; init; }
    public PlayStateInfo? PlayState { get; init; }
    [JsonPropertyName("TranscodingInfo")]
    public TranscodingInfo? Transcoding { get; init; }
}

public sealed record ScheduledTask
{
    public sealed record ExecutionResult
    {
        public string? Status { get; init; }
        [JsonPropertyName("EndTimeUtc")]
        public DateTimeOffset? EndTime { get; init; }
        public string? ErrorMessage { get; init; }
    }

    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Category { get; init; }
    /// <summary><c>Idle</c> / <c>Running</c> / <c>Cancelling</c>。</summary>
    public string? State { get; init; }
    /// <summary>运行中的进度百分比（0–100）；未运行时为 null。</summary>
    [JsonPropertyName("CurrentProgressPercentage")]
    public double? Progress { get; init; }
    [JsonPropertyName("LastExecutionResult")]
    public ExecutionResult? LastResult { get; init; }
}

public enum ActivityLogLevel { Warning, Error }

/// <summary>服务器活动日志的一条记录（<c>/System/ActivityLog/Entries</c>，Jellyfin 与 Emby 相同）。</summary>
public sealed record ActivityLogEntry
{
    public required long Id { get; init; }
    public required string Name { get; init; }
    public string? Overview { get; init; }
    public string? ShortOverview { get; init; }
    /// <summary>例如 <c>SessionStarted</c>、<c>VideoPlayback</c>、<c>UserCreated</c>。</summary>
    public string? Type { get; init; }
    public DateTimeOffset? Date { get; init; }
    /// <summary><c>Information</c> / <c>Warning</c> / <c>Error</c>（Emby 为 <c>Info</c> / <c>Warn</c> / <c>Error</c>）。</summary>
    public string? Severity { get; init; }

    /// <summary>严重级别归一：警告或错误时返回对应值，信息类为 null。</summary>
    public ActivityLogLevel? Level => Severity?.ToLowerInvariant() switch
    {
        "warning" or "warn" => ActivityLogLevel.Warning,
        "error" or "critical" or "fatal" => ActivityLogLevel.Error,
        _ => null
    };
}

/// <summary>活动日志的一页。</summary>
/// <param name="Total">服务器未返回总数时为 null。</param>
public sealed record ActivityLogPage(IReadOnlyList<ActivityLogEntry> Entries, int? Total);

internal sealed record UserPolicyDto
{
    internal sealed record PolicyDto
    {
        public bool? IsAdministrator { get; init; }
    }

    public PolicyDto? Policy { get; init; }
}

public sealed partial class MediaServerClient
{
    /// <summary>当前账号是否为管理员；非管理员访问管理接口会被拒绝，界面据此隐藏入口。</summary>
    public async Task<bool> IsAdministratorAsync(CancellationToken cancellationToken = default) =>
        (await GetAsync<UserPolicyDto>($"/Users/{UserId}", [], cancellationToken).ConfigureAwait(false)).Policy?.IsAdministrator == true;

    public Task<ServerSystemInfo> SystemInfoAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ServerSystemInfo>("/System/Info", [], cancellationToken);

    /// <summary>最近 16 分钟内活跃的会话。</summary>
    public async Task<IReadOnlyList<ServerSession>> ActiveSessionsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<ServerSession>>("/Sessions", [Q("ActiveWithinSeconds", 960)], cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<ScheduledTask>> ScheduledTasksAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<ScheduledTask>>("/ScheduledTasks", [Q("IsHidden", "false")], cancellationToken).ConfigureAwait(false);

    public Task RunScheduledTaskAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"/ScheduledTasks/Running/{id}", [], cancellationToken);

    /// <summary>活动日志（新的在前），分页读取。</summary>
    public async Task<ActivityLogPage> ActivityLogAsync(int startIndex, int limit = 50, CancellationToken cancellationToken = default)
    {
        var result = await GetAsync<QueryResult<ActivityLogEntry>>(
            "/System/ActivityLog/Entries", [Q("StartIndex", startIndex), Q("Limit", limit)], cancellationToken).ConfigureAwait(false);
        return new ActivityLogPage(result.Items, result.TotalRecordCount);
    }

    /// <summary>扫描全部媒体库。</summary>
    public Task RefreshLibrariesAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "/Library/Refresh", [], cancellationToken);
}
