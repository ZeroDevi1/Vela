import AVFoundation
import CoreMedia
import Foundation
import VelaCore
import VideoToolbox

/// 实测当前设备的 VideoToolbox（媒体引擎 / GPU）硬解能力、CPU 软解档位与 HDR 资格，而不是按型号查表或硬编码白名单。
///
/// 目标设备参考：iPhone 16 Pro（A18 Pro，AV1 硬解）、iPad Pro 11" 2022（M2，无 AV1 硬解 → 4K AV1 自动转码、1080p 可软解直连）、
/// MacBook Air M4（AV1 硬解）。
public enum PlaybackCapabilityProbe {
    public static func current() -> PlaybackCapabilities {
        // availableHDRModes 已在 iOS 26 弃用且 macOS 不可用。系统只给出整体 HDR 资格：
        // 当前支持 HDR 的 Apple 设备（A12+ / Apple 芯片）同时支持 HDR10 与杜比视界 Profile 5 / 8.x。
        let hdr = AVPlayer.eligibleForHDRPlayback
        let hwH264 = VTIsHardwareDecodeSupported(kCMVideoCodecType_H264)
        let hwHEVC = VTIsHardwareDecodeSupported(kCMVideoCodecType_HEVC)
        let hwAV1 = VTIsHardwareDecodeSupported(kCMVideoCodecType_AV1)
        let hwVP9 = VTIsHardwareDecodeSupported(kCMVideoCodecType_VP9)
        let hwMPEG2 = VTIsHardwareDecodeSupported(kCMVideoCodecType_MPEG2Video)
        let hwMPEG4 = VTIsHardwareDecodeSupported(kCMVideoCodecType_MPEG4Video)
        let hwProRes = VTIsHardwareDecodeSupported(kCMVideoCodecType_AppleProRes422)
        let cpuTier = detectCPUTier()

        let videoCodecs = buildVideoCodecs(
            hwH264: hwH264,
            hwHEVC: hwHEVC,
            hwVP9: hwVP9,
            hwAV1: hwAV1,
            hwMPEG2: hwMPEG2,
            hwMPEG4: hwMPEG4,
            hwProRes: hwProRes,
            cpuTier: cpuTier
        )

        return PlaybackCapabilities(
            supportsAV1: hwAV1,
            supportsHEVC: hwHEVC,
            supportsDolbyVision: hdr,
            supportsHDR10: hdr,
            videoCodecs: videoCodecs,
            cpuTier: cpuTier
        )
    }

    /// 结合 VideoToolbox 硬件解码与 CPU 算力档位动态构造视频编码直连清单与单编码分辨率上限。
    public static func buildVideoCodecs(
        hwH264: Bool,
        hwHEVC: Bool,
        hwVP9: Bool,
        hwAV1: Bool,
        hwMPEG2: Bool,
        hwMPEG4: Bool,
        hwProRes: Bool,
        cpuTier: CPUDecodeTier
    ) -> [VideoCodecCapability] {
        var list: [VideoCodecCapability] = [
            VideoCodecCapability(codec: "h264", hardwareAccelerated: hwH264, maxWidth: hwH264 ? nil : (cpuTier == .weak ? 1920 : 4096))
        ]

        func appendModern(_ codec: String, hw: Bool, standardCap: Int, strongCap: Int) {
            if hw {
                list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: true))
                return
            }
            switch cpuTier {
            case .weak:
                break
            case .standard:
                list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: standardCap))
            case .strong:
                list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: strongCap))
            }
        }

        appendModern("hevc", hw: hwHEVC, standardCap: 1920, strongCap: 3840)
        appendModern("vp9", hw: hwVP9, standardCap: 1920, strongCap: 3840)
        appendModern("av1", hw: hwAV1, standardCap: 1920, strongCap: 2560)

        let legacyCap: Int? = cpuTier == .weak ? 1920 : 3840
        list.append(VideoCodecCapability(codec: "mpeg4", hardwareAccelerated: hwMPEG4, maxWidth: hwMPEG4 ? nil : legacyCap))
        list.append(VideoCodecCapability(codec: "mpeg2video", hardwareAccelerated: hwMPEG2, maxWidth: hwMPEG2 ? nil : legacyCap))
        if hwProRes {
            list.append(VideoCodecCapability(codec: "prores", hardwareAccelerated: true))
        } else if cpuTier != .weak {
            list.append(VideoCodecCapability(codec: "prores", hardwareAccelerated: false, maxWidth: cpuTier == .strong ? 3840 : 1920))
        }

        for codec in ["mpeg1video", "vp8", "mjpeg", "flv1", "msmpeg4v3", "msmpeg4v2", "wmv2", "wmv1", "rv40", "rv30", "h263", "dvvideo"] {
            list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: legacyCap))
        }
        if cpuTier != .weak {
            for codec in ["vc1", "wmv3", "theora"] {
                list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: cpuTier == .strong ? 3840 : 1920))
            }
        }
        return list
    }

    private static func detectCPUTier() -> CPUDecodeTier {
        let cores = ProcessInfo.processInfo.activeProcessorCount
        let memoryGB = Double(ProcessInfo.processInfo.physicalMemory) / (1024 * 1024 * 1024)
        if cores <= 4 || memoryGB < 3.5 {
            return .weak
        }
        #if os(macOS)
        if cores >= 8 && memoryGB >= 14.0 {
            return .strong
        }
        #endif
        return .standard
    }
}
