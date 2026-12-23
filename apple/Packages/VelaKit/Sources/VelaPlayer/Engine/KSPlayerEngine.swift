import AVFoundation
import AVKit
import CoreVideo
import Foundation
@preconcurrency import KSPlayer
import Observation
import os
import VelaCore

/// KSPlayer 内核（KSMEPlayer：FFmpeg 解封装 + VideoToolbox 硬解 + `AVSampleBufferDisplayLayer` 显示）。
///
/// 用于系统内核无法直放的片源（MKV 等）：直接播放原文件、不经服务器转码。与系统内核一样支持画中画，
/// 并能逐帧取出解码后的 `CVPixelBuffer`，因此 VR 转平面在两种内核下都可用。
/// KSMEPlayer 在主线程回报状态变化；进度由定时器采样，播放时 4 Hz，暂停时 1 Hz。
@MainActor
@Observable
public final class KSPlayerEngine: NSObject, PlaybackEngine, EmbeddedSubtitleProviding, EnginePictureInPictureProviding,
    PictureInPictureSubtitleBurning, VideoGravityAdjustable, VRDisplaySuppressing, DecodedFrameProviding, HDRMetadataReporting, PlaybackMediaInfoProviding {
    public let kind: PlaybackEngineKind = .ksPlayer
    /// 网络流远未到片尾时提前 EOF 时的统一错误文案，供会话识别并触发自动重连。
    public static let prematureEOFMessage = "媒体流提前中断"
    public private(set) var status: PlaybackStatus = .idle
    public private(set) var currentTime: TimeInterval = 0
    public private(set) var duration: TimeInterval = 0
    public private(set) var bufferedTime: TimeInterval = 0
    public private(set) var bufferedRanges: [ClosedRange<TimeInterval>] = []
    public private(set) var pendingSeekPosition: TimeInterval?
    public private(set) var isPrebufferingSeek = false
    public private(set) var seekTransitionState = SeekTransitionState()
    public private(set) var isSeekTransitionActive = false
    @ObservationIgnored public var seekBridgeFrameProvider: (@MainActor (TimeInterval) -> CGImage?)?
    public private(set) var rate: Float = 1
    public private(set) var isMuted = false
    public private(set) var networkThroughput: Double?
    public private(set) var bufferingProgress: Int?
    public private(set) var videoSize: CGSize = .zero
    public private(set) var mediaInfo: PlaybackMediaInfo?
    @ObservationIgnored public var preciseSeeking = false {
        didSet { options?.isAccurateSeek = preciseSeeking }
    }
    @ObservationIgnored public var prebufferSeeking = false
    /// 解码参数；下次 `load` 生效。
    @ObservationIgnored public var configuration = Configuration()
    @ObservationIgnored var cachesVideoPreviewPackets = false

    public struct Configuration: Sendable {
        /// 硬解（VideoToolbox）；false 为 FFmpeg 软解（耗电高，仅用于硬解失败的片源）。
        public var hardwareDecoding = true
        /// 异步硬解：解码与送显并行，高码率（4K / 8K）片源更流畅，略增内存。
        public var asynchronousDecompression = true
        /// 软解线程数，0 为自动（按 CPU 核心数）。
        public var decodeThreads = 0
        /// 杜比音频（AC-3 / E-AC-3，含 E-AC-3 JOC 杜比全景声）不解码，压缩数据直接交给系统渲染（「杜比全景声」设置）。
        /// 开启时音频输出改用 `AVSampleBufferAudioRenderer`（KSPlayer 的 `AudioRendererPlayer`，PCM 音轨同样经它输出）；
        /// 关闭时沿用 KSPlayer 默认的 `AVAudioEngine` 输出，全部解码为 PCM（macOS 上下混为立体声，全景声对象丢失）。
        public var dolbyPassthrough = true

        public init() {}
    }

    /// 渲染容器：KSMEPlayer 的视频视图挂在其中并铺满。由 `PlayerSurface` 放进视图层级。
    @ObservationIgnored public let containerView = PlayerPlatformView()
    @ObservationIgnored private var player: KSMEPlayer?
    @ObservationIgnored private var options: KSOptions?
    @ObservationIgnored private var activeSource: PlaybackSource?
    @ObservationIgnored private var selectedAudioOrdinal: Int?
    #if os(macOS)
    /// macOS 实验性影子双解码器：后台静音预解目标时间 ≥5s 自然帧，就绪后原子切换渲染视图与音频。
    @ObservationIgnored private var shadowPlayer: KSMEPlayer?
    @ObservationIgnored private var shadowOptions: KSOptions?
    @ObservationIgnored private var shadowWaiter: SignalWaiter?
    @ObservationIgnored private var shadowFailed = false
    @ObservationIgnored private var shadowPrebufferDisabledForSource = false
    #endif
    @ObservationIgnored private var seekTask: Task<Void, Never>?
    @ObservationIgnored private var seekAttempt: SeekAttempt?
    @ObservationIgnored private var seekPrefetchToken: KSMEPlayer.SeekPrefetchToken?
    @ObservationIgnored private var prefetchWaiter: SignalWaiter?
    @ObservationIgnored private var playableWaiter: SignalWaiter?
    @ObservationIgnored private var audioFadeTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeDelayTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeCleanupTask: Task<Void, Never>?
    @ObservationIgnored private var prebufferHintTask: Task<Void, Never>?
    @ObservationIgnored private var savedPlaybackVolume: Float?
    @ObservationIgnored private var currentAudioGainFactor: Float = 1
    @ObservationIgnored private var transitionAudioAttenuated = false
    @ObservationIgnored private var seekRevision = UUID()
    @ObservationIgnored private var isLocalMedia = false
    @ObservationIgnored private var weakNetworkPolicy = WeakNetworkBufferPolicy()
    @ObservationIgnored private var pollTimer: Timer?
    /// 起播请求：KSMEPlayer 必须在 `readyToPlay` 之后才能 `play()`。
    @ObservationIgnored private var wantsPlay = false
    @ObservationIgnored private var lastBytesRead: (bytes: Int64, at: CFTimeInterval)?
    @ObservationIgnored private var pollTick = 0
    /// 本次播放是否已记录过 HDR 元数据（首帧送显后记录一次，排查色调映射用）。
    @ObservationIgnored private var hasLoggedHDRMetadata = false
    @ObservationIgnored private var contentMode: UIViewContentMode = .scaleAspectFit
    @ObservationIgnored private var suppressesDisplayEnqueue = false
    /// 选中的内嵌字幕轨（文本或 PGS），不需要服务器提取。
    public private(set) var hasEmbeddedSubtitle = false
    @ObservationIgnored private var embeddedSubtitle: (any SubtitleInfo)?
    /// 本次播放已读到的内嵌字幕条目（按开始时间排序）。KSPlayer 的 `search(for:)` 会把命中的条目从解码队列中取走
    /// （它自带的字幕界面也是取出后自行保留），所以这里必须保留：否则每条字幕只在第一次查询时出现一帧。
    /// 全部保留而不只是当前条目：往回拖动时已播放过的字幕可以立即显示，不必等解码器重新读到。
    @ObservationIgnored private var activeSubtitleParts: [SubtitlePart] = []
    @ObservationIgnored private var seenSubtitlePartIDs: Set<ObjectIdentifier> = []
    @ObservationIgnored private var isImageSubtitle = false
    @ObservationIgnored private var subtitleImageCache: [ObjectIdentifier: CGImage] = [:]
    /// 内嵌字幕当前有效时间窗缓存：12.5Hz 字幕轮询在同一条字幕存续期内 O(1) 命中，跳过重复检索与字符串拼接。
    @ObservationIgnored private var cachedSubtitleTextWindow: (start: TimeInterval, end: TimeInterval, text: String?)?
    @ObservationIgnored private var cachedSubtitleImageWindow: (start: TimeInterval, end: TimeInterval, images: [EmbeddedSubtitleImage])?
    /// 缓冲区间上次刷新时间戳，节流高频率数组分配与 SwiftUI 进度条 diff。
    @ObservationIgnored private var lastBufferedRangesUpdateAt: CFTimeInterval = 0
    /// 起播前选择的字幕序号：轨道在 `readyToPlay` 后才可用，届时再应用。
    @ObservationIgnored private var pendingSubtitleOrdinal: Int?
    /// 用户选择的内嵌字幕序号；重新加载（切换码流）后自动重新选中。
    @ObservationIgnored private var selectedSubtitleOrdinal: Int?
    @ObservationIgnored private var pictureInPictureBurner: SubtitleBurner?
    /// 仅在确实访问过 `KSMEPlayer.pipController` 时才做清理，避免关闭阶段反向触发其懒加载创建。
    @ObservationIgnored private var hasAccessedPictureInPictureController = false

    public var surface: PlaybackSurface { .view(containerView) }

    public var preciseCurrentTime: TimeInterval {
        guard (pendingSeekPosition == nil || isPrebufferingSeek), let player, player.isReadyToPlay else { return currentTime }
        let time = player.currentPlaybackTime
        return time.isFinite ? time : currentTime
    }

    /// 画中画控制器（`AVSampleBufferDisplayLayer` 内容源）；未起播或平台不支持时为 nil。
    public var pictureInPictureController: AVPictureInPictureController? {
        guard let player else { return nil }
        hasAccessedPictureInPictureController = true
        return player.pipController
    }

    override public init() {
        super.init()
        #if os(iOS)
        containerView.backgroundColor = .black
        #else
        containerView.wantsLayer = true
        containerView.layer?.backgroundColor = CGColor(gray: 0, alpha: 1)
        #endif
        // 只用 KSMEPlayer 本身，不经过 KSPlayerLayer：远程控制、正在播放与音频会话由 Vela 统一管理。
    }

    // MARK: - 播放控制

    public func load(_ source: PlaybackSource) {
        cancelSeek()
        status = .loading
        updatePolling()
        activeSource = source
        selectedAudioOrdinal = source.initialAudioOrdinal
        #if os(macOS)
        shadowPrebufferDisabledForSource = false
        #endif
        currentTime = source.startTime
        duration = 0
        bufferedTime = 0
        bufferedRanges = []
        videoSize = .zero
        mediaInfo = nil
        networkThroughput = nil
        bufferingProgress = nil
        lastBytesRead = nil
        hasLoggedHDRMetadata = false
        wantsPlay = true
        isLocalMedia = source.url.isFileURL
        embeddedSubtitle = nil
        activeSubtitleParts = []
        seenSubtitlePartIDs = []
        subtitleImageCache = [:]
        cachedSubtitleTextWindow = nil
        cachedSubtitleImageWindow = nil
        lastBufferedRangesUpdateAt = 0
        pendingSubtitleOrdinal = selectedSubtitleOrdinal
        activateAudioSession()

        let options = makeOptions(for: source, startTime: source.startTime)
        if !source.url.isFileURL {
            weakNetworkPolicy.reset(
                baseRebufferDuration: options.preferredForwardBufferDuration,
                maxBufferDuration: options.maxBufferDuration,
                bitrate: source.bitrate,
                packetBufferByteLimit: source.packetBufferByteLimit,
                isVR: source.vrLayout != nil
            )
        }
        Log.player.info("KSPlayer 缓冲策略：resume=\(options.preferredForwardBufferDuration)s max=\(options.maxBufferDuration)s ramMB=\(options.maxPacketBufferBytes / 1_048_576) diskMB=\(options.httpSeekCacheSize / 1_048_576) prefetch=\(options.httpPrefetchEnabled) fastOpen=\(options.isSecondOpen) bitrate=\(source.bitrate ?? 0)")
        self.options = options

        // 音频输出在创建 KSMEPlayer 时按全局的 `KSOptions.audioPlayerType` 确定，替换片源时沿用；
        // 直通设置改变时须重建播放器，否则压缩帧会送进不能渲染它的输出。
        let audioOutputType = preferredAudioOutputType()
        if let player, type(of: player.audioOutput) != audioOutputType {
            teardownPictureInPicture(of: player)
            player.delegate = nil
            player.shutdown()
            player.view?.removeFromSuperview()
            self.player = nil
        }
        if let player {
            // replace 会停止旧片源，忽略它在替换时同步发出的状态变化。
            player.delegate = nil
            player.replace(url: source.url, options: options)
            player.delegate = self
        } else {
            KSOptions.audioPlayerType = audioOutputType
            let player = KSMEPlayer(url: source.url, options: options)
            player.delegate = self
            self.player = player
        }
        player?.isMuted = isMuted
        player?.playbackRate = rate
        player?.suppressesDisplayEnqueue = suppressesDisplayEnqueue
        attachVideoView()
        player?.prepareToPlay()
    }

    private func preferredAudioOutputType() -> AudioOutput.Type {
        var dolbyPassthrough = configuration.dolbyPassthrough
        #if DEBUG
        if ProcessInfo.processInfo.environment["VELA_DEBUG_NO_PASSTHROUGH"] == "1" { dolbyPassthrough = false }
        #endif
        return dolbyPassthrough ? AudioRendererPlayer.self : AudioEnginePlayer.self
    }

    private func makeOptions(for source: PlaybackSource, startTime: TimeInterval, shadowPrewarm: Bool = false) -> KSOptions {
        let options = VelaKSOptions()
        options.preferredAudioOrdinal = selectedAudioOrdinal ?? source.initialAudioOrdinal
        options.cachesVideoPreviewPackets = cachesVideoPreviewPackets
        options.hardwareDecode = configuration.hardwareDecoding
        options.asynchronousDecompression = configuration.asynchronousDecompression
        let profile = DevicePerformanceProfile.current
        let autoThreads = profile.recommendedSoftwareDecodeThreads
        let effectiveThreads = configuration.decodeThreads > 0 ? configuration.decodeThreads : autoThreads
        options.decoderOptions["threads"] = effectiveThreads > 0 ? String(effectiveThreads) : "auto"
        let isHeavyStream = (source.bitrate ?? 0) >= 40_000_000 || source.vrLayout != nil
        // 低端/受限设备或大码率蓝光软解回退时开启快速解码与非参考帧跳过环路滤波，压低约 25–35% CPU 峰值占用。
        if !configuration.hardwareDecoding || profile.isConstrained || isHeavyStream {
            options.decoderOptions["flags2"] = "+fast"
            if !configuration.hardwareDecoding {
                options.decoderOptions["skip_loop_filter"] = profile.isConstrained ? "bidir" : "nonref"
            }
        }
        options.isAccurateSeek = preciseSeeking
        options.seekForwardBufferDuration = source.url.isFileURL ? 0.25 : 0.8
        options.startPlayTime = startTime
        // 常规网络流与本地文件保持秒开；高码率蓝光 / VR 先蓄足初始安全缓冲再起播，影子预热关闭秒开抢跑。
        options.isSecondOpen = shadowPrewarm
            ? false
            : (source.forwardBufferDuration <= 0 || !isHeavyStream)
        // 由 Vela 显式选轨后统一渲染文字 / PGS，不让内核按默认轨自动开启。
        options.autoSelectEmbedSubtitle = false
        options.isSeekImageSubtitle = true
        options.registerRemoteControll = false
        options.displayFrameTransform = Self.frameTransform(pictureInPictureBurner)
        var dolbyPassthrough = configuration.dolbyPassthrough
        #if DEBUG
        // `VELA_DEBUG_NO_PASSTHROUGH=1`：关闭直通（与直通对比时用，不改设置）。
        if ProcessInfo.processInfo.environment["VELA_DEBUG_NO_PASSTHROUGH"] == "1" { dolbyPassthrough = false }
        #endif
        if dolbyPassthrough {
            options.audioPassthrough = { track in
                guard track.passthroughAudioFormatID != nil else { return false }
                Log.player.info("KSPlayer 音频直通：\(track.description, privacy: .public) atmos=\(track.isDolbyAtmos)")
                return true
            }
            options.convertDolbyVisionRPU = DolbyVisionConverter.convertProfile7RPUTo81
            options.videoPassthrough = { track in
                // 杜比视界 P5（IPTPQc2）/ P8（HDR10/HLG/SDR 兼容层）直接交由系统解码映射；
                // P7（蓝光双层）经 libdovi 实时剥离 EL 并将 RPU 改写为 P8.1 后送显，同样点亮真杜比视界。
                var passthrough = track.doviProfile == 5 || track.doviProfile == 7 || track.doviProfile == 8
                #if DEBUG
                // `VELA_DEBUG_VIDEO_PASSTHROUGH=1`：任意 HEVC 都走直通（没有杜比视界片源时验证通路本身）。
                if ProcessInfo.processInfo.environment["VELA_DEBUG_VIDEO_PASSTHROUGH"] == "1" { passthrough = true }
                #endif
                let convertP7 = track.doviProfile == 7
                guard passthrough, track.passthroughVideoFormatDescription(convertProfile7To81: convertP7) != nil else { return false }
                Log.player.info("KSPlayer 视频直通：\(track.description, privacy: .public) dovi=\(track.doviProfile.map(String.init) ?? "-", privacy: .public)\(convertP7 ? " (P7→P8.1)" : "", privacy: .public)")
                return true
            }
        }
        if source.forwardBufferDuration > 0 {
            let effectiveMaxBuffer = source.packetBufferByteLimit > 0
                ? max(source.forwardBufferDuration, 2400)
                : source.forwardBufferDuration
            options.maxBufferDuration = max(effectiveMaxBuffer, options.preferredForwardBufferDuration)
            let rebuffer = PlayerPreferences.rebufferDuration(
                bitrate: source.bitrate, maximumDuration: options.maxBufferDuration
            )
            // 已有磁盘多路并发预读兜底时，将初始恢复门槛收紧到 2~3 秒；弱网中若反复干涸再由 WeakNetworkBufferPolicy 平滑抬高。
            options.preferredForwardBufferDuration = source.diskCacheByteLimit >= 64 * 1_048_576
                ? min(rebuffer, isHeavyStream ? 3 : 2)
                : rebuffer
        }
        if shadowPrewarm {
            let remaining = duration > 0 ? max(0, duration - startTime) : SeekTransitionPolicy.ksPrebufferTargetDuration
            let targetBuffer = min(SeekTransitionPolicy.ksPrebufferTargetDuration, max(1.0, remaining - 0.5))
            options.preferredForwardBufferDuration = max(options.preferredForwardBufferDuration, targetBuffer)
            options.maxBufferDuration = max(options.maxBufferDuration, targetBuffer + 12)
            options.seekForwardBufferDuration = 0.25
        }
        options.maxPacketBufferBytes = source.packetBufferByteLimit
        options.formatContextOptions["reconnect"] = 1
        options.formatContextOptions["reconnect_streamed"] = 1
        options.formatContextOptions["reconnect_on_network_error"] = 1
        options.formatContextOptions["reconnect_on_http_error"] = "4xx,5xx"
        options.formatContextOptions["reconnect_delay_max"] = 8
        options.formatContextOptions["rw_timeout"] = 30_000_000
        options.formatContextOptions["tcp_nodelay"] = 1
        options.formatContextOptions["recv_buffer_size"] = profile.isConstrained ? 2 * 1_048_576 : 4 * 1_048_576
        options.formatContextOptions["probesize"] = 4_194_304
        options.formatContextOptions["analyzeduration"] = 5_000_000
        options.formatContextOptions["fflags"] = "+discardcorrupt+genpts"
        if !source.httpHeaders.isEmpty { options.appendHeader(source.httpHeaders) }
        if source.allowsByteRangeCaching, ["http", "https"].contains(source.url.scheme?.lowercased() ?? ""),
           source.url.pathExtension.lowercased() != "m3u8" {
            if source.diskCacheByteLimit > 0 {
                options.httpSeekCacheSize = source.diskCacheByteLimit
            } else {
                // 容纳前向预读和此前读过的一段内容，由临时文件保存以免扩大解码内存占用。
                let bytesPerSecond = Double(max(1, source.bitrate ?? PlayerPreferences.assumedBitrate)) / 8
                let bytes = 2 * options.maxBufferDuration * bytesPerSecond
                options.httpSeekCacheSize = Int(min(max(bytes, 512 * 1_048_576), 4 * 1_073_741_824))
            }
            options.httpPrefetchEnabled = source.allowsBackgroundPrefetch && options.httpSeekCacheSize >= 64 * 1_048_576
        }
        return options
    }

    public func play() {
        wantsPlay = true
        guard let player, player.isReadyToPlay else { return }
        if pendingSeekPosition != nil, !isPrebufferingSeek {
            updateStatus()
            return
        }
        if status == .ended {
            Task { await seek(to: 0) }
            return
        }
        player.play()
        updateStatus()
    }

    public func pause() {
        wantsPlay = false
        interruptSeekWaiters()
        restoreTransitionImmediately()
        player?.pause()
        updateStatus()
    }

    public func seek(to seconds: TimeInterval) async {
        guard seconds.isFinite, !Task.isCancelled else { return }
        let target = duration > 0 ? min(max(0, seconds), duration) : max(0, seconds)
        guard let player, player.isReadyToPlay else {
            currentTime = target
            options?.startPlayTime = target
            return
        }
        guard player.seekable else { return }

        seekRevision = UUID()
        pendingSeekPosition = target
        // 立即唤醒正在等待旧目标预读或可播状态的协程，新跳转 0ms 抢占。
        interruptSeekWaiters()
        if seekTask == nil {
            seekTask = Task { [weak self] in
                await self?.performSeeks()
            }
        }
        await seekTask?.value
    }

    private func interruptSeekWaiters() {
        prebufferHintTask?.cancel()
        prebufferHintTask = nil
        bridgeDelayTask?.cancel()
        bridgeDelayTask = nil
        bridgeCleanupTask?.cancel()
        bridgeCleanupTask = nil
        audioFadeTask?.cancel()
        audioFadeTask = nil
        if seekTransitionState.prebufferingTarget != nil {
            seekTransitionState.prebufferingTarget = nil
        }
        if let token = seekPrefetchToken {
            player?.cancelSeekPrefetch(token)
            seekPrefetchToken = nil
        }
        #if os(macOS)
        teardownShadowPlayer()
        shadowWaiter?.signal()
        shadowWaiter = nil
        #endif
        prefetchWaiter?.signal()
        prefetchWaiter = nil
        playableWaiter?.signal()
        playableWaiter = nil
    }

    private func performSeeks() async {
        // FFmpeg 同时只保留一个 seek 回调。先等当前跳转返回，再处理最新目标，避免回调被覆盖。
        while let target = pendingSeekPosition, let player = self.player, !Task.isCancelled {
            let revision = seekRevision
            let alreadyBridged = seekTransitionState.bridgeVisible
            let alreadyTransitioning = isSeekTransitionActive || alreadyBridged
            let jumpDistance = abs(target - currentTime)
            let playingOrTransitioning = wantsPlay && (player.playbackState == .playing || alreadyTransitioning)
            let currentAhead = max(0, player.playableTime - currentTime)
            let canPrefetchWithoutStarving = player.hasDedicatedPrefetch || currentAhead >= 3.0
            let isWeakLink = weakNetworkPolicy.isElevated
                || (networkThroughput.map { $0 > 0 && $0 < Double(activeSource?.bitrate ?? PlayerPreferences.assumedBitrate) * 0.75 } ?? false)
            let desiredPrebufferSecs: TimeInterval = isWeakLink ? 2.0 : SeekTransitionPolicy.ksPrebufferTargetDuration
            let prebufferTimeoutMs = isWeakLink ? 4_500 : SeekTransitionPolicy.ksPrebufferTimeoutMs
            let targetPrebufferSeconds = min(
                desiredPrebufferSecs,
                max(1.5, duration - target - 0.5)
            )
            #if os(macOS)
            // macOS 实验性影子双解码器：仅在用户开启「预缓冲切换」且非弱网/非受限设备时启用，
            // 避免弱网下双路拉流拖慢切换速度；失败或受限时自动无缝回退磁盘预读。
            let shouldUseShadowDecoder: Bool = {
                guard prebufferSeeking,
                      !isWeakLink,
                      !isLocalMedia,
                      !shadowPrebufferDisabledForSource,
                      !DevicePerformanceProfile.current.isConstrained,
                      pictureInPictureBurner == nil,
                      let source = activeSource,
                      source.allowsByteRangeCaching,
                      ["http", "https"].contains(source.url.scheme?.lowercased() ?? ""),
                      source.url.pathExtension.lowercased() != "m3u8",
                      playingOrTransitioning,
                      duration > 0,
                      jumpDistance > SeekTransitionPolicy.prebufferMinJump,
                      player.playbackState == .playing,
                      player.loadState == .playable,
                      currentAhead >= SeekTransitionPolicy.ksShadowMinCurrentAhead,
                      !player.isTimeBuffered(target, seconds: 2.0) else { return false }
                return true
            }()
            if shouldUseShadowDecoder, let source = activeSource {
                isPrebufferingSeek = true
                updateStatus()
                prebufferHintTask?.cancel()
                prebufferHintTask = Task { [weak self] in
                    try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.prebufferHintDelayMs))
                    guard !Task.isCancelled, let self, self.seekRevision == revision, self.isPrebufferingSeek else { return }
                    self.seekTransitionState.prebufferingTarget = target
                }
                let promoted = await prewarmShadowPlayer(
                    source: source,
                    target: target,
                    requiredAhead: targetPrebufferSeconds,
                    revision: revision
                )
                prebufferHintTask?.cancel()
                prebufferHintTask = nil
                isPrebufferingSeek = false
                if seekTransitionState.prebufferingTarget == target {
                    seekTransitionState.prebufferingTarget = nil
                }
                guard !Task.isCancelled else {
                    if let promoted {
                        promoted.player.delegate = nil
                        promoted.player.shutdown()
                    }
                    restoreTransitionImmediately()
                    return
                }
                guard revision == seekRevision else {
                    if let promoted {
                        promoted.player.delegate = nil
                        promoted.player.shutdown()
                    }
                    continue
                }
                if let promoted, wantsPlay {
                    let completed = await swapToShadowPlayer(
                        oldPlayer: player,
                        shadow: promoted.player,
                        shadowOptions: promoted.options,
                        target: target,
                        alreadyBridged: alreadyBridged,
                        revision: revision
                    )
                    if completed {
                        return
                    }
                    continue
                } else if let promoted {
                    promoted.player.delegate = nil
                    promoted.player.shutdown()
                }
            }
            #endif

            // 1. 仅在用户开启「预缓冲切换」且目标未缓存时启用后台预缓冲；弱网下自动缩短目标时长与超时上限，
            //    关闭开关时直接跳转，避免弱网等待过久。
            let shouldPrebufferBeforeJump = prebufferSeeking
                && !isLocalMedia
                && playingOrTransitioning
                && duration > 0
                && jumpDistance > SeekTransitionPolicy.prebufferMinJump
                && player.playbackState == .playing
                && player.loadState == .playable
                && player.supportsSeekPrefetch
                && canPrefetchWithoutStarving
                && !player.isTimeBuffered(target, seconds: 2.0)
            let shouldUseNaturalTransition = playingOrTransitioning
                && duration > 0
                && (shouldPrebufferBeforeJump || jumpDistance >= SeekTransitionPolicy.audioSoftenMinJump || alreadyTransitioning)

            if !shouldUseNaturalTransition, alreadyTransitioning || transitionAudioAttenuated {
                restoreTransitionImmediately()
            }

            if shouldPrebufferBeforeJump {
                isPrebufferingSeek = true
                updateStatus()
                prebufferHintTask?.cancel()
                prebufferHintTask = Task { [weak self] in
                    try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.prebufferHintDelayMs))
                    guard !Task.isCancelled, let self, self.seekRevision == revision, self.isPrebufferingSeek else { return }
                    self.seekTransitionState.prebufferingTarget = target
                }
                var prefetchReachedReady = false
                await withCheckedContinuation { continuation in
                    let waiter = SignalWaiter(continuation: continuation)
                    prefetchWaiter = waiter
                    let timeoutTask = Task { [weak waiter] in
                        try? await Task.sleep(for: .milliseconds(prebufferTimeoutMs))
                        waiter?.signal()
                    }
                    waiter.onComplete = { timeoutTask.cancel() }
                    if let token = player.startSeekPrefetch(time: target, seconds: targetPrebufferSeconds, onReady: { [weak waiter] in
                        Task { @MainActor in waiter?.signal() }
                    }) {
                        seekPrefetchToken = token
                        if player.isSeekPrefetchReady(token) {
                            prefetchReachedReady = true
                            waiter.signal()
                        }
                    } else {
                        waiter.signal()
                    }
                }
                prebufferHintTask?.cancel()
                prebufferHintTask = nil
                if let token = seekPrefetchToken, !prefetchReachedReady {
                    prefetchReachedReady = player.isSeekPrefetchReady(token)
                }
                prefetchWaiter = nil
                isPrebufferingSeek = false
                if seekTransitionState.prebufferingTarget == target {
                    seekTransitionState.prebufferingTarget = nil
                }
                guard !Task.isCancelled else {
                    restoreTransitionImmediately()
                    return
                }
                guard revision == seekRevision else {
                    if let token = seekPrefetchToken {
                        player.cancelSeekPrefetch(token)
                        seekPrefetchToken = nil
                    }
                    continue
                }
                // 命中预读后保留 priorityPrefetch 继续填充后续区间，直至本次跳转完成后由新位置自然接管。
                if !prefetchReachedReady, let token = seekPrefetchToken {
                    player.cancelSeekPrefetch(token)
                    seekPrefetchToken = nil
                }
            }

            // 本地文件或已落盘命中的目标采用极短 0.15s 起播门槛，把切解码器的静帧窗口压到极限；
            // 未命中缓存的远端位置保留 0.7s 缓冲以防刚起播即二次卡顿。
            let cachedAtTarget = isLocalMedia || player.isTimeBuffered(target, seconds: 1.2)
            options?.seekForwardBufferDuration = cachedAtTarget ? 0.15 : 0.7

            // 2. 余弦微衰减音频（-28dB 谷底消爆音），同时按场景自适应选择视觉衔接：
            //    - 经过预缓冲/连续跳转且存在目标邻近关键帧：轻度柔焦溶入目标帧，零黑屏；
            //    - 普通已缓冲快跳：保持原画面零遮挡，仅在解码耗时超过 160ms 宽限时轻柔浮现桥接层。
            if shouldUseNaturalTransition {
                isSeekTransitionActive = true
                bridgeCleanupTask?.cancel()
                bridgeCleanupTask = nil
                if savedPlaybackVolume == nil {
                    savedPlaybackVolume = player.playbackVolume > 0.01 ? player.playbackVolume : 1
                }
                let proactiveBridgeFrame = (shouldPrebufferBeforeJump || alreadyBridged)
                    ? seekBridgeFrameProvider?(target)
                    : nil
                if proactiveBridgeFrame != nil || alreadyBridged {
                    seekTransitionState = SeekTransitionState(
                        bridgeVisible: true,
                        previewFrame: proactiveBridgeFrame ?? seekTransitionState.previewFrame,
                        prebufferingTarget: nil
                    )
                }
                audioFadeTask?.cancel()
                audioFadeTask = nil
                await fadeAudioGain(
                    of: player,
                    to: SeekTransitionPolicy.audioDuckFloor,
                    durationMs: shouldPrebufferBeforeJump
                        ? SeekTransitionPolicy.audioDuckOutLongMs
                        : SeekTransitionPolicy.audioDuckOutFastMs,
                    revision: revision
                )
                guard !Task.isCancelled else {
                    restoreTransitionImmediately()
                    return
                }
                guard revision == seekRevision else { continue }

                // 3. 若当前未启用桥接层，在 160ms 宽限期后再根据是否有邻近关键帧浮现柔焦或 24% 柔暗呼吸。
                if !seekTransitionState.bridgeVisible {
                    bridgeDelayTask?.cancel()
                    bridgeDelayTask = Task { [weak self] in
                        try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.visualBridgeDelayMs))
                        guard !Task.isCancelled, let self, self.seekRevision == revision,
                              !self.seekTransitionState.bridgeVisible else { return }
                        let delayedFrame = self.seekBridgeFrameProvider?(target)
                        self.seekTransitionState = SeekTransitionState(
                            bridgeVisible: true,
                            previewFrame: delayedFrame,
                            prebufferingTarget: nil
                        )
                    }
                }
            }

            if isImageSubtitle {
                activeSubtitleParts = []
                seenSubtitlePartIDs = []
                subtitleImageCache = [:]
            }
            cachedSubtitleTextWindow = nil
            cachedSubtitleImageWindow = nil
            let seekStartedAt = ContinuousClock.now
            let finished = await withCheckedContinuation { continuation in
                let attempt = SeekAttempt(continuation: continuation)
                seekAttempt = attempt
                player.seek(time: target) { [weak attempt] finished in
                    MainActor.assumeIsolated { attempt?.complete(finished) }
                }
                updateStatus()
            }
            guard !Task.isCancelled else {
                restoreTransitionImmediately()
                return
            }
            seekAttempt = nil
            guard revision == seekRevision else { continue }

            if status == .ended { status = .paused }
            if wantsPlay {
                player.play()
                // 等首批对齐帧就绪（由 changeLoadState 事件即时唤醒，无轮询），避免跳转态提前结束或桥接层过早撤离。
                if finished, player.loadState != .playable {
                    let waitTimeoutMs = cachedAtTarget ? SeekTransitionPolicy.readyWaitTimeoutMs : 3_500
                    await withCheckedContinuation { continuation in
                        let waiter = SignalWaiter(continuation: continuation)
                        playableWaiter = waiter
                        let timeoutTask = Task { [weak waiter] in
                            try? await Task.sleep(for: .milliseconds(waitTimeoutMs))
                            waiter?.signal()
                        }
                        waiter.onComplete = { timeoutTask.cancel() }
                        if player.loadState == .playable || revision != seekRevision || !wantsPlay {
                            waiter.signal()
                        }
                    }
                    playableWaiter = nil
                    guard !Task.isCancelled else {
                        restoreTransitionImmediately()
                        return
                    }
                    guard revision == seekRevision else { continue }
                }
            } else {
                restoreTransitionImmediately()
                player.pause()
            }

            bridgeDelayTask?.cancel()
            bridgeDelayTask = nil

            if let token = seekPrefetchToken {
                player.cancelSeekPrefetch(token)
                seekPrefetchToken = nil
            }

            let waitElapsed = ContinuousClock.now - seekStartedAt
            let bridgeWasShown = seekTransitionState.bridgeVisible
            if shouldUseNaturalTransition, wantsPlay,
               bridgeWasShown || waitElapsed >= .milliseconds(SeekTransitionPolicy.settleMinWaitMs) {
                // 为渲染表面提交目标首帧留出约 1~2 帧余量，避免桥接层提前撤离。
                try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.postReadySettleMs))
                guard !Task.isCancelled else {
                    restoreTransitionImmediately()
                    return
                }
                guard revision == seekRevision else { continue }
            }

            pendingSeekPosition = nil
            seekTask = nil
            if finished {
                let actual = player.currentPlaybackTime
                currentTime = actual.isFinite ? actual : target
                let playable = player.playableTime
                bufferedTime = (playable.isFinite && playable >= currentTime) ? playable : currentTime
                bufferedRanges = player.bufferedTimeRanges
            }

            // 4. 桥接层平滑溶出 + 音频余弦回升；保留 previewFrame 直到淡出完成后再回收引用。
            if shouldUseNaturalTransition, wantsPlay {
                finishSeekTransition(player: player, bridgeWasShown: bridgeWasShown, revision: revision)
            } else {
                restoreTransitionImmediately()
            }
            updateStatus()
            return
        }
    }

    #if os(macOS)
    // MARK: - macOS 实验性影子双解码器预热

    /// 后台创建静音 `KSMEPlayer` 实例直接定位到 `target` 并解码出 ≥ `requiredAhead`（5s）可播帧；
    /// 期间主播放器完全不中断。就绪后移交所有权给调用方原子替换视图与音频。
    private func prewarmShadowPlayer(
        source: PlaybackSource,
        target: TimeInterval,
        requiredAhead: TimeInterval,
        revision: UUID
    ) async -> (player: KSMEPlayer, options: KSOptions)? {
        teardownShadowPlayer()
        let shadowOpts = makeOptions(for: source, startTime: target, shadowPrewarm: true)
        KSOptions.audioPlayerType = preferredAudioOutputType()
        let shadow = KSMEPlayer(url: source.url, options: shadowOpts)
        shadow.delegate = self
        shadow.isMuted = true
        shadow.playbackVolume = 0
        shadow.playbackRate = rate
        shadow.contentMode = contentMode
        shadow.suppressesDisplayEnqueue = suppressesDisplayEnqueue

        shadowPlayer = shadow
        shadowOptions = shadowOpts
        shadowFailed = false
        shadow.prepareToPlay()

        let deadline = ContinuousClock.now + .milliseconds(SeekTransitionPolicy.ksPrebufferTimeoutMs)
        let minFallbackAhead = min(1.5, requiredAhead)

        while true {
            guard !Task.isCancelled, seekRevision == revision, wantsPlay, shadowPlayer === shadow else {
                teardownShadowPlayer(ifMatches: shadow)
                return nil
            }
            if shadowFailed {
                shadowPrebufferDisabledForSource = true
                Log.player.info("KSPlayer macOS 影子双解码器失败，本片源自动回退磁盘预读跳转")
                teardownShadowPlayer(ifMatches: shadow)
                return nil
            }
            let ahead = max(0, shadow.playableTime - shadow.currentPlaybackTime)
            if shadow.isReadyToPlay && shadow.loadState == .playable && ahead >= requiredAhead {
                break
            }
            let remainingWait = deadline - ContinuousClock.now
            guard remainingWait > .zero else {
                // 超时但影子实例已具备基础可播帧时仍直接切换，避免丢弃已解码数据再走一次完整解码。
                if shadow.isReadyToPlay && shadow.loadState == .playable && ahead >= minFallbackAhead {
                    break
                }
                teardownShadowPlayer(ifMatches: shadow)
                return nil
            }
            await waitForShadowSignal(timeout: remainingWait)
        }

        guard !Task.isCancelled, seekRevision == revision, wantsPlay, shadowPlayer === shadow,
              shadow.isReadyToPlay, !shadowFailed else {
            teardownShadowPlayer(ifMatches: shadow)
            return nil
        }
        // 移交所有权前清空影子槽位，防止后续中断逻辑误关已晋升实例。
        shadowPlayer = nil
        shadowOptions = nil
        return (shadow, shadowOpts)
    }

    private func swapToShadowPlayer(
        oldPlayer: KSMEPlayer,
        shadow: KSMEPlayer,
        shadowOptions: KSOptions,
        target: TimeInterval,
        alreadyBridged: Bool,
        revision: UUID
    ) async -> Bool {
        isSeekTransitionActive = true
        bridgeCleanupTask?.cancel()
        bridgeCleanupTask = nil
        if savedPlaybackVolume == nil {
            savedPlaybackVolume = oldPlayer.playbackVolume > 0.01 ? oldPlayer.playbackVolume : 1
        }
        let baseVolume = savedPlaybackVolume ?? 1
        let proactiveBridgeFrame = seekBridgeFrameProvider?(target)
        if proactiveBridgeFrame != nil || alreadyBridged {
            seekTransitionState = SeekTransitionState(
                bridgeVisible: true,
                previewFrame: proactiveBridgeFrame ?? seekTransitionState.previewFrame,
                prebufferingTarget: nil
            )
        }
        audioFadeTask?.cancel()
        audioFadeTask = nil
        await fadeAudioGain(
            of: oldPlayer,
            to: SeekTransitionPolicy.audioDuckFloor,
            durationMs: SeekTransitionPolicy.audioDuckOutLongMs,
            revision: revision
        )
        guard !Task.isCancelled else {
            shadow.delegate = nil
            shadow.shutdown()
            restoreTransitionImmediately()
            return true
        }
        guard revision == seekRevision, wantsPlay else {
            shadow.delegate = nil
            shadow.shutdown()
            return false
        }

        // 先将已预热视图叠到容器顶层并拉起播放，留 24ms 提交真实帧后再摘除旧视图，确保零黑帧。
        if let shadowView = shadow.view {
            shadowView.removeFromSuperview()
            shadowView.frame = containerView.bounds
            shadowView.autoresizingMask = [.width, .height]
            containerView.addSubview(shadowView)
        }
        shadow.contentMode = contentMode
        shadow.suppressesDisplayEnqueue = suppressesDisplayEnqueue
        shadow.playbackRate = rate
        shadow.isMuted = isMuted
        shadow.playbackVolume = baseVolume * SeekTransitionPolicy.audioDuckFloor
        shadow.play()

        oldPlayer.delegate = nil
        oldPlayer.pause()

        self.player = shadow
        self.options = shadowOptions
        if isImageSubtitle {
            activeSubtitleParts = []
            seenSubtitlePartIDs = []
            subtitleImageCache = [:]
        }
        refreshPromotedMetadata(from: shadow)

        let bridgeWasShown = seekTransitionState.bridgeVisible
        try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.postReadySettleMs))
        oldPlayer.view?.removeFromSuperview()
        oldPlayer.shutdown()

        guard !Task.isCancelled else {
            restoreTransitionImmediately()
            return true
        }
        guard revision == seekRevision else { return false }

        pendingSeekPosition = nil
        seekTask = nil
        let actual = shadow.currentPlaybackTime
        currentTime = actual.isFinite ? actual : target
        let playable = shadow.playableTime
        bufferedTime = (playable.isFinite && playable >= currentTime) ? playable : currentTime
        bufferedRanges = shadow.bufferedTimeRanges
        if status == .ended { status = .paused }

        finishSeekTransition(player: shadow, bridgeWasShown: bridgeWasShown, revision: revision)
        updateStatus()
        Log.player.info("KSPlayer macOS 影子双解码器切换完成：target=\(target)s actual=\(self.currentTime)s ahead=\(max(0, self.bufferedTime - self.currentTime))s")
        return true
    }

    private func waitForShadowSignal(timeout: Duration) async {
        await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                let waiter = SignalWaiter(continuation: continuation)
                shadowWaiter = waiter
                let timeoutTask = Task { [weak waiter] in
                    try? await Task.sleep(for: timeout)
                    waiter?.signal()
                }
                waiter.onComplete = { timeoutTask.cancel() }
                if Task.isCancelled { waiter.signal() }
            }
        } onCancel: {
            Task { @MainActor [weak self] in
                self?.shadowWaiter?.signal()
            }
        }
        shadowWaiter = nil
    }

    private func teardownShadowPlayer(ifMatches target: KSMEPlayer? = nil) {
        if let target, shadowPlayer !== target { return }
        if let shadow = shadowPlayer {
            shadow.delegate = nil
            shadow.view?.removeFromSuperview()
            shadow.shutdown()
        }
        shadowPlayer = nil
        shadowOptions = nil
        shadowFailed = false
    }

    private func applySavedTracks(to targetPlayer: KSMEPlayer) {
        if let audioOrdinal = selectedAudioOrdinal {
            let tracks = targetPlayer.tracks(mediaType: .audio)
            if tracks.count > 1, tracks.indices.contains(audioOrdinal) {
                targetPlayer.select(track: tracks[audioOrdinal])
            }
        }
        if let subOrdinal = selectedSubtitleOrdinal {
            let tracks = embeddedSubtitleTracks(targetPlayer)
            tracks.forEach { $0.isEnabled = false }
            if tracks.indices.contains(subOrdinal) {
                targetPlayer.select(track: tracks[subOrdinal])
            }
        }
    }

    private func refreshPromotedMetadata(from promoted: KSMEPlayer) {
        if let subOrdinal = selectedSubtitleOrdinal {
            let tracks = embeddedSubtitleTracks(promoted)
            if tracks.indices.contains(subOrdinal) {
                embeddedSubtitle = tracks[subOrdinal] as? (any SubtitleInfo)
                isImageSubtitle = tracks[subOrdinal].isImageSubtitle
                hasEmbeddedSubtitle = true
            }
        }
        let video = promoted.tracks(mediaType: .video).first { $0.isEnabled }
        let audio = promoted.tracks(mediaType: .audio).first { $0.isEnabled }
        let range: String? = video?.dovi?.dv_profile == 7
            ? (configuration.dolbyPassthrough ? "Dolby Vision（P7 → P8.1）" : "HDR10（Dolby Vision P7 基础层）")
            : video?.formatDescription.map(PlaybackMediaInfo.dynamicRange)
        mediaInfo = PlaybackMediaInfo(
            video: (video as? FFmpegAssetTrack)?.codecName ?? video?.formatDescription.map(PlaybackMediaInfo.codecName),
            videoParameters: video?.description,
            dynamicRange: video?.dovi?.dv_profile == 5 || video?.dovi?.dv_profile == 8 ? "Dolby Vision" : range,
            audio: audio?.description,
            audioStreamIndex: audio.map { Int($0.trackID) }
        )
    }
    #endif

    /// 从当前真实增益 `currentAudioGainFactor` 按起止零斜率余弦 S 曲线渐变至目标增益，消除切点爆音。
    /// 调用方若需打断正在进行的回升任务，应在调用前取消 `audioFadeTask`，避免回升任务在内部自取消。
    private func fadeAudioGain(of player: KSMEPlayer, to targetFactor: Float, durationMs: Int, revision: UUID) async {
        guard !Task.isCancelled, seekRevision == revision else { return }
        let clampedTarget = min(max(targetFactor, 0), 1)
        let startFactor = min(max(currentAudioGainFactor, 0), 1)
        let baseVolume = savedPlaybackVolume ?? (player.playbackVolume > 0.01 ? player.playbackVolume : 1)
        let delta = abs(clampedTarget - startFactor)
        if isMuted || delta < 0.005 {
            currentAudioGainFactor = clampedTarget
            transitionAudioAttenuated = clampedTarget < 0.995
            player.playbackVolume = baseVolume * clampedTarget
            return
        }
        let stepMs = SeekTransitionPolicy.audioFadeStepMs
        let scaledDurationMs = max(stepMs, Int(Double(durationMs) * Double(delta)))
        let steps = max(1, scaledDurationMs / stepMs)
        transitionAudioAttenuated = clampedTarget < 0.995 || startFactor < 0.995
        for step in 1...steps {
            let linear = Double(step) / Double(steps)
            let eased = SeekTransitionPolicy.cosineEase(linear)
            let factor = min(max(startFactor + (clampedTarget - startFactor) * eased, 0), 1)
            currentAudioGainFactor = factor
            player.playbackVolume = baseVolume * factor
            if step < steps {
                try? await Task.sleep(for: .milliseconds(stepMs))
                guard !Task.isCancelled, seekRevision == revision else { return }
            }
        }
        currentAudioGainFactor = clampedTarget
        transitionAudioAttenuated = clampedTarget < 0.995
        player.playbackVolume = baseVolume * clampedTarget
    }

    private func finishSeekTransition(player: KSMEPlayer, bridgeWasShown: Bool, revision: UUID) {
        if bridgeWasShown {
            seekTransitionState = SeekTransitionState(
                bridgeVisible: false,
                previewFrame: seekTransitionState.previewFrame,
                prebufferingTarget: nil
            )
        } else if seekTransitionState.prebufferingTarget != nil {
            seekTransitionState.prebufferingTarget = nil
        }
        isSeekTransitionActive = false

        let swellDurationMs = bridgeWasShown
            ? SeekTransitionPolicy.audioSwellInLongMs
            : SeekTransitionPolicy.audioSwellInFastMs
        audioFadeTask?.cancel()
        audioFadeTask = Task { [weak self, weak player] in
            guard let self, let player else { return }
            await self.fadeAudioGain(of: player, to: 1, durationMs: swellDurationMs, revision: revision)
            guard !Task.isCancelled, self.seekRevision == revision else { return }
            self.audioFadeTask = nil
            self.savedPlaybackVolume = nil
        }

        if bridgeWasShown, seekTransitionState.previewFrame != nil {
            bridgeCleanupTask?.cancel()
            bridgeCleanupTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.bridgeFadeOutCleanupMs))
                guard !Task.isCancelled, let self, self.seekRevision == revision,
                      !self.seekTransitionState.bridgeVisible else { return }
                self.seekTransitionState.previewFrame = nil
            }
        }
    }

    private func restoreTransitionImmediately() {
        prebufferHintTask?.cancel()
        prebufferHintTask = nil
        bridgeDelayTask?.cancel()
        bridgeDelayTask = nil
        bridgeCleanupTask?.cancel()
        bridgeCleanupTask = nil
        audioFadeTask?.cancel()
        audioFadeTask = nil
        seekTransitionState = SeekTransitionState()
        isSeekTransitionActive = false
        currentAudioGainFactor = 1
        if transitionAudioAttenuated || savedPlaybackVolume != nil {
            transitionAudioAttenuated = false
            let restore = savedPlaybackVolume ?? 1
            savedPlaybackVolume = nil
            player?.playbackVolume = restore
        }
    }

    private func cancelSeek() {
        seekTask?.cancel()
        seekTask = nil
        interruptSeekWaiters()
        restoreTransitionImmediately()
        isPrebufferingSeek = false
        seekAttempt?.complete(false)
        seekAttempt = nil
        pendingSeekPosition = nil
    }

    @MainActor
    private final class SignalWaiter {
        private var continuation: CheckedContinuation<Void, Never>?
        var onComplete: (() -> Void)?

        init(continuation: CheckedContinuation<Void, Never>) {
            self.continuation = continuation
        }

        func signal() {
            guard let continuation else { return }
            self.continuation = nil
            let cleanup = onComplete
            onComplete = nil
            cleanup?()
            continuation.resume()
        }
    }

    @MainActor
    private final class SeekAttempt {
        private var continuation: CheckedContinuation<Bool, Never>?

        init(continuation: CheckedContinuation<Bool, Never>) {
            self.continuation = continuation
        }

        func complete(_ finished: Bool) {
            continuation?.resume(returning: finished)
            continuation = nil
        }
    }

    func cachedScrubFrame(at time: TimeInterval) async -> ScrubPreviewFrameSample? {
        guard let player, let frame = await player.cachedVideoPreview(at: time, width: 480),
              !Task.isCancelled, player === self.player else { return nil }
        return ScrubPreviewFrameSample(image: frame.image, time: frame.time)
    }

    public func makeScrubKeyframeGrabber(url: URL, httpHeaders: [String: String] = [:]) -> KSKeyframePreviewGrabber {
        if let player {
            return player.makeKeyframePreviewGrabber(url: url, httpHeaders: httpHeaders)
        }
        return KSKeyframePreviewGrabber(url: url, httpHeaders: httpHeaders)
    }

    public func currentFrameRate() -> Double? {
        guard let fps = player?.dynamicInfo?.displayFPS, fps > 0 else { return nil }
        return fps
    }

    public func setRate(_ rate: Float) {
        self.rate = rate
        player?.playbackRate = rate
    }

    public func setMuted(_ muted: Bool) {
        isMuted = muted
        player?.isMuted = muted
    }

    public func selectAudioTrack(ordinal: Int) async -> Bool {
        guard let player else { return false }
        let tracks = player.tracks(mediaType: .audio)
        guard tracks.count > 1, tracks.indices.contains(ordinal) else { return false }
        player.select(track: tracks[ordinal])
        selectedAudioOrdinal = ordinal
        mediaInfo?.audio = tracks[ordinal].description
        mediaInfo?.audioStreamIndex = Int(tracks[ordinal].trackID)
        return true
    }

    /// 选择文件内嵌的文本 / PGS 字幕（按字幕轨出现顺序，从 0 开始，不含闭路字幕）；nil 关闭。
    /// 与 Android / SenPlayer 一样由播放器自己从视频流读取字幕：服务器单独提取内嵌字幕需要读完整个文件，
    /// 文件在网盘挂载盘上时可能要数分钟。
    public func selectEmbeddedSubtitle(ordinal: Int?) {
        hasEmbeddedSubtitle = ordinal != nil
        selectedSubtitleOrdinal = ordinal
        guard let player, player.isReadyToPlay else {
            pendingSubtitleOrdinal = ordinal
            return
        }
        pendingSubtitleOrdinal = nil
        let tracks = embeddedSubtitleTracks(player)
        tracks.forEach { $0.isEnabled = false }
        embeddedSubtitle = nil
        activeSubtitleParts = []
        seenSubtitlePartIDs = []
        subtitleImageCache = [:]
        cachedSubtitleTextWindow = nil
        cachedSubtitleImageWindow = nil
        isImageSubtitle = false
        guard let ordinal, tracks.indices.contains(ordinal) else {
            if ordinal != nil { Log.player.error("KSPlayer 内嵌字幕：找不到第 \(ordinal ?? -1) 条（共 \(tracks.count) 条）") }
            return
        }
        player.select(track: tracks[ordinal])
        embeddedSubtitle = tracks[ordinal] as? (any SubtitleInfo)
        isImageSubtitle = tracks[ordinal].isImageSubtitle
        Log.player.info("KSPlayer 内嵌字幕：选中第 \(ordinal) 条 \(tracks[ordinal].name, privacy: .public)")
    }

    private func subtitleParts(at time: TimeInterval) -> (parts: [SubtitlePart], validStart: TimeInterval, validEnd: TimeInterval) {
        guard let embeddedSubtitle else { return ([], -.infinity, .infinity) }
        let found = embeddedSubtitle.search(for: time).filter { seenSubtitlePartIDs.insert(ObjectIdentifier($0)).inserted }
        if !found.isEmpty {
            cachedSubtitleTextWindow = nil
            cachedSubtitleImageWindow = nil
            let needsSort = (activeSubtitleParts.last?.start ?? -.infinity) > (found.first?.start ?? .infinity) || found.count > 1
            activeSubtitleParts.append(contentsOf: found)
            if needsSort {
                activeSubtitleParts.sort { $0.start < $1.start }
            }
            // PGS 通过新的显示集（包括空白清除包）结束上一幅图，end 常为 infinity。
            // 只保留最新显示集，避免字幕叠影以及整部电影的位图常驻内存。
            if isImageSubtitle, let latest = activeSubtitleParts.last?.start {
                activeSubtitleParts.removeAll { $0.start < latest }
                let ids = Set(activeSubtitleParts.map(ObjectIdentifier.init))
                seenSubtitlePartIDs = ids
                subtitleImageCache = subtitleImageCache.filter { ids.contains($0.key) }
            }
        }
        guard !activeSubtitleParts.isEmpty else { return ([], time, time) }
        if isImageSubtitle {
            let matching = activeSubtitleParts.filter { $0 == time }
            let endBound = matching.map(\.end).min() ?? time
            return (matching, time, min(endBound, time + 0.25))
        }
        // 二分查找起点不晚于 `time` 的位置，最多回看 12 条（兼容重叠多行字幕），避免长片主线程 O(N) 全表扫描。
        var low = 0
        var high = activeSubtitleParts.count
        while low < high {
            let mid = (low + high) / 2
            if activeSubtitleParts[mid].start <= time { low = mid + 1 } else { high = mid }
        }
        var active: [SubtitlePart] = []
        var validStart: TimeInterval = -.infinity
        var validEnd: TimeInterval = low < activeSubtitleParts.count ? activeSubtitleParts[low].start : (time + 0.25)
        var index = low - 1
        while index >= 0, low - index <= 12 {
            let part = activeSubtitleParts[index]
            if part == time {
                active.insert(part, at: 0)
                validStart = max(validStart, part.start)
                validEnd = min(validEnd, part.end)
            } else if part.end <= time {
                validStart = max(validStart, part.end)
            }
            index -= 1
        }
        return (active, validStart, validEnd)
    }

    public func embeddedSubtitleText(at time: TimeInterval) -> String? {
        guard let embeddedSubtitle else { return nil }
        if let cached = cachedSubtitleTextWindow, time >= cached.start, time < cached.end {
            // 仅确认解码队列是否有新到达的字幕包；无新包时直接 O(1) 返回缓存文本。
            let newlyArrived = embeddedSubtitle.search(for: time).filter { seenSubtitlePartIDs.insert(ObjectIdentifier($0)).inserted }
            if newlyArrived.isEmpty {
                return cached.text
            }
            // 有新包则并入表并失效缓存。
            let needsSort = (activeSubtitleParts.last?.start ?? -.infinity) > (newlyArrived.first?.start ?? .infinity) || newlyArrived.count > 1
            activeSubtitleParts.append(contentsOf: newlyArrived)
            if needsSort { activeSubtitleParts.sort { $0.start < $1.start } }
            cachedSubtitleTextWindow = nil
        }
        let result = subtitleParts(at: time)
        let text = result.parts
            .compactMap { $0.text?.string }
            .joined(separator: "\n")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let resolved = text.isEmpty ? nil : text
        if result.validEnd > result.validStart {
            cachedSubtitleTextWindow = (result.validStart, result.validEnd, resolved)
        }
        return resolved
    }

    public func embeddedSubtitleImages(at time: TimeInterval) -> [EmbeddedSubtitleImage] {
        guard isImageSubtitle, let embeddedSubtitle else { return [] }
        if let cached = cachedSubtitleImageWindow, time >= cached.start, time < cached.end {
            let newlyArrived = embeddedSubtitle.search(for: time).filter { seenSubtitlePartIDs.insert(ObjectIdentifier($0)).inserted }
            if newlyArrived.isEmpty {
                return cached.images
            }
            activeSubtitleParts.append(contentsOf: newlyArrived)
            activeSubtitleParts.sort { $0.start < $1.start }
            if let latest = activeSubtitleParts.last?.start {
                activeSubtitleParts.removeAll { $0.start < latest }
                let ids = Set(activeSubtitleParts.map(ObjectIdentifier.init))
                seenSubtitlePartIDs = ids
                subtitleImageCache = subtitleImageCache.filter { ids.contains($0.key) }
            }
            cachedSubtitleImageWindow = nil
        }
        let result = subtitleParts(at: time)
        let images: [EmbeddedSubtitleImage] = result.parts.compactMap { part in
            guard let bitmap = part.image else { return nil }
            let id = ObjectIdentifier(part)
            let image: CGImage?
            if let cached = subtitleImageCache[id] { image = cached } else {
                #if os(macOS)
                image = bitmap.cgImage(forProposedRect: nil, context: nil, hints: nil)
                #else
                image = bitmap.cgImage
                #endif
                subtitleImageCache[id] = image
                if image != nil {
                    Log.player.debug("PGS 显示集：\(part.start)s canvas=\(Int(part.imageCanvasSize.width))x\(Int(part.imageCanvasSize.height)) origin=\(Int(part.origin.x)),\(Int(part.origin.y))")
                }
            }
            guard let image, part.imageCanvasSize.width > 0, part.imageCanvasSize.height > 0 else { return nil }
            return EmbeddedSubtitleImage(image: image, origin: part.origin, canvasSize: part.imageCanvasSize)
        }
        if result.validEnd > result.validStart {
            cachedSubtitleImageWindow = (result.validStart, result.validEnd, images)
        }
        return images
    }

    private func embeddedSubtitleTracks(_ player: KSMEPlayer) -> [any MediaPlayerTrack] {
        player.tracks(mediaType: .subtitle).filter { !$0.description.lowercased().contains("eia_608") }
    }

    /// 画中画字幕：非 nil 时每帧送入显示图层前叠加字幕（保持原帧格式，见 `SubtitleBurner.burnPreservingFormat`）。
    /// 重新加载（换码流）后沿用。
    func setPictureInPictureSubtitles(_ burner: SubtitleBurner?) {
        pictureInPictureBurner = burner
        options?.displayFrameTransform = Self.frameTransform(burner)
    }

    private static func frameTransform(_ burner: SubtitleBurner?) -> ((CVPixelBuffer) -> CVPixelBuffer?)? {
        guard let burner else { return nil }
        #if DEBUG
        // `VELA_DEBUG_DUMP_PIP=1`：把画中画期间第一帧叠字幕前后的画面写成 PNG（系统小窗无法截图，排查画面错位用）。
        if ProcessInfo.processInfo.environment["VELA_DEBUG_DUMP_PIP"] != nil {
            let dumped = OSAllocatedUnfairLock(initialState: false)
            return { source in
                let output = burner.burnPreservingFormat(source)
                if !dumped.withLock({ let was = $0; $0 = true; return was }) {
                    DebugFrameDump.write(source, name: "pip-source")
                    if let output { DebugFrameDump.write(output, name: "pip-burned") }
                }
                return output
            }
        }
        #endif
        return { burner.burnPreservingFormat($0) }
    }

    public func captureFrame() async -> CGImage? {
        await player?.thumbnailImageAtCurrentTime()
    }

    /// 画面比例：适应 / 填充（裁切）/ 拉伸。
    public func setGravity(_ gravity: PlayerController.VideoGravity) {
        contentMode = switch gravity {
        case .fit: .scaleAspectFit
        case .fill: .scaleAspectFill
        case .stretch: .scaleToFill
        }
        player?.contentMode = contentMode
    }

    func setDisplayEnqueueSuppressed(_ suppressed: Bool) {
        suppressesDisplayEnqueue = suppressed
        player?.suppressesDisplayEnqueue = suppressed
    }

    /// 最近一帧解码画面（VR 转平面逐帧读取）。软解得到的帧不是 `CVPixelBuffer` 时为 nil。
    public func currentPixelBuffer() -> CVPixelBuffer? {
        player?.videoOutput?.pixelBuffer?.cvPixelBuffer
    }

    /// 解码画面上的元数据；直通（没有解码画面）或尚未出帧时退回容器声明的值。
    public var hdrStaticMetadata: HDRStaticMetadata? {
        if let pixelBuffer = currentPixelBuffer() { return HDRStaticMetadata(pixelBuffer: pixelBuffer) }
        return player?.tracks(mediaType: .video).first { $0.isEnabled }?.formatDescription
            .flatMap(HDRStaticMetadata.init(formatDescription:))
    }

    public func stop() {
        cancelSeek()
        #if os(macOS)
        teardownShadowPlayer()
        shadowPrebufferDisabledForSource = false
        #endif
        activeSource = nil
        selectedAudioOrdinal = nil
        pollTimer?.invalidate()
        pollTimer = nil
        wantsPlay = false
        player?.delegate = nil
        embeddedSubtitle = nil
        activeSubtitleParts = []
        seenSubtitlePartIDs = []
        subtitleImageCache = [:]
        cachedSubtitleTextWindow = nil
        cachedSubtitleImageWindow = nil
        hasEmbeddedSubtitle = false
        mediaInfo = nil
        bufferingProgress = nil
        teardownPictureInPicture(of: player)
        player?.shutdown()
        player?.view?.removeFromSuperview()
        player = nil
        options = nil
        status = .idle
    }

    /// 显式关闭并解绑 KSMEPlayer 持有的 `AVPictureInPictureController`：
    /// 本引擎直接使用 `KSMEPlayer`（不经过 `KSPlayerLayer`），需主动清空 `contentSource` 与自动画中画标记。
    private func teardownPictureInPicture(of player: KSMEPlayer?) {
        guard hasAccessedPictureInPictureController, let pip = player?.pipController else {
            hasAccessedPictureInPictureController = false
            return
        }
        hasAccessedPictureInPictureController = false
        #if os(iOS)
        pip.canStartPictureInPictureAutomaticallyFromInline = false
        #endif
        if pip.isPictureInPictureActive {
            pip.stopPictureInPicture()
        }
        pip.delegate = nil
        pip.contentSource = nil
    }

    #if DEBUG
    /// 画中画画面比例排查用：显示图层与视图尺寸、送出帧的像素尺寸与像素宽高比。
    func pictureInPictureDiagnostics() -> String {
        guard let output = player?.videoOutput else { return "无视频输出" }
        let layer = output.displayLayer
        var text = "layer.bounds=\(layer.bounds.size) gravity=\(layer.videoGravity.rawValue) superlayer=\(layer.superlayer?.bounds.size ?? .zero)"
        if let buffer = output.pixelBuffer?.cvPixelBuffer {
            let par = CVBufferCopyAttachment(buffer, kCVImageBufferPixelAspectRatioKey, nil)
            let aperture = CVBufferCopyAttachment(buffer, kCVImageBufferCleanApertureKey, nil)
            text += " frame=\(CVPixelBufferGetWidth(buffer))x\(CVPixelBufferGetHeight(buffer)) par=\(String(describing: par)) cleanAperture=\(String(describing: aperture))"
        }
        if let format = output.pixelBuffer?.formatDescription {
            text += " formatDimensions=\(CMVideoFormatDescriptionGetDimensions(format))"
        }
        text += " pipActive=\(pictureInPictureController?.isPictureInPictureActive ?? false)"
        return text
    }
    #endif

    // MARK: - 内部

    private func attachVideoView() {
        guard let view = player?.view, view.superview !== containerView else { return }
        view.removeFromSuperview()
        view.frame = containerView.bounds
        #if os(iOS)
        view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        #else
        view.autoresizingMask = [.width, .height]
        #endif
        containerView.addSubview(view)
        player?.contentMode = contentMode
    }

    private func updatePolling() {
        let interval: TimeInterval?
        switch status {
        case .playing, .buffering: interval = 0.25
        case .paused, .loading: interval = 0.5
        default: interval = nil
        }
        guard pollTimer?.timeInterval != interval else { return }
        pollTimer?.invalidate()
        pollTimer = nil
        pollTick = 0
        guard let interval else { return }
        let ticksPerSecond = Int(1 / interval)
        let timer = Timer(timeInterval: interval, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.poll(ticksPerSecond: ticksPerSecond) }
        }
        timer.tolerance = interval * 0.2
        RunLoop.main.add(timer, forMode: .common)
        pollTimer = timer
    }

    private func poll(ticksPerSecond: Int) {
        guard let player, player.isReadyToPlay else { return }
        let time = player.currentPlaybackTime
        if pendingSeekPosition == nil || isPrebufferingSeek {
            if time.isFinite, player.playbackState != .seeking, abs(currentTime - time) >= 0.05 { currentTime = time }
            let playable = player.playableTime
            // 对齐 AVPlayerEngine 0.1s 阈值：消除浮点微小抖动触发的 4Hz 全量 SwiftUI 重绘。
            if playable.isFinite, abs(bufferedTime - playable) >= 0.1 { bufferedTime = playable }
        }
        let now = CACurrentMediaTime()
        if now - lastBufferedRangesUpdateAt >= 0.5 || bufferedRanges.isEmpty {
            lastBufferedRangesUpdateAt = now
            let ranges = player.bufferedTimeRanges
            if !Self.rangesApproximatelyEqual(bufferedRanges, ranges) { bufferedRanges = ranges }
        }
        // 部分片源打开时还不知道画面尺寸，首帧解码后才有。
        if videoSize == .zero, player.naturalSize != .zero { videoSize = player.naturalSize }
        pollTick += 1
        if !hasLoggedHDRMetadata, pollTick % ticksPerSecond == 0, let metadata = hdrStaticMetadata {
            hasLoggedHDRMetadata = true
            Log.player.info("KSPlayer HDR 元数据：\(metadata.summary, privacy: .public)")
        }
        if pollTick % ticksPerSecond == 0, let bytes = player.dynamicInfo?.bytesRead {
            if let last = lastBytesRead, now > last.at, bytes >= last.bytes {
                let throughput = Double(bytes - last.bytes) * 8 / (now - last.at)
                if let prev = networkThroughput {
                    if abs(prev - throughput) >= max(prev * 0.05, 100_000) { networkThroughput = throughput }
                } else {
                    networkThroughput = throughput
                }
            }
            lastBytesRead = (bytes, now)
        }
        if pollTick % (5 * ticksPerSecond) == 0 {
            let ahead = max(0, bufferedTime - currentTime)
            if status == .playing, !isLocalMedia,
               let relaxed = weakNetworkPolicy.recordSmoothPlayback(at: now, ahead: ahead) {
                options?.preferredForwardBufferDuration = relaxed
                Log.player.info("KSPlayer 弱网恢复流畅：缓冲恢复门槛回落至 \(relaxed)s")
            }
            Log.player.info("KSPlayer 供流：time=\(self.currentTime)s ahead=\(ahead)s inputMbps=\((self.networkThroughput ?? 0) / 1_000_000) status=\(String(describing: self.status), privacy: .public) dropped=\(player.dynamicInfo?.droppedVideoFrameCount ?? 0)")
        }
    }

    private static func rangesApproximatelyEqual(_ lhs: [ClosedRange<TimeInterval>], _ rhs: [ClosedRange<TimeInterval>]) -> Bool {
        guard lhs.count == rhs.count else { return false }
        for (a, b) in zip(lhs, rhs) {
            if abs(a.lowerBound - b.lowerBound) >= 0.15 || abs(a.upperBound - b.upperBound) >= 0.15 {
                return false
            }
        }
        return true
    }

    private func updateStatus() {
        guard let player else { return }
        if case .failed = status { return }
        let playbackState = player.playbackState
        let next: PlaybackStatus
        switch playbackState {
        case _ where pendingSeekPosition != nil && !isPrebufferingSeek:
            next = wantsPlay ? .buffering : .paused
        case .finished:
            next = .ended
        case .playing, .seeking:
            next = player.loadState == .playable && playbackState == .playing ? .playing : .buffering
        case .paused, .stopped:
            next = status == .ended ? .ended : (player.isReadyToPlay ? .paused : .loading)
        case .idle:
            next = player.isReadyToPlay ? (wantsPlay ? .buffering : .paused) : .loading
        }
        guard status != next else { return }
        let previous = status
        status = next
        if next != .buffering && next != .loading {
            bufferingProgress = nil
        }
        // 非起播、非手动拖动时从正常播放跌入缓冲：说明网络带宽低于码率或出现抖动，自适应抬高续播蓄水门槛防锯齿卡顿。
        if previous == .playing, next == .buffering, !isLocalMedia, pendingSeekPosition == nil, !isSeekTransitionActive {
            let raised = weakNetworkPolicy.recordMidPlaybackStall(at: CACurrentMediaTime(), throughput: networkThroughput)
            if let options, abs(options.preferredForwardBufferDuration - raised) >= 0.5 {
                options.preferredForwardBufferDuration = raised
                Log.player.info("KSPlayer 弱网自适应蓄水：近期卡顿 \(self.weakNetworkPolicy.recentStallCount) 次，恢复门槛提升至 \(raised)s")
            }
        }
        updatePolling()
        Log.player.info("KSPlayer 状态：\(String(describing: previous), privacy: .public) -> \(String(describing: self.status), privacy: .public) time=\(self.currentTime)s ahead=\(max(0, self.bufferedTime - self.currentTime))s")
    }

    /// 与系统内核相同的音频会话：静音开关下仍出声、后台继续播放、画中画可用。
    private func activateAudioSession() {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        do {
            try session.setCategory(.playback, mode: .moviePlayback, policy: .longFormVideo)
            try session.setActive(true)
        } catch {
            Log.player.error("音频会话配置失败：\(error.localizedDescription, privacy: .public)")
        }
        #endif
    }
}

