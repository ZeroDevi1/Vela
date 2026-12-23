import AVFoundation
import AVKit
import CoreGraphics
import Foundation
import VelaCore

/// 自适应跳转过渡的视觉状态（彻底摒弃纯黑幕布）：
/// - 快速已缓冲跳转时 `bridgeVisible` 恒为 `false`，直接跳过绘制实现零遮挡、零过度绘制；
/// - 存在目标邻近关键帧时，以轻度柔焦 + 微幅跟焦缩放铺底，在真实目标帧就绪后平滑溶出；
/// - 无可用关键帧且解码超时宽限时，仅在渲染表面保留的旧帧上叠加轻度柔暗（24%），保持画面连续感；
/// - 后台预缓冲超过宽限时长后，通过 `prebufferingTarget` 在控制层隐藏时展示顶部轻量时间胶囊。
public struct SeekTransitionState: Equatable, @unchecked Sendable {
    public var bridgeVisible: Bool
    public var previewFrame: CGImage?
    public var prebufferingTarget: TimeInterval?

    public init(
        bridgeVisible: Bool = false,
        previewFrame: CGImage? = nil,
        prebufferingTarget: TimeInterval? = nil
    ) {
        self.bridgeVisible = bridgeVisible
        self.previewFrame = previewFrame
        self.prebufferingTarget = prebufferingTarget
    }

    public static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.bridgeVisible == rhs.bridgeVisible
            && lhs.prebufferingTarget == rhs.prebufferingTarget
            && lhs.previewFrame === rhs.previewFrame
    }
}

/// 自适应跳转过渡的统一阈值与余弦包络工具（对齐参考端 Vela 的人性化节奏）。
public enum SeekTransitionPolicy {
    /// 跳转距离超过该值且目标未缓存时，启用后台预缓冲后再跳转。
    public static let prebufferMinJump: TimeInterval = 1.5
    /// KSPlayer 后台预缓冲跳转目标时长（秒），临近片尾时按剩余时长自动下调。
    public static let ksPrebufferTargetDuration: TimeInterval = 5.0
    /// KSPlayer 后台预缓冲（磁盘预读 / macOS 影子双解码器）最长兜底等待时间（毫秒）。
    public static let ksPrebufferTimeoutMs: Int = 10_000
    /// macOS KSPlayer 影子双解码器预热时，当前播放位置至少需保留的连续缓冲时长（秒）。
    public static let ksShadowMinCurrentAhead: TimeInterval = 2.0
    /// 播放中跳转距离超过该值时，启用余弦音频微衰减与自适应视觉衔接，消除切点爆音。
    public static let audioSoftenMinJump: TimeInterval = 0.6
    /// 后台预缓冲超过该宽限时再展示轻量目标时间胶囊，快网场景保持零打扰。
    public static let prebufferHintDelayMs: Int = 350
    /// 跳转解码耗时超过该宽限时才浮现柔焦/柔暗桥接层，已缓冲快跳全程零遮挡。
    public static let visualBridgeDelayMs: Int = 160
    /// 视觉桥接层允许复用的目标邻近关键帧最大时间差（秒）。
    public static let bridgeFrameMaxDelta: TimeInterval = 6.0
    /// 跳转音频微衰减谷底增益（约 -28dB，既消爆音又无突兀静音真空感）。
    public static let audioDuckFloor: Float = 0.04
    /// 普通快跳音频微衰减时长（毫秒），低于人类响应感知阈值。
    public static let audioDuckOutFastMs: Int = 45
    /// 长距离预缓冲后切帧的音频微衰减时长（毫秒）。
    public static let audioDuckOutLongMs: Int = 60
    /// 快跳后音频余弦平滑回升时长（毫秒）。
    public static let audioSwellInFastMs: Int = 120
    /// 桥接层溶出时音频余弦平滑回升时长（毫秒）。
    public static let audioSwellInLongMs: Int = 170
    /// 音频余弦包络步长（毫秒）。
    public static let audioFadeStepMs: Int = 10
    /// 等待目标首帧解码完成的最长兜底时间（毫秒）。
    public static let readyWaitTimeoutMs: Int = 1_500
    /// 解码等待超过该值时，在撤离桥接层前留出渲染表面提交余量（毫秒）。
    public static let settleMinWaitMs: Int = 40
    /// 首帧就绪后等待渲染表面提交呈现的微短余量（毫秒）。
    public static let postReadySettleMs: Int = 24
    /// 桥接层淡出完成后回收临时预览帧引用的延时（毫秒）。
    public static let bridgeFadeOutCleanupMs: Int = 260

