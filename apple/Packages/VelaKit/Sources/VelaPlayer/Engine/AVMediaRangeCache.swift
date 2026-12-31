import Darwin
import Foundation
import UniformTypeIdentifiers
import VelaCore

/// `AVPlayer` 直链缓存加载错误。
enum AVMediaCacheError: Error, Sendable {
    /// 远端服务器不支持 HTTP `206 Partial Content` 字节区间请求，需回退系统直连。
    case rangeNotSupported
    /// 缓存已关闭或请求被取消。
    case cancelled
    /// 远端连续多次请求失败。
    case upstreamFailed
}

/// 面向 `AVPlayer` 直链播放的临时磁盘分页缓存与 4 路并发 `URLSession` HTTP Range 预读器。
///
/// 解决系统 `AVURLAsset` 在弱网 / 单连接限速（网盘、STRM、反代、外网直链）下缓冲上限低、
/// 单连接吞吐不足及跳转后丢弃已读数据导致的反复 loading 问题：
/// - 临时文件在 `open` 后立即 `unlink`，应用异常退出也会由系统自动回收空间；
/// - 通过 `pread` / `pwrite` 无锁并发读写固定 1 MB 分页，支持最高 4 路并发 Range 拉取；
/// - 播放器当前请求页具备最高优先级，必要时抢占后台预读任务实现 0ms 响应；
/// - 遇到 429 / 503 或连续失败自动收缩并发度（4 → 2 → 1）避免触发服务端限流。
final class AVMediaRangeCache: NSObject, @unchecked Sendable {
    static let pageSize: Int = 1_048_576 // 1 MB
    static let maxParallelWorkers: Int = 4
    private static let minSlots: Int = 64
    private static let maxAllowedSlots: Int = 12_288 // 12 GB 上限
    private static let defaultSlots: Int = 1_024 // 1 GB 默认值
    private static let maxPageRetries: Int = 4

    struct ProbeMetadata: Sendable {
        let contentLength: Int64
        let contentTypeUTI: String
    }

    private struct PageEntry {
        var slot: Int
        var validBytes: Int
    }

    private struct ActiveDownload {
        let task: URLSessionDataTask
        let pageNumber: Int64
        let slot: Int
        let expectedEndInclusive: Int64
        var writeOffsetInPage: Int
        let isProbe: Bool
        let isUrgent: Bool
        let usedResolvedURL: Bool
        var receivedValid206: Bool
        var didPreempt: Bool
        var retryingOriginalProbe: Bool = false
    }

    private struct FailedPageState {
        var count: Int
        var retryAfter: TimeInterval
    }

    let originalURL: URL
    private let httpHeaders: [String: String]
    private let preferredMIMEType: String?
    private let maxSlots: Int
    private let allowsPrefetch: Bool
    private let forwardPrefetchPages: Int64

    private let cond = NSCondition()
    private var fd: Int32
    private var activeIOCount = 0
    private var closed = false

    private var resolvedURL: URL
    private var resolvedUserAgent: String?
    private var contentLength: Int64 = -1
    private var resolvedContentTypeUTI: String?
    private var probeStarted = false
    private var probeFinished = false
    private var rangeUnsupported = false
    private var probeError: Error?

    private var pages: [Int64: PageEntry] = [:]
    private var slots: [Int64?]
    private var slotPinCounts: [Int]
    private var inFlightPages: Set<Int64> = []
    private var activeDownloads: [Int: ActiveDownload] = [:]
    private var failedPages: [Int64: FailedPageState] = [:]
    private var urgentPages: [Int64: Int] = [:]
    private var readCursorPage: Int64 = 0
    // [readCursorPage, prefetchCursor) 内的页已完成或正在下载。回拖、淘汰、下载中断时回退。
    private var prefetchCursor: Int64 = 0
    private var nextFreeSlot = 0
    private var evictionCursor = 0

    private var activeWorkerCap: Int = maxParallelWorkers
    private var consecutiveFailures = 0
    private var retryTimer: DispatchSourceTimer?

    private var throughputSamples: [(at: TimeInterval, bytes: Int)] = []

    private var session: URLSession?
    private let delegateQueue: OperationQueue
    private let schedulerQueue = DispatchQueue(label: "Vela.AVMediaRangeCache.scheduler", qos: .utility)

