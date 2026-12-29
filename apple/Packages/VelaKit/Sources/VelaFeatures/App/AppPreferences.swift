import Foundation
import Observation
import SwiftUI
import VelaNetwork

/// 通用与系统配置（外观模式、网络超时、仅 Wi-Fi 下载），与 Android 端「通用 / 存储」语义对齐。
@MainActor
@Observable
public final class AppPreferences {
    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored var onWifiOnlyChanged: ((Bool) -> Void)?

    public enum AppearanceMode: String, CaseIterable, Sendable {
        case system
        case light
        case dark

        public var title: String {
            switch self {
            case .system: "跟随系统"
            case .light: "浅色"
            case .dark: "深色"
            }
        }

        public var colorScheme: ColorScheme? {
            switch self {
            case .system: nil
            case .light: .light
            case .dark: .dark
            }
        }
    }

    public static let timeoutOptions: [Int] = [15, 20, 30, 60, 120]

    public var appearance: AppearanceMode {
        didSet { defaults.set(appearance.rawValue, forKey: "app.appearance") }
    }

    public var wifiOnlyDownloads: Bool {
        didSet {
            defaults.set(wifiOnlyDownloads, forKey: "app.downloads.wifiOnly")
            onWifiOnlyChanged?(wifiOnlyDownloads)
        }
    }

    public var requestTimeoutSeconds: Int {
        didSet {
            let clamped = max(5, requestTimeoutSeconds)
            defaults.set(clamped, forKey: "app.network.requestTimeoutSeconds")
            HTTPClient.defaultRequestTimeout = TimeInterval(clamped)
        }
    }

    /// 移动端隐私模式：当前为私密服务器时，在多任务后台切换界面显示空白保护页，默认开启。
    public var privacyModeEnabled: Bool {
        didSet {
            defaults.set(privacyModeEnabled, forKey: "app.privacy.backgroundShield")
        }
    }

    public init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let rawAppearance = defaults.string(forKey: "app.appearance")
        appearance = rawAppearance.flatMap(AppearanceMode.init(rawValue:)) ?? .system
        wifiOnlyDownloads = defaults.object(forKey: "app.downloads.wifiOnly") as? Bool ?? false
        let storedTimeout = defaults.integer(forKey: "app.network.requestTimeoutSeconds")
        let resolvedTimeout = storedTimeout > 0 ? storedTimeout : 20
        requestTimeoutSeconds = resolvedTimeout
        HTTPClient.defaultRequestTimeout = TimeInterval(resolvedTimeout)
        privacyModeEnabled = defaults.object(forKey: "app.privacy.backgroundShield") as? Bool ?? true
    }
}
