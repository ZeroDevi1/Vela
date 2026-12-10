package com.vela.app.ui.screens.player

import android.media.MediaExtractor
import android.util.Log
import androidx.media3.common.util.UnstableApi
import java.nio.ByteBuffer
import java.util.Locale

/**
 * 容器真实索引解析出的跳转字节区间（不含视频解码）。
 *
 * @property keyframeMs 起始前向关键帧时间，单位毫秒
 * @property startByte 起始样本在文件中的真实字节偏移
 * @property endByte 覆盖目标播放窗口后的真实字节终点
 * @property coveredDurationMs 该区间预计可流畅播放的时长，单位毫秒
 */
internal data class SeekByteRange(
    val keyframeMs: Long,
    val startByte: Long,
    val endByte: Long,
    val coveredDurationMs: Long,
    val exactEnd: Boolean = true
)

/**
 * 专用于跳转预缓冲的轻量容器索引定位器（仅在 [PlaybackSegmentPrefetcher] 单 IO 协程内使用）。
 *
 * 与缩图抽帧器 [ScrubFrameGrabber] 完全解耦：不创建硬解码器、不碰 EGL/GPU、不共享线程或锁；
 * 直接通过共享磁盘缓存数据源读取 MP4 `moov` / MKV `Cues` 索引（通常已在主播放器起播时落盘），
 * 在毫秒级内解析出目标关键帧起连续播放窗口对应的真实文件字节区间。
 */