    /// - Parameters:
    ///   - url: 远端 HTTP(S) 媒体地址。
    ///   - httpHeaders: 透传给远端的自定义请求头。
    ///   - mimeType: 已知容器 MIME 类型（可选）。
    ///   - diskCacheByteLimit: 允许占用的临时磁盘字节上限（0 使用默认 1 GB）。
    ///   - forwardPrefetchBytes: 单次前向预读窗口字节数。
    ///   - allowsPrefetch: 是否允许后台前向预读（蜂窝 / 计费网络可关闭，仅保留按需缓存）。
    init?(
        url: URL,
        httpHeaders: [String: String] = [:],
        mimeType: String? = nil,
        diskCacheByteLimit: Int = 0,
        forwardPrefetchBytes: Int64 = 0,
        allowsPrefetch: Bool = true
    ) {
        let computedSlots: Int
        if diskCacheByteLimit > 0 {
            computedSlots = min(max(diskCacheByteLimit / Self.pageSize, Self.minSlots), Self.maxAllowedSlots)
        } else {
            computedSlots = Self.defaultSlots
        }

        let tempPath = FileManager.default.temporaryDirectory
            .appendingPathComponent("vela-avcache-\(UUID().uuidString).bin")
            .path
        let descriptor = open(tempPath, O_RDWR | O_CREAT | O_EXCL, S_IRUSR | S_IWUSR)
        guard descriptor >= 0 else {
            Log.player.error("AVMediaRangeCache 创建临时缓存文件失败：errno=\(errno)")
            return nil
        }
        // 打开后立即 unlink：即使进程被 Jetsam 强杀，磁盘空间也会自动归还系统。
        unlink(tempPath)

        self.originalURL = url
        if let cached = DirectRedirectCache.shared.lookupTarget(originalURL: url, headers: httpHeaders) {
            self.resolvedURL = cached.url
            self.resolvedUserAgent = cached.overrideUserAgent
        } else {
            self.resolvedURL = url
            self.resolvedUserAgent = nil
        }
        self.httpHeaders = httpHeaders
        self.preferredMIMEType = mimeType
        self.maxSlots = computedSlots
        self.allowsPrefetch = allowsPrefetch
        let targetPrefetchPages: Int64
        if forwardPrefetchBytes > 0 {
            targetPrefetchPages = max(24, min(Int64(computedSlots - 12), forwardPrefetchBytes / Int64(Self.pageSize)))
        } else {
            targetPrefetchPages = max(24, Int64(computedSlots * 3 / 4))
        }
        self.forwardPrefetchPages = targetPrefetchPages
        self.fd = descriptor
        self.slots = Array(repeating: nil, count: computedSlots)
        self.slotPinCounts = Array(repeating: 0, count: computedSlots)

        let queue = OperationQueue()
        queue.name = "Vela.AVMediaRangeCache.session"
        queue.maxConcurrentOperationCount = 1
        queue.qualityOfService = .userInitiated
        self.delegateQueue = queue

        super.init()

        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.httpMaximumConnectionsPerHost = Self.maxParallelWorkers + 2
        config.timeoutIntervalForRequest = 15
        config.timeoutIntervalForResource = 60
        config.waitsForConnectivity = false
        self.session = URLSession(configuration: config, delegate: self, delegateQueue: queue)
    }

    deinit {
        close()
        cond.lock()
        let descriptor = fd
        fd = -1
        cond.unlock()
        if descriptor >= 0 {
            Darwin.close(descriptor)
        }
    }

    /// 提前启动首页探测与并发预读，减少 `AVPlayer` 首次元数据请求的等待时间。
    func start() {
        cond.lock()
        guard !closed, !probeStarted else {
            cond.unlock()
            return
        }
        probeStarted = true
        let task = startProbeTaskLocked()
        cond.unlock()
        task?.resume()
    }

    /// 唤醒所有等待中的读协程（例如 `AVPlayer` 取消了某条加载请求）。
    func wakeReaders() {
        cond.lock()
        cond.broadcast()
        cond.unlock()
    }

    /// 立即停止所有网络任务并释放临时文件句柄。
    func close() {
        cond.lock()
        let alreadyClosed = closed
        closed = true
        let activeSession = session
        session = nil
        let timer = retryTimer
        retryTimer = nil
        let tasks = activeDownloads.values.map(\.task)
        activeDownloads.removeAll()
        inFlightPages.removeAll()
        urgentPages.removeAll()
        let descriptorToClose: Int32
        if activeIOCount == 0, fd >= 0 {
            descriptorToClose = fd
            fd = -1
        } else {
            descriptorToClose = -1
        }
        cond.broadcast()
        cond.unlock()

        guard !alreadyClosed else { return }
        timer?.cancel()
        for task in tasks { task.cancel() }
        activeSession?.invalidateAndCancel()
        if descriptorToClose >= 0 {
            Darwin.close(descriptorToClose)
        }
    }

    /// 实测聚合下载速率（bit/s），最近 4 秒滑动窗口。
    var measuredThroughputBps: Double? {
        cond.lock()
        defer { cond.unlock() }
        let now = ProcessInfo.processInfo.systemUptime
        pruneThroughputLocked(now: now)
        guard let oldest = throughputSamples.first else { return nil }
        let totalBytes = throughputSamples.reduce(0) { $0 + $1.bytes }
        guard totalBytes > 0 else { return nil }
        let span = max(0.4, now - oldest.at)
        return Double(totalBytes) * 8.0 / span
    }

