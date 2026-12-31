package com.vela.app.player.mpv

import com.vela.player.preferences.PlayerPreferences

/**
 * 运行时播放卡顿自适应守卫：
 * 在缓存充足的前提下识别持续掉帧或音画脱节，按“渲染降载 → 退出 copy 回读改走零拷贝硬解”分级降载。
 * 绝不主动把运行中的硬件解码强切至 CPU 软解；真正不被芯片支持的编码交由 libmpv 原生 `hwdec-software-fallback` 兜底。
 *
 * 非线程安全；由调用方同步或限定在 mpv 事件线程访问，每次换片调用 [reset]。
 */
internal class MpvPlaybackHealthGuard(
    private val warmupDurationMs: Long = DEFAULT_WARMUP_MS,
    private val sampleIntervalMs: Long = DEFAULT_SAMPLE_INTERVAL_MS,
    private val logWindowMs: Long = DEFAULT_LOG_WINDOW_MS
) {
    sealed interface Action {
        data object None : Action
        data object DegradeRender : Action
        data object SwitchCopyToZeroCopy : Action
    }

    data class Sample(
        val nowMs: Long,
        val voDrops: Long,
        val decoderDrops: Long,
        val avSyncAbsSec: Double?,
        val cacheAheadMs: Long,
        val hwdecCurrent: String?,
        val fastRenderActive: Boolean,
        val playbackSpeed: Double = 1.0,
        val thermalThrottled: Boolean = false
    )

    private var warmupUntilMs = 0L
    private var lastSampleMs = 0L
    private var lastVoDrops = -1L
    private var lastDecoderDrops = -1L
    private var avSyncStallWindows = 0
    private var renderDegraded = false
    private var copyBypassed = false
    private val desyncTimestamps = ArrayDeque<Long>()

    fun reset() {
        warmupUntilMs = 0L
        lastSampleMs = 0L
        lastVoDrops = -1L
        lastDecoderDrops = -1L
        avSyncStallWindows = 0
        renderDegraded = false
        copyBypassed = false
        desyncTimestamps.clear()
    }

    /** 起播或 seek 后进入稳定期窗口，跳过瞬时丢帧并重置增量基线。 */
    fun onReadyOrSeek(nowMs: Long) {
        warmupUntilMs = nowMs + warmupDurationMs
        lastSampleMs = 0L
        lastVoDrops = -1L
        lastDecoderDrops = -1L
        avSyncStallWindows = 0
        desyncTimestamps.clear()
    }

    fun onLog(
        prefix: String,
        text: String,
        nowMs: Long,
        hwdecCurrent: String?,
        cacheAheadMs: Long = 0L
    ): Action {
        if (!isMediaCodecActive(hwdecCurrent)) return Action.None

        // 音画脱节时优先退出 mediacodec-copy 回读或切入轻量渲染，绝不强切 CPU 软解。
        if (
            prefix == "cplayer" &&
            cacheAheadMs >= MIN_SAFE_BUFFER_MS &&
            text.contains("Audio/Video desynchronisation", ignoreCase = true)
        ) {
            desyncTimestamps.addLast(nowMs)
            while (desyncTimestamps.isNotEmpty() && nowMs - desyncTimestamps.first() > logWindowMs) {
                desyncTimestamps.removeFirst()
            }
            if (desyncTimestamps.size >= DESYNC_ERROR_THRESHOLD) {
                desyncTimestamps.clear()
                if (hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY && !copyBypassed) {
                    copyBypassed = true
                    return Action.SwitchCopyToZeroCopy
                }
                if (!renderDegraded) {
                    renderDegraded = true
                    return Action.DegradeRender
                }
            }
        }

        return Action.None
    }

    fun onSample(sample: Sample): Action {
        // 起播/seek 稳定期内，或缓存低于安全水位（网络欠载）时，只刷新基线不判定为解码/渲染卡顿。
        if (sample.nowMs < warmupUntilMs || sample.cacheAheadMs < MIN_SAFE_BUFFER_MS) {
            updateBaseline(sample)
            avSyncStallWindows = 0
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

        if ((sample.avSyncAbsSec ?: 0.0) >= AVSYNC_STALL_THRESHOLD_SEC) {
            avSyncStallWindows++
        } else {
            avSyncStallWindows = 0
        }

        if (
            !sample.fastRenderActive &&
            !renderDegraded &&
            (deltaVo >= VO_DROP_RENDER_DEGRADE_THRESHOLD || avSyncStallWindows >= AVSYNC_STALL_WINDOWS_THRESHOLD)
        ) {
            renderDegraded = true
            return Action.DegradeRender
        }

        if (
            sample.hwdecCurrent == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY &&
            !copyBypassed &&
            (deltaVo >= COPY_BYPASS_VO_DROP_THRESHOLD ||
                deltaDec >= COPY_BYPASS_DECODER_DROP_THRESHOLD ||
                avSyncStallWindows >= AVSYNC_STALL_WINDOWS_THRESHOLD)
        ) {
            copyBypassed = true
            return Action.SwitchCopyToZeroCopy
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
        const val DESYNC_ERROR_THRESHOLD = 2
        const val MIN_SAFE_BUFFER_MS = 1_500L
        const val VO_DROP_RENDER_DEGRADE_THRESHOLD = 4L
        const val COPY_BYPASS_VO_DROP_THRESHOLD = 6L
        const val COPY_BYPASS_DECODER_DROP_THRESHOLD = 5L
        const val AVSYNC_STALL_THRESHOLD_SEC = 0.35
        const val AVSYNC_STALL_WINDOWS_THRESHOLD = 2
    }
}
