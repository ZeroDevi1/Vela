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
    /// 本条目起播位置，用于判断「已播放数秒」。
    @ObservationIgnored private var loadedAt: TimeInterval = 0

    public private(set) var player = AVPlayer()
    /// 渲染宿主注入：允许在安全条件下（非画中画 / 非 VR / 无字幕小窗源）无缝替换底层 AVPlayer。
    @ObservationIgnored var canSwapPresentationPlayer: (@MainActor () -> Bool)?
    @ObservationIgnored var onReplacePresentationPlayer: (@MainActor (AVPlayer) -> Void)?
    @ObservationIgnored private var seekRevision = UUID()
    @ObservationIgnored private var prebufferPlayer: AVPlayer?
    @ObservationIgnored private var wantsPlay = false
    @ObservationIgnored private var isDirectNetworkMedia = false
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
        loadedAt = source.startTime
        wantsPlay = true
        activeSource = source
        let scheme = source.url.scheme?.lowercased() ?? ""
        isDirectNetworkMedia = !forMusic && ["http", "https"].contains(scheme) && source.url.pathExtension.lowercased() != "m3u8"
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
        discardPrebufferPlayer()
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
        discardPrebufferPlayer()
        pendingSeekPosition = target

        let tolerance: CMTime = preciseSeeking ? .zero : CMTime(value: 1, timescale: 2)
        let targetBufferEnd = Self.bufferEnd(in: item, at: time)
        let targetAlreadyBuffered = targetBufferEnd.map { $0 - target >= 1.0 } ?? false
        let remainingAfterTarget = duration > 0 ? max(0, duration - target) : 2.0

        // 路径 A：直放网络视频正在流畅播放、目标位置尚未缓存且渲染层允许切换时，
        // 保持当前视频与声音继续正常播放，后台新建预缓冲项完成 seek + preroll 后原子切换，彻底消除卡顿与音画分离。
        if isDirectNetworkMedia, wantsPlay, !targetAlreadyBuffered, remainingAfterTarget > 0.5,
           player.timeControlStatus == .playing, !player.isExternalPlaybackActive,
           canSwapPresentationPlayer?() == true {
            isPrebufferingSeek = true
            let promoted = await prebufferAndPromote(from: item, to: time, target: target, tolerance: tolerance, revision: revision)
            guard seekRevision == revision else { return }
            isPrebufferingSeek = false
            if promoted {
                pendingSeekPosition = nil
                return
            }
        }

        // 路径 B：原地跳转。先同步暂停音视频，防止 AVPlayer 在 seek 期间画面冻结但音频尾音继续播放。
        let shouldResume = wantsPlay
        if player.timeControlStatus != .paused {
            player.pause()
            if shouldResume { status = .buffering }
        }
        let finished = await player.seek(to: time, toleranceBefore: tolerance, toleranceAfter: tolerance)
        guard seekRevision == revision else { return }
        guard finished else {
            pendingSeekPosition = nil
            if shouldResume {
                player.defaultRate = preferredRate
                player.play()
            }
            apply(timeControlStatus: player.timeControlStatus)
            return
        }

        // 恢复播放前等待目标位置有基本连续缓冲并完成 preroll，确保音画首帧在同一瞬间同步出现。
        if shouldResume, !forMusic, !player.isExternalPlaybackActive, item.status == .readyToPlay {
            let needed = min(1.5, remainingAfterTarget)
            let bufferDeadline = ContinuousClock.now + .milliseconds(3000)
            while seekRevision == revision, wantsPlay, !Task.isCancelled, ContinuousClock.now < bufferDeadline {
                let pos = player.currentTime()
                let ahead = (Self.bufferEnd(in: item, at: pos) ?? pos.seconds) - pos.seconds
                updateBufferedMetrics(from: item, at: pos)
                if item.isPlaybackLikelyToKeepUp || (!item.isPlaybackBufferEmpty && ahead >= needed) {
                    break
                }
                try? await Task.sleep(for: .milliseconds(60))
            }
            guard seekRevision == revision else { return }
            if wantsPlay, player.status == .readyToPlay {
                _ = await prerollPlayer(player, atRate: preferredRate, timeout: .milliseconds(800))
            }
        }

        guard seekRevision == revision else { return }
        pendingSeekPosition = nil

        let position = player.currentTime()
        currentTime = position.isNumeric ? position.seconds : target
        updateBufferedMetrics(from: item, at: position)
        if status == .ended, duration <= 0 || currentTime < duration - 0.5 {
            status = .paused
        }
        if wantsPlay {
            player.defaultRate = preferredRate
            player.play()
        } else {
            player.pause()
        }
        apply(timeControlStatus: player.timeControlStatus)
    }

    private func prebufferAndPromote(
        from currentItem: AVPlayerItem, to time: CMTime, target: TimeInterval, tolerance: CMTime, revision: UUID
    ) async -> Bool {
        let candidateItem = AVPlayerItem(asset: currentItem.asset)
        candidateItem.allowedAudioSpatializationFormats = currentItem.allowedAudioSpatializationFormats
        candidateItem.preferredForwardBufferDuration = currentItem.preferredForwardBufferDuration
        candidateItem.canUseNetworkResourcesForLiveStreamingWhilePaused = currentItem.canUseNetworkResourcesForLiveStreamingWhilePaused

        let candidatePlayer = AVPlayer(playerItem: candidateItem)
        candidatePlayer.automaticallyWaitsToMinimizeStalling = true
        candidatePlayer.appliesMediaSelectionCriteriaAutomatically = true
        candidatePlayer.isMuted = true
        candidatePlayer.volume = player.volume
        candidatePlayer.defaultRate = preferredRate
        #if os(iOS)
        candidatePlayer.allowsExternalPlayback = player.allowsExternalPlayback
        #endif
        prebufferPlayer = candidatePlayer

        let deadline = ContinuousClock.now + .milliseconds(4000)
        while seekRevision == revision, wantsPlay, !Task.isCancelled, ContinuousClock.now < deadline {
            guard canSwapPresentationPlayer?() == true, !player.isExternalPlaybackActive else {
                discardPrebufferPlayer()
                return false
            }
            if candidateItem.status == .readyToPlay { break }
            if candidateItem.status == .failed {
                discardPrebufferPlayer()
                return false
            }
            try? await Task.sleep(for: .milliseconds(40))
        }
        guard seekRevision == revision, wantsPlay, !Task.isCancelled, candidateItem.status == .readyToPlay else {
            discardPrebufferPlayer()
            return false
        }

        // 复制当前音轨 / 字幕轨选择，避免切换后音轨复位。
        if let audibleGroup = try? await currentItem.asset.loadMediaSelectionGroup(for: .audible),
           let selectedAudio = currentItem.currentMediaSelection.selectedMediaOption(in: audibleGroup) {
            candidateItem.select(selectedAudio, in: audibleGroup)
        }
        if let legibleGroup = try? await currentItem.asset.loadMediaSelectionGroup(for: .legible) {
            let selectedSub = currentItem.currentMediaSelection.selectedMediaOption(in: legibleGroup)
            candidateItem.select(selectedSub, in: legibleGroup)
        }
        guard seekRevision == revision, wantsPlay, !Task.isCancelled else {
            discardPrebufferPlayer()
            return false
        }

        let seekOK = await candidatePlayer.seek(to: time, toleranceBefore: tolerance, toleranceAfter: tolerance)
        guard seekOK, seekRevision == revision, wantsPlay, !Task.isCancelled else {
            discardPrebufferPlayer()
            return false
        }

        let remaining = duration > 0 ? max(0, duration - target) : 2.0
        let requiredBuffer = min(max(1.5, Double(max(1, preferredRate)) * 1.5), remaining)
        while seekRevision == revision, wantsPlay, !Task.isCancelled, ContinuousClock.now < deadline {
            guard canSwapPresentationPlayer?() == true, !player.isExternalPlaybackActive else {
                discardPrebufferPlayer()
                return false
            }
            let pos = candidatePlayer.currentTime()
            let ahead = (Self.bufferEnd(in: candidateItem, at: pos) ?? pos.seconds) - pos.seconds
            if candidateItem.isPlaybackLikelyToKeepUp || (!candidateItem.isPlaybackBufferEmpty && ahead >= requiredBuffer) {
                break
            }
            try? await Task.sleep(for: .milliseconds(60))
        }
        guard seekRevision == revision, wantsPlay, !Task.isCancelled,
              canSwapPresentationPlayer?() == true, !player.isExternalPlaybackActive else {
            discardPrebufferPlayer()
            return false
        }

        let prerollReady = await prerollPlayer(candidatePlayer, atRate: preferredRate, timeout: .milliseconds(900))
        guard prerollReady, seekRevision == revision, wantsPlay, !Task.isCancelled,
              canSwapPresentationPlayer?() == true, !player.isExternalPlaybackActive else {
            discardPrebufferPlayer()
            return false
        }

        // 原子无缝替换呈现层播放器：新播放器已完成缓冲与 preroll，旧播放器立即释放。
        let previousPlayer = player
        prebufferPlayer = nil
        removePlayerObservers()
        itemObservations.removeAll()
        if let endObserver { NotificationCenter.default.removeObserver(endObserver) }
        endObserver = nil

        candidatePlayer.isMuted = isMuted
        candidatePlayer.volume = previousPlayer.volume
        self.player = candidatePlayer
        observePlayer()
        observeItem(candidateItem)
        onReplacePresentationPlayer?(candidatePlayer)

        let pos = candidatePlayer.currentTime()
        currentTime = pos.isNumeric ? pos.seconds : target
        updateBufferedMetrics(from: candidateItem, at: pos)
        candidatePlayer.defaultRate = preferredRate
        candidatePlayer.playImmediately(atRate: preferredRate)
        apply(timeControlStatus: candidatePlayer.timeControlStatus)

        previousPlayer.pause()
        previousPlayer.replaceCurrentItem(with: nil)
        return true
    }

    @MainActor
    private final class PrerollGate {
        var result: Bool?
    }

    private func prerollPlayer(_ targetPlayer: AVPlayer, atRate rate: Float, timeout: Duration) async -> Bool {
        guard targetPlayer.status == .readyToPlay, targetPlayer.timeControlStatus == .paused else { return false }
        let gate = PrerollGate()
        targetPlayer.preroll(atRate: rate) { [weak gate] ready in
            Task { @MainActor in
                gate?.result = ready
            }
        }
        let deadline = ContinuousClock.now + timeout
        while gate.result == nil, !Task.isCancelled, ContinuousClock.now < deadline {
            try? await Task.sleep(for: .milliseconds(25))
        }
        if let ready = gate.result {
            return ready
        }
        targetPlayer.cancelPendingPrerolls()
        return false
    }

    private func discardPrebufferPlayer() {
        guard let prebufferPlayer else { return }
        self.prebufferPlayer = nil
        prebufferPlayer.cancelPendingPrerolls()
        prebufferPlayer.currentItem?.cancelPendingSeeks()
        prebufferPlayer.pause()
        prebufferPlayer.replaceCurrentItem(with: nil)
    }

    private func cancelSeek() {
        seekRevision = UUID()
        pendingSeekPosition = nil
        isPrebufferingSeek = false
        discardPrebufferPlayer()
        player.cancelPendingPrerolls()
        player.currentItem?.cancelPendingSeeks()
    }

    private func updateBufferedMetrics(from item: AVPlayerItem, at time: CMTime) {
        let ranges = Self.mergedBufferedRanges(in: item)
        if bufferedRanges != ranges { bufferedRanges = ranges }
        if let end = Self.bufferEnd(in: item, at: time), end.isFinite {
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

    private static func bufferEnd(in item: AVPlayerItem, at time: CMTime) -> TimeInterval? {
        let current = time.seconds
        guard current.isFinite else { return nil }
        // 按起点排序并合并相邻/微小间隙（≤ 0.5 秒，常见于 HLS 分片或关键帧边界）的缓冲段，
        // 反映当前位置之后真正可供连续播放的缓冲终点。
        let ranges = item.loadedTimeRanges
            .map(\.timeRangeValue)
            .compactMap { range -> (start: TimeInterval, end: TimeInterval)? in
                let start = range.start.seconds
                let end = range.end.seconds
                guard start.isFinite, end.isFinite, end > start else { return nil }
                return (start, end)
            }
            .sorted { $0.start < $1.start }

        let gapTolerance: TimeInterval = 0.5
        var horizon: TimeInterval?
        for range in ranges {
            if let currentHorizon = horizon {
                if range.start <= currentHorizon + gapTolerance {
                    horizon = max(currentHorizon, range.end)
                } else {
                    break
                }
            } else if range.start <= current + gapTolerance && range.end >= current {
                horizon = range.end
            }
        }
        return horizon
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
        cancelSeek()
        wantsPlay = false
        activeSource = nil
        isDirectNetworkMedia = false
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

    /// 播放 5 秒后仍没有画面尺寸且存在视频轨，即判定系统解码器没有输出画面（只检查一次结果，直到下次加载）。
    private func checkVideoDecoding() {
        guard videoDecodeIssue == nil, status == .playing, currentTime - loadedAt > 5,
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
        if pendingSeekPosition != nil && !isPrebufferingSeek {
            status = wantsPlay ? .buffering : .paused
            return
        }
        let previous = status
        switch timeControlStatus {
        case .playing: status = .playing
        case .waitingToPlayAtSpecifiedRate: status = .buffering
        case .paused:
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

