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
    public let isPrebufferingSeek = false
    public private(set) var seekTransitionState = SeekTransitionState()
    public private(set) var isSeekTransitionActive = false
    @ObservationIgnored public var seekBridgeFrameProvider: (@MainActor (TimeInterval) -> CGImage?)?
    public private(set) var rate: Float = 1
    public private(set) var isMuted = false
    public private(set) var networkThroughput: Double?
    public private(set) var bufferingProgress: Int?
    @ObservationIgnored public var preciseSeeking = false
    /// 多声道音频交给系统空间音频处理；false 时只允许单声道 / 立体声空间化（下次加载生效）。
    @ObservationIgnored public var allowsMultichannelSpatialization = true
    /// 访问日志读取有开销：每 8 次进度回调（约 2 秒）读一次。
    @ObservationIgnored private var throughputTick = 0
    /// 节流 `loadedTimeRanges` KVO 高频突发回调（最快每 0.25 秒合并计算一次），降低主线程分配与排序压力。
    @ObservationIgnored private var lastBufferMetricsUpdateAt: CFTimeInterval = 0
    public private(set) var videoSize: CGSize = .zero
    public private(set) var mediaInfo: PlaybackMediaInfo?
    /// 有视频轨、已播放数秒却始终没有画面（只有声音）：系统解码器打不开该视频，常见于超过本机硬解上限的分辨率
    /// （如 8192 宽的 8K VR）或 MP4 中 `hev1` 标签的 HEVC。界面据此提示并提供改用 KSPlayer / 服务器缩放转码。
    public private(set) var videoDecodeIssue: String?
    /// 本次加载或跳转后持续处于 `.playing` 的 4 Hz 采样次数，满 20 次（约 5 秒）仍无画面才判定解码失败。
    @ObservationIgnored private var playingTicks = 0

    public let player = AVPlayer()
    @ObservationIgnored private var loadGeneration = UUID()
    @ObservationIgnored private var resourceLoader: AVMediaResourceLoader?
    @ObservationIgnored private var directFallbackAttempted = false
    @ObservationIgnored private var weakNetworkPolicy = WeakNetworkBufferPolicy()
    @ObservationIgnored private var isRebufferHolding = false
    @ObservationIgnored private var rebufferTargetDuration: TimeInterval = 0
    @ObservationIgnored private var rebufferStartedAt: CFTimeInterval = 0
    @ObservationIgnored private var rebufferLastAhead: TimeInterval = 0
    @ObservationIgnored private var rebufferLastProgressAt: CFTimeInterval = 0
    @ObservationIgnored private var rebufferMonitorTask: Task<Void, Never>?
    @ObservationIgnored private var baseAllowsPausedNetworking = false
    @ObservationIgnored private var seekRevision = UUID()
    @ObservationIgnored private var audioFadeTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeDelayTask: Task<Void, Never>?
    @ObservationIgnored private var bridgeCleanupTask: Task<Void, Never>?
    @ObservationIgnored private var settleTask: Task<Void, Never>?
    @ObservationIgnored private var currentAudioGainFactor: Float = 1
    @ObservationIgnored private var transitionAudioAttenuated = false
    @ObservationIgnored private var seekStartedAt: ContinuousClock.Instant?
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
        guard !isRebufferHolding,
              player.timeControlStatus == .waitingToPlayAtSpecifiedRate, pendingSeekPosition == nil,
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
        cancelRebufferHold()
        teardownResourceLoader()
        let generation = UUID()
        loadGeneration = generation
        directFallbackAttempted = false
        status = .loading
        duration = 0
        bufferedTime = 0
        bufferedRanges = []
        networkThroughput = nil
        bufferingProgress = nil
        throughputTick = 0
        mediaInfo = nil
        videoDecodeIssue = nil
        playingTicks = 0
        wantsPlay = true
        activeSource = source
        // 时间回调要等开始播放才更新；起播即失败时换内核 / 重试要从这里取位置，不能沿用上一条目的时间或 0。
        currentTime = source.startTime
        activateAudioSession()

        if !source.url.isFileURL {
            let isHeavy = (source.bitrate ?? 0) >= 40_000_000 || source.vrLayout != nil
            weakNetworkPolicy.reset(
                baseRebufferDuration: isHeavy ? 4 : 3,
                maxBufferDuration: max(source.forwardBufferDuration, 20),
                bitrate: source.bitrate,
                packetBufferByteLimit: 0,
                isVR: source.vrLayout != nil
            )
        }

        let asset: AVURLAsset
        if let preparedAsset {
            asset = preparedAsset
        } else if !forMusic, AVMediaResourceLoader.supports(source),
                  let loader = AVMediaResourceLoader(source: source, onFallbackToDirectURL: { [weak self] in
                      Task { @MainActor [weak self] in
                          self?.fallbackToDirectAssetIfNeeded(generation: generation)
                      }
                  }) {
            resourceLoader = loader
            asset = loader.makeAsset(mimeType: source.mimeType)
            Log.player.info("AVPlayer 启用 4 路并发磁盘缓存代理：diskMB=\(source.diskCacheByteLimit / 1_048_576) prefetch=\(source.allowsBackgroundPrefetch) forwardBuffer=\(source.forwardBufferDuration)s")
        } else {
            asset = makeDirectAsset(for: source)
        }

        installItem(for: asset, source: source, startTime: source.startTime)
        play()
    }

    private func makeDirectAsset(for source: PlaybackSource) -> AVURLAsset {
        var options: [String: Any] = [:]
        if !source.httpHeaders.isEmpty {
            options["AVURLAssetHTTPHeaderFieldsKey"] = source.httpHeaders
        }
        if let mimeType = source.mimeType {
            options[AVURLAssetOverrideMIMETypeKey] = mimeType
        }
        return AVURLAsset(url: source.url, options: options)
    }

    private func installItem(for asset: AVURLAsset, source: PlaybackSource, startTime: TimeInterval) {
        let item = AVPlayerItem(asset: asset)
        item.allowedAudioSpatializationFormats = allowsMultichannelSpatialization ? .monoStereoAndMultichannel : .monoAndStereo
        // 预缓冲时长（秒）；低内存/低电量/高热时自动收紧上限，避免 AVPlayer 在低端机缓存膨胀引发卡顿或 OOM。
        let profile = DevicePerformanceProfile.current
        if source.forwardBufferDuration > 0, profile.isPowerOrThermalConstrained {
            item.preferredForwardBufferDuration = min(source.forwardBufferDuration, 45)
        } else {
            item.preferredForwardBufferDuration = source.forwardBufferDuration
        }
        baseAllowsPausedNetworking = !source.isMetered && !profile.isPowerOrThermalConstrained
        item.canUseNetworkResourcesForLiveStreamingWhilePaused = baseAllowsPausedNetworking
        observeItem(item)
        player.replaceCurrentItem(with: item)
        if startTime > 0 {
            // 普通续播允许小幅靠近关键帧，减少起播时的额外解码；精准定位仍从记录的位置继续。
            let tolerance = preciseSeeking ? CMTime.zero : CMTime(value: 1, timescale: 2)
            player.seek(to: CMTime(seconds: startTime, preferredTimescale: 600), toleranceBefore: tolerance, toleranceAfter: tolerance)
        }
    }

    /// 远端不支持 206 字节区间或代理首包探测失败时，无缝回退系统直连，不向用户暴露错误。
    private func fallbackToDirectAssetIfNeeded(generation: UUID) {
        guard loadGeneration == generation, !directFallbackAttempted, let source = activeSource else { return }
        directFallbackAttempted = true
        cancelSeek()
        teardownResourceLoader()
        cancelRebufferHold()
        status = .loading
        let resumeAt = currentTime > 0 ? currentTime : source.startTime
        Log.player.info("AVPlayer 缓存代理回退直连：resumeAt=\(resumeAt)s")
        let asset = makeDirectAsset(for: source)
        installItem(for: asset, source: source, startTime: resumeAt)
        if wantsPlay {
            play()
        }
    }

    private func teardownResourceLoader() {
        resourceLoader?.invalidate()
        resourceLoader = nil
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
        if isRebufferHolding {
            status = .buffering
            evaluateRebufferHold()
            return
        }
        player.defaultRate = preferredRate
        player.play()
    }

    public func pause() {
        wantsPlay = false
        cancelRebufferHold()
        restoreTransitionImmediately()
        player.pause()
        if pendingSeekPosition != nil {
            status = .paused
        }
    }

    public func seek(to seconds: TimeInterval) async {
        guard seconds.isFinite, !Task.isCancelled, let item = player.currentItem else { return }
        cancelRebufferHold()
        let target = duration > 0 ? min(max(0, seconds), duration) : max(0, seconds)
        let time = CMTime(seconds: target, preferredTimescale: 600)
        guard time.isNumeric else { return }
        let revision = UUID()
        seekRevision = revision
        playingTicks = 0
        pendingSeekPosition = target
        // 立刻取消在途旧跳转与过渡计时器，连续快进 / 点击进度条时平滑抢占到最新目标。
        cancelTransitionTimers()
        item.cancelPendingSeeks()

        let tolerance: CMTime = preciseSeeking ? .zero : CMTime(value: 1, timescale: 2)
        let isLocalFile = activeSource?.url.isFileURL == true
        let targetBufferEnd = Self.bufferEnd(in: item, at: time)
        let targetAlreadyBuffered = isLocalFile || (targetBufferEnd.map { $0 - target >= 0.5 } ?? false)
        let alreadyBridged = seekTransitionState.bridgeVisible
        let alreadyTransitioning = isSeekTransitionActive || alreadyBridged
        let jumpDistance = abs(target - currentTime)
        let playingOrTransitioning = wantsPlay && (player.timeControlStatus != .paused || alreadyTransitioning)
        let shouldUseNaturalTransition = !forMusic
            && playingOrTransitioning
            && duration > 0
            && (!targetAlreadyBuffered || jumpDistance >= SeekTransitionPolicy.audioSoftenMinJump || alreadyTransitioning)

        if !shouldUseNaturalTransition, alreadyTransitioning || transitionAudioAttenuated {
            restoreTransitionImmediately()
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
            guard seekRevision == revision else { return }
            if Task.isCancelled {
                pendingSeekPosition = nil
                restoreTransitionImmediately()
                return
            }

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
        updateBufferedMetrics(from: item, at: position.isNumeric ? position : time, force: true)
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

    private func cancelTransitionTimers() {
        bridgeDelayTask?.cancel()
        bridgeDelayTask = nil
        bridgeCleanupTask?.cancel()
        bridgeCleanupTask = nil
        settleTask?.cancel()
        settleTask = nil
        audioFadeTask?.cancel()
        audioFadeTask = nil
    }

    /// 调用方若需打断正在进行的回升任务，应在调用前取消 `audioFadeTask`，避免回升任务在内部自取消。
    private func fadeAudioGain(to targetFactor: Float, durationMs: Int, revision: UUID) async {
        guard !Task.isCancelled, seekRevision == revision else { return }
        let clampedTarget = min(max(targetFactor, 0), 1)
        let startFactor = min(max(currentAudioGainFactor, 0), 1)
        let delta = abs(clampedTarget - startFactor)
        if isMuted || delta < 0.005 {
            currentAudioGainFactor = clampedTarget
            transitionAudioAttenuated = clampedTarget < 0.995
            player.volume = clampedTarget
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
        guard settleTask == nil, audioFadeTask == nil,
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
                guard !Task.isCancelled, self.seekRevision == targetRevision else { return }
                self.audioFadeTask = nil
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
        restoreTransitionImmediately()
        player.currentItem?.cancelPendingSeeks()
    }

    private func updateBufferedMetrics(from item: AVPlayerItem, at time: CMTime, force: Bool = false) {
        let now = CACurrentMediaTime()
        if !force, now - lastBufferMetricsUpdateAt < 0.25 { return }
        lastBufferMetricsUpdateAt = now
        let ranges = Self.mergedBufferedRanges(in: item)
        if !Self.rangesApproximatelyEqual(bufferedRanges, ranges) { bufferedRanges = ranges }
        if let end = Self.bufferEnd(in: ranges, at: time.seconds), end.isFinite {
            if abs(bufferedTime - end) >= 0.1 { bufferedTime = end }
        } else if time.isNumeric, time.seconds.isFinite {
            if abs(bufferedTime - time.seconds) >= 0.1 { bufferedTime = time.seconds }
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
            return true
        }
        let options = group.options
        let byName = name.flatMap { name in options.filter { $0.displayName == name } }
        let option = byName?.count == 1 ? byName?.first : (options.indices.contains(ordinal) ? options[ordinal] : nil)
        guard let option else { return false }
        current.select(option, in: group)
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
        loadGeneration = UUID()
        cancelSeek()
        cancelRebufferHold()
        teardownResourceLoader()
        wantsPlay = false
        activeSource = nil
        playingTicks = 0
        bufferingProgress = nil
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
                if abs(self.currentTime - seconds) >= 0.05 { self.currentTime = seconds }
                // 与 loadedTimeRanges KVO 共用 0.25s 节流，避免两路重复转换并排序 loadedTimeRanges。
                self.updateBufferedMetrics(from: item, at: time)
                self.throughputTick += 1
                if self.throughputTick % 4 == 0 {
                    if let proxyThroughput = self.resourceLoader?.measuredThroughputBps, proxyThroughput > 0 {
                        if let prev = self.networkThroughput {
                            if abs(prev - proxyThroughput) >= max(prev * 0.05, 100_000) { self.networkThroughput = proxyThroughput }
                        } else {
                            self.networkThroughput = proxyThroughput
                        }
                    } else if self.throughputTick % 8 == 0,
                              let observed = item.accessLog()?.events.last?.observedBitrate,
                              observed > 0 {
                        if let prev = self.networkThroughput {
                            if abs(prev - observed) >= max(prev * 0.05, 100_000) { self.networkThroughput = observed }
                        } else {
                            self.networkThroughput = observed
                        }
                    }
                }
                if self.status == .playing && self.pendingSeekPosition == nil && player.timeControlStatus == .playing {
                    self.playingTicks += 1
                }
                if self.throughputTick % 8 == 0 { self.checkVideoDecoding() }
                if self.throughputTick % 20 == 0 {
                    let ahead = max(0, self.bufferedTime - self.currentTime)
                    if self.status == .playing, !self.isRebufferHolding, self.activeSource?.url.isFileURL == false,
                       let relaxed = self.weakNetworkPolicy.recordSmoothPlayback(at: ProcessInfo.processInfo.systemUptime, ahead: ahead) {
                        Log.player.info("AVPlayer 弱网恢复流畅：蓄水恢复门槛回落至 \(relaxed)s")
                    }
                    let diskAheadMB = Double(self.resourceLoader?.contiguousCachedAheadBytes ?? 0) / 1_048_576
                    Log.player.info("AVPlayer 供流：time=\(self.currentTime)s ahead=\(ahead)s diskAheadMB=\(diskAheadMB) inputMbps=\((self.networkThroughput ?? 0) / 1_000_000) status=\(String(describing: self.status), privacy: .public)")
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

    private func observeItem(_ item: AVPlayerItem) {
        videoSize = item.presentationSize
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
                if self.isRebufferHolding {
                    self.evaluateRebufferHold()
                }
            }
        }, item.observe(\.status, options: [.new]) { [weak self] item, _ in
            let status = item.status
            let itemError = item.error
            let message = itemError?.localizedDescription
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
                    // 代理探测不支持 Range 触发的回退错误不展示给用户，静默改走系统直连。
                    if self.resourceLoader != nil, !self.directFallbackAttempted,
                       self.isCacheFallbackError(itemError) {
                        self.fallbackToDirectAssetIfNeeded(generation: self.loadGeneration)
                        return
                    }
                    self.cancelSeek()
                    self.cancelRebufferHold()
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
                self.restoreTransitionImmediately()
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

    private func isCacheFallbackError(_ error: Error?) -> Bool {
        guard let error else { return false }
        if error is AVMediaCacheError { return true }
        let nsError = error as NSError
        return nsError.userInfo[NSUnderlyingErrorKey] is AVMediaCacheError
    }

    // MARK: - 弱网防锯齿蓄水闸门

    /// 播放中途缓冲耗尽时主动暂停并蓄足动态目标余量，避免系统在仅够 1–2 秒时急于复播引发反复 loading。
    private func enterRebufferHold(targetSeconds: TimeInterval) {
        guard !isRebufferHolding, wantsPlay, let item = player.currentItem, item.status == .readyToPlay else { return }
        let pos = player.currentTime().seconds.isFinite ? player.currentTime().seconds : currentTime
        updateBufferedMetrics(from: item, at: player.currentTime())
        var effectiveTarget = max(2.0, targetSeconds)
        if duration > 0 {
            effectiveTarget = min(effectiveTarget, max(1.5, duration - pos - 1.5))
        }
        if item.preferredForwardBufferDuration > 0 {
            effectiveTarget = min(effectiveTarget, max(2.0, item.preferredForwardBufferDuration * 0.85))
        }
        let ahead = max(0, bufferedTime - pos)
        guard ahead < effectiveTarget, !item.isPlaybackBufferFull else { return }

        isRebufferHolding = true
        rebufferTargetDuration = effectiveTarget
        let now = ProcessInfo.processInfo.systemUptime
        rebufferStartedAt = now
        rebufferLastAhead = ahead
        rebufferLastProgressAt = now
        bufferingProgress = Int(min(99, max(1, (ahead / max(0.5, effectiveTarget)) * 100)))
        status = .buffering

        // 蓄水期间强制允许暂停态继续网络拉流，确保转封装/直播 HLS 也能持续填充缓冲不死锁。
        item.canUseNetworkResourcesForLiveStreamingWhilePaused = true
        player.pause()

        Log.player.info("AVPlayer 弱网自适应蓄水：近期卡顿 \(self.weakNetworkPolicy.recentStallCount) 次，蓄水目标 \(effectiveTarget)s（当前 ahead=\(ahead)s）")

        rebufferMonitorTask?.cancel()
        rebufferMonitorTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(250))
                guard !Task.isCancelled, let self, self.isRebufferHolding else { return }
                self.evaluateRebufferHold()
            }
        }
    }

    private func evaluateRebufferHold() {
        guard isRebufferHolding, wantsPlay, let item = player.currentItem else {
            cancelRebufferHold()
            return
        }
        let time = player.currentTime()
        updateBufferedMetrics(from: item, at: time)
        if let proxyThroughput = resourceLoader?.measuredThroughputBps, proxyThroughput > 0,
           networkThroughput != proxyThroughput {
            networkThroughput = proxyThroughput
        }

        let pos = time.seconds.isFinite ? time.seconds : currentTime
        let ahead = max(0, bufferedTime - pos)
        let now = ProcessInfo.processInfo.systemUptime
        if ahead > rebufferLastAhead + 0.15 {
            rebufferLastAhead = ahead
            rebufferLastProgressAt = now
        }
        let pct = Int(min(99, max(1, (ahead / max(0.5, rebufferTargetDuration)) * 100)))
        if bufferingProgress != pct { bufferingProgress = pct }

        let reachedTarget = ahead >= rebufferTargetDuration
        let reachedEOF = duration > 0 && bufferedTime >= duration - 1.0
        let bufferFull = item.isPlaybackBufferFull
        // 系统内部缓冲触顶 4 秒无增长但已有基础余量，或最长兜底 20 秒已到，立即复播防止死等。
        let stalledAtCap = (now - rebufferLastProgressAt) >= 4.0 && ahead >= 1.5
        let timedOut = (now - rebufferStartedAt) >= 20.0 && ahead >= 1.0

        if reachedTarget || reachedEOF || bufferFull || stalledAtCap || timedOut {
            Log.player.info("AVPlayer 蓄水完成复播：ahead=\(ahead)s target=\(self.rebufferTargetDuration)s full=\(bufferFull) cap=\(stalledAtCap)")
            cancelRebufferHold()
            player.defaultRate = preferredRate
            player.play()
        }
    }

    private func cancelRebufferHold() {
        rebufferMonitorTask?.cancel()
        rebufferMonitorTask = nil
        guard isRebufferHolding else {
            if bufferingProgress != nil { bufferingProgress = nil }
            return
        }
        isRebufferHolding = false
        bufferingProgress = nil
        player.currentItem?.canUseNetworkResourcesForLiveStreamingWhilePaused = baseAllowsPausedNetworking
    }

    private func apply(timeControlStatus: AVPlayer.TimeControlStatus) {
        if case .failed = status { return }
        if pendingSeekPosition != nil && !isPrebufferingSeek {
            status = wantsPlay ? .buffering : .paused
            return
        }
        if isRebufferHolding {
            status = wantsPlay ? .buffering : .paused
            return
        }
        let previous = status
        switch timeControlStatus {
        case .playing:
            status = .playing
            bufferingProgress = nil
            scheduleSeekTransitionCompletion()
        case .waitingToPlayAtSpecifiedRate:
            status = .buffering
            // 非起播、非手动跳转时从正常播放跌入等待缓冲：触发弱网自适应蓄水，打破播几秒卡几秒循环。
            if previous == .playing, wantsPlay,
               activeSource?.url.isFileURL == false,
               !player.isExternalPlaybackActive,
               player.reasonForWaitingToPlay == .toMinimizeStalls,
               !isSeekTransitionActive,
               duration <= 0 || currentTime < duration - 4 {
                let target = weakNetworkPolicy.recordMidPlaybackStall(
                    at: ProcessInfo.processInfo.systemUptime,
                    throughput: networkThroughput
                )
                enterRebufferHold(targetSeconds: target)
            }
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

