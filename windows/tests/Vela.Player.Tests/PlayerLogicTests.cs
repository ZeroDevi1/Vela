using Vela.Core;

namespace Vela.Player.Tests;

public class GestureModelTests
{
    [Fact]
    public void TapZones()
    {
        Assert.Equal(TapZone.Leading, PlayerGestureModel.TapZone(100, 1000, isLandscape: true));
        Assert.Equal(TapZone.Center, PlayerGestureModel.TapZone(500, 1000, isLandscape: true));
        Assert.Equal(TapZone.Trailing, PlayerGestureModel.TapZone(900, 1000, isLandscape: true));
        // 竖屏两侧更宽。
        Assert.Equal(TapZone.Leading, PlayerGestureModel.TapZone(350, 1000, isLandscape: false));
        Assert.Equal(TapZone.Center, PlayerGestureModel.TapZone(500, 1000, isLandscape: false));
    }

    [Fact]
    public void PanKindWaitsForThreshold()
    {
        Assert.Null(PlayerGestureModel.PanKind(5, 3, 10, 400));
        Assert.Equal(PanKind.Seek, PlayerGestureModel.PanKind(40, 3, 10, 400));
        Assert.Equal(PanKind.Brightness, PlayerGestureModel.PanKind(2, -30, 10, 400));
        Assert.Equal(PanKind.Volume, PlayerGestureModel.PanKind(2, -30, 300, 400));
        // 开启「中间切换媒体」：中间三分之一判为切换媒体，两侧仍为亮度 / 音量。
        Assert.Equal(PanKind.SwitchMedia, PlayerGestureModel.PanKind(2, -30, 200, 400, switchMediaZone: true));
        Assert.Equal(PanKind.Brightness, PlayerGestureModel.PanKind(2, -30, 50, 400, switchMediaZone: true));
        Assert.Equal(PanKind.Volume, PlayerGestureModel.PanKind(2, -30, 350, 400, switchMediaZone: true));
    }

    [Fact]
    public void SeekOffsetIsClamped()
    {
        // 两小时影片：整屏 = 1440 秒（总时长 1/5），上限 600 秒。
        Assert.Equal(600, PlayerGestureModel.SeekOffset(400, 400, 7200));
        // 两分钟短片：整屏下限 60 秒。
        Assert.Equal(30, PlayerGestureModel.SeekOffset(200, 400, 120));
        Assert.Equal(0.25, PlayerGestureModel.LevelDelta(-100, 400));
    }

    /// <summary>滚轮每格一步；触控板位移累计满一步才触发；反向时丢弃残余。</summary>
    [Fact]
    public void ScrollAccumulatorSteps()
    {
        var wheel = new ScrollSeekAccumulator();
        Assert.Equal(1, wheel.Add(120, ScrollSeekAccumulator.WheelNotch));
        Assert.Equal(-2, wheel.Add(-240, ScrollSeekAccumulator.WheelNotch));

        var touchpad = new ScrollSeekAccumulator();
        Assert.Equal(0, touchpad.Add(40, ScrollSeekAccumulator.TouchpadStep));
        Assert.Equal(1, touchpad.Add(30, ScrollSeekAccumulator.TouchpadStep));
        Assert.Equal(0, touchpad.Add(-50, ScrollSeekAccumulator.TouchpadStep));
        Assert.Equal(-1, touchpad.Add(-15, ScrollSeekAccumulator.TouchpadStep));
    }
}

public class SubtitleParsingTests
{
    private const string Sample = """
        WEBVTT

        1
        00:00:01.000 --> 00:00:03.500 align:start
        <i>你好</i>，{\an8}世界

        00:00:03.000 --> 00:00:05.000
        第二行 &amp; 重叠

        bad block without timing

        00:01:00.000 --> 00:00:59.000
        结束早于开始，丢弃
        """;

    [Fact]
    public void ParsesCuesAndStripsMarkup()
    {
        // 原始字符串的行尾跟随源文件（Windows 签出为 CRLF），不能直接把 \n 换成 \r\n，否则得到 \r\r\n。
        var cues = WebVttParser.Parse(Sample.ReplaceLineEndings("\r\n"));
        Assert.Equal([new SubtitleCue(1, 3.5, "你好，世界"), new SubtitleCue(3, 5, "第二行 & 重叠")], cues);
    }

