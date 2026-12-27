import Foundation
import VelaCore

/// 发给服务器的播放能力声明，服务器据此决定直放、转封装（remux）还是转码。
///
/// 面向 AVPlayer：只声明 Apple 原生可解封装的容器；MKV 等交给服务器转封装为 HLS fMP4，
/// 视频流原样复制，不损失 HDR / 杜比视界元数据。KSPlayer 内核直接请求原文件，不依赖此声明。
public struct DeviceProfile: Encodable, Sendable {
    struct DirectPlayProfile: Encodable, Sendable {
        var container: String
        var type: String
        var videoCodec: String?
        var audioCodec: String?

        enum CodingKeys: String, CodingKey {
            case container = "Container", type = "Type", videoCodec = "VideoCodec", audioCodec = "AudioCodec"
        }
    }

    struct TranscodingProfile: Encodable, Sendable {
        var container: String
        var type: String
        var videoCodec: String
        var audioCodec: String
        var context: String
        var `protocol`: String
        var maxAudioChannels: String
        var minSegments: Int
        var breakOnNonKeyFrames: Bool

        enum CodingKeys: String, CodingKey {
            case container = "Container", type = "Type", videoCodec = "VideoCodec", audioCodec = "AudioCodec"
            case context = "Context", `protocol` = "Protocol", maxAudioChannels = "MaxAudioChannels"
            case minSegments = "MinSegments", breakOnNonKeyFrames = "BreakOnNonKeyFrames"
        }
    }

    /// 编解码条件：不满足时服务器不直放 / 不复制视频流，并在转码时按条件缩放（如 `Width` ≤ 上限）。
    struct CodecProfile: Encodable, Sendable {
        struct Condition: Encodable, Sendable {
            var condition: String
            var property: String
            var value: String
            var isRequired: Bool

            enum CodingKeys: String, CodingKey {
                case condition = "Condition", property = "Property", value = "Value", isRequired = "IsRequired"
            }
        }

        var type: String
        var codec: String?
        var conditions: [Condition]

        enum CodingKeys: String, CodingKey { case type = "Type", codec = "Codec", conditions = "Conditions" }
    }

    struct SubtitleProfile: Encodable, Sendable {
        var format: String
        var method: String

        enum CodingKeys: String, CodingKey { case format = "Format", method = "Method" }
    }

    var name: String
    var maxStreamingBitrate: Int
    var maxStaticBitrate: Int
    var directPlayProfiles: [DirectPlayProfile]
    var transcodingProfiles: [TranscodingProfile]
    var subtitleProfiles: [SubtitleProfile]
    var codecProfiles: [CodecProfile] = []

    enum CodingKeys: String, CodingKey {
        case name = "Name"
        case maxStreamingBitrate = "MaxStreamingBitrate"
        case maxStaticBitrate = "MaxStaticBitrate"
        case directPlayProfiles = "DirectPlayProfiles"
        case transcodingProfiles = "TranscodingProfiles"
        case subtitleProfiles = "SubtitleProfiles"
        case codecProfiles = "CodecProfiles"
        case containerProfiles = "ContainerProfiles"
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(name, forKey: .name)
        try c.encode(maxStreamingBitrate, forKey: .maxStreamingBitrate)
        try c.encode(maxStaticBitrate, forKey: .maxStaticBitrate)
        try c.encode(directPlayProfiles, forKey: .directPlayProfiles)
        try c.encode(transcodingProfiles, forKey: .transcodingProfiles)
        try c.encode(subtitleProfiles, forKey: .subtitleProfiles)
        try c.encode(codecProfiles, forKey: .codecProfiles)
        try c.encode([String](), forKey: .containerProfiles)
    }

    /// 发给服务器的能力声明对应哪个内核。
    public enum Kind: Sendable {
        /// 系统内核：只直放 Apple 原生容器，其余由服务器转封装为 HLS。
        case avFoundation
        /// KSPlayer：FFmpeg 解封装，MKV 等直接播放原文件，内嵌字幕由播放器从视频流读取。
        case ksPlayer
    }

    public static func make(_ kind: Kind, _ caps: PlaybackCapabilities) -> DeviceProfile {
        switch kind {
        case .avFoundation: avFoundation(caps)
        case .ksPlayer: ksPlayer(caps)
        }
    }

