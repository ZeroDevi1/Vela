import Foundation
import Observation

/// 查询 GitHub Releases 最新 `apple-v*` 发行版，对比当前应用版本（与 Android 应用内检查更新语义一致）。
@MainActor
@Observable
final class AppUpdateChecker {
    enum State: Equatable {
        case idle
        case checking
        case upToDate(current: String)
        case available(latest: String, url: URL)
        case failed(String)
    }

    private(set) var state: State = .idle

    func check() async {
        guard state != .checking else { return }
        state = .checking
        let current = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
        guard let endpoint = URL(string: "https://api.github.com/repos/ZeroDevi1/Vela/releases?per_page=15") else {
            state = .failed("无效的更新地址")
            return
        }
        var request = URLRequest(url: endpoint, timeoutInterval: 12)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        do {
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
                state = .failed("无法获取发行列表")
                return
            }
            let releases = try JSONDecoder().decode([GitHubRelease].self, from: data)
            guard let latest = releases.first(where: { !$0.draft && !$0.prerelease && $0.tagName.hasPrefix("apple-v") }),
                  let releaseURL = URL(string: latest.htmlURL) else {
                state = .upToDate(current: current)
                return
            }
            let remoteVersion = String(latest.tagName.dropFirst("apple-v".count))
            if Self.isNewer(remoteVersion, than: current) {
                state = .available(latest: remoteVersion, url: releaseURL)
            } else {
                state = .upToDate(current: current)
            }
        } catch is CancellationError {
            state = .idle
        } catch {
            state = .failed(error.localizedDescription)
        }
    }

    static func isNewer(_ remote: String, than local: String) -> Bool {
        let lhs = parseParts(remote)
        let rhs = parseParts(local)
        let count = max(lhs.count, rhs.count)
        for index in 0..<count {
            let a = index < lhs.count ? lhs[index] : 0
            let b = index < rhs.count ? rhs[index] : 0
            if a != b { return a > b }
        }
        return false
    }

    private static func parseParts(_ version: String) -> [Int] {
        version
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .split(separator: "-")
            .first?
            .split(separator: ".")
            .map { Int($0) ?? 0 } ?? []
    }

    private struct GitHubRelease: Decodable {
        let tagName: String
        let htmlURL: String
        let draft: Bool
        let prerelease: Bool

        enum CodingKeys: String, CodingKey {
            case tagName = "tag_name"
            case htmlURL = "html_url"
            case draft
            case prerelease
        }
    }
}
