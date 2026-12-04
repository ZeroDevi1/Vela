package com.vela.app.ui.screens.player

import android.content.Context
import android.util.Log
import androidx.media3.common.util.UnstableApi
import com.vela.player.core.PlayerUtils
import com.vela.player.preferences.PlayerPreferences
import java.util.concurrent.atomic.AtomicLong
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/**
 * 持续长片段后台磁盘缓存器（MPV 与 ExoPlayer 共用同一份 Media3 SimpleCache）。
 *
 * 播放器的内存解复用缓冲受设备 RAM 限制，填满后就会停拉网络流；当网络抖动或用户长距离快进时，
 * 容易再次触发卡顿。本缓存器在起播稳定后按 16 MiB 长片段沿着播放前沿持续向共享磁盘缓存预取：
 * - 自动跳过已落盘的字节区间，不重复下载；
 * - 主播放器缓冲、用户拖动预览或网络切计费/省电模式时自动让位或收窄窗口；
 * - 发生进度跳转时立刻中止旧区间拉流，重新锚定到目标位置继续向前预取。
 */
@UnstableApi
internal class PlaybackSegmentPrefetcher(
    private val context: Context,
    private val scope: CoroutineScope,
    private val source: ScrubPreviewSource,
    private val initialSize: Long?,
    private val bitrateBps: Int?,
    private val hasStartedPlayback: () -> Boolean,
    private val isPlayerLoading: () -> Boolean,
    private val isScrubbingActive: () -> Boolean,
    private val currentPositionMs: () -> Long,
    private val durationMs: () -> Long,
    private val readFrontierBytes: () -> Long
) {
    private val appContext = context.applicationContext
    private val preferences = PlayerPreferences(appContext)
    private val seekEpoch = AtomicLong(0L)
    @Volatile
    private var resolvedTotalSize: Long = initialSize ?: -1L
    private var job: Job? = null

    fun start() {
        stop()
        job = scope.launch(Dispatchers.IO) {
            runLoop()
        }
    }

    /** 用户跳转进度时调用，立即打断旧位置的预取并重新锚定到新位置。 */
    fun notifySeek() {
        seekEpoch.incrementAndGet()
    }

    fun stop() {
        seekEpoch.incrementAndGet()
        job?.cancel()
        job = null
    }

    /**
     * 估算当前位置向前已连续缓存落盘的时间终点（毫秒），用于进度条展示真实长片段缓冲余量。
     */
    fun estimateContiguousCachedPositionMs(positionMs: Long, totalDurationMs: Long): Long {
        val totalSize = resolvedTotalSize
        val cacheKey = effectiveCacheKey()
        if (totalSize <= 0L || totalDurationMs <= 0L || cacheKey.isBlank()) return positionMs
        val clampedPos = positionMs.coerceIn(0L, totalDurationMs)
        val anchorByte = ((clampedPos.toDouble() / totalDurationMs.toDouble()) * totalSize)
            .toLong()
            .coerceIn(0L, totalSize - 1L)
        val remainingBytes = totalSize - anchorByte
        val contiguous = PlayerUtils.getContiguousCachedBytes(
            context = appContext,
            cacheKey = cacheKey,
            position = anchorByte,
            maxLength = remainingBytes
        )
        if (contiguous <= 0L) return clampedPos
        val cachedEndByte = (anchorByte + contiguous).coerceAtMost(totalSize)
        val estimatedMs = ((cachedEndByte.toDouble() / totalSize.toDouble()) * totalDurationMs).toLong()
        return estimatedMs.coerceIn(clampedPos, totalDurationMs)
    }

    private suspend fun runLoop() {
        // 等待起播完成且首帧稳定，避免与起播建连抢带宽。
        while (currentCoroutineContext().isActive && (!hasStartedPlayback() || isPlayerLoading())) {
            delay(START_POLL_MS)
        }
        delay(INITIAL_SETTLE_DELAY_MS)

        if (resolvedTotalSize <= 0L) {
            resolvedTotalSize = runCatching {
                MpvPlaybackCache.probeSize(source)
            }.getOrNull() ?: -1L
        }
        val totalSize = resolvedTotalSize
        val cacheKey = effectiveCacheKey()
        if (totalSize <= 0L || cacheKey.isBlank()) return

        var consecutiveErrors = 0
        var cursor = -1L
        var lastHandledEpoch = seekEpoch.get()

        while (currentCoroutineContext().isActive) {
            if (isPlayerLoading() || isScrubbingActive()) {
                delay(YIELD_POLL_MS)
                continue
            }

            val unmetered = PlayerUtils.isUnmeteredNetwork(appContext)
            val batterySaving = preferences.isBatteryOptimizationEnabled()
            if (!unmetered && batterySaving) {
                delay(IDLE_POLL_MS)
                continue
            }

            val epochNow = seekEpoch.get()
            val anchor = computeAnchorByte(totalSize)
            val horizonBytes = computeHorizonBytes(unmetered, batterySaving)
            val targetEnd = (anchor + horizonBytes).coerceAtMost(totalSize)

            // 跳转后、初次启动或游标落后于当前播放锚点时，重新对齐到对齐边界。
            if (epochNow != lastHandledEpoch || cursor < anchor || cursor >= targetEnd) {
                lastHandledEpoch = epochNow
                cursor = alignDown(anchor)
            }

            // 跳过所有已存在于 SimpleCache 中的连续字节。
            while (cursor < targetEnd) {
                val alreadyCached = PlayerUtils.getContiguousCachedBytes(
                    context = appContext,
                    cacheKey = cacheKey,
                    position = cursor,
                    maxLength = targetEnd - cursor
                )
                if (alreadyCached <= 0L) break
                cursor += alreadyCached
            }

            if (cursor >= targetEnd) {
                delay(IDLE_POLL_MS)
                continue
            }

            val chunkBytes = minOf(SEGMENT_CHUNK_BYTES, targetEnd - cursor)
            val activeEpoch = lastHandledEpoch
            val bytesFetched = try {
                PlayerUtils.prefetchStreamingRange(
                    context = appContext,
                    streamUri = source.uri,
                    cacheKey = source.cacheKey,
                    startPosition = cursor,
                    maxBytes = chunkBytes,
                    requestHeaders = source.requestHeaders,
                    timeoutMs = PREFETCH_TIMEOUT_MS,
                    shouldContinue = {
                        job?.isActive == true &&
                            seekEpoch.get() == activeEpoch &&
                            !isPlayerLoading() &&
                            !isScrubbingActive()
                    }
                )
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                consecutiveErrors++
                Log.d(TAG, "segment prefetch error #$consecutiveErrors at $cursor: ${error.javaClass.simpleName}")
                if (consecutiveErrors >= MAX_CONSECUTIVE_ERRORS) return
                delay(ERROR_BACKOFF_BASE_MS * consecutiveErrors)
                continue
            }

            if (bytesFetched > 0L) {
                consecutiveErrors = 0
                cursor += bytesFetched
                // 每完成一个长片段稍作让步，保持主播放解码与音频线程顺畅。
                delay(INTER_SEGMENT_DELAY_MS)
            } else {
                delay(YIELD_POLL_MS)
            }
        }
    }

    private fun computeAnchorByte(totalSize: Long): Long {
        val duration = durationMs()
        val position = currentPositionMs().coerceAtLeast(0L)
        val estimatedByTime = if (duration > 0L) {
            ((position.toDouble() / duration.toDouble()) * totalSize)
                .toLong()
                .coerceIn(0L, totalSize - 1L)
        } else {
            0L
        }
        val frontier = readFrontierBytes()
        // MPV 代理读出的真实偏移如果落在合理窗口内（距离时间估算 64 MiB 以内），优先从它之后续拉，避免撞车。
        val nearFrontier = frontier in estimatedByTime..(estimatedByTime + FRONTIER_TRUST_WINDOW_BYTES)
        return if (nearFrontier) frontier.coerceAtMost(totalSize - 1L) else estimatedByTime
    }

    private fun computeHorizonBytes(unmetered: Boolean, batterySaving: Boolean): Long {
        val diskBudgetBytes = PlayerUtils.diskCacheSizeMb(appContext, preferences).toLong() * MEBIBYTE
        val budget = PlayerUtils.playbackCacheBudget(appContext, preferences)
        val estimatedByBitrate = bitrateBps?.takeIf { it > 0 }?.let { bps ->
            (bps.toLong() / 8L) * budget.cacheTimeSeconds.toLong()
        } ?: DEFAULT_ESTIMATED_HORIZON_BYTES

        return if (unmetered && !batterySaving) {
            val maxByDisk = (diskBudgetBytes * 65L) / 100L
            estimatedByBitrate.coerceIn(MIN_WIFI_HORIZON_BYTES, maxOf(MIN_WIFI_HORIZON_BYTES, maxByDisk))
        } else {
            val userBytes = preferences.getPlayerCacheSizeMb().toLong() * MEBIBYTE
            val maxMetered = minOf(userBytes / 2L, MAX_METERED_HORIZON_BYTES)
            estimatedByBitrate.coerceIn(MIN_METERED_HORIZON_BYTES, maxOf(MIN_METERED_HORIZON_BYTES, maxMetered))
        }
    }

    private fun effectiveCacheKey(): String {
        return source.cacheKey?.takeIf { it.isNotBlank() } ?: source.uri.toString()
    }

    private fun alignDown(offset: Long): Long {
        return (offset / ALIGN_BLOCK_BYTES) * ALIGN_BLOCK_BYTES
    }

    private companion object {
        private const val TAG = "PlaybackSegmentPrefetch"
        private const val MEBIBYTE = 1024L * 1024L
        private const val ALIGN_BLOCK_BYTES = 512L * 1024L
        /** 每次持续拉取的长片段尺寸（16 MiB），与磁盘分片大小对齐。 */
        private const val SEGMENT_CHUNK_BYTES = 16L * MEBIBYTE
        private const val MIN_WIFI_HORIZON_BYTES = 256L * MEBIBYTE
        private const val DEFAULT_ESTIMATED_HORIZON_BYTES = 512L * MEBIBYTE
        private const val MIN_METERED_HORIZON_BYTES = 32L * MEBIBYTE
        private const val MAX_METERED_HORIZON_BYTES = 128L * MEBIBYTE
        private const val FRONTIER_TRUST_WINDOW_BYTES = 64L * MEBIBYTE
        private const val START_POLL_MS = 250L
        private const val INITIAL_SETTLE_DELAY_MS = 800L
        private const val YIELD_POLL_MS = 350L
        private const val IDLE_POLL_MS = 1_500L
        private const val INTER_SEGMENT_DELAY_MS = 60L
        private const val ERROR_BACKOFF_BASE_MS = 1_500L
        private const val PREFETCH_TIMEOUT_MS = 30_000
        private const val MAX_CONSECUTIVE_ERRORS = 4
    }
}
