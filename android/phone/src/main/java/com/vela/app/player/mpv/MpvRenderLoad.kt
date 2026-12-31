package com.vela.app.player.mpv

import com.vela.data.model.MediaStream
import kotlin.math.roundToInt

/**
 * 超高像素片源（5.7K / 8K VR 等）的渲染降级策略。
 *
 * 高阶缩放（lanczos / hermite）、deband、插帧会让 mpv 先把整帧画进 rgba16f 中间纹理：
 * 8192x4096 约 268MB/帧，手机 GPU 在 60fps 下撑不住；而缩到屏幕时已缩小 6 倍以上，
 * 高阶滤镜几乎看不出收益。此时全部改为 bilinear，让 vo=gpu 进入 "dumb mode" 直接采样上屏。
 * 普通片源（≤ DCI 4K 像素量）仍按用户设置。
 */
internal object MpvRenderLoad {
    /** 略高于 4096x2160，留出 4K 非标尺寸余量；5760x2880 起算超高像素。 */
    private const val HEAVY_SOURCE_PIXELS = 4096L * 2304L

    /** 高吞吐片源的像素率下限：2.40:1 宽屏 4K（3840x1600）48fps，覆盖 2.35:1/16:9 的 4K 50/60fps，同时不影响 4K 30fps 与 1440p 60fps。 */
    private const val HIGH_THROUGHPUT_PIXEL_RATE = 3840L * 1600L * 48L

    /** 中端设备起播即走轻量直出的 4K 分辨率下限（含 2.40:1 宽屏 4K）与高帧率下限。 */
    private const val FOUR_K_MIN_PIXELS = 3840L * 1600L
    private const val HIGH_FRAME_RATE_THRESHOLD = 48.0

    /** 触发 MediaCodec 预升频的高码率阈值（40 Mbps），保证高码率与倍速播放起跳不卡顿。 */
    private const val HIGH_BITRATE_OPERATING_RATE_THRESHOLD = 40_000_000

    /** 高码率片源帧率未知时的保底 `operating-rate`。 */
    private const val HIGH_BITRATE_MIN_OPERATING_RATE = 60

    /** 5.7K/8K 超高像素片源的 `operating-rate` 合理上限，防止超出老硬件驱动上限引发拒绝或异常。 */
    private const val HEAVY_SOURCE_MIN_OPERATING_RATE = 60
    private const val HEAVY_SOURCE_MAX_OPERATING_RATE = 90

    /** `operating-rate` 相对片源帧率的倍数，对应长按倍速和最常用的 2x。 */
    private const val OPERATING_RATE_SPEED_HEADROOM = 2f

    /** 倍速达到该值即走轻量单 Pass 渲染，降低 24/25fps 片源在 2x~2.5x 倍速下的 GPU 负载与发热。 */
    private const val FAST_RENDER_SPEED_THRESHOLD = 1.5

    /** 倍速后上屏帧率超过该值（帧/秒）时改用轻量渲染；取所有屏幕都支持的 60Hz。 */
    private const val FAST_RENDER_OUTPUT_FPS = 60.0

    const val FAST_SCALER = "bilinear"

    /** 需要中间纹理（VR 转平面 hook）时使用；SDR 下 8bit 足够，带宽减半。 */
    const val HEAVY_FBO_FORMAT = "rgba8"
    const val DEFAULT_FBO_FORMAT = "auto"

    fun isHeavySource(mediaStreams: List<MediaStream>?): Boolean {
        val video = mediaStreams.orEmpty().firstOrNull { it.type.equals("Video", ignoreCase = true) }
            ?: return false
        val width = video.width?.toLong() ?: return false
        val height = video.height?.toLong() ?: return false
        return width * height > HEAVY_SOURCE_PIXELS
    }

    /**
     * 是否改用轻量渲染（bilinear 缩放、不去色带）：超高像素片源，或倍速后上屏帧率超过 60fps。
     *
     * 后一种情况下帧数已超过多数屏幕的刷新率，渲染线程每帧的时间预算不足 16ms；高阶缩放和去色带
     * 一旦让某帧超时，后续帧会被连续判为迟到而丢弃。实测 4K 60fps 片源 2x（屏幕 90Hz）用
     * lanczos/hermite + deband 时上屏在 36~86fps 间波动，轻量渲染稳定在 88fps。
     *
     * @param videoFps 片源帧率，未知时传 0，此时只看 [heavySource]
     */
    fun needsFastRender(heavySource: Boolean, videoFps: Double, speed: Double): Boolean {
        if (heavySource) return true
        return MpvPlaybackTuning.isHighSpeed(speed) && videoFps * speed > FAST_RENDER_OUTPUT_FPS
    }

