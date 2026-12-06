import AVFoundation
import Foundation
import Observation
import VelaCore

/// 基于 AVPlayer 的默认内核。
///
/// HDR10 / 杜比视界（Profile 5、8.x）/ HLG 由系统自动按显示能力输出，不做色彩映射；
/// 空间音频与杜比全景声在 AirPods / 支持的扬声器上由系统处理。
@MainActor
@Observable
public final class AVPlayerEngine: PlaybackEngine, VideoDecodeDiagnosing, MultichannelSpatializationConfigurable, ManifestSubtitleSelecting, PlaybackMediaInfoProviding {
    public let kind: PlaybackEngineKind = .avFoundation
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
    @ObservationIgnored public var preciseSeeking = false
    /// 多声道音频交给系统空间音频处理；false 时只允许单声道 / 立体声空间化（下次加载生效）。
    @ObservationIgnored public var allowsMultichannelSpatialization = true
    /// 访问日志读取有开销：每 4 次进度回调（约 1 秒）读一次。
    @ObservationIgnored private var throughputTick = 0
    public private(set) var videoSize: CGSize = .zero
    public private(set) var mediaInfo: PlaybackMediaInfo?
    /// 有视频轨、已播放数秒却始终没有画面（只有声音）：系统解码器打不开该视频，常见于超过本机硬解上限的分辨率
    /// （如 8192 宽的 8K VR）或 MP4 中 `hev1` 标签的 HEVC。界面据此提示并提供改用 KSPlayer / 服务器缩放转码。
    public private(set) var videoDecodeIssue: String?
    /// 本次加载或跳转后持续处于 `.playing` 的 4 Hz 采样次数，满 20 次（约 5 秒）仍无画面才判定解码失败。
    @ObservationIgnored private var playingTicks = 0

    public let player = AVPlayer()
    @ObservationIgnored private var seekRevision = UUID()
    @ObservationIgnored private var audioFadeTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeDelayTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeCleanupTask: Task<Void, Never>?
    @ObservationIgnored private var prebufferHintTask: Task<Void, Never>?
    @ObservationIgnored private var settleTask: Task<Void, Never>?
    @ObservationIgnored private var currentAudioGainFactor: Float = 1
    @ObservationIgnored private var transitionAudioAttenuated = false
    @ObservationIgnored private var seekStartedAt: ContinuousClock.Instant?
    /// 后台预缓冲专用静音播放器与待切换条目：在主 `player` 保持流畅续播的同时预读目标位置并预热解码帧。
    @ObservationIgnored private var stagingPlayer: AVPlayer?
    @ObservationIgnored private var stagingItem: AVPlayerItem?
    @ObservationIgnored private var stagingObservations: [NSKeyValueObservation] = []
    @ObservationIgnored private var stagingWaiter: SignalWaiter?
    @ObservationIgnored private var stagingPrerollRequested = false
    @ObservationIgnored private var stagingPrerollCompleted = false
    @ObservationIgnored private var playableWaiter: SignalWaiter?
    /// 当前片源在后台并发预缓冲失败时（如服务器限制单连接），本片源期间自动退回直接跳转。
    @ObservationIgnored private var stagingPrebufferDisabledForSource = false
    /// 记住当前片源选中的音轨与码流字幕轨，后台预缓冲新建 `AVPlayerItem` 切换时自动继承。
    @ObservationIgnored private var selectedAudioOrdinal: Int?
    @ObservationIgnored private var selectedManifestSubtitle: (ordinal: Int?, name: String?)?
    @ObservationIgnored private var wantsPlay = false
    @ObservationIgnored private var activeSource: PlaybackSource?
    @ObservationIgnored private var timeObserver: Any?
    @ObservationIgnored private var playerObservations: [NSKeyValueObservation] = []
    /// 随当前 AVPlayerItem 替换而重建。
    @ObservationIgnored private var itemObservations: [NSKeyValueObservation] = []
    @ObservationIgnored private var endObserver: (any NSObjectProtocol)?
    /// 用户选择的倍速；AVPlayer 暂停时 rate 为 0，需要单独记住。
    @ObservationIgnored private var preferredRate: Float = 1

    public var surface: PlaybackSurface { .avPlayer(player) }

    public var preciseCurrentTime: TimeInterval {
        if pendingSeekPosition != nil && !isPrebufferingSeek { return currentTime }
        let seconds = player.currentTime().seconds
        return seconds.isFinite ? seconds : currentTime
    }

    /// 等待中的连续缓冲从当前条目实时读取，暂停推进时的进度回调不会更新 bufferedTime。
    public var isWaitingWithBufferedVideo: Bool {
        guard player.timeControlStatus == .waitingToPlayAtSpecifiedRate, pendingSeekPosition == nil,
              !player.isExternalPlaybackActive,
              let item = player.currentItem, item.status == .readyToPlay, !item.isPlaybackBufferEmpty,
              item.tracks.contains(where: { $0.isEnabled && $0.assetTrack?.mediaType == .video }) else { return false }
        let time = player.currentTime()
        guard let end = Self.bufferEnd(in: item, at: time) else { return false }
        return end - time.seconds >= max(3, Double(rate) * 3)
    }

    private let forMusic: Bool

    public init(forMusic: Bool = false) {
        self.forMusic = forMusic
        preciseSeeking = forMusic
        // 由系统预估缓冲是否跟得上再起播 / 恢复，避免高码率片源在带宽不足时播一下卡一下。
        player.automaticallyWaitsToMinimizeStalling = true
        player.appliesMediaSelectionCriteriaAutomatically = true
        #if os(iOS)
        player.allowsExternalPlayback = true
        #endif
        observePlayer()
    }

    public func load(_ source: PlaybackSource) {
        load(source, asset: nil)
    }

