package com.vela.player.core

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import androidx.media3.common.C
import androidx.media3.common.util.UnstableApi
import androidx.media3.database.StandaloneDatabaseProvider
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.cache.CacheDataSink
import androidx.media3.datasource.cache.CacheDataSource
import androidx.media3.datasource.cache.LeastRecentlyUsedCacheEvictor
import androidx.media3.datasource.cache.SimpleCache
import androidx.media3.datasource.okhttp.OkHttpDataSource
import com.vela.data.network.ServerTrust.applyServerTrust
import com.vela.player.preferences.PlayerPreferences
import java.io.File
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.TimeUnit
import okhttp3.ConnectionPool
import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response

@UnstableApi
internal object PlayerCacheManager {
    private const val CACHE_DIRECTORY_NAME = "player_media_cache"
    private const val PREFETCH_BUFFER_BYTES = 256 * 1024
    /** 磁盘缓存分片上限（2 MiB）：既保持顺序写吞吐，又让已下载区间迅速提交给进度条、预览抽帧与跳转复用。 */
    private const val CACHE_FRAGMENT_SIZE_BYTES = 2L * 1024L * 1024L
    private const val MERGE_GAP_BYTES = 256L * 1024L
    private const val MEDIA_CONNECT_TIMEOUT_MS = 30_000
    private const val MEDIA_READ_TIMEOUT_MS = 120_000
    private const val MAX_POOLED_PREFETCH_BUFFERS = 2
    private const val REDIRECT_CACHE_TTL_MS = 10L * 60L * 1000L
    private const val REDIRECT_CACHE_MAX_ENTRIES = 128
    private const val MAX_REDIRECT_HOPS = 5
    private const val HEADER_ACCEPT_REDIRECT_UA = "X-Accept-Redirect-UA"
    private const val HEADER_REDIRECT_USER_AGENT = "X-Redirect-User-Agent"

    private data class CachedRedirect(
        val targetUrl: HttpUrl,
        val overrideUserAgent: String? = null,
        val expiresAtElapsedMs: Long
    )

    private val redirectCache = ConcurrentHashMap<String, CachedRedirect>()
    private val VOLATILE_REDIRECT_QUERY_PARAMS = setOf(
        "deviceid",
        "playsessionid",
        "api_key",
        "apikey"
    )
    private val REDIRECT_STATUS_CODES = setOf(301, 302, 303, 307, 308)

    /**
     * 缓存 STRM / 网盘 302 重定向后的最终 CDN 地址与可选的目标 `User-Agent`：
     * - 缓存键按规范化后的原始 URL（剔除 `DeviceId` / `PlaySessionId` / `api_key` 等易变参数）+ `User-Agent` 组合，
     *   确保下一集预取、MPV 大小探测、Range 分片、后台预取与拖动预览共享同一 302 结果，且不跨 UA 串用签名直链；
     * - 向媒体服务器声明 `X-Accept-Redirect-UA: 1`，若 302 响应附带 `X-Redirect-User-Agent`（例如 CloudDrive2 直链），
     *   在跳转至 CDN 前自动改写 `User-Agent` 并随缓存复用，避免产生 403；
     * - 签名直链过期返回 401/403/404/410 或网络失败时，自动清除缓存并回退原始 URL 重走 302。
     */
    val redirectCacheInterceptor: Interceptor = Interceptor { chain ->
        val originalRequest = chain.request()
        val method = originalRequest.method
        if (!method.equals("GET", ignoreCase = true) && !method.equals("HEAD", ignoreCase = true)) {
            return@Interceptor chain.proceed(originalRequest)
        }
        val originalKey = redirectCacheKey(originalRequest)
        val now = SystemClock.elapsedRealtime()
        val cached = redirectCache[originalKey]?.takeIf { it.expiresAtElapsedMs > now }
        if (cached != null) {
            val redirectedRequest = buildRedirectedRequest(originalRequest, cached.targetUrl, cached.overrideUserAgent)
            val cachedResponse = try {
                chain.proceed(redirectedRequest)
            } catch (_: IOException) {
                redirectCache.remove(originalKey, cached)
                null
            }
            if (cachedResponse != null) {
                if (cachedResponse.code !in setOf(401, 403, 404, 410)) {
                    return@Interceptor cachedResponse
                }
                cachedResponse.close()
                redirectCache.remove(originalKey, cached)
            }
        } else {
            redirectCache.remove(originalKey)
        }

        var currentRequest = originalRequest.newBuilder()
            .header(HEADER_ACCEPT_REDIRECT_UA, "1")
            .build()
        var effectiveOverrideUa: String? = null
        var followedRedirect = false

        for (hop in 0..MAX_REDIRECT_HOPS) {
            val response = chain.proceed(currentRequest)
            if (hop < MAX_REDIRECT_HOPS && response.code in REDIRECT_STATUS_CODES) {
                val location = response.header("Location")?.trim()
                val nextUrl = location?.let { currentRequest.url.resolve(it) }
                if (nextUrl != null) {
                    val hopUa = response.header(HEADER_REDIRECT_USER_AGENT)?.trim()?.takeIf { it.isNotEmpty() }
                    if (hopUa != null) {
                        effectiveOverrideUa = hopUa
                    }
                    response.close()
                    currentRequest = buildRedirectedRequest(originalRequest, nextUrl, effectiveOverrideUa)
                    followedRedirect = true
                    continue
                }
            }
            val finalUrl = response.request.url
            if (response.isSuccessful && (followedRedirect || response.priorResponse != null) && finalUrl != originalRequest.url) {
                rememberRedirectIfApplicable(originalKey, finalUrl, effectiveOverrideUa, now)
            }
            return@Interceptor response
        }

        chain.proceed(originalRequest)
    }