    [Fact]
    public void LookupMergesOverlappingCuesAndAppliesDelay()
    {
        var track = new SubtitleTrack(WebVttParser.Parse(Sample));
        Assert.Null(track.TextAt(0.5));
        Assert.Equal("你好，世界", track.TextAt(2));
        Assert.Equal("你好，世界\n第二行 & 重叠", track.TextAt(3.2));
        Assert.Null(track.TextAt(5));
        track.Delay = 1;
        Assert.Null(track.TextAt(1.5));
        Assert.Equal("你好，世界", track.TextAt(2.5));
    }

    [Fact]
    public void ParsesRawSrtWithCommaDecimals()
    {
        var cues = SubtitleFileParser.Parse("1\n00:00:01,500 --> 00:00:02,750\n第一句\n\n2\n00:01:00,000 --> 00:01:02,000\n第二句\n", ".srt");
        Assert.Equal([new SubtitleCue(1.5, 2.75, "第一句"), new SubtitleCue(60, 62, "第二句")], cues);
    }

    /// <summary>ASS：Text 字段可含逗号，覆盖码与样式丢弃，\N 换行。</summary>
    [Fact]
    public void ParsesAssDialogueWithCommasAndOverrideTags()
    {
        const string ass = """
            [Script Info]
            Title: x
            [V4+ Styles]
            Format: Name, Fontname
            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,{\pos(10,20)}你好, 世界\N第二行
            Comment: 0,0:00:04.00,0:00:05.00,Default,,0,0,0,,不显示
            Dialogue: 0,0:00:06.00,0:00:05.00,Default,,0,0,0,,时间无效
            """;
        Assert.Equal([new SubtitleCue(1, 3, "你好, 世界\n第二行")], SubtitleFileParser.Parse(ass, "ass"));
    }
}

public class PlayerPreferencesTests
{
    private sealed class MemoryStore : IPreferenceStore
    {
        public Dictionary<string, object?> Values { get; } = [];
        public T Get<T>(string key, T fallback) => Values.TryGetValue(key, out var value) && value is T typed ? typed : fallback;
        public string? GetString(string key) => Values.GetValueOrDefault(key) as string;
        public void Set<T>(string key, T value) => Values[key] = value;
    }

    [Fact]
    public void DefaultsStorageKeysAndNotifications()
    {
        var store = new MemoryStore();
        var preferences = new PlayerPreferences(store);
        Assert.Equal(PlaybackEngineMode.Auto, preferences.EngineMode);
        Assert.Equal(10, preferences.SeekForwardSeconds);
        Assert.Equal(MouseClickAction.FullScreen, preferences.LeftDoubleClickAction);
        Assert.False(preferences.OsdHasContent);

        var changed = new List<string?>();
        preferences.PropertyChanged += (_, change) => changed.Add(change.PropertyName);
        preferences.EngineMode = PlaybackEngineMode.Mpv;
        preferences.RightClickAction = MouseClickAction.None;
        preferences.OsdClock = true;
        Assert.Equal("mpv", store.Values["player.engineMode"]);
        Assert.Equal("none", store.Values["player.mac.rightClick"]);
        Assert.True(preferences.OsdHasContent);
        Assert.Equal([nameof(PlayerPreferences.EngineMode), nameof(PlayerPreferences.RightClickAction), nameof(PlayerPreferences.OsdClock)], changed);

        // macOS 的内核名与越界数值不被接受。
        store.Values["player.engineMode"] = "ksplayer";
        store.Values["player.subtitle.scale"] = 9.0;
        Assert.Equal(PlaybackEngineMode.Auto, preferences.EngineMode);
        Assert.Equal(2, preferences.SubtitleScale);
    }

    [Fact]
    public void RecentSubtitleLanguagesKeepFiveMostRecent()
    {
        var preferences = new PlayerPreferences(new MemoryStore());
        foreach (var language in (string[])["chi", "eng", "jpn", "kor", "fre", "ger", "eng"]) preferences.RememberSubtitleSearch(language);
        Assert.Equal(["eng", "ger", "fre", "kor", "jpn"], preferences.RecentSubtitleSearchLanguages);
        Assert.Equal(0.5, PlayerPreferences.DigitKeySpeed(0));
        Assert.Equal(3, PlayerPreferences.DigitKeySpeed(3));
        Assert.Null(PlayerPreferences.DigitKeySpeed(7));
    }
}
