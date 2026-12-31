import Darwin
import Foundation
import os
import VelaCore

/// 本地回环 HTTP Range 代理：把可随机读取的远程（或本地）ISO 镜像按 `IsoDiscParser` 解析出的主片
/// `.m2ts` / `.vob` 字节区间透出为标准可 seek 流，解决 KSPlayer / FFmpeg 直接打开裸 `.iso` 报
/// `avformat cannot open input` 或拖拽异常的问题。
public final class IsoHttpProxy: @unchecked Sendable {
    public let playbackURL: URL
    public let container: String
    public let mimeType: String
    public let durationSeconds: TimeInterval?
    public let totalLength: Int64

    private let listenFD: Int32
    private let tokenPath: String
    private let stream: IsoResolvedStream
    private let backend: any UpstreamBackend
    private let stateLock = OSAllocatedUnfairLock(initialState: false) // isClosed
    private let acceptQueue = DispatchQueue(label: "vela.iso-proxy.accept", qos: .userInitiated)
    private let workerQueue = DispatchQueue(label: "vela.iso-proxy.worker", qos: .userInitiated, attributes: .concurrent)

    private var isClosed: Bool { stateLock.withLock { $0 } }

    private init(
        listenFD: Int32,
        port: UInt16,
        tokenPath: String,
        stream: IsoResolvedStream,
        backend: any UpstreamBackend
    ) {
        self.listenFD = listenFD
        self.tokenPath = tokenPath
        self.stream = stream
        self.backend = backend
        self.playbackURL = URL(string: "http://127.0.0.1:\(port)\(tokenPath)")!
        self.container = stream.container
        self.mimeType = stream.mimeType
        self.durationSeconds = stream.durationSeconds
        self.totalLength = stream.totalLength

        acceptQueue.async { [weak self] in
            self?.acceptLoop()
        }
    }

    deinit {
        close()
    }

    public func close() {
        let shouldClose = stateLock.withLock { closed -> Bool in
            guard !closed else { return false }
            closed = true
            return true
        }
        guard shouldClose else { return }
        Darwin.shutdown(listenFD, SHUT_RDWR)
        Darwin.close(listenFD)
        backend.close()
    }

    /// 探测并解析 ISO 镜像，成功时启动本地 127.0.0.1 HTTP Range 代理；
    /// 不支持 Range、非标准 ISO 或已加密原盘时返回 nil，交由调用方回退到服务端转码。
    public static func tryOpen(url: URL, headers: [String: String] = [:]) async -> IsoHttpProxy? {
        do {
            guard let backend = try await openBackend(url: url, headers: headers) else {
                return nil
            }
            let cachedSource = BlockCachedSource(backend: backend)
            guard let resolved = try await IsoDiscParser.parse(source: cachedSource) else {
                backend.close()
                Log.player.warning("ISO 主片解析未命中或已加密，跳过本地代理")
                return nil
            }
            guard !Task.isCancelled else {
                backend.close()
                return nil
            }
            guard let (fd, port) = bindLoopbackSocket() else {
                backend.close()
                return nil
            }
            let tokenPath = "/\(UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased())/main.\(resolved.container)"
            Log.player.info("ISO 主片解析成功：container=\(resolved.container, privacy: .public) extents=\(resolved.extents.count) bytes=\(resolved.totalLength) duration=\(resolved.durationSeconds ?? 0)")
            return IsoHttpProxy(listenFD: fd, port: port, tokenPath: tokenPath, stream: resolved, backend: backend)
        } catch {
            Log.player.warning("ISO 代理打开失败：\(error.localizedDescription, privacy: .public)")
            return nil
        }
    }

    // MARK: - 回环 HTTP 服务

    private func acceptLoop() {
        while !isClosed {
            var addr = sockaddr_in()
            var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
            let clientFD = withUnsafeMutablePointer(to: &addr) { ptr in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                    Darwin.accept(listenFD, sockPtr, &addrLen)
                }
            }
            if clientFD < 0 {
                if errno == EINTR { continue }
                break
            }
            if isClosed {
                Darwin.close(clientFD)
                break
            }
            var one: Int32 = 1
            setsockopt(clientFD, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
            setsockopt(clientFD, IPPROTO_TCP, TCP_NODELAY, &one, socklen_t(MemoryLayout<Int32>.size))
            var timeout = timeval(tv_sec: 30, tv_usec: 0)
            setsockopt(clientFD, SOL_SOCKET, SO_RCVTIMEO, &timeout, socklen_t(MemoryLayout<timeval>.size))

            workerQueue.async { [weak self] in
                self?.handleClient(fd: clientFD)
            }
        }
    }

