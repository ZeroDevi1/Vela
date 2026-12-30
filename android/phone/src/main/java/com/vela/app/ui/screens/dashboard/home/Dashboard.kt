package com.vela.app.ui.screens.dashboard.home
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.LocalIndication
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ExitToApp
import androidx.compose.material.icons.automirrored.filled.ArrowForward
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.pulltorefresh.PullToRefreshDefaults
import androidx.compose.material3.pulltorefresh.rememberPullToRefreshState
import com.vela.app.ui.components.common.VelaModalBottomSheet
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.collectAsState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.app.download.DownloadRepositoryProvider
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.shared.preferences.Preferences
import com.vela.shared.util.image.JellyfinPosterImage
import com.vela.app.cast.CastController
import com.vela.app.ui.screens.cast.CastPlayback
import com.vela.app.ui.screens.cast.loadCastPlaybackData
import com.vela.app.ui.components.common.ScreenCastButton
import com.vela.shared.ui.components.common.*
import com.vela.shared.ui.theme.LocalPosterDisplayPrefs
import com.vela.data.model.BaseItemDto
import com.vela.data.model.MediaStream
import com.vela.data.model.HomeLibrarySectionData
import com.vela.data.model.PersistedHomeSnapshot
import com.vela.data.model.SeerrCatalog
import com.vela.data.model.SeerrCatalogItem
import com.vela.data.model.UserItemDataDto
import com.vela.data.network.NetworkModule
import com.vela.data.network.isAuthenticationStatusFailure
import com.vela.data.network.sameServerUrl
import com.vela.data.network.trimTrailingSlash
import com.vela.data.preferences.NetworkPreferences
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.data.repository.SeerrRepository
import com.vela.app.ui.screens.auth.ServerSwitchDialogsHost
import com.vela.app.ui.screens.auth.ServerSwitchViewModel
import com.vela.app.ui.screens.auth.ProfileImageLoader
import com.vela.app.ui.screens.auth.rememberServerSwitchDialogsState
import com.vela.app.ui.screens.dashboard.media.NEXT_UP_VIEW_ALL_PARENT_ID
import com.vela.app.ui.screens.dashboard.media.RESUME_VIEW_ALL_PARENT_ID
import com.vela.app.ui.screens.dashboard.settings.DownloadsScreen
import com.vela.app.ui.screens.dashboard.settings.ServerLineSwitchButton
import com.vela.app.ui.components.common.TopChromeScrim
import com.vela.app.ui.components.common.rememberCompactProgress
import com.vela.player.preferences.PlayerPreferences
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import androidx.compose.animation.core.*
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.foundation.border
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.vela.shared.R
import com.vela.app.ui.screens.dashboard.PosterSkeleton
import com.vela.app.ui.screens.dashboard.GenreSectionSkeleton
import com.vela.detail.CodecUtils
import androidx.compose.foundation.gestures.ScrollableDefaults
import androidx.compose.runtime.Stable
import androidx.compose.runtime.Immutable
import androidx.compose.foundation.lazy.LazyItemScope
import androidx.compose.ui.draw.drawWithCache
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.foundation.gestures.FlingBehavior
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.ui.graphics.toArgb
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import kotlinx.coroutines.flow.collect
import coil3.compose.AsyncImage
import coil3.compose.AsyncImagePainter
import coil3.imageLoader
import coil3.request.*
import coil3.size.Precision
import com.vela.shared.util.image.imageTagFor
import com.vela.shared.playback.UserDataRefreshSignals
import java.util.concurrent.ConcurrentHashMap

@Stable
@Immutable
data class QueryState<T>(
    val data: T? = null,
    val isLoading: Boolean = false,
    val isError: Boolean = false,
    val error: String? = null,
    val isStale: Boolean = false,
    val lastFetched: Long = 0L
) {
    val isSuccess: Boolean get() = data != null && !isError
    val isEmpty: Boolean get() = data == null && !isLoading && !isError
}

@Stable
@Immutable
data class QueryConfig(
    val staleTime: Long = 300_000L,
    val retryCount: Int = 1,
    val retryDelay: Long = 250L,
    val enabled: Boolean = true,
    val requestTimeoutMs: Long = NetworkPreferences.DEFAULT_REQUEST_TIMEOUT_MS.toLong()
)

class QueryManager(private val scope: CoroutineScope) {
    // 让 Compose 直接观察查询状态，数据未变化时不再高频轮询主线程。
    private val queries = mutableStateMapOf<String, QueryState<*>>()
    private val jobs = mutableMapOf<String, Job>()

    @Suppress("UNCHECKED_CAST")
    fun <T> getQuery(key: String): QueryState<T> {
        return queries[key] as? QueryState<T> ?: QueryState()
    }

    fun <T> setQuery(key: String, state: QueryState<T>) {
        queries[key] = state
    }

    fun <T> executeQuery(
        key: String,
        config: QueryConfig = QueryConfig(),
        fetcher: suspend () -> T
    ): QueryState<T> {
        val currentState = getQuery<T>(key)

        if (!config.enabled) {
            return currentState
        }

        val isStale = System.currentTimeMillis() - currentState.lastFetched > config.staleTime
        val hasNonEmptyData = when (val data = currentState.data) {
            is Collection<*> -> data.isNotEmpty()
            is Map<*, *> -> data.isNotEmpty()
            else -> data != null
        }
        if (hasNonEmptyData && !isStale) {
            return currentState
        }

        val isAlreadyFetching = jobs[key]?.isActive == true
        if (isAlreadyFetching) {
            return currentState
        }

        val newState = currentState.copy(isLoading = true, isError = false, error = null)
        setQuery(key, newState)

        jobs[key] = scope.launch {
            var lastException: Exception? = null
            var retryCount = 0

            while (retryCount <= config.retryCount) {
                try {
                    val result = withTimeout(config.requestTimeoutMs) {
                        withContext(Dispatchers.IO) { fetcher() }
                    }
                    setQuery(key, QueryState(
                        data = result,
                        isLoading = false,
                        isError = false,
                        error = null,
                        lastFetched = System.currentTimeMillis()
                    ))
                    break
                } catch (e: Exception) {
                    lastException = e
                    retryCount++

                    val Retry = when {
                        e.message?.contains("timeout", ignoreCase = true) == true -> true
                        e.message?.contains("connection", ignoreCase = true) == true -> true
                        e.message?.contains("network", ignoreCase = true) == true -> true
                        e.message?.contains("failed to connect", ignoreCase = true) == true -> true
                        e.message?.contains("unable to resolve host", ignoreCase = true) == true -> true
                        e is TimeoutCancellationException -> false
                        retryCount <= config.retryCount -> true
                        else -> false
                    }

                    if (Retry && retryCount <= config.retryCount) {
                        delay(config.retryDelay * retryCount)
                    } else {
                        setQuery(key, QueryState<T>(
                            data = currentState.data,
                            isLoading = false,
                            isError = true,
                            error = lastException.message ?: "Unknown error",
                            lastFetched = currentState.lastFetched
                        ))
                        break
                    }
                }
            }
        }

        return newState
    }

    fun invalidateQuery(key: String) {
        val currentState = queries[key]
        if (currentState != null) {
            queries[key] = currentState.copy(isStale = true, lastFetched = 0L)
        }
    }

    fun cancelQuery(key: String) {
        jobs[key]?.cancel()
        jobs.remove(key)
    }

    fun refreshStaleQueries() {
        val currentTime = System.currentTimeMillis()
        queries.forEach { (key, state) ->
            // 首页海报轮播只响应手动下拉刷新或切换服务器，不在返回首页时按过期时间自动重抽。
            if (key.startsWith("featured_")) return@forEach
            val isStale = currentTime - state.lastFetched > 300_000L
            if (isStale && !state.isLoading) {
                invalidateQuery(key)
            }
        }
    }

    fun cleanup() {
        jobs.values.forEach { it.cancel() }
        jobs.clear()
        queries.clear()
    }
}

@Composable
fun <T> useQuery(
    key: String,
    config: QueryConfig = QueryConfig(),
    fetcher: suspend () -> T
): QueryState<T> {
    val queryManager = LocalQueryManager.current
    val state = queryManager.getQuery<T>(key)
    var hasInitiated by remember(key, queryManager) { mutableStateOf(false) }

    LaunchedEffect(key, config, queryManager, state.isStale) {
        if (!config.enabled) return@LaunchedEffect

        hasInitiated = true
        if (state.data == null || (state.isStale && !state.isLoading)) {
            queryManager.executeQuery(key, config, fetcher)
        }
    }

    return if (!hasInitiated && state.data == null && !state.isError) {
        state.copy(isLoading = true)
    } else {
        state
    }
}

object ImagePreloader {
    private val preloadedUrls = ConcurrentHashMap.newKeySet<String>()
    private val imageUrlCache = ConcurrentHashMap<String, String>()
    private val preferredImageTypeCache = ConcurrentHashMap<String, String>()
    private val lastRenderedImageUrlCache = ConcurrentHashMap<String, String>()
    private val prefetchSemaphore = Semaphore(8)
    @Volatile
    private var activeSessionScope: String? = null

    fun syncSessionScope(scopeKey: String?) {
        val normalized = scopeKey?.trim()?.takeIf { it.isNotBlank() } ?: return
        val previous = activeSessionScope
        if (previous != null && previous != normalized) {
            clearAll()
        }
        activeSessionScope = normalized
    }

    fun clearAll() {
        preloadedUrls.clear()
        imageUrlCache.clear()
        preferredImageTypeCache.clear()
        lastRenderedImageUrlCache.clear()
    }
    private const val posterWidth = LibraryImageRequest.POSTER_WIDTH
    private const val posterHeight = LibraryImageRequest.POSTER_HEIGHT
    private const val posterQuality = LibraryImageRequest.POSTER_QUALITY
    private const val continueWatchingWidth = LibraryImageRequest.LANDSCAPE_WIDTH
    private const val continueWatchingHeight = LibraryImageRequest.LANDSCAPE_HEIGHT
    private const val continueWatchingQuality = LibraryImageRequest.LANDSCAPE_QUALITY
    private const val libraryLandscapeWidth = LibraryImageRequest.LANDSCAPE_WIDTH
    private const val libraryLandscapeHeight = LibraryImageRequest.LANDSCAPE_HEIGHT
    private const val libraryLandscapeQuality = LibraryImageRequest.LANDSCAPE_QUALITY

    private fun imageCacheKey(
        serverScope: String = "",
        itemId: String,
        imageType: String,
        width: Int,
        height: Int,
        quality: Int,
        hasImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): String = "$serverScope|$itemId|$imageType|$width|$height|$quality|enhancers=$hasImageEnhancers|tag=${imageTag.orEmpty()}"

    fun getCachedImageUrl(
        serverScope: String = "",
        itemId: String,
        imageType: String,
        width: Int,
        height: Int,
        quality: Int,
        hasImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): String? {
        return imageUrlCache[
            imageCacheKey(
                serverScope = serverScope,
                itemId = itemId,
                imageType = imageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = imageTag
            )
        ]
    }

    fun putCachedImageUrl(
        serverScope: String = "",
        itemId: String,
        imageType: String,
        width: Int,
        height: Int,
        quality: Int,
        hasImageEnhancers: Boolean = true,
        imageTag: String? = null,
        imageUrl: String
    ) {
        imageUrlCache[
            imageCacheKey(
                serverScope = serverScope,
                itemId = itemId,
                imageType = imageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = imageTag
            )
        ] = imageUrl
    }

    fun getLastRenderedImageUrl(
        serverScope: String = "",
        itemId: String,
        imageType: String,
        width: Int,
        height: Int,
        quality: Int,
        hasImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): String? {
        return lastRenderedImageUrlCache[
            imageCacheKey(
                serverScope = serverScope,
                itemId = itemId,
                imageType = imageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = imageTag
            )
        ]
    }

    fun putLastRenderedImageUrl(
        serverScope: String = "",
        itemId: String,
        imageType: String,
        width: Int,
        height: Int,
        quality: Int,
        hasImageEnhancers: Boolean = true,
        imageTag: String? = null,
        imageUrl: String
    ) {
        lastRenderedImageUrlCache[
            imageCacheKey(
                serverScope = serverScope,
                itemId = itemId,
                imageType = imageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = imageTag
            )
        ] = imageUrl
    }

    private fun imageTypePreferenceKey(
        serverScope: String = "",
        itemId: String?,
        seriesId: String?,
        itemType: String?,
        imageType: String,
        fallbackImageType: String?
    ): String {
        return "$serverScope|${itemId.orEmpty()}|${seriesId.orEmpty()}|${itemType.orEmpty()}|$imageType|${fallbackImageType.orEmpty()}"
    }

    fun getPreferredImageType(
        serverScope: String = "",
        itemId: String?,
        seriesId: String?,
        itemType: String?,
        imageType: String,
        fallbackImageType: String?
    ): String? {
        return preferredImageTypeCache[
            imageTypePreferenceKey(
                serverScope = serverScope,
                itemId = itemId,
                seriesId = seriesId,
                itemType = itemType,
                imageType = imageType,
                fallbackImageType = fallbackImageType
            )
        ]
    }

    fun setPreferredImageType(
        serverScope: String = "",
        itemId: String?,
        seriesId: String?,
        itemType: String?,
        imageType: String,
        fallbackImageType: String?,
        preferredImageType: String
    ) {
        preferredImageTypeCache[
            imageTypePreferenceKey(
                serverScope = serverScope,
                itemId = itemId,
                seriesId = seriesId,
                itemType = itemType,
                imageType = imageType,
                fallbackImageType = fallbackImageType
            )
        ] = preferredImageType
    }

    suspend fun preloadCriticalImages(
        items: List<BaseItemDto>,
        mediaRepository: MediaRepository,
        context: android.content.Context,
        maxItems: Int = 8
    ) = coroutineScope {
        val serverScope = mediaRepository.resolveImageServerKey()
        if (serverScope.isBlank()) return@coroutineScope
        val imageLoader = context.imageLoader
        items
            .asSequence()
            .mapNotNull { it.id }
            .distinct()
            .take(maxItems)
            .map { itemId ->
                async(Dispatchers.IO) {
                    prefetchSemaphore.withPermit {
                        val key = "${serverScope}|preload_$itemId"
                        if (!preloadedUrls.add(key)) return@withPermit

                        try {
                            val imageUrl = mediaRepository.getImageUrlString(
                                itemId = itemId,
                                imageType = "Primary",
                                width = posterWidth,
                                height = posterHeight,
                                quality = posterQuality
                            )
                            if (mediaRepository.imageServerKey.value != serverScope) {
                                preloadedUrls.remove(key)
                                return@withPermit
                            }
                            if (!imageUrl.isNullOrBlank()) {
                                imageUrlCache[
                                    imageCacheKey(
                                        serverScope = serverScope,
                                        itemId = itemId,
                                        imageType = "Primary",
                                        width = posterWidth,
                                        height = posterHeight,
                                        quality = posterQuality
                                    )
                                ] = imageUrl
                                imageLoader.enqueue(
                                    ImageRequest.Builder(context)
                                        .data(imageUrl)
                                        .memoryCachePolicy(CachePolicy.ENABLED)
                                        .diskCachePolicy(CachePolicy.ENABLED)
                                        .networkCachePolicy(CachePolicy.ENABLED)
                                        .precision(Precision.INEXACT)
                                        .allowHardware(true)
                                        .allowRgb565(false)
                                        .crossfade(false)
                                        .build()
                                )
                            }
                        } catch (e: Exception) {
                            preloadedUrls.remove(key)
                        }
                    }
                }
            }
            .toList()
            .awaitAll()
    }

    fun preloadRemainingImages(
        items: List<BaseItemDto>,
        mediaRepository: MediaRepository,
        context: android.content.Context,
        scope: CoroutineScope,
        skipFirst: Int = 8,
        maxItems: Int = 20
    ) {
        val remainingItems = items.drop(skipFirst).take(maxItems)
        if (remainingItems.isEmpty()) return
        scope.launch(Dispatchers.IO) {
            preloadCriticalImages(
                items = remainingItems,
                mediaRepository = mediaRepository,
                context = context,
                maxItems = remainingItems.size
            )
        }
    }

