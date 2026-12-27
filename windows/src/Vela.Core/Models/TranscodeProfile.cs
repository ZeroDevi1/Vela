namespace Vela.Core;

/// <summary>
/// 命名转码画质档位：与 Android 端 <c>TranscodeProfiles</c>、Apple 端 <c>TranscodeProfile</c> 对齐，
/// 同时约束最大码率与最大分辨率，供设置页默认画质、播放器串流画质面板与离线下载共用。
/// </summary>
public sealed record TranscodeProfile(
    string Id,
    string Label,
    string ResolutionLabel,
    string BitrateLabel,
    int? MaxBitrate,
    int? MaxHeight)
{
    public bool IsOriginal => MaxBitrate is null && MaxHeight is null;

    /// <summary>根据目标高度映射标准 16:9 宽度上限（与 Android <c>TranscodingHelpers.streamResolutionCap</c> 一致）。</summary>
    public int? MaxWidth => MaxHeight is { } height and > 0
        ? height switch
        {
            >= 2160 => 3840,
            >= 1080 => 1920,
            >= 720 => 1280,
            >= 480 => 854,
            _ => 640
        }
        : null;

    public static TranscodeProfile Original { get; } = new("original", "原画", "原画", "", null, null);
    public static TranscodeProfile P1080_8M { get; } = new("high", "1080p（8 Mbps）", "1080p", "8 Mbps", 8_000_000, 1080);
    public static TranscodeProfile P720_4M { get; } = new("medium", "720p（4 Mbps）", "720p", "4 Mbps", 4_000_000, 720);
    public static TranscodeProfile P480_1_5M { get; } = new("low", "480p（1.5 Mbps）", "480p", "1.5 Mbps", 1_500_000, 480);

    /// <summary>完整转码画质预设（对齐 Android 全部 29 档，并保留既有 480p 1.5 Mbps 兼容档位）。</summary>
    public static IReadOnlyList<TranscodeProfile> Presets { get; } =
    [
        Original,

        Make("2160p-200m", "4K", 200, 2160),
        Make("2160p-160m", "4K", 160, 2160),
        Make("2160p-140m", "4K", 140, 2160),
        Make("2160p-120m", "4K", 120, 2160),
        Make("2160p-100m", "4K", 100, 2160),
        Make("2160p-80m", "4K", 80, 2160),
        Make("2160p-60m", "4K", 60, 2160),
        Make("2160p-40m", "4K", 40, 2160),

        Make("1080p-60m", "1080p", 60, 1080),
        Make("1080p-50m", "1080p", 50, 1080),
        Make("1080p-40m", "1080p", 40, 1080),
        Make("1080p-30m", "1080p", 30, 1080),
        Make("1080p-25m", "1080p", 25, 1080),
        Make("1080p-15m", "1080p", 15, 1080),
        Make("1080p-12m", "1080p", 12, 1080),
        Make("1080p-10m", "1080p", 10, 1080),
        P1080_8M,
        Make("1080p-6m", "1080p", 6, 1080),
        Make("1080p-5m", "1080p", 5, 1080),
        Make("1080p-4m", "1080p", 4, 1080),

        P720_4M,
        Make("720p-3m", "720p", 3, 720),
        Make("720p-2m", "720p", 2, 720),
        new("720p-1.5m", "720p（1.5 Mbps）", "720p", "1.5 Mbps", 1_500_000, 720),
        Make("720p-1m", "720p", 1, 720),

        Make("480p-3m", "480p", 3, 480),
        Make("480p-2m", "480p", 2, 480),
        P480_1_5M,
        Make("480p-1m", "480p", 1, 480),

        Make("360p-1m", "360p", 1, 360)
    ];

    private static readonly Dictionary<string, TranscodeProfile> ById =
        Presets.ToDictionary(profile => profile.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, TranscodeProfile> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1080p-8m"] = P1080_8M,
        ["720p-4m"] = P720_4M,
        ["480p-1.5m"] = P480_1_5M
    };

    /// <summary>按存储键或展示标签查找预设；找不到时回退原画。</summary>
    public static TranscodeProfile Resolve(string? raw)
    {
        var key = raw?.Trim();
        if (string.IsNullOrEmpty(key)) return Original;
        if (ById.TryGetValue(key, out var direct)) return direct;
        if (Aliases.TryGetValue(key, out var alias)) return alias;
        return Presets.FirstOrDefault(profile => string.Equals(profile.Label, key, StringComparison.OrdinalIgnoreCase)) ?? Original;
    }

    /// <summary>播放器串流画质列表：过滤高于片源高度的分辨率档位，始终保留「原画」与当前已选档位。</summary>
    public static IReadOnlyList<TranscodeProfile> StreamingOptions(int? sourceHeight, TranscodeProfile? current = null)
    {
        if (sourceHeight is not > 0) return Presets;
        return [.. Presets.Where(profile =>
            profile.IsOriginal
            || profile == current
            || profile.MaxHeight is not { } height
            || height <= sourceHeight.Value)];
    }

    /// <summary>按分辨率分组（不含「原画」），供下载与分层选择器使用；可选按片源高度与码率过滤无效档位。</summary>
    public static IReadOnlyList<TranscodeResolutionGroup> ResolutionGroups(int? sourceHeight = null, int? sourceBitrate = null)
    {
        int[] heights = [2160, 1080, 720, 480, 360];
        var groups = new List<TranscodeResolutionGroup>();
        foreach (var height in heights)
        {
            if (sourceHeight is > 0 && height > sourceHeight.Value) continue;
            var matched = Presets.Where(profile =>
                profile.MaxHeight == height
                && (sourceBitrate is not > 0 || profile.MaxBitrate is not { } bitrate || bitrate <= sourceBitrate.Value)).ToList();
            if (matched.Count == 0) continue;
            groups.Add(new TranscodeResolutionGroup(height, matched[0].ResolutionLabel, matched));
        }
        return groups;
    }

    private static TranscodeProfile Make(string id, string resolution, int mbps, int maxHeight)
    {
        var bitrateLabel = $"{mbps} Mbps";
        return new TranscodeProfile(id, $"{resolution}（{bitrateLabel}）", resolution, bitrateLabel, mbps * 1_000_000, maxHeight);
    }
}

