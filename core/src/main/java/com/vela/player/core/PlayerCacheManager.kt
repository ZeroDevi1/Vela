package com.vela.player.core

import android.content.Context
import android.net.Uri
import androidx.media3.common.C
import androidx.media3.common.util.UnstableApi
import androidx.media3.database.StandaloneDatabaseProvider
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.datasource.cache.CacheDataSink
import androidx.media3.datasource.cache.CacheDataSource
import androidx.media3.datasource.cache.LeastRecentlyUsedCacheEvictor
import androidx.media3.datasource.cache.SimpleCache
import com.vela.player.preferences.PlayerPreferences
import java.io.File

@UnstableApi
internal object PlayerCacheManager {
    private const val CACHE_DIRECTORY_NAME = "player_media_cache"
    private const val PREFETCH_BUFFER_BYTES = 256 * 1024
    /** 长片段顺序写入的分片上限（16 MiB），减少碎片文件并提升顺序读取吞吐。 */
    private const val CACHE_FRAGMENT_SIZE_BYTES = 16L * 1024L * 1024L
    private const val MEDIA_CONNECT_TIMEOUT_MS = 30_000
    private const val MEDIA_READ_TIMEOUT_MS = 120_000

    @Volatile
    private var simpleCache: SimpleCache? = null
    private var cacheSizeBytes: Long = -1L
    private var databaseProvider: StandaloneDatabaseProvider? = null

    @Synchronized
    fun createDataSourceFactory(
        context: Context,
        cacheSizeMb: Int,
        defaultRequestHeaders: Map<String, String> = emptyMap(),
        timeoutMs: Int? = null
    ): DataSource.Factory {
        val appContext = context.applicationContext
        val httpDataSource = DefaultHttpDataSource.Factory()
            .setConnectTimeoutMs(timeoutMs ?: MEDIA_CONNECT_TIMEOUT_MS)
            .setReadTimeoutMs(timeoutMs ?: MEDIA_READ_TIMEOUT_MS)
            .setAllowCrossProtocolRedirects(true)
        if (defaultRequestHeaders.isNotEmpty()) {
            httpDataSource.setDefaultRequestProperties(defaultRequestHeaders)
        }
        val upstream = DefaultDataSource.Factory(appContext, httpDataSource)
        val cache = getOrCreateCache(appContext, cacheSizeMb)
        val cacheWriteDataSinkFactory = CacheDataSink.Factory()
            .setCache(cache)
            .setFragmentSize(CACHE_FRAGMENT_SIZE_BYTES)
        return CacheDataSource.Factory()
            .setCache(cache)
            .setUpstreamDataSourceFactory(upstream)
            .setCacheWriteDataSinkFactory(cacheWriteDataSinkFactory)
            .setFlags(CacheDataSource.FLAG_IGNORE_CACHE_ON_ERROR)
    }

    fun prefetchToCache(
        context: Context,
        uri: Uri,
        cacheKey: String?,
        maxBytes: Long,
        defaultRequestHeaders: Map<String, String> = emptyMap()
    ) {
        prefetchRangeToCache(
            context = context,
            uri = uri,
            cacheKey = cacheKey,
            startPosition = 0L,
            maxBytes = maxBytes,
            defaultRequestHeaders = defaultRequestHeaders
        )
    }

    /**
     * 从 [startPosition] 起向共享磁盘缓存连续预取最多 [maxBytes] 字节。
     *
     * 每次读取按 256 KiB 分块并检查 [shouldContinue]，允许在用户跳转、主播放缓冲或切集时立即让位；
     * 配合 [DataSpec.FLAG_ALLOW_CACHE_FRAGMENTATION]，中断前已写入的分段仍可被播放器直接命中。
     *
     * @return 本次实际读取并落盘的字节数
     */
    fun prefetchRangeToCache(
        context: Context,
        uri: Uri,
        cacheKey: String?,
        startPosition: Long,
        maxBytes: Long,
        defaultRequestHeaders: Map<String, String> = emptyMap(),
        timeoutMs: Int? = null,
        shouldContinue: () -> Boolean = { true }
    ): Long {
        if (maxBytes <= 0L || startPosition < 0L || !shouldContinue()) return 0L

        val appContext = context.applicationContext
        val cacheSizeMb = PlayerUtils.diskCacheSizeMb(appContext)
        val dataSource = createDataSourceFactory(
            context = appContext,
            cacheSizeMb = cacheSizeMb,
            defaultRequestHeaders = defaultRequestHeaders,
            timeoutMs = timeoutMs
        ).createDataSource()

        val dataSpecBuilder = DataSpec.Builder()
            .setUri(uri)
            .setPosition(startPosition)
            .setLength(maxBytes)
            .setFlags(DataSpec.FLAG_ALLOW_CACHE_FRAGMENTATION)
        if (!cacheKey.isNullOrBlank()) {
            dataSpecBuilder.setKey(cacheKey)
        }

        val dataSpec = dataSpecBuilder.build()
        val buffer = ByteArray(PREFETCH_BUFFER_BYTES)
        var totalBytesRead = 0L

        try {
            dataSource.open(dataSpec)

            while (totalBytesRead < maxBytes && shouldContinue()) {
                val nextReadLength = minOf(
                    buffer.size.toLong(),
                    maxBytes - totalBytesRead
                ).toInt()
                val bytesRead = dataSource.read(buffer, 0, nextReadLength)
                if (bytesRead == C.RESULT_END_OF_INPUT) break
                totalBytesRead += bytesRead
            }
        } finally {
            runCatching { dataSource.close() }
        }
        return totalBytesRead
    }

    /**
     * 查询共享磁盘缓存中从 [position] 开始连续已缓存的字节长度（最大检查 [maxLength] 字节）。
     * 未命中时返回 0。
     */
    fun getContiguousCachedBytes(
        context: Context,
        cacheKey: String,
        position: Long,
        maxLength: Long
    ): Long {
        if (cacheKey.isBlank() || position < 0L || maxLength <= 0L) return 0L
        val cache = simpleCache ?: getOrCreateCache(
            context.applicationContext,
            PlayerUtils.diskCacheSizeMb(context.applicationContext)
        )
        return runCatching {
            val length = cache.getCachedLength(cacheKey, position, maxLength)
            if (length > 0L) length else 0L
        }.getOrDefault(0L)
    }

    @Synchronized
    private fun getOrCreateCache(
        context: Context,
        cacheSizeMb: Int
    ): SimpleCache {
        val currentCache = simpleCache
        if (currentCache != null) {
            return currentCache
        }

        val clampedCacheSizeMb = cacheSizeMb.coerceIn(
            PlayerPreferences.MIN_PLAYER_CACHE_SIZE_MB,
            PlayerPreferences.MAX_PLAYER_CACHE_SIZE_MB
        )
        val desiredCacheSizeBytes = clampedCacheSizeMb.toLong() * 1024L * 1024L

        val provider = databaseProvider ?: StandaloneDatabaseProvider(context).also {
            databaseProvider = it
        }
        val cacheDirectory = File(context.cacheDir, CACHE_DIRECTORY_NAME)
        val cache = SimpleCache(
            cacheDirectory,
            LeastRecentlyUsedCacheEvictor(desiredCacheSizeBytes),
            provider
        )

        simpleCache = cache
        cacheSizeBytes = desiredCacheSizeBytes
        return cache
    }
}
