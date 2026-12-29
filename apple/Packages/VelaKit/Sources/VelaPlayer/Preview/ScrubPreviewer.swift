import AVFoundation
import CryptoKit
import Foundation
import ImageIO
@preconcurrency import KSPlayer
import Observation
import UniformTypeIdentifiers
import VelaCore

public struct ScrubPreviewFrameSample: Sendable {
    public let image: CGImage
    /// 图像在媒体时间轴上的实际位置，单位为秒。
    public let time: TimeInterval

    public init(image: CGImage, time: TimeInterval) {
        self.image = image
        self.time = time
    }
}

@MainActor
@Observable
public final class ScrubPreviewer {
    public enum Source: Equatable, Sendable {
        case file(URL, headers: [String: String] = [:])
        case stream(URL)
        case keyframe(URL, headers: [String: String])
    }

    public typealias FrameProvider = @MainActor (TimeInterval) async -> ScrubPreviewFrameSample?

    public var image: CGImage? { displayedFrame?.image }
    public var imageTime: TimeInterval? { displayedFrame?.time }
    public private(set) var isEnabled = false
    public private(set) var isLoading = false
    private var displayedFrame: ScrubPreviewFrameSample?

    /// 全屏模式手指停住时补一张高分辨率帧。
    @ObservationIgnored public var refinesAtRest = false
    /// 主播放带宽不足时暂停后台扫片。
    @ObservationIgnored public var shouldYield: (@MainActor () -> Bool)?
    /// 主播放器当前已缓存的时间区间（用于网络直放时零流量预热已缓存片段的缩略图）。
    @ObservationIgnored public var bufferedRangesProvider: (@MainActor () -> [ClosedRange<TimeInterval>])?
    @ObservationIgnored var bufferedFrame: FrameProvider?
    @ObservationIgnored public var makeKeyframeGrabber: (@MainActor (URL, [String: String]) -> KSKeyframePreviewGrabber)?
    @ObservationIgnored private var serverFrame: FrameProvider?
    @ObservationIgnored private var serverPreload: (@MainActor (TimeInterval) async -> Bool)?
    @ObservationIgnored private var source: Source?
    @ObservationIgnored private var sourceCacheKey: String?
    @ObservationIgnored private var priorityNodes: [TimeInterval] = []
    @ObservationIgnored private var sourceProvider: (@MainActor () async -> Source?)?
    @ObservationIgnored private var providerTask: Task<Source?, Never>?
    @ObservationIgnored private var allowsSweep = false
    @ObservationIgnored private var asset: AVURLAsset?
    @ObservationIgnored private var generator: AVAssetImageGenerator?
    @ObservationIgnored private var gridGenerator: AVAssetImageGenerator?
    @ObservationIgnored private var refineGenerator: AVAssetImageGenerator?
    @ObservationIgnored private var keyframeGrabber: KSKeyframePreviewGrabber?
    @ObservationIgnored private var streamPlayer: AVPlayer?
    @ObservationIgnored private var streamOutput: AVPlayerItemVideoOutput?
    @ObservationIgnored private var target: TimeInterval?
    @ObservationIgnored private var requested: TimeInterval?
    @ObservationIgnored private var workerStartedAt: ContinuousClock.Instant?
    @ObservationIgnored private var workerTask: Task<Void, Never>?
    @ObservationIgnored private var refinement: Task<Void, Never>?
    @ObservationIgnored private var warmupTask: Task<Void, Never>?
    @ObservationIgnored private var warmupStarted = false
    @ObservationIgnored private var sweepTask: Task<Void, Never>?
    @ObservationIgnored private var sweepQueue: [TimeInterval] = []
    @ObservationIgnored private var sweepStarted = false
    @ObservationIgnored private var sweepFailures = 0
    @ObservationIgnored private var hasServerIndex = false
    @ObservationIgnored private var networkSweepAttempts: [Int: Int] = [:]
    @ObservationIgnored private var duration: TimeInterval = 0
    @ObservationIgnored private var cache = ScrubFrameCache<ScrubPreviewFrameSample>(
        costLimit: DevicePerformanceProfile.current.isLowMemoryDevice
            ? 24 * 1024 * 1024
            : (ProcessInfo.processInfo.physicalMemory >= 6 * 1_073_741_824 ? 96 * 1024 * 1024 : 64 * 1024 * 1024)
    )

