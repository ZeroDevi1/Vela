using Vela.Core;

namespace Vela.Core.Tests;

public class TrackLabelTests
{
    [Fact]
    public void JapaneseAudioWithRatesAndDefault()
    {
        var label = TrackLabelFormatter.Label(new TrackAttributes
        {
            Kind = TrackKind.Audio, Index = 1, Language = "jpn", DisplayTitle = "Japanese AC3 stereo (默认)",
            SampleRate = 48_000, BitRate = 192_000, IsDefault = true
        });
        Assert.Equal("Japanese AC3 stereo", label.Title);
        Assert.Equal("日语", label.LanguageName);
        Assert.Equal("日语 · 48 kHz · 192 kbps · 默认", label.DetailLine);
    }

    [Fact]
    public void ChineseAudioIsMandarinUnlessCantonese()
    {
        Assert.Equal("国语", TrackLabelFormatter.LanguageName("chi", TrackKind.Audio, "Chinese AAC stereo"));
        Assert.Equal("粤语", TrackLabelFormatter.LanguageName("chi", TrackKind.Audio, "Cantonese"));
        Assert.Equal("粤语", TrackLabelFormatter.LanguageName("yue", TrackKind.Audio));
    }

    [Fact]
    public void ChineseSubtitleVariants()
    {
        Assert.Equal("简体中文", TrackLabelFormatter.LanguageName("chi", TrackKind.Subtitle, "Chinese Simplified (ASS)"));
        Assert.Equal("繁体中文", TrackLabelFormatter.LanguageName("chi", TrackKind.Subtitle, "Chinese Traditional"));
        Assert.Equal("繁体中文", TrackLabelFormatter.LanguageName("zh-TW", TrackKind.Subtitle));
        Assert.Equal("简体中文", TrackLabelFormatter.LanguageName("chs", TrackKind.Subtitle));
        Assert.Equal("简繁中文", TrackLabelFormatter.LanguageName("zho", TrackKind.Subtitle, "简繁双语"));
        Assert.Equal("中文", TrackLabelFormatter.LanguageName("chi", TrackKind.Subtitle, "Chinese"));
    }

    [Fact]
    public void UntaggedExternalSubtitleUsesTitleHints()
    {
        Assert.Equal("简体中文", TrackLabelFormatter.LanguageName(null, TrackKind.Subtitle, "简日双语"));
        Assert.Null(TrackLabelFormatter.LanguageName(null, TrackKind.Subtitle, "Signs"));
    }

    [Fact]
    public void UnknownCodesAreHidden()
    {
        Assert.Null(TrackLabelFormatter.LanguageName("und", TrackKind.Audio));
        Assert.Null(TrackLabelFormatter.LanguageName("", TrackKind.Audio));
    }

    [Fact]
    public void FlagsAndSuffixStripping()
    {
        var label = TrackLabelFormatter.Label(new TrackAttributes
        {
            Kind = TrackKind.Subtitle, Index = 3, Language = "eng", DisplayTitle = "English - SUBRIP - Forced - External",
            IsForced = true, IsExternal = true
        });
        Assert.Equal("English - SUBRIP", label.Title);
        Assert.Equal("英语 · 强制 · 外挂", label.DetailLine);
    }

    [Fact]
    public void FallbackTitle()
    {
        var label = TrackLabelFormatter.Label(new TrackAttributes { Kind = TrackKind.Audio, Index = 2 });
        Assert.Equal("音轨 2", label.Title);
        Assert.Null(label.DetailLine);
    }
}

public class TrackTitleCleanupTests
{
    [Fact]
    public void FlagInsideParentheses()
    {
        Assert.Equal("Chinese Simplified (ASS)", TrackLabelFormatter.StripFlagSuffixes("Chinese Simplified (默认 ASS)"));
        Assert.Equal("Chinese Traditional (ASS)", TrackLabelFormatter.StripFlagSuffixes("Chinese Traditional (ASS)"));
        Assert.Equal("Japanese AAC", TrackLabelFormatter.StripFlagSuffixes("Japanese (Default Forced) AAC"));
    }
}

public class SubtitleCodecTitleTests
{
    /// <summary>Emby 给无标题字幕的显示标题只有编码名（「(SUBRIP)」），显示为 SRT。</summary>
    [Fact]
    public void CodecOnlyTitleBecomesFormatName()
    {
        var label = TrackLabelFormatter.Label(new TrackAttributes
        {
            Kind = TrackKind.Subtitle, Index = 3, Language = "chi", DisplayTitle = "(SUBRIP)", Codec = "subrip"
        });
        Assert.Equal("SRT", label.Title);
    }
}
