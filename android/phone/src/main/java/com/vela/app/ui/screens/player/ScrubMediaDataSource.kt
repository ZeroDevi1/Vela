package com.vela.app.ui.screens.player

import android.content.Context
import android.media.MediaDataSource
import android.net.Uri
import androidx.media3.common.C
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSpec
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.io.InterruptedIOException
import java.util.Locale

/**
 * 让 MediaExtractor 和 MPV 的代理描述符通过 Media3 数据源读取直链。
 *
 * 系统自带的 HTTP 抽取路径每次 seek 都会断开重连，并在后台一路预读到十几 MB，
 * 与主播放器抢带宽。这里改成按需读取：只拉解复用器真正要的字节，已缓冲、已播过的
 * 区间直接命中播放器的磁盘缓存。
 *
 * 解复用器（尤其是 MKV）会在同一区域内来回做大量小读取。按 [blockSize]
 * 对齐读取并在内存里保留最近 [maxBlocks] 块，目标块就在当前流前方不远处时
 * 顺读过去而不是重开连接；淘汰的满块放回 [recycledBlocks] 复用，避免 ART 大对象区 GC 抖动。
 *
 * 每个实例只在所属的抽帧线程或代理描述符线程使用。
 *
 * @param factory 读穿播放器缓存的数据源工厂
 * @param uri 直链地址
 * @param cacheKey 主播放器使用的缓存键；为 null 时按地址缓存
 */
