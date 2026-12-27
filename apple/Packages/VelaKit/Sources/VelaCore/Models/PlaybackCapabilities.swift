import Foundation

/// 本机 CPU 软件解码性能档位，用于决定无 VideoToolbox 硬解的视频编码是按上限软解直连还是交由服务器转码。
public enum CPUDecodeTier: String, Sendable, Hashable {
    /// 轻量设备（≤ 4 核或低内存）：无硬解的重编码不声明直连，由服务器转码。
    case weak
    /// 主流 Apple 芯片 / 移动端：无硬解的现代编码限 1080p 软解直连，4K 及以上由服务器转码。
    case standard
    /// 高性能多核 Mac（≥ 8 核且 ≥ 16 GB 内存）：支持更高分辨率软件直连，4K AV1 无硬解仍按保守上限控制。
    case strong
}

/// 单个视频编码在本机的解码能力（来源于 VideoToolbox 硬件探测与 CPU 软解档位）。
public struct VideoCodecCapability: Sendable, Hashable {
    public var codec: String
    public var hardwareAccelerated: Bool
    /// 该编码允许直连的最大视频宽度（像素）；nil 表示不额外限制。
    public var maxWidth: Int?

    public init(codec: String, hardwareAccelerated: Bool, maxWidth: Int? = nil) {
        self.codec = codec
        self.hardwareAccelerated = hardwareAccelerated
        self.maxWidth = maxWidth
    }
}

/// 当前设备与播放内核的解码能力，用于生成发给服务器的 DeviceProfile。
///
/// 由 VelaPlayer 按设备实测（VideoToolbox 硬件解码 + CPU 算力 / AVPlayer）生成，网络层只消费，不自行猜测设备型号。
public struct PlaybackCapabilities: Sendable, Hashable {
    /// 硬件 AV1 解码：A17 Pro / M3 及之后的芯片才有，软件解码 4K AV1 会严重掉帧。
    public var supportsAV1: Bool
    public var supportsHEVC: Bool
    /// 杜比视界 Profile 5 / 8.x 单层；AVPlayer 不支持 Profile 7 双层。
    public var supportsDolbyVision: Bool
    public var supportsHDR10: Bool
    /// 音频最大声道数（直通或解码后下混前）。
    public var maxAudioChannels: Int
    /// E-AC3（含杜比全景声 JOC）直通；false 时服务器把 E-AC3 转为 AC3 / AAC。
    public var supportsEAC3: Bool
    /// 直放与转码的码率上限，单位 bit/s。
    public var maxStreamingBitrate: Int
    /// 视频宽度上限（像素）；nil 为不限制。超过时服务器缩小分辨率重新编码，用于本机解码器打不开的超高分辨率
    /// 片源（如 8192 宽的 8K VR）或用户指定的串流清晰度上限。
    public var maxVideoWidth: Int?
    /// 视频高度上限（像素）；nil 为不限制。与 `maxVideoWidth` 配合，确保服务端严格按所选画质档位缩放分辨率。
    public var maxVideoHeight: Int?
    /// 音频转码模式；`.auto` 时沿用 `maxAudioChannels` 与 `supportsEAC3` 配置。
    public var audioTranscodeMode: AudioTranscodeMode
    /// 按本机 GPU/媒体引擎硬解与 CPU 软解能力动态生成的视频编码清单；非空时替代硬编码白名单构造 DeviceProfile。
    public var videoCodecs: [VideoCodecCapability]?
    /// 本机 CPU 软解性能档位。
    public var cpuTier: CPUDecodeTier

    public init(
        supportsAV1: Bool,
        supportsHEVC: Bool = true,
        supportsDolbyVision: Bool,
        supportsHDR10: Bool,
        maxAudioChannels: Int = 8,
        supportsEAC3: Bool = true,
        maxStreamingBitrate: Int = 160_000_000,
        maxVideoWidth: Int? = nil,
        maxVideoHeight: Int? = nil,
        audioTranscodeMode: AudioTranscodeMode = .auto,
        videoCodecs: [VideoCodecCapability]? = nil,
        cpuTier: CPUDecodeTier = .standard
    ) {
        self.maxVideoWidth = maxVideoWidth
        self.maxVideoHeight = maxVideoHeight
        self.audioTranscodeMode = audioTranscodeMode
        self.supportsEAC3 = supportsEAC3
        self.supportsAV1 = supportsAV1
        self.supportsHEVC = supportsHEVC
        self.supportsDolbyVision = supportsDolbyVision
        self.supportsHDR10 = supportsHDR10
        self.maxAudioChannels = maxAudioChannels
        self.maxStreamingBitrate = maxStreamingBitrate
        self.videoCodecs = videoCodecs
        self.cpuTier = cpuTier
    }
}
