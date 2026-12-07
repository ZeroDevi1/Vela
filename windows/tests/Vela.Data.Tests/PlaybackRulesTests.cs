using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class PlaybackRulesTests
{
    private static MediaStreamInfo Stream(int index, string type, string? language, bool external = false, string? codec = null) =>
        new() { Index = index, Type = type, Language = language, IsExternal = external, Codec = codec };

    private static MediaSourceInfo Source(int? defaultSubtitle = null) => new()
    {
        Id = "source",
        DefaultSubtitleStreamIndex = defaultSubtitle,
        MediaStreams =
        [
            Stream(0, "Video", null),
            Stream(1, "Audio", "jpn"),
            Stream(2, "Audio", "eng"),
            Stream(3, "Subtitle", "eng", codec: "pgssub"),
            Stream(4, "Subtitle", "chi"),
            Stream(5, "Subtitle", "eng"),
            Stream(6, "Subtitle", "jpn", external: true)
        ]
    };

    private static MediaItem Item(long? position, long runtime = 100 * Ticks.PerSecond) => new()
    {
        Id = "1", ServerId = "s", Name = "片", Kind = MediaItemKind.Movie, RunTimeTicks = runtime, PlaybackPositionTicks = position
    };

    [Fact]
    public void ResumePositionRestartsNearlyFinishedItems()
    {
        Assert.Equal(40, PlaybackRules.ResumePosition(Item(40 * Ticks.PerSecond), resumeEnabled: true));
        Assert.Equal(0, PlaybackRules.ResumePosition(Item(96 * Ticks.PerSecond), resumeEnabled: true));
        Assert.Equal(0, PlaybackRules.ResumePosition(Item(40 * Ticks.PerSecond), resumeEnabled: false));
        Assert.Equal(0, PlaybackRules.ResumePosition(Item(null), resumeEnabled: true));
    }

    [Fact]
    public void InitialSubtitlePriority()
    {
        static bool NoBurnIn(MediaStreamInfo _) => false;
        static bool GraphicNeedsBurnIn(MediaStreamInfo stream) => stream.Codec == "pgssub";

        // 显式选择优先，-1 为关闭。
        Assert.Equal(6, PlaybackRules.InitialSubtitle(Source(4), 6, "chi", "eng", NoBurnIn));
        Assert.Null(PlaybackRules.InitialSubtitle(Source(4), -1, "chi", "eng", NoBurnIn));
        // 记住的语言 > 首选语言 > 服务器默认。
        Assert.Equal(4, PlaybackRules.InitialSubtitle(Source(5), null, "chi", "eng", NoBurnIn));
        Assert.Equal(3, PlaybackRules.InitialSubtitle(Source(4), null, null, "eng", NoBurnIn));
        Assert.Equal(4, PlaybackRules.InitialSubtitle(Source(4), null, null, "kor", NoBurnIn));
        Assert.Null(PlaybackRules.InitialSubtitle(Source(), null, null, null, NoBurnIn));
        // 记住「关闭」时不再按首选语言或服务器默认开启。
        Assert.Null(PlaybackRules.InitialSubtitle(Source(4), null, TrackMemory.SubtitleOff, "eng", NoBurnIn));
        // 需要烧录的字幕不自动开启：跳过 PGS 取下一条同语言字幕；服务器默认是 PGS 时不开启。
        Assert.Equal(5, PlaybackRules.InitialSubtitle(Source(), null, null, "eng", GraphicNeedsBurnIn));
        Assert.Null(PlaybackRules.InitialSubtitle(Source(3), null, null, null, GraphicNeedsBurnIn));
    }

    [Fact]
    public void PreferredAudioOnlyWhenDifferentFromCurrent()
    {
        Assert.Equal(2, PlaybackRules.PreferredAudio(Source(), 1, "eng", "jpn"));
        Assert.Null(PlaybackRules.PreferredAudio(Source(), 1, null, "jpn"));
        Assert.Equal(2, PlaybackRules.PreferredAudio(Source(), 1, null, "eng"));
        Assert.Null(PlaybackRules.PreferredAudio(Source(), 1, "kor", null));
    }

    [Fact]
    public void UpNextTriggers()
    {
        IReadOnlyList<PlaybackSegment> outro = [new(PlaybackSegmentKind.Intro, 10, 90), new(PlaybackSegmentKind.Outro, 1300, null)];
        Assert.False(PlaybackRules.ShouldPresentUpNext(1299, 1400, false, outro));
        Assert.True(PlaybackRules.ShouldPresentUpNext(1300, 1400, false, outro));
        // 没有片尾标记：结束前 30 秒。
        Assert.False(PlaybackRules.ShouldPresentUpNext(1369, 1400, false, []));
        Assert.True(PlaybackRules.ShouldPresentUpNext(1370, 1400, false, []));
        // 过短的视频不提前弹出；时长未知时只在结束后弹出。
        Assert.False(PlaybackRules.ShouldPresentUpNext(40, 50, false, []));
        Assert.False(PlaybackRules.ShouldPresentUpNext(500, 0, false, []));
        Assert.True(PlaybackRules.ShouldPresentUpNext(0, 0, true, []));
    }

    [Fact]
    public void EffectiveCapabilitiesApplyAudioAndQualityLimits()
    {
        var device = new PlaybackCapabilities
        {
            SupportsAV1 = true, SupportsDolbyVision = false, SupportsHDR10 = true,
            MaxAudioChannels = 8, SupportsEAC3 = true, MaxStreamingBitrate = 160_000_000
        };
        var limited = PlaybackRules.EffectiveCapabilities(device, nativeAudio: false, enableAtmos: false, PlaybackRules.DownscaleWidth, 20_000_000);
        Assert.Equal(2, limited.MaxAudioChannels);
        Assert.False(limited.SupportsEAC3);
        Assert.Equal(3840, limited.MaxVideoWidth);
        Assert.Equal(20_000_000, limited.MaxStreamingBitrate);
        // 画质上限高于设备上限时不放宽。
        Assert.Equal(160_000_000, PlaybackRules.EffectiveCapabilities(device, true, true, null, 200_000_000).MaxStreamingBitrate);
        Assert.Equal(device, PlaybackRules.EffectiveCapabilities(device, true, true));
    }

    [Fact]
    public void EmbeddedOrdinalSkipsExternalStreams()
    {
        var subtitles = Source().SubtitleStreams;
        Assert.Equal(0, PlaybackRules.EmbeddedOrdinal(subtitles, 3));
        Assert.Equal(2, PlaybackRules.EmbeddedOrdinal(subtitles, 5));
        Assert.Null(PlaybackRules.EmbeddedOrdinal(subtitles, 6));
        Assert.Null(PlaybackRules.EmbeddedOrdinal(subtitles, 99));
    }

    [Fact]
    public void TrackMemoryIsPerSeriesAndIgnoresEmptyLanguage()
    {
        var memory = new TrackMemory(new PreferencesStore(null));
        var episode = new MediaItem { Id = "e1", ServerId = "s", Name = "一", Kind = MediaItemKind.Episode, SeriesId = "show" };
        var sibling = episode with { Id = "e2" };
        var movie = new MediaItem { Id = "m", ServerId = "s", Name = "片", Kind = MediaItemKind.Movie };

        memory.RememberAudio("jpn", episode);
        memory.RememberSubtitle(TrackMemory.SubtitleOff, episode);
        memory.RememberAudio(null, episode);
        memory.RememberSubtitle("", episode);
        Assert.Equal("jpn", memory.AudioLanguage(sibling));
        Assert.Equal(TrackMemory.SubtitleOff, memory.SubtitleLanguage(sibling));
        Assert.Null(memory.AudioLanguage(movie));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void AutoSkipHintsThenSkipsOncePerSegment()
    {
        var time = new ManualTime();
        var state = new AutoSkipState(time);
        var intro = new PlaybackSegment(PlaybackSegmentKind.Intro, 10, 90);
        var outro = new PlaybackSegment(PlaybackSegmentKind.Outro, 1300, null);

        Assert.Equal((AutoSkipState.Action.None, null), state.Tick(intro, autoSkipEnabled: false, hintBeforeSkip: true));
        Assert.Equal((AutoSkipState.Action.None, null), state.Tick(outro, true, true));
        Assert.Equal((AutoSkipState.Action.ShowHint, intro), state.Tick(intro, true, true));
        time.Now += TimeSpan.FromSeconds(1);
        Assert.Equal((AutoSkipState.Action.None, null), state.Tick(intro, true, true));
        time.Now += TimeSpan.FromSeconds(2);
        Assert.Equal((AutoSkipState.Action.Skip, intro), state.Tick(intro, true, true));
        // 回拖到片头不再自动跳过；换集后重新生效，且不提示时立即跳过。
        Assert.Equal((AutoSkipState.Action.None, null), state.Tick(intro, true, true));
        state.Reset();
        Assert.Equal((AutoSkipState.Action.Skip, intro), state.Tick(intro, true, false));
    }

    [Fact]
    public void AutoSkipCancelsWhenLeavingSegmentDuringHint()
    {
        var time = new ManualTime();
        var state = new AutoSkipState(time);
        var intro = new PlaybackSegment(PlaybackSegmentKind.Intro, 10, 90);
        Assert.Equal(AutoSkipState.Action.ShowHint, state.Tick(intro, true, true).Action);
        Assert.Equal(AutoSkipState.Action.None, state.Tick(null, true, true).Action);
        time.Now += TimeSpan.FromSeconds(5);
        Assert.Equal(AutoSkipState.Action.None, state.Tick(intro, true, true).Action);
    }
}
