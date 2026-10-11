namespace Vela.Core;

/// <summary>播放内核偏好（设置项）。</summary>
public enum PlaybackEngineMode
{
    /// <summary>
    /// 优先 mpv 直放原文件（格式覆盖、硬解与 HDR 输出更稳）；服务器要求转码为 HLS 时交给系统内核。
    /// 与 macOS 版相反（那边「自动」为系统内核），因为桌面没有能效顾虑。
    /// </summary>
    Auto,
    /// <summary>始终使用系统内核（Windows.Media.Playback）。MKV 等由服务器转封装，内嵌字幕也交给服务器提取。</summary>
    System,
    /// <summary>始终使用 mpv 直放原文件。</summary>
    Mpv
}

/// <summary>实际承担播放的内核。</summary>
public enum PlaybackEngineKind { System, Mpv }

/// <summary>mpv 相对系统内核的限制：自动模式据此改用系统内核，用户手动使用 mpv 时提示。</summary>
/// <remarks>条目只含已由代码路径确定的两项；杜比视界 / 全景声相关条目待 W5 在真机实测后按计划 §5.2 补充。</remarks>
public enum MpvLimitation
{
    /// <summary>原盘：不直接读取原盘结构，只能由服务器转封装后用系统内核播放。</summary>
    DiscImage,
    /// <summary>杜比视界 P7（蓝光双层）：只播放 HDR10 基础层，与系统内核经服务器转码的效果相当。</summary>
    DolbyVisionProfile7
}

