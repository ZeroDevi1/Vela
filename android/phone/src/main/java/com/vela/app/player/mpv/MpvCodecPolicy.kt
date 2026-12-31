package com.vela.app.player.mpv

import android.app.ActivityManager
import android.content.Context
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import com.vela.data.model.MediaStream
import com.vela.player.preferences.PlayerPreferences

/**
 * MPV 解码器能力探测、不规则编码前置识别与解码队列/线程策略。
 */
internal object MpvCodecPolicy {
    private const val DEFAULT_HARDWARE_CODECS = "h264,hevc,mpeg4,mpeg2video,vp8,vp9,av1"
    private const val LOW_MEMORY_THRESHOLD_BYTES = 4L * 1024L * 1024L * 1024L
    private const val FULL_HD_MAX_PIXELS = 1920L * 1080L
    private const val HD_MAX_PIXELS = 1280L * 720L
    private const val H264_STANDARD_MAX_REF_FRAMES = 16
    private const val H264_HIGH_REF_FRAMES = 8

    private val UNSUPPORTED_PROFILE_TOKENS = listOf(
        "rext",
        "scc",
        "screen",
        "cavlc",
        "multiview",
        "scalable"
    )

    private val LEGACY_ASP_TAG_TOKENS = listOf(
        "xvid",
        "divx",
        "dx50",
        "div3",
        "mp4v"
    )

    private val LEGACY_ASP_PROFILE_TOKENS = listOf(
        "advanced simple",
        "asp",
        "gmc",
        "qpel"
    )

    private val CANDIDATE_CODEC_MIMES = listOf(
        "h264" to MediaFormat.MIMETYPE_VIDEO_AVC,
        "hevc" to MediaFormat.MIMETYPE_VIDEO_HEVC,
        "mpeg4" to MediaFormat.MIMETYPE_VIDEO_MPEG4,
        "mpeg2video" to MediaFormat.MIMETYPE_VIDEO_MPEG2,
        "vp8" to MediaFormat.MIMETYPE_VIDEO_VP8,
        "vp9" to MediaFormat.MIMETYPE_VIDEO_VP9,
        "av1" to "video/av01"
    )

    private val SOFTWARE_CODEC_NAME_PREFIXES = listOf(
        "omx.google.",
        "c2.android.",
        "omx.ffmpeg."
    )

    private val deviceHardwareVideoMimes: Set<String> by lazy {
        queryDeviceHardwareVideoMimes()
    }

    data class VideoQueueConfig(
        val enabled: Boolean,
        val maxSecs: String,
        val maxSamples: String,
        val maxBytes: String
    )

    /**
     * 按设备真实硬件解码器过滤 `hwdec-codecs`，避免无硬解格式落入低效的软解 MediaCodec 包装。
     */
    fun resolveHardwareCodecs(supportedHardwareMimes: Set<String>? = null): String {
        val mimes = supportedHardwareMimes ?: deviceHardwareVideoMimes
        if (mimes.isEmpty()) return DEFAULT_HARDWARE_CODECS
        val resolved = CANDIDATE_CODEC_MIMES
            .filter { (_, mime) -> mime in mimes }
            .joinToString(",") { (codec, _) -> codec }
        return resolved.ifBlank { DEFAULT_HARDWARE_CODECS }
    }

    /** 设备是否具备硬件杜比视界解码器（`video/dolby-vision`），用于方案 B 自动路由到 ExoPlayer。 */
    fun hasHardwareDolbyVisionDecoder(supportedHardwareMimes: Set<String>? = null): Boolean {
        val mimes = supportedHardwareMimes ?: deviceHardwareVideoMimes
        return MediaFormat.MIMETYPE_VIDEO_DOLBY_VISION.lowercase() in mimes
    }