    suspend fun continueWatchingImages(
        items: List<BaseItemDto>,
        mediaRepository: MediaRepository,
        context: android.content.Context,
        maxItems: Int = 24,
        priorityCount: Int = 8
    ) = coroutineScope {
        val serverScope = mediaRepository.resolveImageServerKey()
        if (serverScope.isBlank()) return@coroutineScope
        val imageLoader = context.imageLoader
        val orderedItems = items
            .asSequence()
            .distinctBy { it.id }
            .take(maxItems)
            .toList()

        if (orderedItems.isEmpty()) return@coroutineScope

        val prioritized = orderedItems.take(priorityCount.coerceAtLeast(0))
        val remaining = orderedItems.drop(prioritized.size)

        // Prioritize first visible cards in order for faster perceived load.
        for (item in prioritized) {
            preloadContinueWatchingItem(
                serverScope = serverScope,
                item = item,
                mediaRepository = mediaRepository,
                imageLoader = imageLoader,
                context = context
            )
        }

        remaining
            .map { item ->
                async(Dispatchers.IO) {
                    prefetchSemaphore.withPermit {
                        preloadContinueWatchingItem(
                            serverScope = serverScope,
                            item = item,
                            mediaRepository = mediaRepository,
                            imageLoader = imageLoader,
                            context = context
                        )
                    }
                }
            }
            .toList()
            .awaitAll()
    }

    suspend fun MyMedia(
        libraries: List<BaseItemDto>,
        mediaRepository: MediaRepository,
        context: android.content.Context,
        maxItems: Int = 32
    ) = coroutineScope {
        val serverScope = mediaRepository.resolveImageServerKey()
        if (serverScope.isBlank()) return@coroutineScope
        val imageLoader = context.imageLoader
        libraries
            .asSequence()
            .distinctBy { it.id }
            .mapNotNull { it.id?.let { id -> id to it } }
            .take(maxItems)
            .map { (itemId, item) ->
                async(Dispatchers.IO) {
                    prefetchSemaphore.withPermit {
                        val preloadKey = "${serverScope}|my_media_landscape_preload_$itemId"
                        if (!preloadedUrls.add(preloadKey)) return@withPermit
                        try {
                            val imageTypes = listOf("Thumb", "Backdrop", "Primary")
                            var selectedType: String? = null
                            var selectedUrl: String? = null

                            for (type in imageTypes) {
                                val cached = getCachedImageUrl(
                                    serverScope = serverScope,
                                    itemId = itemId,
                                    imageType = type,
                                    width = libraryLandscapeWidth,
                                    height = libraryLandscapeHeight,
                                    quality = libraryLandscapeQuality
                                )
                                if (!cached.isNullOrBlank()) {
                                    selectedType = type
                                    selectedUrl = cached
                                    break
                                }

                                val Url = mediaRepository.getImageUrlString(
                                    itemId = itemId,
                                    imageType = type,
                                    width = libraryLandscapeWidth,
                                    height = libraryLandscapeHeight,
                                    quality = libraryLandscapeQuality
                                )
                                if (mediaRepository.imageServerKey.value != serverScope) {
                                    preloadedUrls.remove(preloadKey)
                                    return@withPermit
                                }
                                if (!Url.isNullOrBlank()) {
                                    putCachedImageUrl(
                                        serverScope = serverScope,
                                        itemId = itemId,
                                        imageType = type,
                                        width = libraryLandscapeWidth,
                                        height = libraryLandscapeHeight,
                                        quality = libraryLandscapeQuality,
                                        imageUrl = Url
                                    )
                                    selectedType = type
                                    selectedUrl = Url
                                    break
                                }
                            }

                            if (!selectedType.isNullOrBlank() && !selectedUrl.isNullOrBlank()) {
                                setPreferredImageType(
                                    serverScope = serverScope,
                                    itemId = item.id,
                                    seriesId = item.seriesId,
                                    itemType = item.type,
                                    imageType = "Thumb",
                                    fallbackImageType = "Backdrop",
                                    preferredImageType = selectedType
                                )
                                imageLoader.enqueue(
                                    ImageRequest.Builder(context)
                                        .data(selectedUrl)
                                        .memoryCachePolicy(CachePolicy.ENABLED)
                                        .diskCachePolicy(CachePolicy.ENABLED)
                                        .networkCachePolicy(CachePolicy.ENABLED)
                                        .precision(Precision.INEXACT)
                                        .allowHardware(true)
                                        .allowRgb565(false)
                                        .crossfade(false)
                                        .build()
                                )
                            }
                        } catch (_: Exception) {
                            preloadedUrls.remove(preloadKey)
                        }
                    }
                }
            }
            .toList()
            .awaitAll()
    }

    private suspend fun preloadContinueWatchingItem(
        serverScope: String,
        item: BaseItemDto,
        mediaRepository: MediaRepository,
        imageLoader: coil3.ImageLoader,
        context: android.content.Context
    ) {
        val itemId = item.id ?: return
        val itemType = item.type
        val requestIds = listOfNotNull(itemId, item.seriesId).distinct()
        val preloadKey = "${serverScope}|cw_preload_${itemId}_${item.seriesId.orEmpty()}"
        if (!preloadedUrls.add(preloadKey)) return

        try {
            val imageTypes = listOf("Thumb", "Backdrop", "Primary")
            var selectedType: String? = null
            var selectedUrl: String? = null

            for (type in imageTypes) {
                val requestIdsForType = when {
                    itemType == "Episode" &&
                        (type == "Thumb" || type == "Backdrop" || type == "Primary") -> {
                        listOfNotNull(item.seriesId, itemId).distinct()
                    }
                    else -> requestIds
                }
                for (requestId in requestIdsForType) {
                    val cached = getCachedImageUrl(
                        serverScope = serverScope,
                        itemId = requestId,
                        imageType = type,
                        width = continueWatchingWidth,
                        height = continueWatchingHeight,
                        quality = continueWatchingQuality
                    )
                    if (!cached.isNullOrBlank()) {
                        selectedType = type
                        selectedUrl = cached
                        break
                    }

                    val Url = mediaRepository.getImageUrlString(
                        itemId = requestId,
                        imageType = type,
                        width = continueWatchingWidth,
                        height = continueWatchingHeight,
                        quality = continueWatchingQuality
                    )
                    if (mediaRepository.imageServerKey.value != serverScope) {
                        preloadedUrls.remove(preloadKey)
                        return
                    }
                    if (!Url.isNullOrBlank()) {
                        putCachedImageUrl(
                            serverScope = serverScope,
                            itemId = requestId,
                            imageType = type,
                            width = continueWatchingWidth,
                            height = continueWatchingHeight,
                            quality = continueWatchingQuality,
                            imageUrl = Url
                        )
                        selectedType = type
                        selectedUrl = Url
                        break
                    }
                }
                if (!selectedType.isNullOrBlank()) break
            }

            if (!selectedType.isNullOrBlank() && !selectedUrl.isNullOrBlank()) {
                setPreferredImageType(
                    serverScope = serverScope,
                    itemId = item.id,
                    seriesId = item.seriesId,
                    itemType = itemType,
                    imageType = "Thumb",
                    fallbackImageType = "Backdrop",
                    preferredImageType = selectedType
                )
                imageLoader.enqueue(
                    ImageRequest.Builder(context)
                        .data(selectedUrl)
                        .memoryCachePolicy(CachePolicy.ENABLED)
                        .diskCachePolicy(CachePolicy.ENABLED)
                        .networkCachePolicy(CachePolicy.ENABLED)
                        .precision(Precision.INEXACT)
                        .allowHardware(true)
                        .allowRgb565(false)
                        .crossfade(false)
                        .build()
                )
            }
        } catch (_: Exception) {
            preloadedUrls.remove(preloadKey)
        }
    }

}

private val LocalImageRefreshVersion = compositionLocalOf { 0 }

@Composable
fun ImageLoader(
    itemId: String?,
    seriesId: String? = null,
    imageType: String = "Primary",
    fallbackImageType: String? = null,
    extraFallbackImageTypes: List<String> = emptyList(),
    preferSeriesIdForThumbBackdrop: Boolean = true,
    preferSeriesIdForEpisodePrimary: Boolean = true,
    allowRgb565: Boolean = false,
    contentDescription: String?,
    modifier: Modifier = Modifier,
    contentScale: ContentScale = ContentScale.Crop,
    cornerRadius: Int = 8,
    crossfadeMillis: Int = 60,
    mediaRepository: com.vela.data.repository.MediaRepository,
    imageMetadata: BaseItemDto? = null,
    itemType: String? = null, // Add item type to handle episodes properly
    hasImageEnhancers: Boolean = true,
    imageTag: String? = null
) {
    val activeServerScope by mediaRepository.imageServerKey.collectAsState()
    val serverScope = activeServerScope.orEmpty()
    val imageRefreshVersion = LocalImageRefreshVersion.current

    val imageTypes = remember(imageType, fallbackImageType, extraFallbackImageTypes) {
        buildList {
            add(imageType)
            if (!fallbackImageType.isNullOrBlank() && !fallbackImageType.equals(imageType, ignoreCase = true)) {
                add(fallbackImageType)
            }
            extraFallbackImageTypes
                .filter { it.isNotBlank() }
                .forEach { fallbackType ->
                    if (none { it.equals(fallbackType, ignoreCase = true) }) {
                        add(fallbackType)
                    }
                }
        }
    }
    val preferredImageType = remember(serverScope, imageRefreshVersion, itemId, seriesId, itemType, imageType, fallbackImageType) {
        if (serverScope.isBlank()) {
            null
        } else {
            ImagePreloader.getPreferredImageType(
                serverScope = serverScope,
                itemId = itemId,
                seriesId = seriesId,
                itemType = itemType,
                imageType = imageType,
                fallbackImageType = fallbackImageType
            )
        }
    }
    var imageTypeIndex by remember(serverScope, imageRefreshVersion, itemId, seriesId, itemType, imageType, fallbackImageType) {
        val preferredIndex = imageTypes.indexOfFirst { it.equals(preferredImageType, ignoreCase = true) }
        mutableStateOf(if (preferredIndex >= 0) preferredIndex else 0)
    }
    val currentImageType = imageTypes.getOrElse(imageTypeIndex) { imageType }
    val hasMoreFallbacks = imageTypeIndex < imageTypes.lastIndex

    val actualItemId = remember(itemId, seriesId, itemType, currentImageType, preferSeriesIdForThumbBackdrop, preferSeriesIdForEpisodePrimary) {
        when {
            itemType == "Episode" &&
                currentImageType == "Primary" &&
                preferSeriesIdForEpisodePrimary &&
                !seriesId.isNullOrBlank() -> seriesId
            (currentImageType == "Thumb" || currentImageType == "Backdrop" || currentImageType == "Banner") &&
                preferSeriesIdForThumbBackdrop &&
                !seriesId.isNullOrBlank() -> seriesId
            else -> itemId
        }
    }

    val (width, height, quality) = remember(currentImageType, imageType) {
        LibraryImageRequest.dimensions(
            currentImageType = currentImageType,
            requestedImageType = imageType
        )
    }
    val selectedImageTag = remember(imageMetadata, actualItemId, currentImageType, imageTag) {
        imageMetadata?.imageTagFor(
            imageType = currentImageType,
            targetItemId = actualItemId
        ) ?: imageTag
    }
    val initialFastUrl = remember(
        serverScope,
        imageRefreshVersion,
        actualItemId,
        currentImageType,
        width,
        height,
        quality,
        hasImageEnhancers,
        selectedImageTag
    ) {
        if (actualItemId.isNullOrBlank() || serverScope.isBlank()) {
            null
        } else {
            ImagePreloader.getLastRenderedImageUrl(
                serverScope = serverScope,
                itemId = actualItemId,
                imageType = currentImageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = selectedImageTag
            ) ?: ImagePreloader.getCachedImageUrl(
                serverScope = serverScope,
                itemId = actualItemId,
                imageType = currentImageType,
                width = width,
                height = height,
                quality = quality,
                hasImageEnhancers = hasImageEnhancers,
                imageTag = selectedImageTag
            ) ?: mediaRepository.getImageUrlStringFast(
                itemId = actualItemId,
                imageType = currentImageType,
                width = width,
                height = height,
                quality = quality,
                enableImageEnhancers = hasImageEnhancers,
                imageTag = selectedImageTag
            )?.also { fastUrl ->
                ImagePreloader.putCachedImageUrl(
                    serverScope = serverScope,
                    itemId = actualItemId,
                    imageType = currentImageType,
                    width = width,
                    height = height,
                    quality = quality,
                    hasImageEnhancers = hasImageEnhancers,
                    imageTag = selectedImageTag,
                    imageUrl = fastUrl
                )
            }
        }
    }
    var imageUrl by remember(serverScope, imageRefreshVersion, actualItemId, currentImageType, hasImageEnhancers, selectedImageTag) { mutableStateOf(initialFastUrl) }
    var hasError by remember(serverScope, imageRefreshVersion, actualItemId, currentImageType, hasImageEnhancers, selectedImageTag) { mutableStateOf(false) }
    var isImageLoaded by remember(serverScope, imageRefreshVersion, actualItemId, currentImageType, hasImageEnhancers, selectedImageTag) {
        mutableStateOf(!initialFastUrl.isNullOrBlank())
    }
    var hasRenderedSuccess by remember(serverScope, imageRefreshVersion, actualItemId, currentImageType, hasImageEnhancers, selectedImageTag) {
        mutableStateOf(!initialFastUrl.isNullOrBlank())
    }
    val context = LocalContext.current

    LaunchedEffect(serverScope, imageRefreshVersion, actualItemId, currentImageType, hasImageEnhancers, selectedImageTag) {
        if (actualItemId != null) {
            hasError = false
            if (!imageUrl.isNullOrBlank()) {
                isImageLoaded = true
                return@LaunchedEffect
            }
            isImageLoaded = false
            try {
                val resolvedServerScope = serverScope.ifBlank {
                    withContext(Dispatchers.IO) { mediaRepository.resolveImageServerKey() }
                }
                val cachedUrl = if (resolvedServerScope.isNotBlank()) {
                    ImagePreloader.getCachedImageUrl(
                        serverScope = resolvedServerScope,
                        itemId = actualItemId,
                        imageType = currentImageType,
                        width = width,
                        height = height,
                        quality = quality,
                        hasImageEnhancers = hasImageEnhancers,
                        imageTag = selectedImageTag
                    )
                } else {
                    null
                }
                if (!cachedUrl.isNullOrBlank()) {
                    imageUrl = cachedUrl
                    ImagePreloader.setPreferredImageType(
                        serverScope = resolvedServerScope,
                        itemId = itemId,
                        seriesId = seriesId,
                        itemType = itemType,
                        imageType = imageType,
                        fallbackImageType = fallbackImageType,
                        preferredImageType = currentImageType
                    )
                    return@LaunchedEffect
                }
                val Url = withContext(Dispatchers.IO) {
                    mediaRepository.getImageUrlString(
                        itemId = actualItemId,
                        imageType = currentImageType,
                        width = width,
                        height = height,
                        quality = quality,
                        enableImageEnhancers = hasImageEnhancers,
                        imageTag = selectedImageTag
                    )
                }
                val latestScope = mediaRepository.imageServerKey.value.orEmpty().ifBlank { resolvedServerScope }
                if (!Url.isNullOrBlank()) {
                    imageUrl = Url
                    if (latestScope.isNotBlank()) {
                        ImagePreloader.putCachedImageUrl(
                            serverScope = latestScope,
                            itemId = actualItemId,
                            imageType = currentImageType,
                            width = width,
                            height = height,
                            quality = quality,
                            hasImageEnhancers = hasImageEnhancers,
                            imageTag = selectedImageTag,
                            imageUrl = Url
                        )
                        ImagePreloader.setPreferredImageType(
                            serverScope = latestScope,
                            itemId = itemId,
                            seriesId = seriesId,
                            itemType = itemType,
                            imageType = imageType,
                            fallbackImageType = fallbackImageType,
                            preferredImageType = currentImageType
                        )
                    }
                } else if (hasMoreFallbacks) {
                    imageTypeIndex += 1
                } else {
                    hasError = true
                }
            } catch (e: Exception) {
                if (hasMoreFallbacks) {
                    imageTypeIndex += 1
                } else {
                    hasError = true
                }
            }
        } else {
            if (hasMoreFallbacks) {
                imageTypeIndex += 1
            } else {
                imageUrl = null
                hasError = true
            }
        }
    }

    val activeImageUrl = imageUrl
    val rememberedRequest = remember(context, activeImageUrl, allowRgb565, crossfadeMillis) {
        activeImageUrl?.takeIf { it.isNotEmpty() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .memoryCachePolicy(CachePolicy.ENABLED)
                .diskCachePolicy(CachePolicy.ENABLED)
                .networkCachePolicy(CachePolicy.ENABLED)
                .precision(Precision.INEXACT)
                .allowHardware(true)
                .allowRgb565(allowRgb565)
                .crossfade(crossfadeMillis)
                .build()
        }
    }

    Box(modifier = modifier) {
        if (rememberedRequest != null && !hasError) {
            AsyncImage(
                model = rememberedRequest,
                contentDescription = contentDescription,
                modifier = Modifier
                    .fillMaxSize()
                    .clip(RoundedCornerShape(cornerRadius.dp)),
                contentScale = contentScale,
                onState = { state ->
                    when (state) {
                        is AsyncImagePainter.State.Success -> {
                            hasError = false
                            isImageLoaded = true
                            hasRenderedSuccess = true
                            val renderedItemId = actualItemId
                            val renderedUrl = imageUrl
                            val renderedScope = serverScope.ifBlank { mediaRepository.imageServerKey.value.orEmpty() }
                            if (renderedScope.isNotBlank() && !renderedItemId.isNullOrBlank() && !renderedUrl.isNullOrBlank()) {
                                ImagePreloader.putLastRenderedImageUrl(
                                    serverScope = renderedScope,
                                    itemId = renderedItemId,
                                    imageType = currentImageType,
                                    width = width,
                                    height = height,
                                    quality = quality,
                                    hasImageEnhancers = hasImageEnhancers,
                                    imageTag = selectedImageTag,
                                    imageUrl = renderedUrl
                                )
                            }
                        }
                        is AsyncImagePainter.State.Error -> {
                            if (hasMoreFallbacks) {
                                imageUrl = null
                                imageTypeIndex += 1
                                hasError = false
                                isImageLoaded = false
                                hasRenderedSuccess = false
                            } else {
                                hasError = true
                                isImageLoaded = false
                                hasRenderedSuccess = false
                            }
                        }
                        is AsyncImagePainter.State.Loading,
                        is AsyncImagePainter.State.Empty -> {
                            if (!hasRenderedSuccess) {
                                isImageLoaded = false
                            }
                        }
                    }
                }
            )
        }

    }
}