    /// 起止斜率为零的余弦 S 曲线（0 → 1），连续打断跳转时不会产生音量跳变或爆音。
    public static func cosineEase(_ linear: Double) -> Float {
        let clamped = min(max(linear, 0), 1)
        return Float(0.5 * (1.0 - cos(.pi * clamped)))
    }
}

/// 可替换的播放内核。界面与手势只依赖此协议；AVPlayer 为默认内核，KSPlayer 为备选内核。
///
/// 实现类型须为 `@Observable`，界面通过读取属性自动订阅变化。
@MainActor
public protocol PlaybackEngine: AnyObject {
    var kind: PlaybackEngineKind { get }
    var status: PlaybackStatus { get }
    /// 当前位置与总时长，单位秒；直播或未知时长时 `duration` 为 0。
    var currentTime: TimeInterval { get }
    var duration: TimeInterval { get }
    /// 已缓冲到的位置（秒）。
    var bufferedTime: TimeInterval { get }
    /// 所有已缓存的时间区间（按起点升序且已合并）；用于进度条灰色缓存段展示。
    var bufferedRanges: [ClosedRange<TimeInterval>] { get }
    /// 正在定位的目标；定位完成前仍用实际播放位置上报进度。
    var pendingSeekPosition: TimeInterval? { get }
    /// 是否正在「保持原视频继续播放、后台预缓冲目标位置」阶段。
    var isPrebufferingSeek: Bool { get }
    /// 自适应跳转过渡状态（柔焦关键帧桥接 / 慢网柔暗 / 顶部轻量预缓冲胶囊）。
    var seekTransitionState: SeekTransitionState { get }
    /// 当前是否处于跳转过渡期（用于抑制短暂加载圈闪烁，待稳定超宽限再呈现）。
    var isSeekTransitionActive: Bool { get }
    /// 由控制器注入的邻近关键帧只读快照提供器（纯内存查找，不触发额外抽帧 I/O）。
    var seekBridgeFrameProvider: (@MainActor (TimeInterval) -> CGImage?)? { get set }
    var rate: Float { get }
    /// 最近测得的下载速度（bit/s）；未知时为 nil。用于「播放信息」判断卡顿是否因网络带宽不足。
    var networkThroughput: Double? { get }
    /// 缓冲恢复进度（0–100）；非缓冲状态或内核不回报时为 nil。
    var bufferingProgress: Int? { get }
    /// 是否静音。静音只关闭输出，不切换或禁用音轨；在 `load` 之前设置也会在起播后生效。
    var isMuted: Bool { get }
    /// 视频画面的显示尺寸（已应用像素宽高比）；未知或纯音频时为 `.zero`。界面据此计算画面在屏幕上的位置。
    var videoSize: CGSize { get }
    /// 直接从内核读取的当前位置（秒），不经过 0.25 秒的观察刷新；用于字幕等需要帧级同步的场景。
    var preciseCurrentTime: TimeInterval { get }
    /// 视频画面渲染目标；不同内核提供不同的表面类型。
    var surface: PlaybackSurface { get }

    /// 精准定位：跳到确切的帧（需从关键帧解码，较慢）；false 时跳到附近关键帧。
    var preciseSeeking: Bool { get set }
    /// 跳转前预缓冲切换：true 时跳转到未缓存位置先预缓冲再切换；false 时立即跳转。
    var prebufferSeeking: Bool { get set }

    /// 当前实际渲染帧率；未知时为 nil。按需读取（OSD 每秒一次），不做观察。
    func currentFrameRate() -> Double?

    func load(_ source: PlaybackSource)
    func play()
    func pause()
    func seek(to seconds: TimeInterval) async
    func setRate(_ rate: Float)
    func setMuted(_ muted: Bool)
    /// 在当前媒体内切换音轨（按音轨出现顺序，从 0 开始）。媒体内没有可切换的音轨时返回 false，
    /// 调用方应改为请求服务器重新选流。
    func selectAudioTrack(ordinal: Int) async -> Bool
    /// 截取当前画面；内核无法提供画面（未起播、纯音频）时返回 nil。
    func captureFrame() async -> CGImage?
    /// 释放解码与网络资源。调用后实例不再可用。
    func stop()
}