/// <summary>按目标分辨率归类的转码画质分组（4K / 1080p / 720p / 480p / 360p）。</summary>
public sealed record TranscodeResolutionGroup(int MaxHeight, string Label, IReadOnlyList<TranscodeProfile> Profiles);

/// <summary>音频转码模式（与 Android <c>AudioTranscodeMode</c> 对齐）。</summary>
public enum AudioTranscodeMode
{
    /// <summary>遵循本机音频设置（「多声道原样输出」与「杜比全景声」）。</summary>
    Auto,
    /// <summary>2 声道 AAC，兼容性最佳。</summary>
    Stereo,
    /// <summary>6 声道 E-AC3 环绕声。</summary>
    Surround51,
    /// <summary>最高 8 声道原样音频，不重新编码。</summary>
    Passthrough
}

public static class AudioTranscodeModeExtensions
{
    public static string StorageValue(this AudioTranscodeMode mode) => mode switch
    {
        AudioTranscodeMode.Auto => "auto",
        AudioTranscodeMode.Stereo => "stereo",
        AudioTranscodeMode.Surround51 => "5.1",
        AudioTranscodeMode.Passthrough => "passthrough",
        _ => "auto"
    };

    public static AudioTranscodeMode Parse(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "stereo" => AudioTranscodeMode.Stereo,
        "5.1" or "surround51" => AudioTranscodeMode.Surround51,
        "passthrough" => AudioTranscodeMode.Passthrough,
        _ => AudioTranscodeMode.Auto
    };

    public static string Title(this AudioTranscodeMode mode) => mode switch
    {
        AudioTranscodeMode.Auto => "自动",
        AudioTranscodeMode.Stereo => "立体声",
        AudioTranscodeMode.Surround51 => "5.1 环绕声",
        AudioTranscodeMode.Passthrough => "直通",
        _ => "自动"
    };

    public static string ShortTitle(this AudioTranscodeMode mode) => mode == AudioTranscodeMode.Surround51 ? "5.1" : mode.Title();

    public static string Summary(this AudioTranscodeMode mode) => mode switch
    {
        AudioTranscodeMode.Auto => "由服务器按本机音频设置决定",
        AudioTranscodeMode.Stereo => "2 声道 AAC，兼容性最佳",
        AudioTranscodeMode.Surround51 => "6 声道 E-AC3 环绕声",
        AudioTranscodeMode.Passthrough => "原样音频输出，不重新编码",
        _ => "由服务器按本机音频设置决定"
    };

    public static string ChannelBadge(this AudioTranscodeMode mode) => mode switch
    {
        AudioTranscodeMode.Auto => "自动",
        AudioTranscodeMode.Stereo => "2.0",
        AudioTranscodeMode.Surround51 => "5.1",
        AudioTranscodeMode.Passthrough => "7.1",
        _ => "自动"
    };

    public static int? ExplicitMaxChannels(this AudioTranscodeMode mode) => mode switch
    {
        AudioTranscodeMode.Auto => null,
        AudioTranscodeMode.Stereo => 2,
        AudioTranscodeMode.Surround51 => 6,
        AudioTranscodeMode.Passthrough => 8,
        _ => null
    };
}
