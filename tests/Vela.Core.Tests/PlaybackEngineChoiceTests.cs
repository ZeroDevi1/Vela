using Vela.Core;
using static Vela.Core.PlaybackEngineChoice;

namespace Vela.Core.Tests;

/// <summary>
/// 起播内核选择：请求能力档 → 是否因片源限制换内核。
/// 对应 macOS 的 PlaybackEngineChoiceTests；按计划 §2.3，Windows 的「自动」默认 mpv，限制表为 <see cref="MpvLimitation"/>。
/// </summary>
public class PlaybackEngineChoiceTests
{
    [Fact]
    public void RequestedEngineFollowsMode()
    {
        Assert.Equal(PlaybackEngineKind.Mpv, RequestedEngine(PlaybackEngineMode.Mpv));
        Assert.Equal(PlaybackEngineKind.Mpv, RequestedEngine(PlaybackEngineMode.Auto));
        Assert.Equal(PlaybackEngineKind.System, RequestedEngine(PlaybackEngineMode.System));
    }

    /// <summary>自动模式按 mpv 请求后遇到原盘改用系统内核；用户明确选 mpv 时不切换。</summary>
    [Fact]
    public void AutoModeSwitchesToSystemForMpvLimitation()
    {
        Assert.True(SwitchesToSystemForLimitation(PlaybackEngineMode.Auto, PlaybackEngineKind.Mpv, MpvLimitation.DiscImage));
        Assert.False(SwitchesToSystemForLimitation(PlaybackEngineMode.Auto, PlaybackEngineKind.Mpv, MpvLimitation.DolbyVisionProfile7));
        Assert.False(SwitchesToSystemForLimitation(PlaybackEngineMode.Auto, PlaybackEngineKind.Mpv, null));
        Assert.False(SwitchesToSystemForLimitation(PlaybackEngineMode.Mpv, PlaybackEngineKind.Mpv, MpvLimitation.DiscImage));
        Assert.False(SwitchesToSystemForLimitation(PlaybackEngineMode.Auto, PlaybackEngineKind.System, MpvLimitation.DiscImage));
    }

    [Fact]
    public void MpvLimitationsBySource()
    {
        Assert.Null(MpvLimitationFor(new SourceTraits()));
        // 原盘优先：mpv 无论如何读不了。
        Assert.Equal(MpvLimitation.DiscImage, MpvLimitationFor(new SourceTraits(IsDiscImage: true, DolbyVisionProfile: 7)));
        // P5 / P8 由 libplacebo 映射，不构成限制。
        Assert.Null(MpvLimitationFor(new SourceTraits(DolbyVisionProfile: 5)));
        Assert.Null(MpvLimitationFor(new SourceTraits(DolbyVisionProfile: 8)));
        Assert.Equal(MpvLimitation.DolbyVisionProfile7, MpvLimitationFor(new SourceTraits(DolbyVisionProfile: 7)));
    }

    /// <summary>其他平台 / 已移除内核的存储值不解析（设置读取时回到默认值）。</summary>
    [Fact]
    public void ForeignEngineRawValuesAreRejected()
    {
        Assert.Null(PlaybackEngineExtensions.ParseMode("ksplayer"));
        Assert.Null(PlaybackEngineExtensions.ParseMode("libmpv"));
        Assert.Null(PlaybackEngineExtensions.ParseMode("vlc"));
        Assert.Equal(PlaybackEngineMode.Mpv, PlaybackEngineExtensions.ParseMode("mpv"));
    }
}

public class EngineChoiceTests
{
    [Fact]
    public void RemuxKeepsVideoLossless()
    {
        Assert.False(ReencodesVideo(["ContainerNotSupported", "AudioCodecNotSupported"]));
        Assert.True(ReencodesVideo(["VideoCodecNotSupported"]));
    }
}
