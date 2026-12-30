package com.vela.app.ui.screens.dashboard.home

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.gestures.snapping.SnapPosition
import androidx.compose.foundation.gestures.snapping.rememberSnapFlingBehavior
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Dns
import androidx.compose.material.icons.rounded.DownloadForOffline
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.LiveTv
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.ManageAccounts
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import com.vela.shared.ui.components.common.ShimmerEffect
import com.vela.shared.ui.components.common.velaPressScale
import com.vela.shared.ui.theme.velaMotion
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.luminance
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.collectAsState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.platform.LocalDensity
import coil3.compose.AsyncImage
import coil3.compose.AsyncImagePainter
import coil3.compose.rememberAsyncImagePainter
import coil3.imageLoader
import coil3.request.*
import com.vela.shared.R
import com.vela.app.ui.components.common.ScreenCastButton
import com.vela.app.ui.screens.auth.ProfileImageLoader
import com.vela.app.ui.screens.dashboard.settings.ServerLineSwitchButton
import com.vela.shared.util.image.imageTagFor
import com.vela.data.model.BaseItemDto
import com.vela.data.model.PersistedHomeSnapshot
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.AuthRepository.ActiveSessionSnapshot
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.shared.preferences.Preferences
import com.vela.app.playback.ActivePlayback
import com.vela.app.ui.components.common.InlineTrailerPlayer
import com.vela.app.ui.screens.detail.DetailPageCache
import androidx.compose.ui.platform.LocalConfiguration
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.abs


internal object CachedData {
    var featuredItems: List<BaseItemDto> = emptyList()
    var lastLoadTime: Long = 0
    private var _isCurrentlyLoading: Boolean = false

    val isCurrentlyLoading: Boolean get() = _isCurrentlyLoading

    fun shouldRefresh(): Boolean {
        return featuredItems.isEmpty() || System.currentTimeMillis() - lastLoadTime > 300_000
    }

    fun updateFeaturedItems(items: List<BaseItemDto>) {
        featuredItems = items
        lastLoadTime = System.currentTimeMillis()
        _isCurrentlyLoading = false
    }

    fun clearAllCache() {
        featuredItems = emptyList()
        lastLoadTime = 0
        _isCurrentlyLoading = false
        ImagePreloader.clearAll()
        DetailPageCache.clear()
    }

    fun markAsLoading(loading: Boolean) {
        _isCurrentlyLoading = loading
    }
}

private data class FeatureCardImages(
    val lowBackdropUrl: String?,
    val backdropUrl: String?,
    val logoUrl: String?,
    val versionKey: String? = null
)

