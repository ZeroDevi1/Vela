package com.vela.app.ui.screens.dashboard.search

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.data.model.BaseItemDto
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.app.ui.screens.detail.logoImage
import coil3.imageLoader
import coil3.request.*
import kotlinx.coroutines.launch

private fun buildImmersiveImageRequest(
    context: android.content.Context,
    imageUrl: String
): ImageRequest {
    return ImageRequest.Builder(context)
        .data(imageUrl)
        .memoryCachePolicy(CachePolicy.ENABLED)
        .diskCachePolicy(CachePolicy.ENABLED)
        .networkCachePolicy(CachePolicy.ENABLED)
        .crossfade(false)
        .allowHardware(true)
        .allowRgb565(true)
        .build()
}

@Composable
fun ImmersiveSection(
    movies: List<BaseItemDto>,
    isLoading: Boolean,
    onItemClick: (BaseItemDto) -> Unit,
    modifier: Modifier = Modifier,
    discoveryTabs: List<SearchDiscoveryTab> = emptyList(),
    selectedDiscoveryTab: SearchDiscoveryTab? = null,
    onDiscoveryTabClick: (SearchDiscoveryTab) -> Unit = {},
    discoveryTabsTopPadding: Dp = 60.dp
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val firstMovie = movies.firstOrNull()
    var isFirstImageReady by remember(isLoading, firstMovie?.id) {
        mutableStateOf(isLoading || firstMovie?.id == null)
    }

    LaunchedEffect(isLoading, firstMovie?.id) {
        if (isLoading) {
            isFirstImageReady = false
            return@LaunchedEffect
        }

        val itemId = firstMovie?.id
        if (itemId.isNullOrBlank()) {
            isFirstImageReady = true
            return@LaunchedEffect
        }

        isFirstImageReady = false
        val firstImageUrl = runCatching {
            firstMovie?.imageUrl ?: mediaRepository.getImageUrlString(
                itemId = itemId,
                imageType = "Primary",
                enableImageEnhancers = false
            )
        }.getOrNull()

        firstImageUrl?.takeIf { it.isNotBlank() }?.let { imageUrl ->
            runCatching {
                context.imageLoader.execute(buildImmersiveImageRequest(context, imageUrl))
            }
        }

        val firstLogoUrl = firstMovie?.let { movie ->
            runCatching {
                logoImage(item = movie, mediaRepository = mediaRepository)
                    ?: mediaRepository.getTmdbLogoUrl(movie)
            }.getOrNull()
        }
        firstLogoUrl?.takeIf { it.isNotBlank() }?.let { logoUrl ->
            runCatching {
                context.imageLoader.enqueue(buildImmersiveImageRequest(context, logoUrl))
            }
        }

        isFirstImageReady = true

        launch {
            val prioritizedIds = buildList {
                movies.getOrNull(1)?.id?.let(::add)
                movies.lastOrNull()?.id?.let(::add)
                movies.asSequence()
                    .drop(2)
                    .mapNotNull { it.id }
                    .forEach(::add)
            }
                .distinct()
                .take(10)

            prioritizedIds.firstOrNull()?.let { immersiveImageId ->
                val immersiveItem = movies.firstOrNull { item -> item.id == immersiveImageId }
                val immersiveImageUrl = runCatching {
                    immersiveItem?.imageUrl ?: mediaRepository.getImageUrlString(
                        itemId = immersiveImageId,
                        imageType = "Primary",
                        enableImageEnhancers = false
                    )
                }.getOrNull()

                immersiveImageUrl?.takeIf { it.isNotBlank() }?.let { imageUrl ->
                    runCatching {
                        context.imageLoader.execute(
                            buildImmersiveImageRequest(context, imageUrl)
                        )
                    }
                }
            }

            prioritizedIds.drop(1).forEach { backgroundItemId ->
                val backgroundItem = movies.firstOrNull { item -> item.id == backgroundItemId }
                val backgroundImageUrl = runCatching {
                    backgroundItem?.imageUrl ?: mediaRepository.getImageUrlString(
                        itemId = backgroundItemId,
                        imageType = "Primary",
                        enableImageEnhancers = false
                    )
                }.getOrNull()

                backgroundImageUrl?.takeIf { it.isNotBlank() }?.let { imageUrl ->
                    context.imageLoader.enqueue(
                        buildImmersiveImageRequest(context, imageUrl)
                    )
                }

                val logoUrl = backgroundItem?.let { bgItem ->
                    runCatching {
                        logoImage(item = bgItem, mediaRepository = mediaRepository)
                            ?: mediaRepository.getTmdbLogoUrl(bgItem)
                    }.getOrNull()
                }
                logoUrl?.takeIf { it.isNotBlank() }?.let { url ->
                    context.imageLoader.enqueue(buildImmersiveImageRequest(context, url))
                }
            }
        }
    }

    val topContentPadding = if (discoveryTabs.isNotEmpty()) {
        discoveryTabsTopPadding + 44.dp
    } else {
        96.dp
    }

    Box(
        modifier = modifier.fillMaxSize()
    ) {
        if (isLoading || !isFirstImageReady) {
            SuggestionsShimmer(topContentPadding = topContentPadding)
        } else {
            SuggestionsStoriesView(
                suggestions = movies,
                onItemClick = onItemClick,
                topContentPadding = topContentPadding
            )
        }

        if (discoveryTabs.isNotEmpty()) {
            LazyRow(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .statusBarsPadding()
                    .padding(top = discoveryTabsTopPadding),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                contentPadding = PaddingValues(horizontal = 16.dp)
            ) {
                items(discoveryTabs) { tab ->
                    DiscoveryTabChip(
                        tab = tab,
                        selected = tab == selectedDiscoveryTab,
                        onClick = { onDiscoveryTabClick(tab) }
                    )
                }
            }
        }
    }
}