val LocalQueryManager = compositionLocalOf<QueryManager> {
    error("QueryManager not provided")
}

private object DashboardHomeQueryStore {
    private var ownerSessionKey: String? = null
    private var manager: QueryManager? = null

    @Synchronized
    fun get(sessionKey: String?): QueryManager {
        val existing = manager
        if (existing != null) {
            if (sessionKey == null) {
                return existing
            }
            if (ownerSessionKey == sessionKey) {
                return existing
            }
        }
        manager?.cleanup()
        ownerSessionKey = sessionKey
        manager = QueryManager(CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate))
        return manager!!
    }

}

@Stable
object ScrollOptimization {
    @Composable
    fun rememberUltraSmoothFlingBehavior(): FlingBehavior {
        return ScrollableDefaults.flingBehavior()
    }

    val optimizedContentPadding = PaddingValues(horizontal = 16.dp)

    val optimizedSpacing = 12.dp

    val listItemSpacing = 8.dp

    fun getScrollContainerModifier(): Modifier = Modifier
        .fillMaxWidth()
}

data class Movie(
    val id: String,
    val title: String,
    val year: String,
    val posterUrl: String? = null
)

@Stable
@Immutable
data class StableBaseItem(
    val id: String?,
    val name: String?,
    val type: String?,
    val seriesId: String?,
    val seriesName: String?,
    val productionYear: Int?,
    val userData: UserItemDataDto?,
    val episodeCount: Int?,
    val recursiveItemCount: Int?,
    val collectionType: String?
) {
    val displayName: String by lazy {
        name ?: "Unknown Title"
    }

    val hasProgress: Boolean by lazy {
        userData?.playedPercentage != null && userData.playedPercentage!! > 0
    }

    val progressPercentage: Float by lazy {
        (userData?.playedPercentage?.toFloat() ?: 0f) / 100f
    }

    val isWatched: Boolean by lazy {
        userData?.played == true
    }

    companion object {
        fun from(item: BaseItemDto): StableBaseItem {
            return StableBaseItem(
                id = item.id,
                name = item.name,
                type = item.type,
                seriesId = item.seriesId,
                seriesName = item.seriesName,
                productionYear = item.productionYear,
                userData = item.userData,
                episodeCount = item.episodeCount,
                recursiveItemCount = item.recursiveItemCount,
                collectionType = item.collectionType
            )
        }
    }
}