    /**
     * 前置识别移动端硬解不支持或极易花屏/卡死的非标准编码格式，直接走原生软解避免硬解探测失败抖动。
     */
    fun requiresNativeSoftwareDecode(mediaStreams: List<MediaStream>?): Boolean {
        val video = videoStream(mediaStreams) ?: return false
        val codec = video.codec?.lowercase().orEmpty()
        val codecTag = video.codecTag?.lowercase().orEmpty()
        val profile = video.profile?.lowercase().orEmpty()
        val pixelFormat = video.pixelFormat?.lowercase().orEmpty()
        val width = video.width
        val height = video.height

        val isH264 = codec.contains("h264") || codec.contains("avc")
        if (isH264 && ((video.bitDepth ?: 0) >= 10 || profile.contains("10") || hasTenBitOrHigherPixelFormat(pixelFormat))) {
            return true
        }
        if (hasUnsupportedChromaSubsampling(profile) || hasUnsupportedChromaSubsampling(pixelFormat)) {
            return true
        }
        if ((video.bitDepth ?: 0) >= 12 || hasTwelveBitOrHigherPixelFormat(pixelFormat)) {
            return true
        }
        if (UNSUPPORTED_PROFILE_TOKENS.any { profile.contains(it) }) {
            return true
        }
        if ((width != null && width > 0 && width % 2 != 0) || (height != null && height > 0 && height % 2 != 0)) {
            return true
        }
        if (video.isInterlaced == true && isWithinFullHd(width, height)) {
            return true
        }
        if (isH264) {
            val refs = video.refFrames ?: 0
            if (refs > H264_STANDARD_MAX_REF_FRAMES) return true
            if (width != null && height != null && width > 0 && height > 0) {
                val pixels = width.toLong() * height.toLong()
                if (pixels > HD_MAX_PIXELS && pixels <= FULL_HD_MAX_PIXELS && refs > H264_HIGH_REF_FRAMES) {
                    return true
                }
            }
        }
        val isMpeg4Asp = codec.contains("mpeg4") || codec.contains("divx") || codec.contains("xvid")
        if (
            isMpeg4Asp &&
            isWithinFullHd(width, height) &&
            (LEGACY_ASP_TAG_TOKENS.any { codecTag.contains(it) || codec.contains(it) } ||
                LEGACY_ASP_PROFILE_TOKENS.any { profile.contains(it) })
        ) {
            return true
        }
        return false
    }

    /**
     * 针对服务端未给出详细轨道元数据（如 STRM / 裸直链）的片源，在 mpv 探测出真实参数后判定是否需直切软解。
     */
    fun requiresNativeSoftwareDecodeRuntime(
        pixelFormat: String?,
        codec: String?,
        width: Int?,
        height: Int?
    ): Boolean {
        val pixFmt = pixelFormat?.lowercase().orEmpty()
        val codecLower = codec?.lowercase().orEmpty()
        if (hasUnsupportedChromaSubsampling(pixFmt) || hasTwelveBitOrHigherPixelFormat(pixFmt)) {
            return true
        }
        if ((codecLower.contains("h264") || codecLower.contains("avc")) && hasTenBitOrHigherPixelFormat(pixFmt)) {
            return true
        }
        if ((width != null && width > 0 && width % 2 != 0) || (height != null && height > 0 && height % 2 != 0)) {
            return true
        }
        return false
    }

    /**
     * 为零拷贝 `mediacodec` 附加 `mediacodec-copy` 次级回退，仅在两者都失败时才考虑软解。
     */
    fun runtimeHwdecOption(resolvedMode: String): String {
        return if (resolvedMode == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC) {
            "${PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC},${PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY}"
        } else {
            resolvedMode
        }
    }

    /**
     * 软解线程数留出 2 个核心给渲染、音频与缓冲 I/O，避免 FFmpeg 过多帧线程造成大小核调度抖动。
     */
    fun softwareDecodeThreads(cpuCount: Int = Runtime.getRuntime().availableProcessors()): Int {
        return if (cpuCount <= 2) {
            cpuCount.coerceAtLeast(1)
        } else {
            (cpuCount - 2).coerceIn(2, 6)
        }
    }

