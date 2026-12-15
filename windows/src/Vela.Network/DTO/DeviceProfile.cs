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
/// <remarks>编码与容器列表是按内核能力给出的初值；系统解码器实际安装情况待 W5 的能力探测接入后收紧。</remarks>
public sealed record DeviceProfile
{
    public sealed record DirectPlayProfile(string Container, string Type, string? VideoCodec, string? AudioCodec);

    public sealed record TranscodingProfile(
        string Container, string Type, string VideoCodec, string AudioCodec, string Context, string Protocol,
        string MaxAudioChannels, int MinSegments, bool BreakOnNonKeyFrames);

    /// <summary>编解码条件：不满足时服务器不直放 / 不复制视频流，并在转码时按条件缩放（如 <c>Width</c> ≤ 上限）。</summary>
    public sealed record CodecProfile(string Type, IReadOnlyList<CodecCondition> Conditions);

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
    /// mpv 能力：常见容器都直放原文件。文本与图形字幕都声明 Embed（内核边播边从视频流读取并渲染，
    /// 不让服务器读完整个文件去提取，也不需要烧录）与 External（外挂字幕文件）。
    /// </summary>
    public static DeviceProfile Mpv(PlaybackCapabilities capabilities)
    {
        string[] formats =
        [
            "srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "ttml", "sub", "smi", "microdvd",
            "pgs", "pgssub", "dvdsub", "vobsub"
        ];
        return MediaPlayer(capabilities) with
        {
            Name = "Vela mpv",
            DirectPlayProfiles =
            [
                new DirectPlayProfile(
                    "mp4,m4v,mov,mkv,webm,ts,m2ts,avi,wmv,asf,flv,ogv,rmvb", "Video",
                    "h264,hevc,vp9,av1,vc1,wmv3,mpeg4,mpeg2video,mpeg1video,vp8,mjpeg,theora,flv1,prores",
                    "aac,mp3,ac3,eac3,dts,flac,opus,vorbis,truehd,pcm,alac,wma,wmav2,wmapro,dca")
            ],
            SubtitleProfiles = [.. formats.SelectMany(format => (SubtitleProfile[])[new(format, "Embed"), new(format, "External")])]
        };
    }

    /// <summary>系统内核能力：MP4 系容器直放，其余转封装为 HLS fMP4。</summary>
    public static DeviceProfile MediaPlayer(PlaybackCapabilities capabilities)
    {
        var videoCodecs = new List<string> { "h264" };
        if (capabilities.SupportsHEVC) videoCodecs.Add("hevc");
        if (capabilities.SupportsAV1) videoCodecs.Add("av1");
        var audio = capabilities.SupportsEAC3 ? "aac,ac3,eac3,alac,flac,mp3,opus" : "aac,ac3,alac,flac,mp3,opus";
        string[] textFormats = ["vtt", "webvtt", "srt", "subrip", "ass", "ssa", "mov_text", "ttml", "sub"];

        return new DeviceProfile
        {
            Name = "Vela MediaPlayer",
            MaxStreamingBitrate = capabilities.MaxStreamingBitrate,
            MaxStaticBitrate = capabilities.MaxStreamingBitrate,
            DirectPlayProfiles = [new DirectPlayProfile("mp4,m4v,mov", "Video", string.Join(',', videoCodecs), audio)],
            TranscodingProfiles =
            [
                // fMP4 分片才能承载 HEVC / 杜比视界。
                new TranscodingProfile(
                    "mp4", "Video",
                    capabilities.SupportsHEVC ? "hevc,h264" : "h264",
                    capabilities.SupportsEAC3 ? "aac,ac3,eac3,alac,flac" : "aac,ac3,alac,flac",
                    "Streaming", "hls",
                    capabilities.MaxAudioChannels.ToString(CultureInfo.InvariantCulture),
                    MinSegments: 2, BreakOnNonKeyFrames: true)
            ],
            // 文本字幕全部声明为 External：由客户端拉取 WebVTT 自行渲染，直放与转码通用，且不会因字幕触发转码。
            // 图形字幕（PGS / VobSub）不声明，用户选择时服务器会烧录进画面。
            SubtitleProfiles = [.. textFormats.Select(format => new SubtitleProfile(format, "External"))],
            CodecProfiles = capabilities.MaxVideoWidth is { } width
                ? [new CodecProfile("Video", [new CodecCondition("LessThanEqual", "Width", width.ToString(CultureInfo.InvariantCulture), true)])]
                : []
        };
    }
}