@Stable
@Immutable
private data class PagedHomeItems(
    val items: List<BaseItemDto>,
    val totalCount: Int
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Dashboard(
    onLogout: () -> Unit = {},
    onNavigateToDetail: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> },
    /** “最近添加”行的查看全部：与 [onNavigateToViewAll] 相同，但本次固定按添加日期倒序。 */
    onNavigateToRecentlyAdded: (String, String?, String) -> Unit = onNavigateToViewAll,
    onNavigateToPlayer: (String) -> Unit = {},
    onNavigateToDownloads: () -> Unit = {},
    onAddServer: () -> Unit = {},
    onNavigateToServers: () -> Unit = {},
    onAddUser: (serverUrl: String, serverName: String?) -> Unit = { _, _ -> },
    isTabActive: Boolean = true,
    dashboardScrollState: LazyListState? = null
) {
    var selectedCategory by rememberSaveable { mutableStateOf(HomeCategory.HOME) }
    var showAccountOverview by rememberSaveable { mutableStateOf(false) }
    var showManageLibraries by rememberSaveable { mutableStateOf(false) }
    val context = LocalContext.current
    val appContext = remember(context) { context.applicationContext }
    val mediaRepository = remember { com.vela.data.repository.MediaRepositoryProvider.getInstance(context) }
    val seerrRepository = remember(appContext) { SeerrRepository(appContext) }
    val downloadRepository = remember { DownloadRepositoryProvider.getInstance(context) }
    val preferences = remember { Preferences(context) }
    val authRepository = remember { com.vela.data.repository.AuthRepositoryProvider.getInstance(context) }
    val scope = rememberCoroutineScope()
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(context.applicationContext as android.app.Application)
    }
    val serverSwitchUiState by serverSwitchViewModel.uiState.collectAsStateWithLifecycle()
    val networkRequestTimeoutMs = NetworkPreferences(context).getTimeoutConfig().requestTimeoutMs.toLong()
    val networkAvailabilityFlow = remember(appContext) {
        NetworkModule.observeNetworkAvailability(appContext)
    }
    val isNetworkAvailable by networkAvailabilityFlow.collectAsStateWithLifecycle(
        initialValue = NetworkModule.isInternetAvailable(appContext)
    )
    val featureCarouselEnabled by preferences.FeatureCarouselEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isFeatureCarouselEnabled()
        )
    val featureCarouselHeight by preferences.FeatureCarouselHeight()
        .collectAsStateWithLifecycle(
            initialValue = preferences.getFeatureCarouselHeight()
        )
    val featureCarouselStyle by preferences.FeatureCarouselStyle()
        .collectAsStateWithLifecycle(
            initialValue = preferences.getFeatureCarouselStyle()
        )
    val showMyMediaOnHome by preferences.ShowMyMediaOnHomeEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isShowMyMediaOnHomeEnabled()
        )
    val autoplayTrailersEnabled by preferences.autoplayTrailersEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isAutoplayTrailersEnabled()
        )
    val continueWatchingEnabled by preferences.ContinueWatchingEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isContinueWatchingEnabled()
        )
    val nextUpEnabled by preferences.NextUpEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isNextUpEnabled()
        )
    val hideWatchedEnabled by preferences.HideWatchedEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isHideWatchedEnabled()
        )
    val useEpisodeImagesEnabled by preferences.UseEpisodeImagesEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isUseEpisodeImagesEnabled()
        )
    val showContinuePlayButton by preferences.ShowContinuePlayButtonEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isShowContinuePlayButtonEnabled()
        )
    val seerrStudiosEnabled by preferences.SeerrStudiosEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isSeerrStudiosEnabled()
        )
    val seerrNetworksEnabled by preferences.SeerrNetworksEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isSeerrNetworksEnabled()
        )
    val posterEnhancersEnabled by preferences.PosterEnhancersEnabled()
        .collectAsStateWithLifecycle(
            initialValue = preferences.isPosterEnhancersEnabled()
        )
    val trackedDownloads by downloadRepository.observeTrackedDownloads().collectAsState(initial = emptyList())
    val serverSwitchDialogsState = rememberServerSwitchDialogsState()
    val guardPrivateServer = rememberPrivateServerGuard()
    val userDataRefreshEvent by UserDataRefreshSignals.refreshEvent.collectAsState()

    LaunchedEffect(featureCarouselEnabled) {
        if (!featureCarouselEnabled && selectedCategory != HomeCategory.HOME) {
            selectedCategory = HomeCategory.HOME
        }
    }

    val sessionSnapshot by authRepository.observeActiveSession().collectAsState(
        initial = authRepository.getActiveSessionSnapshot()
    )
    val activeSavedServer = remember(sessionSnapshot.savedServers, sessionSnapshot.activeServerId) {
        sessionSnapshot.savedServers.firstOrNull { savedServer ->
            savedServer.id == sessionSnapshot.activeServerId
        }
    }
    val initialSessionKey = remember(sessionSnapshot.activeServerId, sessionSnapshot.serverUrl, sessionSnapshot.username) {
        "${sessionSnapshot.activeServerId.orEmpty()}|${sessionSnapshot.serverUrl?.let(::trimTrailingSlash).orEmpty()}|${sessionSnapshot.username.orEmpty()}"
    }
    var persistedHomeSnapshot by remember(initialSessionKey) {
        mutableStateOf<PersistedHomeSnapshot?>(
            mediaRepository.getPersistedHomeSnapshot()?.takeIf { snapshot ->
                val expectedUrl = sessionSnapshot.serverUrl?.let(::trimTrailingSlash)
                val snapshotUrl = snapshot.serverUrl?.let(::trimTrailingSlash)
                (expectedUrl == null || snapshotUrl == expectedUrl) &&
                    (sessionSnapshot.username == null || snapshot.username == sessionSnapshot.username)
            }
        )
    }
    val currentUsername = sessionSnapshot.username ?: persistedHomeSnapshot?.username
    val currentServerName = activeSavedServer?.displayName()
        ?: sessionSnapshot.serverName
        ?: persistedHomeSnapshot?.serverName
    val currentServerUrl = sessionSnapshot.serverUrl ?: persistedHomeSnapshot?.serverUrl
    val currentServerType = sessionSnapshot.serverType
    val currentProfileImageUrl = activeSavedServer?.profileImageUrl ?: persistedHomeSnapshot?.profileImageUrl
    val isEmbyServer = currentServerType.equals("EMBY", ignoreCase = true)
    val disablePosterEnhancers = isEmbyServer && posterEnhancersEnabled
    val dashboardSessionKey = remember(sessionSnapshot.activeServerId, currentServerUrl, currentUsername) {
        "${sessionSnapshot.activeServerId.orEmpty()}|${currentServerUrl?.let(::trimTrailingSlash).orEmpty()}|${currentUsername.orEmpty()}"
    }
    val HeaderUserName = currentUsername
        ?.takeIf { it.isNotBlank() }
        ?: "User"
    var noCarouselProfileImageUrl by remember(dashboardSessionKey) {
        mutableStateOf(persistedHomeSnapshot?.profileImageUrl)
    }
    val usersForCurrentServer = remember(
        sessionSnapshot.savedServers,
        currentServerUrl,
        sessionSnapshot.activeServerId
    ) {
        sessionSnapshot.savedServers
            .filter { savedServer ->
                currentServerUrl != null &&
                    sameServerUrl(savedServer.serverUrl, currentServerUrl)
            }
            .sortedWith(
                compareByDescending<com.vela.data.repository.AuthRepository.SavedServer> {
                    it.id == sessionSnapshot.activeServerId
                }.thenBy { it.username.lowercase() }
            )
    }
    LaunchedEffect(featureCarouselEnabled, dashboardSessionKey, HeaderUserName) {
        if (featureCarouselEnabled) return@LaunchedEffect

        if (!noCarouselProfileImageUrl.isNullOrBlank()) return@LaunchedEffect

        val user = withContext(Dispatchers.IO) {
            try {
                mediaRepository.getCurrentUser().getOrNull()
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                null
            }
        }
        currentCoroutineContext().ensureActive()
        val profileUrl = withContext(Dispatchers.IO) {
            try {
                mediaRepository.getUserProfileImageUrl(user?.primaryImageTag)
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                null
            }
        }
        currentCoroutineContext().ensureActive()
        noCarouselProfileImageUrl = profileUrl
    }
    val queryManager = remember(dashboardSessionKey) {
        ImagePreloader.syncSessionScope(dashboardSessionKey)
        DashboardHomeQueryStore.get(dashboardSessionKey)
    }
    var imageRefreshVersion by remember(dashboardSessionKey) { mutableIntStateOf(0) }
    var previousSessionKey by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(dashboardSessionKey, isNetworkAvailable) {
        if (previousSessionKey != null && previousSessionKey != dashboardSessionKey) {
            Cache.clear()
            ImagePreloader.clearAll()
            CachedData.clearAllCache()
        }
        previousSessionKey = dashboardSessionKey
        persistedHomeSnapshot = mediaRepository.loadPersistedHomeSnapshot()
    }

    LaunchedEffect(dashboardSessionKey, persistedHomeSnapshot) {
        val snapshot = persistedHomeSnapshot ?: return@LaunchedEffect
        val persistedProfileUrl = snapshot.profileImageUrl
        if (!persistedProfileUrl.isNullOrBlank() && noCarouselProfileImageUrl.isNullOrBlank()) {
            noCarouselProfileImageUrl = persistedProfileUrl
        }
    }

    LaunchedEffect(dashboardSessionKey, isNetworkAvailable) {
        if (!isNetworkAvailable) return@LaunchedEffect

        val userResult = mediaRepository.getCurrentUser()
        currentCoroutineContext().ensureActive()
        val forceLogout = if (userResult.isSuccess) {
            val user = userResult.getOrNull()
            val isVideoTranscodingEnabled = user?.policy?.enableVideoPlaybackTranscoding ?: user?.let { true }
            val isAudioTranscodingEnabled = user?.policy?.enableAudioPlaybackTranscoding ?: user?.let { true }
            val isSyncTranscodingEnabled = user?.policy?.enableSyncTranscoding ?: user?.let { true }
            val profileUrl = try {
                mediaRepository.getUserProfileImageUrl(user?.primaryImageTag)
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                null
            }
            currentCoroutineContext().ensureActive()
            if (!profileUrl.isNullOrBlank()) {
                noCarouselProfileImageUrl = profileUrl
            }
            authRepository.updateActiveServerProfileImage(
                profileImageUrl = profileUrl ?: persistedHomeSnapshot?.profileImageUrl
            )
            val activeUsername = currentUsername ?: persistedHomeSnapshot?.username
            mediaRepository.persistHomeSnapshot(
                username = activeUsername,
                serverName = currentServerName,
                serverUrl = currentServerUrl,
                profileImageUrl = profileUrl,
                isAdministrator = user?.policy?.isAdministrator,
                isVideoTranscodingAllowed = isVideoTranscodingEnabled,
                isAudioTranscodingAllowed = isAudioTranscodingEnabled,
                isSyncTranscodingAllowed = isSyncTranscodingEnabled
            )
            user?.policy?.isDisabled == true
        } else {
            userResult.exceptionOrNull().isAuthenticationStatusFailure()
        }

        if (forceLogout) {
            authRepository.logout()
            mediaRepository.clearPersistedHomeSnapshot()
            CachedData.clearAllCache()
            onLogout()
        }
    }

    val lazyColumnState = dashboardScrollState ?: rememberLazyListState()

    CompositionLocalProvider(
        LocalQueryManager provides queryManager,
        LocalImageRefreshVersion provides imageRefreshVersion
    ) {

        val featuredQuery = useQuery(
            key = "featured_$selectedCategory",
            config = QueryConfig(
                staleTime = Long.MAX_VALUE,
                enabled = isTabActive && isNetworkAvailable && featureCarouselEnabled,
                requestTimeoutMs = networkRequestTimeoutMs
            )
        ) {
            val result = when (selectedCategory) {
                HomeCategory.MOVIES -> mediaRepository.getUserItems(
                    parentId = null,
                    includeItemTypes = "Movie",
                    sortBy = "Random",
                    sortOrder = null,
                    limit = 10,
                    startIndex = 0,
                    recursive = true,
                    fields = "BasicSyncInfo,Genres,CommunityRating,CriticRating,ProductionYear,PremiereDate,OfficialRating,Overview,RemoteTrailers"
                )
                HomeCategory.TV_SHOWS -> mediaRepository.getUserItems(
                    parentId = null,
                    includeItemTypes = "Series",
                    sortBy = "Random",
                    sortOrder = null,
                    limit = 10,
                    startIndex = 0,
                    recursive = true,
                    fields = "BasicSyncInfo,Genres,CommunityRating,CriticRating,ProductionYear,PremiereDate,OfficialRating,Overview,RemoteTrailers"
                )
                else -> mediaRepository.getUserItems(
                    parentId = null,
                    includeItemTypes = "Movie,Series",
                    sortBy = "Random",
                    sortOrder = null,
                    limit = 10,
                    startIndex = 0,
                    recursive = true,
                    fields = "BasicSyncInfo,Genres,CommunityRating,CriticRating,ProductionYear,PremiereDate,OfficialRating,Overview,RemoteTrailers"
                )
            }

            result.fold(
                onSuccess = { query ->
                    query.items
                        .orEmpty()
                        .filter { it.id != null && !it.name.isNullOrBlank() }
                },
                onFailure = { throw it }
            )
        }

        val continueWatchingQuery = useQuery(
            key = "continue_watching_resume_api_v3",
            config = QueryConfig(
                staleTime = 60_000L,
                enabled = isTabActive && selectedCategory == HomeCategory.HOME && isNetworkAvailable && continueWatchingEnabled,
                retryCount = 2,
                retryDelay = 250L,
                requestTimeoutMs = networkRequestTimeoutMs
            )
        ) {
            val result = mediaRepository.getResumeItemsPage(limit = 24)
            result.fold(
                onSuccess = { page ->
                    val items = page.items.orEmpty()
                    val seenKeys = mutableSetOf<String>()
                    val validItems = items.filter { item ->
                        item.id != null && !item.name.isNullOrBlank()
                    }.filter { item ->
                        val keys = when {
                            item.type.equals("Episode", ignoreCase = true) -> buildSet {
                                item.providerIds?.get("Tvdb")?.let { add("tvdb:$it") }
                                add("${item.seriesName ?: item.name}:S${item.parentIndexNumber}E${item.indexNumber}")
                            }
                            else -> buildSet {
                                item.providerIds?.get("Tmdb")?.let { add("tmdb:$it") }
                                item.providerIds?.get("Imdb")?.let { add("imdb:$it") }
                                add("${item.name}:${item.productionYear}")
                            }
                        }
                        if (keys.any { it in seenKeys }) {
                            false
                        } else {
                            seenKeys.addAll(keys)
                            true
                        }
                    }
                    if (validItems.isNotEmpty()) {
                        ImagePreloader.continueWatchingImages(
                            items = validItems,
                            mediaRepository = mediaRepository,
                            context = context,
                            maxItems = minOf(validItems.size, 12),
                            priorityCount = minOf(validItems.size, 6)
                        )
                    }
                    PagedHomeItems(
                        items = validItems,
                        totalCount = (page.totalRecordCount ?: validItems.size).coerceAtLeast(validItems.size)
                    )
                },
                onFailure = { throw it }
            )
        }

        val nextUpQuery = useQuery(
            key = "home_next_up_api_v2",
            config = QueryConfig(
                staleTime = 60_000L,
                enabled = isTabActive && selectedCategory == HomeCategory.HOME && isNetworkAvailable && nextUpEnabled,
                retryCount = 2,
                retryDelay = 250L,
                requestTimeoutMs = networkRequestTimeoutMs
            )
        ) {
            val result = mediaRepository.getNextUpItemsPage(limit = 24)
            result.fold(
                onSuccess = { page ->
                    val items = page.items.orEmpty()
                    val seenNextUpKeys = mutableSetOf<String>()
                    val validItems = items
                        .filter { item ->
                            item.id != null &&
                                (
                                    !item.name.isNullOrBlank() ||
                                        !item.episodeTitle.isNullOrBlank() ||
                                        !item.seriesName.isNullOrBlank()
                                    )
                        }
                        .filter { item ->
                            val keys = when {
                                item.type.equals("Episode", ignoreCase = true) -> buildSet {
                                    item.providerIds?.get("Tvdb")?.let { add("tvdb:$it") }
                                    add("${item.seriesName ?: item.name}:S${item.parentIndexNumber}E${item.indexNumber}")
                                }
                                else -> buildSet {
                                    item.providerIds?.get("Tmdb")?.let { add("tmdb:$it") }
                                    item.providerIds?.get("Imdb")?.let { add("imdb:$it") }
                                    add("${item.name}:${item.productionYear}")
                                }
                            }
                            if (keys.any { it in seenNextUpKeys }) {
                                false
                            } else {
                                seenNextUpKeys.addAll(keys)
                                true
                            }
                        }
                    if (validItems.isNotEmpty()) {
                        ImagePreloader.continueWatchingImages(
                            items = validItems,
                            mediaRepository = mediaRepository,
                            context = context,
                            maxItems = minOf(validItems.size, 12),
                            priorityCount = minOf(validItems.size, 6)
                        )
                    }
                    PagedHomeItems(
                        items = validItems,
                        totalCount = (page.totalRecordCount ?: validItems.size).coerceAtLeast(validItems.size)
                    )
                },
                onFailure = { throw it }
            )
        }

        val homeLibraryBurstQuery = useQuery(
            key = "home_library_burst",
            config = QueryConfig(
                staleTime = 300_000L,
                enabled = isTabActive && selectedCategory == HomeCategory.HOME && isNetworkAvailable,
                retryCount = 1,
                retryDelay = 200L,
                requestTimeoutMs = networkRequestTimeoutMs
            )
        ) {
            val result = mediaRepository.getHomeLibrarySections(
                maxLibraries = null,
                itemsPerLibrary = 14
            )
            result.fold(
                onSuccess = { sections ->
                    sections.mapNotNull { section ->
                        val libraryId = section.library.id ?: return@mapNotNull null
                        HomeLibrarySectionUi(
                            libraryId = libraryId,
                            libraryName = section.library.name ?: "Library",
                            collectionType = section.library.collectionType,
                            items = section.items
                        )
                    }
                },
                onFailure = { throw it }
            )
        }

        val homeMyMediaLibrariesQuery = useQuery(
            key = "home_my_media_libraries",
            config = QueryConfig(
                staleTime = 300_000L,
                enabled = isTabActive && selectedCategory == HomeCategory.HOME && isNetworkAvailable,
                retryCount = 1,
                retryDelay = 200L,
                requestTimeoutMs = networkRequestTimeoutMs
            )
        ) {
            val result = mediaRepository.getUserViews()
            result.fold(
                onSuccess = { queryResult ->
                    queryResult.items
                        .orEmpty()
                        .asSequence()
                        .filter { library ->
                            val libraryId = library.id
                            val libraryName = library.name
                            val type = library.type
                            val collectionType = library.collectionType
                            libraryId != null &&
                                !libraryName.isNullOrBlank() &&
                                collectionType != "boxsets" &&
                                collectionType != "playlists" &&
                                collectionType != "folders" &&
                                (type == "CollectionFolder" || type == "Folder")
                        }
                        .distinctBy { it.id }
                        .toList()
                },
                onFailure = { throw it }
            )
        }

        val persistedFeaturedItems = if (selectedCategory == HomeCategory.HOME && isNetworkAvailable) {
            persistedHomeSnapshot?.featuredHomeItems.orEmpty()
        } else {
            emptyList()
        }
        val FeaturedItems = featuredQuery.data ?: persistedFeaturedItems

        val persistedContinueWatchingItems = if (selectedCategory == HomeCategory.HOME && isNetworkAvailable && continueWatchingEnabled) {
            persistedHomeSnapshot?.continueWatchingItems.orEmpty()
        } else {
            emptyList()
        }
        val ContinueWatchingItems = continueWatchingQuery.data?.items ?: persistedContinueWatchingItems
        val continueWatchingTotalCount = continueWatchingQuery.data?.totalCount ?: ContinueWatchingItems.size

        val persistedNextUpItems = if (selectedCategory == HomeCategory.HOME && isNetworkAvailable && nextUpEnabled) {
            persistedHomeSnapshot?.nextUpItems.orEmpty()
        } else {
            emptyList()
        }
        val NextUpItems = nextUpQuery.data?.items ?: persistedNextUpItems
        val nextUpTotalCount = nextUpQuery.data?.totalCount ?: NextUpItems.size

        val persistedLibrarySections = if (selectedCategory == HomeCategory.HOME && isNetworkAvailable) {
            persistedHomeSnapshot?.homeLibrarySections
                .orEmpty()
                .map { it.toUiSection() }
        } else {
            emptyList()
        }
        val LibrarySections = homeLibraryBurstQuery.data ?: persistedLibrarySections

        val persistedMyMediaLibraries = if (selectedCategory == HomeCategory.HOME && isNetworkAvailable) {
            persistedHomeSnapshot?.myMediaLibraries.orEmpty()
        } else {
            emptyList()
        }
        val MyMediaLibraries = if (selectedCategory == HomeCategory.HOME) {
            homeMyMediaLibrariesQuery.data ?: persistedMyMediaLibraries
        } else {
            emptyList()
        }
        val seerrStudios = remember { SeerrCatalog.popularStudios(limit = 12) }
        val seerrNetworks = remember { SeerrCatalog.popularNetworks() }
        val isSeerrConnected = seerrRepository.getSavedConnectionInfo(sessionSnapshot.activeServerId)?.isVerified == true
        val SeerrStudios = if (
            selectedCategory == HomeCategory.HOME &&
            isSeerrConnected && seerrStudiosEnabled
        ) {
            seerrStudios
        } else {
            emptyList()
        }
        val SeerrNetworks = if (
            selectedCategory == HomeCategory.HOME && isSeerrConnected && seerrNetworksEnabled
        ) {
            seerrNetworks
        } else {
            emptyList()
        }

        LaunchedEffect(isTabActive, isNetworkAvailable) {
            if (isTabActive && isNetworkAvailable) {
                queryManager.refreshStaleQueries()
            }
        }
        LaunchedEffect(isTabActive, selectedCategory, isNetworkAvailable) {
            if (isTabActive && selectedCategory == HomeCategory.HOME && isNetworkAvailable) {
                queryManager.invalidateQuery("home_library_burst")
                if (continueWatchingEnabled) {
                    val cachedContinueWatching =
                        queryManager.getQuery<PagedHomeItems>("continue_watching_resume_api_v3")
                    if (cachedContinueWatching.data?.items.isNullOrEmpty()) {
                        queryManager.invalidateQuery("continue_watching_resume_api_v3")
                    }
                }
                if (nextUpEnabled) {
                    val cachedNextUp = queryManager.getQuery<PagedHomeItems>("home_next_up_api_v2")
                    if (cachedNextUp.data?.items.isNullOrEmpty()) {
                        queryManager.invalidateQuery("home_next_up_api_v2")
                    }
                }
            }
        }
        LaunchedEffect(
            userDataRefreshEvent,
            continueWatchingEnabled,
            nextUpEnabled
        ) {
            if (userDataRefreshEvent == null) return@LaunchedEffect

            queryManager.invalidateQuery("home_library_burst")
            if (continueWatchingEnabled) {
                queryManager.invalidateQuery("continue_watching_resume_api_v3")
            }
            if (nextUpEnabled) {
                queryManager.invalidateQuery("home_next_up_api_v2")
            }
        }
        LaunchedEffect(continueWatchingQuery.data?.items?.hashCode(), isNetworkAvailable) {
            if (!isNetworkAvailable) return@LaunchedEffect
            val items = continueWatchingQuery.data?.items ?: return@LaunchedEffect
            mediaRepository.persistHomeSnapshot(continueWatchingItems = items)
            if (items.isEmpty()) return@LaunchedEffect
            ImagePreloader.continueWatchingImages(
                items = items,
                mediaRepository = mediaRepository,
                context = context,
                maxItems = items.size.coerceAtMost(4),
                priorityCount = 4
            )
        }

        LaunchedEffect(nextUpQuery.data?.items?.hashCode(), isNetworkAvailable) {
            if (!isNetworkAvailable) return@LaunchedEffect
            val items = nextUpQuery.data?.items ?: return@LaunchedEffect
            mediaRepository.persistHomeSnapshot(nextUpItems = items)
            if (items.isEmpty()) return@LaunchedEffect
            ImagePreloader.continueWatchingImages(
                items = items,
                mediaRepository = mediaRepository,
                context = context,
                maxItems = items.size.coerceAtMost(4),
                priorityCount = 4
            )
        }

        LaunchedEffect(featuredQuery.data?.hashCode(), selectedCategory, isNetworkAvailable) {
            if (selectedCategory != HomeCategory.HOME || !isNetworkAvailable) return@LaunchedEffect
            val items = featuredQuery.data ?: return@LaunchedEffect
            mediaRepository.persistHomeSnapshot(featuredHomeItems = items)
        }

        LaunchedEffect(homeLibraryBurstQuery.data?.hashCode(), isNetworkAvailable) {
            if (!isNetworkAvailable) return@LaunchedEffect
            val sections = homeLibraryBurstQuery.data ?: return@LaunchedEffect
            if (sections.isEmpty()) return@LaunchedEffect
            mediaRepository.persistHomeSnapshot(
                homeLibrarySections = sections.map { it.toPersistedSection() }
            )

            val orderedItems = sections
                .flatMap { section -> section.items }
                .distinctBy { it.id }
            if (orderedItems.isEmpty()) return@LaunchedEffect

            ImagePreloader.preloadCriticalImages(
                items = orderedItems,
                mediaRepository = mediaRepository,
                context = context,
                maxItems = 24
            )
        }

        LaunchedEffect(homeMyMediaLibrariesQuery.data?.hashCode(), isNetworkAvailable) {
            if (!isNetworkAvailable) return@LaunchedEffect
            val libraries = homeMyMediaLibrariesQuery.data ?: return@LaunchedEffect
            mediaRepository.persistHomeSnapshot(myMediaLibraries = libraries)
        }

        LaunchedEffect(
            selectedCategory,
            MyMediaLibraries.hashCode(),
            isNetworkAvailable
        ) {
            if (selectedCategory != HomeCategory.HOME || !isNetworkAvailable) return@LaunchedEffect
            if (MyMediaLibraries.isEmpty()) return@LaunchedEffect
            ImagePreloader.MyMedia(
                libraries = MyMediaLibraries,
                mediaRepository = mediaRepository,
                context = context,
                maxItems = MyMediaLibraries.size
            )
        }

        val featureParallaxOffsetPx = 0f

        if (!isNetworkAvailable) {
            if (trackedDownloads.any { it.isOfflineAvailable }) {
                DownloadsScreen(
                    onBackPressed = {},
                    embedded = true,
                    onPlayItem = onNavigateToPlayer
                )
            } else {
                Box(
                    modifier = Modifier.fillMaxSize()
                ) {
                    OfflineState(serverName = currentServerName)
                }
            }
        }

        if (isNetworkAvailable) {
            val selectServer: (com.vela.data.repository.AuthRepository.SavedServer) -> Unit = { server ->
                guardPrivateServer(server) {
                    serverSwitchViewModel.switchServer(
                        serverId = server.id,
                        activeServerId = sessionSnapshot.activeServerId
                    )
                }
            }
            val continueWatchingTitle = stringResource(R.string.dashboard_continue_watching)
            val nextUpTitle = stringResource(R.string.dashboard_next_up)
            var isManualRefreshing by remember { mutableStateOf(false) }
            val pullRefreshState = rememberPullToRefreshState()
            val anyHomeQueryBusy = (featureCarouselEnabled && (featuredQuery.isLoading || featuredQuery.isStale)) ||
                (selectedCategory == HomeCategory.HOME && (
                    homeLibraryBurstQuery.isLoading || homeLibraryBurstQuery.isStale ||
                        homeMyMediaLibrariesQuery.isLoading || homeMyMediaLibrariesQuery.isStale ||
                        (continueWatchingEnabled && (continueWatchingQuery.isLoading || continueWatchingQuery.isStale)) ||
                        (nextUpEnabled && (nextUpQuery.isLoading || nextUpQuery.isStale))
                    ))
            LaunchedEffect(isManualRefreshing, anyHomeQueryBusy) {
                if (isManualRefreshing && !anyHomeQueryBusy) {
                    isManualRefreshing = false
                }
            }

            PullToRefreshBox(
                isRefreshing = isManualRefreshing,
                onRefresh = {
                    isManualRefreshing = true
                    ImagePreloader.clearAll()
                    imageRefreshVersion += 1
                    if (featureCarouselEnabled) {
                        queryManager.invalidateQuery("featured_$selectedCategory")
                    }
                    if (selectedCategory == HomeCategory.HOME) {
                        queryManager.invalidateQuery("home_library_burst")
                        queryManager.invalidateQuery("home_my_media_libraries")
                        if (continueWatchingEnabled) {
                            queryManager.invalidateQuery("continue_watching_resume_api_v3")
                        }
                        if (nextUpEnabled) {
                            queryManager.invalidateQuery("home_next_up_api_v2")
                        }
                    }
                },
                state = pullRefreshState,
                indicator = {
                    PullToRefreshDefaults.Indicator(
                        state = pullRefreshState,
                        isRefreshing = isManualRefreshing,
                        modifier = Modifier
                            .align(Alignment.TopCenter)
                            .statusBarsPadding()
                    )
                },
                modifier = Modifier.fillMaxSize()
            ) {
            LazyColumn(
                state = lazyColumnState,
                modifier = Modifier
                    .fillMaxSize()
                    .background(MaterialTheme.colorScheme.background),
                verticalArrangement = Arrangement.spacedBy(14.dp),
                contentPadding = PaddingValues(bottom = 112.dp)
            ) {
                if (featureCarouselEnabled) {
                    item(key = "feature_tab_$dashboardSessionKey") {
                        FeatureTab(
                            featuredItems = FeaturedItems,
                            isLoading = featuredQuery.isLoading && FeaturedItems.isEmpty(),
                            error = featuredQuery.error,
                            selectedCategory = selectedCategory,
                            carouselHeight = featureCarouselHeight,
                            carouselStyle = featureCarouselStyle,
                            verticalParallaxOffsetPx = featureParallaxOffsetPx,
                            savedServers = sessionSnapshot.savedServers,
                            activeServerId = sessionSnapshot.activeServerId,
                            onSelectServer = selectServer,
                            onNavigateToDownloads = onNavigateToDownloads,
                            onAddServer = onAddServer,
                            onItemClick = onNavigateToDetail,
                            onPlayMediaId = onNavigateToPlayer,
                            onLogout = onLogout,
                            onProfileClick = { showAccountOverview = true },
                            onCategorySelected = { category ->
                                selectedCategory = category
                            }
                        )
                    }
                } else {
                    item(key = "no_carousel_top_header") {
                        HomeTopBar(
                            selectedCategory = selectedCategory,
                            onCategorySelected = { category -> selectedCategory = category },
                            lines = activeSavedServer?.resolvedLines().orEmpty(),
                            activeLineId = activeSavedServer?.activeLine()?.id,
                            onSwitchLine = { lineId ->
                                val serverId = activeSavedServer?.id
                                if (!serverId.isNullOrBlank()) {
                                    scope.launch {
                                        authRepository.switchServerLine(serverId, lineId, force = true).onSuccess {
                                            mediaRepository.clearPersistedHomeSnapshot()
                                            CachedData.clearAllCache()
                                        }
                                    }
                                }
                            },
                            onCastButtonClick = {},
                            userProfileImageUrl = currentProfileImageUrl ?: noCarouselProfileImageUrl,
                            serverTypeRaw = currentServerType,
                            savedServers = sessionSnapshot.savedServers,
                            activeServerId = sessionSnapshot.activeServerId,
                            onSelectServer = selectServer,
                            onNavigateToDownloads = onNavigateToDownloads,
                            onAddServer = onAddServer,
                            onOpenAccountOverview = { showAccountOverview = true },
                            overArtwork = false,
                            showCategoryPicker = true
                        )
                    }
                }

                val ShowMyMediaSection =
                    showMyMediaOnHome && selectedCategory == HomeCategory.HOME && (
                        MyMediaLibraries.isNotEmpty() ||
                            (homeMyMediaLibrariesQuery.isLoading && MyMediaLibraries.isEmpty())
                        )

                val ShowContinueWatchingSection =
                    continueWatchingEnabled && selectedCategory == HomeCategory.HOME && (
                        ContinueWatchingItems.isNotEmpty() ||
                            continueWatchingQuery.isError ||
                            (continueWatchingQuery.isLoading && persistedContinueWatchingItems.isNotEmpty())
                        )

                val ShowNextUpSection =
                    nextUpEnabled && selectedCategory == HomeCategory.HOME && (
                        NextUpItems.isNotEmpty() ||
                            nextUpQuery.isError ||
                            (nextUpQuery.isLoading && persistedNextUpItems.isNotEmpty())
                        )

                if (ShowMyMediaSection) {
                    item(key = "my_media_section") {
                        HomeMyMediaSection(
                            libraries = MyMediaLibraries,
                            isLoading = homeMyMediaLibrariesQuery.isLoading && MyMediaLibraries.isEmpty(),
                            error = if (homeMyMediaLibrariesQuery.isError) homeMyMediaLibrariesQuery.error else null,
                            mediaRepository = mediaRepository,
                            disablePosterEnhancers = disablePosterEnhancers,
                            onLibraryClick = { library ->
                                val contentType = when (library.collectionType) {
                                    "movies" -> "MOVIES"
                                    "tvshows" -> "SERIES"
                                    "music" -> "MUSIC"
                                    "books" -> "BOOKS"
                                    else -> "ALL"
                                }
                                onNavigateToViewAll(
                                    contentType,
                                    library.id,
                                    library.name ?: "Library"
                                )
                            }
                        )
                    }
                }

                if (SeerrStudios.isNotEmpty()) {
                    item(key = "seerr_studios_section") {
                        SeerrCatalogSection(
                            title = "Studios",
                            items = SeerrStudios,
                            onItemClick = { studio ->
                                onNavigateToViewAll(
                                    "SEERR_STUDIO",
                                    studio.id,
                                    studio.name
                                )
                            }
                        )
                    }
                }

                if (ShowContinueWatchingSection) {
                    item(key = "continue_watching_section") {
                        ContinueWatchingSection(
                            items = ContinueWatchingItems,
                            totalCount = continueWatchingTotalCount,
                            isLoading = continueWatchingQuery.isLoading && ContinueWatchingItems.isEmpty(),
                            error = if (continueWatchingQuery.isError) continueWatchingQuery.error else null,
                            useEpisodeImages = useEpisodeImagesEnabled,
                            showPlayButton = showContinuePlayButton,
                            onPlayClick = { item -> item.id?.let(onNavigateToPlayer) },
                            onViewAllClick = {
                                onNavigateToViewAll("ALL", RESUME_VIEW_ALL_PARENT_ID, continueWatchingTitle)
                            },
                            onItemClick = onNavigateToDetail
                        )
                    }
                }

                if (SeerrNetworks.isNotEmpty()) {
                    item(key = "seerr_networks_section") {
                        SeerrCatalogSection(
                            title = "Networks",
                            items = SeerrNetworks,
                            onItemClick = { network ->
                                onNavigateToViewAll(
                                    "SEERR_NETWORK",
                                    network.id,
                                    network.name
                                )
                            }
                        )
                    }
                }

                if (ShowNextUpSection) {
                    item(key = "next_up_section") {
                        ContinueWatchingSection(
                            titleRes = R.string.dashboard_next_up,
                            errorMessageRes = R.string.dashboard_failed_next_up,
                            items = NextUpItems,
                            totalCount = nextUpTotalCount,
                            isLoading = nextUpQuery.isLoading && NextUpItems.isEmpty(),
                            error = if (nextUpQuery.isError) nextUpQuery.error else null,
                            useEpisodeImages = useEpisodeImagesEnabled,
                            showPlayButton = showContinuePlayButton,
                            onPlayClick = { item -> item.id?.let(onNavigateToPlayer) },
                            onViewAllClick = {
                                onNavigateToViewAll("ALL", NEXT_UP_VIEW_ALL_PARENT_ID, nextUpTitle)
                            },
                            onItemClick = onNavigateToDetail
                        )
                    }
                }

                if (selectedCategory == HomeCategory.HOME) {
                    val libraries = LibrarySections
                    if (homeLibraryBurstQuery.isError && libraries.isEmpty()) {
                        item(key = "home_libraries_error") {
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(horizontal = 16.dp, vertical = 12.dp)
                            ) {
                                Text(
                                    text = stringResource(R.string.dashboard_failed_load_libraries),
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    style = MaterialTheme.typography.bodySmall
                                )
                            }
                        }
                    } else if (libraries.isNotEmpty()) {
                        itemsIndexed(
                            items = libraries,
                            key = { index, section -> section.libraryId.ifBlank { "library_$index" } }
                        ) { _, section ->
                            val filteredSection = remember(section, hideWatchedEnabled) {
                                if (!hideWatchedEnabled) {
                                    section
                                } else {
                                    section.copy(items = section.items.filter { it.userData?.played != true })
                                }
                            }
                            BurstLibrarySection(
                                section = filteredSection,
                                mediaRepository = mediaRepository,
                                disablePosterEnhancers = disablePosterEnhancers,
                                onItemClick = onNavigateToDetail,
                                onNavigateToViewAll = onNavigateToRecentlyAdded
                            )
                        }
                    }
                } else if (selectedCategory == HomeCategory.MOVIES) {
                    item(key = "movies_genres") {
                        MovieGenreSections(
                            disablePosterEnhancers = disablePosterEnhancers,
                            onItemClick = onNavigateToDetail,
                            onNavigateToViewAll = onNavigateToViewAll
                        )
                    }
                } else if (selectedCategory == HomeCategory.TV_SHOWS) {
                    item(key = "tv_genres") {
                        TVShowGenreSections(
                            disablePosterEnhancers = disablePosterEnhancers,
                            onItemClick = onNavigateToDetail,
                            onNavigateToViewAll = onNavigateToViewAll
                        )
                    }
                }
            }
            }
            // 首页顶栏随列表滚走；滚动后给状态栏补一层渐显遮罩，避免时间、电量图标压在海报上。
            val statusBarScrimProgress = rememberCompactProgress(lazyColumnState, 96.dp)
            Box(modifier = Modifier.fillMaxSize()) {
                TopChromeScrim(progress = { statusBarScrimProgress.value }, chromeHeight = 0.dp)
            }
        }
    }

    if (showAccountOverview) {
        AccountOverview(
            userName = currentUsername,
            serverName = currentServerName,
            profileImageUrl = currentProfileImageUrl ?: noCarouselProfileImageUrl,
            serverTypeRaw = currentServerType,
            canChangeUser = usersForCurrentServer.isNotEmpty(),
            onDismiss = { showAccountOverview = false },
            onManageLibraries = {
                showAccountOverview = false
                showManageLibraries = true
            },
            onChangeUser = {
                showAccountOverview = false
                serverSwitchDialogsState.openUsers(currentServerName, usersForCurrentServer)
            },
            onLogout = {
                showAccountOverview = false
                scope.launch {
                    authRepository.logout()
                    mediaRepository.clearPersistedHomeSnapshot()
                    CachedData.clearAllCache()
                    onLogout()
                }
            }
        )
    }

    if (showManageLibraries) {
        ManageLibrariesSheet(
            onDismiss = { showManageLibraries = false },
            onLibrariesChanged = {
                queryManager.invalidateQuery("home_library_burst")
                queryManager.invalidateQuery("home_my_media_libraries")
                persistedHomeSnapshot = null
                scope.launch {
                    mediaRepository.clearPersistedHomeSnapshot()
                }
            }
        )
    }

    ServerSwitchDialogsHost(
        state = serverSwitchDialogsState,
        savedServers = sessionSnapshot.savedServers,
        activeServerId = sessionSnapshot.activeServerId,
        currentServerName = sessionSnapshot.serverName,
        currentServerUrl = sessionSnapshot.serverUrl,
        isSwitching = serverSwitchUiState.isBusy,
        onAddServer = onAddServer,
        onAddUser = onAddUser,
        onServerSelected = { server, dismissDialog ->
            guardPrivateServer(server) {
                serverSwitchViewModel.switchServer(
                    serverId = server.id,
                    activeServerId = sessionSnapshot.activeServerId,
                    onSwitchComplete = dismissDialog
                )
            }
        },
        onRequestRemoveServer = serverSwitchDialogsState::requestRemoval,
        onRequestRemoveUser = serverSwitchDialogsState::requestRemoval,
        onRemoveServer = { serverId, onRemoveComplete ->
            serverSwitchViewModel.removeServer(
                serverId = serverId,
                onRemoveComplete = onRemoveComplete
            )
        }
    )
}