    /// 磁盘缓存中已落盘的字节总量（诊断用）。
    var cachedByteCount: Int64 {
        cond.lock()
        defer { cond.unlock() }
        return pages.values.reduce(Int64(0)) { $0 + Int64($1.validBytes) }
    }

    /// 从当前播放读游标起向前的连续磁盘已缓存字节数。
    var contiguousCachedAheadBytes: Int64 {
        cond.lock()
        defer { cond.unlock() }
        guard contentLength > 0 else { return 0 }
        var page = readCursorPage
        var total: Int64 = 0
        let lastPage = (contentLength - 1) / Int64(Self.pageSize)
        while page <= lastPage {
            guard let entry = pages[page], entry.validBytes > 0 else { break }
            total += Int64(entry.validBytes)
            let expected = expectedLengthLocked(ofPage: page)
            if entry.validBytes < expected { break }
            page += 1
        }
        return total
    }

    /// 等待首包探测完成并返回文件总长度与内容 UTI。
    func waitForMetadata(isCancelled: () -> Bool) throws -> ProbeMetadata {
        cond.lock()
        if !probeStarted && !closed {
            probeStarted = true
            let task = startProbeTaskLocked()
            cond.unlock()
            task?.resume()
            cond.lock()
        }
        while !probeFinished && !closed && !isCancelled() {
            cond.wait(until: Date(timeIntervalSinceNow: 0.15))
        }
        defer { cond.unlock() }
        if closed || isCancelled() { throw AVMediaCacheError.cancelled }
        if rangeUnsupported { throw AVMediaCacheError.rangeNotSupported }
        if let probeError { throw probeError }
        guard contentLength > 0, let uti = resolvedContentTypeUTI else {
            throw AVMediaCacheError.rangeNotSupported
        }
        return ProbeMetadata(contentLength: contentLength, contentTypeUTI: uti)
    }

    /// 读取 `[offset, offset + maxLength)` 区间内已就绪或新拉取的连续字节；返回空 Data 表示 EOF。
    func read(offset: Int64, maxLength: Int, isCancelled: () -> Bool) throws -> Data {
        guard maxLength > 0 else { return Data() }
        let meta = try waitForMetadata(isCancelled: isCancelled)
        guard offset < meta.contentLength else { return Data() }

        let pageNumber = offset / Int64(Self.pageSize)
        let offsetInPage = Int(offset % Int64(Self.pageSize))
        let remainingFile = meta.contentLength - offset
        let requestLength = Int(min(Int64(maxLength), remainingFile))
        guard requestLength > 0 else { return Data() }

        var registeredUrgent = false
        defer {
            if registeredUrgent {
                cond.lock()
                if let count = urgentPages[pageNumber] {
                    if count <= 1 { urgentPages.removeValue(forKey: pageNumber) }
                    else { urgentPages[pageNumber] = count - 1 }
                }
                cond.unlock()
            }
        }

        while true {
            cond.lock()
            if closed || isCancelled() {
                cond.unlock()
                throw AVMediaCacheError.cancelled
            }
            if rangeUnsupported {
                cond.unlock()
                throw AVMediaCacheError.rangeNotSupported
            }

            // 仅在非尾部元数据探测区更新顺序读游标，防止 AVPlayer 读文件尾 moov 时把预读游标拉到片尾。
            let lastPage = max(0, (contentLength - 1) / Int64(Self.pageSize))
            if pageNumber < max(1, lastPage - 2) {
                if pageNumber < readCursorPage { prefetchCursor = pageNumber }
                readCursorPage = pageNumber
            }

            if let entry = pages[pageNumber], entry.validBytes > offsetInPage, fd >= 0 {
                let readable = min(requestLength, entry.validBytes - offsetInPage)
                let slot = entry.slot
                slotPinCounts[slot] += 1
                activeIOCount += 1
                let descriptor = fd
                let tasksToResume = scheduleDownloadsLocked()
                cond.unlock()

                for task in tasksToResume { task.resume() }

                var buffer = Data(count: readable)
                let fileOffset = off_t(slot) * off_t(Self.pageSize) + off_t(offsetInPage)
                let bytesRead = buffer.withUnsafeMutableBytes { raw -> Int in
                    guard let base = raw.baseAddress else { return -1 }
                    var total = 0
                    while total < readable {
                        let n = pread(descriptor, base.advanced(by: total), readable - total, fileOffset + off_t(total))
                        if n > 0 {
                            total += n
                        } else if n < 0 && errno == EINTR {
                            continue
                        } else {
                            break
                        }
                    }
                    return total
                }

                cond.lock()
                slotPinCounts[slot] -= 1
                activeIOCount -= 1
                let descriptorToClose: Int32
                if closed && activeIOCount == 0 && fd >= 0 {
                    descriptorToClose = fd
                    fd = -1
                } else {
                    descriptorToClose = -1
                }
                cond.unlock()

                if descriptorToClose >= 0 {
                    Darwin.close(descriptorToClose)
                }

                if bytesRead > 0 {
                    if bytesRead < readable {
                        buffer.count = bytesRead
                    }
                    return buffer
                }
                throw AVMediaCacheError.upstreamFailed
            }

            // 目标页尚未就绪：检查是否超过重试上限，否则登记紧急页并立即触发下载（必要时抢占后台预读）。
            if let failure = failedPages[pageNumber], failure.count >= Self.maxPageRetries {
                cond.unlock()
                throw AVMediaCacheError.upstreamFailed
            }

            if !registeredUrgent {
                urgentPages[pageNumber, default: 0] += 1
                registeredUrgent = true
            }

            let tasksToResume = scheduleDownloadsLocked()
            if !tasksToResume.isEmpty {
                cond.unlock()
                for task in tasksToResume { task.resume() }
                cond.lock()
            }

            if closed || isCancelled() {
                cond.unlock()
                throw AVMediaCacheError.cancelled
            }
            cond.wait(until: Date(timeIntervalSinceNow: 0.2))
            cond.unlock()
        }
    }