@UnstableApi
internal class SeekIndexLocator(
    private val source: ScrubPreviewSource
) {
    private var extractor: MediaExtractor? = null
    private var dataSource: ScrubMediaDataSource? = null
    private var probeBuffer: ByteBuffer? = null
    private var unsupported = false
    private var activeShouldCancel: (() -> Boolean)? = null

    /**
     * 预热打开容器索引。主播放器起播后头尾索引通常已进入共享 SimpleCache，可本地快速完成。
     */
    fun warmUp(shouldCancel: () -> Boolean) {
        if (unsupported || extractor != null) return
        activeShouldCancel = shouldCancel
        try {
            ensureOpened()
        } finally {
            activeShouldCancel = null
        }
    }

    /**
     * 利用真实容器索引解析 [positionMs] 起至少连续 [minDurationMs] 时长对应的文件字节区间。
     * 不支持索引或中途被新跳转打断时返回 null，由调用方降级为估算模式。
     */
    fun locate(
        positionMs: Long,
        minDurationMs: Long,
        totalSize: Long,
        fallbackBytesPerSec: Long,
        shouldCancel: () -> Boolean
    ): SeekByteRange? {
        if (unsupported || minDurationMs <= 0L || shouldCancel()) return null
        activeShouldCancel = shouldCancel
        return try {
            if (!ensureOpened() || shouldCancel()) return null
            val mediaExtractor = extractor ?: return null
            val mediaDataSource = dataSource ?: return null

            val targetUs = positionMs.coerceAtLeast(0L) * 1_000L
            val minDurationUs = minDurationMs.coerceAtLeast(1_000L) * 1_000L
            val startAnchor = probeSampleAnchor(
                extractor = mediaExtractor,
                mediaDataSource = mediaDataSource,
                timeUs = targetUs,
                mode = MediaExtractor.SEEK_TO_PREVIOUS_SYNC
            ) ?: return null
            if (shouldCancel()) return null

            // 从用户目标时刻（而非仅从提前数秒的关键帧）往后覆盖完整窗口，确保切入后仍有 5 秒以上余量。
            val desiredEndUs = maxOf(targetUs, startAnchor.sampleUs) + minDurationUs
            val requiredSpanUs = (desiredEndUs - startAnchor.sampleUs).coerceAtLeast(minDurationUs)
            val nextAnchor = probeSampleAnchor(
                extractor = mediaExtractor,
                mediaDataSource = mediaDataSource,
                timeUs = desiredEndUs,
                mode = MediaExtractor.SEEK_TO_NEXT_SYNC
            )
            if (shouldCancel()) return null

            val validForwardAnchor = nextAnchor
                ?.takeIf { it.sampleUs > startAnchor.sampleUs && it.endByte > startAnchor.startByte }
                ?: probeSampleAnchor(
                    extractor = mediaExtractor,
                    mediaDataSource = mediaDataSource,
                    timeUs = desiredEndUs,
                    mode = MediaExtractor.SEEK_TO_PREVIOUS_SYNC
                )?.takeIf { it.sampleUs > startAnchor.sampleUs && it.endByte > startAnchor.startByte }

            if (validForwardAnchor != null) {
                val spanUs = validForwardAnchor.sampleUs - startAnchor.sampleUs
                val spanBytes = validForwardAnchor.endByte - startAnchor.startByte
                val bytesPerSec = spanBytes.toDouble() / (spanUs.toDouble() / 1_000_000.0)
                if (bytesPerSec in MIN_VALID_BYTES_PER_SEC..MAX_VALID_BYTES_PER_SEC) {
                    val resolvedEndByte = when {
                        spanUs in requiredSpanUs..(requiredSpanUs * 2L) -> validForwardAnchor.endByte
                        else -> startAnchor.startByte + (bytesPerSec * (requiredSpanUs.toDouble() / 1_000_000.0)).toLong()
                    }
                    val clampedEndByte = if (totalSize > 0L) {
                        resolvedEndByte.coerceIn(startAnchor.endByte, totalSize)
                    } else {
                        resolvedEndByte.coerceAtLeast(startAnchor.endByte)
                    }
                    val coveredMs = if (spanUs in requiredSpanUs..(requiredSpanUs * 2L)) {
                        spanUs / 1_000L
                    } else {
                        requiredSpanUs / 1_000L
                    }
                    return SeekByteRange(
                        keyframeMs = startAnchor.sampleUs / 1_000L,
                        startByte = startAnchor.startByte,
                        endByte = clampedEndByte,
                        coveredDurationMs = coveredMs,
                        exactEnd = true
                    )
                }
            }

            if (totalSize > startAnchor.startByte && totalSize - startAnchor.startByte <= MAX_TAIL_COVER_BYTES) {
                return SeekByteRange(
                    keyframeMs = startAnchor.sampleUs / 1_000L,
                    startByte = startAnchor.startByte,
                    endByte = totalSize,
                    coveredDurationMs = requiredSpanUs / 1_000L,
                    exactEnd = true
                )
            }

            // 若后向探针命中 MediaExtractor 内部缓冲未再触发 readAt，仍保留精确的起始关键帧偏移，
            // 按片源码率推算窗口终点，不退回全局线性盲猜。
            val estimatedSpanBytes = (fallbackBytesPerSec.coerceAtLeast(MIN_FALLBACK_BYTES_PER_SEC) *
                (requiredSpanUs / 1_000L)) / 1_000L
            val fallbackEndByte = (startAnchor.startByte + estimatedSpanBytes)
                .coerceAtLeast(startAnchor.endByte)
                .let { if (totalSize > 0L) it.coerceAtMost(totalSize) else it }
            SeekByteRange(
                keyframeMs = startAnchor.sampleUs / 1_000L,
                startByte = startAnchor.startByte,
                endByte = fallbackEndByte,
                coveredDurationMs = requiredSpanUs / 1_000L,
                exactEnd = false
            )
        } catch (error: Exception) {
            Log.d(TAG, "seek index locate failed: ${error.javaClass.simpleName}")
            null
        } finally {
            activeShouldCancel = null
        }
    }

    fun close() {
        activeShouldCancel = null
        runCatching { extractor?.release() }
        extractor = null
        runCatching { dataSource?.close() }
        dataSource = null
        probeBuffer = null
    }

    private data class SampleAnchor(
        val sampleUs: Long,
        val startByte: Long,
        val endByte: Long
    )

    private fun ensureOpened(): Boolean {
        if (extractor != null && dataSource != null) return true
        if (unsupported) return false
        if (isMatroskaSource(source.uri, source.container, source.mimeType)) {
            unsupported = true
            Log.i(PLAYBACK_LOG_TAG, "seekIndex skipped: Matroska container")
            return false
        }
        val factory = source.dataSourceFactory
            ?.takeIf { source.uri.scheme?.lowercase(Locale.ROOT) in REMOTE_SCHEMES }
            ?: run {
                unsupported = true
                return false
            }

        val mediaDataSource = ScrubMediaDataSource(
            factory = factory,
            uri = source.uri,
            cacheKey = source.cacheKey,
            shouldCancel = { activeShouldCancel?.invoke() == true }
        )
        var mediaExtractor: MediaExtractor? = null
        try {
            if (mediaDataSource.isMatroskaHeader()) {
                mediaDataSource.close()
                unsupported = true
                Log.i(PLAYBACK_LOG_TAG, "seekIndex skipped: Matroska EBML header")
                return false
            }
            val created = MediaExtractor()
            mediaExtractor = created
            created.setDataSource(mediaDataSource)
            val videoTrack = selectVideoTrack(created)
            if (videoTrack < 0) {
                created.release()
                mediaDataSource.close()
                unsupported = true
                return false
            }
            created.selectTrack(videoTrack)
            extractor = created
            dataSource = mediaDataSource
            return true
        } catch (error: Exception) {
            runCatching { mediaExtractor?.release() }
            runCatching { mediaDataSource.close() }
            // 若是用户新操作主动取消则允许后续重试，否则熔断标记为不支持索引，避免每次跳转空耗。
            if (activeShouldCancel?.invoke() != true) {
                unsupported = true
                Log.i(PLAYBACK_LOG_TAG, "seekIndex unsupported: ${error.javaClass.simpleName}")
            }
            return false
        }
    }

    private fun probeSampleAnchor(
        extractor: MediaExtractor,
        mediaDataSource: ScrubMediaDataSource,
        timeUs: Long,
        mode: Int
    ): SampleAnchor? {
        mediaDataSource.beginReadTracking()
        return try {
            extractor.seekTo(timeUs, mode)
            val sampleUs = extractor.sampleTime
            if (sampleUs < 0L) return null
            val sampleSize = extractor.sampleSize
            val neededCapacity = when {
                sampleSize in 1L..MAX_PROBE_SAMPLE_BYTES -> sampleSize.toInt()
                sampleSize <= 0L -> DEFAULT_PROBE_BUFFER_BYTES
                else -> 0
            }
            if (neededCapacity > 0) {
                val buf = ensureProbeBuffer(neededCapacity)
                buf.clear()
                runCatching { extractor.readSampleData(buf, 0) }
            }
            val tracked = mediaDataSource.finishReadTracking() ?: return null
            SampleAnchor(
                sampleUs = sampleUs,
                startByte = tracked.first,
                endByte = tracked.last
            )
        } catch (_: Exception) {
            mediaDataSource.finishReadTracking()
            null
        }
    }

    private fun ensureProbeBuffer(minCapacity: Int): ByteBuffer {
        val current = probeBuffer
        if (current != null && current.capacity() >= minCapacity) return current
        val allocated = ByteBuffer.allocate(maxOf(minCapacity, DEFAULT_PROBE_BUFFER_BYTES))
        probeBuffer = allocated
        return allocated
    }

    private companion object {
        private const val TAG = "SeekIndexLocator"
        private const val PLAYBACK_LOG_TAG = "Vela-Playback"
        private const val DEFAULT_PROBE_BUFFER_BYTES = 256 * 1024
        private const val MAX_PROBE_SAMPLE_BYTES = 8L * 1024L * 1024L
        private const val MIN_VALID_BYTES_PER_SEC = 4.0 * 1024.0
        private const val MAX_VALID_BYTES_PER_SEC = 80.0 * 1024.0 * 1024.0
        private const val MIN_FALLBACK_BYTES_PER_SEC = 512L * 1024L
        private const val MAX_TAIL_COVER_BYTES = 48L * 1024L * 1024L
        private val REMOTE_SCHEMES = setOf("http", "https")

        private fun selectVideoTrack(extractor: MediaExtractor): Int {
            for (index in 0 until extractor.trackCount) {
                val mime = extractor.getTrackFormat(index).getString(android.media.MediaFormat.KEY_MIME).orEmpty()
                if (mime.startsWith("video/")) return index
            }
            return -1
        }
    }
}
