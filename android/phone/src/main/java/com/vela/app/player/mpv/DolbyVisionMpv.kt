package com.vela.app.player.mpv

import com.vela.data.model.MediaStream
import com.vela.player.preferences.PlayerPreferences

/**
 * MPV 杜比视界选项与片源识别。亮度增强只改 DV 片；DV7→8.1 是解码期 filter，非 DV 片应被忽略。
 */
internal object DolbyVisionMpv {
    const val DV7_TO_DV81_VF = "format=dolbyvision=yes"
    const val DV7_TO_DV81_VD_LAVC = "enable_dovi=1"
    const val BRIGHTNESS_BOOST = "1.5"
    const val BRIGHTNESS_NEUTRAL = "1.0"

    private val EXO_FRIENDLY_CONTAINERS = setOf(
        "mp4",
        "mov",
        "m4v",
        "mkv",
        "matroska",
        "webm",
        "ts",
        "mpegts",
        "m2ts"
    )

    private val EXO_UNFRIENDLY_AUDIO_CODECS = setOf(
        "truehd",
        "dts",
        "dca",
        "mlp"
    )

    private val EXO_UNFRIENDLY_SUBTITLE_CODECS = setOf(
        "ass",
        "ssa",
        "pgs",
        "pgssub",
        "hdmv_pgs_subtitle",
        "dvdsub",
        "dvd_subtitle",
        "vobsub",
        "dvbsub",
        "dvb_subtitle",
        "xsub"
    )

    data class DecodeOptions(
        val vf: String,
        val vdLavcO: String,
        val playbackPath: String
    )

    data class RuntimeOptions(
        val hdrComputePeak: String,
        val toneMappingMaxBoost: String,
        val playbackPath: String
    )

    fun decodeOptions(
        convertDv7ToDv81: Boolean,
        deviceSupportsDolbyVision: Boolean
    ): DecodeOptions {
        val path = if (deviceSupportsDolbyVision) {
            if (convertDv7ToDv81) "dv-native+dv7-to-dv81" else "dv-native"
        } else {
            if (convertDv7ToDv81) "hdr10-or-sdr-fallback+dv7-to-dv81" else "hdr10-or-sdr-fallback"
        }
        return DecodeOptions(
            vf = if (convertDv7ToDv81) DV7_TO_DV81_VF else "",
            vdLavcO = if (convertDv7ToDv81) DV7_TO_DV81_VD_LAVC else "",
            playbackPath = path
        )
    }

    fun runtimeOptions(
        isDolbyVisionContent: Boolean,
        brightnessEnhancement: Boolean,
        dynamicPeakEnabled: Boolean
    ): RuntimeOptions {
        return if (isDolbyVisionContent) {
            RuntimeOptions(
                hdrComputePeak = if (brightnessEnhancement) "yes" else "no",
                toneMappingMaxBoost = if (brightnessEnhancement) BRIGHTNESS_BOOST else BRIGHTNESS_NEUTRAL,
                playbackPath = if (brightnessEnhancement) "dv-brightness-on" else "dv-brightness-off"
            )
        } else {
            RuntimeOptions(
                hdrComputePeak = if (dynamicPeakEnabled) "yes" else "no",
                toneMappingMaxBoost = BRIGHTNESS_NEUTRAL,
                playbackPath = "non-dv"
            )
        }
    }

    fun isDolbyVisionStream(mediaStreams: List<MediaStream>?): Boolean {
        val video = videoStream(mediaStreams) ?: return false
        return isDolbyVisionVideo(video)
    }

    /**
     * 杜比视界 Profile 5（以及服务端未给 profile 且无 HDR10/HLG 兼容层声明的 DV 片源）使用 IPTPQc2 色彩空间。
     * Android 零拷贝 `hwdec=mediacodec` 会经由 SurfaceTexture 按常规 BT.2020 YCbCr 采样导致整屏绿紫，
     * 必须在 MPV 中配合 `vo=gpu-next` 与 `hwdec=mediacodec-copy` 将原始平面和 RPU 交给 libplacebo 重塑。
     */
    fun needsDolbyVisionCopyPath(mediaStreams: List<MediaStream>?): Boolean {
        val video = videoStream(mediaStreams) ?: return false
        if (!isDolbyVisionVideo(video)) return false
        val profile = video.dvProfile
        if (profile == 5) return true
        if (profile != null) return false
        if (video.dvBlSignalCompatibilityId in setOf(1, 2, 4)) return false

        val rangeType = video.videoRangeType?.lowercase().orEmpty()
        if (
            rangeType.contains("hdr10") ||
            rangeType.contains("hlg") ||
            rangeType.contains("sdr")
        ) {
            return false
        }
        val transfer = video.colorTransfer?.lowercase().orEmpty()
        if (
            transfer.contains("2084") ||
            transfer.contains("smpte2084") ||
            transfer.contains("pq") ||
            transfer.contains("hlg") ||
            transfer.contains("arib-std-b67")
        ) {
            return false
        }
        return true
    }