@Composable
@Suppress("UNUSED_PARAMETER")
@OptIn(ExperimentalFoundationApi::class)
fun FeatureTab(
    modifier: Modifier = Modifier,
    featuredItems: List<BaseItemDto> = emptyList(),
    isLoading: Boolean = true,
    error: String? = null,
    selectedCategory: String = HomeCategory.HOME,
    carouselHeight: String = Preferences.FEATURE_CAROUSEL_HEIGHT_LARGE,
    carouselStyle: String = Preferences.FEATURE_CAROUSEL_STYLE_POSTER,
    verticalParallaxOffsetPx: Float = 0f,
    savedServers: List<AuthRepository.SavedServer> = emptyList(),
    activeServerId: String? = null,
    onSelectServer: (AuthRepository.SavedServer) -> Unit = {},
    onNavigateToDownloads: () -> Unit = {},
    onAddServer: () -> Unit = {},
    onItemClick: (BaseItemDto) -> Unit = {},
    onPlayMediaId: ((String) -> Unit)? = null,
    onLogout: () -> Unit = {},
    onProfileClick: () -> Unit = {},
    onCastButtonClick: () -> Unit = {},
    onCategorySelected: (String) -> Unit = {},
    refreshTrigger: Int = 0
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val preferences = remember { Preferences(context) }
    val userFallback = stringResource(R.string.settings_unknown_user)
    val sessionSnapshot by authRepository.observeActiveSession().collectAsState(
        initial = authRepository.getActiveSessionSnapshot()
    )
    val resolvedActiveServerId = activeServerId ?: sessionSnapshot.activeServerId
    val serverSessionKey = remember(resolvedActiveServerId, sessionSnapshot.serverUrl, sessionSnapshot.username) {
        "${resolvedActiveServerId.orEmpty()}|${sessionSnapshot.serverUrl?.trimEnd('/').orEmpty()}|${sessionSnapshot.username.orEmpty()}"
    }
    var persistedHomeSnapshot by remember(serverSessionKey) {
        mutableStateOf<PersistedHomeSnapshot?>(
            mediaRepository.getPersistedHomeSnapshot()?.takeIf { snapshot ->
                val expectedUrl = sessionSnapshot.serverUrl?.trimEnd('/')
                val snapshotUrl = snapshot.serverUrl?.trimEnd('/')
                (expectedUrl == null || snapshotUrl == expectedUrl) &&
                    (sessionSnapshot.username == null || snapshot.username == sessionSnapshot.username)
            }
        )
    }
    val currentUsername = sessionSnapshot.username ?: persistedHomeSnapshot?.username
    val currentServerUrl = sessionSnapshot.serverUrl ?: persistedHomeSnapshot?.serverUrl
    val activeSavedServer = remember(sessionSnapshot.savedServers, sessionSnapshot.activeServerId) {
        sessionSnapshot.savedServers.firstOrNull { savedServer ->
            savedServer.id == sessionSnapshot.activeServerId
        }
    }
    val switchLineScope = rememberCoroutineScope()
    var displayUsername by rememberSaveable(currentUsername, currentServerUrl) {
        mutableStateOf(currentUsername ?: persistedHomeSnapshot?.username ?: userFallback)
    }
    var userProfileImageUrl by rememberSaveable(currentUsername, currentServerUrl) {
        mutableStateOf<String?>(persistedHomeSnapshot?.profileImageUrl)
    }

    val configuration = LocalConfiguration.current
    val isWideScreen = configuration.screenWidthDp >= 600
    val isPosterStyle = !isWideScreen && carouselStyle == Preferences.FEATURE_CAROUSEL_STYLE_POSTER
    var resolvingPlayItemId by remember { mutableStateOf<String?>(null) }
    val featuredRowState = remember(
        serverSessionKey,
        selectedCategory,
        carouselHeight,
        carouselStyle,
        configuration.screenWidthDp,
        configuration.screenHeightDp
    ) { LazyListState() }
    val featuredFlingBehavior = rememberSnapFlingBehavior(
        lazyListState = featuredRowState,
        snapPosition = SnapPosition.Center
    )
    val imageCacheByItemId = remember(serverSessionKey, isPosterStyle) { mutableStateMapOf<String, FeatureCardImages>() }
    val preloadedItemIds = remember(serverSessionKey, isPosterStyle) { mutableStateListOf<String>() }
    var stableFeaturedItems by remember(serverSessionKey, selectedCategory, isPosterStyle) { mutableStateOf<List<BaseItemDto>>(emptyList()) }
    val metadataQualifiedFeaturedItems = remember(featuredItems, isPosterStyle) {
        derivedStateOf {
            if (isPosterStyle) {
                featuredItems.filter { !it.id.isNullOrBlank() && !it.name.isNullOrBlank() }
            } else {
                featuredItems.filter(::hasFeatureHeroAssets)
            }
        }
    }
    val visibleRealIndex by remember(featuredRowState) {
        derivedStateOf {
            val size = stableFeaturedItems.size
            if (size == 0) -1 else featuredRowState.firstVisibleItemIndex % size
        }
    }
    val resolvedFeaturedItems = remember(
        metadataQualifiedFeaturedItems.value,
        stableFeaturedItems,
        preloadedItemIds.size,
        visibleRealIndex
    ) {
        derivedStateOf {
            val targetItems = metadataQualifiedFeaturedItems.value
            if (targetItems.isEmpty()) return@derivedStateOf emptyList()
            if (stableFeaturedItems.isEmpty()) return@derivedStateOf targetItems

            val targetSize = targetItems.size
            buildList(targetSize) {
                for (i in 0 until targetSize) {
                    val target = targetItems[i]
                    val fallback = stableFeaturedItems.getOrNull(i)
                    if (fallback == null || (target.id.orEmpty() in preloadedItemIds && i != visibleRealIndex)) {
                        add(target)
                    } else {
                        add(fallback)
                    }
                }
            }
        }
    }

    LaunchedEffect(serverSessionKey, metadataQualifiedFeaturedItems.value, preloadedItemIds.size) {
        val targetItems = metadataQualifiedFeaturedItems.value
        if (targetItems.isEmpty()) {
            stableFeaturedItems = emptyList()
        } else if (targetItems.all { it.id.orEmpty() in preloadedItemIds }) {
            stableFeaturedItems = targetItems
        }
    }

    val featuredKeys = remember(resolvedFeaturedItems.value) {
        resolvedFeaturedItems.value.indices.map { it.toString() }
    }
    val isFeatureAssets = remember(
        isLoading,
        featuredItems,
        metadataQualifiedFeaturedItems.value,
        resolvedFeaturedItems.value
    ) {
        !isLoading &&
            featuredItems.isNotEmpty() &&
            metadataQualifiedFeaturedItems.value.isNotEmpty() &&
            resolvedFeaturedItems.value.isEmpty()
    }
    val infiniteStartIndex = remember(featuredKeys) {
        if (featuredKeys.isEmpty()) 0 else (Int.MAX_VALUE / 2) - ((Int.MAX_VALUE / 2) % featuredKeys.size)
    }
    var autoScroll by rememberSaveable(serverSessionKey, selectedCategory, carouselHeight) { mutableStateOf(false) }
    var isAutoScrolling by remember { mutableStateOf(false) }
    val autoplayTrailersEnabled by preferences.autoplayTrailersEnabled()
        .collectAsState(initial = preferences.isAutoplayTrailersEnabled())
    val playbackActive by ActivePlayback.isActive.collectAsState()
    val isAutoplayAllowed = autoplayTrailersEnabled &&
            !playbackActive &&
            (carouselHeight == Preferences.FEATURE_CAROUSEL_HEIGHT_MEDIUM ||
             carouselHeight == Preferences.FEATURE_CAROUSEL_HEIGHT_SMALL)
    var currentPlayingTrailerUrl by remember { mutableStateOf<String?>(null) }
    var isTrailerPlaying by remember { mutableStateOf(false) }
    var trailerPlaybackCompleted by remember { mutableStateOf(false) }
    var hasSeededCarousel by remember(
        serverSessionKey,
        selectedCategory,
        carouselHeight,
        carouselStyle,
        configuration.screenWidthDp,
        configuration.screenHeightDp
    ) { mutableStateOf(false) }
    val heroSizing = remember(configuration.screenHeightDp, configuration.screenWidthDp, carouselHeight, carouselStyle) {
        featureHeroSizing(
            heightMode = carouselHeight,
            screenHeight = configuration.screenHeightDp.dp,
            artworkStyle = carouselStyle,
            screenWidth = configuration.screenWidthDp.dp
        )
    }
    val screenWidth = configuration.screenWidthDp.dp
    val heroHeight = heroSizing.height
    val heroViewportHeight = heroHeight + heroSizing.carouselTopPadding
    val heroCardWidth = remember(screenWidth, heroSizing) {
        heroSizing.compactCardWidth(screenWidth)
    }
    val stageHorizontalPadding = heroSizing.carouselHorizontalPadding
    val centeredCardIndex by remember(featuredRowState) {
        derivedStateOf {
            val layoutInfo = featuredRowState.layoutInfo
            if (layoutInfo.visibleItemsInfo.isEmpty()) return@derivedStateOf featuredRowState.firstVisibleItemIndex
            val viewportCenter = layoutInfo.viewportStartOffset + layoutInfo.viewportSize.width / 2
            layoutInfo.visibleItemsInfo.minByOrNull { item ->
                val itemCenter = item.offset + item.size / 2
                abs(itemCenter - viewportCenter)
            }?.index ?: featuredRowState.firstVisibleItemIndex
        }
    }
    val density = LocalDensity.current
    val initialCarouselIndex = remember(heroSizing, infiniteStartIndex) {
        heroSizing.initialCarouselIndex(infiniteStartIndex)
    }
    val initialCarouselScrollOffsetPx = remember(
        screenWidth,
        heroCardWidth,
        density,
        heroSizing
    ) {
        heroSizing.initialCarouselScrollOffsetPx(
            screenWidth = screenWidth,
            cardWidth = heroCardWidth,
            density = density
        )
    }

    LaunchedEffect(currentServerUrl, currentUsername) {
        persistedHomeSnapshot = mediaRepository.loadPersistedHomeSnapshot()
    }

    LaunchedEffect(currentUsername, currentServerUrl, refreshTrigger) {
        val activeUsername = currentUsername ?: persistedHomeSnapshot?.username
        displayUsername = activeUsername?.takeIf { it.isNotBlank() } ?: "User"

        val persistedProfileUrl = persistedHomeSnapshot?.profileImageUrl
        if (!persistedProfileUrl.isNullOrBlank()) {
            userProfileImageUrl = persistedProfileUrl
        }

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
        userProfileImageUrl = profileUrl
        authRepository.updateActiveServerProfileImage(
            profileImageUrl = profileUrl ?: persistedProfileUrl
        )
    }

    LaunchedEffect(featuredItems, isLoading) {
        CachedData.markAsLoading(isLoading)
        if (featuredItems.isNotEmpty()) {
            CachedData.updateFeaturedItems(featuredItems)
        }
    }

    LaunchedEffect(featuredKeys, isLoading, selectedCategory, initialCarouselIndex, initialCarouselScrollOffsetPx) {
        if (isLoading || resolvedFeaturedItems.value.size <= 1 || hasSeededCarousel) return@LaunchedEffect
        runCatching {
            featuredRowState.scrollToItem(
                index = initialCarouselIndex,
                scrollOffset = initialCarouselScrollOffsetPx
            )
        }
        hasSeededCarousel = true
    }

    LaunchedEffect(serverSessionKey, metadataQualifiedFeaturedItems.value, isPosterStyle) {
        if (metadataQualifiedFeaturedItems.value.isEmpty()) return@LaunchedEffect

        val imageLoader = context.imageLoader
        val artImageType = if (isPosterStyle) "Primary" else "Backdrop"
        val lowWidth = if (isPosterStyle) 300 else 640
        val lowHeight = if (isPosterStyle) 450 else 360
        val highWidth = if (isPosterStyle) 800 else 1600
        val highHeight = if (isPosterStyle) 1200 else 900

        coroutineScope {
            metadataQualifiedFeaturedItems.value.forEach { item ->
                val itemId = item.id ?: return@forEach
                val artTag = item.imageTagFor(imageType = artImageType, targetItemId = itemId)
                val logoTag = item.imageTagFor(imageType = "Logo", targetItemId = itemId)
                val versionKey = listOfNotNull(
                    serverSessionKey,
                    artImageType,
                    artTag,
                    logoTag
                ).distinct().joinToString("|")
                val cachedImages = imageCacheByItemId[itemId]
                if (cachedImages != null && cachedImages.versionKey == versionKey) return@forEach

                launch(Dispatchers.IO) {
                    val lowArtUrl = mediaRepository.getImageUrlString(
                        itemId = itemId,
                        imageType = artImageType,
                        width = lowWidth,
                        height = lowHeight,
                        quality = 75,
                        imageTag = artTag
                    )
                    val highArtUrl = mediaRepository.getImageUrlString(
                        itemId = itemId,
                        imageType = artImageType,
                        width = highWidth,
                        height = highHeight,
                        quality = 90,
                        imageTag = artTag
                    )
                    val logoUrl = if (logoTag != null || !isPosterStyle) {
                        mediaRepository.getImageUrlString(
                            itemId = itemId,
                            imageType = "Logo",
                            width = 600,
                            height = 240,
                            quality = 90,
                            imageTag = logoTag
                        )
                    } else {
                        null
                    }

                    withContext(Dispatchers.Main) {
                        imageCacheByItemId[itemId] = FeatureCardImages(
                            lowBackdropUrl = lowArtUrl,
                            backdropUrl = highArtUrl,
                            logoUrl = logoUrl,
                            versionKey = versionKey
                        )
                    }

                    if (!lowArtUrl.isNullOrBlank()) {
                        runCatching {
                            imageLoader.execute(
                                ImageRequest.Builder(context)
                                    .data(lowArtUrl)
                                    .memoryCachePolicy(CachePolicy.ENABLED)
                                    .diskCachePolicy(CachePolicy.ENABLED)
                                    .networkCachePolicy(CachePolicy.ENABLED)
                                    .crossfade(false)
                                    .allowHardware(true)
                                    .allowRgb565(true)
                                    .build()
                            )
                        }
                    }

                    if (!logoUrl.isNullOrBlank()) {
                        runCatching {
                            imageLoader.execute(
                                ImageRequest.Builder(context)
                                    .data(logoUrl)
                                    .memoryCachePolicy(CachePolicy.ENABLED)
                                    .diskCachePolicy(CachePolicy.ENABLED)
                                    .networkCachePolicy(CachePolicy.ENABLED)
                                    .crossfade(false)
                                    .allowHardware(true)
                                    .allowRgb565(true)
                                    .build()
                            )
                        }
                    }

                    withContext(Dispatchers.Main) {
                        if (itemId !in preloadedItemIds) {
                            preloadedItemIds.add(itemId)
                        }
                    }
                }
            }
        }
    }

    LaunchedEffect(featuredKeys) {
        if (featuredKeys.isEmpty()) {
            autoScroll = false
            hasSeededCarousel = false
        }
    }

    LaunchedEffect(featuredKeys, isLoading, resolvedFeaturedItems.value.size) {
        if (autoScroll || isLoading) return@LaunchedEffect
        if (resolvedFeaturedItems.value.isNotEmpty()) {
            autoScroll = true
        }
    }

    LaunchedEffect(featuredRowState.isScrollInProgress) {
        if (featuredRowState.isScrollInProgress && !isAutoScrolling) {
            autoScroll = false
            currentPlayingTrailerUrl = null
            isTrailerPlaying = false
            trailerPlaybackCompleted = false
        } else if (!featuredRowState.isScrollInProgress && !isAutoScrolling && !autoScroll) {
            delay(3000L)
            if (!featuredRowState.isScrollInProgress) {
                autoScroll = true
            }
        }
    }

    LaunchedEffect(playbackActive) {
        if (playbackActive) {
            currentPlayingTrailerUrl = null
            isTrailerPlaying = false
            trailerPlaybackCompleted = true
        }
    }

    LaunchedEffect(
        featuredKeys,
        isLoading,
        autoScroll,
        initialCarouselScrollOffsetPx,
        autoplayTrailersEnabled,
        playbackActive
    ) {
        if (isLoading || resolvedFeaturedItems.value.size <= 1 || !autoScroll) return@LaunchedEffect

        try {
            while (autoScroll) {
                val currentIndex = centeredCardIndex
                val itemIndex = currentIndex % resolvedFeaturedItems.value.size
                val currentItem = resolvedFeaturedItems.value.getOrNull(itemIndex)

                val shouldPlayTrailer = isAutoplayAllowed && currentItem != null
                val trailerUrl = currentItem?.remoteTrailers?.firstOrNull()?.url

                if (shouldPlayTrailer && !trailerUrl.isNullOrBlank()) {
                    currentPlayingTrailerUrl = trailerUrl
                    isTrailerPlaying = true
                    trailerPlaybackCompleted = false

                    val startTime = System.currentTimeMillis()
                    while (!trailerPlaybackCompleted &&
                           System.currentTimeMillis() - startTime < 60_000L &&
                           autoScroll) {
                        delay(1000L)
                    }

                    currentPlayingTrailerUrl = null
                    isTrailerPlaying = false
                    trailerPlaybackCompleted = false
                } else {
                    delay(10_000L)
                }

                if (!autoScroll) break

                val nextIndex = currentIndex + 1
                isAutoScrolling = true
                runCatching {
                    featuredRowState.animateScrollToItem(
                        index = nextIndex,
                        scrollOffset = initialCarouselScrollOffsetPx
                    )
                }
                isAutoScrolling = false
            }
        } finally {
            isAutoScrolling = false
        }
    }

    val topBarContent: @Composable (Boolean) -> Unit = { overArtwork ->
        HomeTopBar(
            selectedCategory = selectedCategory,
            onCategorySelected = onCategorySelected,
            lines = activeSavedServer?.resolvedLines().orEmpty(),
            activeLineId = activeSavedServer?.activeLine()?.id,
            onSwitchLine = { lineId ->
                val serverId = activeSavedServer?.id
                if (!serverId.isNullOrBlank()) {
                    switchLineScope.launch {
                        authRepository.switchServerLine(serverId, lineId, force = true).onSuccess {
                            mediaRepository.clearPersistedHomeSnapshot()
                            CachedData.clearAllCache()
                        }
                    }
                }
            },
            onCastButtonClick = onCastButtonClick,
            userProfileImageUrl = userProfileImageUrl,
            serverTypeRaw = sessionSnapshot.serverType,
            savedServers = savedServers.ifEmpty { sessionSnapshot.savedServers },
            activeServerId = activeServerId ?: sessionSnapshot.activeServerId,
            onSelectServer = onSelectServer,
            onNavigateToDownloads = onNavigateToDownloads,
            onAddServer = onAddServer,
            onOpenAccountOverview = onProfileClick,
            overArtwork = overArtwork
        )
    }

    val onPlayFeatured: (BaseItemDto) -> Unit = { item ->
        val itemId = item.id
        if (onPlayMediaId == null || itemId.isNullOrBlank()) {
            onItemClick(item)
        } else if (!item.type.equals("Series", ignoreCase = true)) {
            onPlayMediaId(itemId)
        } else if (resolvingPlayItemId == null) {
            resolvingPlayItemId = itemId
            switchLineScope.launch {
                try {
                    val targetId = withContext(Dispatchers.IO) {
                        mediaRepository.getNextUpItems(seriesId = itemId, limit = 1)
                            .getOrNull()
                            ?.firstOrNull()
                            ?.id
                            ?: mediaRepository.getEpisodes(seriesId = itemId, limit = 1)
                                .getOrNull()
                                ?.firstOrNull()
                                ?.id
                    }
                    if (!targetId.isNullOrBlank()) {
                        onPlayMediaId(targetId)
                    } else {
                        onItemClick(item)
                    }
                } finally {
                    resolvingPlayItemId = null
                }
            }
        }
    }

    Column(
        modifier = modifier
            .fillMaxWidth()
            .background(MaterialTheme.colorScheme.background)
    ) {
        // 统一由顶部栏承托分类 / 线路 / 投屏 / 头像，下方呈现对齐页边距的大圆角 Vela 影院展台。
        topBarContent(false)

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(heroViewportHeight)
        ) {
            when {
                resolvedFeaturedItems.value.isNotEmpty() -> {
                    LazyRow(
                        state = featuredRowState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(
                            start = stageHorizontalPadding,
                            top = heroSizing.carouselTopPadding,
                            end = stageHorizontalPadding
                        ),
                        horizontalArrangement = Arrangement.spacedBy(heroSizing.carouselItemSpacing),
                        flingBehavior = featuredFlingBehavior
                    ) {
                        items(
                            count = Int.MAX_VALUE,
                            key = { index -> index }
                        ) { index ->
                            val item = resolvedFeaturedItems.value[index % resolvedFeaturedItems.value.size]
                            val cachedImages = item.id?.let { imageCacheByItemId[it] }
                            FeatureHeroCard(
                                item = item,
                                itemIndex = index,
                                listState = featuredRowState,
                                verticalParallaxOffsetPx = verticalParallaxOffsetPx,
                                images = cachedImages,
                                onClick = { onItemClick(item) },
                                onPlayClick = { onPlayFeatured(item) },
                                isResolvingPlay = resolvingPlayItemId != null && resolvingPlayItemId == item.id,
                                isWideScreen = isWideScreen,
                                heroSizing = heroSizing,
                                modifier = heroCardWidth?.let { Modifier.width(it) }
                                    ?: Modifier.fillParentMaxWidth(heroSizing.cardWidthFraction),
                                isAutoplayTrailersEnabled = isAutoplayAllowed,
                                isCenteredCard = index == centeredCardIndex,
                                onTrailerCompleted = {
                                    trailerPlaybackCompleted = true
                                },
                                currentPlayingTrailerUrl = if (index == centeredCardIndex) currentPlayingTrailerUrl else null
                            )
                        }
                    }
                }

                isLoading || isFeatureAssets -> FeatureHeroSkeleton(
                    heroHeight = heroHeight,
                    isPortraitPoster = heroSizing.isPortraitPoster,
                    cardWidth = heroCardWidth,
                    cornerRadius = heroSizing.cardCornerRadius,
                    modifier = Modifier.padding(top = heroSizing.carouselTopPadding)
                )

                !error.isNullOrBlank() -> FeatureHeroError(
                    error = error,
                    heroHeight = heroHeight,
                    modifier = Modifier.padding(top = heroSizing.carouselTopPadding)
                )

                else -> FeatureHeroError(
                    error = stringResource(R.string.dashboard_no_items_found),
                    heroHeight = heroHeight,
                    modifier = Modifier.padding(top = heroSizing.carouselTopPadding)
                )
            }
        }

        if (resolvedFeaturedItems.value.size > 1) {
            val activeDot = centeredCardIndex % resolvedFeaturedItems.value.size
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 10.dp, bottom = 4.dp),
                contentAlignment = Alignment.Center
            ) {
                HeroPageIndicator(
                    count = resolvedFeaturedItems.value.size,
                    activeIndex = activeDot,
                    onArtwork = false
                )
            }
        } else {
            Spacer(modifier = Modifier.height(6.dp))
        }
    }
}