    private static let maxPixelWidth: CGFloat = 480
    private static let fileTolerance: TimeInterval = 2
    private static let streamTolerance: TimeInterval = 3
    private static let retargetDistance: TimeInterval = 0.5
    private static let exactMatchDistance: TimeInterval = 2.5
    private static let maxFrameDistance: TimeInterval = 15

    private var placeholderDistance: TimeInterval {
        duration > 0 ? min(120, max(15, duration / 24)) : 15
    }

    public init() {}

    public func configure(
        _ source: Source?,
        allowsSweep: Bool = true,
        cacheKey: String? = nil,
        serverFrame: FrameProvider? = nil,
        serverPreload: (@MainActor (TimeInterval) async -> Bool)? = nil
    ) {
        reset()
        self.source = source
        self.sourceCacheKey = Self.resolvedCacheKey(explicit: cacheKey, source: source)
        self.allowsSweep = allowsSweep
        self.serverFrame = serverFrame
        self.serverPreload = serverPreload
        isEnabled = source != nil || serverFrame != nil || bufferedFrame != nil
    }

    /// 需要转码时在首次实际抽帧前解析预览流。
    public func configure(
        allowsSweep: Bool = true,
        cacheKey: String? = nil,
        serverFrame: FrameProvider? = nil,
        serverPreload: (@MainActor (TimeInterval) async -> Bool)? = nil,
        provider: @escaping @MainActor () async -> Source?
    ) {
        configure(nil, allowsSweep: allowsSweep, cacheKey: cacheKey, serverFrame: serverFrame, serverPreload: serverPreload)
        sourceProvider = provider
        isEnabled = true
    }

    /// 起播后预热服务器缩略图索引，或对本地/STRM 片源提前启动后台节点预生成。
    public func warmup(duration: TimeInterval, currentTime: TimeInterval = 0, priorityNodes: [TimeInterval] = []) {
        guard isEnabled, !warmupStarted, duration.isFinite, duration > 0 else { return }
        warmupStarted = true
        self.duration = duration
        self.priorityNodes = priorityNodes.filter { $0.isFinite && $0 >= 0 && $0 <= duration }
        warmupTask = Task { [weak self] in
            guard let self else { return }
            let hasServerIndex = await self.serverPreload?(currentTime) ?? false
            guard !Task.isCancelled else { return }
            self.hasServerIndex = hasServerIndex
            if hasServerIndex { self.stopSweep() }
            guard !hasServerIndex, self.target == nil else { return }
            // 低端机 / 低电量 / 高热状态下跳过后台扫片预解码，避免抢占主播放的 VideoToolbox 与内存（拖动时仍即时按需解码）。
            guard !DevicePerformanceProfile.current.isConstrained else { return }
            if self.allowsSweep, self.supportsLocalSweep {
                self.startSweep()
            } else if self.supportsCachedNetworkSweep {
                self.startCachedNetworkSweep()
            }
        }
    }

    public func request(time: TimeInterval, duration: TimeInterval) {
        guard isEnabled, time.isFinite else { return }
        let time = max(0, time)
        if duration.isFinite, duration > 0 { self.duration = duration }
        // 120 Hz 拖动去重：同一微距内若已有目标或正在解码，避免每帧重复查表与重建精修 Task。
        if let previousTarget = target, abs(time - previousTarget) < 0.15,
           displayedFrame != nil || workerTask != nil {
            return
        }
        target = time

        if let cached = cache.exact(time, maxDistance: Self.exactMatchDistance)
            ?? cache.nearest(time, maxDistance: placeholderDistance) {
            publish(cached)
        }
        stopSweep()
        if workerTask != nil, let started = workerStartedAt, let requested {
            let elapsed = ContinuousClock.now - started
            let shouldPreempt: Bool = switch source {
            case .stream:
                elapsed > .milliseconds(250) && abs(time - requested) > 12
            case .keyframe(let url, _) where !url.isFileURL:
                elapsed > .milliseconds(120) && abs(time - requested) > 6
            case .file(let url, _) where !url.isFileURL:
                elapsed > .milliseconds(150) && abs(time - requested) > 8
            default:
                false
            }
            if shouldPreempt {
                cancelWorker()
            }
        }
        ensureWorkerRunning()
        scheduleRefinement(at: time)
    }