    private fun redirectCacheKey(request: Request): String {
        val url = request.url
        val base = url.newBuilder()
            .query(null)
            .fragment(null)
            .build()
            .toString()
        val normalizedParams = url.queryParameterNames
            .asSequence()
            .filterNot { it.lowercase() in VOLATILE_REDIRECT_QUERY_PARAMS }
            .sortedBy { it.lowercase() }
            .flatMap { name ->
                url.queryParameterValues(name)
                    .asSequence()
                    .map { value -> "${name.lowercase()}=${value.orEmpty()}" }
                    .sorted()
            }
            .joinToString("&")
        val normalizedUrl = if (normalizedParams.isEmpty()) base else "$base?$normalizedParams"
        val userAgent = request.header("User-Agent")?.trim().orEmpty()
        return "$normalizedUrl|ua=$userAgent"
    }

    private fun buildRedirectedRequest(
        original: Request,
        targetUrl: HttpUrl,
        overrideUserAgent: String?
    ): Request {
        val builder = original.newBuilder()
            .url(targetUrl)
            .removeHeader(HEADER_ACCEPT_REDIRECT_UA)
        if (!overrideUserAgent.isNullOrBlank()) {
            builder.header("User-Agent", overrideUserAgent)
        }
        // 跨 Host 直连 CDN 时剥离媒体服务器鉴权头，避免凭据泄露或被第三方拒绝。
        if (!original.url.host.equals(targetUrl.host, ignoreCase = true) ||
            original.url.port != targetUrl.port
        ) {
            builder.removeHeader("Authorization")
            builder.removeHeader("X-Emby-Authorization")
            builder.removeHeader("X-Emby-Token")
            builder.removeHeader("X-MediaBrowser-Token")
        }
        return builder.build()
    }

    private fun rememberRedirectIfApplicable(
        originalKey: String,
        finalUrl: HttpUrl,
        overrideUserAgent: String?,
        now: Long
    ) {
        if (redirectCache.size >= REDIRECT_CACHE_MAX_ENTRIES) {
            redirectCache.entries.removeIf { it.value.expiresAtElapsedMs <= now }
            if (redirectCache.size >= REDIRECT_CACHE_MAX_ENTRIES) redirectCache.clear()
        }
        redirectCache[originalKey] = CachedRedirect(
            targetUrl = finalUrl,
            overrideUserAgent = overrideUserAgent,
            expiresAtElapsedMs = now + REDIRECT_CACHE_TTL_MS
        )
    }