    // MARK: - 调度与页槽管理（调用时已持有 cond 锁）

    private func expectedLengthLocked(ofPage pageNumber: Int64) -> Int {
        guard contentLength > 0 else { return Self.pageSize }
        let start = pageNumber * Int64(Self.pageSize)
        guard start < contentLength else { return 0 }
        return Int(min(Int64(Self.pageSize), contentLength - start))
    }

    private func isPageCompleteLocked(_ pageNumber: Int64) -> Bool {
        let expected = expectedLengthLocked(ofPage: pageNumber)
        guard expected > 0 else { return true }
        guard let entry = pages[pageNumber] else { return false }
        return entry.validBytes >= expected
    }

    private func startProbeTaskLocked() -> URLSessionDataTask? {
        guard let session, !closed else { return nil }
        guard let slot = allocateOrEvictSlotLocked(forPage: 0) else { return nil }
        if pages[0] == nil {
            pages[0] = PageEntry(slot: slot, validBytes: 0)
            slots[slot] = 0
        }
        slotPinCounts[slot] += 1
        inFlightPages.insert(0)
        let endInclusive = Int64(Self.pageSize - 1)
        let useResolved = resolvedURL != originalURL
        let targetURL = useResolved ? resolvedURL : originalURL
        let request = makeRangeRequestLocked(url: targetURL, start: 0, endInclusive: endInclusive)
        let task = session.dataTask(with: request)
        task.priority = URLSessionTask.highPriority
        activeDownloads[task.taskIdentifier] = ActiveDownload(
            task: task,
            pageNumber: 0,
            slot: slot,
            expectedEndInclusive: endInclusive,
            writeOffsetInPage: 0,
            isProbe: true,
            isUrgent: true,
            usedResolvedURL: useResolved,
            receivedValid206: false,
            didPreempt: false
        )
        return task
    }

    /// 按优先级（紧急需求页 > 顺序前向预读）填满可用并发槽位；若紧急页出现且槽位被后台预读占满，抢占 1 个预读任务。
    private func scheduleDownloadsLocked() -> [URLSessionDataTask] {
        guard !closed, probeFinished, !rangeUnsupported, contentLength > 0, let session else { return [] }
        let now = ProcessInfo.processInfo.systemUptime
        var started: [URLSessionDataTask] = []
        var earliestRetryAfter: TimeInterval?

        // 1. 若存在未下载的紧急页且并发槽位已满，抢占最远的后台非紧急预读任务。
        if activeDownloads.count >= activeWorkerCap,
           urgentPages.keys.contains(where: { !inFlightPages.contains($0) && !isPageCompleteLocked($0) }) {
            if let victimKey = activeDownloads
                .filter({ !$0.value.isProbe && !$0.value.isUrgent && urgentPages[$0.value.pageNumber] == nil })
                .max(by: { abs($0.value.pageNumber - readCursorPage) < abs($1.value.pageNumber - readCursorPage) })?.key,
               var victim = activeDownloads[victimKey] {
                victim.didPreempt = true
                activeDownloads[victimKey] = victim
                victim.task.cancel()
            }
        }

        // 2. 依次为紧急页与顺序前向预读页派发并发 Range 请求。
        while activeDownloads.count < activeWorkerCap {
            guard let pick = pickNextPageLocked(now: now, earliestRetryAfter: &earliestRetryAfter) else { break }
            guard let slot = allocateOrEvictSlotLocked(forPage: pick.pageNumber) else { break }

            let existingValid: Int
            if let existing = pages[pick.pageNumber] {
                existingValid = existing.validBytes
            } else {
                pages[pick.pageNumber] = PageEntry(slot: slot, validBytes: 0)
                slots[slot] = pick.pageNumber
                existingValid = 0
            }

            let expected = expectedLengthLocked(ofPage: pick.pageNumber)
            guard existingValid < expected else { continue }

            let startByte = pick.pageNumber * Int64(Self.pageSize) + Int64(existingValid)
            let endInclusive = pick.pageNumber * Int64(Self.pageSize) + Int64(expected - 1)
            let useResolved = resolvedURL != originalURL
            let targetURL = useResolved ? resolvedURL : originalURL
            let request = makeRangeRequestLocked(url: targetURL, start: startByte, endInclusive: endInclusive)
            let task = session.dataTask(with: request)
            task.priority = pick.isUrgent ? URLSessionTask.highPriority : URLSessionTask.defaultPriority

            slotPinCounts[slot] += 1
            inFlightPages.insert(pick.pageNumber)
            activeDownloads[task.taskIdentifier] = ActiveDownload(
                task: task,
                pageNumber: pick.pageNumber,
                slot: slot,
                expectedEndInclusive: endInclusive,
                writeOffsetInPage: existingValid,
                isProbe: false,
                isUrgent: pick.isUrgent,
                usedResolvedURL: useResolved,
                receivedValid206: false,
                didPreempt: false
            )
            started.append(task)
        }

        if let retryAt = earliestRetryAfter, activeDownloads.count < activeWorkerCap {
            scheduleRetryWakeupLocked(delay: max(0.15, retryAt - now))
        }

        return started
    }