@UnstableApi
internal class ScrubMediaDataSource(
    factory: DataSource.Factory,
    private val uri: Uri,
    private val cacheKey: String?,
    knownSize: Long? = null,
    private val blockSize: Int = DEFAULT_BLOCK_SIZE,
    private val maxBlocks: Int = DEFAULT_MAX_BLOCKS,
    private val forwardSkipLimit: Long = DEFAULT_FORWARD_SKIP_LIMIT,
    private val maxReadRetries: Int = 0,
    private val shouldCancel: (() -> Boolean)? = null
) : MediaDataSource() {
    private val source: DataSource = factory.createDataSource()
    /** 当前是否有已打开的顺序读取流。 */
    private var opened = false
    /** 顺序流下一次读取对应的文件偏移，单位字节；始终落在块边界上。 */
    private var streamPosition = 0L
    /** 文件总长度，单位字节。第一次打开后确定；服务端没有给出时为 -1。 */
    private var totalSize = knownSize ?: SIZE_UNKNOWN
    /** 是否已经尝试过解析文件长度。 */
    private var sizeResolved = knownSize != null
    /** 淘汰出来的满尺寸块缓冲池，避免频繁分配 128 KiB / 256 KiB 大数组。 */
    private val recycledBlocks = ArrayDeque<ByteArray>(MAX_RECYCLED_BLOCKS)
    /** 单线程读取观测状态：记录窗口内所有读取片段，结束时仅合并锚点附近连续簇，避免漏掉关键帧起始字节。 */
    private var trackingReads = false
    private val trackedReads = ArrayList<LongRange>(16)
    /** 最近读过的块，键是块序号；按访问顺序淘汰。最后一块可能短于 [blockSize]。 */
    private val blocks = object : LinkedHashMap<Long, ByteArray>(maxBlocks, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<Long, ByteArray>): Boolean {
            if (size <= maxBlocks) return false
            if (eldest.value.size == blockSize && recycledBlocks.size < MAX_RECYCLED_BLOCKS) {
                recycledBlocks.addLast(eldest.value)
            }
            return true
        }
    }

    override fun getSize(): Long {
        if (!sizeResolved) openAt(0L)
        return totalSize
    }

    /**
     * 探测流头部是否为 EBML/Matroska 魔数（`1A 45 DF A3`，覆盖 MKV 与 WebM）。
     *
     * 读取偏移 0 会直接命中或填充首块缓存，对 MP4 等后续交由 `MediaExtractor` 解析的容器不产生额外网络开销。
     */
    fun isMatroskaHeader(): Boolean {
        val header = ByteArray(EBML_MAGIC.size)
        val read = readAt(0L, header, 0, header.size)
        return read >= EBML_MAGIC.size && header.contentEquals(EBML_MAGIC)
    }

    /** 开始观测所属线程上的真实文件读取位置，用于捕获容器索引对应的字节偏移。 */
    fun beginReadTracking() {
        trackingReads = true
        trackedReads.clear()
    }

    /**
     * 结束观测并返回围绕最后一次读取锚点合并后的真实样本字节区间 `[minStart, maxEnd]`。
     *
     * Android MediaExtractor 在 seekTo 时可能先读远处索引再向前预读多个样本；
     * 以最后一次读取为锚点向前回溯合并邻近区间（4 MiB 内），既排除远处索引干扰，
     * 又不会因为预读推进而漏掉关键帧最前面的字节。
     */
    fun finishReadTracking(): LongRange? {
        trackingReads = false
        if (trackedReads.isEmpty()) return null
        val anchor = trackedReads.last()
        var mergedStart = anchor.first
        var mergedEnd = anchor.last
        for (index in trackedReads.lastIndex - 1 downTo 0) {
            val range = trackedReads[index]
            val nearBefore = range.first <= mergedStart && (mergedStart - range.last) <= TRACK_CLUSTER_MERGE_WINDOW_BYTES
            val overlaps = range.first <= mergedEnd && range.last >= mergedStart
            if (nearBefore || overlaps) {
                if (range.first < mergedStart) mergedStart = range.first
                if (range.last > mergedEnd) mergedEnd = range.last
            } else {
                break
            }
        }
        trackedReads.clear()
        return mergedStart..mergedEnd
    }

    override fun readAt(position: Long, buffer: ByteArray, offset: Int, size: Int): Int {
        if (size <= 0) return 0
        if (position < 0L) throw IOException("negative read position $position")
        var copied = 0
        while (copied < size) {
            val pos = position + copied
            if (sizeResolved && totalSize >= 0L && pos >= totalSize) break
            val blockIndex = pos / blockSize
            val block = blocks[blockIndex] ?: loadBlock(blockIndex)
            val inBlock = (pos - blockIndex * blockSize).toInt()
            if (inBlock >= block.size) break
            val count = minOf(size - copied, block.size - inBlock)
            System.arraycopy(block, inBlock, buffer, offset + copied, count)
            copied += count
            // 短块意味着已经读到文件末尾。
            if (block.size < blockSize && inBlock + count >= block.size) break
        }
        if (trackingReads && copied > 0) {
            trackedReads.add(position..(position + copied))
        }
        return if (copied == 0) -1 else copied
    }

    override fun close() {
        closeStream()
        blocks.clear()
        recycledBlocks.clear()
    }

    /**
     * 读出指定块并放进缓存。
     *
     * 目标块在当前流前方 [forwardSkipLimit] 以内时顺读过去（途经的块一起缓存），
     * 否则从块起点重新打开流。网络瞬断时按需重开连接并从对齐块重读，防止返回残缺数据。
     *
     * @param blockIndex 块序号
     * @return 块内容；读到文件末尾时可能短于 [blockSize] 甚至为空
     */
    private fun loadBlock(blockIndex: Long): ByteArray {
        var attempt = 0
        while (true) {
            try {
                return readBlockSequence(blockIndex)
            } catch (error: IOException) {
                closeStream()
                if (error is InterruptedIOException || Thread.currentThread().isInterrupted || attempt >= maxReadRetries) {
                    throw error
                }
                val delayMs = RETRY_DELAYS_MS[attempt.coerceAtMost(RETRY_DELAYS_MS.lastIndex)]
                attempt++
                sleepRetryDelay(delayMs, error)
            }
        }
    }

    /** 分片休眠等待重试，确保关闭播放器或取消读取时百毫秒内退出，不阻塞释放流程。 */
    private fun sleepRetryDelay(delayMs: Long, originalError: IOException) {
        var remaining = delayMs
        while (remaining > 0L) {
            checkCancelled()
            val slice = minOf(remaining, RETRY_SLEEP_SLICE_MS)
            try {
                Thread.sleep(slice)
            } catch (_: InterruptedException) {
                Thread.currentThread().interrupt()
                throw originalError
            }
            remaining -= slice
        }
    }

    private fun checkCancelled() {
        if (shouldCancel?.invoke() == true || Thread.currentThread().isInterrupted) {
            throw InterruptedIOException("scrub read cancelled")
        }
    }

    private fun readBlockSequence(blockIndex: Long): ByteArray {
        checkCancelled()
        val start = blockIndex * blockSize
        val canReadForward = opened && streamPosition <= start && start - streamPosition <= forwardSkipLimit
        if (!canReadForward) openAt(start)
        while (true) {
            checkCancelled()
            val index = streamPosition / blockSize
            val block = readNextBlock()
            blocks[index] = block
            if (index == blockIndex || block.size < blockSize) return block
        }
    }

    /** 从当前流位置读满一块；遇到文件末尾时返回实际读到的部分。 */
    private fun readNextBlock(): ByteArray {
        val data = recycledBlocks.removeFirstOrNull() ?: ByteArray(blockSize)
        var read = 0
        try {
            while (read < blockSize) {
                checkCancelled()
                val count = source.read(data, read, blockSize - read)
                if (count == C.RESULT_END_OF_INPUT) break
                read += count
            }
        } catch (error: IOException) {
            recycleBuffer(data)
            closeStream()
            throw error
        }
        streamPosition += read
        if (read == blockSize) return data
        val tail = data.copyOf(read)
        recycleBuffer(data)
        return tail
    }

    private fun recycleBuffer(buffer: ByteArray) {
        if (buffer.size == blockSize && recycledBlocks.size < MAX_RECYCLED_BLOCKS) {
            recycledBlocks.addLast(buffer)
        }
    }

    /**
     * 从指定偏移重新打开顺序流。
     *
     * 打开失败时保持关闭状态并抛出，调用方把它当作这一帧解不出来。
     *
     * @param position 起始偏移，单位字节；必须是块边界
     */
    private fun openAt(position: Long) {
        closeStream()
        val spec = DataSpec.Builder()
            .setUri(uri)
            .setPosition(position)
            .apply { cacheKey?.let { setKey(it) } }
            // 让长的顺序读取分段提交缓存，回跳可读到已提交的段，无需等待整个请求关闭。
            .setFlags(DataSpec.FLAG_ALLOW_CACHE_FRAGMENTATION)
            .build()
        val remaining = try {
            source.open(spec)
        } catch (error: IOException) {
            runCatching { source.close() }
            throw error
        }
        opened = true
        streamPosition = position
        if (!sizeResolved) {
            sizeResolved = true
            totalSize = if (remaining == C.LENGTH_UNSET.toLong()) SIZE_UNKNOWN else position + remaining
        }
    }

    /** 关闭当前顺序流。已关闭时什么都不做。 */
    private fun closeStream() {
        if (!opened) return
        opened = false
        runCatching { source.close() }
    }

    private companion object {
        /** MediaDataSource 约定的长度未知值。 */
        private const val SIZE_UNKNOWN = -1L
        /** 默认对齐块大小，单位字节（缩图抽帧路径）。 */
        private const val DEFAULT_BLOCK_SIZE = 128 * 1024
        /** 默认内存保留块数，约 8 MB。 */
        private const val DEFAULT_MAX_BLOCKS = 64
        /** 默认顺读阈值，单位字节。 */
        private const val DEFAULT_FORWARD_SKIP_LIMIT = 1024L * 1024L
        private const val MAX_RECYCLED_BLOCKS = 4
        /** 索引定位观测合并邻近读取簇的最大间距（4 MiB），用于排除远处容器索引并保留完整关键帧起点。 */
        private const val TRACK_CLUSTER_MERGE_WINDOW_BYTES = 4L * 1024L * 1024L
        private const val RETRY_SLEEP_SLICE_MS = 100L
        private val RETRY_DELAYS_MS = longArrayOf(200L, 500L, 1_000L, 1_500L, 2_500L, 3_500L)
    }
}