    /**
     * 仅在软解或 `mediacodec-copy`（输出已在 CPU 内存）时开启视频异步解码队列。
     * 零拷贝 `mediacodec` 严禁开启，防止占满 MediaCodec 有限的 Surface 输出缓冲池引发死锁。
     */
    fun videoQueueConfig(effectiveHwdec: String, lowMemory: Boolean): VideoQueueConfig {
        val enabled = effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_NONE ||
            effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY
        return VideoQueueConfig(
            enabled = enabled,
            maxSecs = "0.5",
            maxSamples = "8",
            maxBytes = if (lowMemory) "48MiB" else "96MiB"
        )
    }

    fun isLowMemoryDevice(context: Context): Boolean {
        val am = context.applicationContext.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            ?: return false
        if (am.isLowRamDevice) return true
        val memInfo = ActivityManager.MemoryInfo()
        am.getMemoryInfo(memInfo)
        return memInfo.totalMem in 1L..LOW_MEMORY_THRESHOLD_BYTES
    }

    /**
     * 1080p 及以下片源在 ARM64 CPU 上可流畅软解；4K 与未知分辨率不盲目因运行时掉帧切软解。
     */
    fun canSoftwareDecodeSmoothly(
        mediaStreams: List<MediaStream>?,
        runtimeWidth: Int? = null,
        runtimeHeight: Int? = null
    ): Boolean {
        val video = videoStream(mediaStreams)
        val streamWidth = video?.width?.takeIf { it > 0 }
        val streamHeight = video?.height?.takeIf { it > 0 }
        val width = (streamWidth ?: runtimeWidth?.takeIf { it > 0 })?.toLong() ?: return false
        val height = (streamHeight ?: runtimeHeight?.takeIf { it > 0 })?.toLong() ?: return false
        return width * height <= FULL_HD_MAX_PIXELS
    }

    private fun isWithinFullHd(width: Int?, height: Int?): Boolean {
        if (width == null || height == null || width <= 0 || height <= 0) return false
        return width.toLong() * height.toLong() <= FULL_HD_MAX_PIXELS
    }

    private val TEN_BIT_OR_HIGHER_PIX_FMT_REGEX = Regex(
        """(?:^|[^a-z0-9])(?:p[024]1[026]|(?:gray|xyz|y2|v4|ayuv)1[0246])|(?:p1[0246]|1[0246](?:le|be))(?=$|[^0-9])"""
    )

    private val TWELVE_BIT_OR_HIGHER_PIX_FMT_REGEX = Regex(
        """(?:^|[^a-z0-9])(?:p[024]1[26]|(?:gray|xyz|y2|v4|ayuv)1[246])|(?:p1[246]|1[246](?:le|be))(?=$|[^0-9])"""
    )

    private fun hasTenBitOrHigherPixelFormat(token: String): Boolean {
        return TEN_BIT_OR_HIGHER_PIX_FMT_REGEX.containsMatchIn(token)
    }

    private fun hasTwelveBitOrHigherPixelFormat(token: String): Boolean {
        return TWELVE_BIT_OR_HIGHER_PIX_FMT_REGEX.containsMatchIn(token)
    }

    private fun hasUnsupportedChromaSubsampling(token: String): Boolean {
        return token.contains("422") ||
            token.contains("4:2:2") ||
            token.contains("444") ||
            token.contains("4:4:4")
    }

    private fun videoStream(mediaStreams: List<MediaStream>?): MediaStream? {
        return mediaStreams.orEmpty().firstOrNull { it.type.equals("Video", ignoreCase = true) }
    }

    private fun queryDeviceHardwareVideoMimes(): Set<String> {
        return runCatching {
            val mimes = mutableSetOf<String>()
            val codecInfos = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            for (info in codecInfos) {
                if (info.isEncoder || !isHardwareVideoCodec(info)) continue
                for (type in info.supportedTypes) {
                    val lower = type.lowercase()
                    if (lower.startsWith("video/")) {
                        mimes.add(lower)
                    }
                }
            }
            mimes
        }.getOrDefault(emptySet())
    }

    private fun isHardwareVideoCodec(info: MediaCodecInfo): Boolean {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            return info.isHardwareAccelerated && !info.isSoftwareOnly
        }
        val name = info.name.lowercase()
        if (SOFTWARE_CODEC_NAME_PREFIXES.any { name.startsWith(it) }) return false
        return !name.contains(".sw.")
    }
}