@Composable
internal fun HomeTopBar(
    selectedCategory: String,
    onCategorySelected: (String) -> Unit,
    lines: List<AuthRepository.ServerLine>,
    activeLineId: String?,
    onSwitchLine: (String) -> Unit,
    onCastButtonClick: () -> Unit,
    userProfileImageUrl: String?,
    serverTypeRaw: String?,
    savedServers: List<AuthRepository.SavedServer>,
    activeServerId: String?,
    onSelectServer: (AuthRepository.SavedServer) -> Unit,
    onNavigateToDownloads: () -> Unit,
    onAddServer: () -> Unit,
    onOpenAccountOverview: () -> Unit,
    overArtwork: Boolean = false,
    showCategoryPicker: Boolean = true,
    serverTitleFallback: String? = null,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .windowInsetsPadding(WindowInsets.statusBars)
            .padding(horizontal = 16.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (showCategoryPicker) {
            CategoryChipMenu(
                selectedCategory = selectedCategory,
                onCategorySelected = onCategorySelected,
                overArtwork = overArtwork
            )
        } else {
            Text(
                text = serverTitleFallback.orEmpty(),
                style = MaterialTheme.typography.titleLarge,
                fontWeight = FontWeight.Bold,
                color = MaterialTheme.colorScheme.onSurface,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }

        val isLightTheme = MaterialTheme.colorScheme.background.luminance() > 0.5f
        val actionContainerColor = if (overArtwork) {
            Color(0xFF15171D).copy(alpha = 0.72f)
        } else {
            MaterialTheme.colorScheme.surfaceContainerLowest
        }
        val actionContentColor = if (overArtwork) Color.White else MaterialTheme.colorScheme.onSurface
        val actionBorderColor = if (overArtwork) {
            Color.White.copy(alpha = 0.18f)
        } else {
            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
        }
        val actionElevation = if (overArtwork) 0.dp else 2.dp
        val castConnectedTint = if (!overArtwork && isLightTheme) {
            Color(0xFF0B875B)
        } else {
            Color(0xFF62FFB6)
        }

        Row(
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            ServerLineSwitchButton(
                lines = lines,
                activeLineId = activeLineId,
                onSwitchLine = onSwitchLine,
                tint = actionContentColor,
                containerColor = actionContainerColor,
                borderColor = actionBorderColor,
                tonalElevation = actionElevation,
                shadowElevation = actionElevation,
                buttonSize = 40.dp,
                iconSize = 20.dp
            )
            Surface(
                shape = CircleShape,
                color = actionContainerColor,
                contentColor = actionContentColor,
                tonalElevation = actionElevation,
                shadowElevation = actionElevation,
                border = BorderStroke(1.dp, actionBorderColor),
                modifier = Modifier.size(40.dp)
            ) {
                ScreenCastButton(
                    onConnectedClick = onCastButtonClick,
                    size = 40.dp,
                    iconSize = 20.dp,
                    disconnectedTint = actionContentColor,
                    connectedTint = castConnectedTint
                )
            }
            ServerQuickMenuButton(
                imageUrl = userProfileImageUrl,
                serverTypeRaw = serverTypeRaw,
                savedServers = savedServers,
                activeServerId = activeServerId,
                onSelectServer = onSelectServer,
                onNavigateToDownloads = onNavigateToDownloads,
                onAddServer = onAddServer,
                onOpenAccountOverview = onOpenAccountOverview,
                overArtwork = overArtwork
            )
        }
    }
}

@Composable
internal fun ServerQuickMenuButton(
    imageUrl: String?,
    serverTypeRaw: String?,
    savedServers: List<AuthRepository.SavedServer>,
    activeServerId: String?,
    onSelectServer: (AuthRepository.SavedServer) -> Unit,
    onNavigateToDownloads: () -> Unit,
    onAddServer: () -> Unit,
    onOpenAccountOverview: () -> Unit,
    overArtwork: Boolean = false,
    showServerLabel: Boolean = true,
    modifier: Modifier = Modifier
) {
    var expanded by remember { mutableStateOf(false) }
    val motion = MaterialTheme.velaMotion
    val interactionSource = remember { MutableInteractionSource() }
    val arrowRotation by animateFloatAsState(
        targetValue = if (expanded) 180f else 0f,
        animationSpec = motion.fastSpatialSpec(),
        label = "server_switcher_arrow"
    )
    val activeServerName = remember(savedServers, activeServerId) {
        savedServers.firstOrNull { it.id == activeServerId }?.displayName()
    }
    val containerColor = if (overArtwork) {
        Color(0xFF15171D).copy(alpha = 0.72f)
    } else {
        MaterialTheme.colorScheme.surfaceContainerLowest
    }
    val contentColor = if (overArtwork) Color.White else MaterialTheme.colorScheme.onSurface
    val borderColor = if (overArtwork) {
        Color.White.copy(alpha = 0.18f)
    } else {
        MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
    }

    Box(modifier = modifier) {
        if (showServerLabel && !activeServerName.isNullOrBlank()) {
            Surface(
                onClick = { expanded = true },
                interactionSource = interactionSource,
                shape = CircleShape,
                color = containerColor,
                contentColor = contentColor,
                tonalElevation = if (overArtwork) 0.dp else 2.dp,
                shadowElevation = if (overArtwork) 0.dp else 2.dp,
                border = BorderStroke(1.dp, borderColor),
                modifier = Modifier
                    .height(40.dp)
                    .velaPressScale(interactionSource, pressedScale = 0.94f)
            ) {
                Row(
                    modifier = Modifier.padding(start = 5.dp, end = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    UserProfileAvatar(
                        imageUrl = imageUrl,
                        serverTypeRaw = serverTypeRaw,
                        onClick = { expanded = true },
                        modifier = Modifier.size(30.dp)
                    )
                    Text(
                        text = activeServerName,
                        style = MaterialTheme.typography.labelLarge,
                        fontWeight = FontWeight.SemiBold,
                        color = contentColor,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.widthIn(max = 86.dp)
                    )
                    Icon(
                        imageVector = Icons.Rounded.KeyboardArrowDown,
                        contentDescription = stringResource(R.string.home_menu_switch_server),
                        tint = contentColor.copy(alpha = 0.78f),
                        modifier = Modifier
                            .size(16.dp)
                            .graphicsLayer(rotationZ = arrowRotation)
                    )
                }
            }
        } else {
            UserProfileAvatar(
                imageUrl = imageUrl,
                serverTypeRaw = serverTypeRaw,
                onClick = { expanded = true },
                modifier = Modifier.size(38.dp)
            )
        }

        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            shape = RoundedCornerShape(22.dp),
            containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
        ) {
            if (savedServers.isNotEmpty()) {
                Text(
                    text = stringResource(R.string.home_menu_switch_server),
                    style = MaterialTheme.typography.labelMedium,
                    fontWeight = FontWeight.SemiBold,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp)
                )
            }
            savedServers.forEach { server ->
                val isCurrent = server.id == activeServerId
                DropdownMenuItem(
                    text = {
                        Text(
                            text = server.displayName(),
                            style = MaterialTheme.typography.bodyLarge,
                            fontWeight = if (isCurrent) FontWeight.SemiBold else FontWeight.Normal,
                            color = if (isCurrent) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    },
                    leadingIcon = {
                        Icon(
                            imageVector = if (server.isPrivate) Icons.Rounded.Lock else Icons.Rounded.Dns,
                            contentDescription = null,
                            tint = if (isCurrent) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    },
                    trailingIcon = if (isCurrent) {
                        {
                            Icon(
                                imageVector = Icons.Rounded.Check,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary
                            )
                        }
                    } else {
                        null
                    },
                    onClick = {
                        expanded = false
                        if (!isCurrent) onSelectServer(server)
                    }
                )
            }

            if (savedServers.isNotEmpty()) {
                HorizontalDivider(
                    modifier = Modifier.padding(vertical = 4.dp),
                    color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
                )
            }

            DropdownMenuItem(
                text = {
                    Text(
                        text = stringResource(R.string.home_menu_downloads),
                        style = MaterialTheme.typography.bodyLarge
                    )
                },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.DownloadForOffline,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary
                    )
                },
                onClick = {
                    expanded = false
                    onNavigateToDownloads()
                }
            )

            DropdownMenuItem(
                text = {
                    Text(
                        text = stringResource(R.string.home_menu_add_server),
                        style = MaterialTheme.typography.bodyLarge
                    )
                },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.Add,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary
                    )
                },
                onClick = {
                    expanded = false
                    onAddServer()
                }
            )

            HorizontalDivider(
                modifier = Modifier.padding(vertical = 4.dp),
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f)
            )

            DropdownMenuItem(
                text = {
                    Text(
                        text = stringResource(R.string.home_menu_account),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.ManageAccounts,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                },
                onClick = {
                    expanded = false
                    onOpenAccountOverview()
                }
            )
        }
    }
}

