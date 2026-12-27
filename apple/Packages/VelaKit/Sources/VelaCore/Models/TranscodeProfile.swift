import Foundation

/// 命名转码画质档位：与 Android 端 `TranscodeProfiles` 对齐，同时约束最大码率与最大分辨率，
/// 供设置页默认画质、播放器串流画质面板与离线下载画质选择共同复用。
public struct TranscodeProfile: Codable, Hashable, Identifiable, Sendable {
    /// 稳定存储键。其中 4 个兼容键（`original` / `high` / `medium` / `low`）沿用历史下载记录格式。
    public let id: String
    /// 完整展示名，例如 `"原画"`、`"1080p（12 Mbps）"`。
    public let label: String
    /// 分辨率分组名，例如 `"原画"`、`"4K"`、`"1080p"`、`"720p"`、`"480p"`、`"360p"`。
    public let resolutionLabel: String
    /// 右侧码率标签，例如 `"12 Mbps"`；原画为空串。
    public let bitrateLabel: String
    /// 码率上限（bit/s）；原画为 nil。
    public let maxBitrate: Int?
    /// 最大视频高度（像素）；原画为 nil。
    public let maxHeight: Int?

    public init(
        id: String,
        label: String,
        resolutionLabel: String,
        bitrateLabel: String,
        maxBitrate: Int?,
        maxHeight: Int?
    ) {
        self.id = id
        self.label = label
        self.resolutionLabel = resolutionLabel
        self.bitrateLabel = bitrateLabel
        self.maxBitrate = maxBitrate
        self.maxHeight = maxHeight
    }

    public var isOriginal: Bool { maxBitrate == nil && maxHeight == nil }

    /// 根据目标高度映射标准 16:9 宽度上限（与 Android `TranscodingHelpers.streamResolutionCap` 一致）。
    public var maxWidth: Int? {
        guard let height = maxHeight, height > 0 else { return nil }
        switch height {
        case 2160...: return 3840
        case 1080...: return 1920
        case 720...: return 1280
        case 480...: return 854
        default: return 640
        }
    }

    public static let original = TranscodeProfile(
        id: "original",
        label: "原画",
        resolutionLabel: "原画",
        bitrateLabel: "",
        maxBitrate: nil,
        maxHeight: nil
    )

    public static let p1080_8m = TranscodeProfile(
        id: "high",
        label: "1080p（8 Mbps）",
        resolutionLabel: "1080p",
        bitrateLabel: "8 Mbps",
        maxBitrate: 8_000_000,
        maxHeight: 1080
    )

    public static let p720_4m = TranscodeProfile(
        id: "medium",
        label: "720p（4 Mbps）",
        resolutionLabel: "720p",
        bitrateLabel: "4 Mbps",
        maxBitrate: 4_000_000,
        maxHeight: 720
    )

    public static let p480_1_5m = TranscodeProfile(
        id: "low",
        label: "480p（1.5 Mbps）",
        resolutionLabel: "480p",
        bitrateLabel: "1.5 Mbps",
        maxBitrate: 1_500_000,
        maxHeight: 480
    )

    /// 完整转码画质预设（对齐 Android 全部 29 档，并保留既有 480p 1.5 Mbps 兼容档位）。
    public static let presets: [TranscodeProfile] = [
        .original,

        make(id: "2160p-200m", resolution: "4K", mbps: 200, maxHeight: 2160),
        make(id: "2160p-160m", resolution: "4K", mbps: 160, maxHeight: 2160),
        make(id: "2160p-140m", resolution: "4K", mbps: 140, maxHeight: 2160),
        make(id: "2160p-120m", resolution: "4K", mbps: 120, maxHeight: 2160),
        make(id: "2160p-100m", resolution: "4K", mbps: 100, maxHeight: 2160),
        make(id: "2160p-80m", resolution: "4K", mbps: 80, maxHeight: 2160),
        make(id: "2160p-60m", resolution: "4K", mbps: 60, maxHeight: 2160),
        make(id: "2160p-40m", resolution: "4K", mbps: 40, maxHeight: 2160),

        make(id: "1080p-60m", resolution: "1080p", mbps: 60, maxHeight: 1080),
        make(id: "1080p-50m", resolution: "1080p", mbps: 50, maxHeight: 1080),
        make(id: "1080p-40m", resolution: "1080p", mbps: 40, maxHeight: 1080),
        make(id: "1080p-30m", resolution: "1080p", mbps: 30, maxHeight: 1080),
        make(id: "1080p-25m", resolution: "1080p", mbps: 25, maxHeight: 1080),
        make(id: "1080p-15m", resolution: "1080p", mbps: 15, maxHeight: 1080),
        make(id: "1080p-12m", resolution: "1080p", mbps: 12, maxHeight: 1080),
        make(id: "1080p-10m", resolution: "1080p", mbps: 10, maxHeight: 1080),
        .p1080_8m,
        make(id: "1080p-6m", resolution: "1080p", mbps: 6, maxHeight: 1080),
        make(id: "1080p-5m", resolution: "1080p", mbps: 5, maxHeight: 1080),
        make(id: "1080p-4m", resolution: "1080p", mbps: 4, maxHeight: 1080),

        .p720_4m,
        make(id: "720p-3m", resolution: "720p", mbps: 3, maxHeight: 720),
        make(id: "720p-2m", resolution: "720p", mbps: 2, maxHeight: 720),
        make(id: "720p-1.5m", resolution: "720p", bitrate: 1_500_000, bitrateLabel: "1.5 Mbps", maxHeight: 720),
        make(id: "720p-1m", resolution: "720p", mbps: 1, maxHeight: 720),

        make(id: "480p-3m", resolution: "480p", mbps: 3, maxHeight: 480),
        make(id: "480p-2m", resolution: "480p", mbps: 2, maxHeight: 480),
        .p480_1_5m,
        make(id: "480p-1m", resolution: "480p", mbps: 1, maxHeight: 480),

        make(id: "360p-1m", resolution: "360p", mbps: 1, maxHeight: 360)
    ]

