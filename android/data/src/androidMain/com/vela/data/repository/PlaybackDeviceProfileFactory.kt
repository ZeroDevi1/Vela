package com.vela.data.repository

import com.vela.data.model.AudioTranscodeMode
import com.vela.data.model.CodecProfile
import com.vela.data.model.DeviceProfile
import com.vela.data.model.DirectPlayProfile
import com.vela.data.model.ProfileCondition
import com.vela.data.model.SubtitleProfile
import com.vela.data.model.TranscodingProfile

internal object PlaybackDeviceProfileFactory {
    private const val DIRECT_PLAY_VIDEO_CONTAINERS =
        "mp4,m4v,mkv,webm,ts,m2ts,mts,vob,mpg,mpeg,mov,avi,wmv,asf,flv,f4v,3gp,mxf,ogv,rmvb"
    private const val DIRECT_PLAY_AUDIO_CODECS =
        "aac,aac_latm,mp3,mp2,mp1,ac3,eac3,dts,dts-hd,dtshd,dca,flac,opus,vorbis,truehd,mlp,pcm,pcm_s16le,pcm_s24le,pcm_s32le,pcm_u8,pcm_bluray,pcm_dvd,alac,wma,wmav2,wmapro,ape,tta,wv,amr_nb,amr_wb"

    /**
     * 按本机实测解码能力判断源文件能否直放（与服务端直放判定同口径：容器 + 音视频编码 + 单编码分辨率上限）。
     * 服务端的 VideoCodecNotSupported 可能来自"转码时能否复制视频流"的评估，不代表直放不支持，
     * 因此码率超限回退直放前用本地口径复核。[container] 可为逗号列表（如 Jellyfin 的 "mov,mp4,m4a"）。
     */
    fun supportsVideoDirectPlay(
        container: String?,
        videoCodec: String?,
        audioCodec: String?,
        videoWidth: Int? = null,
        capabilities: DeviceDecodeCapabilities = DeviceDecodeCapabilityProbe.current()
    ): Boolean {
        val containers = tokens(container)
        if (containers.isEmpty() || containers.none { it in tokens(DIRECT_PLAY_VIDEO_CONTAINERS) }) return false
        if (!capabilities.supportsDirectPlay(videoCodec = videoCodec, videoWidth = videoWidth)) return false
        val audio = audioCodec?.trim()?.lowercase()
        return audio.isNullOrEmpty() || audio in tokens(DIRECT_PLAY_AUDIO_CODECS)
    }

    private fun tokens(value: String?): Set<String> {
        return value.orEmpty().split(',').map { it.trim().lowercase() }.filter { it.isNotEmpty() }.toSet()
    }

    /**
     * 根据本机 CPU/GPU 实测解码能力动态生成发给服务器的 DeviceProfile：
     * - DirectPlayProfiles 的视频编码清单不再写死白名单，而是由 [capabilities] 动态生成；
     * - 每个带有硬件或软件宽度上限的编码会写入按 Codec 生效的 `CodecProfile`（`Width ≤ 上限`），超限流自动交由服务器转码；
     * - @param maxVideoWidth 全局视频宽度上限；非 null 时额外声明全局 `Width ≤ 上限`（如 8K VR 的「服务器转码为 4K」）。
     */
    fun create(
        maxStreamingBitrate: Long? = null,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        maxVideoWidth: Int? = null,
        capabilities: DeviceDecodeCapabilities = DeviceDecodeCapabilityProbe.current()
    ): DeviceProfile {
        val bitrate = maxStreamingBitrate?.takeIf { it > 0L }
        val maxAudioChannels = audioTranscodeMode.maxAudioChannels
        val videoTranscodeAudioCodecs = videoTranscodeAudioCodecs(audioTranscodeMode)
        val directPlayVideoCodecs = capabilities.videoCodecs
            .joinToString(",") { it.codec }
            .ifBlank { "h264" }
        val mp4TranscodeVideoCodec = if (capabilities.supportsHardwareHevc()) "hevc,h264" else "h264"
        val codecProfiles = buildCodecProfiles(capabilities, maxVideoWidth)

        return DeviceProfile(
            name = "Vela Android",
            maxStreamingBitrate = bitrate,
            maxStaticBitrate = bitrate,
            supportedMediaTypes = "Video,Audio",
            directPlayProfiles = listOf(
                DirectPlayProfile(
                    type = "Video",
                    container = DIRECT_PLAY_VIDEO_CONTAINERS,
                    videoCodec = directPlayVideoCodecs,
                    audioCodec = DIRECT_PLAY_AUDIO_CODECS
                ),
                DirectPlayProfile(
                    type = "Audio",
                    container = "mp3,m4a,aac,ogg,flac,wav,webm,mka",
                    audioCodec = "aac,mp3,ac3,eac3,dts,flac,opus,vorbis,truehd,pcm"
                )
            ),
            transcodingProfiles = listOf(
                TranscodingProfile(
                    type = "Video",
                    context = "Streaming",
                    protocol = "hls",
                    container = "ts",
                    videoCodec = "h264",
                    audioCodec = videoTranscodeAudioCodecs,
                    enableSubtitlesInManifest = true,
                    maxAudioChannels = maxAudioChannels
                ),
                TranscodingProfile(
                    type = "Video",
                    context = "Streaming",
                    protocol = "hls",
                    container = "mp4",
                    videoCodec = mp4TranscodeVideoCodec,
                    audioCodec = videoTranscodeAudioCodecs,
                    enableSubtitlesInManifest = true,
                    maxAudioChannels = maxAudioChannels
                ),
                TranscodingProfile(
                    type = "Audio",
                    context = "Streaming",
                    protocol = "http",
                    container = "mp3",
                    audioCodec = "mp3",
                    maxAudioChannels = "2"
                )
            ),
            subtitleProfiles = subtitleProfiles(),
            codecProfiles = codecProfiles.takeIf { it.isNotEmpty() }
        )
    }

