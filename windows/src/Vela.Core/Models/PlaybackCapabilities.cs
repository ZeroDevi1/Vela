namespace Vela.Core;

/// <summary>本机 CPU 软件解码性能档位，用于决定无 GPU 硬解的视频编码是按上限软解直连还是交由服务器转码。</summary>
public enum CpuDecodeTier
{
    /// <summary>低性能 CPU（≤ 4 逻辑核心或低内存）：重负载现代编码无硬解时不声明直连，由服务器转码。</summary>
    Weak,
    /// <summary>主流 CPU（5–11 逻辑核心）：无硬解的现代编码限 1080p 直连，4K 及以上由服务器转码。</summary>
    Standard,
    /// <summary>高性能多核 CPU（≥ 12 逻辑核心且 ≥ 8 GB 内存）：支持更高分辨率软件直连，超高分辨率仍交由服务器转码。</summary>
    Strong
}

/// <summary>单个视频编码在本机的解码能力（来源于 GPU 硬件解码探测与 CPU 软解档位评估）。</summary>
/// <param name="Codec">服务端标准编码名（如 <c>h264</c>、<c>hevc</c>、<c>vp9</c>、<c>av1</c>）。</param>
/// <param name="HardwareAccelerated">是否由 GPU / 专用视频解码单元硬件加速。</param>
/// <param name="MaxWidth">该编码允许直连的最大视频宽度（像素）；null 表示不额外限制。</param>
/// <param name="Supports10Bit">硬件解码器是否支持 10-bit 色深（如 HEVC Main 10 / VP9 Profile 2）。</param>
public sealed record VideoCodecCapability(string Codec, bool HardwareAccelerated, int? MaxWidth = null, bool Supports10Bit = true);

/// <summary>
/// 当前设备与播放内核的解码能力，用于生成发给服务器的 DeviceProfile。
/// 由 Vela.Player 按设备 CPU / GPU 实测生成，网络层只消费，不自行猜测设备型号。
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
    /// 用于本机解码器打不开的超高分辨率片源（如 8192 宽的 8K VR）或用户指定的串流画质上限。
    /// </summary>
    public int? MaxVideoWidth { get; init; }
    /// <summary>视频高度上限（像素）；null 为不限制。与 <see cref="MaxVideoWidth"/> 配合，确保服务端严格按所选画质档位缩放分辨率。</summary>
    public int? MaxVideoHeight { get; init; }
    /// <summary>音频转码模式；<see cref="AudioTranscodeMode.Auto"/> 时沿用 <see cref="MaxAudioChannels"/> 与 <see cref="SupportsEAC3"/>。</summary>
    public AudioTranscodeMode AudioTranscodeMode { get; init; } = AudioTranscodeMode.Auto;
    /// <summary>
    /// 按本机 GPU 硬件解码与 CPU 软解能力动态生成的视频编码清单；非空时替代静态白名单构造 DeviceProfile，
    /// 并为有宽度上限的编码附加按 Codec 生效的 <c>CodecProfile</c> 条件，使超限片源自动转码。
    /// </summary>
    public IReadOnlyList<VideoCodecCapability>? VideoCodecs { get; init; }
    /// <summary>本机 CPU 软件解码性能档位；在未提供 <see cref="VideoCodecs"/> 时用于推导保守的软件直连边界。</summary>
    public CpuDecodeTier CpuTier { get; init; } = CpuDecodeTier.Standard;
}
