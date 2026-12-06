package com.vela.app.ui.screens.player

import android.content.Context
import android.util.Log
import androidx.media3.common.util.UnstableApi
import com.vela.player.core.PlayerUtils
import com.vela.player.preferences.PlayerPreferences
import java.util.concurrent.atomic.AtomicLong
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 持续长片段后台磁盘缓存器（MPV 与 ExoPlayer 共用同一份 Media3 SimpleCache）。
 *
 * 播放器的内存解复用缓冲受设备 RAM 限制，填满后就会停拉网络流；当网络抖动或用户长距离快进时，
 * 容易再次触发卡顿。本缓存器在起播稳定后按 4 MiB 连续片段沿着播放前沿持续向共享磁盘缓存预取：
 * - 磁盘分片按 2 MiB 即时落盘，进度条与缩略图预览可实时感知并复用；
 * - 跳转未命中磁盘缓存时，立即抢占后台预取为目标位置拉取约 2.5 秒的就绪窗口，
 *   保持当前音画正常播放，待目标数据落盘后再瞬间跳转；
 * - 自动跳过已落盘的字节区间，不重复下载；主播放器缓冲或拖动预览时自动让位。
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
    private class PrioritySeekRequest(
        val id: Long,
        val targetMs: Long,
        val totalDurationMs: Long,
        val done: CompletableDeferred<Boolean> = CompletableDeferred()
    )

    private val appContext = context.applicationContext
    private val preferences = PlayerPreferences(appContext)
    private val seekEpoch = AtomicLong(0L)
    private val priorityRequestSeq = AtomicLong(0L)
    private val wakeupSignal = Channel<Unit>(Channel.CONFLATED)

    @Volatile
    private var resolvedTotalSize: Long = initialSize ?: -1L

    @Volatile
    private var activePrioritySeek: PrioritySeekRequest? = null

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
        wakeupSignal.trySend(Unit)
    }

    /** 取消当前尚未完成的跳转预缓冲请求。 */
    fun cancelPrioritySeek() {
        val current = activePrioritySeek
        if (current != null) {
            activePrioritySeek = null
            current.done.complete(false)
            seekEpoch.incrementAndGet()
        }
    }

    fun stop() {
        cancelPrioritySeek()
        seekEpoch.incrementAndGet()
        job?.cancel()
        job = null
    }

    /**
     * 判定指定时间位置（[targetMs]）是否已在共享磁盘缓存中有足够起播的连续字节。
     */
    fun isPositionBuffered(
        targetMs: Long,
        totalDurationMs: Long,
        minDurationMs: Long = MIN_BUFFERED_SEEK_DURATION_MS
    ): Boolean {
        val totalSize = resolvedTotalSize
        val cacheKey = effectiveCacheKey()
        if (totalSize <= 0L || totalDurationMs <= 0L || cacheKey.isBlank()) return false
        val clampedMs = targetMs.coerceIn(0L, totalDurationMs)
        val targetByte = ((clampedMs.toDouble() / totalDurationMs.toDouble()) * totalSize)
            .toLong()
            .coerceIn(0L, totalSize - 1L)
        val remainingBytes = totalSize - targetByte
        val neededBytes = minOf(
            remainingBytes,
            estimatedBytesForDuration(minDurationMs).coerceIn(MIN_CHECK_BYTES, MAX_CHECK_BYTES)
        )
        if (neededBytes <= 0L) return true
        val contiguous = PlayerUtils.getContiguousCachedBytes(
            context = appContext,
            cacheKey = cacheKey,
            position = targetByte,
            maxLength = neededBytes
        )
        return contiguous >= neededBytes
    }

    /**
     * 高优先级预取目标跳转位置的数据窗口，直到目标段落盘或超时。
     *
     * 调用期间主播放器继续正常播放当前内容，画面与声音均不中断；返回 true 表示目标段已落盘。
     */
    suspend fun awaitPrioritySeekPrefetch(
        targetMs: Long,
        totalDurationMs: Long,
        timeoutMs: Long = PRIORITY_SEEK_TIMEOUT_MS
    ): Boolean {
        if (totalDurationMs <= 0L || effectiveCacheKey().isBlank()) return false
        if (isPositionBuffered(targetMs, totalDurationMs)) return true
        if (job?.isActive != true) return false

        val request = PrioritySeekRequest(
            id = priorityRequestSeq.incrementAndGet(),
            targetMs = targetMs.coerceIn(0L, totalDurationMs),
            totalDurationMs = totalDurationMs
        )
        val previous = activePrioritySeek
        activePrioritySeek = request
        previous?.done?.complete(false)
        seekEpoch.incrementAndGet()
        wakeupSignal.trySend(Unit)

        return try {
            withTimeoutOrNull(timeoutMs) { request.done.await() } ?: false
        } finally {
            if (activePrioritySeek === request) {
                activePrioritySeek = null
                seekEpoch.incrementAndGet()
            }
        }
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

    /**
     * 返回进度条上所有已缓冲的时间区间（毫秒，已合并排序）：融合内存解复用缓冲与磁盘多段缓存。
     * 排除远离片尾时仅用于索引解析的末尾小片段（例如 MKV Cues / MP4 moov）。
     */
    fun getBufferedTimeRanges(
        totalDurationMs: Long,
        currentPositionMs: Long,
        playerBufferedMs: Long
    ): List<LongRange> {
        if (totalDurationMs <= 0L) return emptyList()
        val rawRanges = ArrayList<LongRange>()
        val clampedPos = currentPositionMs.coerceIn(0L, totalDurationMs)
        val clampedPlayerBuf = playerBufferedMs.coerceIn(clampedPos, totalDurationMs)
        if (clampedPlayerBuf > clampedPos) {
            rawRanges.add(clampedPos..clampedPlayerBuf)
        }

        val totalSize = resolvedTotalSize
        val cacheKey = effectiveCacheKey()
        if (totalSize > 0L && cacheKey.isNotBlank()) {
            val byteRanges = PlayerUtils.getCachedByteRanges(appContext, cacheKey, totalSize)
            val nearEnd = clampedPos >= (totalDurationMs * 0.85).toLong()
            val tailThresholdByte = (totalSize * 0.95).toLong()
            for (byteRange in byteRanges) {
                val spanBytes = byteRange.last - byteRange.first
                if (!nearEnd && byteRange.first >= tailThresholdByte && spanBytes < TRAILER_FILTER_MAX_BYTES) {
                    continue
                }
                val startMs = ((byteRange.first.toDouble() / totalSize.toDouble()) * totalDurationMs)
                    .toLong()
                    .coerceIn(0L, totalDurationMs)
                val endMs = ((byteRange.last.toDouble() / totalSize.toDouble()) * totalDurationMs)
                    .toLong()
                    .coerceIn(startMs, totalDurationMs)
                if (endMs > startMs) {
                    rawRanges.add(startMs..endMs)
                }
            }
        }

        if (rawRanges.isEmpty()) return emptyList()
        rawRanges.sortBy { it.first }
        val merged = ArrayList<LongRange>(rawRanges.size)
        var curStart = rawRanges[0].first
        var curEnd = rawRanges[0].last
        for (index in 1 until rawRanges.size) {
            val next = rawRanges[index]
            if (next.first <= curEnd + MERGE_TIME_GAP_MS) {
                if (next.last > curEnd) curEnd = next.last
            } else {
                merged.add(curStart..curEnd)
                curStart = next.first
                curEnd = next.last
            }
        }
        merged.add(curStart..curEnd)
        return merged
    }

    private suspend fun runLoop() {
        // 等待起播完成且首帧稳定，避免与起播建连抢带宽；若期间收到跳转预缓冲请求则立刻介入。
        while (
            currentCoroutineContext().isActive &&
            activePrioritySeek == null &&
            (!hasStartedPlayback() || isPlayerLoading())
        ) {
            sleepOrWake(START_POLL_MS)
        }
        if (activePrioritySeek == null) {
            sleepOrWake(INITIAL_SETTLE_DELAY_MS)
        }

        if (resolvedTotalSize <= 0L) {
            resolvedTotalSize = runCatching {
                MpvPlaybackCache.probeSize(source)
            }.getOrNull() ?: -1L
        }
        val totalSize = resolvedTotalSize
        val cacheKey = effectiveCacheKey()
        if (totalSize <= 0L || cacheKey.isBlank()) {
            activePrioritySeek?.done?.complete(false)
            return
        }

        var consecutiveErrors = 0
        var cursor = -1L
        var lastHandledEpoch = seekEpoch.get()

        while (currentCoroutineContext().isActive) {
            // 1. 优先响应用户跳转预缓冲请求，不受常规让位延迟限制。
            val priorityRequest = activePrioritySeek
            if (priorityRequest != null) {
                val prefetchedEnd = handlePrioritySeek(priorityRequest, totalSize, cacheKey)
                if (prefetchedEnd >= 0L) {
                    cursor = prefetchedEnd
                    lastHandledEpoch = seekEpoch.get()
                    consecutiveErrors = 0
                }
                continue
            }

            if (isPlayerLoading() || isScrubbingActive()) {
                sleepOrWake(YIELD_POLL_MS)
                continue
            }

            val unmetered = PlayerUtils.isUnmeteredNetwork(appContext)
            val batterySaving = preferences.isBatteryOptimizationEnabled()
            if (!unmetered && batterySaving) {
                sleepOrWake(IDLE_POLL_MS)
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
                sleepOrWake(IDLE_POLL_MS)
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
                            activePrioritySeek == null &&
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
                sleepOrWake(ERROR_BACKOFF_BASE_MS * consecutiveErrors)
                continue
            }

            if (bytesFetched > 0L) {
                consecutiveErrors = 0
                cursor += bytesFetched
                // 每完成一个片段极短让步，兼顾高吞吐与解码/音频线程平滑。
                if (activePrioritySeek == null) {
                    sleepOrWake(INTER_SEGMENT_DELAY_MS)
                }
            } else {
                sleepOrWake(YIELD_POLL_MS)
            }
        }
    }

    private fun handlePrioritySeek(
        request: PrioritySeekRequest,
        totalSize: Long,
        cacheKey: String
    ): Long {
        val targetByte = ((request.targetMs.toDouble() / request.totalDurationMs.toDouble()) * totalSize)
            .toLong()
            .coerceIn(0L, totalSize - 1L)
        // VBR 片源精准跳转会先回溯到目标前的最近关键帧（通常早 1~2 秒），
        // 适当加宽前置窗口可避免跳转瞬间二次发起网络 Range 请求。
        val leadInBytes = estimatedBytesForDuration(SEEK_LEAD_IN_DURATION_MS)
            .coerceIn(MIN_SEEK_LEAD_IN_BYTES, MAX_SEEK_LEAD_IN_BYTES)
        val startByte = alignDown((targetByte - leadInBytes).coerceAtLeast(0L))
        val desiredSpan = estimatedBytesForDuration(PRIORITY_SEEK_WINDOW_MS)
            .coerceIn(MIN_PRIORITY_SEEK_BYTES, MAX_PRIORITY_SEEK_BYTES)
        val targetEnd = (targetByte + desiredSpan).coerceAtMost(totalSize)

        var fetchCursor = startByte
        while (fetchCursor < targetEnd) {
            val alreadyCached = PlayerUtils.getContiguousCachedBytes(
                context = appContext,
                cacheKey = cacheKey,
                position = fetchCursor,
                maxLength = targetEnd - fetchCursor
            )
            if (alreadyCached <= 0L) break
            fetchCursor += alreadyCached
        }

        if (fetchCursor >= targetEnd) {
            request.done.complete(true)
            if (activePrioritySeek === request) activePrioritySeek = null
            return targetEnd
        }

        val success = try {
            val fetched = PlayerUtils.prefetchStreamingRange(
                context = appContext,
                streamUri = source.uri,
                cacheKey = source.cacheKey,
                startPosition = fetchCursor,
                maxBytes = targetEnd - fetchCursor,
                requestHeaders = source.requestHeaders,
                timeoutMs = PRIORITY_SEEK_NETWORK_TIMEOUT_MS,
                shouldContinue = {
                    job?.isActive == true && activePrioritySeek === request
                }
            )
            activePrioritySeek === request && (fetched > 0L || isPositionBuffered(request.targetMs, request.totalDurationMs))
        } catch (cancelled: CancellationException) {
            request.done.complete(false)
            throw cancelled
        } catch (error: Exception) {
            Log.d(TAG, "priority seek prefetch failed at $fetchCursor: ${error.javaClass.simpleName}")
            false
        }

        request.done.complete(success)
        if (activePrioritySeek === request) activePrioritySeek = null
        return if (success) targetEnd else -1L
    }

    private suspend fun sleepOrWake(durationMs: Long) {
        if (durationMs <= 0L) return
        withTimeoutOrNull(durationMs) {
            wakeupSignal.receive()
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
        // 仅当 estimatedByTime 到 frontier 之间已有落盘数据时才从 frontier 续拉，
        // 避免 MPV 代理流尚未提交的分片在前面留下空洞，导致进度条连续缓冲估算偏小。
        val nearFrontier = frontier in estimatedByTime..(estimatedByTime + FRONTIER_TRUST_WINDOW_BYTES)
        if (nearFrontier && frontier > estimatedByTime) {
            val cacheKey = effectiveCacheKey()
            val gap = frontier - estimatedByTime
            val covered = PlayerUtils.getContiguousCachedBytes(appContext, cacheKey, estimatedByTime, gap)
            if (covered >= gap) {
                return frontier.coerceAtMost(totalSize - 1L)
            }
        }
        return estimatedByTime
    }

    private fun computeHorizonBytes(unmetered: Boolean, batterySaving: Boolean): Long {
        val diskBudgetBytes = PlayerUtils.diskCacheSizeMb(appContext, preferences).toLong() * MEBIBYTE
        val budget = PlayerUtils.playbackCacheBudget(appContext, preferences)
        val estimatedByBitrate = bitrateBps?.takeIf { it > 0 }?.let { bps ->
            (bps.toLong() / 8L) * budget.cacheTimeSeconds.toLong()
        } ?: DEFAULT_ESTIMATED_HORIZON_BYTES

        return if (unmetered && !batterySaving) {
            val maxByDisk = (diskBudgetBytes * 75L) / 100L
            estimatedByBitrate.coerceIn(MIN_WIFI_HORIZON_BYTES, maxOf(MIN_WIFI_HORIZON_BYTES, maxByDisk))
        } else {
            val userBytes = preferences.getPlayerCacheSizeMb().toLong() * MEBIBYTE
            val maxMetered = minOf((userBytes * 60L) / 100L, MAX_METERED_HORIZON_BYTES)
            estimatedByBitrate.coerceIn(MIN_METERED_HORIZON_BYTES, maxOf(MIN_METERED_HORIZON_BYTES, maxMetered))
        }
    }

    private fun estimatedBytesForDuration(durationMs: Long): Long {
        val bps = bitrateBps?.takeIf { it > 0 }?.toLong() ?: DEFAULT_FALLBACK_BITRATE_BPS
        return ((bps / 8L) * durationMs) / 1_000L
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
        /** 每次持续拉取的片段尺寸（4 MiB），配合 2 MiB 磁盘分片让进度条与抽帧实时可见。 */
        private const val SEGMENT_CHUNK_BYTES = 4L * MEBIBYTE
        private const val MIN_WIFI_HORIZON_BYTES = 384L * MEBIBYTE
        private const val DEFAULT_ESTIMATED_HORIZON_BYTES = 768L * MEBIBYTE
        private const val MIN_METERED_HORIZON_BYTES = 48L * MEBIBYTE
        private const val MAX_METERED_HORIZON_BYTES = 192L * MEBIBYTE
        private const val FRONTIER_TRUST_WINDOW_BYTES = 32L * MEBIBYTE
        private const val DEFAULT_FALLBACK_BITRATE_BPS = 12_000_000L
        private const val SEEK_LEAD_IN_DURATION_MS = 1_500L
        private const val MIN_SEEK_LEAD_IN_BYTES = 1_536L * 1024L
        private const val MAX_SEEK_LEAD_IN_BYTES = 4L * MEBIBYTE
        private const val MIN_BUFFERED_SEEK_DURATION_MS = 1_800L
        private const val PRIORITY_SEEK_WINDOW_MS = 3_000L
        private const val MIN_CHECK_BYTES = 1L * MEBIBYTE
        private const val MAX_CHECK_BYTES = 4L * MEBIBYTE
        private const val MIN_PRIORITY_SEEK_BYTES = 2L * MEBIBYTE
        private const val MAX_PRIORITY_SEEK_BYTES = 10L * MEBIBYTE
        private const val PRIORITY_SEEK_TIMEOUT_MS = 3_500L
        private const val PRIORITY_SEEK_NETWORK_TIMEOUT_MS = 10_000
        private const val TRAILER_FILTER_MAX_BYTES = 6L * MEBIBYTE
        private const val MERGE_TIME_GAP_MS = 1_500L
        private const val START_POLL_MS = 180L
        private const val INITIAL_SETTLE_DELAY_MS = 250L
        private const val YIELD_POLL_MS = 220L
        private const val IDLE_POLL_MS = 1_000L
        private const val INTER_SEGMENT_DELAY_MS = 10L
        private const val ERROR_BACKOFF_BASE_MS = 1_200L
        private const val PREFETCH_TIMEOUT_MS = 30_000
        private const val MAX_CONSECUTIVE_ERRORS = 4
    }
}