    @Volatile
    private var simpleCache: SimpleCache? = null
    @Volatile
    var activeCacheSizeMb: Int = 0
        private set
    private var databaseProvider: StandaloneDatabaseProvider? = null
    /** 复用 256 KiB 预取缓冲，避免每次 4 MiB 预取向 ART 大对象区（LOS）分配大数组触发上百毫秒 GC 停顿。 */
    private val prefetchBufferPool = ConcurrentLinkedQueue<ByteArray>()

    /**
     * 共享流媒体 OkHttp 客户端：复用 TCP/TLS 连接池与 HTTP/2 多路复用，并开启断链自动重试，
     * 避免弱网高 RTT 下每次 Range 分片重新建连握手引发抖动。
     */
    private val streamingHttpClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .applyServerTrust()
            .addInterceptor(redirectCacheInterceptor)
            .connectionPool(ConnectionPool(16, 5, TimeUnit.MINUTES))
            .connectTimeout(MEDIA_CONNECT_TIMEOUT_MS.toLong(), TimeUnit.MILLISECONDS)
            .readTimeout(MEDIA_READ_TIMEOUT_MS.toLong(), TimeUnit.MILLISECONDS)
            // 由 redirectCacheInterceptor 显式跟进 302，以便跨主机剥离鉴权头并应用 X-Redirect-User-Agent。
            .followRedirects(false)
            .followSslRedirects(false)
            .retryOnConnectionFailure(true)
            .build()
    }

    @Synchronized
    fun createDataSourceFactory(
        context: Context,
        cacheSizeMb: Int,
        defaultRequestHeaders: Map<String, String> = emptyMap(),
        timeoutMs: Int? = null
    ): DataSource.Factory {
        val appContext = context.applicationContext
        val client = if (timeoutMs != null) {
            streamingHttpClient.newBuilder()
                .connectTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                .readTimeout(timeoutMs.toLong(), TimeUnit.MILLISECONDS)
                .build()
        } else {
            streamingHttpClient
        }
        val httpDataSource = OkHttpDataSource.Factory(client)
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
        shouldContinue: () -> Boolean = { true },
        onProgress: ((Long) -> Unit)? = null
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
        val buffer = prefetchBufferPool.poll() ?: ByteArray(PREFETCH_BUFFER_BYTES)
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
                onProgress?.invoke(totalBytesRead)
            }
        } finally {
            runCatching { dataSource.close() }
            if (prefetchBufferPool.size < MAX_POOLED_PREFETCH_BUFFERS) {
                prefetchBufferPool.offer(buffer)
            }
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

    /**
     * 查询共享磁盘缓存中指定 [cacheKey] 所有已落盘并合并后的字节区间（半开区间 `[start, end]`）。
     * 用于在进度条上准确绘制多段缓存进度，以及判定任意目标位置是否可直接命中磁盘。
     */
    fun getCachedByteRanges(
        context: Context,
        cacheKey: String,
        totalSize: Long
    ): List<LongRange> {
        if (cacheKey.isBlank() || totalSize <= 0L) return emptyList()
        val cache = simpleCache ?: return emptyList()
        return runCatching {
            // 同一 key 的 CacheSpan 已按 position 排序，直接合并，避免为每个分片分配区间和二次排序。
            val merged = ArrayList<LongRange>()
            var currentStart = 0L
            var currentEnd = 0L
            for (span in cache.getCachedSpans(cacheKey)) {
                if (!span.isCached || span.length <= 0L) continue
                val start = span.position.coerceIn(0L, totalSize)
                val end = (span.position + span.length).coerceIn(start, totalSize)
                if (end <= start) continue
                if (currentEnd == 0L || start > currentEnd + MERGE_GAP_BYTES) {
                    if (currentEnd > 0L) merged.add(currentStart..currentEnd)
                    currentStart = start
                }
                currentEnd = maxOf(currentEnd, end)
            }
            if (currentEnd > 0L) merged.add(currentStart..currentEnd)
            merged
        }.getOrDefault(emptyList())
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

        activeCacheSizeMb = clampedCacheSizeMb
        simpleCache = cache
        return cache
    }
}