    public func clear() {
        target = nil
        displayedFrame = nil
        isLoading = false
        cancelWorker()
        cancelRefinement()
        guard warmupStarted, !hasServerIndex, !DevicePerformanceProfile.current.isConstrained else { return }
        if allowsSweep, supportsLocalSweep {
            startSweep()
        } else if supportsCachedNetworkSweep {
            startCachedNetworkSweep()
        }
    }

    /// 读取目标位置邻近的已缓存关键帧（纯内存查找，不触发新的抽帧 I/O），供自适应跳转桥接层柔焦溶入。
    public func cachedFrame(near time: TimeInterval, maxDistance: TimeInterval = SeekTransitionPolicy.bridgeFrameMaxDelta) -> CGImage? {
        guard time.isFinite else { return nil }
        let clamped = max(0, time)
        if let sample = cache.exact(clamped, maxDistance: maxDistance)
            ?? cache.nearest(clamped, maxDistance: maxDistance) {
            return sample.image
        }
        if let displayed = displayedFrame, abs(displayed.time - clamped) <= maxDistance {
            return displayed.image
        }
        return nil
    }

    public func reset() {
        stopSweep()
        sweepQueue.removeAll()
        warmupTask?.cancel()
        warmupTask = nil
        // clear() 也用于拖动结束，重置片源时不能让它重新启动旧地址的扫帧。
        warmupStarted = false
        hasServerIndex = false
        networkSweepAttempts.removeAll()
        clear()
        providerTask?.cancel()
        providerTask = nil
        source = nil
        sourceCacheKey = nil
        priorityNodes.removeAll()
        sourceProvider = nil
        serverFrame = nil
        serverPreload = nil
        isEnabled = false
        generator = nil
        gridGenerator = nil
        refineGenerator = nil
        asset = nil
        keyframeGrabber?.close()
        keyframeGrabber = nil
        if let streamOutput {
            streamPlayer?.currentItem?.remove(streamOutput)
        }
        streamOutput = nil
        streamPlayer?.pause()
        streamPlayer?.replaceCurrentItem(with: nil)
        streamPlayer = nil
        cache.removeAll()
        sweepStarted = false
        sweepFailures = 0
        duration = 0
    }

    private var supportsLocalSweep: Bool {
        switch source {
        // 仅允许本地文件后台全片扫帧；远端 HTTP(S) 直链严禁另起 AVURLAsset 扫帧，防止与 AVPlayer 争抢带宽。
        case .file(let url, _): url.isFileURL
        case .keyframe(let url, _): url.isFileURL
        case .stream, nil: false
        }
    }

    /// 远程 KSPlayer 直放片源：不发任何额外网络请求，只从主播放已落盘的磁盘缓存中预抽关键帧。
    private var supportsCachedNetworkSweep: Bool {
        guard case .keyframe(let url, _) = source, !url.isFileURL else { return false }
        return bufferedRangesProvider != nil
    }

    private func ensureWorkerRunning() {
        guard workerTask == nil, target != nil else { return }
        workerTask = Task { [weak self] in
            defer {
                // 被抢占的旧任务不能清掉新拖动请求的句柄。
                if !Task.isCancelled {
                    self?.workerTask = nil
                    self?.requested = nil
                    self?.workerStartedAt = nil
                    self?.isLoading = false
                }
            }
            while !Task.isCancelled, let self, let currentTarget = self.target {
                if let cached = self.cache.exact(currentTarget, maxDistance: Self.exactMatchDistance) {
                    self.isLoading = false
                    self.publish(cached)
                    if let latest = self.target, abs(latest - currentTarget) >= Self.retargetDistance {
                        continue
                    }
                    break
                }

                self.isLoading = true
                self.requested = currentTarget
                self.workerStartedAt = .now
                let frame = await self.decode(at: currentTarget)
                guard !Task.isCancelled else { break }

                if let frame, self.isUsable(frame, at: currentTarget) {
                    let stored = self.cache.insert(frame, time: currentTarget, frameTime: frame.time, cost: frame.image.cost, grid: false)
                    self.publish(stored)
                }
                self.isLoading = false

                if let latest = self.target, abs(latest - currentTarget) >= Self.retargetDistance {
                    continue
                }
                break
            }
        }
    }