    /**
     * 按设备性能档位与片源吞吐决定是否直接启用零拷贝轻量渲染（bilinear + 关去色带/抖动/峰值计算）。
     *
     * - 低端机（LOW）：全程走轻量直出，最大限度释放 GPU 显存与 ALU 预算；
     * - 4K 48fps+（含 4K 60fps）及超高像素片源：全档位 1x 起播即直出，避免先掉几十帧才被动降级；
     * - 中端机（MID）：4K 片源或 ≥ 48fps 片源起播即直出。
     */
    fun needsFastRenderForDevice(
        tier: MpvDeviceTier,
        heavySource: Boolean,
        highThroughputSource: Boolean,
        mediaStreams: List<MediaStream>?,
        videoFps: Double,
        speed: Double,
        sourceBitrate: Int? = null
    ): Boolean {
        if (tier == MpvDeviceTier.LOW) return true
        if (heavySource || highThroughputSource) return true
        if (speed >= FAST_RENDER_SPEED_THRESHOLD) return true
        if (needsFastRender(heavySource, videoFps, speed)) return true
        if (tier == MpvDeviceTier.MID) {
            if ((sourceBitrate ?: 0) >= HIGH_BITRATE_OPERATING_RATE_THRESHOLD) return true
            val video = videoStream(mediaStreams)
            val pixels = (video?.width?.toLong() ?: 0L) * (video?.height?.toLong() ?: 0L)
            val effectiveFps = videoFps.takeIf { it > 0.0 } ?: (video?.let(::frameRate)?.toDouble() ?: 0.0)
            if (pixels >= FOUR_K_MIN_PIXELS || effectiveFps >= HIGH_FRAME_RATE_THRESHOLD) {
                return true
            }
        }
        return false
    }

    /**
     * 运行时补齐高吞吐判定：部分流服务端未返回 realFrameRate，等 mpv 探测出 container-fps 后仍可及时切入零拷贝直出。
     */
    fun isHighThroughputRuntime(
        mediaStreams: List<MediaStream>?,
        runtimeFps: Double,
        runtimeWidth: Int? = null,
        runtimeHeight: Int? = null
    ): Boolean {
        if (isHighThroughputSource(mediaStreams)) return true
        val video = videoStream(mediaStreams)
        val width = (video?.width ?: runtimeWidth)?.toLong() ?: return false
        val height = (video?.height ?: runtimeHeight)?.toLong() ?: return false
        val fps = runtimeFps.takeIf { it > 0.0 } ?: (video?.let(::frameRate)?.toDouble() ?: return false)
        return (width * height).toDouble() * fps >= HIGH_THROUGHPUT_PIXEL_RATE.toDouble()
    }

    /**
     * 设备档位感知的硬解 `operating-rate`：
     * - 低端机保守上限 60，避免老旧 MediaCodec 驱动因超高 operating-rate 拒配退软解；
     * - 旗舰机对未知帧率的 4K 片源也保底声明 60，防止高通解码器锁死 30fps 频点导致突发高码率帧掉帧。
     */
    fun decoderOperatingRateForDevice(
        tier: MpvDeviceTier,
        mediaStreams: List<MediaStream>?,
        sourceBitrate: Int? = null,
        runtimeFps: Double = 0.0
    ): Int? {
        val base = decoderOperatingRate(mediaStreams, sourceBitrate)
        val video = videoStream(mediaStreams)
        val pixels = (video?.width?.toLong() ?: 0L) * (video?.height?.toLong() ?: 0L)
        val effectiveFps = (video?.let(::frameRate)?.toDouble() ?: runtimeFps).takeIf { it > 0.0 }

        val resolved = base ?: when {
            pixels >= FOUR_K_MIN_PIXELS && effectiveFps != null && effectiveFps >= HIGH_FRAME_RATE_THRESHOLD -> {
                if (tier == MpvDeviceTier.HIGH) (effectiveFps * OPERATING_RATE_SPEED_HEADROOM).roundToInt()
                else effectiveFps.roundToInt().coerceAtMost(HEAVY_SOURCE_MAX_OPERATING_RATE)
            }
            // 普通 4K 24/30fps（非高码率）在 1x 播放时不强锁 60fps 频点，交由 SoC DVFS 动态节能降温。
            else -> null
        } ?: return null

        return when (tier) {
            MpvDeviceTier.LOW -> resolved.coerceAtMost(HIGH_BITRATE_MIN_OPERATING_RATE)
            MpvDeviceTier.MID -> resolved.coerceAtMost(HEAVY_SOURCE_MAX_OPERATING_RATE)
            MpvDeviceTier.HIGH -> resolved.coerceAtMost(120)
        }
    }

    /** 低端机严禁 `mediacodec-copy` CPU 回读；中端机在 4K 或高帧率片源上也保持零拷贝。 */
    fun allowsCopyColorPath(tier: MpvDeviceTier, mediaStreams: List<MediaStream>?): Boolean {
        return when (tier) {
            MpvDeviceTier.LOW -> false
            MpvDeviceTier.MID -> {
                val video = videoStream(mediaStreams)
                val pixels = (video?.width?.toLong() ?: 0L) * (video?.height?.toLong() ?: 0L)
                val fps = video?.let(::frameRate)?.toDouble() ?: 0.0
                pixels < FOUR_K_MIN_PIXELS && fps < HIGH_FRAME_RATE_THRESHOLD
            }
            MpvDeviceTier.HIGH -> true
        }
    }