    public func load(_ source: PlaybackSource, asset preparedAsset: AVURLAsset?) {
        if timeObserver == nil { observePlayer() }
        cancelSeek()
        status = .loading
        duration = 0
        bufferedTime = 0
        bufferedRanges = []
        networkThroughput = nil
        throughputTick = 0
        mediaInfo = nil
        videoDecodeIssue = nil
        playingTicks = 0
        selectedAudioOrdinal = nil
        selectedManifestSubtitle = nil
        stagingPrebufferDisabledForSource = false
        wantsPlay = true
        activeSource = source
        // 时间回调要等开始播放才更新；起播即失败时换内核 / 重试要从这里取位置，不能沿用上一条目的时间或 0。
        currentTime = source.startTime
        activateAudioSession()
        var options: [String: Any] = [:]
        if !source.httpHeaders.isEmpty {
            options["AVURLAssetHTTPHeaderFieldsKey"] = source.httpHeaders
        }
        if let mimeType = source.mimeType {
            options[AVURLAssetOverrideMIMETypeKey] = mimeType
        }
        let asset = preparedAsset ?? AVURLAsset(url: source.url, options: options)
        let item = AVPlayerItem(asset: asset)
        item.allowedAudioSpatializationFormats = allowsMultichannelSpatialization ? .monoStereoAndMultichannel : .monoAndStereo
        // 预缓冲时长（秒）；0 表示由系统按网络情况决定。高码率片源（如 8K VR）可在设置中调大以减少卡顿。
        item.preferredForwardBufferDuration = source.forwardBufferDuration
        item.canUseNetworkResourcesForLiveStreamingWhilePaused = !source.isMetered
        observeItem(item)
        player.replaceCurrentItem(with: item)
        if source.startTime > 0 {
            // 普通续播允许小幅靠近关键帧，减少起播时的额外解码；精准定位仍从记录的位置继续。
            let tolerance = preciseSeeking ? CMTime.zero : CMTime(value: 1, timescale: 2)
            player.seek(to: CMTime(seconds: source.startTime, preferredTimescale: 600), toleranceBefore: tolerance, toleranceAfter: tolerance)
        }
        play()
    }

    public func play() {
        wantsPlay = true
        if status == .ended, pendingSeekPosition == nil {
            player.seek(to: .zero)
        }
        if pendingSeekPosition != nil && !isPrebufferingSeek {
            status = .buffering
            return
        }
        player.defaultRate = preferredRate
        player.play()
    }

    public func pause() {
        wantsPlay = false
        cancelStagingPrebuffer()
        playableWaiter?.signal()
        playableWaiter = nil
        restoreTransitionImmediately()
        player.pause()
        if pendingSeekPosition != nil {
            status = .paused
        }
    }

