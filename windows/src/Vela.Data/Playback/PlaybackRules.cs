using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>
/// 记住用户在某部作品中手动选择的音轨 / 字幕语言（剧集按剧，电影按条目），下次播放同一作品时优先选择。
/// 只记语言而不记轨道序号：同一部剧不同集的轨道顺序可能不同。键 <c>trackMemory.audio|subtitle.{服务器}/{作品}</c>。
/// </summary>
public sealed class TrackMemory(IPreferenceStore store)
{
    /// <summary>记录字幕「关闭」的特殊值。</summary>
    public const string SubtitleOff = "off";

    private static string WorkId(MediaItem item) => $"{item.ServerId}/{item.SeriesId ?? item.Id}";

    public string? AudioLanguage(MediaItem item) => store.GetString($"trackMemory.audio.{WorkId(item)}");

    public string? SubtitleLanguage(MediaItem item) => store.GetString($"trackMemory.subtitle.{WorkId(item)}");

    /// <summary>语言为空时不记录（保留之前的记忆）。</summary>
    public void RememberAudio(string? language, MediaItem item)
    {
        if (!string.IsNullOrEmpty(language)) store.Set($"trackMemory.audio.{WorkId(item)}", language);
    }

    /// <summary>语言为空时不记录；关闭字幕传 <see cref="SubtitleOff"/>。</summary>
    public void RememberSubtitle(string? language, MediaItem item)
    {
        if (!string.IsNullOrEmpty(language)) store.Set($"trackMemory.subtitle.{WorkId(item)}", language);
    }
}

/// <summary>「串流画质」选项（与 Android / Apple 完整对齐，同时约束码率与分辨率上限）。</summary>
public sealed record QualityOption(TranscodeProfile Profile)
{
    public string Id => Profile.Id;
    public string Label => Profile.Label;
    public string ResolutionLabel => Profile.ResolutionLabel;
    public string BitrateLabel => Profile.BitrateLabel;
    /// <summary>bit/s；null 为原画。</summary>
    public int? Bitrate => Profile.MaxBitrate;
    public int? MaxHeight => Profile.MaxHeight;
    public int? MaxWidth => Profile.MaxWidth;
    public bool IsOriginal => Profile.IsOriginal;

    public static QualityOption Original { get; } = new(TranscodeProfile.Original);

    public static IReadOnlyList<QualityOption> All { get; } =
        [.. TranscodeProfile.Presets.Select(profile => new QualityOption(profile))];

    public static QualityOption FromProfile(TranscodeProfile profile) => new(profile);

    public static IReadOnlyList<QualityOption> ForStreaming(int? sourceHeight, QualityOption? current = null) =>
        [.. TranscodeProfile.StreamingOptions(sourceHeight, current?.Profile).Select(profile => new QualityOption(profile))];
}

/// <summary>起播与播放过程中的判定规则（纯逻辑）。</summary>
public static class PlaybackRules
{
    /// <summary>片段数据缺失时，离结尾多少秒提示下一集。</summary>
    public const double UpNextFallbackLead = 30;
    /// <summary>下一集自动播放倒计时（秒）。</summary>
    public const int UpNextCountdown = 10;
    /// <summary>「服务器转码为 4K」的宽度上限。VR 片源多为 2:1，3840 宽即 3840×1920。</summary>
    public const int DownscaleWidth = 3840;

    /// <summary>已看完（≥ 95%）的条目从头播放，其余从上次位置继续；关闭「从上次进度播放」时总是从头。单位秒。</summary>
    public static double ResumePosition(MediaItem item, bool resumeEnabled)
    {
        if (!resumeEnabled || item.PlaybackPositionTicks is not > 0) return 0;
        return item.PlayedFraction is >= 0.95 ? 0 : Ticks.Seconds(item.PlaybackPositionTicks.Value);
    }

    /// <summary>
    /// 起播时开启哪条字幕（<c>MediaStream.Index</c>）；null 为关闭。
    /// 用户在详情页显式选择时照办（-1 关闭）。否则按：本作品记住的字幕语言 &gt; 首选字幕语言 &gt; 服务器默认。
    /// 需要服务器烧录的字幕不自动开启，避免一起播就触发转码。
    /// </summary>
    /// <param name="requiresBurnIn">某条字幕是否只能由服务器烧录（取决于内核：系统内核的图形字幕需要烧录，mpv 自己渲染）。</param>
    /// <param name="rememberedLanguage">本作品记住的字幕语言；未开启记忆或没有记录时为 null。</param>
    public static int? InitialSubtitle(
        MediaSourceInfo source, int? explicitChoice, string? rememberedLanguage, string? preferredLanguage, Func<MediaStreamInfo, bool> requiresBurnIn)
    {
        if (explicitChoice is { } choice) return choice >= 0 ? choice : null;
        var candidates = source.SubtitleStreams.Where(stream => !requiresBurnIn(stream)).ToList();
        if (rememberedLanguage == TrackMemory.SubtitleOff) return null;
        if (MediaSelection.FirstStream(rememberedLanguage, candidates) is { } remembered) return remembered.Index;
        if (MediaSelection.FirstStream(preferredLanguage, candidates) is { } preferred) return preferred.Index;
        return source.DefaultSubtitleStreamIndex is >= 0 and var index && candidates.Any(stream => stream.Index == index) ? index : null;
    }

