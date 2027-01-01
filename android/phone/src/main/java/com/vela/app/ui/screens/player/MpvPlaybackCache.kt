package com.vela.app.ui.screens.player

import android.os.Handler
import android.os.HandlerThread
import android.os.ParcelFileDescriptor
import android.os.ProxyFileDescriptorCallback
import android.os.storage.StorageManager
import android.system.ErrnoException
import android.system.OsConstants
import android.util.Log
import androidx.media3.common.util.UnstableApi
import com.vela.data.network.ServerTrust.applyServerTrust
import com.vela.player.core.PlayerUtils
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import okhttp3.OkHttpClient
import okhttp3.Request

/**
 * 给 MPV 提供可定位的文件描述符，把顺序播放和预读到的字节写入共享磁盘缓存。
 * MPV 的解复用缓存淘汰旧区间后，回跳仍可从磁盘读取尚未淘汰的数据。
 */
@UnstableApi
internal object MpvPlaybackCache {
    private const val TAG = "MpvPlaybackCache"
    private const val PLAYBACK_LOG_TAG = "Vela-Playback"
    private const val SEEK_LOG_JUMP_BYTES = 2L * 1024L * 1024L
    private const val SEEK_CACHE_CHECK_BYTES = 16L * 1024L * 1024L
    private const val PLAYBACK_BLOCK_SIZE = 1024 * 1024
    private const val PLAYBACK_MAX_BLOCKS = 24
    private const val PLAYBACK_FORWARD_SKIP_LIMIT = 4L * 1024L * 1024L
    /** 弱网瞬断容错：最多重试 6 次（累计约 9 秒），避免短暂丢包直接 EIO 触发整片重载。 */
    private const val PLAYBACK_MAX_READ_RETRIES = 6
    private const val PLAYBACK_DATA_SOURCE_TIMEOUT_MS = 30_000

    private val rangeProbe = OkHttpClient.Builder()
        .applyServerTrust()
        .addInterceptor(PlayerUtils.streamingRedirectInterceptor())
        .followRedirects(false)
        .followSslRedirects(false)
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .callTimeout(20, TimeUnit.SECONDS)
        .retryOnConnectionFailure(true)
        .build()
    private val contentRange = Regex("bytes 0-0/([1-9][0-9]*)", RegexOption.IGNORE_CASE)

    private const val MAX_CACHED_SIZES = 128
    private val probedSizeCache = ConcurrentHashMap<String, Long>()

    private fun sizeCacheKey(source: ScrubPreviewSource): String =
        source.cacheKey?.takeIf { it.isNotBlank() } ?: source.uri.toString()

    /** 确认服务端接受 Range，并读取未压缩的文件总长度；命中内存缓存或已预取落盘时 0ms 直接返回。 */
    suspend fun probeSize(
        source: ScrubPreviewSource,
        knownSize: Long? = null,
        startingPlayback: Boolean = false
    ): Long? {
        val key = sizeCacheKey(source)
        probedSizeCache[key]?.let { cached ->
            if (knownSize == null || knownSize <= 0L || cached == knownSize) return cached
            probedSizeCache.remove(key, cached)
        }
        if (knownSize != null && knownSize > 0L) {
            val cachedHead = PlayerUtils.getContiguousCachedBytes(
                context = source.context.applicationContext,
                cacheKey = key,
                position = 0L,
                maxLength = 1L
            )
            if (cachedHead > 0L) {
                if (probedSizeCache.size >= MAX_CACHED_SIZES) probedSizeCache.clear()
                probedSizeCache[key] = knownSize
                return knownSize
            }
        }
        return runInterruptible(Dispatchers.IO) {
            val request = Request.Builder().url(source.uri.toString()).apply {
                source.requestHeaders.forEach { (k, v) -> header(k, v) }
                header("Accept-Encoding", "identity")
                header("Range", "bytes=0-0")
            }.build()
            val call = rangeProbe.newCall(request)
            // 仅限制起播前的可选探测。超时后仍由 MPV 直连，预取使用常规超时。
            if (startingPlayback) call.timeout().timeout(3, TimeUnit.SECONDS)
            call.execute().use { response ->
                val encoding = response.header("Content-Encoding")
                if (response.code != 206 || (encoding != null && !encoding.equals("identity", true))) return@use null
                contentRange.matchEntire(response.header("Content-Range").orEmpty())
                    ?.groupValues?.get(1)?.toLongOrNull()
                    ?.also { size ->
                        if (probedSizeCache.size >= MAX_CACHED_SIZES) probedSizeCache.clear()
                        probedSizeCache[key] = size
                    }
            }
        }
    }