public extension PlaybackEngine {
    var bufferingProgress: Int? { nil }
}

// MARK: - 可选能力

// 内核特有的能力拆成可选协议，功能层按「能不能」判断（`engine as? any EmbeddedSubtitleProviding`），
// 不依赖具体内核类型。曾接入的 mpv / VLC 已移除（画中画、切换内核等问题多），只保留系统内核与 KSPlayer。

/// 能直接从视频流读取内嵌文本 / 图片字幕的内核（KSPlayer）。
@MainActor
public protocol EmbeddedSubtitleProviding: PlaybackEngine {
    /// 当前是否选中了内嵌字幕轨（选中后才由内核解码字幕包）。
    var hasEmbeddedSubtitle: Bool { get }
    /// 按内嵌字幕轨出现顺序（从 0 开始）选择；nil 关闭。
    func selectEmbeddedSubtitle(ordinal: Int?)
    func embeddedSubtitleText(at time: TimeInterval) -> String?
    func embeddedSubtitleImages(at time: TimeInterval) -> [EmbeddedSubtitleImage]
}

/// 位图与左上角坐标；坐标系是字幕自己的画布，4K 视频的 PGS 常使用 1920×1080 画布。
public struct EmbeddedSubtitleImage: Sendable {
    public let image: CGImage
    public let origin: CGPoint
    public let canvasSize: CGSize
}

/// 实际打开的码流信息；不能以服务器返回的原文件元数据替代转码后的格式。
public struct PlaybackMediaInfo: Sendable {
    public var video: String?
    public var videoParameters: String?
    public var dynamicRange: String?
    public var audio: String?
    /// 原文件直放时的实际音轨 stream index；HLS 的轨序号不能用来匹配原文件。
    public var audioStreamIndex: Int?

    public init(
        video: String? = nil,
        videoParameters: String? = nil,
        dynamicRange: String? = nil,
        audio: String? = nil,
        audioStreamIndex: Int? = nil
    ) {
        self.video = video
        self.videoParameters = videoParameters
        self.dynamicRange = dynamicRange
        self.audio = audio
        self.audioStreamIndex = audioStreamIndex
    }

    static func codecName(_ format: CMFormatDescription) -> String {
        let code = CMFormatDescriptionGetMediaSubType(format)
        switch code {
        case kCMVideoCodecType_H264: return "H.264"
        case kCMVideoCodecType_HEVC: return "HEVC"
        default: return String(decoding: [24, 16, 8, 0].map { UInt8((code >> $0) & 0xFF) }, as: UTF8.self)
        }
    }

    static func dynamicRange(_ format: CMFormatDescription) -> String {
        let codec = codecName(format)
        if ["dvh1", "dvhe"].contains(codec) { return "Dolby Vision" }
        let transfer = CMFormatDescriptionGetExtension(format, extensionKey: kCMFormatDescriptionExtension_TransferFunction) as? String
        if transfer == kCVImageBufferTransferFunction_SMPTE_ST_2084_PQ as String { return "HDR10" }
        if transfer == kCVImageBufferTransferFunction_ITU_R_2100_HLG as String { return "HLG" }
        return "SDR"
    }
}

@MainActor
public protocol PlaybackMediaInfoProviding: PlaybackEngine {
    var mediaInfo: PlaybackMediaInfo? { get }
}

/// 由内核自己提供画中画控制器的内核（自带画面视图、不使用 `AVPlayerLayer`，例如 KSPlayer）。
/// 系统内核走 `AVPlayerLayer` 原生画中画，不实现此协议。控制器可能在起播后才创建。
@MainActor
public protocol EnginePictureInPictureProviding: PlaybackEngine {
    var pictureInPictureController: AVPictureInPictureController? { get }
}

/// 画中画期间能把字幕叠进送出画面的内核（小窗里没有应用的字幕图层）。
@MainActor
protocol PictureInPictureSubtitleBurning: PlaybackEngine {
    func setPictureInPictureSubtitles(_ burner: SubtitleBurner?)
}