    private func pickNextPageLocked(
        now: TimeInterval,
        earliestRetryAfter: inout TimeInterval?
    ) -> (pageNumber: Int64, isUrgent: Bool)? {
        let lastPage = max(0, (contentLength - 1) / Int64(Self.pageSize))

        // 优先满足正在阻塞 AVPlayer 的紧急请求页。
        for page in urgentPages.keys.sorted() where page >= 0 && page <= lastPage {
            if inFlightPages.contains(page) || isPageCompleteLocked(page) { continue }
            if let failed = failedPages[page] {
                if failed.count >= Self.maxPageRetries { continue }
                if failed.retryAfter > now {
                    earliestRetryAfter = min(earliestRetryAfter ?? failed.retryAfter, failed.retryAfter)
                    continue
                }
            }
            return (page, true)
        }

        guard allowsPrefetch else { return nil }

        // 顺序前向预读窗口：从当前读游标开始持续填满前向磁盘缓存。
        let windowEnd = min(lastPage, readCursorPage + forwardPrefetchPages)
        prefetchCursor = max(prefetchCursor, readCursorPage)
        if prefetchCursor <= windowEnd {
            for page in prefetchCursor...windowEnd {
                if inFlightPages.contains(page) || isPageCompleteLocked(page) {
                    if page == prefetchCursor { prefetchCursor += 1 }
                    continue
                }
                if let failed = failedPages[page] {
                    if failed.count >= Self.maxPageRetries { continue }
                    if failed.retryAfter > now {
                        earliestRetryAfter = min(earliestRetryAfter ?? failed.retryAfter, failed.retryAfter)
                        continue
                    }
                }
                return (page, false)
            }
        }
        return nil
    }

    private func allocateOrEvictSlotLocked(forPage pageNumber: Int64) -> Int? {
        if let existing = pages[pageNumber] {
            return existing.slot
        }
        // 未用槽连续分配，淘汰时原槽直接交给新页。
        if nextFreeSlot < maxSlots {
            defer { nextFreeSlot += 1 }
            return nextFreeSlot
        }
        // 顺序播放时按写入顺序复用已播完的槽，避免每下载一页都在锁内遍历整个缓存。
        // 大幅跳转后若找不到旧页，仍优先丢弃最远的前向页。
        let lastPage = contentLength > 0 ? max(0, (contentLength - 1) / Int64(Self.pageSize)) : 0
        var bestSlot: Int?
        var farthestPage: Int64 = -1
        for offset in 0..<maxSlots {
            let slot = (evictionCursor + offset) % maxSlots
            guard slotPinCounts[slot] == 0, let candidatePage = slots[slot] else { continue }
            if candidatePage == 0 || candidatePage >= lastPage - 1 { continue }
            if inFlightPages.contains(candidatePage) || urgentPages[candidatePage] != nil { continue }
            if candidatePage < readCursorPage - 2 {
                bestSlot = slot
                break
            }
            if candidatePage > readCursorPage + 8, candidatePage > farthestPage {
                farthestPage = candidatePage
                bestSlot = slot
            }
        }

        if let slot = bestSlot, let evictedPage = slots[slot] {
            evictionCursor = (slot + 1) % maxSlots
            if evictedPage >= readCursorPage { prefetchCursor = min(prefetchCursor, evictedPage) }
            pages.removeValue(forKey: evictedPage)
            slots[slot] = nil
            return slot
        }
        return nil
    }

