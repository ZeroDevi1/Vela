import Foundation
import Observation
import SwiftUI
#if canImport(UIKit)
import UIKit
#elseif canImport(AppKit)
import AppKit
#endif

/// 查询 GitHub Releases 最新 `apple-v*` 正式发行版，对比当前应用版本并在发现更新时提示用户复制安装包链接（不执行应用内下载或外部跳转）。
@MainActor
@Observable
public final class AppUpdateChecker {
    public struct Release: Identifiable, Equatable, Sendable {
        public var id: String { tagName }
        public let tagName: String
        public let version: String
        public let notes: String
        public let releaseURL: URL
        public let ipaURL: URL?
        public let dmgURL: URL?

        public init(
            tagName: String,
            version: String,
            notes: String,
            releaseURL: URL,
            ipaURL: URL?,
            dmgURL: URL?
        ) {
            self.tagName = tagName
            self.version = version
            self.notes = notes
            self.releaseURL = releaseURL
            self.ipaURL = ipaURL
            self.dmgURL = dmgURL
        }
    }

    public enum State: Equatable, Sendable {
        case idle
        case checking
        case upToDate(current: String)
        case available(Release)
        case failed(String)
    }

    private nonisolated static let tagPrefix = "apple-v"
    private static let endpoint = URL(string: "https://api.github.com/repos/ZeroDevi1/Vela/releases?per_page=100")!
    private static let ignoredVersionKey = "vela.update.ignoredVersion"

    public private(set) var state: State = .idle
    /// 启动静默检查发现未忽略的新版本时赋值，供根视图弹出更新提示。
    public var launchPromptRelease: Release?

    @ObservationIgnored private var hasCheckedOnLaunch = false

    public init() {}