    private func handleClient(fd: Int32) {
        defer { Darwin.close(fd) }
        guard let requestHeader = readHTTPRequestHeader(fd: fd) else { return }
        let lines = requestHeader.components(separatedBy: "\r\n")
        guard let requestLine = lines.first else { return }
        let parts = requestLine.split(separator: " ")
        guard parts.count >= 2 else {
            writeSimpleResponse(fd: fd, code: 400, reason: "Bad Request")
            return
        }
        let method = parts[0].uppercased()
        let targetPath = String(parts[1].split(separator: "?", maxSplits: 1).first ?? "")
        guard targetPath == tokenPath else {
            writeSimpleResponse(fd: fd, code: 404, reason: "Not Found")
            return
        }
        guard method == "GET" || method == "HEAD" else {
            writeSimpleResponse(fd: fd, code: 405, reason: "Method Not Allowed")
            return
        }

        var rangeHeader: String?
        for line in lines.dropFirst() {
            if let colon = line.firstIndex(of: ":") {
                let name = line[..<colon].trimmingCharacters(in: .whitespaces)
                if name.caseInsensitiveCompare("Range") == .orderedSame {
                    rangeHeader = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
                    break
                }
            }
        }

        guard let range = Self.parseRangeHeader(rangeHeader, totalLength: stream.totalLength) else {
            let text = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */\(stream.totalLength)\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            _ = Self.writeAll(fd: fd, data: Data(text.utf8))
            return
        }

        let contentLength = range.end - range.start + 1
        let statusLine = range.isPartial ? "HTTP/1.1 206 Partial Content" : "HTTP/1.1 200 OK"
        var response = "\(statusLine)\r\n"
        response += "Content-Type: \(stream.mimeType)\r\n"
        response += "Accept-Ranges: bytes\r\n"
        response += "Content-Length: \(contentLength)\r\n"
        if range.isPartial {
            response += "Content-Range: bytes \(range.start)-\(range.end)/\(stream.totalLength)\r\n"
        }
        response += "Connection: close\r\n\r\n"
        guard Self.writeAll(fd: fd, data: Data(response.utf8)) else { return }
        if method == "HEAD" { return }

        streamVirtualRange(fd: fd, virtualStart: range.start, length: contentLength)
    }

    private func streamVirtualRange(fd: Int32, virtualStart: Int64, length: Int64) {
        var remaining = length
        var cursor = virtualStart
        var extentIndex = findExtentIndex(cursor)

        while remaining > 0 && extentIndex < stream.extents.count && !isClosed {
            let extent = stream.extents[extentIndex]
            let offsetInside = cursor - extent.virtualOffset
            if offsetInside < 0 || offsetInside >= extent.length {
                extentIndex += 1
                continue
            }
            let chunkLen = min(remaining, extent.length - offsetInside)
            let isoStart = extent.isoOffset + offsetInside
            let isoEnd = isoStart + chunkLen - 1
            let ok = backend.streamRange(isoStart: isoStart, isoEnd: isoEnd, isClosed: { [weak self] in self?.isClosed ?? true }) { data in
                Self.writeAll(fd: fd, data: data)
            }
            if !ok { break }
            cursor += chunkLen
            remaining -= chunkLen
            extentIndex += 1
        }
    }

    private func findExtentIndex(_ virtualOffset: Int64) -> Int {
        var low = 0
        var high = stream.extents.count - 1
        while low <= high {
            let mid = (low + high) / 2
            let ext = stream.extents[mid]
            if virtualOffset < ext.virtualOffset {
                high = mid - 1
            } else if virtualOffset >= ext.virtualOffset + ext.length {
                low = mid + 1
            } else {
                return mid
            }
        }
        return stream.extents.count
    }

