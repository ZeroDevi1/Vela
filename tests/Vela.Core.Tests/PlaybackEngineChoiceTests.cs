using Vela.Core;
using static Vela.Core.PlaybackEngineChoice;

namespace Vela.Core.Tests;

/// <summary>
/// 起播内核选择：请求能力档 → 是否因片源限制 / 内嵌字幕换内核 → 实际内核。
/// 对应 macOS 的 PlaybackEngineChoiceTests；按计划 §2.3，Windows 的「自动」默认 mpv，限制表为 <see cref="MpvLimitation"/>。
/// </summary>
public class PlaybackEngineChoiceTests
{
    [Fact]
    public void RequestedEngineFollowsModeUnlessServerDownscaled()
    {
        Assert.Equal(PlaybackEngineKind.Mpv, RequestedEngine(PlaybackEngineMode.Mpv, serverDownscaled: false));
        // 「服务器转码为 4K」的码流交给系统内核。
        Assert.Equal(PlaybackEngineKind.System, RequestedEngine(PlaybackEngineMode.Mpv, serverDownscaled: true));
        Assert.Equal(PlaybackEngineKind.Mpv, RequestedEngine(PlaybackEngineMode.Auto, serverDownscaled: false));
        Assert.Equal(PlaybackEngineKind.System, RequestedEngine(PlaybackEngineMode.System, serverDownscaled: false));
    }

    [Fact]
    public void OnlyAutoModeSwitchesForPlayerSideSubtitle()
    {
        static bool Switches(PlaybackEngineMode mode, PlaybackEngineKind requested, bool downscaled, bool needsPlayer) =>
            SwitchesToMpvForSubtitle(mode, requested, downscaled, needsPlayer);

        Assert.True(Switches(PlaybackEngineMode.Auto, PlaybackEngineKind.System, false, true));
        Assert.False(Switches(PlaybackEngineMode.System, PlaybackEngineKind.System, false, true));
        Assert.False(Switches(PlaybackEngineMode.Auto, PlaybackEngineKind.System, true, true));
        Assert.False(Switches(PlaybackEngineMode.Auto, PlaybackEngineKind.System, false, false));
        Assert.False(Switches(PlaybackEngineMode.Mpv, PlaybackEngineKind.Mpv, false, true));
    }

    /// <summary>片源有系统内核才能处理的特性时，自动模式不为字幕切到 mpv；P7 两个内核相当，照常切换。</summary>
    [Fact]
    public void AutoModeKeepsSystemEngineForSystemOnlyFeatures()
    {
        static bool Switches(MpvLimitation? limitation) =>
            SwitchesToMpvForSubtitle(PlaybackEngineMode.Auto, PlaybackEngineKind.System, false, true, limitation);

        Assert.False(Switches(MpvLimitation.DiscImage));
        Assert.True(Switches(MpvLimitation.DolbyVisionProfile7));
        Assert.True(Switches(null));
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

    [Fact]
    public void TranscodedStreamAlwaysUsesSystemEngine()
    {
        Assert.Equal(PlaybackEngineKind.Mpv, PlaybackEngine(PlaybackEngineKind.Mpv, isDirectPlay: true));
        Assert.Equal(PlaybackEngineKind.System, PlaybackEngine(PlaybackEngineKind.Mpv, isDirectPlay: false));
        Assert.Equal(PlaybackEngineKind.System, PlaybackEngine(PlaybackEngineKind.System, isDirectPlay: true));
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
    /// <summary>转封装播放的 MKV 内嵌文本字幕要由播放器自己读取（改用 mpv），否则服务器需读完整个文件。</summary>
    [Fact]
    public void EmbeddedTextSubtitleInRemuxedMkvNeedsPlayer()
    {
        Assert.True(NeedsPlayerSideSubtitle(isTranscode: true, "mkv", isEmbeddedText: true));
        Assert.True(NeedsPlayerSideSubtitle(isTranscode: true, "matroska,webm", isEmbeddedText: true));
    }

    [Fact]
    public void DirectPlayExternalOrSystemContainersUseServerSubtitle()
    {
        Assert.False(NeedsPlayerSideSubtitle(isTranscode: false, "mkv", isEmbeddedText: true));
        Assert.False(NeedsPlayerSideSubtitle(isTranscode: true, "mkv", isEmbeddedText: false));
        Assert.False(NeedsPlayerSideSubtitle(isTranscode: true, "mov,mp4,m4a", isEmbeddedText: true));
    }

    [Fact]
    public void RemuxKeepsVideoLossless()
    {
        Assert.False(ReencodesVideo(["ContainerNotSupported", "AudioCodecNotSupported"]));
        Assert.True(ReencodesVideo(["VideoCodecNotSupported"]));
    }
}