@Composable
private fun SuggestionsShimmer(
    topContentPadding: Dp = 172.dp
) {
    val transition = rememberInfiniteTransition(label = "shimmer")
    val offset by transition.animateFloat(
        initialValue = -1f, targetValue = 2f,
        animationSpec = infiniteRepeatable(tween(1500, easing = LinearEasing), RepeatMode.Restart),
        label = "offset"
    )
    val base = MaterialTheme.colorScheme.surfaceContainer
    val highlight = MaterialTheme.colorScheme.surfaceContainerHighest
    val brush = Brush.linearGradient(
        listOf(base, highlight, base),
        start = androidx.compose.ui.geometry.Offset(offset * 1000f, 0f),
        end = androidx.compose.ui.geometry.Offset(offset * 1000f + 600f, 0f)
    )

    val navBarPadding = WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding()

    Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background)) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .padding(top = topContentPadding, bottom = 104.dp + navBarPadding),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            BoxWithConstraints(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .padding(horizontal = 60.dp, vertical = 12.dp),
                contentAlignment = Alignment.Center
            ) {
                val posterAspect = 0.67f
                val cardWidth = minOf(maxWidth, 280.dp, maxHeight * posterAspect).coerceAtLeast(1.dp)
                val cardHeight = cardWidth / posterAspect
                Box(
                    Modifier
                        .width(cardWidth)
                        .height(cardHeight)
                        .background(brush, RoundedCornerShape(22.dp))
                )
            }
            Spacer(Modifier.height(10.dp))
            Box(Modifier.width(160.dp).height(28.dp).background(brush, RoundedCornerShape(8.dp)))
            Spacer(Modifier.height(14.dp))
            Box(Modifier.width(180.dp).height(12.dp).background(brush, RoundedCornerShape(6.dp)))
            Spacer(Modifier.height(14.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(7.dp), verticalAlignment = Alignment.CenterVertically) {
                repeat(5) { i ->
                    val w = if (i == 2) 16.dp else if (i == 1 || i == 3) 8.dp else 6.dp
                    Box(Modifier.width(w).height(6.dp).background(brush, RoundedCornerShape(3.dp)))
                }
            }
        }
    }
}

@Composable
private fun DiscoveryTabChip(
    tab: SearchDiscoveryTab,
    selected: Boolean,
    onClick: () -> Unit
) {
    // 选中胶囊与当前主题背景反色（浅色黑底白字、深色白底黑字），与 iOS 搜索页「推荐」标签一致。
    Surface(
        modifier = Modifier.selectable(
            selected = selected,
            onClick = onClick
        ),
        color = if (selected) {
            MaterialTheme.colorScheme.inverseSurface
        } else {
            MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.72f)
        },
        contentColor = if (selected) {
            MaterialTheme.colorScheme.inverseOnSurface
        } else {
            MaterialTheme.colorScheme.onSurface
        },
        shape = MaterialTheme.shapes.extraLarge
    ) {
        Text(
            text = tab.label(),
            style = MaterialTheme.typography.labelLarge,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp)
        )
    }
}