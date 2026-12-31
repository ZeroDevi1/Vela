import Foundation
import os

/// 进程内共享的 302 直链目标地址缓存（面向 115 / 网盘挂载直放与 STRM）。
///
/// - 缓存键按规范化后的原始 URL（剔除 `DeviceId` / `PlaySessionId` / `api_key` 等会话参数）+ `User-Agent` 组合，
///   确保下一集预加载、并发 Range 缓存与 ISO 拆包代理之间共享同一条 302 结果，且不会把按 UA A 签发的 CDN 地址误用于 UA B。
/// - 遇到 `401 / 403 / 404 / 410` 或传输失败时由调用方立即失效并回退原始 URL 重走 302（或触发服务端挂载兜底）。
public final class DirectRedirectCache: @unchecked Sendable {
    public static let shared = DirectRedirectCache()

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
        let expiresAt: TimeInterval
    }

    private let state = OSAllocatedUnfairLock(initialState: [Key: Entry]())

    public init() {}

    public func lookup(originalURL: URL, headers: [String: String]) -> URL? {
        guard Self.isHttpURL(originalURL) else { return nil }
        let key = Self.makeKey(originalURL: originalURL, headers: headers)
        let now = ProcessInfo.processInfo.systemUptime
        return state.withLock { entries in
            guard let entry = entries[key] else { return nil }
            if entry.expiresAt > now {
                return entry.targetURL
            }
            entries.removeValue(forKey: key)
            return nil
        }
    }

    public func remember(originalURL: URL, headers: [String: String], targetURL: URL) {
        guard Self.isHttpURL(originalURL), Self.isHttpURL(targetURL), targetURL != originalURL else { return }
        let key = Self.makeKey(originalURL: originalURL, headers: headers)
        let now = ProcessInfo.processInfo.systemUptime
        state.withLock { entries in
            if entries.count >= Self.maxEntries {
                entries = entries.filter { $0.value.expiresAt > now }
                if entries.count >= Self.maxEntries,
                   let oldestKey = entries.min(by: { $0.value.expiresAt < $1.value.expiresAt })?.key {
                    entries.removeValue(forKey: oldestKey)
                }
            }
            entries[key] = Entry(targetURL: targetURL, expiresAt: now + Self.ttlSeconds)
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
