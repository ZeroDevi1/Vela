using System.Globalization;
using Vela.Core;

namespace Vela.Network;

/// <summary>发给服务器的能力声明对应哪个内核。</summary>
public enum DeviceProfileKind
{
    /// <summary>系统内核（Windows.Media.Playback）：只直放 MP4 系容器，其余由服务器转封装为 HLS。</summary>
    MediaPlayer,
    /// <summary>mpv：FFmpeg 解封装，MKV 等直接播放原文件，字幕由 libass / 内核渲染。</summary>
    Mpv
}

/// <summary>
/// 发给服务器的播放能力声明，服务器据此决定直放、转封装（remux）还是转码。属性名即 JSON 字段名。
/// </summary>
/// <remarks>视频编码清单与各编码分辨率上限由设备 CPU / GPU 实测能力动态生成，不再写死固定白名单。</remarks>
public sealed record DeviceProfile
{
    public sealed record DirectPlayProfile(string Container, string Type, string? VideoCodec, string? AudioCodec);

    public sealed record TranscodingProfile(
        string Container, string Type, string VideoCodec, string AudioCodec, string Context, string Protocol,
        string MaxAudioChannels, int MinSegments, bool BreakOnNonKeyFrames);

    /// <summary>编解码条件：不满足时服务器不直放 / 不复制视频流，并在转码时按条件缩放（如 <c>Width</c> ≤ 上限）。</summary>
    /// <param name="Codec">可选编码名（如 <c>av1</c>、<c>hevc</c>）；null 表示对全部视频编码生效。</param>
    public sealed record CodecProfile(string Type, IReadOnlyList<CodecCondition> Conditions, string? Codec = null);

    public sealed record CodecCondition(string Condition, string Property, string Value, bool IsRequired);

    public sealed record SubtitleProfile(string Format, string Method);

    public required string Name { get; init; }
    public required int MaxStreamingBitrate { get; init; }
    public required int MaxStaticBitrate { get; init; }
    public required IReadOnlyList<DirectPlayProfile> DirectPlayProfiles { get; init; }
    public required IReadOnlyList<TranscodingProfile> TranscodingProfiles { get; init; }
    public required IReadOnlyList<SubtitleProfile> SubtitleProfiles { get; init; }
    public IReadOnlyList<CodecProfile> CodecProfiles { get; init; } = [];
    public IReadOnlyList<string> ContainerProfiles => [];