    private static func bindLoopbackSocket() -> (Int32, UInt16)? {
        let fd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return nil }
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0
        addr.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))

        let bindResult = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                Darwin.bind(fd, sockPtr, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindResult == 0, Darwin.listen(fd, 32) == 0 else {
            Darwin.close(fd)
            return nil
        }

        var bound = sockaddr_in()
        var boundLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        let nameResult = withUnsafeMutablePointer(to: &bound) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                Darwin.getsockname(fd, sockPtr, &boundLen)
            }
        }
        guard nameResult == 0 else {
            Darwin.close(fd)
            return nil
        }
        return (fd, UInt16(bigEndian: bound.sin_port))
    }

    private func readHTTPRequestHeader(fd: Int32) -> String? {
        var buffer = Data()
        var temp = [UInt8](repeating: 0, count: 4096)
        let delimiter = Data("\r\n\r\n".utf8)
        while buffer.count < 16_384 {
            let n = Darwin.recv(fd, &temp, temp.count, 0)
            if n <= 0 { return nil }
            buffer.append(temp, count: n)
            if let range = buffer.range(of: delimiter) {
                return String(data: buffer[..<range.lowerBound], encoding: .utf8)
            }
        }
        return nil
    }

    private func writeSimpleResponse(fd: Int32, code: Int, reason: String) {
        let text = "HTTP/1.1 \(code) \(reason)\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
        _ = Self.writeAll(fd: fd, data: Data(text.utf8))
    }

    private static func writeAll(fd: Int32, data: Data) -> Bool {
        guard !data.isEmpty else { return true }
        return data.withUnsafeBytes { rawBuf in
            guard let base = rawBuf.baseAddress else { return true }
            var sent = 0
            while sent < data.count {
                let n = Darwin.write(fd, base.advanced(by: sent), data.count - sent)
                if n > 0 {
                    sent += n
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    return false
                }
            }
            return true
        }
    }

    private struct ByteRange {
        let start: Int64
        let end: Int64
        let isPartial: Bool
    }

    private static func parseRangeHeader(_ header: String?, totalLength: Int64) -> ByteRange? {
        guard totalLength > 0 else { return nil }
        guard let header, !header.isEmpty else {
            return ByteRange(start: 0, end: totalLength - 1, isPartial: false)
        }
        let trimmed = header.split(separator: ",", maxSplits: 1).first?.trimmingCharacters(in: .whitespaces) ?? ""
        guard trimmed.lowercased().hasPrefix("bytes=") else { return nil }
        let spec = String(trimmed.dropFirst(6))
        let parts = spec.split(separator: "-", maxSplits: 1, omittingEmptySubsequences: false)
        guard parts.count == 2 else { return nil }
        let startStr = String(parts[0]).trimmingCharacters(in: .whitespaces)
        let endStr = String(parts[1]).trimmingCharacters(in: .whitespaces)
        if startStr.isEmpty && endStr.isEmpty { return nil }
        if startStr.isEmpty {
            guard let suffix = Int64(endStr), suffix > 0 else { return nil }
            let start = max(0, totalLength - suffix)
            return ByteRange(start: start, end: totalLength - 1, isPartial: true)
        }
        guard let start = Int64(startStr), start >= 0, start < totalLength else { return nil }
        let end: Int64
        if endStr.isEmpty {
            end = totalLength - 1
        } else {
            guard let parsedEnd = Int64(endStr), parsedEnd >= start else { return nil }
            end = min(parsedEnd, totalLength - 1)
        }
        return ByteRange(start: start, end: end, isPartial: true)
    }

    // MARK: - 上游后端

    private protocol UpstreamBackend: Sendable {
        var totalSize: Int64 { get }
        func readExact(offset: Int64, length: Int) async throws -> Data
        func streamRange(isoStart: Int64, isoEnd: Int64, isClosed: @escaping @Sendable () -> Bool, onChunk: @escaping @Sendable (Data) -> Bool) -> Bool
        func close()
    }

    private static func openBackend(url: URL, headers: [String: String]) async throws -> (any UpstreamBackend)? {
        if url.isFileURL {
            let attrs = try FileManager.default.attributesOfItem(atPath: url.path)
            guard let size = (attrs[.size] as? NSNumber)?.int64Value, size > 0 else { return nil }
            return LocalFileBackend(url: url, totalSize: size)
        }
        guard let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https" else {
            return nil
        }

        let config = URLSessionConfiguration.ephemeral
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.timeoutIntervalForRequest = 30
        config.timeoutIntervalForResource = 7 * 86_400
        let delegate = StreamingSessionDelegate()
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)

        let cachedTarget = DirectRedirectCache.shared.lookup(originalURL: url, headers: headers)
        let candidates: [URL] = if let cachedTarget, cachedTarget != url {
            [cachedTarget, url]
        } else {
            [url]
        }
        var probeResponse: HTTPURLResponse?
        for (index, candidate) in candidates.enumerated() {
            var req = URLRequest(url: candidate)
            req.httpMethod = "GET"
            req.cachePolicy = .reloadIgnoringLocalCacheData
            req.setValue("identity", forHTTPHeaderField: "Accept-Encoding")
            req.setValue("bytes=0-0", forHTTPHeaderField: "Range")
            let effectiveHeaders = DirectRedirectCache.strippedCrossHostHeaders(headers, from: url, to: candidate)
            for (k, v) in effectiveHeaders { req.setValue(v, forHTTPHeaderField: k) }

            do {
                let (_, response) = try await session.bytes(for: req)
                if let http = response as? HTTPURLResponse, http.statusCode == 206 {
                    probeResponse = http
                    break
                }
                if index == 0, candidates.count > 1 {
                    DirectRedirectCache.shared.invalidate(originalURL: url, headers: headers, targetURL: candidate)
                    continue
                }
            } catch {
                if index == 0, candidates.count > 1 {
                    DirectRedirectCache.shared.invalidate(originalURL: url, headers: headers, targetURL: candidate)
                    continue
                }
                session.invalidateAndCancel()
                throw error
            }
        }
        guard let http = probeResponse, http.statusCode == 206 else {
            session.invalidateAndCancel()
            return nil
        }
        if let encoding = http.value(forHTTPHeaderField: "Content-Encoding"),
           !encoding.isEmpty, encoding.caseInsensitiveCompare("identity") != .orderedSame {
            session.invalidateAndCancel()
            return nil
        }
        guard let contentRange = http.value(forHTTPHeaderField: "Content-Range"),
              let totalSize = parseContentRangeTotal(contentRange) else {
            session.invalidateAndCancel()
            return nil
        }
        let resolvedURL = http.url ?? url
        if resolvedURL != url {
            DirectRedirectCache.shared.remember(originalURL: url, headers: headers, targetURL: resolvedURL)
        }
        return HttpBackend(
            originalURL: url,
            initialResolvedURL: resolvedURL,
            headers: headers,
            totalSize: totalSize,
            session: session,
            delegate: delegate
        )
    }

    private static func parseContentRangeTotal(_ header: String) -> Int64? {
        guard let slash = header.lastIndex(of: "/") else { return nil }
        let totalPart = header[header.index(after: slash)...].trimmingCharacters(in: .whitespaces)
        guard let total = Int64(totalPart), total > 0 else { return nil }
        return total
    }

    private final class StreamingTaskContext: @unchecked Sendable {
        let onChunk: @Sendable (Data) -> Bool
        let isClosed: @Sendable () -> Bool
        let semaphore = DispatchSemaphore(value: 0)
        var statusCode: Int?
        var finalURL: URL?
        var succeeded = false
        var retryWithOriginal = false
        var abortedByClient = false
        var usedResolvedURL = false
        var expectedStart: Int64 = 0

        init(usedResolvedURL: Bool, expectedStart: Int64, isClosed: @escaping @Sendable () -> Bool, onChunk: @escaping @Sendable (Data) -> Bool) {
            self.usedResolvedURL = usedResolvedURL
            self.expectedStart = expectedStart
            self.isClosed = isClosed
            self.onChunk = onChunk
        }
    }

    private final class StreamingSessionDelegate: NSObject, URLSessionDataDelegate, @unchecked Sendable {
        private let lock = OSAllocatedUnfairLock(initialState: [Int: StreamingTaskContext]())

        func register(_ context: StreamingTaskContext, for taskID: Int) {
            lock.withLock { $0[taskID] = context }
        }

        func unregister(_ taskID: Int) -> StreamingTaskContext? {
            lock.withLock { $0.removeValue(forKey: taskID) }
        }

        private func lookup(_ taskID: Int) -> StreamingTaskContext? {
            lock.withLock { $0[taskID] }
        }

        func urlSession(
            _ session: URLSession,
            dataTask: URLSessionDataTask,
            didReceive response: URLResponse,
            completionHandler: @escaping @Sendable (URLSession.ResponseDisposition) -> Void
        ) {
            guard let ctx = lookup(dataTask.taskIdentifier) else {
                completionHandler(.allow)
                return
            }
            guard let http = response as? HTTPURLResponse else {
                completionHandler(.cancel)
                return
            }
            ctx.statusCode = http.statusCode
            ctx.finalURL = http.url
            if ctx.usedResolvedURL && (http.statusCode == 401 || http.statusCode == 403 || http.statusCode == 410) {
                ctx.retryWithOriginal = true
                completionHandler(.cancel)
                return
            }
            let valid = http.statusCode == 206 || (http.statusCode == 200 && ctx.expectedStart == 0)
            completionHandler(valid ? .allow : .cancel)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            guard let ctx = lookup(dataTask.taskIdentifier) else { return }
            if ctx.isClosed() || !ctx.onChunk(data) {
                ctx.abortedByClient = true
                dataTask.cancel()
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
            guard let ctx = unregister(task.taskIdentifier) else { return }
            if error == nil, let status = ctx.statusCode,
               status == 206 || (status == 200 && ctx.expectedStart == 0) {
                ctx.succeeded = true
            }
            ctx.semaphore.signal()
        }
    }

    private final class HttpBackend: UpstreamBackend, @unchecked Sendable {
        let originalURL: URL
        let headers: [String: String]
        let totalSize: Int64
        let session: URLSession
        let delegate: StreamingSessionDelegate
        private let resolvedLock: OSAllocatedUnfairLock<URL>

        init(
            originalURL: URL,
            initialResolvedURL: URL,
            headers: [String: String],
            totalSize: Int64,
            session: URLSession,
            delegate: StreamingSessionDelegate
        ) {
            self.originalURL = originalURL
            self.resolvedLock = OSAllocatedUnfairLock(initialState: initialResolvedURL)
            self.headers = headers
            self.totalSize = totalSize
            self.session = session
            self.delegate = delegate
        }

        func readExact(offset: Int64, length: Int) async throws -> Data {
            guard length > 0, offset >= 0, offset < totalSize else { return Data() }
            let end = min(offset + Int64(length) - 1, totalSize - 1)
            let expected = Int(end - offset + 1)
            return await withCheckedContinuation { continuation in
                DispatchQueue.global(qos: .userInitiated).async { [self] in
                    let collected = OSAllocatedUnfairLock(initialState: Data())
                    _ = self.streamRange(isoStart: offset, isoEnd: end, isClosed: { false }) { chunk in
                        collected.withLock { buffer -> Bool in
                            let remaining = expected - buffer.count
                            if remaining <= 0 { return false }
                            if chunk.count > remaining {
                                buffer.append(chunk.prefix(remaining))
                                return false
                            }
                            buffer.append(chunk)
                            return true
                        }
                    }
                    continuation.resume(returning: collected.withLock { $0 })
                }
            }
        }

        func streamRange(
            isoStart: Int64,
            isoEnd: Int64,
            isClosed: @escaping @Sendable () -> Bool,
            onChunk: @escaping @Sendable (Data) -> Bool
        ) -> Bool {
            for attempt in 0..<2 {
                if isClosed() { return false }
                let target = resolvedLock.withLock { $0 }
                let usedResolved = target != originalURL
                var req = URLRequest(url: target)
                req.httpMethod = "GET"
                req.cachePolicy = .reloadIgnoringLocalCacheData
                req.setValue("identity", forHTTPHeaderField: "Accept-Encoding")
                req.setValue("bytes=\(isoStart)-\(isoEnd)", forHTTPHeaderField: "Range")
                let effectiveHeaders = DirectRedirectCache.strippedCrossHostHeaders(headers, from: originalURL, to: target)
                for (k, v) in effectiveHeaders { req.setValue(v, forHTTPHeaderField: k) }

                let task = session.dataTask(with: req)
                let ctx = StreamingTaskContext(
                    usedResolvedURL: usedResolved,
                    expectedStart: isoStart,
                    isClosed: isClosed,
                    onChunk: onChunk
                )
                delegate.register(ctx, for: task.taskIdentifier)
                task.resume()
                ctx.semaphore.wait()

                if ctx.retryWithOriginal && attempt == 0 {
                    resolvedLock.withLock { if $0 == target { $0 = originalURL } }
                    DirectRedirectCache.shared.invalidate(originalURL: originalURL, headers: headers, targetURL: target)
                    continue
                }
                if let finalURL = ctx.finalURL, finalURL != originalURL,
                   let scheme = finalURL.scheme?.lowercased(), scheme == "http" || scheme == "https" {
                    resolvedLock.withLock { $0 = finalURL }
                    DirectRedirectCache.shared.remember(originalURL: originalURL, headers: headers, targetURL: finalURL)
                }
                return ctx.succeeded && !ctx.abortedByClient
            }
            return false
        }

        func close() {
            session.invalidateAndCancel()
        }
    }

    private final class LocalFileBackend: UpstreamBackend, @unchecked Sendable {
        let url: URL
        let totalSize: Int64

        init(url: URL, totalSize: Int64) {
            self.url = url
            self.totalSize = totalSize
        }

        func readExact(offset: Int64, length: Int) async throws -> Data {
            guard length > 0, offset >= 0, offset < totalSize else { return Data() }
            let handle = try FileHandle(forReadingFrom: url)
            defer { try? handle.close() }
            try handle.seek(toOffset: UInt64(offset))
            let toRead = Int(min(Int64(length), totalSize - offset))
            return try handle.read(upToCount: toRead) ?? Data()
        }

        func streamRange(
            isoStart: Int64,
            isoEnd: Int64,
            isClosed: @escaping @Sendable () -> Bool,
            onChunk: @escaping @Sendable (Data) -> Bool
        ) -> Bool {
            guard let handle = try? FileHandle(forReadingFrom: url) else { return false }
            defer { try? handle.close() }
            do {
                try handle.seek(toOffset: UInt64(isoStart))
                var remaining = isoEnd - isoStart + 1
                while remaining > 0 && !isClosed() {
                    let toRead = Int(min(remaining, 64 * 1024))
                    guard let chunk = try handle.read(upToCount: toRead), !chunk.isEmpty else { break }
                    if !onChunk(chunk) { return false }
                    remaining -= Int64(chunk.count)
                }
                return remaining == 0
            } catch {
                return false
            }
        }

        func close() {}
    }

    private actor BlockCachedSource: IsoRandomAccessSource {
        nonisolated let totalSize: Int64
        private let backend: any UpstreamBackend
        private let blockSize = 64 * 1024
        private let maxBlocks = 64
        private var cache: [Int64: Data] = [:]
        private var order: [Int64] = []

        init(backend: any UpstreamBackend) {
            self.backend = backend
            self.totalSize = backend.totalSize
        }

        func readAt(offset: Int64, length: Int) async throws -> Data {
            guard length > 0, offset >= 0, offset < totalSize else { return Data() }
            let clampedLen = Int(min(Int64(length), totalSize - offset))
            var result = Data()
            result.reserveCapacity(clampedLen)
            var cursor = offset
            var remaining = clampedLen

            while remaining > 0 {
                let blockIdx = cursor / Int64(blockSize)
                let blockOffset = Int(cursor % Int64(blockSize))
                let block: Data
                if let cached = cache[blockIdx] {
                    block = cached
                } else {
                    let fetched = try await backend.readExact(offset: blockIdx * Int64(blockSize), length: blockSize)
                    if !fetched.isEmpty {
                        cache[blockIdx] = fetched
                        order.append(blockIdx)
                        if order.count > maxBlocks, let oldest = order.first {
                            order.removeFirst()
                            cache.removeValue(forKey: oldest)
                        }
                    }
                    block = fetched
                }
                if blockOffset >= block.count { break }
                let copyLen = min(remaining, block.count - blockOffset)
                result.append(block[blockOffset..<(blockOffset + copyLen)])
                cursor += Int64(copyLen)
                remaining -= copyLen
            }
            return result
        }
    }
}
