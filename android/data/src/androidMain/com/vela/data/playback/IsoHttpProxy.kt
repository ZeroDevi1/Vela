package com.vela.data.playback

import android.util.Log
import com.vela.data.network.ServerTrust.applyServerTrust
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URI
import java.security.SecureRandom
import java.util.LinkedHashMap
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

/**
 * 本地回环 HTTP Range 代理：把可随机读取的远程（或本地）ISO 镜像按 [IsoDiscParser] 解析出的主片
 * `.m2ts` / `.vob` 字节区间透出为标准可 seek 流，解决 mpv / ExoPlayer 无法直接解封装 ISO 导致
 * 拖拽跳回起点或无法打开的问题。
 */
class IsoHttpProxy private constructor(
    private val serverSocket: ServerSocket,
    private val tokenPath: String,
    private val stream: IsoResolvedStream,
    private val upstream: UpstreamBackend
) : Closeable {

    val playbackUrl: String = "http://127.0.0.1:${serverSocket.localPort}$tokenPath"
    val container: String get() = stream.container
    val mimeType: String get() = stream.mimeType
    val durationSeconds: Double? get() = stream.durationSeconds
    val totalLength: Long get() = stream.totalLength

    private val closed = AtomicBoolean(false)
    private val executor = Executors.newCachedThreadPool { runnable ->
        Thread(runnable, "vela-iso-proxy").apply { isDaemon = true }
    }

    init {
        executor.execute(::acceptLoop)
    }

    private fun acceptLoop() {
        while (!closed.get()) {
            val socket = try {
                serverSocket.accept()
            } catch (_: IOException) {
                break
            }
            if (closed.get()) {
                runCatching { socket.close() }
                break
            }
            executor.execute { handleClient(socket) }
        }
    }

    private fun handleClient(socket: Socket) {
        socket.use { client ->
            runCatching {
                client.soTimeout = 30_000
                client.tcpNoDelay = true
                val input = BufferedInputStream(client.getInputStream())
                val output = BufferedOutputStream(client.getOutputStream(), STREAM_BUFFER_SIZE)

                val requestLine = readHttpLine(input) ?: return
                val parts = requestLine.split(' ')
                if (parts.size < 2) {
                    writeSimpleResponse(output, 400, "Bad Request")
                    return
                }
                val method = parts[0].uppercase(Locale.ROOT)
                val targetPath = parts[1].substringBefore('?')
                if (targetPath != tokenPath) {
                    writeSimpleResponse(output, 404, "Not Found")
                    return
                }
                if (method != "GET" && method != "HEAD") {
                    writeSimpleResponse(output, 405, "Method Not Allowed")
                    return
                }

                var rangeHeader: String? = null
                while (true) {
                    val line = readHttpLine(input) ?: break
                    if (line.isEmpty()) break
                    val colon = line.indexOf(':')
                    if (colon > 0 && line.substring(0, colon).trim().equals("Range", ignoreCase = true)) {
                        rangeHeader = line.substring(colon + 1).trim()
                    }
                }

                val range = parseRangeHeader(rangeHeader, stream.totalLength)
                if (range == null) {
                    writeRangeNotSatisfiable(output, stream.totalLength)
                    return
                }

                val (start, end, isPartial) = range
                val contentLength = end - start + 1L
                val statusLine = if (isPartial) "HTTP/1.1 206 Partial Content" else "HTTP/1.1 200 OK"
                val headers = buildString {
                    append(statusLine).append("\r\n")
                    append("Content-Type: ").append(stream.mimeType).append("\r\n")
                    append("Accept-Ranges: bytes\r\n")
                    append("Content-Length: ").append(contentLength).append("\r\n")
                    if (isPartial) {
                        append("Content-Range: bytes ").append(start).append('-').append(end)
                            .append('/').append(stream.totalLength).append("\r\n")
                    }
                    append("Connection: close\r\n\r\n")
                }
                output.write(headers.toByteArray(Charsets.US_ASCII))
                output.flush()

                if (method == "HEAD") return
                streamVirtualRange(start, contentLength, output)
                output.flush()
            }
        }
    }

    private fun streamVirtualRange(virtualStart: Long, length: Long, output: BufferedOutputStream) {
        var remaining = length
        var cursor = virtualStart
        var extentIndex = findExtentIndex(cursor)
        val buffer = ByteArray(STREAM_BUFFER_SIZE)

        while (remaining > 0L && extentIndex < stream.extents.size && !closed.get()) {
            val extent = stream.extents[extentIndex]
            val offsetInside = cursor - extent.virtualOffset
            if (offsetInside < 0L || offsetInside >= extent.length) {
                extentIndex++
                continue
            }
            val chunkLen = minOf(remaining, extent.length - offsetInside)
            val isoStart = extent.isoOffset + offsetInside
            val isoEnd = isoStart + chunkLen - 1L
            upstream.streamRange(isoStart, isoEnd, buffer, output, closed)
            cursor += chunkLen
            remaining -= chunkLen
            extentIndex++
        }
    }

    private fun findExtentIndex(virtualOffset: Long): Int {
        var low = 0
        var high = stream.extents.lastIndex
        while (low <= high) {
            val mid = (low + high) ushr 1
            val ext = stream.extents[mid]
            when {
                virtualOffset < ext.virtualOffset -> high = mid - 1
                virtualOffset >= ext.virtualOffset + ext.length -> low = mid + 1
                else -> return mid
            }
        }
        return stream.extents.size
    }

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        runCatching { serverSocket.close() }
        runCatching { executor.shutdownNow() }
        runCatching { upstream.close() }
    }

    // ---------------------------------------------------------------------
    // 上游后端（HTTP Range + 302 缓存刷新 / 本地文件）
    // ---------------------------------------------------------------------

    private interface UpstreamBackend : Closeable {
        val totalSize: Long
        fun readExact(offset: Long, length: Int): ByteArray
        fun streamRange(
            isoStart: Long,
            isoEnd: Long,
            buffer: ByteArray,
            output: BufferedOutputStream,
            closed: AtomicBoolean
        )
    }

    private class HttpUpstreamBackend(
        private val originalUrl: String,
        initialResolvedUrl: String,
        private val requestHeaders: Map<String, String>,
        override val totalSize: Long
    ) : UpstreamBackend {
        private val resolvedUrl = AtomicReference(initialResolvedUrl)

        override fun readExact(offset: Long, length: Int): ByteArray {
            if (length <= 0 || offset >= totalSize) return ByteArray(0)
            val end = minOf(offset + length.toLong() - 1L, totalSize - 1L)
            val expected = (end - offset + 1L).toInt()
            return executeRange(offset, end) { body ->
                body.byteStream().use { input ->
                    val out = ByteArray(expected)
                    var totalRead = 0
                    while (totalRead < expected) {
                        val n = input.read(out, totalRead, expected - totalRead)
                        if (n <= 0) break
                        totalRead += n
                    }
                    if (totalRead == expected) out else out.copyOf(totalRead)
                }
            } ?: ByteArray(0)
        }

        override fun streamRange(
            isoStart: Long,
            isoEnd: Long,
            buffer: ByteArray,
            output: BufferedOutputStream,
            closed: AtomicBoolean
        ) {
            executeRange(isoStart, isoEnd) { body ->
                body.byteStream().use { input ->
                    var remaining = isoEnd - isoStart + 1L
                    while (remaining > 0L && !closed.get()) {
                        val toRead = minOf(remaining, buffer.size.toLong()).toInt()
                        val read = input.read(buffer, 0, toRead)
                        if (read <= 0) break
                        output.write(buffer, 0, read)
                        remaining -= read.toLong()
                    }
                }
            }
        }

        private fun <T> executeRange(
            start: Long,
            end: Long,
            consumer: (okhttp3.ResponseBody) -> T
        ): T? {
            for (attempt in 0 until 2) {
                val targetUrl = resolvedUrl.get() ?: originalUrl
                val usedResolved = targetUrl != originalUrl
                val isCrossHost = usedResolved && !isSameHostAndPort(originalUrl, targetUrl)
                val req = Request.Builder()
                    .url(targetUrl)
                    .apply {
                        requestHeaders.forEach { (k, v) ->
                            if (!isCrossHost || !AUTH_HEADER_NAMES.contains(k.lowercase(Locale.ROOT))) {
                                header(k, v)
                            }
                        }
                        header("Accept-Encoding", "identity")
                        header("Range", "bytes=$start-$end")
                    }
                    .build()
                httpClient.newCall(req).execute().use { response ->
                    if (usedResolved && (response.code == 401 || response.code == 403 || response.code == 410) && attempt == 0) {
                        resolvedUrl.compareAndSet(targetUrl, originalUrl)
                        return@use
                    }
                    if (response.code != 206 && !(response.code == 200 && start == 0L)) {
                        throw IOException("Upstream range HTTP ${response.code}")
                    }
                    val finalUrl = response.request.url.toString()
                    if (finalUrl != originalUrl && (finalUrl.startsWith("http://") || finalUrl.startsWith("https://"))) {
                        resolvedUrl.set(finalUrl)
                    }
                    val body = response.body ?: throw IOException("Empty upstream body")
                    return consumer(body)
                }
            }
            return null
        }

        override fun close() = Unit
    }

    private class LocalFileUpstreamBackend(
        private val file: File,
        override val totalSize: Long
    ) : UpstreamBackend {
        override fun readExact(offset: Long, length: Int): ByteArray {
            if (length <= 0 || offset >= totalSize) return ByteArray(0)
            val toRead = minOf(length.toLong(), totalSize - offset).toInt()
            val out = ByteArray(toRead)
            RandomAccessFile(file, "r").use { raf ->
                raf.seek(offset)
                raf.readFully(out)
            }
            return out
        }

        override fun streamRange(
            isoStart: Long,
            isoEnd: Long,
            buffer: ByteArray,
            output: BufferedOutputStream,
            closed: AtomicBoolean
        ) {
            RandomAccessFile(file, "r").use { raf ->
                raf.seek(isoStart)
                var remaining = isoEnd - isoStart + 1L
                while (remaining > 0L && !closed.get()) {
                    val toRead = minOf(remaining, buffer.size.toLong()).toInt()
                    val read = raf.read(buffer, 0, toRead)
                    if (read <= 0) break
                    output.write(buffer, 0, read)
                    remaining -= read.toLong()
                }
            }
        }

        override fun close() = Unit
    }

    /**
     * 解析阶段使用的 64 KiB 分块 LRU 缓存，显著减少 UDF/MPLS 目录遍历的 Range 请求次数。
     */
    private class BlockCachedSource(
        private val backend: UpstreamBackend
    ) : IsoRandomAccessSource {
        override val totalSize: Long get() = backend.totalSize
        private val cache = object : LinkedHashMap<Long, ByteArray>(PROBE_CACHE_BLOCKS, 0.75f, true) {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<Long, ByteArray>?): Boolean {
                return size > PROBE_CACHE_BLOCKS
            }
        }

        override suspend fun readAt(offset: Long, length: Int): ByteArray {
            if (length <= 0 || offset < 0L || offset >= totalSize) return ByteArray(0)
            val clampedLen = minOf(length.toLong(), totalSize - offset).toInt()
            val result = ByteArray(clampedLen)
            var destPos = 0
            var cursor = offset
            while (destPos < clampedLen) {
                val blockIdx = cursor / PROBE_BLOCK_SIZE
                val blockOffset = (cursor % PROBE_BLOCK_SIZE).toInt()
                val block = cache[blockIdx] ?: runInterruptible(Dispatchers.IO) {
                    backend.readExact(blockIdx * PROBE_BLOCK_SIZE.toLong(), PROBE_BLOCK_SIZE)
                }.also { fetched ->
                    if (fetched.isNotEmpty()) cache[blockIdx] = fetched
                }
                if (blockOffset >= block.size) break
                val copyLen = minOf(clampedLen - destPos, block.size - blockOffset)
                block.copyInto(result, destinationOffset = destPos, startIndex = blockOffset, endIndex = blockOffset + copyLen)
                destPos += copyLen
                cursor += copyLen.toLong()
            }
            return if (destPos == clampedLen) result else result.copyOf(destPos)
        }
    }

    companion object {
        private const val TAG = "IsoHttpProxy"
        private const val STREAM_BUFFER_SIZE = 64 * 1024
        private const val PROBE_BLOCK_SIZE = 64 * 1024
        private const val PROBE_CACHE_BLOCKS = 64
        private val CONTENT_RANGE_TOTAL_REGEX = Regex("bytes\\s+0-\\d+/([1-9][0-9]*)", RegexOption.IGNORE_CASE)
        private val RANGE_HEADER_REGEX = Regex("bytes=(\\d*)-(\\d*)", RegexOption.IGNORE_CASE)
        private val AUTH_HEADER_NAMES = setOf(
            "authorization",
            "x-emby-authorization",
            "x-emby-token",
            "x-mediabrowser-token"
        )
        private val secureRandom = SecureRandom()

        private fun isSameHostAndPort(firstUrl: String, secondUrl: String): Boolean {
            return runCatching {
                val a = URI(firstUrl)
                val b = URI(secondUrl)
                a.host.equals(b.host, ignoreCase = true) && effectivePort(a) == effectivePort(b)
            }.getOrDefault(false)
        }

        private fun effectivePort(uri: URI): Int {
            if (uri.port > 0) return uri.port
            return if (uri.scheme.equals("https", ignoreCase = true)) 443 else 80
        }

        private val httpClient: OkHttpClient by lazy {
            OkHttpClient.Builder()
                .applyServerTrust()
                .followRedirects(true)
                .followSslRedirects(true)
                .connectTimeout(15, TimeUnit.SECONDS)
                .readTimeout(30, TimeUnit.SECONDS)
                .retryOnConnectionFailure(true)
                .build()
        }

        /**
         * 探测并解析 ISO 镜像，成功时启动本地 127.0.0.1 HTTP Range 代理；
         * 不支持 Range、非标准 ISO 或已加密原盘时返回 null，由调用方回退到服务端转码或默认路径。
         */
        suspend fun tryOpen(
            isoUrl: String,
            requestHeaders: Map<String, String> = emptyMap()
        ): IsoHttpProxy? = withContext(Dispatchers.IO) {
            runCatching {
                val backend = openBackend(isoUrl, requestHeaders) ?: return@runCatching null
                val resolved = IsoDiscParser.parse(BlockCachedSource(backend))
                if (resolved == null) {
                    backend.close()
                    Log.w(TAG, "ISO 主片解析未命中或已加密，跳过本地代理")
                    return@runCatching null
                }
                val serverSocket = ServerSocket(0, 32, InetAddress.getByName("127.0.0.1"))
                val token = randomHexToken()
                val tokenPath = "/$token/main.${resolved.container}"
                Log.i(
                    TAG,
                    "ISO 主片解析成功: container=${resolved.container} extents=${resolved.extents.size} " +
                        "bytes=${resolved.totalLength} duration=${resolved.durationSeconds}"
                )
                IsoHttpProxy(
                    serverSocket = serverSocket,
                    tokenPath = tokenPath,
                    stream = resolved,
                    upstream = backend
                )
            }.onFailure { error ->
                if (error is CancellationException) throw error
                Log.w(TAG, "ISO 代理打开失败: ${error.javaClass.simpleName}: ${error.message}")
            }.getOrNull()
        }

        private fun openBackend(isoUrl: String, requestHeaders: Map<String, String>): UpstreamBackend? {
            if (isoUrl.startsWith("file://", ignoreCase = true)) {
                val file = runCatching { File(URI(isoUrl)) }.getOrNull() ?: return null
                if (!file.isFile || file.length() <= 0L) return null
                return LocalFileUpstreamBackend(file, file.length())
            }
            if (!isoUrl.startsWith("http://", ignoreCase = true) &&
                !isoUrl.startsWith("https://", ignoreCase = true)
            ) {
                return null
            }
            val probeReq = Request.Builder()
                .url(isoUrl)
                .apply {
                    requestHeaders.forEach { (k, v) -> header(k, v) }
                    header("Accept-Encoding", "identity")
                    header("Range", "bytes=0-0")
                }
                .build()
            httpClient.newCall(probeReq).execute().use { response ->
                val encoding = response.header("Content-Encoding")
                if (response.code != 206 || (encoding != null && !encoding.equals("identity", ignoreCase = true))) {
                    return null
                }
                val totalSize = CONTENT_RANGE_TOTAL_REGEX
                    .matchEntire(response.header("Content-Range").orEmpty().trim())
                    ?.groupValues?.get(1)?.toLongOrNull()
                    ?: return null
                val finalUrl = response.request.url.toString()
                return HttpUpstreamBackend(
                    originalUrl = isoUrl,
                    initialResolvedUrl = finalUrl,
                    requestHeaders = requestHeaders,
                    totalSize = totalSize
                )
            }
        }

        private fun randomHexToken(): String {
            val bytes = ByteArray(16)
            secureRandom.nextBytes(bytes)
            val sb = StringBuilder(32)
            for (b in bytes) {
                val v = b.toInt() and 0xFF
                sb.append("0123456789abcdef"[v ushr 4])
                sb.append("0123456789abcdef"[v and 0x0F])
            }
            return sb.toString()
        }

        private fun readHttpLine(input: BufferedInputStream): String? {
            val sb = StringBuilder(128)
            var prev = -1
            while (true) {
                val ch = input.read()
                if (ch == -1) return if (sb.isEmpty()) null else sb.toString()
                if (ch == '\n'.code) {
                    if (prev == '\r'.code && sb.isNotEmpty()) sb.setLength(sb.length - 1)
                    return sb.toString()
                }
                sb.append(ch.toChar())
                prev = ch
                if (sb.length > 8192) return null
            }
        }

        private data class ByteRange(val start: Long, val end: Long, val isPartial: Boolean)

        private fun parseRangeHeader(header: String?, totalLength: Long): ByteRange? {
            if (totalLength <= 0L) return null
            if (header.isNullOrBlank()) return ByteRange(0L, totalLength - 1L, isPartial = false)
            val firstSpec = header.substringBefore(',').trim()
            val match = RANGE_HEADER_REGEX.matchEntire(firstSpec) ?: return null
            val startStr = match.groupValues[1]
            val endStr = match.groupValues[2]
            return when {
                startStr.isEmpty() && endStr.isEmpty() -> null
                startStr.isEmpty() -> {
                    val suffix = endStr.toLongOrNull() ?: return null
                    if (suffix <= 0L) return null
                    val start = (totalLength - suffix).coerceAtLeast(0L)
                    ByteRange(start, totalLength - 1L, isPartial = true)
                }
                else -> {
                    val start = startStr.toLongOrNull() ?: return null
                    if (start < 0L || start >= totalLength) return null
                    val end = if (endStr.isEmpty()) {
                        totalLength - 1L
                    } else {
                        (endStr.toLongOrNull() ?: return null).coerceAtMost(totalLength - 1L)
                    }
                    if (end < start) return null
                    ByteRange(start, end, isPartial = true)
                }
            }
        }

        private fun writeSimpleResponse(output: BufferedOutputStream, code: Int, reason: String) {
            val text = "HTTP/1.1 $code $reason\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            output.write(text.toByteArray(Charsets.US_ASCII))
            output.flush()
        }

        private fun writeRangeNotSatisfiable(output: BufferedOutputStream, totalLength: Long) {
            val text = "HTTP/1.1 416 Range Not Satisfiable\r\n" +
                "Content-Range: bytes */$totalLength\r\n" +
                "Content-Length: 0\r\nConnection: close\r\n\r\n"
            output.write(text.toByteArray(Charsets.US_ASCII))
            output.flush()
        }
    }
}