extension KSPlayerEngine: MediaPlayerDelegate {
    public func readyToPlay(player: some MediaPlayerProtocol) {
        #if os(macOS)
        if let shadow = shadowPlayer, player === shadow {
            applySavedTracks(to: shadow)
            shadowWaiter?.signal()
            return
        }
        #endif
        guard player === self.player else { return }
        duration = player.duration.isFinite ? player.duration : 0
        videoSize = player.naturalSize
        attachVideoView()
        if wantsPlay { player.play() }
        if let pendingSubtitleOrdinal { selectEmbeddedSubtitle(ordinal: pendingSubtitleOrdinal) }
        updateStatus()
        let video = player.tracks(mediaType: .video).first { $0.isEnabled }
        let audio = player.tracks(mediaType: .audio).first { $0.isEnabled }
        let range: String?
        if video?.dovi?.dv_profile == 7 {
            range = configuration.dolbyPassthrough ? "Dolby Vision（P7 → P8.1）" : "HDR10（Dolby Vision P7 基础层）"
        } else {
            range = video?.formatDescription.map(PlaybackMediaInfo.dynamicRange)
            // P5 / P8 直通、P7 经 libdovi 转 P8.1 直通时系统均按 Dolby Vision 映射。
        }
        mediaInfo = PlaybackMediaInfo(
            video: (video as? FFmpegAssetTrack)?.codecName ?? video?.formatDescription.map(PlaybackMediaInfo.codecName),
            videoParameters: video?.description,
            dynamicRange: video?.dovi?.dv_profile == 5 || video?.dovi?.dv_profile == 8 ? "Dolby Vision" : range,
            audio: audio?.description,
            audioStreamIndex: audio.map { Int($0.trackID) }
        )
        Log.player.info("KSPlayer readyToPlay size=\(Int(self.videoSize.width))x\(Int(self.videoSize.height)) codec=\(video?.description ?? "-", privacy: .public)")
    }