    /// KSPlayer 能力：按本机实测 VideoToolbox 硬解与 CPU 软解能力动态决定直连视频编码与分辨率上限，超限自动转码。
    /// 文本字幕声明 Embed（播放器边播边从视频流读取，不让服务器读完整个文件去提取）与 External（外挂字幕文件）。
    /// 内嵌 PGS 由本地位图层渲染，其余图形字幕保留服务器烧录。
    public static func ksPlayer(_ caps: PlaybackCapabilities) -> DeviceProfile {
        var profile = avFoundation(caps)
        let resolvedCodecs = resolveKSPlayerVideoCodecs(caps)
        let videoCodecList = resolvedCodecs.map(\.codec).joined(separator: ",")
        profile.name = "Vela KSPlayer"
        profile.directPlayProfiles = [
            DirectPlayProfile(
                container: "mp4,m4v,mov,mkv,webm,ts,m2ts,mts,vob,mpg,mpeg,avi,wmv,asf,flv,f4v,3gp,mxf,ogv,rmvb",
                type: "Video",
                videoCodec: videoCodecList,
                // Emby 按具体 PCM 编码匹配；补全 24/32-bit 蓝光 LPCM、MLP、DTS-HD、MP2、LATM 等避免蓝光音轨误触发转码。
                audioCodec: "aac,aac_latm,mp3,mp2,mp1,ac3,eac3,dts,dts-hd,dtshd,dca,flac,opus,vorbis,truehd,mlp,pcm,pcm_s16le,pcm_s24le,pcm_s32le,pcm_u8,pcm_bluray,pcm_dvd,alac,wma,wmav2,wmapro,ape,tta,wv,amr_nb,amr_wb"
            )
        ]
        let textFormats = ["srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "ttml", "sub", "smi", "microdvd"]
        profile.subtitleProfiles = textFormats.flatMap {
            [SubtitleProfile(format: $0, method: "Embed"), SubtitleProfile(format: $0, method: "External")]
        } + ["pgs", "pgssub", "hdmv_pgs_subtitle"].map { SubtitleProfile(format: $0, method: "Embed") }
            + ["pgs", "pgssub", "hdmv_pgs_subtitle", "dvdsub", "vobsub"].map { SubtitleProfile(format: $0, method: "Encode") }
        profile.codecProfiles = buildCodecProfiles(
            codecs: resolvedCodecs,
            globalMaxWidth: caps.maxVideoWidth,
            globalMaxHeight: caps.maxVideoHeight
        )
        return profile
    }

    /// AVPlayer 原生能力。
    public static func avFoundation(_ caps: PlaybackCapabilities) -> DeviceProfile {
        let videoCodecs = resolveAVFoundationVideoCodecs(caps)
        let video = videoCodecs.map(\.codec).joined(separator: ",")
        let audio = caps.supportsEAC3 ? "aac,ac3,eac3,alac,flac,mp3,opus" : "aac,ac3,alac,flac,mp3,opus"
        let supportsHEVC = videoCodecs.contains { $0.codec == "hevc" }
        let transcodeAudioCodec = transcodingAudioCodecs(for: caps)
        let transcodeMaxAudioChannels = caps.audioTranscodeMode.explicitMaxChannels ?? caps.maxAudioChannels

        return DeviceProfile(
            name: "Vela AVFoundation",
            maxStreamingBitrate: caps.maxStreamingBitrate,
            maxStaticBitrate: caps.maxStreamingBitrate,
            directPlayProfiles: [
                DirectPlayProfile(container: "mp4,m4v,mov", type: "Video", videoCodec: video, audioCodec: audio)
            ],
            transcodingProfiles: [
                // fMP4 分片才能承载 HEVC / 杜比视界；TS 分片在 AVPlayer 上不支持 HEVC 的 DV。
                TranscodingProfile(
                    container: "mp4",
                    type: "Video",
                    videoCodec: supportsHEVC ? "hevc,h264" : "h264",
                    audioCodec: transcodeAudioCodec,
                    context: "Streaming",
                    protocol: "hls",
                    maxAudioChannels: String(transcodeMaxAudioChannels),
                    minSegments: 3,
                    breakOnNonKeyFrames: true
                )
            ],
            // 文本字幕全部声明为 External：由客户端拉取 WebVTT 自行渲染，直放与转码通用，且不会因字幕触发转码。
            // 图形字幕（PGS / VobSub）不声明，用户选择时服务器会烧录进画面。
            subtitleProfiles: ["vtt", "webvtt", "srt", "subrip", "ass", "ssa", "mov_text", "ttml", "sub"].map {
                SubtitleProfile(format: $0, method: "External")
            },
            codecProfiles: buildCodecProfiles(
                codecs: videoCodecs,
                globalMaxWidth: caps.maxVideoWidth,
                globalMaxHeight: caps.maxVideoHeight
            )
        )
    }

    private static func transcodingAudioCodecs(for caps: PlaybackCapabilities) -> String {
        switch caps.audioTranscodeMode {
        case .stereo: "aac"
        case .surround51: "eac3,ac3,aac"
        case .passthrough: "ac3,eac3,aac"
        case .auto: caps.supportsEAC3 ? "aac,ac3,eac3,alac,flac" : "aac,ac3,alac,flac"
        }
    }

    private static func resolveKSPlayerVideoCodecs(_ caps: PlaybackCapabilities) -> [VideoCodecCapability] {
        if let probed = caps.videoCodecs, !probed.isEmpty { return probed }

        let modernSWCap: Int? = switch caps.cpuTier {
        case .weak: nil
        case .standard: 1920
        case .strong: 3840
        }
        var list: [VideoCodecCapability] = [VideoCodecCapability(codec: "h264", hardwareAccelerated: true)]
        if caps.supportsHEVC {
            list.append(VideoCodecCapability(codec: "hevc", hardwareAccelerated: true))
        } else if let cap = modernSWCap {
            list.append(VideoCodecCapability(codec: "hevc", hardwareAccelerated: false, maxWidth: cap))
        }
        if caps.supportsAV1 {
            list.append(VideoCodecCapability(codec: "av1", hardwareAccelerated: true))
        } else if let cap = modernSWCap {
            list.append(VideoCodecCapability(codec: "av1", hardwareAccelerated: false, maxWidth: min(cap, 2560)))
        }
        list.append(VideoCodecCapability(codec: "vp9", hardwareAccelerated: false, maxWidth: modernSWCap ?? 1920))
        let legacyCap: Int? = caps.cpuTier == .weak ? 1920 : 3840
        for codec in ["mpeg4", "mpeg2video", "mpeg1video", "vp8", "mjpeg", "flv1"] {
            list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: legacyCap))
        }
        if caps.cpuTier != .weak {
            for codec in ["vc1", "wmv3", "theora", "prores"] {
                list.append(VideoCodecCapability(codec: codec, hardwareAccelerated: false, maxWidth: 3840))
            }
        }
        return list
    }

    private static func resolveAVFoundationVideoCodecs(_ caps: PlaybackCapabilities) -> [VideoCodecCapability] {
        if let probed = caps.videoCodecs, !probed.isEmpty {
            let compatible = probed.filter {
                $0.hardwareAccelerated && ($0.codec == "h264" || $0.codec == "hevc" || $0.codec == "av1")
            }
            if !compatible.isEmpty { return compatible }
        }
        var list = [VideoCodecCapability(codec: "h264", hardwareAccelerated: true)]
        if caps.supportsHEVC { list.append(VideoCodecCapability(codec: "hevc", hardwareAccelerated: true)) }
        if caps.supportsAV1 { list.append(VideoCodecCapability(codec: "av1", hardwareAccelerated: true)) }
        return list
    }

    private static func buildCodecProfiles(
        codecs: [VideoCodecCapability],
        globalMaxWidth: Int?,
        globalMaxHeight: Int? = nil
    ) -> [CodecProfile] {
        var profiles: [CodecProfile] = []
        var globalConditions: [CodecProfile.Condition] = []
        if let width = globalMaxWidth, width > 0 {
            globalConditions.append(
                CodecProfile.Condition(condition: "LessThanEqual", property: "Width", value: String(width), isRequired: true)
            )
        }
        if let height = globalMaxHeight, height > 0 {
            globalConditions.append(
                CodecProfile.Condition(condition: "LessThanEqual", property: "Height", value: String(height), isRequired: true)
            )
        }
        if !globalConditions.isEmpty {
            profiles.append(CodecProfile(type: "Video", codec: nil, conditions: globalConditions))
        }
        for cap in codecs {
            guard let width = cap.maxWidth, width > 0 else { continue }
            if let global = globalMaxWidth, global > 0, global <= width { continue }
            profiles.append(
                CodecProfile(type: "Video", codec: cap.codec, conditions: [
                    CodecProfile.Condition(condition: "LessThanEqual", property: "Width", value: String(width), isRequired: true)
                ])
            )
        }
        return profiles
    }
}