@Composable
private fun HeroPageIndicator(
    count: Int,
    activeIndex: Int,
    onArtwork: Boolean = false,
    modifier: Modifier = Modifier
) {
    val motion = MaterialTheme.velaMotion
    val visibleCount = count.coerceAtMost(10)
    val mappedActive = if (count > visibleCount) {
        ((activeIndex.toFloat() / (count - 1).coerceAtLeast(1)) * (visibleCount - 1)).toInt()
    } else {
        activeIndex
    }
    val activeColor = if (onArtwork) Color.White else MaterialTheme.colorScheme.primary
    val inactiveColor = if (onArtwork) {
        Color.White.copy(alpha = 0.40f)
    } else {
        MaterialTheme.colorScheme.onSurface.copy(alpha = 0.22f)
    }
    Row(
        modifier = modifier,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        repeat(visibleCount) { index ->
            val selected = index == mappedActive
            val width by animateDpAsState(
                targetValue = if (selected) 20.dp else 6.dp,
                animationSpec = motion.fastSpatialSpec(),
                label = "heroIndicatorWidth"
            )
            val color by animateColorAsState(
                targetValue = if (selected) activeColor else inactiveColor,
                animationSpec = motion.fastEffectsSpec(),
                label = "heroIndicatorColor"
            )
            Box(
                modifier = Modifier
                    .width(width)
                    .height(6.dp)
                    .clip(CircleShape)
                    .background(color)
            )
        }
    }
}