    public var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
    }

    /// 每次进程启动仅静默检查一次；若发现新版且未被用户忽略，触发根视图更新提示。
    public func checkOnLaunchIfNeeded() async {
        guard !hasCheckedOnLaunch else { return }
        hasCheckedOnLaunch = true
        await check(manual: false)
    }

    public func check(manual: Bool = true) async {
        guard state != .checking else { return }
        state = .checking
        let current = currentVersion
        var request = URLRequest(url: Self.endpoint, timeoutInterval: 12)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("Vela-Apple/\(current)", forHTTPHeaderField: "User-Agent")
        do {
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
                state = manual ? .failed("无法获取发行列表") : .idle
                return
            }
            let releases = try JSONDecoder().decode([GitHubRelease].self, from: data)
            guard let latest = Self.selectLatestAppleRelease(from: releases) else {
                state = .upToDate(current: current)
                return
            }
            if Self.isNewer(latest.version, than: current) {
                state = .available(latest)
                if !manual && !isVersionIgnored(latest.version) {
                    launchPromptRelease = latest
                }
            } else {
                state = .upToDate(current: current)
            }
        } catch is CancellationError {
            state = .idle
        } catch {
            state = manual ? .failed(error.localizedDescription) : .idle
        }
    }

    public func ignoreVersion(_ version: String) {
        UserDefaults.standard.set(version, forKey: Self.ignoredVersionKey)
        if launchPromptRelease?.version == version {
            launchPromptRelease = nil
        }
    }

    public func dismissLaunchPrompt() {
        launchPromptRelease = nil
    }

    private func isVersionIgnored(_ version: String) -> Bool {
        UserDefaults.standard.string(forKey: Self.ignoredVersionKey) == version
    }

    public nonisolated static func isNewer(_ remote: String, than local: String) -> Bool {
        compareVersions(remote, local) > 0
    }

    public nonisolated static func compareVersions(_ left: String, _ right: String) -> Int {
        let lhs = parseParts(left)
        let rhs = parseParts(right)
        let count = max(lhs.count, rhs.count)
        for index in 0..<count {
            let a = index < lhs.count ? lhs[index] : 0
            let b = index < rhs.count ? rhs[index] : 0
            if a != b { return a < b ? -1 : 1 }
        }
        return 0
    }

    private nonisolated static func selectLatestAppleRelease(from releases: [GitHubRelease]) -> Release? {
        var best: Release?
        for item in releases {
            guard !item.draft, !item.prerelease else { continue }
            let trimmedTag = item.tagName.trimmingCharacters(in: .whitespacesAndNewlines)
            guard trimmedTag.lowercased().hasPrefix(tagPrefix) else { continue }
            guard let releaseURL = URL(string: item.htmlURL) else { continue }
            let assets = item.assets ?? []
            if !assets.isEmpty && !assets.contains(where: isAppleAsset) {
                continue
            }
            let version = String(trimmedTag.dropFirst(tagPrefix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
            guard !version.isEmpty else { continue }

            let ipaURL = assets.first { $0.name.lowercased().hasSuffix(".ipa") }.flatMap { URL(string: $0.browserDownloadURL) }
            let dmgURL = assets.first { $0.name.lowercased().hasSuffix(".dmg") }.flatMap { URL(string: $0.browserDownloadURL) }
            let candidate = Release(
                tagName: trimmedTag,
                version: version,
                notes: (item.body ?? "").trimmingCharacters(in: .whitespacesAndNewlines),
                releaseURL: releaseURL,
                ipaURL: ipaURL,
                dmgURL: dmgURL
            )
            if let currentBest = best {
                if compareVersions(candidate.version, currentBest.version) > 0 {
                    best = candidate
                }
            } else {
                best = candidate
            }
        }
        return best
    }

    private nonisolated static func isAppleAsset(_ asset: GitHubAsset) -> Bool {
        let lower = asset.name.lowercased()
        return lower.hasSuffix(".ipa") || lower.hasSuffix(".dmg")
    }

    private nonisolated static func parseParts(_ version: String) -> [Int] {
        var trimmed = version.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.hasPrefix("v") || trimmed.hasPrefix("V") {
            trimmed.removeFirst()
        }
        let core = trimmed.split(whereSeparator: { $0 == "-" || $0 == "+" }).first ?? ""
        return core
            .split(separator: ".")
            .map { Int($0.prefix(while: \.isNumber)) ?? 0 }
    }

    private struct GitHubRelease: Decodable {
        let tagName: String
        let htmlURL: String
        let body: String?
        let draft: Bool
        let prerelease: Bool
        let assets: [GitHubAsset]?

        enum CodingKeys: String, CodingKey {
            case tagName = "tag_name"
            case htmlURL = "html_url"
            case body
            case draft
            case prerelease
            case assets
        }
    }

    private struct GitHubAsset: Decodable {
        let name: String
        let browserDownloadURL: String

        enum CodingKeys: String, CodingKey {
            case name
            case browserDownloadURL = "browser_download_url"
        }
    }
}

/// Apple 端新版本提示弹窗：只展示版本信息、更新说明与单一安装包链接供一键复制，不执行应用内下载或外部跳转。
struct AppUpdatePromptSheet: View {
    let release: AppUpdateChecker.Release
    let currentVersion: String
    let onIgnore: () -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var copiedLink = false

    private var downloadURL: URL {
        #if os(iOS)
        release.ipaURL ?? release.releaseURL
        #else
        release.dmgURL ?? release.ipaURL ?? release.releaseURL
        #endif
    }

    private var copyButtonTitle: String {
        #if os(iOS)
        copiedLink ? "已复制 IPA 链接" : "复制 IPA 链接"
        #else
        if release.dmgURL != nil {
            return copiedLink ? "已复制安装包链接" : "复制安装包链接"
        }
        return copiedLink ? "已复制 IPA 链接" : "复制 IPA 链接"
        #endif
    }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    HStack(spacing: 14) {
                        Image(systemName: "arrow.down.circle.fill")
                            .font(.system(size: 36))
                            .foregroundStyle(.tint)
                        VStack(alignment: .leading, spacing: 3) {
                            Text("发现新版本 v\(release.version)")
                                .font(.title3.weight(.semibold))
                            Text("当前版本 v\(currentVersion)")
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                        }
                    }

                    Text(installGuidanceText)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                    if !release.notes.isEmpty {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("更新说明")
                                .font(.headline)
                            Text(release.notes)
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(12)
                                .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 12))
                        }
                    }

                    VStack(alignment: .leading, spacing: 10) {
                        Text(downloadURL.absoluteString)
                            .font(.caption.monospaced())
                            .foregroundStyle(.secondary)
                            .textSelection(.enabled)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(12)
                            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 12))

                        Button {
                            copyToClipboard(downloadURL.absoluteString)
                            copiedLink = true
                        } label: {
                            Label(copyButtonTitle, systemImage: copiedLink ? "checkmark" : "doc.on.doc")
                                .frame(maxWidth: .infinity)
                        }
                        .buttonStyle(.borderedProminent)
                        .controlSize(.large)
                    }

                    HStack {
                        Spacer()
                        Button("忽略此版本") {
                            onIgnore()
                            dismiss()
                        }
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .buttonStyle(.plain)
                        Spacer()
                    }
                    .padding(.top, 2)
                }
                .padding(20)
            }
            .navigationTitle("软件更新")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("稍后再说") { dismiss() }
                }
            }
        }
        #if os(iOS)
        .presentationDetents([.medium, .large])
        .presentationDragIndicator(.visible)
        #else
        .frame(minWidth: 420, idealWidth: 460, minHeight: 320, idealHeight: 440)
        #endif
    }

    private var installGuidanceText: String {
        #if os(iOS)
        "应用内不直接下载安装包。复制下方 IPA 链接后，可粘贴到签名工具中自行下载安装。"
        #else
        "应用内不直接下载安装包。复制下方安装包链接后，可自行下载更新。"
        #endif
    }

    private func copyToClipboard(_ text: String) {
        #if canImport(UIKit)
        UIPasteboard.general.string = text
        #elseif canImport(AppKit)
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        #endif
    }
}
