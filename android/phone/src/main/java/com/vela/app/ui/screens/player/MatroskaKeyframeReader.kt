package com.vela.app.ui.screens.player

import android.content.Context
import android.media.MediaDataSource
import android.media.MediaFormat
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.util.Log
import androidx.media3.common.C
import androidx.media3.common.DataReader
import androidx.media3.common.Format
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.ParsableByteArray
import androidx.media3.common.util.UnstableApi
import androidx.media3.extractor.DefaultExtractorInput
import androidx.media3.extractor.DiscardingTrackOutput
import androidx.media3.extractor.Extractor
import androidx.media3.extractor.ExtractorOutput
import androidx.media3.extractor.PositionHolder
import androidx.media3.extractor.SeekMap
import androidx.media3.extractor.TrackOutput
import androidx.media3.extractor.mkv.MatroskaExtractor
import androidx.media3.extractor.text.DefaultSubtitleParserFactory
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import kotlin.math.abs

/**
 * 纯 JVM 的 Matroska / WebM 关键帧抽取器（基于 Media3 [MatroskaExtractor]）。
 *
 * 彻底绕开 Android 原生 `libmkvextractor.so` 在自定义数据源上可能触发的死循环问题，
 * 直接复用 [ScrubMediaDataSource]（读穿主播放器的 `SimpleCache` 与 302 重定向缓存），
 * 通过 MKV `Cues` 索引定向 Range 拉取离目标最近的关键帧样本送入硬解管线。
 */
