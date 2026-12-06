import Foundation

/// 弱网自适应防锯齿蓄水缓冲策略。
///
/// 正常网络保持 2–4 秒快速恢复；一旦网络流在播放中途（非起播、非手动拖动）反复触发缓冲停顿，
/// 按卡顿频次与实测带宽缺口动态拉高 `preferredForwardBufferDuration`，一次性蓄足连续观看余量，
/// 避免高码率 VR / 蓝光视频陷入「播几秒转圈几秒」的锯齿卡顿循环；并在持续流畅播放后逐步回落。
/// 同时严格受 `packetBufferByteLimit` 约束，避免低内存设备因蓄水过高触发 Jetsam OOM。
struct WeakNetworkBufferPolicy: Sendable {
    private(set) var baseRebufferDuration: TimeInterval = 2
    private(set) var currentRebufferDuration: TimeInterval = 2
    private(set) var maxSafeRebufferDuration: TimeInterval = 20
    private(set) var bitrate: Int = 40_000_000
    private(set) var isHeavyStream = false

    private var stallTimestamps: [TimeInterval] = []
    private var lastStallAt: TimeInterval?
    private var lastRelaxAt: TimeInterval?

    private static let stallWindow: TimeInterval = 180
    private static let relaxAfterSmoothSeconds: TimeInterval = 90
    private static let relaxInterval: TimeInterval = 60

    var recentStallCount: Int { stallTimestamps.count }
    var isElevated: Bool { currentRebufferDuration > baseRebufferDuration + 0.5 }

    mutating func reset(
        baseRebufferDuration: TimeInterval,
        maxBufferDuration: TimeInterval,
        bitrate: Int?,
        packetBufferByteLimit: Int,
        isVR: Bool
    ) {
        let effectiveBitrate = bitrate.flatMap { $0 > 0 ? $0 : nil } ?? PlayerPreferences.assumedBitrate
        self.bitrate = effectiveBitrate
        self.isHeavyStream = effectiveBitrate >= 40_000_000 || isVR
        self.baseRebufferDuration = max(1, baseRebufferDuration)
        self.currentRebufferDuration = self.baseRebufferDuration

        let hardCeiling: TimeInterval = isHeavyStream ? 18 : 12
        var cap = maxBufferDuration > 0 ? min(maxBufferDuration, hardCeiling) : hardCeiling
        if packetBufferByteLimit > 0 {
            let bytesPerSecond = Double(max(effectiveBitrate, 1_000_000)) / 8.0
            // 留出 35% 内存包队列余量，避免提高恢复门槛后触发内存上限或 Jetsam。
            let memorySafeSeconds = Double(packetBufferByteLimit) * 0.65 / bytesPerSecond
            cap = min(cap, max(self.baseRebufferDuration, memorySafeSeconds))
        }
        self.maxSafeRebufferDuration = max(self.baseRebufferDuration, cap)
        self.stallTimestamps.removeAll()
        self.lastStallAt = nil
        self.lastRelaxAt = nil
    }

    /// 播放中途发生缓冲停顿：返回更新后的目标恢复缓冲时长（秒）。
    mutating func recordMidPlaybackStall(at now: TimeInterval, throughput: Double?) -> TimeInterval {
        stallTimestamps.removeAll { now - $0 > Self.stallWindow }
        stallTimestamps.append(now)
        lastStallAt = now

        let count = stallTimestamps.count
        let ladderTarget: TimeInterval
        if isHeavyStream {
            switch count {
            case 1: ladderTarget = 6
            case 2: ladderTarget = 10
            case 3: ladderTarget = 14
            default: ladderTarget = 18
            }
        } else if bitrate >= 15_000_000 {
            switch count {
            case 1: ladderTarget = 5
            case 2: ladderTarget = 8
            default: ladderTarget = 12
            }
        } else {
            switch count {
            case 1: ladderTarget = 4
            case 2: ladderTarget = 7
            default: ladderTarget = 10
            }
        }

        var target = max(baseRebufferDuration, ladderTarget)
        // 若已知实时下载速度显著低于片源码率，温和追加少量余量（最多 +3s），避免首次卡顿就一步跳到 20+ 秒干等。
        if let throughput, throughput > 100_000, throughput < Double(bitrate) * 0.85 {
            let deficitRatio = Double(bitrate) / throughput
            let extra = min(3.0, max(1.0, (deficitRatio - 1.0) * 1.5))
            target = max(target, ladderTarget + extra)
        }

        currentRebufferDuration = min(maxSafeRebufferDuration, max(currentRebufferDuration, target))
        return currentRebufferDuration
    }

    /// 持续流畅播放且缓冲充裕时逐步回落门槛，恢复快网下的快速响应。
    mutating func recordSmoothPlayback(at now: TimeInterval, ahead: TimeInterval) -> TimeInterval? {
        guard isElevated, let lastStallAt, now - lastStallAt >= Self.relaxAfterSmoothSeconds else { return nil }
        if let lastRelaxAt, now - lastRelaxAt < Self.relaxInterval { return nil }
        guard ahead >= currentRebufferDuration * 1.5 else { return nil }

        let next = max(baseRebufferDuration, (currentRebufferDuration * 0.65).rounded())
        guard next < currentRebufferDuration - 0.5 else { return nil }
        currentRebufferDuration = next
        self.lastRelaxAt = now
        if !isElevated {
            stallTimestamps.removeAll()
        }
        return next
    }
}