    public func changeLoadState(player: some MediaPlayerProtocol) {
        #if os(macOS)
        if let shadow = shadowPlayer, player === shadow {
            shadowWaiter?.signal()
            return
        }
        #endif
        guard player === self.player else { return }
        if player.loadState == .playable {
            playableWaiter?.signal()
        }
        updateStatus()
    }

    public func changeBuffering(player: some MediaPlayerProtocol, progress: Int) {
        #if os(macOS)
        if let shadow = shadowPlayer, player === shadow {
            shadowWaiter?.signal()
            return
        }
        #endif
        guard player === self.player else { return }
        if status == .buffering || status == .loading {
            let clamped = min(max(progress, 0), 100)
            if bufferingProgress != clamped { bufferingProgress = clamped }
        }
    }

    public func playBack(player: some MediaPlayerProtocol, loopCount: Int) {}

    public func finish(player: some MediaPlayerProtocol, error: Error?) {
        #if os(macOS)
        if let shadow = shadowPlayer, player === shadow {
            shadowFailed = true
            shadowWaiter?.signal()
            return
        }
        #endif
        guard player === self.player else { return }
        if let error {
            cancelSeek()
            Log.player.error("KSPlayer 播放失败：\(error.localizedDescription, privacy: .public)")
            status = .failed(error.localizedDescription)
        } else {
            interruptSeekWaiters()
            restoreTransitionImmediately()
            let time = player.currentPlaybackTime
            if time.isFinite, currentTime != time { currentTime = time }
            if !isLocalMedia, duration > 60, currentTime < duration - 15 {
                Log.player.error("KSPlayer 网络流提前 EOF：pos=\(String(format: "%.1f", self.currentTime), privacy: .public)s duration=\(String(format: "%.1f", self.duration), privacy: .public)s")
                status = .failed(Self.prematureEOFMessage)
            } else {
                status = .ended
            }
        }
        updatePolling()
    }
}

private final class VelaKSOptions: KSOptions {
    var preferredAudioOrdinal: Int?

    override func wantedAudio(tracks: [MediaPlayerTrack]) -> Int? {
        guard let preferredAudioOrdinal, tracks.indices.contains(preferredAudioOrdinal) else { return nil }
        return preferredAudioOrdinal
    }
}