@UnstableApi
internal class MatroskaKeyframeReader(
    private val randomAccess: RandomAccessMediaReader
) : Closeable {
    data class KeyframeSample(
        val timeUs: Long,
        val data: ByteArray
    )

    private val extractor = MatroskaExtractor(DefaultSubtitleParserFactory(), 0)
    private val positionHolder = PositionHolder()
    private val videoTrackOutput = KeyframeCaptureTrackOutput()
    private val discardingOutput = DiscardingTrackOutput()

    private var videoTrackId = C.INDEX_UNSET
    private var videoFormat: Format? = null
    private var seekMap: SeekMap? = null
    private var initialized = false

    val mediaFormat: MediaFormat?
        get() = videoFormat?.let { MediaFormatUtil.createMediaFormatFromFormat(it) }

    /**
     * 解析 MKV 头、视频轨格式与 `Cues` 关键帧索引。
     * 一旦拿到视频轨格式与可定位的 `SeekMap` 即立刻停止读取，不扫描正文数据。
     */
    fun initialize(shouldCancel: () -> Boolean): Boolean {
        if (initialized) return videoFormat != null && seekMap?.isSeekable == true
        initialized = true
        extractor.init(object : ExtractorOutput {
            override fun track(id: Int, type: Int): TrackOutput {
                if (type == C.TRACK_TYPE_VIDEO && videoTrackId == C.INDEX_UNSET) {
                    videoTrackId = id
                    return videoTrackOutput
                }
                return discardingOutput
            }

            override fun endTracks() = Unit

            override fun seekMap(seekMap: SeekMap) {
                this@MatroskaKeyframeReader.seekMap = seekMap
            }
        })

        var position = 0L
        var input = createInput(position)
        var steps = 0
        try {
            while (!shouldCancel() && steps < MAX_INIT_READ_STEPS) {
                steps++
                if (videoFormat != null && seekMap?.isSeekable == true) {
                    return true
                }
                val result = extractor.read(input, positionHolder)
                when (result) {
                    Extractor.RESULT_CONTINUE -> {
                        // 某些 MKV 的 Cues 在片尾，若一直顺序读超过预算说明无可用索引。
                        if (input.position > MAX_LINEAR_HEADER_SCAN_BYTES && seekMap == null) {
                            return false
                        }
                    }
                    Extractor.RESULT_SEEK -> {
                        position = positionHolder.position
                        if (position < 0L) return false
                        input = createInput(position)
                    }
                    Extractor.RESULT_END_OF_INPUT -> break
                }
            }
        } catch (error: Exception) {
            Log.w(TAG, "mkv init failed: ${error.javaClass.simpleName}")
            return false
        }
        return videoFormat != null && seekMap?.isSeekable == true
    }

    /**
     * 通过 `Cues` 索引定位到离 [positionUs] 最近的关键帧，仅读取该关键帧所属的一小段数据。
     */
    fun readClosestKeyframe(
        positionUs: Long,
        shouldCancel: () -> Boolean,
        isKnownKeyframe: (Long) -> Boolean
    ): KeyframeSample? {
        val map = seekMap?.takeIf { it.isSeekable } ?: return null
        val clampedUs = positionUs.coerceAtLeast(0L)
        val seekPoints = map.getSeekPoints(clampedUs)
        val first = seekPoints.first
        val second = seekPoints.second
        val chosen = if (abs(second.timeUs - clampedUs) < abs(first.timeUs - clampedUs)) second else first
        if (chosen.timeUs >= 0L && isKnownKeyframe(chosen.timeUs / 1_000L)) {
            return KeyframeSample(chosen.timeUs, ByteArray(0))
        }
        if (chosen.position < 0L) return null

        videoTrackOutput.resetCapture()
        extractor.seek(chosen.position, chosen.timeUs.coerceAtLeast(0L))
        var position = chosen.position
        var input = createInput(position)
        var steps = 0
        try {
            while (!shouldCancel() && steps < MAX_KEYFRAME_READ_STEPS) {
                steps++
                videoTrackOutput.capturedKeyframe?.let { return it }
                val result = extractor.read(input, positionHolder)
                videoTrackOutput.capturedKeyframe?.let { return it }
                when (result) {
                    Extractor.RESULT_CONTINUE -> {
                        if (input.position - chosen.position > MAX_KEYFRAME_SCAN_BYTES) return null
                    }
                    Extractor.RESULT_SEEK -> {
                        position = positionHolder.position
                        if (position < 0L) return null
                        input = createInput(position)
                    }
                    Extractor.RESULT_END_OF_INPUT -> break
                }
            }
        } catch (error: Exception) {
            Log.d(TAG, "mkv keyframe read failed: ${error.javaClass.simpleName}")
            return null
        }
        return videoTrackOutput.capturedKeyframe
    }

    override fun close() {
        runCatching { extractor.release() }
        runCatching { randomAccess.close() }
    }

    private fun createInput(position: Long): DefaultExtractorInput {
        val totalSize = randomAccess.size.let { if (it > 0L) it else C.LENGTH_UNSET.toLong() }
        val reader = PositionedDataReader(randomAccess, position)
        return DefaultExtractorInput(reader, position, totalSize)
    }

    private inner class KeyframeCaptureTrackOutput : TrackOutput {
        private val sampleBuffer = ByteArrayOutputStream(64 * 1024)
        private val tempChunk = ByteArray(16 * 1024)
        var capturedKeyframe: KeyframeSample? = null
            private set

        fun resetCapture() {
            sampleBuffer.reset()
            capturedKeyframe = null
        }

        override fun format(format: Format) {
            videoFormat = format
        }

        override fun sampleData(
            input: DataReader,
            length: Int,
            allowEndOfInput: Boolean,
            sampleDataPart: Int
        ): Int {
            val toRead = minOf(length, tempChunk.size)
            val read = input.read(tempChunk, 0, toRead)
            if (read == C.RESULT_END_OF_INPUT) {
                if (allowEndOfInput) return C.RESULT_END_OF_INPUT
                throw IOException("Unexpected EOF while reading MKV sample")
            }
            if (capturedKeyframe == null && sampleBuffer.size() + read <= MAX_SAMPLE_BYTES) {
                sampleBuffer.write(tempChunk, 0, read)
            }
            return read
        }

        override fun sampleData(data: ParsableByteArray, length: Int, sampleDataPart: Int) {
            if (capturedKeyframe == null && sampleBuffer.size() + length <= MAX_SAMPLE_BYTES) {
                val start = data.position
                sampleBuffer.write(data.data, start, length)
            }
            data.skipBytes(length)
        }

        override fun sampleMetadata(
            timeUs: Long,
            flags: Int,
            size: Int,
            offset: Int,
            cryptoData: TrackOutput.CryptoData?
        ) {
            val isKey = (flags and C.BUFFER_FLAG_KEY_FRAME) != 0
            if (capturedKeyframe == null && isKey && size > 0 && sampleBuffer.size() >= size) {
                val raw = sampleBuffer.toByteArray()
                val end = (raw.size - offset).coerceIn(0, raw.size)
                val start = (end - size).coerceAtLeast(0)
                if (end > start) {
                    capturedKeyframe = KeyframeSample(
                        timeUs = timeUs,
                        data = raw.copyOfRange(start, end)
                    )
                }
            }
            sampleBuffer.reset()
        }
    }

    private class PositionedDataReader(
        private val source: RandomAccessMediaReader,
        startPosition: Long
    ) : DataReader {
        private var cursor = startPosition

        override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
            if (length == 0) return 0
            val count = source.readAt(cursor, buffer, offset, length)
            if (count <= 0) return C.RESULT_END_OF_INPUT
            cursor += count
            return count
        }
    }

    interface RandomAccessMediaReader : Closeable {
        val size: Long
        fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int
    }

    companion object {
        private const val TAG = "MatroskaKeyframeReader"
        private const val MAX_INIT_READ_STEPS = 2_000
        private const val MAX_LINEAR_HEADER_SCAN_BYTES = 8L * 1024L * 1024L
        private const val MAX_KEYFRAME_READ_STEPS = 512
        private const val MAX_KEYFRAME_SCAN_BYTES = 16L * 1024L * 1024L
        private const val MAX_SAMPLE_BYTES = 12 * 1024 * 1024

        fun fromMediaDataSource(source: MediaDataSource): RandomAccessMediaReader =
            object : RandomAccessMediaReader {
                override val size: Long
                    get() = runCatching { source.size }.getOrDefault(-1L)

                override fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int =
                    source.readAt(position, buffer, offset, size)

                override fun close() = source.close()
            }

        fun fromLocalUri(context: Context, uri: Uri): RandomAccessMediaReader? {
            return when (uri.scheme?.lowercase()) {
                "file" -> uri.path?.let { path ->
                    val raf = RandomAccessFile(File(path), "r")
                    object : RandomAccessMediaReader {
                        override val size: Long = raf.length()
                        override fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int {
                            if (position >= this.size) return -1
                            raf.seek(position)
                            return raf.read(buffer, offset, size)
                        }
                        override fun close() = raf.close()
                    }
                }
                "content" -> {
                    val pfd = context.contentResolver.openFileDescriptor(uri, "r") ?: return null
                    val fis = ParcelFileDescriptor.AutoCloseInputStream(pfd)
                    val channel = fis.channel
                    object : RandomAccessMediaReader {
                        override val size: Long = runCatching { channel.size() }.getOrDefault(-1L)
                        override fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int {
                            val buf = java.nio.ByteBuffer.wrap(buffer, offset, size)
                            val read = channel.read(buf, position)
                            return if (read <= 0) -1 else read
                        }
                        override fun close() = fis.close()
                    }
                }
                else -> null
            }
        }
    }
}