@Composable
private fun TopHeader(
    serverName: String?,
    serverTypeRaw: String?,
    userName: String?,
    userImageUrl: String?,
    onProfileClick: (() -> Unit)? = null,
    onServerClick: (() -> Unit)? = null,
    lines: List<com.vela.data.repository.AuthRepository.ServerLine> = emptyList(),
    activeLineId: String? = null,
    onSwitchLine: (String) -> Unit = {}
) {
    BrandHeader(
        serverName = serverName,
        modifier = Modifier
            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top)),
        showUserIcon = true,
        userName = userName,
        userImageUrl = userImageUrl,
        userServerTypeRaw = serverTypeRaw,
        onProfileClick = onProfileClick,
        onServerClick = onServerClick,
        lines = lines,
        activeLineId = activeLineId,
        onSwitchLine = onSwitchLine
    )
}

@Composable
private fun BrandHeader(
    serverName: String?,
    modifier: Modifier = Modifier,
    showUserIcon: Boolean = false,
    userName: String? = null,
    userImageUrl: String? = null,
    userServerTypeRaw: String? = null,
    onProfileClick: (() -> Unit)? = null,
    onServerClick: (() -> Unit)? = null,
    lines: List<com.vela.data.repository.AuthRepository.ServerLine> = emptyList(),
    activeLineId: String? = null,
    onSwitchLine: (String) -> Unit = {}
) {
    val displayServerName = serverName?.takeIf { it.isNotBlank() } ?: stringResource(R.string.dashboard_server_fallback)
    val headerChipShape = CircleShape
    val serverInteraction = remember { MutableInteractionSource() }
    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Surface(
            shape = headerChipShape,
            color = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.86f),
            border = BorderStroke(
                width = 1.dp,
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
            ),
            modifier = Modifier
                .then(
                    if (onServerClick != null) {
                        Modifier
                            .velaPressScale(serverInteraction, pressedScale = 0.95f)
                            .clip(headerChipShape)
                            .clickable(
                                interactionSource = serverInteraction,
                                indication = LocalIndication.current,
                                onClick = onServerClick
                            )
                    } else {
                        Modifier
                    }
                )
        ) {
            Row(
                modifier = Modifier.padding(start = 6.dp, end = 14.dp, top = 6.dp, bottom = 6.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Box(
                    modifier = Modifier
                        .size(34.dp)
                        .clip(CircleShape)
                        .background(MaterialTheme.colorScheme.surfaceContainerLowest.copy(alpha = 0.5f)),
                    contentAlignment = Alignment.Center
                ) {
                    Image(
                        painter = painterResource(id = R.drawable.vela_logo),
                        contentDescription = stringResource(R.string.app_name),
                        modifier = Modifier.size(26.dp)
                    )
                }
                Spacer(modifier = Modifier.width(10.dp))
                Text(
                    text = displayServerName,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold,
                    color = MaterialTheme.colorScheme.onSurface
                )
            }
        }

        if (showUserIcon) {
            val context = LocalContext.current
            val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
            val playerPreferences = remember { PlayerPreferences(context) }
            val scope = rememberCoroutineScope()
            val castPlaybackState by CastController.playbackState.collectAsState()
            var showCastPlaybackSheet by remember { mutableStateOf(false) }
            var castPlaybackArtworkUrl by remember { mutableStateOf<String?>(null) }
            var castPlaybackStreams by remember { mutableStateOf<List<MediaStream>>(emptyList()) }
            var castPlaybackAudioStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
            var castPlaybackSubtitleStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
            var castTracks by remember { mutableStateOf(false) }

            LaunchedEffect(context) {
                CastController.ensureInitialized(context)
            }

            fun clearCastPlaybackState() {
                castPlaybackArtworkUrl = null
                castPlaybackStreams = emptyList()
                castPlaybackAudioStreamIndex = null
                castPlaybackSubtitleStreamIndex = null
                castTracks = false
            }

            suspend fun prepareCastPlaybackState(castItemId: String) {
                val playbackData = loadCastPlaybackData(
                    mediaRepository = mediaRepository,
                    playerPreferences = playerPreferences,
                    itemId = castItemId
                )
                castPlaybackArtworkUrl = playbackData.artworkUrl
                castPlaybackStreams = playbackData.streams
                castPlaybackAudioStreamIndex = playbackData.selectedAudioStreamIndex
                castPlaybackSubtitleStreamIndex = playbackData.selectedSubtitleStreamIndex
            }

            fun openCastPlayback() {
                showCastPlaybackSheet = true
                val castItemId = castPlaybackState.currentItemId
                if (castItemId.isNullOrBlank()) return
                scope.launch {
                    prepareCastPlaybackState(castItemId)
                }
            }

            fun updateCastTracks(audioStreamIndex: Int?, subtitleStreamIndex: Int?) {
                if (castTracks) return
                val castItemId = castPlaybackState.currentItemId ?: return

                scope.launch {
                    castTracks = true
                    try {
                        val castResult = CastController.castItem(
                            context = context,
                            mediaRepository = mediaRepository,
                            itemId = castItemId,
                            title = castPlaybackState.mediaTitle,
                            subtitle = castPlaybackState.mediaSubtitle,
                            itemType = null,
                            artworkUrl = castPlaybackState.artworkUrl ?: castPlaybackArtworkUrl,
                            startPositionMs = castPlaybackState.positionMs,
                            audioStreamIndex = audioStreamIndex,
                            subtitleStreamIndex = subtitleStreamIndex
                        )

                        if (castResult.isSuccess) {
                            castPlaybackAudioStreamIndex = audioStreamIndex
                            castPlaybackSubtitleStreamIndex = subtitleStreamIndex
                            playerPreferences.setPreferredAudioStreamIndex(castItemId, audioStreamIndex)
                            playerPreferences.setPreferredSubtitleStreamIndex(castItemId, subtitleStreamIndex)
                        }
                    } finally {
                        castTracks = false
                    }
                }
            }

            LaunchedEffect(castPlaybackState.isConnected, castPlaybackState.isCastingMedia) {
                if (showCastPlaybackSheet && !castPlaybackState.isConnected) {
                    showCastPlaybackSheet = false
                }
                if (!castPlaybackState.isConnected) {
                    clearCastPlaybackState()
                }
            }

            val isLightTheme = MaterialTheme.colorScheme.background.luminance() > 0.5f
            val headerActionContainer = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.86f)
            val headerActionBorder = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
            val headerActionTint = MaterialTheme.colorScheme.onSurface
            val castConnectedTint = if (isLightTheme) Color(0xFF0B875B) else Color(0xFF62FFB6)

            Row(
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                ServerLineSwitchButton(
                    lines = lines,
                    activeLineId = activeLineId,
                    onSwitchLine = onSwitchLine,
                    tint = headerActionTint,
                    containerColor = headerActionContainer,
                    borderColor = headerActionBorder,
                    buttonSize = 36.dp,
                    iconSize = 19.dp
                )
                Surface(
                    shape = CircleShape,
                    color = headerActionContainer,
                    contentColor = headerActionTint,
                    border = BorderStroke(1.dp, headerActionBorder),
                    modifier = Modifier.size(36.dp)
                ) {
                    ScreenCastButton(
                        onConnectedClick = { openCastPlayback() },
                        size = 36.dp,
                        iconSize = 19.dp,
                        disconnectedTint = headerActionTint,
                        connectedTint = castConnectedTint
                    )
                }
                UserProfileAvatar(
                    imageUrl = userImageUrl,
                    serverTypeRaw = userServerTypeRaw,
                    onClick = { onProfileClick?.invoke() },
                    modifier = Modifier.size(34.dp)
                )
            }

            if (showCastPlaybackSheet) {
                CastPlayback(
                    castState = castPlaybackState,
                    streams = castPlaybackStreams,
                    fallbackArtworkUrl = castPlaybackArtworkUrl,
                    selectedAudioStreamIndex = castPlaybackAudioStreamIndex,
                    selectedSubtitleStreamIndex = castPlaybackSubtitleStreamIndex,
                    isTrackSelectionUpdating = castTracks,
                    onDismissRequest = { showCastPlaybackSheet = false },
                    onTogglePlayPause = { CastController.togglePlayPause(context) },
                    onStopCasting = { CastController.stopPlayback(context) },
                    onDisconnect = {
                        CastController.disconnect(context)
                        showCastPlaybackSheet = false
                    },
                    onSeekTo = { seekPosition -> CastController.seekTo(context, seekPosition) },
                    onTrackSelectionChanged = { audioStreamIndex, subtitleStreamIndex ->
                        updateCastTracks(audioStreamIndex, subtitleStreamIndex)
                    }
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AccountOverview(
    userName: String?,
    serverName: String?,
    profileImageUrl: String?,
    serverTypeRaw: String?,
    canChangeUser: Boolean,
    onDismiss: () -> Unit,
    onManageLibraries: () -> Unit,
    onChangeUser: () -> Unit,
    onLogout: () -> Unit
) {
    VelaModalBottomSheet(
        onDismissRequest = onDismiss,
        containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
        shape = RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp),
        scrimColor = MaterialTheme.colorScheme.scrim.copy(alpha = 0.72f),
        dragHandle = {
            BottomSheetDefaults.DragHandle(
                color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.4f)
            )
        }
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp, vertical = 8.dp)
                .padding(bottom = 24.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 4.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                Box(
                    modifier = Modifier
                        .size(58.dp)
                        .clip(RoundedCornerShape(18.dp))
                        .background(MaterialTheme.colorScheme.surfaceContainerHigh)
                ) {
                    ProfileImageLoader(
                        imageUrl = profileImageUrl,
                        serverTypeRaw = serverTypeRaw,
                        modifier = Modifier.fillMaxSize()
                    )
                }
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(2.dp)
                ) {
                    Text(
                        text = userName?.takeIf { it.isNotBlank() }
                            ?: stringResource(R.string.settings_unknown_user),
                        style = MaterialTheme.typography.titleLarge,
                        color = MaterialTheme.colorScheme.onSurface,
                        fontWeight = FontWeight.SemiBold
                    )
                    Text(
                        text = serverName?.takeIf { it.isNotBlank() }
                            ?: stringResource(R.string.settings_unknown_server),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            }

            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f))

            AccountActionRow(
                icon = Icons.Rounded.Person,
                label = stringResource(R.string.settings_change_user),
                tint = MaterialTheme.colorScheme.onSecondaryContainer,
                badgeColor = MaterialTheme.colorScheme.secondaryContainer,
                enabled = canChangeUser,
                onClick = onChangeUser
            )

            AccountActionRow(
                icon = Icons.Rounded.VideoLibrary,
                label = stringResource(R.string.library_manage_title),
                tint = MaterialTheme.colorScheme.onPrimaryContainer,
                badgeColor = MaterialTheme.colorScheme.primaryContainer,
                onClick = onManageLibraries
            )

            AccountActionRow(
                icon = Icons.AutoMirrored.Rounded.ExitToApp,
                label = stringResource(R.string.logout),
                tint = MaterialTheme.colorScheme.onErrorContainer,
                badgeColor = MaterialTheme.colorScheme.errorContainer,
                onClick = onLogout
            )
        }
    }
}

