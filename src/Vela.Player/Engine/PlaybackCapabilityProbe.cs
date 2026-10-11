using Vela.Core;

namespace Vela.Player;

/// <summary>
/// 生成发给服务器的设备能力。目前按内核给出保守的固定值，尚未做逐机实测（显示器 HDR、AV1 硬解、音频直通）：
/// 声明「支持」而实际不支持会让服务器给出播不了的直放流，所以拿不准的一律按不支持处理，由服务器转码。
/// </summary>
public static class PlaybackCapabilityProbe
{
    public static PlaybackCapabilities For(PlaybackEngineKind kind) => kind switch
    {
        // mpv：FFmpeg 解码全部常见编码（AV1 用 dav1d 软解兜底），HDR10 在 SDR 显示器上做色调映射；
        // 杜比视界 Profile 5 需要 gpu-next 渲染器做色彩转换，当前输出链路未启用，交给服务器处理。
        PlaybackEngineKind.Mpv => new PlaybackCapabilities { SupportsAV1 = true, SupportsDolbyVision = false, SupportsHDR10 = true },
        // 系统内核：AV1 取决于是否装了「AV1 视频扩展」，HDR 取决于显示器与系统设置，均未探测。
        _ => new PlaybackCapabilities { SupportsAV1 = false, SupportsDolbyVision = false, SupportsHDR10 = false }
    };
}
