using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Core;

/// <summary>
/// 下载画质。原画下载服务器上的原文件；其余由服务器按分辨率与码率上限转码为 HLS 后下载。
/// 完整覆盖 <see cref="TranscodeProfile.Presets"/> 全部档位，同时向后兼容历史记录中的 <c>original / high / medium / low</c>。
/// </summary>
[JsonConverter(typeof(DownloadQualityJsonConverter))]
public readonly record struct DownloadQuality
{
    private readonly TranscodeProfile? _profile;

    public TranscodeProfile Profile => _profile ?? TranscodeProfile.Original;

    public DownloadQuality(TranscodeProfile profile) => _profile = profile;

    public static DownloadQuality Original { get; } = new(TranscodeProfile.Original);
    public static DownloadQuality High { get; } = new(TranscodeProfile.P1080_8M);
    public static DownloadQuality Medium { get; } = new(TranscodeProfile.P720_4M);
    public static DownloadQuality Low { get; } = new(TranscodeProfile.P480_1_5M);

    public static IReadOnlyList<DownloadQuality> All { get; } =
        [.. TranscodeProfile.Presets.Select(profile => new DownloadQuality(profile))];

    public static DownloadQuality FromProfile(TranscodeProfile profile) => new(profile);

    public static DownloadQuality Parse(string? raw) => new(TranscodeProfile.Resolve(raw));

    public bool Equals(DownloadQuality other) => string.Equals(Profile.Id, other.Profile.Id, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Profile.Id);

    public override string ToString() => Profile.Id;
}

internal sealed class DownloadQualityJsonConverter : JsonConverter<DownloadQuality>
{
    public override DownloadQuality Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DownloadQuality.Parse(reader.GetString());

    public override void Write(Utf8JsonWriter writer, DownloadQuality value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.StorageValue());
}

[JsonConverter(typeof(JsonStringEnumConverter<DownloadState>))]
public enum DownloadState
{
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("downloading")] Downloading,
    /// <summary>任务被挂起，继续时从断点接着下载。</summary>
    [JsonStringEnumMemberName("paused")] Paused,
    [JsonStringEnumMemberName("completed")] Completed,
    [JsonStringEnumMemberName("failed")] Failed
}

public static class DownloadQualityExtensions
{
    /// <summary>存储与下载 id 中使用的稳定标识（历史 4 档沿用 <c>original / high / medium / low</c>）。</summary>
    public static string StorageValue(this DownloadQuality quality) => quality.Profile.Id;

    public static string Title(this DownloadQuality quality) => quality.Profile.Label;

    public static string ResolutionLabel(this DownloadQuality quality) => quality.Profile.ResolutionLabel;

    public static string BitrateLabel(this DownloadQuality quality) => quality.Profile.BitrateLabel;

    /// <summary>转码码率上限（bit/s）；原画为 null。</summary>
    public static int? MaxBitrate(this DownloadQuality quality) => quality.Profile.MaxBitrate;

    /// <summary>转码视频高度上限（像素）；原画为 null。</summary>
    public static int? MaxHeight(this DownloadQuality quality) => quality.Profile.MaxHeight;

    /// <summary>转码视频宽度上限（像素）；原画为 null。</summary>
    public static int? MaxWidth(this DownloadQuality quality) => quality.Profile.MaxWidth;
}

/// <summary>一条下载记录。媒体文件放在应用数据目录下，记录只保存相对路径，避免目录迁移后失效。</summary>
public sealed record DownloadRecord
{
    /// <summary><c>serverID/itemID/quality</c>：同一条目不同画质可并存。</summary>
    public required string Id { get; init; }
    public required string ServerId { get; init; }
    public required string ItemId { get; init; }
    public required string Title { get; init; }
    /// <summary>剧集名 + 集号等副标题。</summary>
    public string? Subtitle { get; init; }
    public Uri? PosterUrl { get; init; }
    public required DownloadQuality Quality { get; init; }
    public DownloadState State { get; init; } = DownloadState.Queued;
    /// <summary>0...1。</summary>
    public double Progress { get; init; }
    /// <summary>相对下载目录的路径：原文件下载为媒体文件，HLS 下载为本地 <c>.m3u8</c> 清单。未开始写盘时为 null。</summary>
    public string? RelativePath { get; init; }
    public required bool IsHLS { get; init; }
    public long? FileSize { get; init; }
    public string? ErrorMessage { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    /// <summary>服务器转码会话；HLS 下载结束后需通知服务器停止转码。</summary>
    public string? PlaySessionId { get; init; }
    /// <summary>转码下载时选择的音轨（<c>MediaStream.Index</c>）；原画下载包含全部音轨，为 null。</summary>
    public int? AudioStreamIndex { get; init; }
    /// <summary>
    /// 下载地址相对服务器根的路径与查询（不含访问 token），暂停后继续、应用重启后续跑时据此重新拼出带 token 的地址。
    /// 记录文件以明文保存，所以不能存完整地址。下载完成后不再使用。
    /// </summary>
    public string? SourcePath { get; init; }

    /// <summary>新建一条排队中的记录。</summary>
    /// <param name="createdAt">null 时取当前时间。</param>
    public static DownloadRecord Create(
        string serverId, string itemId, string title, string? subtitle, Uri? posterUrl, DownloadQuality quality, bool isHLS,
        string? playSessionId = null, int? audioStreamIndex = null, DateTimeOffset? createdAt = null) => new()
    {
        Id = MakeId(serverId, itemId, quality),
        ServerId = serverId,
        ItemId = itemId,
        Title = title,
        Subtitle = subtitle,
        PosterUrl = posterUrl,
        Quality = quality,
        IsHLS = isHLS,
        PlaySessionId = playSessionId,
        AudioStreamIndex = audioStreamIndex,
        CreatedAt = createdAt ?? DateTimeOffset.Now
    };

    public static string MakeId(string serverId, string itemId, DownloadQuality quality) =>
        $"{serverId}/{itemId}/{quality.StorageValue()}";
}

/// <summary>下载占用空间估算（开始下载前与可用空间比较）。</summary>
public static class DownloadEstimate
{
    /// <summary>转码时音频的估算码率（bit/s）。经验值，与 macOS / Android 版一致。</summary>
    internal const int AudioBitrate = 192_000;

    /// <summary>
    /// 预计占用的字节数；缺少所需信息时为 null。
    /// 原画：原文件大小。限定码率：原文件码率不超过上限且有大小时下载原文件，
    /// 否则按（视频码率上限与原码率中较小者 + 音频码率）× 时长估算。
    /// </summary>
    /// <param name="sourceBitrate">原文件码率（bit/s）；未知为 null。</param>
    public static long? Bytes(DownloadQuality quality, long? fileSize, int? sourceBitrate, long? runTimeTicks)
    {
        if (quality.MaxBitrate() is not { } limit) return fileSize;
        if (sourceBitrate <= limit && fileSize is not null) return fileSize;
        if (runTimeTicks is not > 0) return null;
        var seconds = Ticks.Seconds(runTimeTicks.Value);
        var videoBitrate = Math.Min(limit, sourceBitrate ?? limit);
        return (long)((videoBitrate + AudioBitrate) * seconds / 8);
    }
}