    fun open(
        source: ScrubPreviewSource,
        size: Long,
        onReadOffset: ((Long) -> Unit)? = null
    ): ParcelFileDescriptor {
        val closed = AtomicBoolean(false)
        val playbackFactory = PlayerUtils.createCachedDataSourceFactory(
            source.context, source.requestHeaders, timeoutMs = PLAYBACK_DATA_SOURCE_TIMEOUT_MS
        )
        val reader = ScrubMediaDataSource(
            factory = playbackFactory,
            uri = source.uri,
            cacheKey = source.cacheKey,
            knownSize = size,
            blockSize = PLAYBACK_BLOCK_SIZE,
            maxBlocks = PLAYBACK_MAX_BLOCKS,
            forwardSkipLimit = PLAYBACK_FORWARD_SKIP_LIMIT,
            maxReadRetries = PLAYBACK_MAX_READ_RETRIES,
            shouldCancel = { closed.get() }
        )
        val thread = HandlerThread("mpv-cache-reader").apply { start() }
        val appContext = source.context.applicationContext
        val cacheKey = source.cacheKey?.takeIf { it.isNotBlank() } ?: source.uri.toString()
        val tailProbeThreshold = (size * 95L) / 100L
        val nearEndThreshold = (size * 85L) / 100L
        var lastReadEndOffset = -1L
        var lastSequentialFrontier = 0L
        val callback = object : ProxyFileDescriptorCallback() {
            override fun onGetSize(): Long = size

            override fun onRead(offset: Long, size: Int, data: ByteArray): Int = try {
                if (lastReadEndOffset >= 0L && kotlin.math.abs(offset - lastReadEndOffset) >= SEEK_LOG_JUMP_BYTES) {
                    val cachedBytes = PlayerUtils.getContiguousCachedBytes(
                        context = appContext,
                        cacheKey = cacheKey,
                        position = offset,
                        maxLength = SEEK_CACHE_CHECK_BYTES
                    )
                    Log.i(
                        PLAYBACK_LOG_TAG,
                        "mpvSeekRead offset=$offset prevEnd=$lastReadEndOffset cachedKB=${cachedBytes / 1024L}"
                    )
                }
                val read = reader.readAt(offset, data, 0, size).coerceAtLeast(0)
                if (read > 0) {
                    val readEnd = offset + read
                    lastReadEndOffset = readEnd
                    // 忽略开播或跳转初期对文件末尾索引（MKV Cues / MP4 moov）的远跳探针，
                    // 避免把顺序播放前沿误推至片尾导致预取器失锚。
                    val isTailIndexProbe = offset >= tailProbeThreshold && lastSequentialFrontier < nearEndThreshold
                    if (!isTailIndexProbe) {
                        lastSequentialFrontier = readEnd
                        onReadOffset?.invoke(readEnd)
                    }
                }
                read
            } catch (error: Exception) {
                Log.w(TAG, "mpv cache read failed at offset=$offset size=$size: ${error.javaClass.simpleName}")
                throw ErrnoException("mpv-cache-read", OsConstants.EIO)
            }

            override fun onRelease() {
                closed.set(true)
                thread.interrupt()
                reader.close()
                thread.quitSafely()
            }
        }
        try {
            val storage = checkNotNull(source.context.getSystemService(StorageManager::class.java))
            return storage.openProxyFileDescriptor(
                ParcelFileDescriptor.MODE_READ_ONLY, callback, Handler(thread.looper)
            )
        } catch (error: Exception) {
            reader.close()
            thread.quitSafely()
            throw error
        }
    }
}