    public static DeviceProfile Make(DeviceProfileKind kind, PlaybackCapabilities capabilities) => kind switch
    {
        DeviceProfileKind.MediaPlayer => MediaPlayer(capabilities),
        DeviceProfileKind.Mpv => Mpv(capabilities),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>
    /// mpv 能力：常见容器按本机实测 GPU 硬解 + CPU 软解能力动态决定直连编码与分辨率上限，超限自动交由服务器转码。
    /// 文本与图形字幕都声明 Embed（内核边播边从视频流读取并渲染，不让服务器读完整个文件去提取，也不需要烧录）与 External。
    /// </summary>
    public static DeviceProfile Mpv(PlaybackCapabilities capabilities)
    {
        string[] formats =
        [
            "srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "ttml", "sub", "smi", "microdvd",
            "pgs", "pgssub", "dvdsub", "vobsub"
        ];
        var resolvedCodecs = ResolveMpvVideoCodecs(capabilities);
        var videoCodecList = string.Join(',', resolvedCodecs.Select(codec => codec.Codec));
        var codecProfiles = BuildCodecProfiles(resolvedCodecs, capabilities.MaxVideoWidth, capabilities.MaxVideoHeight, capabilities.CpuTier);
        var supportsHevcHardware = resolvedCodecs.Any(c => c.Codec == "hevc" && c.HardwareAccelerated) || capabilities.SupportsHEVC;
        var transcodeAudioCodecs = TranscodingAudioCodecs(capabilities);
        var transcodeMaxChannels = capabilities.AudioTranscodeMode.ExplicitMaxChannels() ?? capabilities.MaxAudioChannels;

        return MediaPlayer(capabilities) with
        {
            Name = "Vela mpv",
            DirectPlayProfiles =
            [
                new DirectPlayProfile(
                    "mp4,m4v,mov,mkv,webm,ts,m2ts,mts,vob,mpg,mpeg,avi,wmv,asf,flv,f4v,3gp,mxf,ogv,rmvb", "Video",
                    videoCodecList,
                    "aac,aac_latm,mp3,mp2,mp1,ac3,eac3,dts,dts-hd,dtshd,dca,flac,opus,vorbis,truehd,mlp,pcm,pcm_s16le,pcm_s24le,pcm_s32le,pcm_u8,pcm_bluray,pcm_dvd,alac,wma,wmav2,wmapro,ape,tta,wv,amr_nb,amr_wb")
            ],
            TranscodingProfiles =
            [
                new TranscodingProfile(
                    "mp4", "Video",
                    supportsHevcHardware ? "hevc,h264" : "h264",
                    transcodeAudioCodecs,
                    "Streaming", "hls",
                    transcodeMaxChannels.ToString(CultureInfo.InvariantCulture),
                    MinSegments: 2, BreakOnNonKeyFrames: true)
            ],
            SubtitleProfiles = [.. formats.SelectMany(format => (SubtitleProfile[])[new(format, "Embed"), new(format, "External")])],
            CodecProfiles = codecProfiles
        };
    }

    /// <summary>系统内核能力：MP4 系容器直放，其余转封装为 HLS fMP4；视频编码严格按系统 / GPU 实测解码器动态声明。</summary>
    public static DeviceProfile MediaPlayer(PlaybackCapabilities capabilities)
    {
        var videoCodecs = ResolveMediaPlayerVideoCodecs(capabilities);
        var videoCodecList = string.Join(',', videoCodecs.Select(codec => codec.Codec));
        var audio = capabilities.SupportsEAC3 ? "aac,ac3,eac3,alac,flac,mp3,opus" : "aac,ac3,alac,flac,mp3,opus";
        string[] textFormats = ["vtt", "webvtt", "srt", "subrip", "ass", "ssa", "mov_text", "ttml", "sub"];
        var supportsHevc = videoCodecs.Any(c => c.Codec == "hevc");
        var transcodeAudioCodecs = TranscodingAudioCodecs(capabilities);
        var transcodeMaxChannels = capabilities.AudioTranscodeMode.ExplicitMaxChannels() ?? capabilities.MaxAudioChannels;

        return new DeviceProfile
        {
            Name = "Vela MediaPlayer",
            MaxStreamingBitrate = capabilities.MaxStreamingBitrate,
            MaxStaticBitrate = capabilities.MaxStreamingBitrate,
            DirectPlayProfiles = [new DirectPlayProfile("mp4,m4v,mov", "Video", videoCodecList, audio)],
            TranscodingProfiles =
            [
                // fMP4 分片才能承载 HEVC / 杜比视界。
                new TranscodingProfile(
                    "mp4", "Video",
                    supportsHevc ? "hevc,h264" : "h264",
                    transcodeAudioCodecs,
                    "Streaming", "hls",
                    transcodeMaxChannels.ToString(CultureInfo.InvariantCulture),
                    MinSegments: 2, BreakOnNonKeyFrames: true)
            ],
            // 文本字幕全部声明为 External：由客户端拉取 WebVTT 自行渲染，直放与转码通用，且不会因字幕触发转码。
            // 图形字幕（PGS / VobSub）不声明，用户选择时服务器会烧录进画面。
            SubtitleProfiles = [.. textFormats.Select(format => new SubtitleProfile(format, "External"))],
            CodecProfiles = BuildCodecProfiles(videoCodecs, capabilities.MaxVideoWidth, capabilities.MaxVideoHeight, capabilities.CpuTier)
        };
    }

    private static string TranscodingAudioCodecs(PlaybackCapabilities capabilities) => capabilities.AudioTranscodeMode switch
    {
        AudioTranscodeMode.Stereo => "aac",
        AudioTranscodeMode.Surround51 => "eac3,ac3,aac",
        AudioTranscodeMode.Passthrough => "ac3,eac3,aac",
        _ => capabilities.SupportsEAC3 ? "aac,ac3,eac3,alac,flac" : "aac,ac3,alac,flac"
    };

    private static IReadOnlyList<VideoCodecCapability> ResolveMpvVideoCodecs(PlaybackCapabilities capabilities)
    {
        if (capabilities.VideoCodecs is { Count: > 0 } probed) return probed;

        // 未传入完整探测表时，按 SupportsHEVC / SupportsAV1 与 CpuTier 动态推导，不盲目声明 4K 软解。
        var swModernMaxWidth = capabilities.CpuTier switch
        {
            CpuDecodeTier.Weak => (int?)null,
            CpuDecodeTier.Standard => 1920,
            CpuDecodeTier.Strong => 3840,
            _ => 1920
        };
        var swLegacyMaxWidth = capabilities.CpuTier == CpuDecodeTier.Weak ? 1920 : (int?)null;
        var list = new List<VideoCodecCapability>
        {
            new("h264", HardwareAccelerated: true)
        };
        if (capabilities.SupportsHEVC) list.Add(new("hevc", HardwareAccelerated: true));
        else if (swModernMaxWidth is { } w) list.Add(new("hevc", HardwareAccelerated: false, MaxWidth: w));

        if (capabilities.SupportsAV1) list.Add(new("av1", HardwareAccelerated: true));
        else if (swModernMaxWidth is { } w) list.Add(new("av1", HardwareAccelerated: false, MaxWidth: Math.Min(w, 2560)));

        if (swModernMaxWidth is { } vp9Width) list.Add(new("vp9", HardwareAccelerated: false, MaxWidth: vp9Width));
        else list.Add(new("vp9", HardwareAccelerated: false, MaxWidth: 1920));

        string[] legacy = ["mpeg4", "mpeg2video", "mpeg1video", "vp8", "mjpeg", "flv1"];
        foreach (var codec in legacy) list.Add(new(codec, HardwareAccelerated: false, MaxWidth: swLegacyMaxWidth));
        if (capabilities.CpuTier != CpuDecodeTier.Weak)
        {
            foreach (var codec in new[] { "vc1", "wmv3", "theora", "prores" })
                list.Add(new(codec, HardwareAccelerated: false, MaxWidth: 3840));
        }
        return list;
    }

    private static IReadOnlyList<VideoCodecCapability> ResolveMediaPlayerVideoCodecs(PlaybackCapabilities capabilities)
    {
        if (capabilities.VideoCodecs is { Count: > 0 } probed)
        {
            var mp4Compatible = probed.Where(c => c.Codec is "h264" or "hevc" or "av1").ToList();
            if (mp4Compatible.Count > 0) return mp4Compatible;
        }
        var list = new List<VideoCodecCapability> { new("h264", HardwareAccelerated: true) };
        if (capabilities.SupportsHEVC) list.Add(new("hevc", HardwareAccelerated: true));
        if (capabilities.SupportsAV1) list.Add(new("av1", HardwareAccelerated: true));
        return list;
    }

    private static IReadOnlyList<CodecProfile> BuildCodecProfiles(
        IReadOnlyList<VideoCodecCapability> codecs,
        int? globalMaxWidth,
        int? globalMaxHeight,
        CpuDecodeTier cpuTier)
    {
        var profiles = new List<CodecProfile>();
        var globalConditions = new List<CodecCondition>();
        if (globalMaxWidth is { } globalWidth and > 0)
        {
            globalConditions.Add(new CodecCondition("LessThanEqual", "Width", globalWidth.ToString(CultureInfo.InvariantCulture), true));
        }
        if (globalMaxHeight is { } globalHeight and > 0)
        {
            globalConditions.Add(new CodecCondition("LessThanEqual", "Height", globalHeight.ToString(CultureInfo.InvariantCulture), true));
        }
        if (globalConditions.Count > 0)
        {
            profiles.Add(new CodecProfile("Video", globalConditions));
        }
        foreach (var codec in codecs)
        {
            var conditions = new List<CodecCondition>();
            if (codec.MaxWidth is { } width and > 0 && !(globalMaxWidth is { } global && global <= width))
            {
                conditions.Add(new CodecCondition("LessThanEqual", "Width", width.ToString(CultureInfo.InvariantCulture), true));
            }
            // 低性能 CPU 且 GPU 仅支持 8-bit 硬解时，限制 10-bit 蓝光编码由服务端转码，避免回退 CPU 软解严重掉帧。
            if (cpuTier == CpuDecodeTier.Weak && codec.HardwareAccelerated && !codec.Supports10Bit)
            {
                conditions.Add(new CodecCondition("LessThanEqual", "VideoBitDepth", "8", true));
            }
            if (conditions.Count > 0)
            {
                profiles.Add(new CodecProfile("Video", conditions, Codec: codec.Codec));
            }
        }
        return profiles;
    }
}