private fun hasFeatureHeroAssets(item: BaseItemDto): Boolean {
    val hasLogo = item.parentLogoImageTag?.isNotBlank() == true ||
        item.imageTags
            ?.any { (type, tag) -> type.equals("Logo", ignoreCase = true) && tag.isNotBlank() } == true

    val hasBackdrop = item.backdropImageTags?.any { it.isNotBlank() } == true ||
        item.parentBackdropImageTags?.any { it.isNotBlank() } == true ||
        item.imageTags
            ?.any { (type, tag) -> type.equals("Backdrop", ignoreCase = true) && tag.isNotBlank() } == true

    return hasLogo && hasBackdrop
}

@Composable
private fun CategoryChipMenu(
    selectedCategory: String,
    onCategorySelected: (String) -> Unit,
    overArtwork: Boolean = false,
    modifier: Modifier = Modifier
) {
    var expanded by remember { mutableStateOf(false) }
    val motion = MaterialTheme.velaMotion
    val interactionSource = remember { MutableInteractionSource() }
    val arrowRotation by animateFloatAsState(
        targetValue = if (expanded) 180f else 0f,
        animationSpec = motion.fastSpatialSpec(),
        label = "category_arrow"
    )
    val pillShape = CircleShape
    val containerColor = if (overArtwork) {
        Color(0xFF15171D).copy(alpha = 0.72f)
    } else {
        MaterialTheme.colorScheme.surfaceContainerLowest
    }
    val contentColor = if (overArtwork) Color.White else MaterialTheme.colorScheme.onSurface
    val borderColor = if (overArtwork) {
        Color.White.copy(alpha = 0.18f)
    } else {
        MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
    }

    Box(modifier = modifier) {
        Surface(
            onClick = { expanded = true },
            interactionSource = interactionSource,
            shape = pillShape,
            color = containerColor,
            contentColor = contentColor,
            tonalElevation = if (overArtwork) 0.dp else 2.dp,
            shadowElevation = if (overArtwork) 0.dp else 2.dp,
            border = BorderStroke(1.dp, borderColor),
            modifier = Modifier.velaPressScale(interactionSource, pressedScale = 0.94f)
        ) {
            Row(
                modifier = Modifier.padding(start = 12.dp, end = 12.dp, top = 8.dp, bottom = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Icon(
                    imageVector = Icons.Rounded.LiveTv,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(20.dp)
                )
                Text(
                    text = stringResource(HomeCategory.titleRes(selectedCategory)),
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold,
                    color = contentColor
                )
                Icon(
                    imageVector = Icons.Rounded.KeyboardArrowDown,
                    contentDescription = null,
                    tint = contentColor.copy(alpha = 0.8f),
                    modifier = Modifier
                        .size(18.dp)
                        .graphicsLayer(rotationZ = arrowRotation)
                )
            }
        }

        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            shape = RoundedCornerShape(20.dp),
            containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
        ) {
            HomeCategory.all.forEach { category ->
                val isCurrent = category == selectedCategory
                DropdownMenuItem(
                    text = {
                        Text(
                            text = stringResource(HomeCategory.titleRes(category)),
                            style = MaterialTheme.typography.bodyLarge,
                            fontWeight = if (isCurrent) FontWeight.SemiBold else FontWeight.Normal,
                            color = if (isCurrent) {
                                MaterialTheme.colorScheme.primary
                            } else {
                                MaterialTheme.colorScheme.onSurface
                            }
                        )
                    },
                    trailingIcon = if (isCurrent) {
                        {
                            Icon(
                                imageVector = Icons.Rounded.Check,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary
                            )
                        }
                    } else {
                        null
                    },
                    onClick = {
                        expanded = false
                        if (!isCurrent) onCategorySelected(category)
                    }
                )
            }
        }
    }
}

