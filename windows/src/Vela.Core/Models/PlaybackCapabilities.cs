namespace Vela.Core;

/// <summary>
/// 当前设备与播放内核的解码能力，用于生成发给服务器的 DeviceProfile。
/// 由 Vela.Player 按设备实测生成，网络层只消费，不自行猜测设备型号。
/// </summary>
public sealed record PlaybackCapabilities
{
    /// <summary>硬件 AV1 解码；软件解码 4K AV1 会严重掉帧。</summary>
    public required bool SupportsAV1 { get; init; }
    public bool SupportsHEVC { get; init; } = true;
    /// <summary>杜比视界 Profile 5 / 8.x 单层。</summary>
    public required bool SupportsDolbyVision { get; init; }
    public required bool SupportsHDR10 { get; init; }
    /// <summary>音频最大声道数（直通或解码后下混前）。</summary>
    public int MaxAudioChannels { get; init; } = 8;
    /// <summary>E-AC3（含杜比全景声 JOC）直通；false 时服务器把 E-AC3 转为 AC3 / AAC。</summary>
    public bool SupportsEAC3 { get; init; } = true;
    /// <summary>直放与转码的码率上限，单位 bit/s。</summary>
    public int MaxStreamingBitrate { get; init; } = 160_000_000;
    /// <summary>
    /// 视频宽度上限（像素）；null 为不限制。超过时服务器缩小分辨率重新编码，
    /// 用于本机解码器打不开的超高分辨率片源（如 8192 宽的 8K VR）。
    /// </summary>
    public int? MaxVideoWidth { get; init; }
}