    private fun buildCodecProfiles(
        capabilities: DeviceDecodeCapabilities,
        globalMaxVideoWidth: Int?
    ): List<CodecProfile> {
        val globalWidth = globalMaxVideoWidth?.takeIf { it > 0 }
        return buildList {
            if (globalWidth != null) {
                add(
                    CodecProfile(
                        type = "Video",
                        conditions = listOf(
                            ProfileCondition(condition = "LessThanEqual", property = "Width", value = globalWidth.toString())
                        )
                    )
                )
            }
            for (codecCap in capabilities.videoCodecs) {
                val conditions = mutableListOf<ProfileCondition>()
                val limit = codecCap.maxWidth?.takeIf { it > 0 }
                if (limit != null && (globalWidth == null || globalWidth > limit)) {
                    conditions.add(
                        ProfileCondition(condition = "LessThanEqual", property = "Width", value = limit.toString())
                    )
                }
                // 低端 SoC 且硬解仅支持 8-bit（如老旧 HEVC/VP9 8-bit 硬解）时，限制 10-bit 蓝光由服务端转码，避免回退 CPU 软解严重掉帧。
                if (
                    capabilities.hardwareProbed &&
                    capabilities.cpuTier == CpuDecodeTier.WEAK &&
                    codecCap.hardwareAccelerated &&
                    !codecCap.supports10Bit &&
                    (codecCap.codec == "hevc" || codecCap.codec == "vp9")
                ) {
                    conditions.add(
                        ProfileCondition(condition = "LessThanEqual", property = "VideoBitDepth", value = "8")
                    )
                }
                if (conditions.isNotEmpty()) {
                    add(
                        CodecProfile(
                            type = "Video",
                            codec = codecCap.codec,
                            conditions = conditions
                        )
                    )
                }
            }
        }
    }

    private fun videoTranscodeAudioCodecs(audioTranscodeMode: AudioTranscodeMode): String {
        return when (audioTranscodeMode) {
            AudioTranscodeMode.STEREO -> "aac"
            AudioTranscodeMode.SURROUND_5_1 -> "eac3"
            AudioTranscodeMode.PASSTHROUGH -> "ac3,eac3"
            else -> "aac,mp3,ac3,eac3"
        }
    }

    private fun subtitleProfiles(): List<SubtitleProfile> {
        val textFormats = listOf(
            "webvtt",
            "vtt",
            "srt",
            "subrip",
            "ttml",
            "ass",
            "ssa",
            "microdvd",
            "mov_text",
            "mpl2",
            "pjs",
            "realtext",
            "scc",
            "smi",
            "stl",
            "sub",
            "subviewer",
            "text",
            "vplayer",
            "xsub"
        )
        val imageFormats = listOf(
            "dvdsub",
            "idx",
            "pgs",
            "pgssub",
            "teletext",
            "vobsub"
        )

        return buildList {
            textFormats.forEach { format ->
                // MPV 可直接读取容器内文本轨；ASS/SSA 只声明 Embed，避免服务端优先抽取后丢失字体/时间基准。
                add(SubtitleProfile(format = format, method = "Embed"))
                if (format != "ass" && format != "ssa") {
                    add(SubtitleProfile(format = format, method = "External"))
                }
            }
            imageFormats.forEach { format ->
                add(SubtitleProfile(format = format, method = "Embed"))
                add(SubtitleProfile(format = format, method = "Encode"))
            }
        }
    }
}