/// 自带画面视图、需由播放器同步画面比例的内核（系统内核由 `AVPlayerLayer.videoGravity` 处理）。
@MainActor
public protocol VideoGravityAdjustable: PlaybackEngine {
    func setGravity(_ gravity: PlayerController.VideoGravity)
}

/// VR 转平面渲染接管画面时，抑制内核自身隐藏图层上的重复入队与绘制。
@MainActor
protocol VRDisplaySuppressing: PlaybackEngine {
    func setDisplayEnqueueSuppressed(_ suppressed: Bool)
}

/// 能提供最近一帧解码画面（`CVPixelBuffer`）的内核；VR 转平面经此取帧。系统内核改用 `AVPlayerItemVideoOutput`。
@MainActor
public protocol DecodedFrameProviding: PlaybackEngine {
    func currentPixelBuffer() -> CVPixelBuffer?
}

/// 能报告「有声无画」等视频解码问题的内核，播放页据此提示换内核或服务器转码。
@MainActor
public protocol VideoDecodeDiagnosing: PlaybackEngine {
    /// 解码问题的用户可读说明；正常时为 nil。
    var videoDecodeIssue: String? { get }
}

/// 码流自带字幕轨（服务器 HLS 的 `SUBTITLES` 组，见 `ResolvedStream.urlWithSubtitlesInManifest`）的内核：
/// 平时字幕由应用绘制、字幕轨不选中；系统画中画（只渲染播放器自己的字幕轨）期间选中对应的轨。
@MainActor
public protocol ManifestSubtitleSelecting: PlaybackEngine {
    /// 选中码流中的字幕轨：优先按名称（服务器写入的 `NAME`，即字幕流的显示标题）匹配，否则按播放列表中的序号；
    /// `ordinal` 为 nil 时取消选中。返回是否成功（码流没有字幕组或该轨时为 false）。
    func selectManifestSubtitle(ordinal: Int?, name: String?) async -> Bool
}

/// 能报告送显画面 HDR10 静态元数据的内核（播放信息显示）。系统内核由 AVPlayer 内部处理，不报告。
@MainActor
public protocol HDRMetadataReporting: PlaybackEngine {
    /// 当前画面的母版显示 / 内容亮度元数据；SDR、片源未声明或尚未出帧时为 nil。
    var hdrStaticMetadata: HDRStaticMetadata? { get }
}

/// 可控制多声道音频是否交给系统空间化处理的内核（「原生音频」设置）。
@MainActor
public protocol MultichannelSpatializationConfigurable: PlaybackEngine {
    var allowsMultichannelSpatialization: Bool { get set }
}

extension PlaybackEngine {
    public var bufferedRanges: [ClosedRange<TimeInterval>] {
        guard bufferedTime.isFinite, currentTime.isFinite, bufferedTime > currentTime + 0.05 else { return [] }
        return [max(0, currentTime)...bufferedTime]
    }
    public var pendingSeekPosition: TimeInterval? { nil }
    public var isPrebufferingSeek: Bool { false }
    public var prebufferSeeking: Bool {
        get { false }
        set {}
    }
    public var seekTransitionState: SeekTransitionState { SeekTransitionState() }
    public var isSeekTransitionActive: Bool { false }
    public var seekBridgeFrameProvider: (@MainActor (TimeInterval) -> CGImage?)? {
        get { nil }
        set {}
    }

    /// 画面经 `AVPlayerLayer` 输出，可用系统原生画中画（含切后台自动进入）；否则需内核实现 `EnginePictureInPictureProviding`。
    public var supportsLayerPictureInPicture: Bool {
        if case .avPlayer = surface { return true }
        return false
    }

    /// 能为「VR 转平面」提供画面：系统内核经 `AVPlayerItemVideoOutput`，其余内核需实现 `DecodedFrameProviding`。
    public var supportsVRFrames: Bool {
        if case .avPlayer = surface { return true }
        return self is any DecodedFrameProviding
    }

    /// 内核能以任一方式进入系统画中画（原生图层或内核自带控制器）。macOS 不走系统画中画（见 `PlayerController.isMiniWindow`）。
    public var supportsPictureInPicture: Bool {
        supportsLayerPictureInPicture || self is any EnginePictureInPictureProviding
    }
}