    private func cancelWorker() {
        guard workerTask != nil else { return }
        workerTask?.cancel()
        workerTask = nil
        requested = nil
        workerStartedAt = nil
        isLoading = false
        generator?.cancelAllCGImageGeneration()
        keyframeGrabber?.cancelPending()
        streamPlayer?.currentItem?.cancelPendingSeeks()
    }

    private func scheduleRefinement(at time: TimeInterval) {
        cancelRefinement()
        guard refinesAtRest else { return }
        switch source {
        case .file(let url, let headers):
            refinement = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(250))
                guard let self, !Task.isCancelled else { return }
                await workerTask?.value
                guard !Task.isCancelled else { return }
                let asset = self.asset ?? Self.makeAsset(url: url, headers: headers)
                self.asset = asset
                let generator = refineGenerator ?? Self.makeGenerator(asset: asset, width: 1280, tolerance: 0.5)
                refineGenerator = generator
                guard let frame = await Self.generate(generator, at: time), !Task.isCancelled else { return }
                publish(frame)
            }
        case .keyframe(let url, let headers) where url.isFileURL:
            refinement = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(250))
                guard let self, !Task.isCancelled else { return }
                await workerTask?.value
                guard !Task.isCancelled else { return }
                let grabber = self.grabber(for: url, headers: headers)
                guard let result = await grabber.frame(at: time, width: 1280), !Task.isCancelled else { return }
                publish(ScrubPreviewFrameSample(image: result.image, time: result.time))
            }
        default:
            return
        }
    }

    private func cancelRefinement() {
        refinement?.cancel()
        refinement = nil
        refineGenerator?.cancelAllCGImageGeneration()
    }

    private func startSweep() {
        guard allowsSweep, duration > 0, supportsLocalSweep, sweepTask == nil else { return }
        if !sweepStarted {
            sweepStarted = true
            sweepQueue = ScrubSweep.positions(duration: duration)
        }
        guard !sweepQueue.isEmpty else { return }
        sweepTask = Task(priority: .utility) { [weak self] in
            while !Task.isCancelled, let self, let time = sweepQueue.first, let source = self.source {
                if shouldYield?() == true {
                    try? await Task.sleep(for: .milliseconds(500))
                    continue
                }
                if !cache.hasExact(time) {
                    let frame: ScrubPreviewFrameSample?
                    switch source {
                    case .file(let url, let headers):
                        let asset = self.asset ?? Self.makeAsset(url: url, headers: headers)
                        self.asset = asset
                        let generator = gridGenerator ?? Self.makeGenerator(asset: asset, width: 360, tolerance: Self.fileTolerance)
                        gridGenerator = generator
                        frame = await Self.generate(generator, at: time)
                    case .keyframe(let url, let headers) where url.isFileURL:
                        let grabber = self.grabber(for: url, headers: headers)
                        frame = await grabber.frame(at: time, width: 360).map {
                            ScrubPreviewFrameSample(image: $0.image, time: $0.time)
                        }
                    default:
                        frame = nil
                    }
                    guard !Task.isCancelled else { return }
                    if let frame, isUsable(frame, at: time) {
                        cache.insert(frame, time: time, frameTime: frame.time, cost: frame.image.cost, grid: true)
                        sweepFailures = 0
                    } else {
                        sweepFailures += 1
                        if sweepFailures >= 4 { sweepQueue.removeAll(); break }
                    }
                }
                sweepQueue.removeFirst()
                try? await Task.sleep(for: .milliseconds(25))
            }
            if !Task.isCancelled { self?.sweepTask = nil }
        }
    }

    private func startCachedNetworkSweep() {
        guard duration > 0, supportsCachedNetworkSweep, sweepTask == nil,
              case .keyframe(let url, let headers) = source else { return }
        // 只扫主播放已缓存的区间。每个采样点至多重试一次，淘汰后不再后台反复解码。
        let step = max(10.0, duration / 120.0)
        let count = Int((duration / step).rounded(.up))
        sweepTask = Task(priority: .utility) { [weak self] in
            while !Task.isCancelled, let self, self.target == nil {
                if self.shouldYield?() == true {
                    try? await Task.sleep(for: .seconds(2))
                    continue
                }
                let ranges = self.bufferedRangesProvider?() ?? []
                var finished = true
                for index in 0..<count {
                    let attempts = self.networkSweepAttempts[index] ?? 0
                    guard attempts < 2 else { continue }
                    let time = Double(index) * step
                    if self.cache.hasExact(time) {
                        self.networkSweepAttempts[index] = 2
                        continue
                    }
                    guard ranges.contains(where: { $0.contains(time) && $0.upperBound >= time + 1 }) else {
                        finished = false
                        continue
                    }
                    guard !Task.isCancelled, self.target == nil else { return }
                    if self.shouldYield?() == true {
                        finished = false
                        break
                    }
                    let grabber = self.grabber(for: url, headers: headers)
                    let frame = await grabber.frameFromCacheOnly(at: time, width: 360).map {
                        ScrubPreviewFrameSample(image: $0.image, time: $0.time)
                    }
                    guard !Task.isCancelled, self.target == nil else { return }
                    if let frame, self.isUsable(frame, at: time) {
                        self.cache.insert(frame, time: time, frameTime: frame.time, cost: frame.image.cost, grid: true)
                        if let diskKey = self.sourceCacheKey {
                            Task.detached(priority: .utility) {
                                await ScrubThumbnailDiskCache.shared.store(image: frame.image, sourceKey: diskKey, time: frame.time)
                            }
                        }
                        self.networkSweepAttempts[index] = 2
                    } else {
                        self.networkSweepAttempts[index] = attempts + 1
                        finished = false
                    }
                    try? await Task.sleep(for: .milliseconds(150))
                }
                // 优先缓存完已落盘区间后，若主播放带宽充裕，补充预热章节节点（最多 16 个），方便 STRM 章节跳转秒出图。
                if !self.priorityNodes.isEmpty, self.shouldYield?() != true, self.target == nil {
                    let nodes = Array(self.priorityNodes.prefix(16))
                    for nodeTime in nodes {
                        guard !Task.isCancelled, self.target == nil else { return }
                        if self.shouldYield?() == true { break }
                        if self.cache.hasExact(nodeTime) { continue }
                        if let diskKey = self.sourceCacheKey,
                           let diskFrame = await ScrubThumbnailDiskCache.shared.load(sourceKey: diskKey, near: nodeTime, tolerance: Self.exactMatchDistance) {
                            guard !Task.isCancelled else { return }
                            self.cache.insert(diskFrame, time: nodeTime, frameTime: diskFrame.time, cost: diskFrame.image.cost, grid: true)
                            continue
                        }
                        let grabber = self.grabber(for: url, headers: headers)
                        if let grabbed = await grabber.frame(at: nodeTime, width: 360) {
                            guard !Task.isCancelled else { return }
                            let sample = ScrubPreviewFrameSample(image: grabbed.image, time: grabbed.time)
                            if self.isUsable(sample, at: nodeTime) {
                                self.cache.insert(sample, time: nodeTime, frameTime: sample.time, cost: sample.image.cost, grid: true)
                                if let diskKey = self.sourceCacheKey {
                                    Task.detached(priority: .utility) {
                                        await ScrubThumbnailDiskCache.shared.store(image: sample.image, sourceKey: diskKey, time: sample.time)
                                    }
                                }
                            }
                        }
                        try? await Task.sleep(for: .milliseconds(250))
                    }
                    self.priorityNodes.removeAll()
                }
                if finished { break }
                try? await Task.sleep(for: .seconds(3))
            }
            if !Task.isCancelled { self?.sweepTask = nil }
        }
    }

    private func stopSweep() {
        guard sweepTask != nil else { return }
        sweepTask?.cancel()
        sweepTask = nil
        gridGenerator?.cancelAllCGImageGeneration()
        keyframeGrabber?.cancelPending()
    }

    private func decode(at time: TimeInterval) async -> ScrubPreviewFrameSample? {
        if let frame = await bufferedFrame?(time), isUsable(frame, at: time) { return frame }
        guard !Task.isCancelled else { return nil }
        if let diskKey = sourceCacheKey,
           let cached = await ScrubThumbnailDiskCache.shared.load(sourceKey: diskKey, near: time, tolerance: Self.exactMatchDistance),
           isUsable(cached, at: time) {
            return cached
        }
        guard !Task.isCancelled else { return nil }
        if let frame = await serverFrame?(time), isUsable(frame, at: time) { return frame }
        guard !Task.isCancelled, let source = await resolvedSource(), !Task.isCancelled else { return nil }
        let decoded: ScrubPreviewFrameSample?
        switch source {
        case .file(let url, let headers):
            let asset = asset ?? Self.makeAsset(url: url, headers: headers)
            self.asset = asset
            let generator = generator ?? Self.makeGenerator(asset: asset, width: Self.maxPixelWidth, tolerance: Self.fileTolerance)
            self.generator = generator
            decoded = await Self.generate(generator, at: time)
        case .keyframe(let url, let headers):
            let grabber = self.grabber(for: url, headers: headers)
            if let frame = await grabber.frame(at: time, width: Int32(Self.maxPixelWidth)) {
                decoded = ScrubPreviewFrameSample(image: frame.image, time: frame.time)
            } else {
                decoded = nil
            }
        case .stream(let url):
            decoded = await decodeStream(url: url, at: time)
        }
        if let decoded, isUsable(decoded, at: time), let diskKey = sourceCacheKey {
            Task.detached(priority: .utility) {
                await ScrubThumbnailDiskCache.shared.store(image: decoded.image, sourceKey: diskKey, time: decoded.time)
            }
        }
        return decoded
    }

    private static func resolvedCacheKey(explicit: String?, source: Source?) -> String? {
        if let explicit, !explicit.isEmpty { return explicit }
        switch source {
        case .file(let url, _), .keyframe(let url, _), .stream(let url):
            var components = URLComponents(url: url, resolvingAgainstBaseURL: false)
            components?.query = nil
            return components?.string ?? url.absoluteString
        case nil:
            return nil
        }
    }

    private static func makeAsset(url: URL, headers: [String: String]) -> AVURLAsset {
        guard !headers.isEmpty, !url.isFileURL else { return AVURLAsset(url: url) }
        return AVURLAsset(url: url, options: ["AVURLAssetHTTPHeaderFieldsKey": headers])
    }

    private func grabber(for url: URL, headers: [String: String]) -> KSKeyframePreviewGrabber {
        if let keyframeGrabber { return keyframeGrabber }
        let created = makeKeyframeGrabber?(url, headers) ?? KSKeyframePreviewGrabber(url: url, httpHeaders: headers)
        keyframeGrabber = created
        return created
    }

    private func resolvedSource() async -> Source? {
        if let source { return source }
        guard let sourceProvider else { return nil }
        let task = providerTask ?? Task { await sourceProvider() }
        providerTask = task
        let resolved = await task.value
        guard !Task.isCancelled else { return nil }
        providerTask = nil
        self.sourceProvider = nil
        source = resolved
        if resolved == nil, bufferedFrame == nil, serverFrame == nil { isEnabled = false }
        return resolved
    }

    private static func makeGenerator(asset: AVURLAsset, width: CGFloat, tolerance: TimeInterval) -> AVAssetImageGenerator {
        let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: width, height: width)
        let tolerance = CMTime(seconds: tolerance, preferredTimescale: 600)
        generator.requestedTimeToleranceBefore = tolerance
        generator.requestedTimeToleranceAfter = tolerance
        return generator
    }

    private static func generate(_ generator: AVAssetImageGenerator, at time: TimeInterval) async -> ScrubPreviewFrameSample? {
        await withCheckedContinuation { continuation in
            generator.generateCGImageAsynchronously(for: CMTime(seconds: time, preferredTimescale: 600)) { image, actualTime, _ in
                let frame = image.flatMap { actualTime.isNumeric ? ScrubPreviewFrameSample(image: $0, time: actualTime.seconds) : nil }
                continuation.resume(returning: frame)
            }
        }
    }

    private func decodeStream(url: URL, at time: TimeInterval) async -> ScrubPreviewFrameSample? {
        let player = streamPlayer ?? {
            let item = AVPlayerItem(url: url)
            item.preferredForwardBufferDuration = 1
            let player = AVPlayer(playerItem: item)
            player.isMuted = true
            player.automaticallyWaitsToMinimizeStalling = false
            return player
        }()
        streamPlayer = player
        guard let item = player.currentItem, await waitUntilReady(item), !Task.isCancelled else { return nil }
        let output = streamOutput ?? {
            let output = VideoFrameGrabber.makeOutput()
            item.add(output)
            streamOutput = output
            return output
        }()
        let tolerance = CMTime(seconds: Self.streamTolerance, preferredTimescale: 600)
        return await VideoFrameGrabber.grabSample(from: item, output: output, maxPixelWidth: Self.maxPixelWidth, timeout: .seconds(4), prepare: {
            await player.seek(to: CMTime(seconds: time, preferredTimescale: 600), toleranceBefore: tolerance, toleranceAfter: tolerance)
        })
    }

    @MainActor
    private final class ReadyWaiter {
        private var continuation: CheckedContinuation<Bool, Never>?
        var observation: NSKeyValueObservation?
        var timeoutTask: Task<Void, Never>?

        init(continuation: CheckedContinuation<Bool, Never>) {
            self.continuation = continuation
        }

        func resolve(_ ready: Bool) {
            guard let continuation else { return }
            self.continuation = nil
            observation?.invalidate()
            observation = nil
            timeoutTask?.cancel()
            timeoutTask = nil
            continuation.resume(returning: ready)
        }
    }

    private func waitUntilReady(_ item: AVPlayerItem) async -> Bool {
        if item.status == .readyToPlay { return true }
        if item.status == .failed || Task.isCancelled { return false }
        let waiterBox = ReadyWaiterBox()
        return await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                let waiter = ReadyWaiter(continuation: continuation)
                waiterBox.waiter = waiter
                if Task.isCancelled {
                    waiter.resolve(false)
                    return
                }
                waiter.timeoutTask = Task { [weak waiter] in
                    try? await Task.sleep(for: .seconds(8))
                    waiter?.resolve(false)
                }
                waiter.observation = item.observe(\.status, options: [.initial, .new]) { item, _ in
                    let status = item.status
                    guard status == .readyToPlay || status == .failed else { return }
                    Task { @MainActor [weak waiter] in
                        waiter?.resolve(status == .readyToPlay)
                    }
                }
            }
        } onCancel: {
            Task { @MainActor in
                waiterBox.waiter?.resolve(false)
            }
        }
    }

    private final class ReadyWaiterBox: @unchecked Sendable {
        @MainActor var waiter: ReadyWaiter?
    }

    private func isUsable(_ frame: ScrubPreviewFrameSample, at time: TimeInterval) -> Bool {
        frame.time.isFinite && abs(frame.time - time) <= Self.maxFrameDistance
    }

    private func publish(_ frame: ScrubPreviewFrameSample) {
        guard let target else { return }
        let candidateDistance = abs(frame.time - target)
        if let displayedFrame, abs(displayedFrame.time - target) <= Self.maxFrameDistance,
           abs(displayedFrame.time - target) < candidateDistance {
            return
        }
        displayedFrame = frame
    }
}

