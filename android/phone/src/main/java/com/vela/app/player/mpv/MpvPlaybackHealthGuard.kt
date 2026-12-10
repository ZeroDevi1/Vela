package com.vela.app.player.mpv

import com.vela.player.preferences.PlayerPreferences

/**
 * 运行时播放卡顿与异常硬解自适应守卫：
 * 在缓存充足的前提下识别持续掉帧、音画脱节或硬解报错，按“渲染降载 → 退出 copy 回读 → 切软解”分级降载。
 *
 * 非线程安全；由调用方同步或限定在 mpv 事件线程访问，每次换片调用 [reset]。
 */
internal class MpvPlaybackHealthGuard(
    private val warmupDurationMs: Long = DEFAULT_WARMUP_MS,
    private val sampleIntervalMs: Long = DEFAULT_SAMPLE_INTERVAL_MS,
    private val logWindowMs: Long = DEFAULT_LOG_WINDOW_MS,
    private val logErrorThreshold: Int = DEFAULT_LOG_ERROR_THRESHOLD
) {
    sealed interface Action {
        data object None : Action
        data object DegradeRender : Action
        data object SwitchCopyToZeroCopy : Action
        data object FallbackToSoftware : Action
    }

    data class Sample(
        val nowMs: Long,
        val voDrops: Long,
        val decoderDrops: Long,
        val avSyncAbsSec: Double?,
        val cacheAheadMs: Long,
        val hwdecCurrent: String?,
        val fastRenderActive: Boolean,
        val canSoftwareFallback: Boolean,
        val playbackSpeed: Double = 1.0,
        val thermalThrottled: Boolean = false
    )

    private var warmupUntilMs = 0L
    private var lastSampleMs = 0L
    private var lastVoDrops = -1L
    private var lastDecoderDrops = -1L
    private var avSyncStallWindows = 0
    private var sustainedVoDropWindows = 0
    private var renderDegraded = false
    private var copyBypassed = false
    private var softwareFallbackTriggered = false
    private val decoderErrorTimestamps = ArrayDeque<Long>()
    private val desyncTimestamps = ArrayDeque<Long>()

    fun reset() {
        warmupUntilMs = 0L
        lastSampleMs = 0L
        lastVoDrops = -1L
        lastDecoderDrops = -1L
        avSyncStallWindows = 0
        sustainedVoDropWindows = 0
        renderDegraded = false
        copyBypassed = false
        softwareFallbackTriggered = false
        decoderErrorTimestamps.clear()
        desyncTimestamps.clear()
    }

    /** 起播或 seek 后进入稳定期窗口，跳过瞬时丢帧并重置增量基线。 */
    fun onReadyOrSeek(nowMs: Long) {
        warmupUntilMs = nowMs + warmupDurationMs
        lastSampleMs = 0L
        lastVoDrops = -1L
        lastDecoderDrops = -1L
        avSyncStallWindows = 0
        sustainedVoDropWindows = 0
    }

    fun onLog(
        prefix: String,
        text: String,
        nowMs: Long,
        hwdecCurrent: String?,
        canSoftwareFallback: Boolean,
        cacheAheadMs: Long = 0L,
        thermalThrottled: Boolean = false
    ): Action {
        if (softwareFallbackTriggered || !canSoftwareFallback) return Action.None
        if (!isMediaCodecActive(hwdecCurrent)) return Action.None

        if ((prefix == "ffmpeg" || prefix == "vd") && text.contains("mediacodec", ignoreCase = true)) {
            decoderErrorTimestamps.addLast(nowMs)
            while (decoderErrorTimestamps.isNotEmpty() && nowMs - decoderErrorTimestamps.first() > logWindowMs) {
                decoderErrorTimestamps.removeFirst()
            }
            if (decoderErrorTimestamps.size >= logErrorThreshold) {
                softwareFallbackTriggered = true
                decoderErrorTimestamps.clear()
                desyncTimestamps.clear()
                return Action.FallbackToSoftware
            }
        }

        // 热节流期间的音画脱节多由 SoC 降频引起，切 6 线程 CPU 软解只会加剧发热与卡顿，禁止此时自动回退软解。
        if (
            !thermalThrottled &&
            prefix == "cplayer" &&
            cacheAheadMs >= MIN_SAFE_BUFFER_MS &&
            text.contains("Audio/Video desynchronisation", ignoreCase = true)
        ) {
            desyncTimestamps.addLast(nowMs)
            while (desyncTimestamps.isNotEmpty() && nowMs - desyncTimestamps.first() > logWindowMs) {
                desyncTimestamps.removeFirst()
            }
            if (desyncTimestamps.size >= DESYNC_ERROR_THRESHOLD) {
                softwareFallbackTriggered = true
                decoderErrorTimestamps.clear()
                desyncTimestamps.clear()
                return Action.FallbackToSoftware
            }
        }

        return Action.None
    }

    fun onSample(sample: Sample): Action {
        // 起播/seek 稳定期内，或缓存低于安全水位（网络欠载）时，只刷新基线不判定为解码/渲染卡顿。
        if (sample.nowMs < warmupUntilMs || sample.cacheAheadMs < MIN_SAFE_BUFFER_MS) {
            updateBaseline(sample)
            avSyncStallWindows = 0
            sustainedVoDropWindows = 0
            return Action.None
        }

        if (lastSampleMs > 0L && sample.nowMs - lastSampleMs < sampleIntervalMs) {
            return Action.None
        }

        if (lastSampleMs == 0L || lastVoDrops < 0L || sample.voDrops < lastVoDrops || sample.decoderDrops < lastDecoderDrops) {
            updateBaseline(sample)
            return Action.None
        }

        val deltaVo = sample.voDrops - lastVoDrops
        val deltaDec = sample.decoderDrops - lastDecoderDrops
        updateBaseline(sample)

        if (!sample.fastRenderActive && !renderDegraded && deltaVo >= VO_DROP_RENDER_DEGRADE_THRESHOLD) {
            renderDegraded = true
            return Action.DegradeRender
        }

        if (
            sample.hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY &&
            !copyBypassed &&
            (deltaVo >= COPY_BYPASS_VO_DROP_THRESHOLD || deltaDec >= COPY_BYPASS_DECODER_DROP_THRESHOLD)
        ) {
            copyBypassed = true
            return Action.SwitchCopyToZeroCopy
        }

        if ((sample.avSyncAbsSec ?: 0.0) >= AVSYNC_STALL_THRESHOLD_SEC) {
            avSyncStallWindows++
        } else {
            avSyncStallWindows = 0
        }

        val lightweightRenderActive = sample.fastRenderActive || renderDegraded
        val isHighSpeed = sample.playbackSpeed > HIGH_SPEED_GUARD_THRESHOLD
        // 零拷贝硬解且解码器本身未掉帧（deltaDec == 0）时，VO 丢帧属渲染/刷新率/温控瓶颈，
        // 切 CPU 软解既不能修 VO 瓶颈还会显著抬高发热，不再仅凭 VO 掉帧回退软解。
        val isZeroCopyHealthyDecoder =
            sample.hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC && deltaDec == 0L
        if (!isHighSpeed && !isZeroCopyHealthyDecoder && lightweightRenderActive && deltaVo >= SUSTAINED_VO_DROP_THRESHOLD) {
            sustainedVoDropWindows++
        } else {
            sustainedVoDropWindows = 0
        }

        // 高倍速或设备热节流期间禁止把低功耗硬解降级为 6 线程 CPU 软解，避免触发“越热越软解 → 越卡越热”的恶性循环。
        if (
            !isHighSpeed &&
            !sample.thermalThrottled &&
            sample.canSoftwareFallback &&
            !softwareFallbackTriggered &&
            isMediaCodecActive(sample.hwdecCurrent) &&
            lightweightRenderActive &&
            (deltaDec >= SOFTWARE_FALLBACK_DECODER_DROP_THRESHOLD ||
                avSyncStallWindows >= AVSYNC_STALL_WINDOWS_THRESHOLD ||
                sustainedVoDropWindows >= SUSTAINED_VO_DROP_WINDOWS_THRESHOLD)
        ) {
            softwareFallbackTriggered = true
            return Action.FallbackToSoftware
        }

        return Action.None
    }

    private fun updateBaseline(sample: Sample) {
        lastSampleMs = sample.nowMs
        lastVoDrops = sample.voDrops
        lastDecoderDrops = sample.decoderDrops
    }

    private fun isMediaCodecActive(hwdecCurrent: String?): Boolean {
        return hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC ||
            hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY
    }

    private companion object {
        const val DEFAULT_WARMUP_MS = 1_500L
        const val DEFAULT_SAMPLE_INTERVAL_MS = 1_500L
        const val DEFAULT_LOG_WINDOW_MS = 3_000L
        const val DEFAULT_LOG_ERROR_THRESHOLD = 4
        const val DESYNC_ERROR_THRESHOLD = 2
        const val MIN_SAFE_BUFFER_MS = 1_500L
        const val VO_DROP_RENDER_DEGRADE_THRESHOLD = 4L
        const val COPY_BYPASS_VO_DROP_THRESHOLD = 6L
        const val COPY_BYPASS_DECODER_DROP_THRESHOLD = 5L
        const val SOFTWARE_FALLBACK_DECODER_DROP_THRESHOLD = 8L
        const val SUSTAINED_VO_DROP_THRESHOLD = 10L
        const val SUSTAINED_VO_DROP_WINDOWS_THRESHOLD = 2
        const val AVSYNC_STALL_THRESHOLD_SEC = 0.35
        const val AVSYNC_STALL_WINDOWS_THRESHOLD = 2
        const val HIGH_SPEED_GUARD_THRESHOLD = 1.25
    }
}