public enum PlaybackEngineKind: String, Sendable, CaseIterable {
    /// 系统内核：原生 HDR10 / 杜比视界 / 空间音频 / 画中画 / AirPlay。
    case avFoundation
    /// KSPlayer（FFmpeg 解封装 + VideoToolbox 硬解）：直放 MKV 等系统框架打不开的容器，同样支持画中画与 VR 转平面。
    case ksPlayer

    /// 播放信息面板与切换菜单中显示的名称。
    public var title: String {
        switch self {
        case .avFoundation: "AVPlayer"
        case .ksPlayer: "KSPlayer"
        }
    }
}

public enum PlaybackStatus: Equatable, Sendable {
    case idle
    case loading
    case playing
    case paused
    case buffering
    case ended
    case failed(String)
}

public enum PlaybackSurface {
    case avPlayer(AVPlayer)
    /// KSPlayer：内核自带的视频视图（挂在容器视图中）。
    case view(PlayerPlatformView)
}

/// 交给内核的播放请求，已与服务器无关。
public struct PlaybackSource: Sendable, Hashable {
    public var url: URL
    public var title: String
    public var subtitle: String?
    /// 起播位置（秒）；断点续播时使用。
    public var startTime: TimeInterval
    /// 服务器元数据已知的总时长（秒）；内核起播加载尚未解析出时长时用于进度条与时间显示兜底。
    public var knownDuration: TimeInterval
    /// 部分 CDN / 直链需要的额外请求头。AVPlayer 通过私有选项注入，不保证所有分片都生效，优先使用 URL 鉴权。
    public var httpHeaders: [String: String]
    /// 已知原始文件格式，但串流 URL 没有对应扩展名时，供 AVPlayer 识别容器。
    public var mimeType: String?
    /// 识别出的 VR 排布；非 nil 时播放器提供「VR 转平面」。
    public var vrLayout: VRLayout?
    /// 前向缓冲时长（秒）；0 表示使用内核默认值（本地文件播放时）。
    public var forwardBufferDuration: TimeInterval
    /// 原文件总码率（bps），供高码率流选择缓冲恢复门槛；未知时沿用内核默认值。
    public var bitrate: Int?
    /// 可保留同一网络文件的已读字节，供 KSPlayer 跳转复用。
    public var allowsByteRangeCaching: Bool
    /// 当前是否处于蜂窝 / 低数据等计费网络。
    public var isMetered: Bool
    /// KSPlayer 未解码包队列内存上限（字节），0 表示不限制。
    public var packetBufferByteLimit: Int
    /// KSPlayer 临时磁盘缓存上限（字节），0 表示使用默认策略。
    public var diskCacheByteLimit: Int
    /// 是否允许单连接后台主动磁盘预读。
    public var allowsBackgroundPrefetch: Bool
    /// 原文件直放时起播即选中的音轨序号（按音频流顺序从 0 开始）；nil 使用内核默认。
    public var initialAudioOrdinal: Int?

    public init(
        url: URL,
        title: String,
        subtitle: String? = nil,
        startTime: TimeInterval = 0,
        knownDuration: TimeInterval = 0,
        httpHeaders: [String: String] = [:],
        mimeType: String? = nil,
        vrLayout: VRLayout? = nil,
        forwardBufferDuration: TimeInterval = 0,
        bitrate: Int? = nil,
        allowsByteRangeCaching: Bool = false,
        isMetered: Bool = false,
        packetBufferByteLimit: Int = 0,
        diskCacheByteLimit: Int = 0,
        allowsBackgroundPrefetch: Bool = true,
        initialAudioOrdinal: Int? = nil
    ) {
        self.url = url
        self.title = title
        self.subtitle = subtitle
        self.startTime = startTime
        self.knownDuration = knownDuration
        self.httpHeaders = httpHeaders
        self.mimeType = mimeType
        self.vrLayout = vrLayout
        self.forwardBufferDuration = forwardBufferDuration
        self.bitrate = bitrate
        self.allowsByteRangeCaching = allowsByteRangeCaching
        self.isMetered = isMetered
        self.packetBufferByteLimit = packetBufferByteLimit
        self.diskCacheByteLimit = diskCacheByteLimit
        self.allowsBackgroundPrefetch = allowsBackgroundPrefetch
        self.initialAudioOrdinal = initialAudioOrdinal
    }
}