@Composable
internal fun AccountActionRow(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    tint: Color,
    badgeColor: Color = MaterialTheme.colorScheme.secondaryContainer,
    enabled: Boolean = true,
    onClick: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    Surface(
        onClick = onClick,
        enabled = enabled,
        interactionSource = interactionSource,
        shape = RoundedCornerShape(16.dp),
        color = MaterialTheme.colorScheme.surfaceContainer,
        modifier = Modifier
            .fillMaxWidth()
            .velaPressScale(interactionSource, pressedScale = 0.97f)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            VelaTonalIconBadge(
                icon = icon,
                containerColor = if (enabled) badgeColor else MaterialTheme.colorScheme.surfaceContainerHigh,
                contentColor = if (enabled) tint else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.4f),
                size = 38.dp,
                iconSize = 20.dp,
                cornerRadius = 12.dp
            )
            Text(
                text = label,
                style = MaterialTheme.typography.titleMedium,
                color = if (enabled) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.45f),
                modifier = Modifier.weight(1f)
            )
            if (!enabled) {
                Text(
                    text = stringResource(R.string.settings_unavailable),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f)
                )
            }
        }
    }
}

@Composable
private fun OfflineState(
    serverName: String?
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(MaterialTheme.colorScheme.background)
            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top))
            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal))
            .padding(top = 12.dp, bottom = 70.dp)
    ) {
        BrandHeader(serverName = serverName)

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .weight(1f),
            contentAlignment = Alignment.Center
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 24.dp),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text(
                    text = stringResource(R.string.dashboard_offline_empty_title),
                    color = MaterialTheme.colorScheme.onSurface,
                    style = MaterialTheme.typography.titleLarge,
                    fontWeight = FontWeight.Bold,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.fillMaxWidth()
                )
                Spacer(modifier = Modifier.height(10.dp))
                Text(
                    text = stringResource(R.string.dashboard_offline_empty_message),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.fillMaxWidth()
                )
            }
        }
    }
}