    private func makeRangeRequestLocked(url: URL, start: Int64, endInclusive: Int64) -> URLRequest {
        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        request.cachePolicy = .reloadIgnoringLocalCacheData
        let effectiveHeaders = DirectRedirectCache.applyHeaders(
            httpHeaders,
            from: originalURL,
            to: url,
            overrideUserAgent: url == originalURL ? nil : resolvedUserAgent
        )
        for (key, value) in effectiveHeaders {
            request.setValue(value, forHTTPHeaderField: key)
        }
        if url == originalURL {
            request.setValue("1", forHTTPHeaderField: DirectRedirectCache.acceptRedirectUAHeader)
        }
        request.setValue("bytes=\(start)-\(endInclusive)", forHTTPHeaderField: "Range")
        // 避免服务器对媒体流做 gzip 压缩破坏字节偏移。
        request.setValue("identity", forHTTPHeaderField: "Accept-Encoding")
        return request
    }

    private func scheduleRetryWakeupLocked(delay: TimeInterval) {
        guard !closed, retryTimer == nil else { return }
        let timer = DispatchSource.makeTimerSource(queue: schedulerQueue)
        timer.schedule(deadline: .now() + delay)
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            self.cond.lock()
            self.retryTimer = nil
            let tasks = self.scheduleDownloadsLocked()
            self.cond.unlock()
            for task in tasks { task.resume() }
        }
        retryTimer = timer
        timer.resume()
    }

    private func pruneThroughputLocked(now: TimeInterval) {
        let cutoff = now - 4.0
        if let firstValid = throughputSamples.firstIndex(where: { $0.at >= cutoff }) {
            if firstValid > 0 {
                throughputSamples.removeFirst(firstValid)
            }
        } else {
            throughputSamples.removeAll()
        }
    }

    // MARK: - HTTP 响应解析

    private static func parseTotalLength(from response: HTTPURLResponse) -> Int64? {
        guard response.statusCode == 206 else { return nil }
        let header = response.value(forHTTPHeaderField: "Content-Range") ?? ""
        // 标准格式："bytes 0-1048575/123456789"
        guard let slash = header.lastIndex(of: "/") else { return nil }
        let totalStr = header[header.index(after: slash)...].trimmingCharacters(in: .whitespaces)
        guard let total = Int64(totalStr), total > 0 else { return nil }
        return total
    }

    private func resolveContentTypeUTI(response: HTTPURLResponse) -> String {
        func uti(fromMIME mime: String?) -> String? {
            guard let raw = mime?.split(separator: ";").first?.trimmingCharacters(in: .whitespaces).lowercased(),
                  !raw.isEmpty, raw != "application/octet-stream", raw != "binary/octet-stream" else { return nil }
            return UTType(mimeType: raw)?.identifier
        }
        func uti(fromExtension ext: String?) -> String? {
            guard let ext = ext?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(), !ext.isEmpty else { return nil }
            return UTType(filenameExtension: ext)?.identifier
        }

        if let preferred = uti(fromMIME: preferredMIMEType) { return preferred }
        if let fromHeader = uti(fromMIME: response.mimeType) { return fromHeader }
        if let fromOrigExt = uti(fromExtension: originalURL.pathExtension) { return fromOrigExt }
        if let suggested = response.suggestedFilename,
           let fromSuggested = uti(fromExtension: (suggested as NSString).pathExtension) { return fromSuggested }
        if let fromResolvedExt = uti(fromExtension: response.url?.pathExtension) { return fromResolvedExt }
        return UTType.mpeg4Movie.identifier
    }
}

// MARK: - URLSessionDataDelegate