public static class PlaybackEngineExtensions
{
    /// <summary>存储值；<c>auto</c> / <c>system</c> 与 macOS 版一致，直放内核在 Windows 上为 <c>mpv</c>。</summary>
    public static string StorageValue(this PlaybackEngineMode mode) => mode switch
    {
        PlaybackEngineMode.Auto => "auto",
        PlaybackEngineMode.System => "system",
        PlaybackEngineMode.Mpv => "mpv",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>读取存储值；未知值（含 macOS 的 <c>ksplayer</c>）为 null，由调用方回到默认的「自动」。</summary>
    public static PlaybackEngineMode? ParseMode(string? raw) => raw switch
    {
        "auto" => PlaybackEngineMode.Auto,
        "system" => PlaybackEngineMode.System,
        "mpv" => PlaybackEngineMode.Mpv,
        _ => null
    };

    public static string Title(this PlaybackEngineMode mode) => mode switch
    {
        PlaybackEngineMode.Auto => "自动",
        PlaybackEngineMode.System => "系统",
        PlaybackEngineMode.Mpv => "mpv",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>是否直放原文件（按 mpv 能力向服务器请求，MKV 等不转码）。</summary>
    public static bool DirectPlaysOriginal(this PlaybackEngineKind engine) => engine != PlaybackEngineKind.System;

    /// <summary>自动模式是否因此改用系统内核。P7 两个内核都只能按基础层播放，不影响选择。</summary>
    public static bool PrefersSystem(this MpvLimitation limitation) => limitation != MpvLimitation.DolbyVisionProfile7;

    /// <summary>播放页提示。</summary>
    public static string Message(this MpvLimitation limitation) => limitation switch
    {
        MpvLimitation.DiscImage => "蓝光 / DVD 原盘由服务器转封装播放，已使用系统内核",
        MpvLimitation.DolbyVisionProfile7 => "杜比视界 Profile 7 按 HDR10 基础层播放",
        _ => throw new ArgumentOutOfRangeException(nameof(limitation))
    };
}

/// <summary>
/// 内核选择规则（纯函数，单测覆盖）。起播流程：
/// 1. <see cref="RequestedEngine"/> 决定按哪个内核的能力向服务器请求播放信息；
/// 2. 自动模式下片源有 mpv 处理不了的特性时，<see cref="SwitchesToSystemForLimitation"/> 改按系统内核重新请求；
///    按系统内核请求且需要播放器读取内嵌字幕时，<see cref="SwitchesToMpvForSubtitle"/> 改按 mpv 重新请求；
/// 3. 拿到服务器结果后由 <see cref="PlaybackEngine"/> 定出实际内核（服务器仍要求转码时 HLS 交给系统内核）。
/// </summary>
public static class PlaybackEngineChoice
{
    /// <summary>片源中与内核选择有关的特性（来自服务器媒体信息）。</summary>
    /// <param name="IsDiscImage">蓝光 / DVD 原盘（BDMV、VIDEO_TS 或 ISO）。</param>
    /// <param name="DolbyVisionProfile">杜比视界 Profile；非杜比视界为 null。</param>
    public sealed record SourceTraits(bool IsDiscImage = false, int? DolbyVisionProfile = null);

    /// <param name="serverDownscaled">当前条目已改为「服务器转码为 4K」，服务器缩放后的码流交给系统内核。</param>
    public static PlaybackEngineKind RequestedEngine(PlaybackEngineMode mode, bool serverDownscaled)
    {
        if (serverDownscaled) return PlaybackEngineKind.System;
        return mode == PlaybackEngineMode.System ? PlaybackEngineKind.System : PlaybackEngineKind.Mpv;
    }

    /// <summary>
    /// 自动模式下按 mpv 请求后，片源有系统内核才能处理的特性（<see cref="PrefersSystem"/>）时改用系统内核。
    /// 用户明确选了 mpv 时不切换，只提示。
    /// </summary>
    public static bool SwitchesToSystemForLimitation(PlaybackEngineMode mode, PlaybackEngineKind requested, MpvLimitation? limitation) =>
        requested == PlaybackEngineKind.Mpv && mode == PlaybackEngineMode.Auto && limitation?.PrefersSystem() == true;

    /// <summary>
    /// 自动模式下按系统内核请求后，要显示的字幕需要播放器读取（见 <see cref="NeedsPlayerSideSubtitle"/>）时改用 mpv。
    /// 用户选了「系统」时不切换（字幕交给服务器提取，可能较慢）；片源有系统内核才能处理的特性时也不切换。
    /// </summary>
    public static bool SwitchesToMpvForSubtitle(
        PlaybackEngineMode mode, PlaybackEngineKind requested, bool serverDownscaled, bool subtitleNeedsPlayer,
        MpvLimitation? limitation = null) =>
        requested == PlaybackEngineKind.System && mode == PlaybackEngineMode.Auto && !serverDownscaled && subtitleNeedsPlayer
            && limitation?.PrefersSystem() != true;

    /// <summary>mpv 播放该片源时不如系统内核之处；null 为没有差别。原盘优先于其他条目。</summary>
    public static MpvLimitation? MpvLimitationFor(SourceTraits traits)
    {
        if (traits.IsDiscImage) return MpvLimitation.DiscImage;
        if (traits.DolbyVisionProfile == 7) return MpvLimitation.DolbyVisionProfile7;
        return null;
    }

    /// <summary>实际使用的内核：只有按直放内核请求且服务器允许直放原文件时才用该内核，否则（服务器转码为 HLS）用系统内核。</summary>
    public static PlaybackEngineKind PlaybackEngine(PlaybackEngineKind requested, bool isDirectPlay) =>
        requested.DirectPlaysOriginal() && isDirectPlay ? requested : PlaybackEngineKind.System;

    /// <summary>
    /// 是否需要由播放器自己从视频流读取字幕（于是改用 mpv 直放）：转封装播放（系统框架打不开的容器，如 MKV）中的内嵌文本字幕。
    /// 这类字幕若交给服务器提取，需要读完整个视频文件，网盘上的大文件可能要数分钟。
    /// </summary>
    /// <param name="container">服务器给出的容器名，可为逗号分隔的多个别名。</param>
    public static bool NeedsPlayerSideSubtitle(bool isTranscode, string? container, bool isEmbeddedText)
    {
        if (!isTranscode || !isEmbeddedText) return false;
        var containers = (container ?? "").ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries);
        return !containers.Any(name => name is "mp4" or "m4v" or "mov");
    }

    /// <summary>服务器给出的 <c>TranscodeReasons</c> 是否意味着重新编码视频；只涉及容器 / 音频时视频流为复制，画质无损。</summary>
    public static bool ReencodesVideo(IEnumerable<string> reasons) => reasons.Any(reason =>
        reason.StartsWith("Video", StringComparison.Ordinal) || reason.Contains("Bitrate", StringComparison.Ordinal)
        || reason.StartsWith("Subtitle", StringComparison.Ordinal) || reason.StartsWith("Interlaced", StringComparison.Ordinal)
        || reason.StartsWith("RefFrames", StringComparison.Ordinal) || reason.StartsWith("AnamorphicVideo", StringComparison.Ordinal));
}
