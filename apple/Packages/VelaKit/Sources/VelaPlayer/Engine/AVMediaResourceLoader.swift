import AVFoundation
import Foundation
import UniformTypeIdentifiers
import VelaCore

/// 将 `AVPlayer`（`AVURLAsset`）的媒体字节流请求桥接到 `AVMediaRangeCache`（4 路并发 Range 预读 + 临时磁盘分页缓存）。
///
/// 采用进程内 `AVAssetResourceLoaderDelegate` 而非监听本地端口，在 iOS 与 macOS App Sandbox 下
/// 无需额外入站网络权限即可稳定运行。所有对 `AVAssetResourceLoadingRequest` 的读写均严格串行在
/// `delegateQueue` 上执行，磁盘读取与网络等待在并发 `readerQueue` 上完成，彻底避免阻塞主线程与并发竞争。
final class AVMediaResourceLoader: NSObject, AVAssetResourceLoaderDelegate, @unchecked Sendable {
    static let customScheme = "vela-avcache"
    private static let readChunkSize = 262_144 // 256 KB
    private static let openEndedBurstBytes: Int64 = 16 * 1_048_576

    private final class RequestBox: @unchecked Sendable {
        let request: AVAssetResourceLoadingRequest
        private let lock = NSLock()
        private var cancelled = false

        init(_ request: AVAssetResourceLoadingRequest) {
            self.request = request
        }

        var isCancelled: Bool {
            lock.lock()
            defer { lock.unlock() }
            return cancelled || request.isCancelled
        }

        func markCancelled() {
            lock.lock()
            cancelled = true
            lock.unlock()
        }
    }

    let cache: AVMediaRangeCache
    private let delegateQueue = DispatchQueue(label: "Vela.AVMediaResourceLoader.delegate", qos: .userInitiated)
    private let readerQueue = DispatchQueue(label: "Vela.AVMediaResourceLoader.reader", qos: .userInitiated, attributes: .concurrent)

    /// 仅在 `delegateQueue` 上读写。
    private var activeRequests: [ObjectIdentifier: RequestBox] = [:]
    private var invalidated = false
    private var hasServedAnyByte = false
    private var didTriggerFallback = false
    private var onFallbackToDirectURL: (@Sendable () -> Void)?

    /// 当前是否适用直链缓存代理（仅 HTTP/HTTPS 非 HLS 播放列表且允许字节区间缓存）。
    static func supports(_ source: PlaybackSource) -> Bool {
        guard source.allowsByteRangeCaching else { return false }
        guard let scheme = source.url.scheme?.lowercased(), scheme == "http" || scheme == "https" else { return false }
        let ext = source.url.pathExtension.lowercased()
        if ext == "m3u8" || ext == "m3u" { return false }
        if source.url.absoluteString.lowercased().contains(".m3u8") { return false }
        return true
    }

    init?(
        source: PlaybackSource,
        onFallbackToDirectURL: @escaping @Sendable () -> Void
    ) {
        let forwardPrefetchBytes: Int64
        if source.forwardBufferDuration > 0 {
            let bps = Double(source.bitrate.flatMap { $0 > 0 ? $0 : nil } ?? PlayerPreferences.assumedBitrate)
            forwardPrefetchBytes = Int64(max(256 * 1_048_576, source.forwardBufferDuration * bps / 8.0))
        } else {
            forwardPrefetchBytes = 0
        }
        guard let cache = AVMediaRangeCache(
            url: source.url,
            httpHeaders: source.httpHeaders,
            mimeType: source.mimeType,
            diskCacheByteLimit: source.diskCacheByteLimit,
            forwardPrefetchBytes: forwardPrefetchBytes,
            allowsPrefetch: source.allowsBackgroundPrefetch
        ) else { return nil }
        self.cache = cache
        self.onFallbackToDirectURL = onFallbackToDirectURL
        super.init()
    }

    /// 构造挂载本加载器的 `AVURLAsset` 并提前发起首包探测。
    func makeAsset(mimeType: String?) -> AVURLAsset {
        let proxyURL = Self.proxyURL(for: cache.originalURL, mimeType: mimeType)
        var options: [String: Any] = [:]
        if let mimeType {
            options[AVURLAssetOverrideMIMETypeKey] = mimeType
        }
        let asset = AVURLAsset(url: proxyURL, options: options)
        asset.resourceLoader.setDelegate(self, queue: delegateQueue)
        cache.start()
        return asset
    }

    /// 实测聚合下载速率（bit/s）。
    var measuredThroughputBps: Double? { cache.measuredThroughputBps }

    /// 当前游标起连续已落盘字节数。
    var contiguousCachedAheadBytes: Int64 { cache.contiguousCachedAheadBytes }

    /// 停止全部预读、取消未完成请求并释放磁盘缓存。
    func invalidate() {
        // 立即关闭底层缓存以 0ms 唤醒所有阻塞读协程并取消网络任务。
        cache.close()
        delegateQueue.async { [weak self] in
            guard let self, !self.invalidated else { return }
            self.invalidated = true
            self.onFallbackToDirectURL = nil
            let pending = Array(self.activeRequests.values)
            self.activeRequests.removeAll()
            for box in pending {
                box.markCancelled()
                if !box.request.isFinished && !box.request.isCancelled {
                    box.request.finishLoading(with: URLError(.cancelled))
                }
            }
        }
    }

    deinit {
        cache.close()
    }

    // MARK: - AVAssetResourceLoaderDelegate