extension AVMediaRangeCache: URLSessionDataDelegate {
    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest,
        completionHandler: @escaping @Sendable (URLRequest?) -> Void
    ) {
        guard let nextURL = request.url else {
            completionHandler(request)
            return
        }
        let redirectUA = response.value(forHTTPHeaderField: DirectRedirectCache.redirectUAHeader)?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanedUA = redirectUA?.isEmpty == false ? redirectUA : nil

        cond.lock()
        let effectiveUA = cleanedUA ?? resolvedUserAgent
        if let scheme = nextURL.scheme?.lowercased(), scheme == "http" || scheme == "https", nextURL != originalURL {
            resolvedURL = nextURL
            resolvedUserAgent = effectiveUA
            DirectRedirectCache.shared.remember(
                originalURL: originalURL,
                headers: httpHeaders,
                targetURL: nextURL,
                overrideUserAgent: effectiveUA
            )
        }
        cond.unlock()

        var redirected = request
        redirected.setValue(nil, forHTTPHeaderField: DirectRedirectCache.acceptRedirectUAHeader)
        let effectiveHeaders = DirectRedirectCache.applyHeaders(
            httpHeaders,
            from: originalURL,
            to: nextURL,
            overrideUserAgent: effectiveUA
        )
        let sameHost = (originalURL.host ?? "").caseInsensitiveCompare(nextURL.host ?? "") == .orderedSame
        let samePort = originalURL.port == nextURL.port
        if !sameHost || !samePort {
            for authKey in ["Authorization", "X-Emby-Authorization", "X-Emby-Token", "X-MediaBrowser-Token"] {
                redirected.setValue(nil, forHTTPHeaderField: authKey)
            }
        }
        for (key, value) in effectiveHeaders {
            redirected.setValue(value, forHTTPHeaderField: key)
        }
        completionHandler(redirected)
    }

    func urlSession(
        _ session: URLSession,
        dataTask: URLSessionDataTask,
        didReceive response: URLResponse,
        completionHandler: @escaping @Sendable (URLSession.ResponseDisposition) -> Void
    ) {
        guard let http = response as? HTTPURLResponse else {
            completionHandler(.cancel)
            return
        }

        cond.lock()
        guard !closed, var download = activeDownloads[dataTask.taskIdentifier] else {
            cond.unlock()
            completionHandler(.cancel)
            return
        }

        // 处理限流状态码：主动收缩并发度避免雪崩。
        if http.statusCode == 429 || http.statusCode == 503 {
            activeWorkerCap = max(1, activeWorkerCap / 2)
            Log.player.info("AVMediaRangeCache 遇到 HTTP \(http.statusCode)，并发预读降为 \(self.activeWorkerCap) 路")
            cond.unlock()
            completionHandler(.cancel)
            return
        }

        // 预热的 302 直链首包探测若未返回有效 206（如 403/410/5xx），清回原始地址重走 302，避免误判不支持 Range。
        if download.isProbe, download.usedResolvedURL, resolvedURL != originalURL,
           Self.parseTotalLength(from: http) == nil {
            let staleURL = resolvedURL
            resolvedURL = originalURL
            resolvedUserAgent = nil
            DirectRedirectCache.shared.invalidate(originalURL: originalURL, headers: httpHeaders, targetURL: staleURL)
            download.retryingOriginalProbe = true
            activeDownloads[dataTask.taskIdentifier] = download
            cond.unlock()
            completionHandler(.cancel)
            return
        }

        // 重定向签名链接过期或风控拒绝时，清回原始 URL 重走 302；403 同时收缩并发避免触发网盘限流。
        if [401, 403, 404, 410].contains(http.statusCode), download.usedResolvedURL, resolvedURL != originalURL {
            let staleURL = resolvedURL
            resolvedURL = originalURL
            resolvedUserAgent = nil
            DirectRedirectCache.shared.invalidate(originalURL: originalURL, headers: httpHeaders, targetURL: staleURL)
            if http.statusCode == 403 {
                activeWorkerCap = max(1, activeWorkerCap / 2)
            }
            cond.unlock()
            completionHandler(.cancel)
            return
        }

        if download.isProbe {
            if let total = Self.parseTotalLength(from: http) {
                contentLength = total
                resolvedContentTypeUTI = resolveContentTypeUTI(response: http)
                if let finalURL = http.url, let scheme = finalURL.scheme?.lowercased(), scheme == "http" || scheme == "https" {
                    resolvedURL = finalURL
                    if finalURL != originalURL {
                        DirectRedirectCache.shared.remember(
                            originalURL: originalURL,
                            headers: httpHeaders,
                            targetURL: finalURL,
                            overrideUserAgent: resolvedUserAgent
                        )
                    }
                }
                download.receivedValid206 = true
                activeDownloads[dataTask.taskIdentifier] = download
                probeFinished = true
                cond.broadcast()
                let extraTasks = scheduleDownloadsLocked()
                cond.unlock()
                for task in extraTasks { task.resume() }
                completionHandler(.allow)
                return
            } else {
                // 服务器不支持 206 字节区间：立刻取消，交由 AVPlayerEngine 无缝回退直连。
                rangeUnsupported = true
                probeFinished = true
                cond.broadcast()
                cond.unlock()
                Log.player.info("AVMediaRangeCache 服务器返回 HTTP \(http.statusCode)（无有效 Content-Range），回退 AVPlayer 直连")
                completionHandler(.cancel)
                return
            }
        }

        guard http.statusCode == 206 else {
            cond.unlock()
            completionHandler(.cancel)
            return
        }

        if let finalURL = http.url, let scheme = finalURL.scheme?.lowercased(), scheme == "http" || scheme == "https" {
            resolvedURL = finalURL
            if finalURL != originalURL {
                DirectRedirectCache.shared.remember(
                    originalURL: originalURL,
                    headers: httpHeaders,
                    targetURL: finalURL,
                    overrideUserAgent: resolvedUserAgent
                )
            }
        }
        download.receivedValid206 = true
        activeDownloads[dataTask.taskIdentifier] = download
        cond.unlock()
        completionHandler(.allow)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        guard !data.isEmpty else { return }

        cond.lock()
        guard !closed, let download = activeDownloads[dataTask.taskIdentifier],
              download.receivedValid206, fd >= 0 else {
            cond.unlock()
            return
        }
        let expected = expectedLengthLocked(ofPage: download.pageNumber)
        let writeOffset = download.writeOffsetInPage
        let writable = min(data.count, max(0, expected - writeOffset))
        guard writable > 0 else {
            cond.unlock()
            return
        }
        let slot = download.slot
        let descriptor = fd
        activeIOCount += 1
        cond.unlock()

        let fileOffset = off_t(slot) * off_t(Self.pageSize) + off_t(writeOffset)
        let written = data.withUnsafeBytes { raw -> Int in
            guard let base = raw.baseAddress else { return 0 }
            var total = 0
            while total < writable {
                let n = pwrite(descriptor, base.advanced(by: total), writable - total, fileOffset + off_t(total))
                if n > 0 {
                    total += n
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    break
                }
            }
            return total
        }

        cond.lock()
        activeIOCount -= 1
        let descriptorToClose: Int32
        if closed && activeIOCount == 0 && fd >= 0 {
            descriptorToClose = fd
            fd = -1
        } else {
            descriptorToClose = -1
        }

        if !closed, written > 0, var current = activeDownloads[dataTask.taskIdentifier] {
            current.writeOffsetInPage += written
            activeDownloads[dataTask.taskIdentifier] = current
            if var entry = pages[current.pageNumber] {
                if current.writeOffsetInPage > entry.validBytes {
                    entry.validBytes = current.writeOffsetInPage
                }
                pages[current.pageNumber] = entry
            }
            let now = ProcessInfo.processInfo.systemUptime
            // 按 100 ms 聚合，避免每个网络回调都移动四秒内的全部采样。
            if let last = throughputSamples.last, now - last.at < 0.1 {
                throughputSamples[throughputSamples.count - 1].bytes += written
            } else {
                throughputSamples.append((at: now, bytes: written))
                pruneThroughputLocked(now: now)
            }
            cond.broadcast()
        }
        cond.unlock()

        if descriptorToClose >= 0 {
            Darwin.close(descriptorToClose)
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        cond.lock()
        guard let download = activeDownloads.removeValue(forKey: task.taskIdentifier) else {
            cond.unlock()
            return
        }
        inFlightPages.remove(download.pageNumber)
        slotPinCounts[download.slot] = max(0, slotPinCounts[download.slot] - 1)

        if !closed {
            let isComplete = isPageCompleteLocked(download.pageNumber)
            if !isComplete, download.pageNumber >= readCursorPage {
                prefetchCursor = min(prefetchCursor, download.pageNumber)
            }
            if error == nil && download.receivedValid206 && isComplete {
                consecutiveFailures = 0
                failedPages.removeValue(forKey: download.pageNumber)
            } else if download.isProbe && !probeFinished && (download.retryingOriginalProbe || (download.usedResolvedURL && resolvedURL != originalURL)) {
                // 预热的 302 直链失效或连接失败：立刻失效缓存并无缝回退原始地址重新探测。
                let staleURL = resolvedURL
                resolvedURL = originalURL
                resolvedUserAgent = nil
                DirectRedirectCache.shared.invalidate(originalURL: originalURL, headers: httpHeaders, targetURL: staleURL)
                let retryProbe = startProbeTaskLocked()
                cond.unlock()
                retryProbe?.resume()
                return
            } else if download.didPreempt {
                // 被紧急页主动抢占取消，不计失败，后续继续预读。
            } else if let nsError = error as NSError?, nsError.domain == NSURLErrorDomain && nsError.code == NSURLErrorCancelled,
                      rangeUnsupported {
                // 探测确认不支持 Range，无需重试。
            } else {
                consecutiveFailures += 1
                if consecutiveFailures >= 3 && activeWorkerCap > 1 {
                    activeWorkerCap = max(1, activeWorkerCap - 1)
                    Log.player.info("AVMediaRangeCache 连续下载异常，并发预读收缩至 \(self.activeWorkerCap) 路")
                }
                let prevCount = failedPages[download.pageNumber]?.count ?? 0
                let nextCount = prevCount + 1
                let backoff = min(4.0, 0.4 * pow(2.0, Double(prevCount)))
                failedPages[download.pageNumber] = FailedPageState(
                    count: nextCount,
                    retryAfter: ProcessInfo.processInfo.systemUptime + backoff
                )
                if download.isProbe && !probeFinished {
                    probeError = error ?? AVMediaCacheError.upstreamFailed
                    probeFinished = true
                }
            }
            cond.broadcast()
            let nextTasks = scheduleDownloadsLocked()
            cond.unlock()
            for nextTask in nextTasks { nextTask.resume() }
            return
        }

        cond.broadcast()
        cond.unlock()
    }
}