    private static let byID: [String: TranscodeProfile] = Dictionary(uniqueKeysWithValues: presets.map { ($0.id, $0) })

    private static let aliases: [String: TranscodeProfile] = [
        "1080p-8m": .p1080_8m,
        "720p-4m": .p720_4m,
        "480p-1.5m": .p480_1_5m,
        "Original": .original
    ]

    /// 按存储键或展示标签查找预设；找不到时回退原画。
    public static func resolve(_ raw: String?) -> TranscodeProfile {
        guard let key = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !key.isEmpty else {
            return .original
        }
        if let direct = byID[key] ?? aliases[key] { return direct }
        if let lower = byID[key.lowercased()] ?? aliases[key.lowercased()] { return lower }
        if let byLabel = presets.first(where: { $0.label.caseInsensitiveCompare(key) == .orderedSame }) {
            return byLabel
        }
        return .original
    }

    /// 播放器串流画质列表：按当前片源视频高度过滤高于原片的分辨率档位，同时始终保留「原画」与当前已选档位。
    public static func streamingOptions(sourceHeight: Int?, current: TranscodeProfile? = nil) -> [TranscodeProfile] {
        guard let sourceHeight, sourceHeight > 0 else { return presets }
        return presets.filter { profile in
            if profile.isOriginal || profile == current { return true }
            guard let maxHeight = profile.maxHeight else { return true }
            return maxHeight <= sourceHeight
        }
    }

    /// 按分辨率分组（不含「原画」），供下载与分层选择器使用；可选按片源高度与码率过滤无效档位。
    public static func resolutionGroups(sourceHeight: Int? = nil, sourceBitrate: Int? = nil) -> [TranscodeResolutionGroup] {
        let heights = [2160, 1080, 720, 480, 360]
        return heights.compactMap { height in
            if let sourceHeight, sourceHeight > 0, height > sourceHeight { return nil }
            let matched = presets.filter { profile in
                guard profile.maxHeight == height else { return false }
                if let sourceBitrate, sourceBitrate > 0, let bitrate = profile.maxBitrate, bitrate > sourceBitrate {
                    return false
                }
                return true
            }
            guard !matched.isEmpty else { return nil }
            return TranscodeResolutionGroup(
                maxHeight: height,
                label: matched[0].resolutionLabel,
                profiles: matched
            )
        }
    }

    private static func make(id: String, resolution: String, mbps: Int, maxHeight: Int) -> TranscodeProfile {
        let bitrateLabel = "\(mbps) Mbps"
        return TranscodeProfile(
            id: id,
            label: "\(resolution)（\(bitrateLabel)）",
            resolutionLabel: resolution,
            bitrateLabel: bitrateLabel,
            maxBitrate: mbps * 1_000_000,
            maxHeight: maxHeight
        )
    }

    private static func make(id: String, resolution: String, bitrate: Int, bitrateLabel: String, maxHeight: Int) -> TranscodeProfile {
        TranscodeProfile(
            id: id,
            label: "\(resolution)（\(bitrateLabel)）",
            resolutionLabel: resolution,
            bitrateLabel: bitrateLabel,
            maxBitrate: bitrate,
            maxHeight: maxHeight
        )
    }
}

/// 按目标分辨率归类的转码画质分组（4K / 1080p / 720p / 480p / 360p）。
public struct TranscodeResolutionGroup: Hashable, Identifiable, Sendable {
    public let maxHeight: Int
    public let label: String
    public let profiles: [TranscodeProfile]

    public var id: Int { maxHeight }
}

/// 音频转码模式（与 Android `AudioTranscodeMode` 对齐）。
public enum AudioTranscodeMode: String, Codable, CaseIterable, Identifiable, Sendable {
    /// 遵循本机音频设置（「原生多声道音频」与「杜比全景声」）。
    case auto = "auto"
    /// 2 声道 AAC，兼容性最佳。
    case stereo = "stereo"
    /// 6 声道 E-AC3 环绕声。
    case surround51 = "5.1"
    /// 最高 8 声道原样音频，不重新编码。
    case passthrough = "passthrough"

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .auto: "自动"
        case .stereo: "立体声"
        case .surround51: "5.1 环绕声"
        case .passthrough: "直通"
        }
    }

    public var summary: String {
        switch self {
        case .auto: "由服务器按本机音频设置决定"
        case .stereo: "2 声道 AAC，兼容性最佳"
        case .surround51: "6 声道 E-AC3 环绕声"
        case .passthrough: "原样音频输出，不重新编码"
        }
    }

    public var channelBadge: String {
        switch self {
        case .auto: "自动"
        case .stereo: "2.0"
        case .surround51: "5.1"
        case .passthrough: "7.1"
        }
    }

    /// 显式声道上限；`.auto` 返回 nil，交由设备能力与多声道开关决定。
    public var explicitMaxChannels: Int? {
        switch self {
        case .auto: nil
        case .stereo: 2
        case .surround51: 6
        case .passthrough: 8
        }
    }
}