@Composable
private fun FeatureHeroCard(
    item: BaseItemDto,
    itemIndex: Int,
    listState: LazyListState,
    verticalParallaxOffsetPx: Float,
    images: FeatureCardImages?,
    onClick: () -> Unit,
    onPlayClick: () -> Unit,
    isResolvingPlay: Boolean,
    isWideScreen: Boolean,
    heroSizing: FeatureHeroSizing,
    modifier: Modifier = Modifier,
    isAutoplayTrailersEnabled: Boolean = false,
    isCenteredCard: Boolean = false,
    onTrailerCompleted: () -> Unit = {},
    currentPlayingTrailerUrl: String? = null
) {
    val context = LocalContext.current
    val itemName = item.name ?: stringResource(R.string.search_result_unknown_title)
    var contentVisible by remember { mutableStateOf(true) }
    val logoAlpha by animateFloatAsState(
        targetValue = if (contentVisible) 1f else 0f,
        label = "hero_logo_alpha"
    )
    val metaAlpha by animateFloatAsState(
        targetValue = if (contentVisible) 1f else 0f,
        label = "hero_meta_alpha"
    )
    val metaOffset by animateFloatAsState(
        targetValue = if (contentVisible) 0f else 10f,
        label = "hero_meta_offset"
    )

    val lowBackdropUrl = images?.lowBackdropUrl ?: images?.backdropUrl
    val backdropUrl = images?.backdropUrl
    val logoUrl = images?.logoUrl
    var lowResImage by remember(item.id, lowBackdropUrl) { mutableStateOf(false) }
    val backdropParallaxShift = remember(verticalParallaxOffsetPx, heroSizing.backdropParallaxMultiplier) {
        verticalParallaxOffsetPx * heroSizing.backdropParallaxMultiplier
    }
    val isCompactHero = heroSizing.isCompact
    val isPortraitPoster = heroSizing.isPortraitPoster
    // 延迟到 graphicsLayer 绘制阶段再读取滑动中心偏移，轮播横向滑动全程零重组。
    val centerDistanceFractionState = remember(listState, itemIndex) {
        derivedStateOf {
            val layoutInfo = listState.layoutInfo
            val visibleItemInfo = layoutInfo.visibleItemsInfo.firstOrNull { it.index == itemIndex }
            if (visibleItemInfo == null || visibleItemInfo.size == 0) {
                1f
            } else {
                val viewportCenter = layoutInfo.viewportStartOffset + layoutInfo.viewportSize.width / 2f
                val itemCenter = visibleItemInfo.offset + visibleItemInfo.size / 2f
                (abs(itemCenter - viewportCenter) / visibleItemInfo.size.toFloat()).coerceIn(0f, 1.2f)
            }
        }
    }

    val heroInteraction = remember { MutableInteractionSource() }
    val playInteraction = remember { MutableInteractionSource() }
    val detailInteraction = remember { MutableInteractionSource() }
    val backgroundColor = MaterialTheme.colorScheme.background
    val cardElevation = 8.dp
    val cardBorder = BorderStroke(0.75.dp, Color.White.copy(alpha = 0.16f))

    val lowImageRequest = remember(context, lowBackdropUrl) {
        lowBackdropUrl?.takeIf { it.isNotBlank() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .memoryCachePolicy(CachePolicy.ENABLED)
                .diskCachePolicy(CachePolicy.ENABLED)
                .networkCachePolicy(CachePolicy.ENABLED)
                .crossfade(false)
                .allowHardware(true)
                .allowRgb565(true)
                .build()
        }
    }
    val highImageRequest = remember(context, backdropUrl) {
        backdropUrl?.takeIf { it.isNotBlank() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .memoryCachePolicy(CachePolicy.ENABLED)
                .diskCachePolicy(CachePolicy.ENABLED)
                .networkCachePolicy(CachePolicy.ENABLED)
                .crossfade(true)
                .allowHardware(true)
                .allowRgb565(true)
                .build()
        }
    }
    val logoImageRequest = remember(context, logoUrl) {
        logoUrl?.takeIf { it.isNotBlank() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .memoryCachePolicy(CachePolicy.ENABLED)
                .diskCachePolicy(CachePolicy.ENABLED)
                .networkCachePolicy(CachePolicy.ENABLED)
                .crossfade(false)
                .allowHardware(true)
                .allowRgb565(false)
                .build()
        }
    }
    val overlayGradient = remember(heroSizing.lowerGradientAlpha, heroSizing.bottomGradientAlpha) {
        Brush.verticalGradient(
            colorStops = arrayOf(
                0.0f to Color.Transparent,
                0.28f to Color.Transparent,
                0.60f to Color.Black.copy(alpha = heroSizing.lowerGradientAlpha),
                1.0f to Color.Black.copy(alpha = heroSizing.bottomGradientAlpha)
            )
        )
    }
    val leadingScrimGradient = remember(isWideScreen) {
        Brush.horizontalGradient(
            colorStops = arrayOf(
                0.0f to Color.Black.copy(alpha = if (isWideScreen) 0.62f else 0.30f),
                0.65f to Color.Transparent,
                1.0f to Color.Transparent
            )
        )
    }
    val bottomFadeGradient = remember(heroSizing.bottomGradientAlpha) {
        Brush.verticalGradient(
            colors = listOf(
                Color.Transparent,
                Color.Black.copy(alpha = heroSizing.bottomGradientAlpha)
            )
        )
    }
    val bottomEdgeGradient = remember(backgroundColor, heroSizing.bottomEdgeAlpha) {
        Brush.verticalGradient(
            colorStops = arrayOf(
                0.0f to Color.Transparent,
                0.45f to backgroundColor.copy(alpha = heroSizing.bottomEdgeAlpha * 0.28f),
                0.78f to backgroundColor.copy(alpha = heroSizing.bottomEdgeAlpha * 0.72f),
                1.0f to backgroundColor.copy(alpha = heroSizing.bottomEdgeAlpha)
            )
        )
    }

    Card(
        onClick = onClick,
        interactionSource = heroInteraction,
        modifier = modifier
            .fillMaxWidth()
            .height(heroSizing.height),
        shape = RoundedCornerShape(heroSizing.cardCornerRadius),
        border = cardBorder,
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
        elevation = CardDefaults.cardElevation(defaultElevation = cardElevation)
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            if (lowImageRequest != null) {
                val lowPainter = rememberAsyncImagePainter(model = lowImageRequest)
                val lowState by lowPainter.state.collectAsState()
                LaunchedEffect(lowState) {
                    if (lowState is AsyncImagePainter.State.Success ||
                        lowState is AsyncImagePainter.State.Error
                    ) {
                        lowResImage = true
                    }
                }

                Image(
                    painter = lowPainter,
                    contentDescription = itemName,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer {
                            translationY = backdropParallaxShift
                            scaleX = heroSizing.backdropScale
                            scaleY = heroSizing.backdropScale
                        }
                )
            } else {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(MaterialTheme.colorScheme.surfaceContainerHigh)
                )
            }

            if (highImageRequest != null && lowResImage) {
                val highPainter = rememberAsyncImagePainter(model = highImageRequest)
                val highState by highPainter.state.collectAsState()
                val highResImage = highState is AsyncImagePainter.State.Success
                val highAlpha by animateFloatAsState(
                    targetValue = if (highResImage) 1f else 0f,
                    label = "hero_backdrop_high_alpha"
                )

                Image(
                    painter = highPainter,
                    contentDescription = itemName,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer {
                            translationY = backdropParallaxShift
                            alpha = highAlpha
                            scaleX = heroSizing.backdropScale
                            scaleY = heroSizing.backdropScale
                        }
                )
            }

            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(leadingScrimGradient)
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(overlayGradient)
            )
            Box(
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .height(heroSizing.bottomFadeHeight)
                    .background(bottomFadeGradient)
            )
            if (heroSizing.bottomEdgeHeight > 0.dp) {
                Box(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .height(heroSizing.bottomEdgeHeight)
                        .background(bottomEdgeGradient)
                )
            }
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .drawWithCache {
                        val radius = size.maxDimension * 0.72f
                        val brush = Brush.radialGradient(
                            colors = listOf(
                                Color.Transparent,
                                Color.Black.copy(alpha = heroSizing.vignetteAlpha)
                            ),
                            center = Offset(size.width / 2f, size.height / 2f),
                            radius = radius
                        )
                        onDrawBehind { drawRect(brush) }
                    }
            )

            if (isAutoplayTrailersEnabled && isCenteredCard) {
                val trailerUrl = currentPlayingTrailerUrl ?: item.remoteTrailers?.firstOrNull()?.url
                if (!trailerUrl.isNullOrBlank()) {
                    InlineTrailerPlayer(
                        trailerUrl = trailerUrl,
                        isVisible = isCenteredCard,
                        modifier = Modifier.fillMaxSize(),
                        onPlaybackCompleted = onTrailerCompleted,
                        onError = { onTrailerCompleted() }
                    )
                }
            }

            Column(
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .fillMaxWidth()
                    .padding(
                        horizontal = heroSizing.contentHorizontalPadding,
                        vertical = heroSizing.contentVerticalPadding
                    )
                    .graphicsLayer {
                        val influence = if (isCompactHero) 0f else centerDistanceFractionState.value.coerceIn(0f, 1f)
                        alpha = 1f - (0.35f * influence)
                        translationY = 10f * influence
                    },
                verticalArrangement = Arrangement.spacedBy(heroSizing.contentSpacing),
                horizontalAlignment = Alignment.Start
            ) {
                if (logoImageRequest != null) {
                    var logoFailed by remember(logoUrl) { mutableStateOf(false) }
                    if (!logoFailed) {
                        AsyncImage(
                            model = logoImageRequest,
                            contentDescription = stringResource(
                                R.string.feature_logo_content_description,
                                itemName
                            ),
                            contentScale = ContentScale.Fit,
                            alignment = Alignment.CenterStart,
                            onError = { logoFailed = true },
                            modifier = Modifier
                                .height(heroSizing.logoHeight)
                                .fillMaxWidth(heroSizing.logoWidthFraction)
                                .graphicsLayer { alpha = logoAlpha }
                        )
                    } else {
                        Text(
                            text = itemName,
                            style = if (isWideScreen) MaterialTheme.typography.headlineMedium else MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold,
                            color = Color.White,
                            textAlign = TextAlign.Start,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                } else {
                    Text(
                        text = itemName,
                        style = if (isWideScreen) MaterialTheme.typography.headlineMedium else MaterialTheme.typography.titleLarge,
                        fontWeight = FontWeight.Bold,
                        color = Color.White,
                        textAlign = TextAlign.Start,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                }

                FeatureHeroMetadataRow(
                    item = item,
                    isCompactHero = isCompactHero,
                    metaAlpha = metaAlpha,
                    metaOffset = metaOffset,
                    isPosterStyle = isPortraitPoster,
                    horizontalAlignment = Alignment.Start
                )

                val overviewText = item.overview?.trim()?.takeIf { it.isNotEmpty() }
                if (overviewText != null && (isWideScreen || isPortraitPoster)) {
                    Text(
                        text = overviewText,
                        style = if (isWideScreen) MaterialTheme.typography.bodyMedium else MaterialTheme.typography.bodySmall,
                        color = Color.White.copy(alpha = 0.84f),
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.widthIn(max = if (isWideScreen) 480.dp else 360.dp)
                    )
                }

                // Vela 影院展台「即点即播」操作坞：主按钮品牌强调色一键起播，次按钮半透玻璃态进入详情。
                Row(
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(top = 4.dp)
                ) {
                    Surface(
                        onClick = onPlayClick,
                        enabled = !isResolvingPlay,
                        interactionSource = playInteraction,
                        shape = CircleShape,
                        color = MaterialTheme.colorScheme.primary,
                        border = BorderStroke(0.6.dp, Color.White.copy(alpha = 0.24f)),
                        modifier = Modifier.velaPressScale(playInteraction, pressedScale = 0.94f)
                    ) {
                        Row(
                            modifier = Modifier.padding(
                                horizontal = if (isWideScreen) 18.dp else 15.dp,
                                vertical = if (isWideScreen) 9.dp else 7.dp
                            ),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            if (isResolvingPlay) {
                                CircularProgressIndicator(
                                    modifier = Modifier.size(16.dp),
                                    strokeWidth = 2.dp,
                                    color = MaterialTheme.colorScheme.onPrimary
                                )
                            } else {
                                Icon(
                                    imageVector = Icons.Rounded.PlayArrow,
                                    contentDescription = null,
                                    tint = MaterialTheme.colorScheme.onPrimary,
                                    modifier = Modifier.size(18.dp)
                                )
                            }
                            Text(
                                text = stringResource(R.string.play),
                                style = MaterialTheme.typography.labelLarge,
                                fontWeight = FontWeight.SemiBold,
                                color = MaterialTheme.colorScheme.onPrimary
                            )
                        }
                    }

                    Surface(
                        onClick = onClick,
                        interactionSource = detailInteraction,
                        shape = CircleShape,
                        color = Color.White.copy(alpha = 0.16f),
                        border = BorderStroke(0.75.dp, Color.White.copy(alpha = 0.28f)),
                        modifier = Modifier.velaPressScale(detailInteraction, pressedScale = 0.94f)
                    ) {
                        Row(
                            modifier = Modifier.padding(
                                horizontal = if (isWideScreen) 16.dp else 13.dp,
                                vertical = if (isWideScreen) 9.dp else 7.dp
                            ),
                            horizontalArrangement = Arrangement.spacedBy(5.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Info,
                                contentDescription = null,
                                tint = Color.White,
                                modifier = Modifier.size(16.dp)
                            )
                            Text(
                                text = stringResource(R.string.dashboard_more_info),
                                style = MaterialTheme.typography.labelLarge,
                                fontWeight = FontWeight.Medium,
                                color = Color.White
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
internal fun UserProfileAvatar(
    imageUrl: String?,
    serverTypeRaw: String?,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val interactionSource = remember { MutableInteractionSource() }
    Surface(
        onClick = onClick,
        interactionSource = interactionSource,
        shape = CircleShape,
        color = MaterialTheme.colorScheme.surfaceContainerLowest,
        tonalElevation = 2.dp,
        shadowElevation = 2.dp,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)),
        modifier = modifier.velaPressScale(interactionSource, pressedScale = 0.90f)
    ) {
        ProfileImageLoader(
            imageUrl = imageUrl,
            serverTypeRaw = serverTypeRaw,
            modifier = Modifier.fillMaxSize()
        )
    }
}

@Composable
private fun FeatureHeroSkeleton(
    heroHeight: Dp,
    isPortraitPoster: Boolean = false,
    cardWidth: Dp? = null,
    cornerRadius: Dp = 0.dp,
    modifier: Modifier = Modifier
) {
    if (isPortraitPoster && cardWidth != null) {
        Box(
            modifier = modifier
                .fillMaxWidth()
                .height(heroHeight),
            contentAlignment = Alignment.Center
        ) {
            ShimmerEffect(
                modifier = Modifier
                    .width(cardWidth)
                    .height(heroHeight),
                cornerRadius = cornerRadius.value,
                shape = RoundedCornerShape(cornerRadius)
            )
        }
    } else {
        ShimmerEffect(
            modifier = modifier
                .fillMaxWidth()
                .height(heroHeight),
            cornerRadius = cornerRadius.value,
            shape = RoundedCornerShape(cornerRadius)
        )
    }
}

@Composable
private fun FeatureHeroError(
    error: String,
    heroHeight: Dp,
    modifier: Modifier = Modifier
) {
    Card(
        modifier = modifier
            .fillMaxWidth()
            .height(heroHeight)
            .padding(horizontal = 16.dp),
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
    ) {
        Box(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = Alignment.Center
        ) {
            Text(
                text = error,
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
                modifier = Modifier.padding(horizontal = 24.dp)
            )
        }
    }
}