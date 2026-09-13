using System.Text.Json.Serialization;

namespace Vela.Domain;

public enum DownloadTaskState { Queued, Downloading, Paused, Completed, Failed, RestartRequired, Cancelled }

/// <summary>可离线读取的下载任务；不保存取流 URL、请求头或凭据。目录由用户选择，任务文件放在其下的 Id 子目录。</summary>
public sealed record DownloadTask(Guid Id, Guid AccountId, string ServerId, string UserId,
    MediaDownloadSelection Selection, string Name, string MediaType, string Overview, long? RunTimeTicks,
    string RootDirectory, DateTimeOffset CreatedAt)
{
    public DownloadTaskState State { get; init; } = DownloadTaskState.Queued;
    public long Revision { get; init; }
    public long DownloadedBytes { get; init; }
    public long? TotalBytes { get; init; }
    public long? EstimatedBytes { get; init; }
    public string? VersionName { get; init; }
    public long OfflinePositionTicks { get; init; }
    public bool OfflinePlayed { get; init; }
    public string Extension { get; init; } = "media";
    /// <summary>仅保存面向用户的固定错误说明，禁止保存可能含 URL/凭据的原始异常消息。</summary>
    public string? Error { get; init; }
    [JsonIgnore] public string TaskDirectory => Path.Combine(RootDirectory, Id.ToString("N"));
    [JsonIgnore] public string CompletedPath => Path.Combine(TaskDirectory, "media");

    public void Validate()
    {
        if (Id == Guid.Empty || AccountId == Guid.Empty || string.IsNullOrWhiteSpace(ServerId) ||
            string.IsNullOrWhiteSpace(UserId) || string.IsNullOrWhiteSpace(Name) || Selection is null || Overview is null ||
            MediaType is not ("Movie" or "Episode" or "Video" or "MusicVideo" or "Audio" or "AudioBook") ||
            !Path.IsPathFullyQualified(RootDirectory) || !Enum.IsDefined(State) || Revision < 0 ||
            DownloadedBytes < 0 || TotalBytes < 0 || EstimatedBytes < 0 || RunTimeTicks < 0 || OfflinePositionTicks < 0 ||
            TotalBytes is { } total && DownloadedBytes > total ||
            Extension is not { Length: > 0 and <= 12 } || !Extension.All(char.IsAsciiLetterOrDigit) ||
            State == DownloadTaskState.Completed && (DownloadedBytes == 0 || TotalBytes is { } size && size != DownloadedBytes))
            throw new InvalidDataException("下载任务记录无效，已保留原数据。");
        Selection.Validate();
    }

    /// <summary>仅更新本地观看状态；沿用 Android 的前 10% 不续播、后 10% 视为看完规则。</summary>
    public DownloadTask WithOfflinePosition(long ticks, bool completed)
    {
        if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
        var played = completed || RunTimeTicks is > 0 && ticks >= RunTimeTicks.Value * 0.9m;
        var nearStart = RunTimeTicks is > 0 && ticks <= RunTimeTicks.Value / 10;
        return this with { OfflinePositionTicks = played || nearStart ? 0 : ticks, OfflinePlayed = played };
    }
}