@Composable
private fun HomeMyMediaSection(
    libraries: List<BaseItemDto>,
    isLoading: Boolean,
    error: String?,
    mediaRepository: MediaRepository,
    disablePosterEnhancers: Boolean,
    onLibraryClick: (BaseItemDto) -> Unit = {}
) {
    val lazyRowState = rememberLazyListState()
    val flingBehavior = ScrollOptimization.rememberUltraSmoothFlingBehavior()
    val firstLibraryId = libraries.firstOrNull()?.id

    LaunchedEffect(firstLibraryId, libraries.size) {
        val hasScrolled = lazyRowState.firstVisibleItemIndex > 0 ||
            lazyRowState.firstVisibleItemScrollOffset > 0
        if (hasScrolled) {
            lazyRowState.scrollToItem(0)
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        VelaSectionHeader(
            title = stringResource(R.string.libraries)
        )

        when {
            isLoading -> Unit
            error != null && libraries.isEmpty() -> {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 6.dp)
                ) {
                    Text(
                        text = stringResource(R.string.dashboard_failed_load_my_media),
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        style = MaterialTheme.typography.bodySmall
                    )
                }
            }
            libraries.isNotEmpty() -> {
                LazyRow(
                    state = lazyRowState,
                    horizontalArrangement = Arrangement.spacedBy(ScrollOptimization.listItemSpacing),
                    contentPadding = ScrollOptimization.optimizedContentPadding,
                    flingBehavior = flingBehavior,
                    modifier = ScrollOptimization.getScrollContainerModifier()
                ) {
                    itemsIndexed(
                        items = libraries,
                        key = { index, library ->
                            "${library.id ?: library.name ?: "library_item"}_$index"
                        }
                    ) { _, library ->
                        val stableOnClick = remember(library.id, library.name) { { onLibraryClick(library) } }
                        LibraryItemCard(
                            item = library,
                            mediaRepository = mediaRepository,
                            disableImageEnhancers = disablePosterEnhancers,
                            useLandscapeLayout = true,
                            onClick = stableOnClick
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SeerrCatalogSection(
    title: String,
    items: List<SeerrCatalogItem>,
    modifier: Modifier = Modifier,
    onItemClick: (SeerrCatalogItem) -> Unit = {}
) {
    val context = LocalContext.current

    Column(
        modifier = modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        Text(
            text = title,
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp)
        )
        LazyRow(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            contentPadding = PaddingValues(start = 16.dp, top = 0.dp, end = 16.dp, bottom = 16.dp)
        ) {
            itemsIndexed(
                items = items,
                key = { index, item -> "${item.id ?: "genre_${item.name}"}_$index" }
            ) { _, item ->
                val chipInteraction = remember { MutableInteractionSource() }
                Surface(
                    onClick = { onItemClick(item) },
                    interactionSource = chipInteraction,
                    modifier = Modifier
                        .size(width = 128.dp, height = 64.dp)
                        .velaPressScale(chipInteraction, pressedScale = 0.94f),
                    shape = RoundedCornerShape(16.dp),
                    color = MaterialTheme.colorScheme.surfaceContainerHigh,
                    border = BorderStroke(
                        width = 1.dp,
                        color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.4f)
                    )
                ) {
                    Box(
                        contentAlignment = Alignment.Center,
                        modifier = Modifier
                            .fillMaxSize()
                            .padding(7.dp)
                            .padding(horizontal = 12.dp, vertical = 10.dp)
                    ) {
                        if (!item.logoUrl.isNullOrBlank()) {
                            JellyfinPosterImage(
                                imageUrl = item.logoUrl,
                                contentDescription = item.name,
                                modifier = Modifier.fillMaxSize(),
                                contentScale = ContentScale.Fit,
                                context = context
                            )
                        } else {
                            Text(
                                text = item.name,
                                color = MaterialTheme.colorScheme.onSurface,
                                style = MaterialTheme.typography.labelMedium,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                textAlign = TextAlign.Center
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun ContinueWatchingSection(
    titleRes: Int = R.string.dashboard_continue_watching,
    errorMessageRes: Int = R.string.dashboard_failed_continue_watching,
    items: List<BaseItemDto>,
    totalCount: Int = items.size,
    isLoading: Boolean,
    error: String?,
    useEpisodeImages: Boolean = true,
    showPlayButton: Boolean = false,
    onPlayClick: ((BaseItemDto) -> Unit)? = null,
    onViewAllClick: (() -> Unit)? = null,
    onItemClick: (BaseItemDto) -> Unit = {}
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        VelaSectionHeader(
            title = stringResource(titleRes),
            actionContentDescription = stringResource(R.string.dashboard_view_all),
            countBadge = totalCount.takeIf { it > 0 },
            onActionClick = if (items.isNotEmpty()) onViewAllClick else null
        )

        when {
            isLoading -> Unit

            items.isNotEmpty() -> {
                val lazyRowState = rememberLazyListState()
                val flingBehavior = ScrollOptimization.rememberUltraSmoothFlingBehavior()
                val firstItemId = items.firstOrNull()?.id
                var renderedCount by remember(items) {
                    mutableIntStateOf(items.size.coerceAtMost(4))
                }

                LaunchedEffect(items) {
                    renderedCount = items.size.coerceAtMost(4)
                }

                LaunchedEffect(firstItemId, items.size) {
                    val hasScrolled = lazyRowState.firstVisibleItemIndex > 0 ||
                        lazyRowState.firstVisibleItemScrollOffset > 0
                    if (hasScrolled) {
                        lazyRowState.scrollToItem(0)
                    }
                }

                LaunchedEffect(lazyRowState, items) {
                    snapshotFlow {
                        lazyRowState.firstVisibleItemIndex + lazyRowState.layoutInfo.visibleItemsInfo.size
                    }.collect { visibleEnd ->
                        if (visibleEnd >= renderedCount - 2 && renderedCount < items.size) {
                            renderedCount = (renderedCount + 4).coerceAtMost(items.size)
                        }
                    }
                }

                LazyRow(
                    state = lazyRowState,
                    horizontalArrangement = Arrangement.spacedBy(ScrollOptimization.listItemSpacing),
                    contentPadding = ScrollOptimization.optimizedContentPadding,
                    flingBehavior = flingBehavior,
                    modifier = ScrollOptimization.getScrollContainerModifier()
                ) {
                    items(
                        count = renderedCount.coerceAtMost(items.size),
                        key = { index -> "${items.getOrNull(index)?.id ?: "item"}_$index" }
                    ) { index ->
                        val item = items.getOrNull(index)
                        if (item != null) {
                            val stableOnClick = remember(item.id) { { onItemClick(item) } }
                            val stableOnPlay = remember(item.id, onPlayClick) {
                                onPlayClick?.let { handler -> { handler(item) } }
                            }

                            Box {
                                ContinueWatchingCard(
                                    item = item,
                                    mediaRepository = mediaRepository,
                                    useEpisodeImages = useEpisodeImages,
                                    showPlayButton = showPlayButton,
                                    onPlayClick = stableOnPlay,
                                    onClick = stableOnClick
                                )
                            }
                        }
                    }
                }
            }

            error != null -> {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(160.dp)
                        .background(MaterialTheme.colorScheme.background),
                    contentAlignment = Alignment.Center
                ) {
                    Column(
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                        Text(
                            text = "!",
                            style = MaterialTheme.typography.headlineSmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                        Spacer(modifier = Modifier.height(8.dp))
                        Text(
                            text = stringResource(errorMessageRes),
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            style = MaterialTheme.typography.bodyMedium
                        )
                        Spacer(modifier = Modifier.height(4.dp))
                        Text(
                            text = error,
                            color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.72f),
                            style = MaterialTheme.typography.bodySmall
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ContinueWatchingCard(
    item: BaseItemDto,
    mediaRepository: MediaRepository,
    useEpisodeImages: Boolean = true,
    showPlayButton: Boolean = false,
    onPlayClick: (() -> Unit)? = null,
    onClick: () -> Unit = {}
) {
    val stableItem = remember(item.id, item.userData) { StableBaseItem.from(item) }
    val unknownTitle = stringResource(R.string.search_result_unknown_title)
    val unknownEpisode = stringResource(R.string.search_result_unknown_episode)

    val itemName = remember(
        item.type,
        item.seriesName,
        item.seasonName,
        item.episodeTitle,
        stableItem.name
    ) {
        item.preferredDisplayTitle(
            unknownTitle = unknownTitle,
            unknownEpisode = unknownEpisode
        )
    }
    val metadataText = remember(
        item.type,
        item.productionYear,
        item.parentIndexNumber,
        item.indexNumber,
        item.episodeTitle,
        item.name,
        item.seriesName,
        item.seasonName
    ) {
        when (item.type) {
            "Movie" -> {
                item.productionYear?.toString().orEmpty()
            }
            "Episode" -> {
                item.episodeDisplaySubtitle()
            }
            "Series" -> {
                val year = item.productionYear ?: item.premiereDate?.take(4)?.toIntOrNull()
                year?.toString().orEmpty()
            }
            else -> ""
        }
    }
    val remainingMinutes = remember(item.runTimeTicks, item.userData?.playbackPositionTicks) {
        val runtimeTicks = item.runTimeTicks
        val playbackPositionTicks = item.userData?.playbackPositionTicks ?: 0L
        if (runtimeTicks != null && runtimeTicks > 0L && playbackPositionTicks > 0L && playbackPositionTicks < runtimeTicks) {
            val remainingTicks = (runtimeTicks - playbackPositionTicks).coerceAtLeast(0L)
            ((remainingTicks / 600_000_000L).toInt()).coerceAtLeast(1)
        } else {
            null
        }
    }
    val remainingText = when {
        remainingMinutes == null -> ""
        remainingMinutes >= 60 -> stringResource(
            R.string.dashboard_remaining_hours_minutes,
            remainingMinutes / 60,
            remainingMinutes % 60
        )
        else -> stringResource(R.string.dashboard_remaining_minutes, remainingMinutes)
    }

    val cardInteraction = remember { MutableInteractionSource() }
    Column(
        modifier = Modifier
            .width(204.dp)
            .height(184.dp)
            .velaPressScale(cardInteraction, pressedScale = 0.96f)
    ) {
        Card(
            modifier = Modifier
                .width(204.dp)
                .height(122.dp),
            shape = RoundedCornerShape(16.dp),
            border = BorderStroke(
                width = 1.dp,
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.32f)
            ),
            colors = CardDefaults.cardColors(
                containerColor = MaterialTheme.colorScheme.surfaceContainerLow
            ),
            elevation = CardDefaults.cardElevation(defaultElevation = 0.dp),
            interactionSource = cardInteraction,
            onClick = onClick
        ) {
            Box(
                modifier = Modifier.fillMaxSize()
            ) {
                val preferEpisodeThumb = useEpisodeImages && stableItem.type == "Episode"
                ImageLoader(
                    itemId = stableItem.id,
                    seriesId = stableItem.seriesId,
                    imageType = if (preferEpisodeThumb) "Primary" else "Thumb",
                    fallbackImageType = if (preferEpisodeThumb) "Thumb" else "Backdrop",
                    extraFallbackImageTypes = if (preferEpisodeThumb) listOf("Backdrop") else listOf("Primary"),
                    preferSeriesIdForThumbBackdrop = !preferEpisodeThumb,
                    allowRgb565 = false,
                    contentDescription = stableItem.name,
                    modifier = Modifier.fillMaxSize(),
                    contentScale = ContentScale.Crop,
                    cornerRadius = 16,
                    crossfadeMillis = 150,
                    mediaRepository = mediaRepository,
                    imageMetadata = item,
                    itemType = stableItem.type, // Pass item type for proper episode handling
                    imageTag = null
                )

                if (showPlayButton && onPlayClick != null) {
                    val playInteraction = remember { MutableInteractionSource() }
                    Surface(
                        onClick = onPlayClick,
                        interactionSource = playInteraction,
                        shape = CircleShape,
                        color = Color.Black.copy(alpha = 0.58f),
                        contentColor = Color.White,
                        border = BorderStroke(0.8.dp, Color.White.copy(alpha = 0.28f)),
                        modifier = Modifier
                            .align(Alignment.Center)
                            .size(40.dp)
                            .velaPressScale(playInteraction, pressedScale = 0.90f)
                    ) {
                        Box(contentAlignment = Alignment.Center) {
                            Icon(
                                imageVector = Icons.Rounded.PlayArrow,
                                contentDescription = stringResource(R.string.play),
                                modifier = Modifier.size(22.dp)
                            )
                        }
                    }
                }

                remainingText.takeIf { it.isNotBlank() }?.let { text ->
                    PosterTextBadge(
                        text = text,
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(
                                top = if (stableItem.isWatched) 4.5.dp else 8.dp,
                                end = if (stableItem.isWatched) 28.dp else 6.dp
                            )
                    )
                }

                if (stableItem.isWatched) {
                    WatchedIndicatorBadge(
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(6.dp)
                    )
                }

                stableItem.userData?.playedPercentage?.let { percentage ->
                    val progress = remember(percentage) {
                        (percentage.toFloat() / 100f).coerceIn(0f, 1f)
                    }
                    Box(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth()
                            .height(22.dp)
                            .background(
                                Brush.verticalGradient(
                                    colors = listOf(Color.Transparent, Color.Black.copy(alpha = 0.65f))
                                )
                            )
                    )
                    LinearProgressIndicator(
                        progress = { progress },
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 8.dp, vertical = 6.dp)
                            .height(4.dp)
                            .clip(CircleShape)
                            .align(Alignment.BottomCenter),
                        color = MaterialTheme.colorScheme.primary,
                        trackColor = Color.White.copy(alpha = 0.28f),
                        drawStopIndicator = {}
                    )
                }

            }
        }

        Column(
            modifier = Modifier
                .fillMaxWidth()
                .height(60.dp) // Fixed height for title area
                .padding(top = 8.dp, start = 4.dp, end = 4.dp),
            verticalArrangement = Arrangement.Top,
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(
                text = itemName,
                color = MaterialTheme.colorScheme.onSurface,
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(modifier = Modifier.height(2.dp))

            if (metadataText.isNotBlank()) {
                Text(
                    text = metadataText,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodySmall,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.fillMaxWidth()
                )
            }
        }
    }
}

@Stable
@Immutable
private data class HomeLibrarySectionUi(
    val libraryId: String,
    val libraryName: String,
    val collectionType: String?,
    val items: List<BaseItemDto>
)

private fun HomeLibrarySectionUi.toPersistedSection(): HomeLibrarySectionData {
    val library = BaseItemDto(
        id = libraryId,
        name = libraryName,
        collectionType = collectionType,
        type = "CollectionFolder"
    )
    return HomeLibrarySectionData(
        library = library,
        items = items
    )
}

private fun HomeLibrarySectionData.toUiSection(): HomeLibrarySectionUi {
    return HomeLibrarySectionUi(
        libraryId = library.id.orEmpty(),
        libraryName = library.name.orEmpty(),
        collectionType = library.collectionType,
        items = items
    )
}


@Composable
private fun BurstLibrarySection(
    section: HomeLibrarySectionUi,
    mediaRepository: MediaRepository,
    disablePosterEnhancers: Boolean,
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> }
) {
    val libraryRowState = rememberLazyListState()
    val libraryFlingBehavior = ScrollOptimization.rememberUltraSmoothFlingBehavior()
    val firstSectionItemId = section.items.firstOrNull()?.id
    val sectionTitle = section.libraryName.ifBlank { stringResource(R.string.my_media_library_fallback) }
    var lastFirstSectionItemId by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(firstSectionItemId, section.items.size) {
        val hasScrolled = libraryRowState.firstVisibleItemIndex > 0 ||
            libraryRowState.firstVisibleItemScrollOffset > 0
        if (firstSectionItemId != null && lastFirstSectionItemId != null && firstSectionItemId != lastFirstSectionItemId) {
            if (hasScrolled) {
                libraryRowState.scrollToItem(0)
            }
        }
        lastFirstSectionItemId = firstSectionItemId ?: lastFirstSectionItemId
    }

    Column {
        VelaSectionHeader(
            title = stringResource(R.string.dashboard_recently_added, sectionTitle),
            actionContentDescription = stringResource(R.string.dashboard_view_all),
            onActionClick = {
                val contentType = when (section.collectionType) {
                    "movies" -> "MOVIES"
                    "tvshows" -> "SERIES"
                    "music" -> "MUSIC"
                    "books" -> "BOOKS"
                    else -> "ALL"
                }
                onNavigateToViewAll(contentType, section.libraryId, sectionTitle)
            }
        )

        if (section.items.isEmpty()) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(90.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = stringResource(R.string.dashboard_no_items_found),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodySmall
                )
            }
            return
        }

        LazyRow(
            state = libraryRowState,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            contentPadding = PaddingValues(horizontal = 16.dp),
            flingBehavior = libraryFlingBehavior,
            modifier = Modifier.fillMaxWidth()
        ) {
            itemsIndexed(
                items = section.items,
                key = { index, item -> "${item.id ?: section.libraryId}_$index" }
            ) { index, item ->
                val stableOnClick = remember(item.id, item.name) { { onItemClick(item) } }

                LibraryItemCard(
                    item = item,
                    modifier = Modifier,
                    mediaRepository = mediaRepository,
                    disableImageEnhancers = disablePosterEnhancers,
                    onClick = stableOnClick
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class, androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
internal fun LibraryItemCard(
    item: BaseItemDto,
    modifier: Modifier = Modifier,
    mediaRepository: MediaRepository,
    disableImageEnhancers: Boolean = false,
    useLandscapeLayout: Boolean = false,
    watchedFeedStyle: Boolean = false,
    onClick: () -> Unit = {},
    onLongClick: (() -> Unit)? = null
) {
    val stableItem = remember(item.id, item.userData) { StableBaseItem.from(item) }
    val useWatchedEpisodeImage = watchedFeedStyle && item.type == "Episode"
    val useWatchedSeriesBadge = watchedFeedStyle && item.type == "Series"
    val unknownTitle = stringResource(R.string.search_result_unknown_title)
    val unknownEpisode = stringResource(R.string.search_result_unknown_episode)

    val displayName = if (useWatchedEpisodeImage) {
        item.episodeSeriesTitle(unknownTitle, unknownEpisode)
    } else {
        item.preferredDisplayTitle(
            unknownTitle = unknownTitle,
            unknownEpisode = unknownEpisode
        )
    }

    val landscapeLayout = useLandscapeLayout || useWatchedEpisodeImage
    val cardWidth = if (landscapeLayout) 200.dp else 112.dp
    val cardHeight = if (landscapeLayout) 182.dp else 214.dp
    val imageHeight = if (landscapeLayout) 120.dp else 166.dp
    val titleAreaHeight = if (landscapeLayout) 64.dp else 46.dp
    val titleTopPadding = if (landscapeLayout) 6.dp else 4.dp
    val titleFontSize = 13.sp
    val titleLineHeight = 15.sp
    val titleMaxLines = if (useWatchedEpisodeImage) 1 else if (landscapeLayout) 2 else 1
    val metadataFontSize = 12.sp
    val metadataLineHeight = 13.sp

    val posterInteraction = remember { MutableInteractionSource() }
    Column(
        modifier = modifier
            .width(cardWidth)
            .height(cardHeight)
            .velaPressScale(posterInteraction, pressedScale = 0.95f)
    ) {
        Card(
            modifier = Modifier
                .width(cardWidth)
                .height(imageHeight)
                .clip(RoundedCornerShape(16.dp))
                .combinedClickable(
                    interactionSource = posterInteraction,
                    indication = LocalIndication.current,
                    onClick = onClick,
                    onLongClick = onLongClick
                ),
            shape = RoundedCornerShape(16.dp),
            border = BorderStroke(
                width = 1.dp,
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.28f)
            ),
            colors = CardDefaults.cardColors(
                containerColor = MaterialTheme.colorScheme.surfaceContainerLow
            ),
            elevation = CardDefaults.cardElevation(defaultElevation = 0.dp)
        ) {
            Box(
                modifier = Modifier.fillMaxSize()
            ) {
                val imageType = if (landscapeLayout && !useWatchedEpisodeImage) "Thumb" else "Primary"
                val fallbackImageType = if (landscapeLayout) "Backdrop" else null

                ImageLoader(
                    itemId = stableItem.id,
                    seriesId = stableItem.seriesId,
                    imageType = imageType,
                    fallbackImageType = fallbackImageType,
                    extraFallbackImageTypes = if (useWatchedEpisodeImage) listOf("Thumb") else if (landscapeLayout) listOf("Primary") else emptyList(),
                    preferSeriesIdForThumbBackdrop = landscapeLayout && !useWatchedEpisodeImage,
                    preferSeriesIdForEpisodePrimary = !useWatchedEpisodeImage,
                    contentDescription = item.name,
                    modifier = Modifier.fillMaxSize(),
                    contentScale = ContentScale.Crop,
                    cornerRadius = 16,
                    crossfadeMillis = 150,
                    mediaRepository = mediaRepository,
                    imageMetadata = item,
                    itemType = stableItem.type, // Pass item type for proper episode handling
                    hasImageEnhancers = !disableImageEnhancers,
                    imageTag = null
                )

                val episodeCount = when {
                    item.type == "Series" && item.userData?.unplayedItemCount != null -> item.userData?.unplayedItemCount
                    useWatchedSeriesBadge -> null
                    item.type == "Series" && item.episodeCount != null && item.episodeCount!! > 0 -> item.episodeCount!!
                    item.type == "Series" && item.recursiveItemCount != null && item.recursiveItemCount!! > 0 -> item.recursiveItemCount!!
                    else -> null
                }

                val isFullyWatched = item.type == "Series" &&
                    item.userData?.unplayedItemCount == 0

                episodeCount?.takeIf { it > 0 }?.let { count ->
                    if (useWatchedSeriesBadge) {
                        PosterTextBadge(
                            text = stringResource(R.string.count_left, count),
                            modifier = Modifier
                                .align(Alignment.BottomEnd)
                                .padding(end = 8.dp, bottom = 8.dp)
                        )
                    } else {
                        PosterCountBadge(
                            count = count,
                            modifier = Modifier
                                .align(Alignment.TopEnd)
                                .padding(top = 8.dp, end = 4.dp)
                        )
                    }
                }

                val posterPrefs = LocalPosterDisplayPrefs.current
                if (!watchedFeedStyle && (isFullyWatched || (episodeCount == null && stableItem.isWatched))) {
                    WatchedIndicatorBadge(
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(4.dp)
                    )
                }

                val communityRating = item.communityRating
                if (!useWatchedSeriesBadge && posterPrefs.showRating && communityRating != null && communityRating > 0f) {
                    Surface(
                        shape = RoundedCornerShape(999.dp),
                        color = Color.Black.copy(alpha = 0.68f),
                        border = BorderStroke(0.5.dp, Color.White.copy(alpha = 0.2f)),
                        modifier = Modifier
                            .align(Alignment.BottomEnd)
                            .padding(6.dp)
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.5.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(2.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Star,
                                contentDescription = null,
                                tint = Color(0xFFFFD54F),
                                modifier = Modifier.size(10.dp)
                            )
                            Text(
                                text = String.format(java.util.Locale.US, "%.1f", communityRating),
                                fontSize = 10.sp,
                                lineHeight = 10.sp,
                                color = Color.White,
                                fontWeight = FontWeight.SemiBold
                            )
                        }
                    }
                }

            }
        }

        val titlePrefs = LocalPosterDisplayPrefs.current
        val titleAlignment = if (titlePrefs.titleAlignStart) TextAlign.Start else TextAlign.Center
        val columnAlignment = if (titlePrefs.titleAlignStart) Alignment.Start else Alignment.CenterHorizontally
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(titleAreaHeight)
                .padding(top = titleTopPadding, start = 4.dp, end = 4.dp),
            contentAlignment = if (titlePrefs.titleAlignStart) Alignment.TopStart else Alignment.TopCenter
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(2.dp),
                horizontalAlignment = columnAlignment
            ) {
                Text(
                    text = displayName,
                    color = MaterialTheme.colorScheme.onSurface,
                    fontSize = titleFontSize,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = titleMaxLines,
                    overflow = TextOverflow.Ellipsis,
                    lineHeight = titleLineHeight,
                    textAlign = titleAlignment,
                    modifier = Modifier.fillMaxWidth()
                )

                val metadataText = if (useWatchedEpisodeImage) item.episodeDisplaySubtitle() else buildMetadataText(item)
                if (metadataText.isNotEmpty()) {
                    Text(
                        text = metadataText,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        fontSize = metadataFontSize,
                        lineHeight = metadataLineHeight,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        textAlign = titleAlignment,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }
        }
    }
}

private fun buildMetadataText(item: BaseItemDto): String {
    val StartYear = item.productionYear ?: item.premiereDate
        ?.take(4)
        ?.toIntOrNull()
    return buildString {
        when (item.type) {
            "Series" -> {
                StartYear?.let { startYear ->
                    append(startYear.toString())
                    item.endDate?.let { endDate ->
                        val endYear = endDate.take(4).toIntOrNull()
                        if (endYear != null && endYear != startYear) {
                            append(" - $endYear")
                        }
                    } ?: run {
                    }
                }
            }
            "Movie" -> {
                StartYear?.let { year ->
                    append(year.toString())
                }
            }
            "Episode" -> {
                val seasonNumber = item.parentIndexNumber
                val episodeNumber = item.indexNumber
                if (seasonNumber != null && episodeNumber != null) {
                    append("S${seasonNumber}:E${episodeNumber}")
                    item.name?.let { episodeName ->
                        if (episodeName != item.seriesName) {
                            append(" - ${episodeName.take(20)}")
                            if (episodeName.length > 20) append("...")
                        }
                    }
                }
            }
            else -> {
                StartYear?.let { year ->
                    append(year.toString())
                }
            }
        }
    }
}

@Preview(showBackground = true, backgroundColor = 0xFF000000)
@Composable
fun DashboardPreview() {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(MaterialTheme.colorScheme.background)
    ) {
        Dashboard()
    }
}

private object Cache {
    private val cache = mutableMapOf<String, CacheEntry<Any>>()
    private const val MAX_CACHE_SIZE = 50
    private const val MEMORY_CLEANUP_INTERVAL = 300_000L // 5 minutes
    private var lastCleanup = 0L

    @Stable
    @Immutable
    private data class CacheEntry<T>(
        val data: T,
        val timestamp: Long,
        val accessCount: Int = 0,
        val lastAccessed: Long = System.currentTimeMillis()
    )

    @Suppress("UNCHECKED_CAST")
    fun <T> get(key: String): T? {
        cleanupIfNeeded()
        val entry = cache[key] as? CacheEntry<T>
        if (entry != null) {
            cache[key] = entry.copy(
                accessCount = entry.accessCount + 1,
                lastAccessed = System.currentTimeMillis()
            ) as CacheEntry<Any>
        }
        return entry?.data
    }

    fun <T> put(key: String, data: T) {
        cleanupIfNeeded()

        if (cache.size >= MAX_CACHE_SIZE) {
            val oldestKey = cache.entries
                .minByOrNull { it.value.lastAccessed }
                ?.key
            oldestKey?.let { cache.remove(it) }
        }

        cache[key] = CacheEntry(
            data = data as Any,
            timestamp = System.currentTimeMillis()
        )
    }

    fun isStale(key: String, staleTime: Long): Boolean {
        val entry = cache[key] ?: return true
        return System.currentTimeMillis() - entry.timestamp > staleTime
    }

    fun invalidate(key: String) {
        cache.remove(key)
    }

    fun invalidatePattern(pattern: String) {
        val keysToRemove = cache.keys.filter { it.contains(pattern) }
        keysToRemove.forEach { cache.remove(it) }
    }

    private fun cleanupIfNeeded() {
        val now = System.currentTimeMillis()
        if (now - lastCleanup > MEMORY_CLEANUP_INTERVAL) {
            val cutoff = now - 3_600_000L
            val keysToRemove = cache.entries
                .filter { it.value.lastAccessed < cutoff }
                .map { it.key }
            keysToRemove.forEach { cache.remove(it) }
            lastCleanup = now
        }
    }

    fun clear() {
        cache.clear()
    }

    fun getStats(): String {
        return "Cache size: ${cache.size}/$MAX_CACHE_SIZE"
    }
}

private object GenreCache {
    fun RefreshMovieGenres(): Boolean {
        return Cache.isStale("movie_genres", 600_000L)
    }

    fun RefreshTVGenres(): Boolean {
        return Cache.isStale("tv_genres", 600_000L)
    }

    fun RefreshGenreItems(genreId: String): Boolean {
        val cacheKey = "genre_items_$genreId"
        if (Cache.isStale(cacheKey, 300_000L)) {
            return true
        }
        val cachedItems = Cache.get<List<BaseItemDto>>(cacheKey) ?: return true
        if (cachedItems.isEmpty()) {
            return true
        }
        val hasYearMetadata = cachedItems.any { item ->
            item.productionYear != null ||
                !item.premiereDate.isNullOrBlank() ||
                !item.endDate.isNullOrBlank()
        }
        return !hasYearMetadata
    }

    fun updateMovieGenres(genres: List<BaseItemDto>) {
        Cache.put("movie_genres", genres)
    }

    fun updateTVGenres(genres: List<BaseItemDto>) {
        Cache.put("tv_genres", genres)
    }

    fun updateGenreItems(genreId: String, items: List<BaseItemDto>) {
        Cache.put("genre_items_$genreId", items)
    }

    fun getGenreItems(genreId: String): List<BaseItemDto> {
        return Cache.get("genre_items_$genreId") ?: emptyList()
    }

    val movieGenres: List<BaseItemDto>
        get() = Cache.get("movie_genres") ?: emptyList()

    val tvGenres: List<BaseItemDto>
        get() = Cache.get("tv_genres") ?: emptyList()
}

private object LibraryCache {
    fun RefreshLibraryViews(): Boolean {
        return Cache.isStale("library_views", 600_000L)
    }

    fun updateLibraryViews(views: List<BaseItemDto>) {
        Cache.put("library_views", views)
    }

    fun RefreshLibraryItems(libraryId: String): Boolean {
        return Cache.isStale("library_$libraryId", 300_000L)
    }

    fun updateLibraryItems(libraryId: String, items: List<BaseItemDto>) {
        Cache.put("library_$libraryId", items)
    }

    fun getLibraryItems(libraryId: String): List<BaseItemDto> {
        return Cache.get("library_$libraryId") ?: emptyList()
    }

    val libraryViews: List<BaseItemDto>
        get() = Cache.get("library_views") ?: emptyList()
}

@Composable
private fun MovieGenreSections(
    disablePosterEnhancers: Boolean,
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> }
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }

    var movieGenres by remember { mutableStateOf(GenreCache.movieGenres) }
    var isLoading by remember { mutableStateOf(GenreCache.RefreshMovieGenres()) }

    LaunchedEffect(Unit) {
        if (GenreCache.RefreshMovieGenres()) {
            isLoading = true
            try {
                withContext(Dispatchers.IO) {
                    val result = mediaRepository.getFilteredGenres(includeItemTypes = "Movie")

                    withContext(Dispatchers.Main) {
                        result.fold(
                            onSuccess = { genres ->
                                GenreCache.updateMovieGenres(genres)
                                movieGenres = genres
                                isLoading = false
                            },
                            onFailure = { error ->
                                isLoading = false
                            }
                        )
                    }
                }
            } catch (e: Exception) {
                isLoading = false
            }
        } else {
            movieGenres = GenreCache.movieGenres
            isLoading = false
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        if (isLoading) {
            GenreSectionSkeleton(sectionCount = 6)
        } else {
            movieGenres.forEachIndexed { index, genre ->
                ProgressiveMovieGenreSection(
                    genre = genre,
                    mediaRepository = mediaRepository,
                    disablePosterEnhancers = disablePosterEnhancers,
                    onItemClick = onItemClick,
                    onNavigateToViewAll = onNavigateToViewAll
                )
                Spacer(modifier = Modifier.height(16.dp))
            }
        }
    }
}

@Composable
private fun TVShowGenreSections(
    disablePosterEnhancers: Boolean,
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> }
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }

    var tvGenres by remember { mutableStateOf(GenreCache.tvGenres) }
    var isLoading by remember { mutableStateOf(GenreCache.RefreshTVGenres()) }

    LaunchedEffect(Unit) {
        if (GenreCache.RefreshTVGenres()) {
            isLoading = true
            try {
                val result = mediaRepository.getFilteredGenres(includeItemTypes = "Series")
                result.fold(
                    onSuccess = { genres ->
                        GenreCache.updateTVGenres(genres)
                        tvGenres = genres
                        isLoading = false
                    },
                    onFailure = { error ->
                        isLoading = false
                    }
                )
            } catch (e: Exception) {
                isLoading = false
            }
        } else {
            tvGenres = GenreCache.tvGenres
            isLoading = false
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        if (isLoading) {
            GenreSectionSkeleton(sectionCount = 6)
        } else {
            tvGenres.forEachIndexed { index, genre ->
                ProgressiveTVShowGenreSection(
                    genre = genre,
                    mediaRepository = mediaRepository,
                    disablePosterEnhancers = disablePosterEnhancers,
                    onItemClick = onItemClick,
                    onNavigateToViewAll = onNavigateToViewAll
                )
                Spacer(modifier = Modifier.height(16.dp))
            }
        }
    }
}

@Composable
private fun ProgressiveMovieGenreSection(
    genre: BaseItemDto,
    mediaRepository: MediaRepository,
    disablePosterEnhancers: Boolean,
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> }
) {
    val genreId = genre.id ?: return // Skip if no genre ID
    var genreMovies by remember(genreId) { mutableStateOf(GenreCache.getGenreItems(genreId)) }
    var isLoading by remember(genreId) { mutableStateOf(GenreCache.RefreshGenreItems(genreId)) }
    val genreTitle = genre.name ?: stringResource(R.string.movies)

    LaunchedEffect(genreId) {
        if (GenreCache.RefreshGenreItems(genreId)) {
            isLoading = true
            try {
                val result = withContext(Dispatchers.IO) {
                    mediaRepository.getItemsByGenre(
                        genreId = genreId,
                        includeItemTypes = "Movie",
                        limit = 20
                    )
                }

                result.fold(
                    onSuccess = { items ->
                        val validItems = items.filter {
                            it.id != null && !it.name.isNullOrBlank()
                        }
                        GenreCache.updateGenreItems(genreId, validItems)
                        genreMovies = validItems
                    },
                    onFailure = {
                        genreMovies = emptyList()
                    }
                )
                isLoading = false
            } catch (e: Exception) {
                isLoading = false
            }
        } else {
            genreMovies = GenreCache.getGenreItems(genreId)
            isLoading = false
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        VelaSectionHeader(
            title = genreTitle,
            actionContentDescription = stringResource(R.string.dashboard_view_all),
            onActionClick = {
                onNavigateToViewAll("MOVIES_GENRE", genre.id, genreTitle)
            }
        )

        when {
            isLoading -> {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(16.dp),
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                ) {
                    items(4) { index ->
                        PosterSkeleton()
                    }
                }
            }
            genreMovies.isNotEmpty() -> {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(16.dp),
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                ) {
                    items(
                        count = genreMovies.size,
                        key = { index -> "${genreMovies[index].id ?: "genre_movie"}_$index" }
                    ) { index ->
                        LibraryItemCard(
                            item = genreMovies[index],
                            mediaRepository = mediaRepository,
                            disableImageEnhancers = disablePosterEnhancers,
                            onClick = { onItemClick(genreMovies[index]) }
                        )
                    }
                }
            }
            else -> {
                if (!isLoading && genreMovies.isEmpty()) {
                    Text(
                        text = stringResource(R.string.dashboard_no_movies_found),
                        color = Color.Gray.copy(alpha = 0.5f),
                        fontSize = 12.sp,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
                    )
                }
            }
        }
    }
}

@Composable
private fun ProgressiveTVShowGenreSection(
    genre: BaseItemDto,
    mediaRepository: MediaRepository,
    disablePosterEnhancers: Boolean,
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> }
) {
    val genreId = genre.id ?: return // Skip if no genre ID
    var genreShows by remember(genreId) { mutableStateOf(GenreCache.getGenreItems("tv_$genreId")) }
    var isLoading by remember(genreId) { mutableStateOf(GenreCache.RefreshGenreItems("tv_$genreId")) }
    val genreTitle = genre.name ?: stringResource(R.string.tv_shows)

    LaunchedEffect(genreId) {
        val cacheKey = "tv_$genreId"
        if (GenreCache.RefreshGenreItems(cacheKey)) {
            isLoading = true
            try {
                val result = withContext(Dispatchers.IO) {
                    mediaRepository.getItemsByGenre(
                        genreId = genreId,
                        includeItemTypes = "Series",
                        limit = 20
                    )
                }

                result.fold(
                    onSuccess = { items ->
                        val validItems = items.filter {
                            it.id != null && !it.name.isNullOrBlank()
                        }
                        GenreCache.updateGenreItems(cacheKey, validItems)
                        genreShows = validItems
                    },
                    onFailure = {
                        genreShows = emptyList()
                    }
                )
                isLoading = false
            } catch (e: Exception) {
                isLoading = false
            }
        } else {
            genreShows = GenreCache.getGenreItems("tv_$genreId")
            isLoading = false
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        VelaSectionHeader(
            title = genreTitle,
            actionContentDescription = stringResource(R.string.dashboard_view_all),
            onActionClick = {
                onNavigateToViewAll("TVSHOWS_GENRE", genre.id, genreTitle)
            }
        )

        when {
            isLoading -> {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(16.dp),
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    items(4) {
                        PosterSkeleton()
                    }
                }
            }
            genreShows.isNotEmpty() -> {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(16.dp),
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    itemsIndexed(
                        items = genreShows,
                        key = { index, show -> "${show.id ?: "${show.name}_${show.type}"}_$index" }
                    ) { _, show ->
                        LibraryItemCard(
                            item = show,
                            mediaRepository = mediaRepository,
                            disableImageEnhancers = disablePosterEnhancers,
                            onClick = { onItemClick(show) }
                        )
                    }
                }
            }
            else -> {
                if (!isLoading && genreShows.isEmpty()) {
                    Text(
                        text = stringResource(R.string.dashboard_no_tv_shows_found),
                        color = Color.Gray.copy(alpha = 0.5f),
                        fontSize = 12.sp,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
                    )
                }
            }
        }
    }
}