private extension CGImage {
    var cost: Int { bytesPerRow * height }
}

/// 缩略图持久化磁盘 LRU 缓存：让无服务器 Trickplay 的 STRM / 直链在回拖或重进同影片时秒出缩略图。
private actor ScrubThumbnailDiskCache {
    static let shared = ScrubThumbnailDiskCache()

    private static let maxCacheBytes: Int64 = 32 * 1_048_576
    private static let targetCacheBytes: Int64 = 24 * 1_048_576
    private static let maxSourceDirs = 48

    private let rootURL: URL?

    init() {
        let base = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first
        rootURL = base?.appendingPathComponent("VelaScrubThumbs", isDirectory: true)
    }

    func load(sourceKey: String, near time: TimeInterval, tolerance: TimeInterval) -> ScrubPreviewFrameSample? {
        guard let dir = sourceDirectory(for: sourceKey) else { return nil }
        let fm = FileManager.default
        guard let urls = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles]) else {
            return nil
        }
        let targetMs = Int64((max(0, time) * 1000).rounded())
        let toleranceMs = Int64((max(0, tolerance) * 1000).rounded())
        var bestURL: URL?
        var bestMs: Int64 = 0
        var bestDelta = Int64.max
        for url in urls where url.pathExtension == "jpg" {
            guard let ms = Int64(url.deletingPathExtension().lastPathComponent) else { continue }
            let delta = abs(ms - targetMs)
            if delta <= toleranceMs && delta < bestDelta {
                bestDelta = delta
                bestMs = ms
                bestURL = url
            }
        }
        guard let chosen = bestURL,
              let source = CGImageSourceCreateWithURL(chosen as CFURL, nil),
              let cgImage = CGImageSourceCreateImageAtIndex(source, 0, nil) else {
            return nil
        }
        try? fm.setAttributes([.modificationDate: Date()], ofItemAtPath: chosen.path)
        try? fm.setAttributes([.modificationDate: Date()], ofItemAtPath: dir.path)
        return ScrubPreviewFrameSample(image: cgImage, time: Double(bestMs) / 1000.0)
    }

    func store(image: CGImage, sourceKey: String, time: TimeInterval) {
        guard let dir = sourceDirectory(for: sourceKey) else { return }
        let fm = FileManager.default
        try? fm.createDirectory(at: dir, withIntermediateDirectories: true)
        let keyMs = Int64((max(0, time) * 1000).rounded())
        let target = dir.appendingPathComponent("\(keyMs).jpg")
        if fm.fileExists(atPath: target.path) { return }
        let temp = dir.appendingPathComponent("\(keyMs).jpg.tmp")
        guard let dest = CGImageDestinationCreateWithURL(temp as CFURL, UTType.jpeg.identifier as CFString, 1, nil) else {
            return
        }
        let options: [CFString: Any] = [kCGImageDestinationLossyCompressionQuality: 0.78]
        CGImageDestinationAddImage(dest, image, options as CFDictionary)
        guard CGImageDestinationFinalize(dest) else {
            try? fm.removeItem(at: temp)
            return
        }
        do {
            if fm.fileExists(atPath: target.path) { try fm.removeItem(at: target) }
            try fm.moveItem(at: temp, to: target)
            try? fm.setAttributes([.modificationDate: Date()], ofItemAtPath: dir.path)
        } catch {
            try? fm.removeItem(at: temp)
            return
        }
        pruneIfNeeded()
    }

    private func sourceDirectory(for sourceKey: String) -> URL? {
        guard let rootURL, !sourceKey.isEmpty else { return nil }
        let digest = SHA256.hash(data: Data(sourceKey.utf8))
        let name = digest.prefix(16).map { String(format: "%02x", $0) }.joined()
        return rootURL.appendingPathComponent(name, isDirectory: true)
    }

    private func pruneIfNeeded() {
        guard let rootURL else { return }
        let fm = FileManager.default
        guard let dirs = try? fm.contentsOfDirectory(
            at: rootURL,
            includingPropertiesForKeys: [.isDirectoryKey, .contentModificationDateKey],
            options: [.skipsHiddenFiles]
        ) else { return }

        var totalBytes: Int64 = 0
        var allFiles: [(url: URL, size: Int64, date: Date)] = []
        var dirInfos: [(url: URL, date: Date)] = []

        for dir in dirs {
            let values = try? dir.resourceValues(forKeys: [.isDirectoryKey, .contentModificationDateKey])
            guard values?.isDirectory == true else { continue }
            dirInfos.append((dir, values?.contentModificationDate ?? .distantPast))
            guard let files = try? fm.contentsOfDirectory(
                at: dir,
                includingPropertiesForKeys: [.fileSizeKey, .contentModificationDateKey],
                options: [.skipsHiddenFiles]
            ) else { continue }
            for file in files {
                let fv = try? file.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
                let size = Int64(fv?.fileSize ?? 0)
                totalBytes += size
                allFiles.append((file, size, fv?.contentModificationDate ?? .distantPast))
            }
        }

        if dirInfos.count > Self.maxSourceDirs {
            let victims = dirInfos.sorted { $0.date < $1.date }.prefix(dirInfos.count - Self.maxSourceDirs)
            for victim in victims {
                try? fm.removeItem(at: victim.url)
            }
        }
        guard totalBytes > Self.maxCacheBytes else { return }
        for file in allFiles.sorted(by: { $0.date < $1.date }) {
            if totalBytes <= Self.targetCacheBytes { break }
            if (try? fm.removeItem(at: file.url)) != nil {
                totalBytes -= file.size
            }
        }
    }
}
