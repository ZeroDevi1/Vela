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
    private const val DEFAULT_HARDWARE_CODECS = "h264,hevc,mpeg4,mpeg2video,vc1,vp8,vp9,av1"
    private const val LOW_MEMORY_THRESHOLD_BYTES = 4L * 1024L * 1024L * 1024L
    private const val FULL_HD_MAX_PIXELS = 1920L * 1080L

    private val CANDIDATE_CODEC_MIMES = listOf(
        "h264" to MediaFormat.MIMETYPE_VIDEO_AVC,
        "hevc" to MediaFormat.MIMETYPE_VIDEO_HEVC,
        "mpeg4" to MediaFormat.MIMETYPE_VIDEO_MPEG4,
        "mpeg2video" to MediaFormat.MIMETYPE_VIDEO_MPEG2,
        "vc1" to "video/wvc1",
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
     * 所有视频类型均先尝试硬件解码（`mediacodec,mediacodec-copy` + `vd-lavc-check-hw-profile=yes`），
     * 不再根据封装元数据（隔行、高参考帧、MPEG-4、色度抽样或像素格式字符串）前置强切 CPU 软解；
     * 若当前芯片硬解确实不支持某档位，由 FFmpeg/mpv 原生 `hwdec-software-fallback` 自动接管。
     */
    @Suppress("UNUSED_PARAMETER")
    fun requiresNativeSoftwareDecode(mediaStreams: List<MediaStream>?): Boolean = false

    /**
     * 运行时不按 `video-params/pixelformat` 等属性强切 CPU 软解，避免把硬解输出（如 `nv12` / `p010` / 芯片原生 4:2:2）
     * 误判为不支持格式而杀死正在工作的硬解管线。
     */
    @Suppress("UNUSED_PARAMETER")
    fun requiresNativeSoftwareDecodeRuntime(
        pixelFormat: String?,
        codec: String?,
        width: Int?,
        height: Int?
    ): Boolean = false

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