    func resourceLoader(
        _ resourceLoader: AVAssetResourceLoader,
        shouldWaitForLoadingOfRequestedResource loadingRequest: AVAssetResourceLoadingRequest
    ) -> Bool {
        guard !invalidated else { return false }
        let key = ObjectIdentifier(loadingRequest)
        let box = RequestBox(loadingRequest)
        activeRequests[key] = box

        readerQueue.async { [weak self] in
            self?.serve(box: box, key: key)
        }
        return true
    }

    func resourceLoader(
        _ resourceLoader: AVAssetResourceLoader,
        didCancel loadingRequest: AVAssetResourceLoadingRequest
    ) {
        let key = ObjectIdentifier(loadingRequest)
        if let box = activeRequests.removeValue(forKey: key) {
            box.markCancelled()
            cache.wakeReaders()
        }
    }

    // MARK: - 字节流供给

    private func serve(box: RequestBox, key: ObjectIdentifier) {
        do {
            let meta = try cache.waitForMetadata { box.isCancelled }
            guard !box.isCancelled else {
                cleanup(key: key)
                return
            }

            // 在 delegateQueue 上同步填充元信息并提取数据区间请求参数。
            var dataRange: (start: Int64, end: Int64, openEnded: Bool)?
            let shouldContinue: Bool = delegateQueue.sync {
                guard !invalidated, !box.isCancelled else { return false }
                if let info = box.request.contentInformationRequest {
                    info.contentType = meta.contentTypeUTI
                    info.contentLength = meta.contentLength
                    info.isByteRangeAccessSupported = true
                }
                if let dataReq = box.request.dataRequest {
                    let start = max(dataReq.requestedOffset, dataReq.currentOffset)
                    let (rawEnd, overflow) = dataReq.requestedOffset.addingReportingOverflow(Int64(dataReq.requestedLength))
                    let end = (dataReq.requestsAllDataToEndOfResource || overflow)
                        ? meta.contentLength
                        : min(meta.contentLength, rawEnd)
                    dataRange = (start, end, dataReq.requestsAllDataToEndOfResource)
                }
                return true
            }

            guard shouldContinue else {
                cleanup(key: key)
                return
            }

            if let range = dataRange {
                var offset = range.start
                var deliveredInRequest: Int64 = 0
                while offset < range.end {
                    guard !box.isCancelled else {
                        cleanup(key: key)
                        return
                    }
                    let remaining = range.end - offset
                    let toRead = Int(min(Int64(Self.readChunkSize), remaining))
                    let chunk = try cache.read(offset: offset, maxLength: toRead) { box.isCancelled }
                    guard !chunk.isEmpty else { break }

                    let responded: Bool = delegateQueue.sync {
                        guard !invalidated, !box.isCancelled, !box.request.isFinished else { return false }
                        box.request.dataRequest?.respond(with: chunk)
                        self.hasServedAnyByte = true
                        return true
                    }
                    guard responded else {
                        cleanup(key: key)
                        return
                    }

                    offset += Int64(chunk.count)
                    deliveredInRequest += Int64(chunk.count)

                    // 对开放式请求（requestsAllDataToEndOfResource）在连续灌入 16 MB 后轻微让步，
                    // 防止本地磁盘高速灌流把 CoreMedia 内存缓冲区顶爆，仍保留 ~1 Gbps 吞吐余量。
                    if range.openEnded && deliveredInRequest > Self.openEndedBurstBytes {
                        usleep(2_000)
                    }
                }
            }

            delegateQueue.async { [weak self] in
                guard let self else { return }
                self.activeRequests.removeValue(forKey: key)
                if !self.invalidated && !box.isCancelled && !box.request.isFinished {
                    box.request.finishLoading()
                }
            }
        } catch AVMediaCacheError.cancelled {
            cleanup(key: key)
        } catch {
            delegateQueue.async { [weak self] in
                guard let self else { return }
                self.activeRequests.removeValue(forKey: key)
                guard !self.invalidated, !box.isCancelled else { return }

                let shouldFallback: Bool
                if case AVMediaCacheError.rangeNotSupported = error {
                    shouldFallback = true
                } else {
                    // 首包尚未成功送出时探测失败也自动回退直连，保证不劣于裸 AVPlayer。
                    shouldFallback = !self.hasServedAnyByte
                }

                if shouldFallback && !self.didTriggerFallback {
                    self.didTriggerFallback = true
                    let fallback = self.onFallbackToDirectURL
                    self.onFallbackToDirectURL = nil
                    if !box.request.isFinished {
                        box.request.finishLoading(with: AVMediaCacheError.rangeNotSupported)
                    }
                    fallback?()
                    return
                }

                if !box.request.isFinished {
                    box.request.finishLoading(with: error)
                }
            }
        }
    }

    private func cleanup(key: ObjectIdentifier) {
        delegateQueue.async { [weak self] in
            self?.activeRequests.removeValue(forKey: key)
        }
    }

    private static func proxyURL(for original: URL, mimeType: String?) -> URL {
        let ext: String
        let origExt = original.pathExtension.trimmingCharacters(in: .whitespacesAndNewlines)
        if !origExt.isEmpty {
            ext = origExt
        } else if let mime = mimeType?.split(separator: ";").first?.trimmingCharacters(in: .whitespaces),
                  let preferred = UTType(mimeType: mime)?.preferredFilenameExtension {
            ext = preferred
        } else {
            ext = "mp4"
        }
        var components = URLComponents()
        components.scheme = customScheme
        components.host = "media"
        components.path = "/\(UUID().uuidString)/stream.\(ext)"
        return components.url ?? URL(string: "\(customScheme)://media/stream.mp4")!
    }
}
