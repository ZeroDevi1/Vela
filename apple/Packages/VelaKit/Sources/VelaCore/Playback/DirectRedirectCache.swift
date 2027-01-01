import Foundation
import os

/// 进程内共享的 302 直链目标地址缓存（面向 115 / 网盘挂载直放与 STRM）。
///
/// - 缓存键按规范化后的原始 URL（剔除 `DeviceId` / `PlaySessionId` / `api_key` 等会话参数）+ `User-Agent` 组合，
///   确保下一集预加载、并发 Range 缓存与 ISO 拆包代理之间共享同一条 302 结果，且不会把按 UA A 签发的 CDN 地址误用于 UA B。
/// - 遇到 `401 / 403 / 404 / 410` 或传输失败时由调用方立即失效并回退原始 URL 重走 302（或触发服务端挂载兜底）。
public final class DirectRedirectCache: @unchecked Sendable {
    public static let shared = DirectRedirectCache()
    /// 告知服务端本客户端支持在 302 跳转时应用 `X-Redirect-User-Agent`（例如 CloudDrive2 绑定的 115 CDN UA）。
    public static let acceptRedirectUAHeader = "X-Accept-Redirect-UA"
    public static let redirectUAHeader = "X-Redirect-User-Agent"

    public struct ResolvedTarget: Sendable, Equatable {
        public let url: URL
        public let overrideUserAgent: String?

        public init(url: URL, overrideUserAgent: String? = nil) {
            self.url = url
            self.overrideUserAgent = overrideUserAgent
        }
    }

    private static let ttlSeconds: TimeInterval = 600
    private static let maxEntries = 128
    private static let volatileQueryKeys: Set<String> = [
        "deviceid",
        "playsessionid",
        "api_key",
        "apikey"
    ]
    private static let authHeaderNames: Set<String> = [
        "authorization",
        "x-emby-authorization",
        "x-emby-token",
        "x-mediabrowser-token"
    ]

    private struct Key: Hashable, Sendable {
        let normalizedURL: String
        let userAgent: String
    }

    private struct Entry: Sendable {
        let targetURL: URL
        let overrideUserAgent: String?
        let expiresAt: TimeInterval
    }

