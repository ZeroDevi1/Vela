package com.vela.app.ui.screens.player

import android.content.Context
import android.os.SystemClock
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
    private val readFrontierBytes: () -> Long,
    private val playerBufferAheadMs: () -> Long = { Long.MAX_VALUE },
    private val isPlayerPaused: () -> Boolean = { false },
    private val isAppInBackground: () -> Boolean = { false },
    private val isThermallyThrottled: () -> Boolean = { false },
    private val playbackSpeed: () -> Float = { 1f }
) {
    private class PrioritySeekRequest(
        val id: Long,
        val targetMs: Long,
        val totalDurationMs: Long,
        val onProgress: ((Float) -> Unit)? = null,
        val done: CompletableDeferred<Boolean> = CompletableDeferred()
    )

    private val appContext = context.applicationContext
    private val preferences = PlayerPreferences(appContext)
    private val indexLocator = SeekIndexLocator(source)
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
            try {
                runLoop()
            } finally {
                indexLocator.close()
            }
        }
    }

    /** 用户跳转进度时调用，立即打断旧位置的预取并重新锚定到新位置。 */
    fun notifySeek() {
        seekEpoch.incrementAndGet()
        wakeupSignal.trySend(Unit)
    }

    /** 前后台、暂停或倍速等状态变化时唤醒循环，及时让位或恢复预取。 */
    fun notifyStateChanged() {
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
     * 高优先级预取目标跳转位置至少 5 秒可连续播放的真实数据窗口，直到目标段落盘或超时。
     *
     * 调用期间主播放器继续正常播放当前内容，画面与声音均不中断；返回 true 表示目标段已完整落盘。
     */
    suspend fun awaitPrioritySeekPrefetch(
        targetMs: Long,
        totalDurationMs: Long,
        timeoutMs: Long = PRIORITY_SEEK_TIMEOUT_MS,
        onProgress: ((Float) -> Unit)? = null
    ): Boolean {
        if (totalDurationMs <= 0L || effectiveCacheKey().isBlank()) return false
        if (job?.isActive != true) return false

        val request = PrioritySeekRequest(
            id = priorityRequestSeq.incrementAndGet(),
            targetMs = targetMs.coerceIn(0L, totalDurationMs),
            totalDurationMs = totalDurationMs,
            onProgress = onProgress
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
        var indexWarmedUp = false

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

            // 应用退至后台时彻底挂起预取，避免后台持续占用 Wi-Fi、CPU 与闪存写盘导致发热耗电。
            if (isAppInBackground()) {
                sleepOrWake(BACKGROUND_POLL_MS)
                continue
            }

            // 设备热节流且主播放器前向缓冲尚安全时，暂停投机性后台写盘预取（仍即时响应主动跳转预缓冲）。
            if (isThermallyThrottled() && playerBufferAheadMs() >= THERMAL_SAFE_BUFFER_MS) {
                sleepOrWake(BACKGROUND_POLL_MS)
                continue
            }

            // 起播稳定且主播放器缓冲充裕（或用户暂停蓄水）时再预热容器索引，避免弱网开播初期抢占主链路带宽。
            if (!indexWarmedUp && !shouldYieldToMainPlayer()) {
                indexWarmedUp = true
                indexLocator.warmUp {
                    job?.isActive != true || activePrioritySeek != null || isAppInBackground() || shouldYieldToMainPlayer()
                }
                if (activePrioritySeek != null) continue
            }

            if (shouldYieldToMainPlayer()) {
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
            val rawHorizonBytes = computeHorizonBytes(unmetered, batterySaving)
            // 前台暂停时最多向前蓄水一小段即可，防止长时间暂停把数百 MiB 写满闪存造成持续发热。
            val horizonBytes = if (isPlayerPaused()) {
                minOf(rawHorizonBytes, PAUSED_PREFETCH_HORIZON_BYTES)
            } else {
                rawHorizonBytes
            }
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

            val preferredChunkBytes = when {
                consecutiveErrors > 0 -> WEAK_NETWORK_CHUNK_BYTES
                (bitrateBps ?: 0) >= HIGH_BITRATE_THRESHOLD_BPS && unmetered -> HIGH_BITRATE_SEGMENT_CHUNK_BYTES
                else -> SEGMENT_CHUNK_BYTES
            }
            val chunkBytes = minOf(preferredChunkBytes, targetEnd - cursor)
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
                            !isAppInBackground() &&
                            !shouldYieldToMainPlayer()
                    }
                )
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                consecutiveErrors++
                Log.d(TAG, "segment prefetch error #$consecutiveErrors at $cursor: ${error.javaClass.simpleName}")
                val shift = (consecutiveErrors - 1).coerceIn(0, 4)
                val backoffMs = (ERROR_BACKOFF_BASE_MS shl shift).coerceAtMost(MAX_ERROR_BACKOFF_MS)
                sleepOrWake(backoffMs)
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
        val startedAtMs = SystemClock.elapsedRealtime()
        val unmetered = PlayerUtils.isUnmeteredNetwork(appContext)
        val maxWindowBytes = if (unmetered) MAX_PRIORITY_SEEK_WIFI_BYTES else MAX_PRIORITY_SEEK_METERED_BYTES

        // 优先利用独立轻量容器索引解析目标关键帧起至少 5.5 秒的精确字节区间，摆脱高 VBR 片源线性盲猜脱靶问题。
        val locateStartedAtMs = SystemClock.elapsedRealtime()
        val fallbackBytesPerSec = estimatedBytesForDuration(1_000L)
        val indexedRange = indexLocator.locate(
            positionMs = request.targetMs,
            minDurationMs = PRIORITY_SEEK_WINDOW_MS,
            totalSize = totalSize,
            fallbackBytesPerSec = fallbackBytesPerSec,
            shouldCancel = { job?.isActive != true || activePrioritySeek !== request }
        )
        val locateMs = SystemClock.elapsedRealtime() - locateStartedAtMs

        if (activePrioritySeek !== request || job?.isActive != true) {
            request.done.complete(false)
            return -1L
        }

        val startByte: Long
        val targetEnd: Long
        val locateMode: String
        val resolvedKeyframeMs: Long
        if (indexedRange != null) {
            locateMode = if (indexedRange.exactEnd) "index" else "index-start"
            resolvedKeyframeMs = indexedRange.keyframeMs
            // 往前垫 1 MiB 覆盖容器 Cluster 头与前置交织音频，往后垫 1 MiB 并向上对齐 512 KiB 块边界，
            // 与 MpvPlaybackCache 的 512 KiB 读取块完全对齐，避免末块触发多余网络 Range 请求。
            startByte = alignDown((indexedRange.startByte - SEEK_INDEX_PRE_PADDING_BYTES).coerceAtLeast(0L))
            val desiredEnd = alignUp((indexedRange.endByte + SEEK_INDEX_POST_PADDING_BYTES).coerceAtMost(totalSize))
                .coerceAtMost(totalSize)
            val minEnd = alignUp((startByte + MIN_PRIORITY_SEEK_BYTES).coerceAtMost(totalSize))
                .coerceAtMost(totalSize)
            val maxEnd = alignUp((startByte + maxWindowBytes).coerceAtMost(totalSize))
                .coerceAtMost(totalSize)
            targetEnd = desiredEnd.coerceIn(minEnd, maxOf(minEnd, maxEnd))
        } else {
            locateMode = "estimate"
            resolvedKeyframeMs = request.targetMs
            val targetByte = ((request.targetMs.toDouble() / request.totalDurationMs.toDouble()) * totalSize)
                .toLong()
                .coerceIn(0L, totalSize - 1L)
            val leadInBytes = estimatedBytesForDuration(SEEK_LEAD_IN_DURATION_MS)
                .coerceIn(MIN_SEEK_LEAD_IN_BYTES, MAX_SEEK_LEAD_IN_BYTES)
            startByte = alignDown((targetByte - leadInBytes).coerceAtLeast(0L))
            val desiredSpan = estimatedBytesForDuration(PRIORITY_SEEK_WINDOW_MS)
                .coerceIn(MIN_PRIORITY_SEEK_BYTES, maxWindowBytes)
            targetEnd = alignUp((targetByte + desiredSpan).coerceAtMost(totalSize)).coerceAtMost(totalSize)
        }

        val totalNeedBytes = (targetEnd - startByte).coerceAtLeast(1L)
        var fetchCursor = startByte
        var cachedBytes = 0L
        var fetchedBytes = 0L
        var failed = false

        // 逐个补齐目标区间内的所有未落盘缺口，确保整段连续可用后再返回就绪。
        while (fetchCursor < targetEnd && activePrioritySeek === request && job?.isActive == true) {
            val alreadyCached = PlayerUtils.getContiguousCachedBytes(
                context = appContext,
                cacheKey = cacheKey,
                position = fetchCursor,
                maxLength = targetEnd - fetchCursor
            )
            if (alreadyCached > 0L) {
                fetchCursor += alreadyCached
                cachedBytes += alreadyCached
                val progress = ((fetchCursor - startByte).toFloat() / totalNeedBytes.toFloat()).coerceIn(0f, 1f)
                request.onProgress?.invoke(progress)
                continue
            }

            val gapLength = targetEnd - fetchCursor
            val baseCompleted = fetchCursor - startByte
            val fetched = try {
                PlayerUtils.prefetchStreamingRange(
                    context = appContext,
                    streamUri = source.uri,
                    cacheKey = source.cacheKey,
                    startPosition = fetchCursor,
                    maxBytes = gapLength,
                    requestHeaders = source.requestHeaders,
                    timeoutMs = PRIORITY_SEEK_NETWORK_TIMEOUT_MS,
                    shouldContinue = {
                        job?.isActive == true && activePrioritySeek === request
                    },
                    onProgress = { deltaRead ->
                        val progress = ((baseCompleted + deltaRead).toFloat() / totalNeedBytes.toFloat())
                            .coerceIn(0f, 1f)
                        request.onProgress?.invoke(progress)
                    }
                )
            } catch (cancelled: CancellationException) {
                request.done.complete(false)
                throw cancelled
            } catch (error: Exception) {
                Log.w(PLAYBACK_LOG_TAG, "seekPrebuffer error at $fetchCursor: ${error.javaClass.simpleName}")
                failed = true
                0L
            }

            if (fetched <= 0L) {
                failed = true
                break
            }
            fetchCursor += fetched
            fetchedBytes += fetched
        }

        val coveredAll = fetchCursor >= targetEnd
        val success = activePrioritySeek === request && !failed && coveredAll
        if (success) {
            request.onProgress?.invoke(1f)
        }
        val elapsedMs = SystemClock.elapsedRealtime() - startedAtMs
        Log.i(
            PLAYBACK_LOG_TAG,
            "seekPrebuffer mode=$locateMode targetMs=${request.targetMs} keyframeMs=$resolvedKeyframeMs " +
                "range=$startByte..$targetEnd needKB=${totalNeedBytes / 1024L} cachedKB=${cachedBytes / 1024L} " +
                "fetchedKB=${fetchedBytes / 1024L} locateMs=$locateMs elapsedMs=$elapsedMs ready=$success"
        )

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

    /**
     * 主播放器正在缓冲、拖动预览、处于高倍速或前向内存缓冲尚未达到安全水位时让出带宽；
     * 前台暂停期间允许小幅向共享磁盘缓存蓄水（受 [PAUSED_PREFETCH_HORIZON_BYTES] 封顶），退后台后彻底停拉。
     */
    private fun shouldYieldToMainPlayer(): Boolean {
        if (isAppInBackground() || isPlayerLoading() || isScrubbingActive()) return true
        if (isPlayerPaused()) return false
        val speed = playbackSpeed().coerceAtLeast(1f)
        // 高倍速播放时主播放器码率与磁盘读取成倍放大，主动让出带宽与 SimpleCache 锁避免抢占导致卡顿。
        if (speed >= HIGH_SPEED_YIELD_THRESHOLD) return true
        val baseSafeBufferMs = if ((bitrateBps ?: 0) >= HIGH_BITRATE_THRESHOLD_BPS) {
            MAIN_PLAYER_SAFE_BUFFER_HIGH_BITRATE_MS
        } else {
            MAIN_PLAYER_SAFE_BUFFER_DEFAULT_MS
        }
        val minSafeBufferMs = (baseSafeBufferMs * speed).toLong()
        val duration = durationMs()
        val position = currentPositionMs().coerceAtLeast(0L)
        val remainingMs = if (duration > 0L) (duration - position).coerceAtLeast(0L) else Long.MAX_VALUE
        val required = minOf(minSafeBufferMs, (remainingMs - END_OF_FILE_MARGIN_MS).coerceAtLeast(0L))
        return playerBufferAheadMs() < required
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
        if (frontier in 1L until totalSize) {
            // MPV 代理读流的 frontier 是真实解复用读取字节前沿：高 VBR 蓝光/VR 片源与线性时间估算
            // 常相差数百 MiB，直接以 frontier 为锚点才能确保预取命中即将播放的数据而不浪费弱网带宽。
            val nearEnd = duration > 0L && position >= (duration * 85L) / 100L
            val tailThreshold = (totalSize * 95L) / 100L
            if (nearEnd || frontier < tailThreshold) {
                return frontier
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

        return if (!batterySaving) {
            val maxByDisk = (diskBudgetBytes * 75L) / 100L
            val minHorizon = if (unmetered) MIN_WIFI_HORIZON_BYTES else MIN_METERED_HORIZON_BYTES
            estimatedByBitrate.coerceIn(minHorizon, maxOf(minHorizon, maxByDisk))
        } else {
            val userBytes = preferences.getPlayerCacheSizeMb().toLong() * MEBIBYTE
            val maxBattery = minOf((userBytes * 60L) / 100L, MAX_METERED_HORIZON_BYTES)
            estimatedByBitrate.coerceIn(MIN_METERED_HORIZON_BYTES, maxOf(MIN_METERED_HORIZON_BYTES, maxBattery))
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

    private fun alignUp(offset: Long): Long {
        if (offset <= 0L) return 0L
        return ((offset + ALIGN_BLOCK_BYTES - 1L) / ALIGN_BLOCK_BYTES) * ALIGN_BLOCK_BYTES
    }

    private companion object {
        private const val TAG = "PlaybackSegmentPrefetch"
        private const val PLAYBACK_LOG_TAG = "Vela-Playback"
        private const val MEBIBYTE = 1024L * 1024L
        private const val ALIGN_BLOCK_BYTES = 512L * 1024L
        /** 每次持续拉取的片段尺寸（4 MiB），配合 2 MiB 磁盘分片让进度条与抽帧实时可见。 */
        private const val SEGMENT_CHUNK_BYTES = 4L * MEBIBYTE
        private const val HIGH_BITRATE_SEGMENT_CHUNK_BYTES = 8L * MEBIBYTE
        private const val WEAK_NETWORK_CHUNK_BYTES = 2L * MEBIBYTE
        private const val HIGH_BITRATE_THRESHOLD_BPS = 40_000_000
        private const val MAIN_PLAYER_SAFE_BUFFER_DEFAULT_MS = 12_000L
        private const val MAIN_PLAYER_SAFE_BUFFER_HIGH_BITRATE_MS = 20_000L
        private const val THERMAL_SAFE_BUFFER_MS = 12_000L
        private const val END_OF_FILE_MARGIN_MS = 3_000L
        private const val MIN_WIFI_HORIZON_BYTES = 1024L * MEBIBYTE
        private const val DEFAULT_ESTIMATED_HORIZON_BYTES = 2048L * MEBIBYTE
        private const val MIN_METERED_HORIZON_BYTES = 512L * MEBIBYTE
        private const val MAX_METERED_HORIZON_BYTES = 2048L * MEBIBYTE
        private const val DEFAULT_FALLBACK_BITRATE_BPS = 12_000_000L
        /** 精确索引命中的前后保护垫片：覆盖容器头、交织音频与帧尾数据。 */
        private const val SEEK_INDEX_PRE_PADDING_BYTES = 1L * MEBIBYTE
        private const val SEEK_INDEX_POST_PADDING_BYTES = 1L * MEBIBYTE
        /** 无索引回退估算时放宽关键帧回溯窗口，覆盖长 GOP。 */
        private const val SEEK_LEAD_IN_DURATION_MS = 3_500L
        private const val MIN_SEEK_LEAD_IN_BYTES = 2L * MEBIBYTE
        private const val MAX_SEEK_LEAD_IN_BYTES = 8L * MEBIBYTE
        private const val MIN_BUFFERED_SEEK_DURATION_MS = 5_000L
        /** 跳转预缓冲目标时长（5.5 秒），确保起跳后有 5 秒以上连续自然帧播放余量。 */
        private const val PRIORITY_SEEK_WINDOW_MS = 5_500L
        private const val MIN_CHECK_BYTES = 2L * MEBIBYTE
        private const val MAX_CHECK_BYTES = 12L * MEBIBYTE
        private const val MIN_PRIORITY_SEEK_BYTES = 2L * MEBIBYTE
        private const val MAX_PRIORITY_SEEK_WIFI_BYTES = 48L * MEBIBYTE
        private const val MAX_PRIORITY_SEEK_METERED_BYTES = 24L * MEBIBYTE
        private const val PRIORITY_SEEK_TIMEOUT_MS = 12_000L
        private const val PRIORITY_SEEK_NETWORK_TIMEOUT_MS = 15_000
        private const val TRAILER_FILTER_MAX_BYTES = 6L * MEBIBYTE
        private const val MERGE_TIME_GAP_MS = 1_500L
        private const val START_POLL_MS = 180L
        private const val INITIAL_SETTLE_DELAY_MS = 250L
        private const val YIELD_POLL_MS = 220L
        private const val IDLE_POLL_MS = 1_000L
        private const val BACKGROUND_POLL_MS = 2_000L
        /** 前台暂停时最多向前预蓄 64 MiB，避免长时间暂停持续满速写盘发热。 */
        private const val PAUSED_PREFETCH_HORIZON_BYTES = 64L * MEBIBYTE
        private const val HIGH_SPEED_YIELD_THRESHOLD = 1.5f
        private const val INTER_SEGMENT_DELAY_MS = 10L
        private const val ERROR_BACKOFF_BASE_MS = 1_500L
        private const val MAX_ERROR_BACKOFF_MS = 30_000L
        private const val PREFETCH_TIMEOUT_MS = 30_000
    }
}