    public func seek(to seconds: TimeInterval) async {
        guard seconds.isFinite, !Task.isCancelled, let item = player.currentItem else { return }
        let target = duration > 0 ? min(max(0, seconds), duration) : max(0, seconds)
        let time = CMTime(seconds: target, preferredTimescale: 600)
        guard time.isNumeric else { return }
        let revision = UUID()
        seekRevision = revision
        playingTicks = 0
        pendingSeekPosition = target
        // 立刻取消在途旧跳转、后台预缓冲与过渡计时器，连续快进 / 点击进度条时 0ms 抢占到最新目标。
        cancelStagingPrebuffer()
        cancelTransitionTimers()
        playableWaiter?.signal()
        playableWaiter = nil
        item.cancelPendingSeeks()

        let tolerance: CMTime = preciseSeeking ? .zero : CMTime(value: 1, timescale: 2)
        let isLocalFile = activeSource?.url.isFileURL == true
        let targetBufferEnd = Self.bufferEnd(in: item, at: time)
        let targetAlreadyBuffered = isLocalFile || (targetBufferEnd.map { $0 - target >= 0.5 } ?? false)
        let alreadyBridged = seekTransitionState.bridgeVisible
        let alreadyTransitioning = isSeekTransitionActive || alreadyBridged
        let jumpDistance = abs(target - currentTime)
        let currentPos = player.currentTime()
        let currentAhead: TimeInterval = {
            guard currentPos.isNumeric, currentPos.seconds.isFinite,
                  let end = Self.bufferEnd(in: item, at: currentPos) else { return 0 }
            return max(0, end - currentPos.seconds)
        }()
        // 仅在直链 HTTP(S) 片源上启用影子预缓冲：服务器转码 HLS（allowsByteRangeCaching == false）共享 PlaySessionId，
        // 并发请求远端分片会中断正在播放的服务器端转码进程；AirPlay 期间也不替换 currentItem。
        let canStagePrebuffer: Bool = {
            guard !forMusic,
                  !isLocalFile,
                  !stagingPrebufferDisabledForSource,
                  !player.isExternalPlaybackActive,
                  let source = activeSource,
                  source.allowsByteRangeCaching,
                  let scheme = source.url.scheme?.lowercased(),
                  scheme == "http" || scheme == "https" else { return false }
            return true
        }()
        let shouldPrebufferBeforeJump = canStagePrebuffer
            && wantsPlay
            && player.timeControlStatus == .playing
            && duration > 0
            && jumpDistance > SeekTransitionPolicy.prebufferMinJump
            && !targetAlreadyBuffered
            && currentAhead >= SeekTransitionPolicy.avPrebufferMinCurrentAhead

        // 1. 目标未缓存且跨度超过 1.5s：保持主播放器原画面与声音自然续播，在静音影子条目上预读 ≥5s 连续缓冲并预热解码帧；
        //    若预缓冲超过 350ms 宽限期，再展示顶部轻量目标时间胶囊，快网场景零打扰。
        var preparedItem: AVPlayerItem?
        if shouldPrebufferBeforeJump, let source = activeSource {
            isPrebufferingSeek = true
            prebufferHintTask?.cancel()
            prebufferHintTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.prebufferHintDelayMs))
                guard !Task.isCancelled, let self, self.seekRevision == revision, self.isPrebufferingSeek else { return }
                self.seekTransitionState.prebufferingTarget = target
            }
            preparedItem = await prebufferTargetItem(
                from: item,
                source: source,
                target: target,
                tolerance: tolerance,
                revision: revision
            )
            guard seekRevision == revision else { return }
            prebufferHintTask?.cancel()
            prebufferHintTask = nil
            isPrebufferingSeek = false
            if seekTransitionState.prebufferingTarget == target {
                seekTransitionState.prebufferingTarget = nil
            }
            if Task.isCancelled {
                restoreTransitionImmediately()
                return
            }
        }

        let stillPlayingOrTransitioning = wantsPlay && (player.timeControlStatus != .paused || alreadyTransitioning)
        let shouldUseNaturalTransition = !forMusic
            && stillPlayingOrTransitioning
            && duration > 0
            && (preparedItem != nil || !targetAlreadyBuffered || jumpDistance >= SeekTransitionPolicy.audioSoftenMinJump || alreadyTransitioning)

        if !shouldUseNaturalTransition, alreadyTransitioning || transitionAudioAttenuated {
            restoreTransitionImmediately()
        }

        // 2. 命中影子预缓冲：余弦微衰减后原子替换已预热条目，立即以主时钟同步拉起音画；
        //    未命中或未启用预缓冲：沿用直接跳转路径。
        if let readyItem = preparedItem {
            if shouldUseNaturalTransition {
                isSeekTransitionActive = true
                let proactiveBridgeFrame = seekBridgeFrameProvider?(target)
                if proactiveBridgeFrame != nil || alreadyBridged {
                    seekTransitionState = SeekTransitionState(
                        bridgeVisible: true,
                        previewFrame: proactiveBridgeFrame ?? seekTransitionState.previewFrame,
                        prebufferingTarget: nil
                    )
                }
                await fadeAudioGain(
                    to: SeekTransitionPolicy.audioDuckFloor,
                    durationMs: SeekTransitionPolicy.audioDuckOutLongMs,
                    revision: revision
                )
                guard seekRevision == revision, !Task.isCancelled else { return }
                if !seekTransitionState.bridgeVisible {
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

            seekStartedAt = ContinuousClock.now
            observeItem(readyItem, preserveMetadata: true)
            player.replaceCurrentItem(with: readyItem)
            if wantsPlay {
                player.defaultRate = preferredRate
                player.play()
                if player.timeControlStatus != .playing {
                    await waitForPlaying(timeoutMs: SeekTransitionPolicy.readyWaitTimeoutMs, revision: revision)
                    guard seekRevision == revision else { return }
                    if Task.isCancelled {
                        restoreTransitionImmediately()
                        return
                    }
                }
            } else {
                restoreTransitionImmediately()
                player.pause()
            }

            pendingSeekPosition = nil
            let position = player.currentTime()
            currentTime = position.isNumeric ? position.seconds : target
            updateBufferedMetrics(from: readyItem, at: position.isNumeric ? position : time)
            if status == .ended, duration <= 0 || currentTime < duration - 0.5 {
                status = .paused
            }
            if wantsPlay {
                if player.timeControlStatus == .playing {
                    scheduleSeekTransitionCompletion(revision: revision)
                }
            } else {
                restoreTransitionImmediately()
                player.pause()
            }
            apply(timeControlStatus: player.timeControlStatus)
            Log.player.info("AVPlayer 预缓冲切换：target=\(target)s actual=\(self.currentTime)s ahead=\(max(0, self.bufferedTime - self.currentTime))s")
            return
        }

        // 未缓冲的网络跳转在余弦微衰减后同步暂停，消除生硬断音与画停声播；
        // 已在缓冲区内或本地文件直接热跳转，且 160ms 内就绪时全程零遮挡。
        let pausedForColdSeek = !targetAlreadyBuffered && wantsPlay && player.timeControlStatus != .paused
        if shouldUseNaturalTransition {
            isSeekTransitionActive = true
            let proactiveBridgeFrame = (pausedForColdSeek || alreadyBridged)
                ? seekBridgeFrameProvider?(target)
                : nil
            if proactiveBridgeFrame != nil || alreadyBridged {
                seekTransitionState = SeekTransitionState(
                    bridgeVisible: true,
                    previewFrame: proactiveBridgeFrame ?? seekTransitionState.previewFrame,
                    prebufferingTarget: nil
                )
            }
            await fadeAudioGain(
                to: SeekTransitionPolicy.audioDuckFloor,
                durationMs: pausedForColdSeek
                    ? SeekTransitionPolicy.audioDuckOutLongMs
                    : SeekTransitionPolicy.audioDuckOutFastMs,
                revision: revision
            )
            guard seekRevision == revision, !Task.isCancelled else { return }

            if !seekTransitionState.bridgeVisible {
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
        if pausedForColdSeek {
            player.pause()
            status = .buffering
        }

        seekStartedAt = ContinuousClock.now
        let finished = await player.seek(to: time, toleranceBefore: tolerance, toleranceAfter: tolerance)
        guard seekRevision == revision else { return }

        pendingSeekPosition = nil
        let position = player.currentTime()
        if finished {
            currentTime = position.isNumeric ? position.seconds : target
        } else if position.isNumeric {
            currentTime = position.seconds
        }
        if let activeItem = player.currentItem {
            updateBufferedMetrics(from: activeItem, at: position.isNumeric ? position : time)
        }
        if status == .ended, duration <= 0 || currentTime < duration - 0.5 {
            status = .paused
        }

        // 不在暂停态轮询缓冲、不调用 playImmediately：交给 AVPlayer 原生
        // automaticallyWaitsToMinimizeStalling 在全速供流后于同一主时钟同步拉起音画。
        if wantsPlay {
            player.defaultRate = preferredRate
            if pausedForColdSeek || player.timeControlStatus == .paused {
                player.play()
            }
            if player.timeControlStatus == .playing {
                scheduleSeekTransitionCompletion(revision: revision)
            }
        } else {
            restoreTransitionImmediately()
            player.pause()
        }
        apply(timeControlStatus: player.timeControlStatus)
    }

    // MARK: - 影子预缓冲跳转

    /// 在后台静音 `AVPlayer` 上复用同一 `AVURLAsset` 创建影子 `AVPlayerItem`，定位到目标时间并等待
    /// 至少 `avPrebufferTargetDuration`（5s，临近片尾按剩余时长下调）连续缓冲与 `preroll` 帧预热就绪后返回。
    private func prebufferTargetItem(
        from activeItem: AVPlayerItem,
        source: PlaybackSource,
        target: TimeInterval,
        tolerance: CMTime,
        revision: UUID
    ) async -> AVPlayerItem? {
        let remaining = max(0, duration - target)
        let requiredAhead = min(
            SeekTransitionPolicy.avPrebufferTargetDuration,
            max(0.5, remaining - 0.5)
        )
        let minAcceptableAhead = min(
            SeekTransitionPolicy.avPrebufferFallbackMinDuration,
            requiredAhead
        )
        let deadline = ContinuousClock.now + .milliseconds(SeekTransitionPolicy.avPrebufferTimeoutMs)

        let item = AVPlayerItem(asset: activeItem.asset)
        item.allowedAudioSpatializationFormats = allowsMultichannelSpatialization ? .monoStereoAndMultichannel : .monoAndStereo
        // 略高于目标门槛，避免系统在刚好 4.x 秒时提前停止后台拉流。
        item.preferredForwardBufferDuration = max(source.forwardBufferDuration, requiredAhead + 3.0)
        item.canUseNetworkResourcesForLiveStreamingWhilePaused = true

        let staging = ensureStagingPlayer()
        stagingItem = item
        stagingPrerollRequested = false
        stagingPrerollCompleted = false
        installStagingObservers(player: staging, item: item, revision: revision)
        staging.replaceCurrentItem(with: item)

        // 阶段 A：等待影子条目就绪（复用已解析的 AVURLAsset，通常在数十毫秒内完成）。
        while item.status == .unknown {
            guard seekRevision == revision, !Task.isCancelled, wantsPlay, stagingItem === item else {
                cleanupStaging(ifItemMatches: item)
                return nil
            }
            let remainingWait = deadline - ContinuousClock.now
            guard remainingWait > .zero else {
                cleanupStaging(ifItemMatches: item)
                return nil
            }
            await waitForStagingSignal(timeout: remainingWait)
        }

        guard seekRevision == revision, !Task.isCancelled, wantsPlay, stagingItem === item else {
            cleanupStaging(ifItemMatches: item)
            return nil
        }
        guard item.status == .readyToPlay else {
            // 服务器拒绝并发连接或流异常时，本片源不再重复尝试影子预缓冲。
            stagingPrebufferDisabledForSource = true
            Log.player.info("AVPlayer 预缓冲回退：影子条目加载失败，本片源改用直接跳转")
            cleanupStaging(ifItemMatches: item)
            return nil
        }

        // 同步已选音轨与字幕轨选择，避免切换后音轨/字幕回退为默认轨。
        await applySavedTrackSelections(to: item)
        guard seekRevision == revision, !Task.isCancelled, wantsPlay, stagingItem === item, item.status == .readyToPlay else {
            cleanupStaging(ifItemMatches: item)
            return nil
        }

        // 阶段 B：影子条目定位到目标时间点。
        let seekTime = CMTime(seconds: target, preferredTimescale: 600)
        let seekFinished = await staging.seek(to: seekTime, toleranceBefore: tolerance, toleranceAfter: tolerance)
        guard seekFinished, seekRevision == revision, !Task.isCancelled, wantsPlay,
              stagingItem === item, item.status == .readyToPlay else {
            cleanupStaging(ifItemMatches: item)
            return nil
        }

        // 阶段 C：触发 preroll 预解码首批自然帧，并等待目标位置具备 ≥5s 连续可播缓冲。
        requestStagingPrerollIfPossible(staging: staging, item: item, revision: revision)
        while true {
            guard seekRevision == revision, !Task.isCancelled, wantsPlay, stagingItem === item else {
                cleanupStaging(ifItemMatches: item)
                return nil
            }
            if item.status == .failed {
                stagingPrebufferDisabledForSource = true
                cleanupStaging(ifItemMatches: item)
                return nil
            }
            requestStagingPrerollIfPossible(staging: staging, item: item, revision: revision)
            let metrics = stagingReadiness(of: item, fallbackTarget: target)
            let hasDecodedReadiness = stagingPrerollCompleted || metrics.likelyToKeepUp
            let reachedTarget = !metrics.bufferEmpty
                && (metrics.bufferFull || (metrics.ahead >= requiredAhead && hasDecodedReadiness))
            if reachedTarget {
                break
            }
            let remainingWait = deadline - ContinuousClock.now
            guard remainingWait > .zero else {
                // 超时前若已具备基础可播缓冲仍平滑切换，避免白白丢弃已下载数据重新拉流。
                let usableFallback = !metrics.bufferEmpty
                    && (metrics.bufferFull || metrics.ahead >= minAcceptableAhead || (metrics.likelyToKeepUp && stagingPrerollCompleted))
                if usableFallback {
                    break
                }
                cleanupStaging(ifItemMatches: item)
                return nil
            }
            await waitForStagingSignal(timeout: remainingWait)
        }

        guard seekRevision == revision, !Task.isCancelled, wantsPlay, stagingItem === item, item.status == .readyToPlay else {
            cleanupStaging(ifItemMatches: item)
            return nil
        }

        // 必须先从影子播放器摘除条目，再交给主播放器，避免 AVFoundation 抛多宿主异常。
        stagingObservations.removeAll()
        staging.cancelPendingPrerolls()
        staging.replaceCurrentItem(with: nil)
        stagingItem = nil
        stagingPrerollRequested = false
        stagingPrerollCompleted = false
        item.preferredForwardBufferDuration = source.forwardBufferDuration
        item.canUseNetworkResourcesForLiveStreamingWhilePaused = !source.isMetered
        return item
    }

    private func ensureStagingPlayer() -> AVPlayer {
        if let stagingPlayer { return stagingPlayer }
        let staging = AVPlayer()
        staging.isMuted = true
        staging.volume = 0
        staging.automaticallyWaitsToMinimizeStalling = true
        staging.appliesMediaSelectionCriteriaAutomatically = true
        #if os(iOS)
        staging.allowsExternalPlayback = false
        #endif
        stagingPlayer = staging
        return staging
    }

    private func installStagingObservers(player staging: AVPlayer, item: AVPlayerItem, revision: UUID) {
        stagingObservations.removeAll()
        let notify: @MainActor @Sendable () -> Void = { [weak self] in
            guard let self, self.seekRevision == revision else { return }
            self.stagingWaiter?.signal()
        }
        stagingObservations = [
            staging.observe(\.status, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            },
            item.observe(\.status, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            },
            item.observe(\.loadedTimeRanges, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            },
            item.observe(\.isPlaybackLikelyToKeepUp, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            },
            item.observe(\.isPlaybackBufferFull, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            },
            item.observe(\.isPlaybackBufferEmpty, options: [.new]) { _, _ in
                Task { @MainActor in notify() }
            }
        ]
    }

    private func requestStagingPrerollIfPossible(staging: AVPlayer, item: AVPlayerItem, revision: UUID) {
        guard !stagingPrerollRequested,
              stagingItem === item,
              staging.status == .readyToPlay,
              staging.rate == 0,
              item.status == .readyToPlay else { return }
        stagingPrerollRequested = true
        let targetRate = preferredRate
        staging.preroll(atRate: targetRate) { [weak self] finished in
            Task { @MainActor in
                guard let self, self.seekRevision == revision else { return }
                self.stagingPrerollCompleted = finished
                self.stagingWaiter?.signal()
            }
        }
    }

    private func stagingReadiness(
        of item: AVPlayerItem,
        fallbackTarget: TimeInterval
    ) -> (ahead: TimeInterval, likelyToKeepUp: Bool, bufferFull: Bool, bufferEmpty: Bool) {
        let current = item.currentTime()
        let pos = (current.isNumeric && current.seconds.isFinite) ? current.seconds : fallbackTarget
        let end = Self.bufferEnd(in: item, at: CMTime(seconds: pos, preferredTimescale: 600))
        let ahead = end.map { max(0, $0 - pos) } ?? 0
        return (ahead, item.isPlaybackLikelyToKeepUp, item.isPlaybackBufferFull, item.isPlaybackBufferEmpty)
    }

    private func applySavedTrackSelections(to item: AVPlayerItem) async {
        if let ordinal = selectedAudioOrdinal,
           let group = try? await item.asset.loadMediaSelectionGroup(for: .audible),
           group.options.count > 1,
           group.options.indices.contains(ordinal) {
            item.select(group.options[ordinal], in: group)
        }
        if let saved = selectedManifestSubtitle {
            if let group = try? await item.asset.loadMediaSelectionGroup(for: .legible) {
                if let ordinal = saved.ordinal {
                    let options = group.options
                    let byName = saved.name.flatMap { name in options.filter { $0.displayName == name } }
                    if let option = byName?.count == 1 ? byName?.first : (options.indices.contains(ordinal) ? options[ordinal] : nil) {
                        item.select(option, in: group)
                    }
                } else {
                    item.select(nil, in: group)
                }
            }
        } else {
            deselectAutomaticSubtitles(of: item)
        }
    }

    private func waitForStagingSignal(timeout: Duration) async {
        await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                let waiter = SignalWaiter(continuation: continuation)
                stagingWaiter = waiter
                let timeoutTask = Task { [weak waiter] in
                    try? await Task.sleep(for: timeout)
                    waiter?.signal()
                }
                waiter.onComplete = { timeoutTask.cancel() }
                if Task.isCancelled { waiter.signal() }
            }
        } onCancel: {
            Task { @MainActor [weak self] in
                self?.stagingWaiter?.signal()
            }
        }
        stagingWaiter = nil
    }

    private func waitForPlaying(timeoutMs: Int, revision: UUID) async {
        await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                let waiter = SignalWaiter(continuation: continuation)
                playableWaiter = waiter
                let timeoutTask = Task { [weak waiter] in
                    try? await Task.sleep(for: .milliseconds(timeoutMs))
                    waiter?.signal()
                }
                waiter.onComplete = { timeoutTask.cancel() }
                if player.timeControlStatus == .playing || seekRevision != revision || !wantsPlay || Task.isCancelled {
                    waiter.signal()
                }
            }
        } onCancel: {
            Task { @MainActor [weak self] in
                self?.playableWaiter?.signal()
            }
        }
        playableWaiter = nil
    }

    private func cleanupStaging(ifItemMatches item: AVPlayerItem? = nil) {
        if let item, stagingItem !== item { return }
        stagingObservations.removeAll()
        stagingPlayer?.cancelPendingPrerolls()
        stagingPlayer?.replaceCurrentItem(with: nil)
        stagingItem?.cancelPendingSeeks()
        stagingItem = nil
        stagingPrerollRequested = false
        stagingPrerollCompleted = false
    }

    private func cancelStagingPrebuffer() {
        prebufferHintTask?.cancel()
        prebufferHintTask = nil
        if seekTransitionState.prebufferingTarget != nil {
            seekTransitionState.prebufferingTarget = nil
        }
        isPrebufferingSeek = false
        cleanupStaging()
        stagingWaiter?.signal()
        stagingWaiter = nil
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

    private func cancelTransitionTimers() {
        prebufferHintTask?.cancel()
        prebufferHintTask = nil
        bridgeDelayTask?.cancel()
        bridgeDelayTask = nil
        bridgeCleanupTask?.cancel()
        bridgeCleanupTask = nil
        settleTask?.cancel()
        settleTask = nil
        audioFadeTask?.cancel()
        audioFadeTask = nil
    }

    private func fadeAudioGain(to targetFactor: Float, durationMs: Int, revision: UUID) async {
        audioFadeTask?.cancel()
        audioFadeTask = nil
        let clampedTarget = min(max(targetFactor, 0), 1)
        let startFactor = min(max(currentAudioGainFactor, 0), 1)
        let delta = abs(clampedTarget - startFactor)
        if isMuted || delta < 0.005 {
            currentAudioGainFactor = clampedTarget
            transitionAudioAttenuated = clampedTarget < 0.995
            if !isMuted { player.volume = clampedTarget }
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
            player.volume = factor
            if step < steps {
                try? await Task.sleep(for: .milliseconds(stepMs))
                guard !Task.isCancelled, seekRevision == revision else { return }
            }
        }
        currentAudioGainFactor = clampedTarget
        transitionAudioAttenuated = clampedTarget < 0.995
        player.volume = clampedTarget
    }

    private func scheduleSeekTransitionCompletion(revision: UUID? = nil) {
        guard settleTask == nil,
              isSeekTransitionActive || seekTransitionState.bridgeVisible || transitionAudioAttenuated || bridgeDelayTask != nil else { return }
        let targetRevision = revision ?? seekRevision
        bridgeDelayTask?.cancel()
        bridgeDelayTask = nil

        let waitedEnough = seekStartedAt.map { (ContinuousClock.now - $0) >= .milliseconds(SeekTransitionPolicy.settleMinWaitMs) } ?? false
        seekStartedAt = nil
        let bridgeWasShown = seekTransitionState.bridgeVisible
        let needsSettle = bridgeWasShown || waitedEnough

        settleTask = Task { [weak self] in
            if needsSettle {
                try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.postReadySettleMs))
            }
            guard !Task.isCancelled, let self, self.seekRevision == targetRevision else { return }
            self.settleTask = nil
            if bridgeWasShown {
                self.seekTransitionState = SeekTransitionState(
                    bridgeVisible: false,
                    previewFrame: self.seekTransitionState.previewFrame,
                    prebufferingTarget: nil
                )
            }
            self.isSeekTransitionActive = false

            let swellDurationMs = bridgeWasShown
                ? SeekTransitionPolicy.audioSwellInLongMs
                : SeekTransitionPolicy.audioSwellInFastMs
            self.audioFadeTask?.cancel()
            self.audioFadeTask = Task { [weak self] in
                guard let self else { return }
                await self.fadeAudioGain(to: 1, durationMs: swellDurationMs, revision: targetRevision)
            }

            if bridgeWasShown, self.seekTransitionState.previewFrame != nil {
                self.bridgeCleanupTask?.cancel()
                self.bridgeCleanupTask = Task { [weak self] in
                    try? await Task.sleep(for: .milliseconds(SeekTransitionPolicy.bridgeFadeOutCleanupMs))
                    guard !Task.isCancelled, let self, self.seekRevision == targetRevision,
                          !self.seekTransitionState.bridgeVisible else { return }
                    self.seekTransitionState.previewFrame = nil
                }
            }
        }
    }

    private func restoreTransitionImmediately() {
        cancelTransitionTimers()
        seekStartedAt = nil
        seekTransitionState = SeekTransitionState()
        isSeekTransitionActive = false
        currentAudioGainFactor = 1
        if transitionAudioAttenuated || player.volume != 1 {
            transitionAudioAttenuated = false
            player.volume = 1
        }
    }

    private func cancelSeek() {
        seekRevision = UUID()
        pendingSeekPosition = nil
        cancelStagingPrebuffer()
        playableWaiter?.signal()
        playableWaiter = nil
        restoreTransitionImmediately()
        player.currentItem?.cancelPendingSeeks()
    }

    private func updateBufferedMetrics(from item: AVPlayerItem, at time: CMTime) {
        let ranges = Self.mergedBufferedRanges(in: item)
        if bufferedRanges != ranges { bufferedRanges = ranges }
        if let end = Self.bufferEnd(in: ranges, at: time.seconds), end.isFinite {
            if abs(bufferedTime - end) >= 0.1 { bufferedTime = end }
        } else if time.isNumeric, time.seconds.isFinite {
            if abs(bufferedTime - time.seconds) >= 0.1 { bufferedTime = time.seconds }
        }
    }

    private static func mergedBufferedRanges(in item: AVPlayerItem) -> [ClosedRange<TimeInterval>] {
        let raw = item.loadedTimeRanges
            .map(\.timeRangeValue)
            .compactMap { range -> ClosedRange<TimeInterval>? in
                let start = range.start.seconds
                let end = range.end.seconds
                guard start.isFinite, end.isFinite, end > start + 0.05 else { return nil }
                return max(0, start)...end
            }
            .sorted { $0.lowerBound < $1.lowerBound }
        guard !raw.isEmpty else { return [] }
        var merged: [ClosedRange<TimeInterval>] = []
        merged.reserveCapacity(raw.count)
        for range in raw {
            if let last = merged.last, range.lowerBound <= last.upperBound + 0.5 {
                merged[merged.count - 1] = last.lowerBound...max(last.upperBound, range.upperBound)
            } else {
                merged.append(range)
            }
        }
        return merged
    }

    private static func bufferEnd(in ranges: [ClosedRange<TimeInterval>], at current: TimeInterval) -> TimeInterval? {
        guard current.isFinite else { return nil }
        let gapTolerance: TimeInterval = 0.5
        for range in ranges {
            if range.lowerBound <= current + gapTolerance && range.upperBound >= current {
                return range.upperBound
            }
            if range.lowerBound > current + gapTolerance {
                break
            }
        }
        return nil
    }

    private static func bufferEnd(in item: AVPlayerItem, at time: CMTime) -> TimeInterval? {
        bufferEnd(in: mergedBufferedRanges(in: item), at: time.seconds)
    }

    public func currentFrameRate() -> Double? {
        guard let track = player.currentItem?.tracks.first(where: { $0.assetTrack?.mediaType == .video }) else { return nil }
        let rate = Double(track.currentVideoFrameRate)
        return rate > 0 ? rate : nil
    }

    public func setRate(_ rate: Float) {
        preferredRate = rate
        self.rate = rate
        if player.timeControlStatus != .paused {
            player.rate = rate
        }
    }

    public func setMuted(_ muted: Bool) {
        isMuted = muted
        player.isMuted = muted
    }

    public func selectAudioTrack(ordinal: Int) async -> Bool {
        guard let item = player.currentItem,
              let group = try? await item.asset.loadMediaSelectionGroup(for: .audible),
              group.options.count > 1,
              group.options.indices.contains(ordinal) else { return false }
        guard let current = player.currentItem, current.asset === item.asset else { return false }
        current.select(group.options[ordinal], in: group)
        selectedAudioOrdinal = ordinal
        return true
    }

    /// 字幕由应用绘制：码流自带的字幕轨（服务器 HLS 字幕组、MP4 内的文本轨）不让系统按辅助功能偏好自动选中，否则画面上会出现两份字幕。
    private func deselectAutomaticSubtitles(of item: AVPlayerItem) {
        Task {
            guard let group = try? await item.asset.loadMediaSelectionGroup(for: .legible),
                  item.currentMediaSelection.selectedMediaOption(in: group) != nil else { return }
            item.select(nil, in: group)
        }
    }

    public func selectManifestSubtitle(ordinal: Int?, name: String?) async -> Bool {
        guard let item = player.currentItem,
              let group = try? await item.asset.loadMediaSelectionGroup(for: .legible) else { return ordinal == nil }
        guard let current = player.currentItem, current.asset === item.asset else { return false }
        guard let ordinal else {
            current.select(nil, in: group)
            selectedManifestSubtitle = (nil, nil)
            return true
        }
        let options = group.options
        let byName = name.flatMap { name in options.filter { $0.displayName == name } }
        let option = byName?.count == 1 ? byName?.first : (options.indices.contains(ordinal) ? options[ordinal] : nil)
        guard let option else { return false }
        current.select(option, in: group)
        selectedManifestSubtitle = (ordinal, name)
        return true
    }

    public func captureFrame() async -> CGImage? {
        guard let item = player.currentItem, item.status == .readyToPlay else { return nil }
        let player = player
        // 暂停时没有新帧送达输出：原地精确 seek 一次让内核重新解码当前帧。
        return await VideoFrameGrabber.grab(from: item) { [weak self] in
            guard let self, self.pendingSeekPosition == nil, player.currentItem === item else { return }
            await player.seek(to: player.currentTime(), toleranceBefore: .zero, toleranceAfter: .zero)
        }
    }

    /// 视频播放需要 `.playback` 类别：静音开关下仍出声、后台继续播放、画中画可用。
    private func activateAudioSession() {
        #if os(iOS)
        let session = AVAudioSession.sharedInstance()
        do {
            if forMusic {
                try session.setCategory(.playback, mode: .default, policy: .longFormAudio)
            } else {
                try session.setCategory(.playback, mode: .moviePlayback, policy: .longFormVideo)
            }
            try session.setActive(true)
        } catch {
            Log.player.error("音频会话配置失败：\(error.localizedDescription, privacy: .public)")
        }
        #endif
    }

    public func stop() {
        cancelSeek()
        stagingPlayer = nil
        wantsPlay = false
        activeSource = nil
        selectedAudioOrdinal = nil
        selectedManifestSubtitle = nil
        stagingPrebufferDisabledForSource = false
        playingTicks = 0
        player.pause()
        removePlayerObservers()
        itemObservations.removeAll()
        if let endObserver { NotificationCenter.default.removeObserver(endObserver) }
        endObserver = nil
        player.replaceCurrentItem(with: nil)
        bufferedRanges = []
        mediaInfo = nil
        status = .idle
    }

    // MARK: - 观察

    private func removePlayerObservers() {
        if let timeObserver { player.removeTimeObserver(timeObserver) }
        timeObserver = nil
        playerObservations.removeAll()
    }

    private func observePlayer() {
        let player = self.player
        // 0.25 秒刷新足够驱动进度条；更高频率只会增加主线程负担。
        timeObserver = player.addPeriodicTimeObserver(
            forInterval: CMTime(value: 1, timescale: 4),
            queue: .main
        ) { [weak self, weak player] time in
            MainActor.assumeIsolated {
                guard let self, let player, self.player === player,
                      let item = player.currentItem, item.status == .readyToPlay,
                      self.pendingSeekPosition == nil || self.isPrebufferingSeek else { return }
                let seconds = time.seconds
                guard seconds.isFinite else { return }
                if self.currentTime != seconds { self.currentTime = seconds }
                // 拖动或 HLS 切换后可能存在不连续的缓冲，同时上报完整缓冲区间与连续终点。
                self.updateBufferedMetrics(from: item, at: time)
                self.throughputTick += 1
                if self.throughputTick % 4 == 0,
                   let observed = item.accessLog()?.events.last?.observedBitrate,
                   observed > 0, self.networkThroughput != observed {
                    self.networkThroughput = observed
                }
                if self.status == .playing && self.pendingSeekPosition == nil && player.timeControlStatus == .playing {
                    self.playingTicks += 1
                }
                if self.throughputTick % 8 == 0 { self.checkVideoDecoding() }
                if self.throughputTick % 20 == 0 {
                    Log.player.info("AVPlayer 供流：time=\(self.currentTime)s ahead=\(max(0, self.bufferedTime - self.currentTime))s inputMbps=\((self.networkThroughput ?? 0) / 1_000_000) status=\(String(describing: self.status), privacy: .public)")
                }
            }
        }
        playerObservations.append(player.observe(\.timeControlStatus, options: [.new]) { [weak self] player, _ in
            Task { @MainActor in
                guard let self, self.player === player, player.currentItem != nil else { return }
                self.apply(timeControlStatus: player.timeControlStatus)
            }
        })
    }

    private func observeItem(_ item: AVPlayerItem, preserveMetadata: Bool = false) {
        if !preserveMetadata || item.presentationSize != .zero {
            videoSize = item.presentationSize
        }
        itemObservations = [item.observe(\.presentationSize, options: [.new]) { [weak self] item, _ in
            let size = item.presentationSize
            Task { @MainActor in
                guard let self, self.player.currentItem === item, self.videoSize != size else { return }
                self.videoSize = size
            }
        }, item.observe(\.loadedTimeRanges, options: [.new]) { [weak self] item, _ in
            Task { @MainActor in
                guard let self, self.player.currentItem === item,
                      item.status == .readyToPlay else { return }
                let time = self.player.currentTime()
                guard time.isNumeric else { return }
                self.updateBufferedMetrics(from: item, at: time)
            }
        }, item.observe(\.status, options: [.new]) { [weak self] item, _ in
            let status = item.status
            let message = item.error?.localizedDescription
            let seconds = item.duration.seconds
            Task { @MainActor in
                guard let self, self.player.currentItem === item else { return }
                switch status {
                case .readyToPlay:
                    self.duration = seconds.isFinite ? seconds : 0
                    self.logTracks(of: item)
                    self.readMediaInfo(of: item)
                    self.deselectAutomaticSubtitles(of: item)
                case .failed:
                    self.cancelSeek()
                    let detail = self.forMusic ? "无法播放音频" : message ?? "无法播放"
                    self.status = .failed(detail)
                    Log.player.error("AVPlayerItem 失败：\(detail, privacy: .public)")
                default:
                    break
                }
            }
        }]
        if forMusic {
            itemObservations.append(item.observe(\.duration, options: [.new]) { [weak self] item, _ in
                let seconds = item.duration.seconds
                guard seconds.isFinite, seconds > 0 else { return }
                Task { @MainActor in
                    guard let self, self.player.currentItem === item else { return }
                    self.duration = seconds
                }
            })
        }
        if let endObserver { NotificationCenter.default.removeObserver(endObserver) }
        endObserver = NotificationCenter.default.addObserver(
            forName: AVPlayerItem.didPlayToEndTimeNotification,
            object: item,
            queue: .main
        ) { [weak self, weak item] _ in
            MainActor.assumeIsolated {
                guard let self, let item, self.player.currentItem === item else { return }
                if let target = self.pendingSeekPosition, target < self.duration - 0.5 { return }
                self.status = .ended
            }
        }
    }

    /// 连续真实播放满 5 秒后仍没有画面尺寸且存在视频轨，即判定系统解码器没有输出画面（只检查一次结果，直到下次加载）。
    private func checkVideoDecoding() {
        guard videoDecodeIssue == nil, status == .playing, playingTicks >= 20,
              let item = player.currentItem, item.presentationSize == .zero,
              let video = item.tracks.first(where: { $0.assetTrack?.mediaType == .video }) else { return }
        videoDecodeIssue = "AVPlayer 内核无法解码该视频画面：可能超过本机硬件解码上限（如 8K）或编码标签不受支持"
        // 补充编码与尺寸，便于判断原因（异步读取轨道格式）。
        Task { [weak self] in
            guard let format = try? await video.assetTrack?.load(.formatDescriptions).first else { return }
            let dimensions = format.dimensions
            let fourCC = String(decoding: [24, 16, 8, 0].map { UInt8((format.mediaSubType.rawValue >> $0) & 0xFF) }, as: UTF8.self)
            let detail = "\(fourCC) \(dimensions.width)×\(dimensions.height)"
            Log.player.error("视频无画面：\(detail, privacy: .public)")
            guard let self, self.player.currentItem === item, self.videoDecodeIssue != nil else { return }
            self.videoDecodeIssue = "AVPlayer 内核无法解码该视频画面（\(detail)）：可能超过本机硬件解码上限（如 8K）或编码标签不受支持"
        }
    }

    /// 起播诊断：画面尺寸与轨道类型。presentationSize 为 0 说明视频轨没有被解码（只有声音）。
    private func logTracks(of item: AVPlayerItem) {
        let size = item.presentationSize
        let tracks = item.tracks.map { "\($0.assetTrack?.mediaType.rawValue ?? "?")(\($0.isEnabled ? "on" : "off"))" }
        Log.player.info("readyToPlay size=\(Int(size.width))x\(Int(size.height)) tracks=\(tracks.joined(separator: ","), privacy: .public)")
    }

    private func readMediaInfo(of item: AVPlayerItem) {
        Task { [weak self] in
            var info = PlaybackMediaInfo()
            for track in item.tracks {
                guard self?.player.currentItem === item else { return }
                guard let assetTrack = track.assetTrack,
                      assetTrack.mediaType == .video || assetTrack.mediaType == .audio,
                      let format = try? await assetTrack.load(.formatDescriptions).first else { continue }
                if assetTrack.mediaType == .video {
                    let bitrate = try? await assetTrack.load(.estimatedDataRate)
                    info.video = PlaybackMediaInfo.codecName(format)
                    let fps = try? await assetTrack.load(.nominalFrameRate)
                    info.videoParameters = [
                        fps.flatMap { $0 > 0 ? String(format: "%.3f fps", $0) : nil },
                        bitrate.flatMap { $0 > 0 ? String(format: "%.1f Mbps", $0 / 1_000_000) : nil }
                    ].compactMap { $0 }.joined(separator: " · ")
                    info.dynamicRange = PlaybackMediaInfo.dynamicRange(format)
                } else if assetTrack.mediaType == .audio {
                    let audio = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee
                    info.audio = [
                        PlaybackMediaInfo.codecName(format),
                        audio.map { "\(Int($0.mSampleRate)) Hz · \($0.mChannelsPerFrame) 声道" }
                    ].compactMap { $0 }.joined(separator: " · ")
                }
            }
            guard let self, self.player.currentItem === item else { return }
            self.mediaInfo = info
            Log.player.info("实际码流：\(info.video ?? "-", privacy: .public) \(info.dynamicRange ?? "-", privacy: .public) 音频 \(info.audio ?? "-", privacy: .public)")
        }
    }

    private func apply(timeControlStatus: AVPlayer.TimeControlStatus) {
        if case .failed = status { return }
        if timeControlStatus == .playing {
            playableWaiter?.signal()
        }
        if pendingSeekPosition != nil && !isPrebufferingSeek {
            status = wantsPlay ? .buffering : .paused
            return
        }
        let previous = status
        switch timeControlStatus {
        case .playing:
            status = .playing
            scheduleSeekTransitionCompletion()
        case .waitingToPlayAtSpecifiedRate: status = .buffering
        case .paused:
            if pendingSeekPosition == nil { restoreTransitionImmediately() }
            if status != .ended && status != .loading {
                status = .paused
            }
        @unknown default: break
        }
        if status != previous {
            Log.player.info("AVPlayer 状态：\(String(describing: previous), privacy: .public) -> \(String(describing: self.status), privacy: .public) time=\(self.currentTime)s reason=\(self.player.reasonForWaitingToPlay?.rawValue ?? "-", privacy: .public)")
        }
    }
}

