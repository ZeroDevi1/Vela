package com.vela.app.ui.screens.dashboard.home

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.runtime.Composable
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
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.foundation.focusable
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.res.stringResource
import coil3.compose.AsyncImage
import coil3.compose.AsyncImagePainter
import coil3.compose.rememberAsyncImagePainter
import coil3.imageLoader
import coil3.request.*
import com.vela.shared.R
import com.vela.app.ui.screens.auth.ProfileImageLoader
import com.vela.shared.util.image.imageTagFor
import com.vela.data.model.BaseItemDto
import com.vela.data.model.PersistedHomeSnapshot
import com.vela.data.repository.AuthRepository.ActiveSessionSnapshot
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale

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
fun FeatureTab(
    modifier: Modifier = Modifier,
    featuredItems: List<BaseItemDto> = emptyList(),
    isLoading: Boolean = true,
    error: String? = null,
    selectedCategory: String = HomeCategory.HOME,
    verticalParallaxOffsetPx: Float = 0f,
    onItemClick: (BaseItemDto) -> Unit = {},
    onPlayMediaId: ((String) -> Unit)? = null,
    onProfileClick: () -> Unit = {},
    onCategorySelected: (String) -> Unit = {},
    sidebarFocusRequester: FocusRequester? = null,
    initialChipFocusRequester: FocusRequester? = null,
    lastChipFocusRequester: FocusRequester? = null,
    heroActionFocusRequester: FocusRequester? = null,
    contentFocusRequester: FocusRequester? = null,
    onHeroZoneFocused: (() -> Unit)? = null
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val profileFocusRequester = remember { FocusRequester() }
    val resolvedHeroActionFocusRequester = heroActionFocusRequester ?: remember { FocusRequester() }
    val userFallback = stringResource(R.string.settings_unknown_user)
    val sessionSnapshot by authRepository.observeActiveSession().collectAsState(
        initial = authRepository.getActiveSessionSnapshot()
    )
    val serverSessionKey = remember(sessionSnapshot.activeServerId, sessionSnapshot.serverUrl, sessionSnapshot.username) {
        "${sessionSnapshot.activeServerId.orEmpty()}|${sessionSnapshot.serverUrl?.trimEnd('/').orEmpty()}|${sessionSnapshot.username.orEmpty()}"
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
    var displayUsername by rememberSaveable(currentUsername, currentServerUrl) {
        mutableStateOf(currentUsername ?: persistedHomeSnapshot?.username ?: userFallback)
    }
    var userProfileImageUrl by rememberSaveable(currentUsername, currentServerUrl) {
        mutableStateOf<String?>(persistedHomeSnapshot?.profileImageUrl)
    }

    val imageCacheByItemId = remember(serverSessionKey) { mutableStateMapOf<String, FeatureCardImages>() }
    val preloadedItemIds = remember(serverSessionKey) { mutableStateListOf<String>() }
    var stableFeaturedItems by remember(serverSessionKey, selectedCategory) { mutableStateOf<List<BaseItemDto>>(emptyList()) }
    val metadataQualifiedFeaturedItems = remember(featuredItems) {
        derivedStateOf {
            featuredItems.filter(::hasFeatureHeroAssets)
        }
    }
    val currentAssetsReady by remember(metadataQualifiedFeaturedItems.value, preloadedItemIds.size) {
        derivedStateOf {
            metadataQualifiedFeaturedItems.value.isNotEmpty() &&
                metadataQualifiedFeaturedItems.value.all { candidate ->
                    candidate.id.orEmpty() in preloadedItemIds
                }
        }
    }
    val resolvedFeaturedItems = remember(
        metadataQualifiedFeaturedItems.value,
        stableFeaturedItems,
        currentAssetsReady
    ) {
        derivedStateOf {
            val targetItems = metadataQualifiedFeaturedItems.value
            if (targetItems.isEmpty()) return@derivedStateOf emptyList()
            if (currentAssetsReady) return@derivedStateOf targetItems
            if (stableFeaturedItems.isEmpty()) return@derivedStateOf targetItems
            stableFeaturedItems
        }
    }

    LaunchedEffect(serverSessionKey, currentAssetsReady, metadataQualifiedFeaturedItems.value) {
        if (metadataQualifiedFeaturedItems.value.isEmpty()) {
            stableFeaturedItems = emptyList()
        } else if (currentAssetsReady) {
            stableFeaturedItems = metadataQualifiedFeaturedItems.value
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
    var autoScroll by rememberSaveable(serverSessionKey, selectedCategory) { mutableStateOf(false) }
    val configuration = LocalConfiguration.current
    // TV 影院展台收敛高度，确保 1080p 首屏下方自然露出第一行内容卡片。
    val heroHeight = (configuration.screenHeightDp.dp * 0.50f).coerceIn(300.dp, 380.dp)
    val playScope = rememberCoroutineScope()
    var resolvingPlayItemId by remember { mutableStateOf<String?>(null) }

    var currentHeroIndex by rememberSaveable(serverSessionKey, selectedCategory) { mutableStateOf(0) }

    LaunchedEffect(currentServerUrl, currentUsername) {
        persistedHomeSnapshot = mediaRepository.loadPersistedHomeSnapshot()
    }

    LaunchedEffect(currentUsername, currentServerUrl) {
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

    LaunchedEffect(serverSessionKey, metadataQualifiedFeaturedItems.value) {
        if (metadataQualifiedFeaturedItems.value.isEmpty()) return@LaunchedEffect

        val imageLoader = context.imageLoader
        coroutineScope {
            metadataQualifiedFeaturedItems.value.forEach { item ->
                val itemId = item.id ?: return@forEach
                val versionKey = listOfNotNull(
                    serverSessionKey,
                    item.imageTagFor(imageType = "Backdrop", targetItemId = itemId),
                    item.imageTagFor(imageType = "Logo", targetItemId = itemId)
                ).distinct().takeIf { it.isNotEmpty() }?.joinToString("|")
                val cachedImages = imageCacheByItemId[itemId]
                if (cachedImages != null && cachedImages.versionKey == versionKey) return@forEach

                launch(Dispatchers.IO) {
                    val backdropTag = item.imageTagFor(
                        imageType = "Backdrop",
                        targetItemId = itemId
                    )
                    val logoTag = item.imageTagFor(
                        imageType = "Logo",
                        targetItemId = itemId
                    )
                    val lowBackdropUrl = mediaRepository.getImageUrlString(
                        itemId = itemId,
                        imageType = "Backdrop",
                        width = 640,
                        height = 360,
                        quality = 70,
                        imageTag = backdropTag
                    )
                    val backdropUrl = mediaRepository.getImageUrlString(
                        itemId = itemId,
                        imageType = "Backdrop",
                        width = 1600,
                        height = 900,
                        quality = 90,
                        imageTag = backdropTag
                    )
                    val logoUrl = mediaRepository.getImageUrlString(
                        itemId = itemId,
                        imageType = "Logo",
                        width = 720,
                        height = 320,
                        quality = 90,
                        imageTag = logoTag
                    )

                    withContext(Dispatchers.Main) {
                        imageCacheByItemId[itemId] = FeatureCardImages(
                            lowBackdropUrl = lowBackdropUrl,
                            backdropUrl = backdropUrl,
                            logoUrl = logoUrl,
                            versionKey = versionKey
                        )
                    }

                    if (!lowBackdropUrl.isNullOrBlank()) {
                        runCatching {
                            imageLoader.execute(
                                ImageRequest.Builder(context)
                                    .data(lowBackdropUrl)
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

                    if (!backdropUrl.isNullOrBlank()) {
                        imageLoader.enqueue(
                            ImageRequest.Builder(context)
                                .data(backdropUrl)
                                .memoryCachePolicy(CachePolicy.ENABLED)
                                .diskCachePolicy(CachePolicy.ENABLED)
                                .networkCachePolicy(CachePolicy.ENABLED)
                                .crossfade(false)
                                .allowHardware(true)
                                .allowRgb565(true)
                                .build()
                        )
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
            currentHeroIndex = 0
        } else {
            currentHeroIndex = currentHeroIndex.coerceIn(0, featuredKeys.lastIndex)
        }
    }

    LaunchedEffect(featuredKeys, isLoading, resolvedFeaturedItems.value.size) {
        if (autoScroll || isLoading) return@LaunchedEffect
        if (resolvedFeaturedItems.value.isNotEmpty()) {
            autoScroll = true
            try {
                resolvedHeroActionFocusRequester.requestFocus()
            } catch (_: Exception) {}
        }
    }

    LaunchedEffect(featuredKeys, isLoading, autoScroll) {
        if (isLoading || resolvedFeaturedItems.value.size <= 1 || !autoScroll) return@LaunchedEffect
        while (true) {
            delay(10_000L)
            currentHeroIndex = (currentHeroIndex + 1) % resolvedFeaturedItems.value.size
        }
    }

    val onPlayFeatured: (BaseItemDto) -> Unit = { item ->
        val itemId = item.id
        if (onPlayMediaId == null || itemId.isNullOrBlank()) {
            onItemClick(item)
        } else if (!item.type.equals("Series", ignoreCase = true)) {
            onPlayMediaId(itemId)
        } else if (resolvingPlayItemId == null) {
            resolvingPlayItemId = itemId
            playScope.launch {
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
    ) {
        // 顶栏稳定排布在影院展台上方，不遮挡影片画面且焦点动线清晰。
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .windowInsetsPadding(WindowInsets.statusBars)
                .padding(start = 24.dp, end = 32.dp, top = 12.dp, bottom = 10.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            CategoryBubbleTabs(
                selectedCategory = selectedCategory,
                onCategorySelected = onCategorySelected,
                sidebarFocusRequester = sidebarFocusRequester,
                initialChipFocusRequester = initialChipFocusRequester,
                profileFocusRequester = profileFocusRequester,
                lastChipFocusRequester = lastChipFocusRequester,
                onHeroZoneFocused = onHeroZoneFocused,
                contentFocusRequester = resolvedHeroActionFocusRequester
            )

            UserProfileAvatar(
                imageUrl = userProfileImageUrl,
                serverTypeRaw = sessionSnapshot.serverType,
                onClick = onProfileClick,
                modifier = Modifier
                    .focusRequester(profileFocusRequester)
                    .focusProperties {
                        left = lastChipFocusRequester ?: initialChipFocusRequester ?: FocusRequester.Default
                        down = resolvedHeroActionFocusRequester
                    }
                    .onPreviewKeyEvent { keyEvent ->
                        if (keyEvent.type == KeyEventType.KeyDown &&
                            keyEvent.key == Key.DirectionDown
                        ) {
                            resolvedHeroActionFocusRequester.requestFocus()
                            true
                        } else {
                            false
                        }
                    }
                    .onFocusChanged { state ->
                        if (state.isFocused) {
                            onHeroZoneFocused?.invoke()
                        }
                    }
                    .size(32.dp)
            )
        }

        Box(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 24.dp)
                .height(heroHeight)
        ) {
            when {
                resolvedFeaturedItems.value.isNotEmpty() -> {
                    val activeItem = resolvedFeaturedItems.value.getOrNull(currentHeroIndex)
                    if (activeItem != null) {
                        FeatureHeroCard(
                            item = activeItem,
                            verticalParallaxOffsetPx = verticalParallaxOffsetPx,
                            images = activeItem.id?.let { imageCacheByItemId[it] },
                            sidebarFocusRequester = sidebarFocusRequester,
                            headerFocusRequester = initialChipFocusRequester,
                            entryActionFocusRequester = resolvedHeroActionFocusRequester,
                            belowContentFocusRequester = contentFocusRequester,
                            onHeroZoneFocused = onHeroZoneFocused,
                            onAdvanceToNextFeature = {
                                if (resolvedFeaturedItems.value.size > 1) {
                                    currentHeroIndex =
                                        (currentHeroIndex + 1) % resolvedFeaturedItems.value.size
                                    resolvedHeroActionFocusRequester.requestFocus()
                                }
                            },
                            onPlayClick = { onPlayFeatured(activeItem) },
                            isResolvingPlay = resolvingPlayItemId != null && resolvingPlayItemId == activeItem.id,
                            onClick = { onItemClick(activeItem) },
                            heroHeight = heroHeight,
                            modifier = Modifier.fillMaxSize()
                        )
                    }
                }

                isLoading || isFeatureAssets -> FeatureHeroSkeleton(heroHeight = heroHeight)

                !error.isNullOrBlank() -> FeatureHeroError(error = error, heroHeight = heroHeight)

                else -> FeatureHeroError(error = "No featured content available", heroHeight = heroHeight)
            }

            if (resolvedFeaturedItems.value.size > 1) {
                TvHeroPageIndicator(
                    count = resolvedFeaturedItems.value.size,
                    activeIndex = currentHeroIndex,
                    modifier = Modifier
                        .align(Alignment.BottomEnd)
                        .padding(end = 24.dp, bottom = 22.dp)
                )
            }
        }
        Spacer(modifier = Modifier.height(10.dp))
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
private fun CategoryBubbleTabs(
    selectedCategory: String,
    onCategorySelected: (String) -> Unit,
    sidebarFocusRequester: FocusRequester? = null,
    initialChipFocusRequester: FocusRequester? = null,
    profileFocusRequester: FocusRequester? = null,
    lastChipFocusRequester: FocusRequester? = null,
    onHeroZoneFocused: (() -> Unit)? = null,
    contentFocusRequester: FocusRequester? = null,
    modifier: Modifier = Modifier
) {
    val lastIndex = HomeCategory.all.lastIndex

    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(16.dp)
    ) {
        HomeCategory.all.forEachIndexed { index, category ->
            val isSelected = selectedCategory == category
            var isFocused by remember(category) { mutableStateOf(false) }
            val textColor by animateColorAsState(
                targetValue = when {
                    isFocused -> Color.White
                    isSelected -> Color.White
                    else -> Color.White.copy(alpha = 0.60f)
                },
                label = "category_tab_text"
            )
            Column(
                modifier = Modifier
                    .then(
                        if (index == 0 && initialChipFocusRequester != null) {
                            Modifier.focusRequester(initialChipFocusRequester)
                        } else {
                            Modifier
                        }
                    )
                    .clip(RoundedCornerShape(999.dp))
                    .background(
                        if (isFocused) Color.White.copy(alpha = 0.15f) else Color.Transparent
                    )
                    .focusProperties {
                        if (index == 0 && sidebarFocusRequester != null) {
                            left = sidebarFocusRequester
                        }
                        if (index == lastIndex && profileFocusRequester != null) {
                            right = profileFocusRequester
                        }
                        if (contentFocusRequester != null) {
                            down = contentFocusRequester
                        }
                    }
                    .onPreviewKeyEvent { keyEvent ->
                        if (keyEvent.type == KeyEventType.KeyDown &&
                            keyEvent.key == Key.DirectionDown &&
                            contentFocusRequester != null
                        ) {
                            contentFocusRequester.requestFocus()
                            true
                        } else {
                            false
                        }
                    }
                    .onFocusChanged { state ->
                        isFocused = state.isFocused
                        if (state.isFocused) {
                            onHeroZoneFocused?.invoke()
                        }
                    }
                    .then(
                        if (index == lastIndex && lastChipFocusRequester != null) {
                            Modifier.focusRequester(lastChipFocusRequester)
                        } else {
                            Modifier
                        }
                    )
                    .clickable { onCategorySelected(category) }
                    .focusable()
                    .padding(horizontal = 12.dp, vertical = 6.dp),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text(
                    text = stringResource(HomeCategory.titleRes(category)),
                    color = textColor,
                    fontSize = 12.sp,
                    fontWeight = if (isSelected || isFocused) FontWeight.SemiBold else FontWeight.Normal
                )
                Spacer(modifier = Modifier.height(3.dp))
                Box(
                    modifier = Modifier
                        .width(if (isSelected) 18.dp else 0.dp)
                        .height(2.5.dp)
                        .clip(RoundedCornerShape(999.dp))
                        .background(
                            if (isSelected) MaterialTheme.colorScheme.primary else Color.Transparent
                        )
                )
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
    var isFocused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.12f else 1f,
        label = "tv_avatar_scale"
    )
    Box(
        modifier = modifier
            .graphicsLayer(scaleX = scale, scaleY = scale)
            .onFocusChanged { isFocused = it.isFocused }
            .clip(CircleShape)
            .border(
                width = if (isFocused) 2.dp else 1.dp,
                color = if (isFocused) MaterialTheme.colorScheme.primary else Color.White.copy(alpha = 0.24f),
                shape = CircleShape
            )
            .background(Color.White.copy(alpha = 0.1f))
            .clickable(onClick = onClick)
            .focusable(),
        contentAlignment = Alignment.Center
    ) {
        ProfileImageLoader(
            imageUrl = imageUrl,
            serverTypeRaw = serverTypeRaw,
            modifier = Modifier.fillMaxSize()
        )
    }
}

@Composable
private fun FeatureHeroCard(
    item: BaseItemDto,
    verticalParallaxOffsetPx: Float,
    images: FeatureCardImages?,
    sidebarFocusRequester: FocusRequester?,
    headerFocusRequester: FocusRequester?,
    entryActionFocusRequester: FocusRequester?,
    belowContentFocusRequester: FocusRequester?,
    onHeroZoneFocused: (() -> Unit)?,
    onAdvanceToNextFeature: (() -> Unit)?,
    onPlayClick: () -> Unit,
    isResolvingPlay: Boolean,
    onClick: () -> Unit,
    heroHeight: Dp,
    modifier: Modifier = Modifier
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
    val backdropParallaxShift = remember(verticalParallaxOffsetPx) { verticalParallaxOffsetPx * 0.25f }
    val localPlayFocusRequester = remember(item.id) { FocusRequester() }
    val playFocusRequester = entryActionFocusRequester ?: localPlayFocusRequester
    val moreInfoFocusRequester = remember(item.id) { FocusRequester() }

    Card(
        modifier = modifier
            .fillMaxWidth()
            .height(heroHeight),
        shape = RoundedCornerShape(24.dp),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.14f)),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF12141A))
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            if (!lowBackdropUrl.isNullOrBlank()) {
                val lowPainter = rememberAsyncImagePainter(
                    model = ImageRequest.Builder(context)
                        .data(lowBackdropUrl)
                        .memoryCachePolicy(CachePolicy.ENABLED)
                        .diskCachePolicy(CachePolicy.ENABLED)
                        .networkCachePolicy(CachePolicy.ENABLED)
                        .crossfade(false)
                        .allowHardware(true)
                        .allowRgb565(true)
                        .build()
                )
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
                    alignment = Alignment.TopCenter,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer(
                            translationY = backdropParallaxShift,
                            scaleX = 1.06f,
                            scaleY = 1.06f
                        )
                )
            } else {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(Color.Black)
                )
            }

            if (!backdropUrl.isNullOrBlank() && lowResImage) {
                val highPainter = rememberAsyncImagePainter(
                    model = ImageRequest.Builder(context)
                        .data(backdropUrl)
                        .memoryCachePolicy(CachePolicy.ENABLED)
                        .diskCachePolicy(CachePolicy.ENABLED)
                        .networkCachePolicy(CachePolicy.ENABLED)
                        .crossfade(true)
                        .allowHardware(true)
                        .allowRgb565(true)
                        .build()
                )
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
                    alignment = Alignment.TopCenter,
                    modifier = Modifier
                        .fillMaxSize()
                        .graphicsLayer(
                            translationY = backdropParallaxShift,
                            alpha = highAlpha,
                            scaleX = 1.06f,
                            scaleY = 1.06f
                        )
                )
            }

            // 局部左下与底沿暗角：保留右上与影片主体通透，仅压暗文字与按钮承载区。
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.horizontalGradient(
                            colorStops = arrayOf(
                                0.0f to Color.Black.copy(alpha = 0.72f),
                                0.36f to Color.Black.copy(alpha = 0.34f),
                                0.64f to Color.Transparent
                            )
                        )
                    )
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.verticalGradient(
                            colorStops = arrayOf(
                                0.0f to Color.Transparent,
                                0.36f to Color.Transparent,
                                0.68f to Color.Black.copy(alpha = 0.44f),
                                1.0f to Color.Black.copy(alpha = 0.86f)
                            )
                        )
                    )
            )

            Column(
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .fillMaxWidth(0.54f)
                    .widthIn(max = 500.dp)
                    .padding(start = 28.dp, end = 20.dp, bottom = 22.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
                horizontalAlignment = Alignment.Start
            ) {
                if (!logoUrl.isNullOrBlank()) {
                    AsyncImage(
                        model = ImageRequest.Builder(context)
                            .data(logoUrl)
                            .memoryCachePolicy(CachePolicy.ENABLED)
                            .diskCachePolicy(CachePolicy.ENABLED)
                            .networkCachePolicy(CachePolicy.ENABLED)
                            .crossfade(false)
                            .allowHardware(true)
                            .allowRgb565(false)
                            .build(),
                        contentDescription = stringResource(
                            R.string.feature_logo_content_description,
                            itemName
                        ),
                        contentScale = ContentScale.Fit,
                        alignment = Alignment.CenterStart,
                        modifier = Modifier
                            .height(54.dp)
                            .fillMaxWidth(0.80f)
                            .graphicsLayer(alpha = logoAlpha)
                    )
                } else {
                    Text(
                        text = itemName,
                        color = Color.White,
                        fontSize = 24.sp,
                        fontWeight = FontWeight.Bold,
                        maxLines = 2,
                        lineHeight = 28.sp,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.fillMaxWidth(0.90f)
                    )
                }

                // 统一单行元数据：★ 评分 · 年份 · 时长 · 类型 · 分级。
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .graphicsLayer(
                            alpha = metaAlpha,
                            translationY = metaOffset
                        ),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    val ratingValue = item.communityRating
                    if (ratingValue != null && ratingValue > 0f) {
                        Row(
                            horizontalArrangement = Arrangement.spacedBy(3.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Star,
                                contentDescription = null,
                                tint = Color(0xFFFFCA28),
                                modifier = Modifier.size(13.dp)
                            )
                            Text(
                                text = String.format(Locale.US, "%.1f", ratingValue),
                                color = Color.White,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold
                            )
                        }
                    }

                    val resolvedYear = item.productionYear ?: item.premiereDate
                        ?.take(4)
                        ?.toIntOrNull()
                    resolvedYear?.let { year ->
                        Text(
                            text = year.toString(),
                            color = Color.White.copy(alpha = 0.90f),
                            fontSize = 12.sp,
                            fontWeight = FontWeight.Medium
                        )
                    }

                    if (item.type != "Series") {
                        item.runTimeTicks
                            ?.takeIf { it > 0L }
                            ?.let { runtimeTicks ->
                                val totalMinutes = (runtimeTicks / 600_000_000L).toInt()
                                if (totalMinutes > 0) {
                                    val hours = totalMinutes / 60
                                    val minutes = totalMinutes % 60
                                    val runtimeText = if (hours > 0) "${hours}h ${minutes}m" else "${minutes}m"
                                    Text(
                                        text = runtimeText,
                                        color = Color.White.copy(alpha = 0.88f),
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.Medium
                                    )
                                }
                            }
                    }

                    val genresText = item.genres.orEmpty().take(3).joinToString("/")
                    if (genresText.isNotBlank()) {
                        Text(
                            text = genresText,
                            color = Color.White.copy(alpha = 0.86f),
                            fontSize = 12.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f, fill = false)
                        )
                    }

                    val officialRating = item.officialRating?.takeIf { it.isNotBlank() }
                    if (officialRating != null) {
                        Surface(
                            shape = CircleShape,
                            color = Color.White.copy(alpha = 0.16f),
                            border = BorderStroke(0.6.dp, Color.White.copy(alpha = 0.40f))
                        ) {
                            Text(
                                text = officialRating,
                                color = Color.White.copy(alpha = 0.95f),
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                            )
                        }
                    }
                }

                item.overview
                    ?.takeIf { it.isNotBlank() }
                    ?.let { overview ->
                        Text(
                            text = overview,
                            color = Color.White.copy(alpha = 0.80f),
                            fontSize = 12.sp,
                            lineHeight = 17.sp,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.fillMaxWidth(0.92f)
                        )
                    }

                // Vela TV 展台操作坞：主按钮品牌强调色一键起播，次按钮半透玻璃胶囊进详情（右键继续切下一部）。
                Row(
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(top = 4.dp)
                ) {
                    FeatureHeroPlayButton(
                        text = stringResource(R.string.play),
                        isLoading = isResolvingPlay,
                        onFocusChanged = { isFocused ->
                            if (isFocused) onHeroZoneFocused?.invoke()
                        },
                        modifier = Modifier
                            .focusRequester(playFocusRequester)
                            .focusProperties {
                                if (sidebarFocusRequester != null) {
                                    left = sidebarFocusRequester
                                }
                                up = headerFocusRequester ?: FocusRequester.Default
                                right = moreInfoFocusRequester
                                down = belowContentFocusRequester ?: FocusRequester.Default
                            },
                        onClick = onPlayClick
                    )

                    FeatureHeroSecondaryButton(
                        text = stringResource(R.string.dashboard_more_info),
                        onFocusChanged = { isFocused ->
                            if (isFocused) onHeroZoneFocused?.invoke()
                        },
                        onRightPressed = onAdvanceToNextFeature,
                        modifier = Modifier
                            .focusRequester(moreInfoFocusRequester)
                            .focusProperties {
                                up = headerFocusRequester ?: FocusRequester.Default
                                left = playFocusRequester
                                down = belowContentFocusRequester ?: FocusRequester.Default
                            },
                        onClick = onClick
                    )
                }
            }
        }
    }
}

@Composable
private fun FeatureHeroPlayButton(
    text: String,
    isLoading: Boolean = false,
    onFocusChanged: ((Boolean) -> Unit)? = null,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    var isFocused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.06f else 1f,
        label = "play_btn_scale"
    )
    val primaryColor = MaterialTheme.colorScheme.primary
    val onPrimaryColor = MaterialTheme.colorScheme.onPrimary

    Row(
        modifier = modifier
            .graphicsLayer(scaleX = scale, scaleY = scale)
            .clip(RoundedCornerShape(999.dp))
            .background(if (isFocused) Color.White else primaryColor)
            .border(
                width = if (isFocused) 2.dp else 0.75.dp,
                color = if (isFocused) primaryColor else Color.White.copy(alpha = 0.24f),
                shape = RoundedCornerShape(999.dp)
            )
            .onFocusChanged { state ->
                isFocused = state.isFocused
                onFocusChanged?.invoke(state.isFocused)
            }
            .clickable(enabled = !isLoading, onClick = onClick)
            .focusable()
            .padding(horizontal = 16.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp)
    ) {
        if (isLoading) {
            CircularProgressIndicator(
                modifier = Modifier.size(15.dp),
                strokeWidth = 2.dp,
                color = if (isFocused) Color.Black else onPrimaryColor
            )
        } else {
            Icon(
                imageVector = Icons.Rounded.PlayArrow,
                contentDescription = null,
                tint = if (isFocused) Color.Black else onPrimaryColor,
                modifier = Modifier.size(17.dp)
            )
        }
        Text(
            text = text,
            color = if (isFocused) Color.Black else onPrimaryColor,
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
private fun FeatureHeroSecondaryButton(
    text: String,
    onFocusChanged: ((Boolean) -> Unit)? = null,
    onRightPressed: (() -> Unit)? = null,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    var isFocused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.06f else 1f,
        label = "secondary_btn_scale"
    )

    Row(
        modifier = modifier
            .graphicsLayer(scaleX = scale, scaleY = scale)
            .clip(RoundedCornerShape(999.dp))
            .background(
                if (isFocused) Color.White.copy(alpha = 0.28f)
                else Color.White.copy(alpha = 0.14f)
            )
            .border(
                width = if (isFocused) 2.dp else 0.8.dp,
                color = if (isFocused) Color.White else Color.White.copy(alpha = 0.30f),
                shape = RoundedCornerShape(999.dp)
            )
            .onFocusChanged { state ->
                isFocused = state.isFocused
                onFocusChanged?.invoke(state.isFocused)
            }
            .onPreviewKeyEvent { keyEvent ->
                if (keyEvent.type == KeyEventType.KeyDown &&
                    keyEvent.key == Key.DirectionRight &&
                    onRightPressed != null
                ) {
                    onRightPressed()
                    true
                } else {
                    false
                }
            }
            .clickable(onClick = onClick)
            .focusable()
            .padding(horizontal = 15.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp)
    ) {
        Icon(
            imageVector = Icons.Rounded.Info,
            contentDescription = null,
            tint = Color.White,
            modifier = Modifier.size(15.dp)
        )
        Text(
            text = text,
            color = Color.White,
            fontSize = 13.sp,
            fontWeight = FontWeight.Medium,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
private fun TvHeroPageIndicator(
    count: Int,
    activeIndex: Int,
    modifier: Modifier = Modifier
) {
    val visibleCount = minOf(count, 10)
    val mappedActive = if (count > visibleCount) {
        ((activeIndex.toFloat() / maxOf(1, count - 1)) * (visibleCount - 1)).toInt()
    } else {
        activeIndex.coerceIn(0, visibleCount - 1)
    }
    Row(
        modifier = modifier
            .clip(CircleShape)
            .background(Color.Black.copy(alpha = 0.45f))
            .border(0.6.dp, Color.White.copy(alpha = 0.18f), CircleShape)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.spacedBy(5.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        for (i in 0 until visibleCount) {
            val isActive = i == mappedActive
            val dotWidth by animateDpAsState(
                targetValue = if (isActive) 18.dp else 6.dp,
                label = "tv_hero_dot_width"
            )
            Box(
                modifier = Modifier
                    .width(dotWidth)
                    .height(6.dp)
                    .clip(CircleShape)
                    .background(
                        if (isActive) MaterialTheme.colorScheme.primary else Color.White.copy(alpha = 0.42f)
                    )
            )
        }
    }
}

@Composable
private fun FeatureHeroSkeleton(heroHeight: Dp) {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .height(heroHeight),
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF14161C))
    ) {
        Box(modifier = Modifier.fillMaxSize())
    }
}

@Composable
private fun FeatureHeroError(error: String, heroHeight: Dp) {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .height(heroHeight),
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF14161C))
    ) {
        Box(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = Alignment.Center
        ) {
            Text(
                text = error,
                style = MaterialTheme.typography.bodyMedium,
                color = Color.White.copy(alpha = 0.76f),
                textAlign = TextAlign.Center,
                modifier = Modifier.padding(horizontal = 24.dp)
            )
        }
    }
}