    private final class NoRedirectDelegate: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        func urlSession(
            _ session: URLSession,
            task: URLSessionTask,
            willPerformHTTPRedirection response: HTTPURLResponse,
            newRequest request: URLRequest,
            completionHandler: @escaping @Sendable (URLRequest?) -> Void
        ) {
            completionHandler(nil)
        }
    }

    private let state = OSAllocatedUnfairLock(initialState: [Key: Entry]())

    public init() {}

    public func lookup(originalURL: URL, headers: [String: String]) -> URL? {
        lookupTarget(originalURL: originalURL, headers: headers)?.url
    }

    public func lookupTarget(originalURL: URL, headers: [String: String]) -> ResolvedTarget? {
        guard Self.isHttpURL(originalURL) else { return nil }
        let key = Self.makeKey(originalURL: originalURL, headers: headers)
        let now = ProcessInfo.processInfo.systemUptime
        return state.withLock { entries in
            guard let entry = entries[key] else { return nil }
            if entry.expiresAt > now {
                return ResolvedTarget(url: entry.targetURL, overrideUserAgent: entry.overrideUserAgent)
            }
            entries.removeValue(forKey: key)
            return nil
        }
    }

    public func remember(
        originalURL: URL,
        headers: [String: String],
        targetURL: URL,
        overrideUserAgent: String? = nil
    ) {
        guard Self.isHttpURL(originalURL), Self.isHttpURL(targetURL), targetURL != originalURL else { return }
        let key = Self.makeKey(originalURL: originalURL, headers: headers)
        let cleanedUA = overrideUserAgent?.trimmingCharacters(in: .whitespacesAndNewlines)
        let effectiveUA = cleanedUA?.isEmpty == false ? cleanedUA : nil
        let now = ProcessInfo.processInfo.systemUptime
        state.withLock { entries in
            if entries.count >= Self.maxEntries {
                entries = entries.filter { $0.value.expiresAt > now }
                if entries.count >= Self.maxEntries,
                   let oldestKey = entries.min(by: { $0.value.expiresAt < $1.value.expiresAt })?.key {
                    entries.removeValue(forKey: oldestKey)
                }
            }
            entries[key] = Entry(targetURL: targetURL, overrideUserAgent: effectiveUA, expiresAt: now + Self.ttlSeconds)
        }
    }

    public func invalidate(originalURL: URL, headers: [String: String], targetURL: URL? = nil) {
        guard Self.isHttpURL(originalURL) else { return }
        let key = Self.makeKey(originalURL: originalURL, headers: headers)
        state.withLock { entries in
            if let targetURL, entries[key]?.targetURL != targetURL {
                return
            }
            entries.removeValue(forKey: key)
        }
    }

    /// 跨 Host 跳转至第三方 CDN 时剥离媒体服务器鉴权头，防止凭据泄露或触发 CDN 拒绝。
    public static func strippedCrossHostHeaders(
        _ headers: [String: String],
        from originalURL: URL,
        to targetURL: URL
    ) -> [String: String] {
        guard !headers.isEmpty else { return headers }
        let sameHost = (originalURL.host ?? "").caseInsensitiveCompare(targetURL.host ?? "") == .orderedSame
        let samePort = originalURL.port == targetURL.port
        guard !sameHost || !samePort else { return headers }
        return headers.filter { !authHeaderNames.contains($0.key.lowercased()) }
    }

    /// 构造跳转目标的有效请求头：移除 `X-Accept-Redirect-UA`，跨主机剥离鉴权头，并在服务端要求时覆写 `User-Agent`。
    public static func applyHeaders(
        _ headers: [String: String],
        from originalURL: URL,
        to targetURL: URL,
        overrideUserAgent: String?
    ) -> [String: String] {
        var result = strippedCrossHostHeaders(headers, from: originalURL, to: targetURL)
            .filter { $0.key.caseInsensitiveCompare(acceptRedirectUAHeader) != .orderedSame }
        if let overrideUA = overrideUserAgent?.trimmingCharacters(in: .whitespacesAndNewlines), !overrideUA.isEmpty {
            result = result.filter { $0.key.caseInsensitiveCompare("User-Agent") != .orderedSame }
            result["User-Agent"] = overrideUA
        }
        return result
    }

    /// 轻量探测单跳 302（携带 `X-Accept-Redirect-UA: 1`），用于 KSPlayer 起播与下一集预热提前拿到 CDN 地址及目标 UA。
    public func probeDirectRedirect(
        originalURL: URL,
        headers: [String: String],
        timeout: TimeInterval = 3
    ) async -> ResolvedTarget? {
        guard Self.isHttpURL(originalURL) else { return nil }
        if let cached = lookupTarget(originalURL: originalURL, headers: headers) {
            return cached
        }
        var request = URLRequest(url: originalURL)
        request.httpMethod = "GET"
        request.cachePolicy = .reloadIgnoringLocalCacheData
        request.timeoutInterval = timeout
        for (key, value) in headers {
            request.setValue(value, forHTTPHeaderField: key)
        }
        request.setValue("1", forHTTPHeaderField: Self.acceptRedirectUAHeader)
        request.setValue("bytes=0-0", forHTTPHeaderField: "Range")
        request.setValue("identity", forHTTPHeaderField: "Accept-Encoding")

        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.timeoutIntervalForRequest = timeout
        config.timeoutIntervalForResource = timeout
        let delegate = NoRedirectDelegate()
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        defer { session.invalidateAndCancel() }

        // 只需要响应头。服务端忽略 Range 并返回整部影片时也不缓冲响应体。
        guard let (_, response) = try? await session.bytes(for: request),
              let http = response as? HTTPURLResponse,
              [301, 302, 303, 307, 308].contains(http.statusCode),
              let locationRaw = http.value(forHTTPHeaderField: "Location")?.trimmingCharacters(in: .whitespacesAndNewlines),
              !locationRaw.isEmpty,
              let targetURL = URL(string: locationRaw, relativeTo: originalURL)?.absoluteURL,
              Self.isHttpURL(targetURL),
              targetURL != originalURL else {
            return nil
        }

        let redirectUA = http.value(forHTTPHeaderField: Self.redirectUAHeader)?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let effectiveUA = redirectUA?.isEmpty == false ? redirectUA : nil
        remember(originalURL: originalURL, headers: headers, targetURL: targetURL, overrideUserAgent: effectiveUA)
        return ResolvedTarget(url: targetURL, overrideUserAgent: effectiveUA)
    }

    public static func userAgent(in headers: [String: String]) -> String {
        headers.first(where: { $0.key.caseInsensitiveCompare("User-Agent") == .orderedSame })?.value
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    }

    public static func normalizedKeyURL(_ url: URL) -> String {
        guard var components = URLComponents(url: url, resolvingAgainstBaseURL: false) else {
            return url.absoluteString
        }
        if let items = components.queryItems, !items.isEmpty {
            let filtered = items
                .filter { !volatileQueryKeys.contains($0.name.lowercased()) }
                .sorted { lhs, rhs in
                    let lName = lhs.name.lowercased()
                    let rName = rhs.name.lowercased()
                    if lName != rName { return lName < rName }
                    return (lhs.value ?? "") < (rhs.value ?? "")
                }
            components.queryItems = filtered.isEmpty ? nil : filtered
        }
        components.fragment = nil
        return components.string ?? url.absoluteString
    }

    private static func makeKey(originalURL: URL, headers: [String: String]) -> Key {
        Key(
            normalizedURL: normalizedKeyURL(originalURL),
            userAgent: userAgent(in: headers)
        )
    }

    private static func isHttpURL(_ url: URL) -> Bool {
        guard let scheme = url.scheme?.lowercased() else { return false }
        return scheme == "http" || scheme == "https"
    }
}