    /**
     * 方案 B：设备同时具备杜比视界屏幕与硬件 DV 解码器，且当前片源的容器/音轨/字幕无需 MPV 专属能力时，
     * 自动优先使用 ExoPlayer 原生零拷贝硬解杜比视界；不满足条件或用户主动切回 MPV 时由方案 A 兜底。
     */
    fun shouldAutoPreferExoPlayer(
        forcedPlayerEngine: String?,
        currentEngine: String,
        deviceSupportsDolbyVision: Boolean,
        hasHardwareDolbyVisionDecoder: Boolean,
        mediaStreams: List<MediaStream>?,
        container: String?,
        selectedAudioStream: MediaStream?,
        selectedSubtitleStream: MediaStream?,
        isTranscode: Boolean,
        isOpticalDisc: Boolean,
        isVr: Boolean
    ): Boolean {
        if (forcedPlayerEngine != null) return false
        if (currentEngine != PlayerPreferences.PLAYER_ENGINE_MPV) return false
        if (!deviceSupportsDolbyVision || !hasHardwareDolbyVisionDecoder) return false
        if (isTranscode || isOpticalDisc || isVr) return false
        if (!isDolbyVisionStream(mediaStreams)) return false

        val normalizedContainer = container?.trim()?.lowercase().orEmpty()
        if (normalizedContainer.isNotEmpty()) {
            val containerTokens = normalizedContainer.split(',').map { it.trim() }.filter { it.isNotEmpty() }
            if (containerTokens.isNotEmpty() && containerTokens.none { it in EXO_FRIENDLY_CONTAINERS }) {
                return false
            }
        }

        val audioCodec = selectedAudioStream?.codec?.trim()?.lowercase().orEmpty()
        if (audioCodec.isNotEmpty() && EXO_UNFRIENDLY_AUDIO_CODECS.any { audioCodec.contains(it) }) {
            return false
        }

        val subtitleCodec = selectedSubtitleStream?.codec?.trim()?.lowercase().orEmpty()
        if (subtitleCodec.isNotEmpty() && EXO_UNFRIENDLY_SUBTITLE_CODECS.any { subtitleCodec.contains(it) }) {
            return false
        }
        return true
    }

    fun isDolbyVisionTrack(
        codec: String?,
        format: String?,
        doviFlag: String?,
        colorMatrix: String? = null
    ): Boolean {
        return containsDolbyToken(codec) ||
            containsDolbyToken(format) ||
            doviFlag.equals("yes", ignoreCase = true) ||
            containsDolbyToken(doviFlag) ||
            isDolbyVisionColorMatrix(colorMatrix)
    }

    fun isDolbyVisionColorMatrix(colorMatrix: String?): Boolean {
        val token = colorMatrix?.lowercase().orEmpty()
        if (token.isBlank()) return false
        return token.contains("dolby") ||
            token.contains("dovi") ||
            token.contains("ipt")
    }

    private fun videoStream(mediaStreams: List<MediaStream>?): MediaStream? {
        return mediaStreams.orEmpty().firstOrNull { stream ->
            stream.type.equals("Video", ignoreCase = true)
        }
    }

    private fun isDolbyVisionVideo(video: MediaStream): Boolean {
        if (video.dvProfile != null || video.rpuPresentFlag == 1) return true
        return containsDolbyToken(video.videoRange) ||
            containsDolbyToken(video.videoRangeType) ||
            containsDolbyToken(video.codec) ||
            containsDolbyToken(video.codecTag) ||
            isDolbyVisionColorMatrix(video.colorSpace)
    }

    private fun containsDolbyToken(value: String?): Boolean {
        val token = value?.lowercase().orEmpty()
        if (token.isBlank()) return false
        return token.contains("dovi") ||
            token.contains("dvhe") ||
            token.contains("dvh1") ||
            token.contains("dolby")
    }
}