    /** 三重缓冲抹平单帧 SurfaceFlinger 抖动；低内存设备收敛为 2 减少显存占用。 */
    fun swapchainDepth(tier: MpvDeviceTier): Int = when (tier) {
        MpvDeviceTier.LOW -> 2
        MpvDeviceTier.MID, MpvDeviceTier.HIGH -> 3
    }

    /**
     * 解码负载接近硬解上限的片源：像素率（宽 × 高 × 帧率）达到 4K 48fps，即 4K 50/60fps 及以上。
     *
     * 这类片源 2x 时要解 4K 120fps，已是旗舰 SoC 硬解的规格上限（实测 SM8475 上
     * `mediacodec-copy` 约 118fps，够不到 120）。视频一旦落后音频超过一帧，mpv 的 vo 丢帧会把
     * 所有帧判为迟到，上屏退化到约 10fps，因此要走零拷贝并声明 [decoderOperatingRate]。
     * 分辨率或帧率未知时返回 false。
     */
    fun isHighThroughputSource(mediaStreams: List<MediaStream>?): Boolean {
        val video = videoStream(mediaStreams) ?: return false
        val pixels = (video.width?.toLong() ?: return false) * (video.height?.toLong() ?: return false)
        val fps = frameRate(video) ?: return false
        return pixels * fps >= HIGH_THROUGHPUT_PIXEL_RATE
    }

    /**
     * 高吞吐或高码率片源声明给 MediaCodec 的 `operating-rate`（帧/秒）。
     *
     * 不声明时高通解码器按片源帧率定时钟，提速或高码率复杂帧出现后要过几秒才升频，这段时间视频落后于音频。
     * 只能在解码器配置时指定，因此按常用的 2x 预留；普通低码率片源不声明以避免多余功耗。
     */
    fun decoderOperatingRate(
        mediaStreams: List<MediaStream>?,
        sourceBitrate: Int? = null
    ): Int? {
        val video = videoStream(mediaStreams)
        val fps = video?.let(::frameRate)
        if (isHighThroughputSource(mediaStreams) && fps != null) {
            if (isHeavySource(mediaStreams)) {
                return fps.roundToInt().coerceIn(HEAVY_SOURCE_MIN_OPERATING_RATE, HEAVY_SOURCE_MAX_OPERATING_RATE)
            }
            return (fps * OPERATING_RATE_SPEED_HEADROOM).roundToInt()
        }
        val bitrate = video?.bitRate ?: sourceBitrate ?: 0
        if (bitrate >= HIGH_BITRATE_OPERATING_RATE_THRESHOLD) {
            return fps?.let { (it * OPERATING_RATE_SPEED_HEADROOM).roundToInt().coerceAtLeast(HIGH_BITRATE_MIN_OPERATING_RATE) }
                ?: HIGH_BITRATE_MIN_OPERATING_RATE
        }
        return null
    }

    private fun videoStream(mediaStreams: List<MediaStream>?): MediaStream? {
        return mediaStreams.orEmpty().firstOrNull { it.type.equals("Video", ignoreCase = true) }
    }

    private fun frameRate(video: MediaStream): Float? {
        return (video.realFrameRate ?: video.averageFrameRate)?.takeIf { it > 0f }
    }

    /** HDR 片源的中间纹理保留高精度，避免 8bit 色带；其余重负载或 VR 转平面 SDR 使用 `rgba8` 减半带宽。 */
    fun fboFormat(
        mediaStreams: List<MediaStream>?,
        vrFlattenActive: Boolean = false
    ): String {
        if (!vrFlattenActive && !isHeavySource(mediaStreams)) return DEFAULT_FBO_FORMAT
        return if (isHdrSource(mediaStreams)) DEFAULT_FBO_FORMAT else HEAVY_FBO_FORMAT
    }

    /** 设备分级 FBO 格式：中低端设备、高吞吐或热节流时的 SDR 片源走 `rgba8`，减半 GPU 中间纹理读写带宽。 */
    fun fboFormatForDevice(
        tier: MpvDeviceTier,
        mediaStreams: List<MediaStream>?,
        vrFlattenActive: Boolean = false,
        highThroughputSource: Boolean = false,
        thermalThrottled: Boolean = false
    ): String {
        if (isHdrSource(mediaStreams)) return DEFAULT_FBO_FORMAT
        if (
            tier != MpvDeviceTier.HIGH ||
            vrFlattenActive ||
            isHeavySource(mediaStreams) ||
            highThroughputSource ||
            thermalThrottled
        ) {
            return HEAVY_FBO_FORMAT
        }
        return DEFAULT_FBO_FORMAT
    }

    private fun isHdrSource(mediaStreams: List<MediaStream>?): Boolean {
        if (DolbyVisionMpv.isDolbyVisionStream(mediaStreams)) return true
        val video = videoStream(mediaStreams) ?: return false
        val range = "${video.videoRange} ${video.videoRangeType} ${video.colorTransfer}".lowercase()
        return listOf("hdr", "dovi", "dolby", "hlg", "pq", "2084", "arib-std-b67").any { it in range }
    }
}