private val EBML_MAGIC = byteArrayOf(0x1A, 0x45, 0xDF.toByte(), 0xA3.toByte())

private val MATROSKA_CONTAINERS = setOf("mkv", "matroska", "mka", "mks", "webm")
private val MATROSKA_EXTENSIONS = setOf(".mkv", ".mka", ".mks", ".webm")

/**
 * 判断片源是否为 Matroska / WebM 容器。
 *
 * Android 原生 `libmkvextractor.so` 经由自定义 `MediaDataSource` 解析部分 MKV（尤其在读取中途取消）时，
 * 可能令系统 `media.extractor` 守护进程陷入无限 `realloc` 死循环并持续发热，即使退出应用也无法终止；
 * 因此所有系统 `MediaExtractor` 路径均需跳过 Matroska 容器。
 */
internal fun isMatroskaSource(
    uri: Uri,
    container: String? = null,
    mimeType: String? = null
): Boolean {
    if (hasMatroskaContainerToken(container)) return true
    val normalizedMime = mimeType?.lowercase(Locale.ROOT).orEmpty()
    if (normalizedMime.contains("matroska") || normalizedMime.contains("webm")) return true
    val pathSegment = uri.lastPathSegment?.lowercase(Locale.ROOT).orEmpty()
    if (MATROSKA_EXTENSIONS.any { pathSegment.endsWith(it) }) return true
    val queryContainer = uri.getQueryParameter("container") ?: uri.getQueryParameter("Container")
    return hasMatroskaContainerToken(queryContainer)
}

/** 对本地 `file://` / `content://` 片源探测前 4 字节，兜底无扩展名的 MKV 文件。 */
internal fun isLocalMatroskaHeader(context: Context, uri: Uri): Boolean {
    val header = ByteArray(4)
    val read = runCatching {
        when (uri.scheme?.lowercase(Locale.ROOT)) {
            "file" -> uri.path?.let { path ->
                FileInputStream(File(path)).use { it.read(header) }
            } ?: -1
            "content" -> context.contentResolver.openInputStream(uri)?.use { it.read(header) } ?: -1
            else -> -1
        }
    }.getOrDefault(-1)
    return read >= header.size && header.contentEquals(EBML_MAGIC)
}

private fun hasMatroskaContainerToken(value: String?): Boolean {
    if (value.isNullOrBlank()) return false
    return value.lowercase(Locale.ROOT)
        .split(',', ';', '/', ' ')
        .any { it.trim() in MATROSKA_CONTAINERS }
}
