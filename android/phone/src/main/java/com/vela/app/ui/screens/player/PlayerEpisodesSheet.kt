package com.vela.app.ui.screens.player

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import com.vela.app.ui.components.common.VelaModalBottomSheet
import com.vela.app.ui.components.common.navigationBarBottomPadding
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.vela.data.model.BaseItemDto
import com.vela.data.repository.MediaRepository
import com.vela.shared.R
import com.vela.shared.util.image.JellyfinPosterImage
import com.vela.shared.util.image.imageTagFor
import com.vela.shared.util.image.rememberImageUrl

/**
 * 播放器独立剧集列表面板（对标 Apple 端 EpisodesPanel）：
 * - 横屏 / 平板：右侧悬浮抽屉，不遮挡左侧主画面；
 * - 竖屏：底部弹窗，便于单手选集。
 *
 * 与点按标题打开的 [PlaybackInfoSheet] 职责分离：这里只展示当前季的纯剧集列表与观看进度，点选即原地切集。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PlayerEpisodesSheet(
    item: BaseItemDto?,
    currentItemId: String?,
    isPortrait: Boolean,
    mediaRepository: MediaRepository,
    onDismiss: () -> Unit,
    onEpisodeSelected: (String) -> Unit
) {
    var episodes by remember(item?.seriesId, item?.seasonId) {
        mutableStateOf<List<BaseItemDto>>(emptyList())
    }
    var loading by remember(item?.seriesId, item?.seasonId) {
        mutableStateOf(true)
    }

    LaunchedEffect(item?.seriesId, item?.seasonId) {
        val seriesId = item?.seriesId?.takeIf { it.isNotBlank() }
        if (seriesId == null || !item.type.equals("Episode", ignoreCase = true)) {
            episodes = emptyList()
            loading = false
            return@LaunchedEffect
        }
        loading = true
        episodes = mediaRepository.getEpisodes(
            seriesId = seriesId,
            seasonId = item.seasonId
        ).getOrNull().orEmpty()
        loading = false
    }

    val colorScheme = MaterialTheme.colorScheme
    if (isPortrait) {
        VelaModalBottomSheet(
            onDismissRequest = onDismiss,
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = colorScheme.surfaceContainerLow,
            contentColor = colorScheme.onSurface
        ) {
            EpisodesPanelContent(
                episodes = episodes,
                loading = loading,
                currentItemId = currentItemId,
                mediaRepository = mediaRepository,
                showCloseButton = false,
                immersiveBottomInset = true,
                onDismiss = onDismiss,
                onEpisodeSelected = onEpisodeSelected,
                modifier = Modifier
                    .fillMaxWidth()
                    .fillMaxHeight(0.66f)
            )
        }
    } else {
        Box(modifier = Modifier.fillMaxSize()) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = 0.42f))
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null,
                        onClick = onDismiss
                    )
            )
            Surface(
                shape = RoundedCornerShape(28.dp),
                color = colorScheme.surfaceContainerLow.copy(alpha = 0.96f),
                contentColor = colorScheme.onSurface,
                border = BorderStroke(1.dp, colorScheme.outlineVariant.copy(alpha = 0.30f)),
                shadowElevation = 16.dp,
                modifier = Modifier
                    .align(Alignment.CenterEnd)
                    .windowInsetsPadding(
                        WindowInsets.safeDrawing.only(
                            WindowInsetsSides.End + WindowInsetsSides.Vertical
                        )
                    )
                    .padding(horizontal = 12.dp, vertical = 10.dp)
                    .widthIn(min = 320.dp, max = 380.dp)
                    .fillMaxHeight()
            ) {
                EpisodesPanelContent(
                    episodes = episodes,
                    loading = loading,
                    currentItemId = currentItemId,
                    mediaRepository = mediaRepository,
                    showCloseButton = true,
                    onDismiss = onDismiss,
                    onEpisodeSelected = onEpisodeSelected,
                    modifier = Modifier.fillMaxSize()
                )
            }
        }
    }
}

@Composable
private fun EpisodesPanelContent(
    episodes: List<BaseItemDto>,
    loading: Boolean,
    currentItemId: String?,
    mediaRepository: MediaRepository,
    showCloseButton: Boolean,
    immersiveBottomInset: Boolean = false,
    onDismiss: () -> Unit,
    onEpisodeSelected: (String) -> Unit,
    modifier: Modifier = Modifier
) {
    val listState = rememberLazyListState()
    LaunchedEffect(episodes, currentItemId) {
        val currentIndex = episodes.indexOfFirst { it.id == currentItemId }
        if (currentIndex >= 0) {
            listState.scrollToItem((currentIndex - 2).coerceAtLeast(0))
        }
    }

    val colorScheme = MaterialTheme.colorScheme
    Column(modifier = modifier) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(start = 18.dp, end = 14.dp, top = 14.dp, bottom = 10.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = stringResource(R.string.player_episodes),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
                color = colorScheme.onSurface,
                modifier = Modifier.weight(1f)
            )
            if (showCloseButton) {
                Surface(
                    onClick = onDismiss,
                    shape = CircleShape,
                    color = colorScheme.surfaceContainerHigh,
                    contentColor = colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(32.dp)
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = Icons.Rounded.Close,
                            contentDescription = stringResource(R.string.player_error_close),
                            modifier = Modifier.size(18.dp)
                        )
                    }
                }
            }
        }

        if (loading) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f),
                contentAlignment = Alignment.Center
            ) {
                CircularProgressIndicator(
                    color = colorScheme.primary,
                    trackColor = colorScheme.surfaceContainerHighest,
                    strokeWidth = 2.5.dp,
                    modifier = Modifier.size(28.dp)
                )
            }
        } else {
            LazyColumn(
                state = listState,
                contentPadding = PaddingValues(
                    start = 12.dp,
                    end = 12.dp,
                    bottom = if (immersiveBottomInset) navigationBarBottomPadding(18.dp) else 18.dp
                ),
                verticalArrangement = Arrangement.spacedBy(6.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
            ) {
                itemsIndexed(
                    items = episodes,
                    key = { index, episode -> episode.id ?: "ep:$index" }
                ) { _, episode ->
                    EpisodeDrawerRow(
                        episode = episode,
                        isCurrent = !currentItemId.isNullOrBlank() && episode.id == currentItemId,
                        mediaRepository = mediaRepository,
                        onClick = {
                            episode.id?.takeIf { it.isNotBlank() }?.let { id ->
                                onDismiss()
                                onEpisodeSelected(id)
                            }
                        }
                    )
                }
            }
        }
    }
}

@Composable
private fun EpisodeDrawerRow(
    episode: BaseItemDto,
    isCurrent: Boolean,
    mediaRepository: MediaRepository,
    onClick: () -> Unit
) {
    val context = LocalContext.current
    val colorScheme = MaterialTheme.colorScheme
    val accent = overlayAccentColor()
    val imageUrl = rememberImageUrl(
        itemId = episode.id,
        imageType = "Primary",
        width = 320,
        quality = 82,
        imageTag = episode.imageTagFor("Primary"),
        mediaRepository = mediaRepository
    )
    val progress = episodeProgressFraction(episode)
    val played = episode.userData?.played == true
    val minutes = episode.runTimeTicks?.takeIf { it > 0L }?.let { ticks ->
        (ticks / 600_000_000L).toInt().coerceAtLeast(1)
    }
    val rowTitle = buildString {
        episode.indexNumber?.let { append("$it. ") }
        append(episode.name?.takeIf { it.isNotBlank() } ?: episode.id.orEmpty())
    }

    Surface(
        onClick = onClick,
        shape = RoundedCornerShape(16.dp),
        color = if (isCurrent) colorScheme.secondaryContainer else Color.Transparent,
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 7.dp)
        ) {
            Box(
                modifier = Modifier
                    .width(108.dp)
                    .aspectRatio(16f / 9f)
                    .clip(RoundedCornerShape(8.dp))
                    .background(colorScheme.surfaceContainerHighest)
            ) {
                JellyfinPosterImage(
                    imageUrl = imageUrl,
                    contentDescription = rowTitle,
                    contentScale = ContentScale.Crop,
                    context = context,
                    modifier = Modifier.fillMaxSize()
                )
                if (progress > 0f) {
                    Box(
                        modifier = Modifier
                            .align(Alignment.BottomStart)
                            .fillMaxWidth()
                            .height(3.dp)
                            .background(Color.Black.copy(alpha = 0.45f))
                    ) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(progress)
                                .fillMaxHeight()
                                .background(accent)
                        )
                    }
                }
            }
            Spacer(Modifier.width(12.dp))
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                Text(
                    text = rowTitle,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = if (isCurrent) FontWeight.SemiBold else FontWeight.Medium,
                    color = if (isCurrent) colorScheme.onSecondaryContainer else colorScheme.onSurface,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis
                )
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    if (isCurrent) {
                        Text(
                            text = stringResource(R.string.player_playlist_now_playing),
                            style = MaterialTheme.typography.bodySmall,
                            fontWeight = FontWeight.Medium,
                            color = accent
                        )
                    }
                    if (minutes != null) {
                        Text(
                            text = stringResource(R.string.player_part_minutes, minutes),
                            style = MaterialTheme.typography.bodySmall,
                            color = if (isCurrent) {
                                colorScheme.onSecondaryContainer.copy(alpha = 0.78f)
                            } else {
                                colorScheme.onSurfaceVariant
                            }
                        )
                    }
                    if (played && !isCurrent) {
                        Icon(
                            imageVector = Icons.Rounded.CheckCircle,
                            contentDescription = null,
                            tint = colorScheme.onSurfaceVariant,
                            modifier = Modifier.size(14.dp)
                        )
                    }
                }
            }
        }
    }
}

private fun episodeProgressFraction(episode: BaseItemDto): Float {
    val userData = episode.userData ?: return 0f
    if (userData.played == true) return 0f
    val pct = userData.playedPercentage
    if (pct != null && pct > 0.0) {
        return (pct / 100.0).toFloat().coerceIn(0f, 1f)
    }
    val runtime = episode.runTimeTicks ?: return 0f
    val pos = userData.playbackPositionTicks ?: return 0f
    if (runtime <= 0L || pos <= 0L) return 0f
    return (pos.toFloat() / runtime.toFloat()).coerceIn(0f, 1f)
}