    /// <summary>
    /// 起播后应切到的音轨：记住的语言优先，其次首选语言；与当前音轨相同或没有匹配时为 null（不切换）。
    /// </summary>
    public static int? PreferredAudio(MediaSourceInfo source, int? currentIndex, string? rememberedLanguage, string? preferredLanguage)
    {
        var match = MediaSelection.FirstStream(rememberedLanguage, source.AudioStreams) ?? MediaSelection.FirstStream(preferredLanguage, source.AudioStreams);
        return match is null || match.Index == currentIndex ? null : match.Index;
    }

    /// <summary>
    /// 是否该弹出「下一集」卡：播放结束；或进入片尾区段；或没有片尾标记时离结尾不足 30 秒。
    /// 时长未知时只在播放结束后弹出。
    /// </summary>
    public static bool ShouldPresentUpNext(double position, double duration, bool ended, IReadOnlyList<PlaybackSegment> segments)
    {
        if (ended) return true;
        if (duration <= 0) return false;
        var outro = segments.FirstOrDefault(segment => segment.Kind == PlaybackSegmentKind.Outro);
        return outro is not null ? position >= outro.Start : duration > UpNextFallbackLead * 2 && position >= duration - UpNextFallbackLead;
    }

    /// <summary>发给服务器的能力：设备实测能力叠加音频设置、音频转码模式、分辨率上限与「串流画质」码率上限。</summary>
    /// <param name="nativeAudio">「原生音频」关闭时声明 2 声道，服务器下混为立体声。</param>
    /// <param name="enableAtmos">「杜比全景声」关闭时不直通 E-AC3。</param>
    public static PlaybackCapabilities EffectiveCapabilities(
        PlaybackCapabilities device,
        bool nativeAudio,
        bool enableAtmos,
        int? maxVideoWidth = null,
        int? maxBitrate = null,
        int? maxVideoHeight = null,
        AudioTranscodeMode audioTranscodeMode = AudioTranscodeMode.Auto)
    {
        var effectiveChannels = audioTranscodeMode switch
        {
            AudioTranscodeMode.Stereo => 2,
            AudioTranscodeMode.Surround51 => 6,
            AudioTranscodeMode.Passthrough => 8,
            _ => nativeAudio ? device.MaxAudioChannels : 2
        };
        var effectiveEac3 = audioTranscodeMode switch
        {
            AudioTranscodeMode.Stereo => false,
            AudioTranscodeMode.Surround51 => true,
            AudioTranscodeMode.Passthrough => true,
            _ => enableAtmos && device.SupportsEAC3
        };
        var effectiveWidth = (device.MaxVideoWidth, maxVideoWidth) switch
        {
            ({ } a, { } b) => Math.Min(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => (int?)null
        };
        var effectiveHeight = (device.MaxVideoHeight, maxVideoHeight) switch
        {
            ({ } a, { } b) => Math.Min(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => (int?)null
        };
        return device with
        {
            MaxAudioChannels = effectiveChannels,
            SupportsEAC3 = effectiveEac3,
            AudioTranscodeMode = audioTranscodeMode,
            MaxVideoWidth = effectiveWidth,
            MaxVideoHeight = effectiveHeight,
            MaxStreamingBitrate = maxBitrate is { } limit ? Math.Min(device.MaxStreamingBitrate, limit) : device.MaxStreamingBitrate
        };
    }

    /// <summary>mpv 内嵌轨道的序号（从 0 开始）：服务器字幕 / 音轨流在同类非外挂流中的位置；外挂流或找不到时为 null。</summary>
    public static int? EmbeddedOrdinal(IReadOnlyList<MediaStreamInfo> streamsOfKind, int streamIndex)
    {
        var embedded = streamsOfKind.Where(stream => stream.IsExternal != true).ToList();
        var ordinal = embedded.FindIndex(stream => stream.Index == streamIndex);
        return ordinal < 0 ? null : ordinal;
    }
}

/// <summary>自动跳过片头的状态机：进入片头区段后（可选）先提示 3 秒再跳，期间离开区段即取消；每个区段只自动跳一次。</summary>
public sealed class AutoSkipState(TimeProvider? time = null)
{
    /// <summary>「即将跳过」提示的时长。</summary>
    public static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    /// <summary>已自动跳过（或已提示过）的区段，避免用户回拖到片头后再次被强制跳过。</summary>
    private readonly HashSet<PlaybackSegment> _handled = [];
    private (PlaybackSegment Segment, DateTimeOffset At)? _pending;

    public enum Action { None, ShowHint, Skip }

    /// <summary>换集时清空。</summary>
    public void Reset()
    {
        _handled.Clear();
        _pending = null;
    }

    /// <summary>每秒调用一次。</summary>
    /// <param name="active">当前位置所在的可跳过区段；不在任何区段内为 null。</param>
    /// <returns>应执行的动作及其区段。</returns>
    public (Action Action, PlaybackSegment? Segment) Tick(PlaybackSegment? active, bool autoSkipEnabled, bool hintBeforeSkip)
    {
        if (!autoSkipEnabled)
        {
            _pending = null;
            return (Action.None, null);
        }
        if (_pending is { } pending)
        {
            if (active != pending.Segment)
            {
                // 提示期间用户拖走：取消。
                _pending = null;
                return (Action.None, null);
            }
            if (_time.GetUtcNow() < pending.At) return (Action.None, null);
            _pending = null;
            return (Action.Skip, pending.Segment);
        }
        if (active is not { Kind: PlaybackSegmentKind.Intro } || !_handled.Add(active)) return (Action.None, null);
        if (!hintBeforeSkip) return (Action.Skip, active);
        _pending = (active, _time.GetUtcNow() + HintDuration);
        return (Action.ShowHint, active);
    }
}
