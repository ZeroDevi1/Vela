package com.vela.app.ui.screens.detail

import com.vela.app.cache.PageSnapshotCache
import androidx.compose.animation.*
import androidx.compose.animation.core.*
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.shared.R
import com.vela.shared.util.image.JellyfinPosterImage
import com.vela.shared.util.image.imageTagFor
import com.vela.data.model.BatchDownloadCandidate
import com.vela.data.model.BatchDownloadEstimate
import com.vela.data.model.BaseItemDto
import com.vela.data.model.BaseItemPerson
import com.vela.data.model.DownloadStatus
import com.vela.data.model.ItemDownloadState
import com.vela.data.model.MediaStream
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.MediaRepositoryProvider
import kotlinx.coroutines.flow.first
import android.content.res.Configuration
import com.vela.app.ui.activity.PlayerActivity
import com.vela.detail.CodecUtils
import com.vela.shared.ui.components.common.ScreenWrapper
import com.vela.shared.ui.components.common.ShimmerEffect
import com.vela.app.ui.components.common.BackButton
import com.vela.app.cast.CastController
import com.vela.app.ui.screens.cast.CastPlayback
import com.vela.app.ui.screens.cast.loadCastPlaybackData
import com.vela.app.ui.screens.cast.activeCastArtworkUrl
import com.vela.player.preferences.PlayerPreferences
import com.vela.shared.playback.UserDataRefreshSignals
import com.vela.app.ui.components.common.detailContentMaxWidth
import com.vela.app.ui.components.common.isTabletDetailLayout
import com.vela.app.ui.components.common.isTabletLayout
import java.util.Locale
import androidx.media3.common.util.UnstableApi
import androidx.activity.compose.BackHandler
import kotlinx.coroutines.launch

internal val heroOverlayGradient = arrayOf(
    0.0f to Color.Transparent,
    0.62f to Color.Transparent,
    0.78f to Color.Black.copy(alpha = 0.08f),
    0.88f to Color.Black.copy(alpha = 0.18f),
    0.95f to Color.Black.copy(alpha = 0.30f),
    1.0f to Color.Black.copy(alpha = 0.46f)
)

internal fun heroBottomFadeGradient(canvasColor: Color): Array<Pair<Float, Color>> = arrayOf(
    0.0f to Color.Transparent,
    0.12f to Color.Transparent,
    0.34f to canvasColor.copy(alpha = 0.05f),
    0.56f to canvasColor.copy(alpha = 0.16f),
    0.74f to canvasColor.copy(alpha = 0.34f),
    0.88f to canvasColor.copy(alpha = 0.62f),
    0.96f to canvasColor.copy(alpha = 0.86f),
    1.0f to canvasColor
)

// 浅色影院舞台头图：保留上半部通透剧照，仅在圆角舞台底部叠加柔和暗色暗角以衬托白色 ClearLogo。
internal val lightStageHeroOverlayGradient = arrayOf(
    0.0f to Color(0xFF0A0C12).copy(alpha = 0.24f),
    0.20f to Color.Transparent,
    0.48f to Color.Transparent,
    0.70f to Color(0xFF0A0C12).copy(alpha = 0.22f),
    0.88f to Color(0xFF0A0C12).copy(alpha = 0.56f),
    1.0f to Color(0xFF0A0C12).copy(alpha = 0.80f)
)

internal val lightStageHeroBottomFadeGradient = arrayOf(
    0.0f to Color.Transparent,
    0.42f to Color(0xFF0A0C12).copy(alpha = 0.16f),
    0.78f to Color(0xFF0A0C12).copy(alpha = 0.44f),
    1.0f to Color(0xFF0A0C12).copy(alpha = 0.68f)
)

/** 详情页磁盘快照的键：按服务器与账号隔离。 */
private fun detailSnapshotKey(itemId: String, serverId: String?, username: String?): String =
    listOf("detail-v1", serverId, username, itemId).joinToString("\u001F") { it.orEmpty() }

/** 判断 STRM 电影/单集是否尚未入库音视频/字幕流信息，需要详情页后台补齐。 */
private fun BaseItemDto.needsStrmStreamProbe(): Boolean {
    if (!type.equals("Movie", ignoreCase = true) && !type.equals("Episode", ignoreCase = true)) {
        return false
    }
    if (!mediaStreams.isNullOrEmpty()) return false
    val sources = mediaSources.orEmpty()
    if (sources.any { !it.mediaStreams.isNullOrEmpty() }) return false
    val hasStrmIndicator = container.equals("strm", ignoreCase = true) ||
        path.orEmpty().substringBefore('?').endsWith(".strm", ignoreCase = true) ||
        sources.any { source ->
            source.container.equals("strm", ignoreCase = true) ||
                source.path.orEmpty().substringBefore('?').endsWith(".strm", ignoreCase = true) ||
                (source.protocol.equals("Http", ignoreCase = true) && source.isRemote == true)
        }
    return hasStrmIndicator
}

/** 将 PlaybackInfo 探测出的真实流信息合并回详情条目，使音轨/字幕选择器立即可见。 */
private fun mergeStrmPlaybackStreams(
    base: BaseItemDto,
    probedSources: List<com.vela.data.model.MediaSource>
): BaseItemDto {
    if (probedSources.isEmpty()) return base
    val probedById = probedSources.associateBy { it.id.orEmpty().lowercase(Locale.ROOT) }
    val updatedSources = base.mediaSources.orEmpty().mapIndexed { index, existing ->
        val matched = existing.id?.lowercase(Locale.ROOT)?.let(probedById::get)
            ?: probedSources.getOrNull(index)
            ?: return@mapIndexed existing
        val streams = matched.mediaStreams.orEmpty()
        if (streams.isEmpty()) return@mapIndexed existing
        existing.copy(
            container = matched.container?.takeIf { it.isNotBlank() } ?: existing.container,
            runTimeTicks = matched.runTimeTicks?.takeIf { it > 0L } ?: existing.runTimeTicks,
            bitrate = matched.bitrate?.takeIf { it > 0 } ?: existing.bitrate,
            mediaStreams = streams,
            defaultAudioStreamIndex = matched.defaultAudioStreamIndex ?: existing.defaultAudioStreamIndex,
            defaultSubtitleStreamIndex = matched.defaultSubtitleStreamIndex ?: existing.defaultSubtitleStreamIndex
        )
    }
    val primary = probedSources.firstOrNull { !it.mediaStreams.isNullOrEmpty() } ?: return base
    return base.copy(
        container = primary.container?.takeIf { it.isNotBlank() } ?: base.container,
        runTimeTicks = primary.runTimeTicks?.takeIf { it > 0L } ?: base.runTimeTicks,
        mediaStreams = primary.mediaStreams,
        mediaSources = if (updatedSources.isNotEmpty()) updatedSources else base.mediaSources
    )
}

private data class SeasonDetailData(
    val seriesId: String,
    val seasonId: String,
    val seasonName: String?,
    val initialHeroImageUrl: String?,
    val initialLogoImageUrl: String?
)

@UnstableApi
@Composable
fun DetailScreenContainer(
    itemId: String,
    forceMergeVersions: Boolean = false,
    onBackPressed: () -> Unit = {},
    onNavigateToDetail: (String) -> Unit = {},
    onNavigateToPerson: (String) -> Unit = {},
    onNavigateToTag: (String) -> Unit = {}
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val seerrRepository = rememberSeerrRepository(context)
    val playerPreferences = remember { PlayerPreferences(context) }
    val activeServerId by authRepository.getActiveServerId()
        .collectAsState(initial = authRepository.getActiveSessionSnapshot().activeServerId)

    val cachedItem = remember(itemId, activeServerId) {
        DetailPageCache.item(itemId, activeServerId)
    }
    var item by remember(itemId, activeServerId) { mutableStateOf(cachedItem) }
    var isLoading by remember(itemId, activeServerId) { mutableStateOf(cachedItem == null) }
    var error by remember { mutableStateOf<String?>(null) }
    var preferredMediaSourceId by rememberSaveable { mutableStateOf<String?>(null) }
    var playbackStartFromBeginning by remember { mutableStateOf(false) }
    var playbackStartPositionMs by remember { mutableStateOf<Long?>(null) }
    var preferredAudioStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
    var preferredSubtitleStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
    var trackSelectionSyncVersion by rememberSaveable { mutableStateOf(0) }

    // Navigation state
    var currentScreen by remember { mutableStateOf("detail") }
    var seasonDetailData by remember { mutableStateOf<SeasonDetailData?>(null) }
    var episodeDetailId by remember { mutableStateOf<String?>(null) }
    var episodeItem by remember { mutableStateOf<BaseItemDto?>(null) }
    var isEpisodeLoading by remember { mutableStateOf(false) }
    var episodeError by remember { mutableStateOf<String?>(null) }
    var castingDisplay by remember { mutableStateOf(false) }
    var castDisplayItem by remember { mutableStateOf<BaseItemDto?>(null) }
    var castDisplayArtworkUrl by remember { mutableStateOf<String?>(null) }
    var castDisplayStreams by remember { mutableStateOf<List<MediaStream>>(emptyList()) }
    var castDisplayAudioStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
    var castDisplaySubtitleStreamIndex by rememberSaveable { mutableStateOf<Int?>(null) }
    var castTracks by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val castPlaybackState by CastController.playbackState.collectAsState()
    val userDataRefreshEvent by UserDataRefreshSignals.refreshEvent.collectAsState()

    LaunchedEffect(context) {
        CastController.ensureInitialized(context)
    }

    suspend fun castDisplayState(castItemId: String) {
        val activeItem = when {
            castDisplayItem?.id == castItemId -> castDisplayItem
            episodeItem?.id == castItemId -> episodeItem
            item?.id == castItemId -> item
            else -> mediaRepository.getItemById(castItemId).getOrNull()
        }

        val playbackData = loadCastPlaybackData(
            mediaRepository = mediaRepository,
            playerPreferences = playerPreferences,
            itemId = castItemId,
            activeItem = activeItem
        )
        castDisplayItem = playbackData.item
        castDisplayArtworkUrl = playbackData.artworkUrl
        castDisplayStreams = playbackData.streams
        castDisplayAudioStreamIndex = playbackData.selectedAudioStreamIndex
        castDisplaySubtitleStreamIndex = playbackData.selectedSubtitleStreamIndex
    }

    fun localPlayer(targetItemId: String, mediaSourceId: String?, partsOwnerId: String?, partsSourceId: String?) {
        castingDisplay = false
        PlayerActivity.start(
            context = context,
            mediaId = targetItemId,
            startFromBeginning = playbackStartFromBeginning,
            seekPositionMs = playbackStartPositionMs,
            mediaSourceId = mediaSourceId,
            audioStreamIndex = preferredAudioStreamIndex,
            subtitleStreamIndex = preferredSubtitleStreamIndex,
            partsOwnerId = partsOwnerId,
            partsSourceId = partsSourceId
        )
    }

    fun playRemoteTrailer(trailerUrl: String, trailerTitle: String?) {
        val targetTrailerUrl = trailerUrl.takeIf { it.isNotBlank() } ?: return
        PlayerActivity.start(
            context = context,
            mediaId = "remote_trailer_${targetTrailerUrl.hashCode()}",
            remoteUrl = targetTrailerUrl,
            remoteTitle = trailerTitle
        )
    }

    fun openCastingDisplay() {
        if (!castPlaybackState.isConnected) return
        val castItemId = castPlaybackState.currentItemId
            ?: castDisplayItem?.id
        castingDisplay = true
        if (castItemId.isNullOrBlank()) return
        scope.launch {
            castDisplayState(castItemId = castItemId)
        }
    }

    fun updateCastStreams(
        audioStreamIndex: Int?,
        subtitleStreamIndex: Int?
    ) {
        if (castTracks) return
        val castItemId = castPlaybackState.currentItemId ?: castDisplayItem?.id ?: return
        val metadataItem = castDisplayItem

        scope.launch {
            castTracks = true
            try {
                val castResult = CastController.castItem(
                    context = context,
                    mediaRepository = mediaRepository,
                    itemId = castItemId,
                    title = metadataItem?.name ?: castPlaybackState.mediaTitle,
                    subtitle = metadataItem?.seriesName ?: castPlaybackState.mediaSubtitle,
                    itemType = metadataItem?.type,
                    artworkUrl = castPlaybackState.artworkUrl ?: castDisplayArtworkUrl,
                    startPositionMs = castPlaybackState.positionMs,
                    audioStreamIndex = audioStreamIndex,
                    subtitleStreamIndex = subtitleStreamIndex
                )

                if (castResult.isSuccess) {
                    castDisplayAudioStreamIndex = audioStreamIndex
                    castDisplaySubtitleStreamIndex = subtitleStreamIndex
                    playerPreferences.setPreferredAudioStreamIndex(castItemId, audioStreamIndex)
                    playerPreferences.setPreferredSubtitleStreamIndex(
                        castItemId,
                        subtitleStreamIndex
                    )
                }
            } finally {
                castTracks = false
            }
        }
    }

    fun startPlaybackForItem(
        targetItem: BaseItemDto?,
        fallbackItemId: String,
        audioStreamIndex: Int?,
        subtitleStreamIndex: Int?,
        fromStart: Boolean = false,
        startPositionMs: Long? = null,
        mediaSourceId: String? = preferredMediaSourceId,
        partsOwnerId: String? = null,
        // 分段挂在主条目的具体版本上：默认就是本次要播放的版本；从 CD2 等分段卡片启动时由调用方传主条目选中的版本。
        partsSourceId: String? = mediaSourceId
    ) {
        val activeItemId = targetItem?.id?.takeIf { it.isNotBlank() } ?: fallbackItemId
        preferredAudioStreamIndex = audioStreamIndex
        preferredSubtitleStreamIndex = subtitleStreamIndex
        playbackStartFromBeginning = fromStart
        playbackStartPositionMs = when {
            fromStart -> 0L
            startPositionMs != null -> startPositionMs
            else -> null
        }

        scope.launch {
            if (castPlaybackState.isConnected) {
                val castStartPositionMs = when {
                    fromStart -> 0L
                    startPositionMs != null -> startPositionMs
                    else -> (targetItem?.userData?.playbackPositionTicks ?: 0L) / 10_000L
                }
                val artworkUrl = activeCastArtworkUrl(
                    mediaRepository = mediaRepository,
                    item = targetItem,
                    fallbackItemId = activeItemId
                )
                val castResult = CastController.castItem(
                    context = context,
                    mediaRepository = mediaRepository,
                    itemId = activeItemId,
                    title = targetItem?.name,
                    subtitle = targetItem?.seriesName,
                    itemType = targetItem?.type,
                    artworkUrl = artworkUrl,
                    startPositionMs = castStartPositionMs,
                    audioStreamIndex = audioStreamIndex,
                    subtitleStreamIndex = subtitleStreamIndex
                )

                if (castResult.isSuccess) {
                    castDisplayItem = targetItem
                    castDisplayArtworkUrl = artworkUrl
                    castDisplayAudioStreamIndex = audioStreamIndex
                    castDisplaySubtitleStreamIndex = subtitleStreamIndex
                    castingDisplay = true
                    castDisplayState(castItemId = activeItemId)
                } else {
                    localPlayer(activeItemId, mediaSourceId, partsOwnerId, partsSourceId)
                }
            } else {
                localPlayer(activeItemId, mediaSourceId, partsOwnerId, partsSourceId)
            }
        }
    }

    val handleBackNavigation: () -> Unit = {
        when {
            castingDisplay -> {
                castingDisplay = false
            }

            currentScreen == "episode" && seasonDetailData != null -> {
                currentScreen = "season"
            }

            currentScreen == "season" -> {
                currentScreen = "detail"
            }

            else -> onBackPressed()
        }
    }

    fun selectLocalVersion(selectedItemId: String) {
        val selectingEpisode = currentScreen == "episode" && episodeItem != null
        val currentItemId = if (selectingEpisode) episodeItem?.id else item?.id
        if (selectedItemId.isBlank() || selectedItemId == currentItemId) return

        scope.launch {
            if (selectingEpisode) {
                isEpisodeLoading = true
                episodeError = null
            } else {
                isLoading = true
                error = null
            }

            mediaRepository.getItemById(selectedItemId).fold(
                onSuccess = { selectedItem ->
                    if (selectingEpisode) {
                        episodeItem = selectedItem
                        isEpisodeLoading = false
                    } else {
                        item = selectedItem
                        isLoading = false
                    }
                },
                onFailure = { exception ->
                    if (selectingEpisode) {
                        episodeError = exception.message
                        isEpisodeLoading = false
                    } else {
                        error = exception.message
                        isLoading = false
                    }
                }
            )
        }
    }

    fun clearScreens() {
        seasonDetailData = null
        episodeDetailId = null
        episodeItem = null
    }

    fun navigateToSeriesOverview(seriesId: String) {
        val targetSeriesId = seriesId.takeIf { it.isNotBlank() } ?: return
        if (targetSeriesId == item?.id || targetSeriesId == itemId) {
            clearScreens()
            currentScreen = "detail"
            return
        }

        scope.launch {
            isLoading = true
            error = null
            mediaRepository.getItemById(targetSeriesId).fold(
                onSuccess = { seriesItem ->
                    item = seriesItem
                    clearScreens()
                    isLoading = false
                    currentScreen = "detail"
                },
                onFailure = {
                    isLoading = false
                    onNavigateToDetail(targetSeriesId)
                }
            )
        }
    }

    fun openSeasonDetail(
        seriesId: String,
        seasonId: String,
        seasonName: String?,
        heroImageUrl: String?,
        logoImageUrl: String?
    ) {
        seasonDetailData = SeasonDetailData(
            seriesId = seriesId,
            seasonId = seasonId,
            seasonName = seasonName,
            initialHeroImageUrl = heroImageUrl,
            initialLogoImageUrl = logoImageUrl
        )
        currentScreen = "season"
    }

    @Composable
    fun DetailPane(
        activeItem: BaseItemDto?,
        loading: Boolean,
        fallbackItemId: String
    ) {
        ScreenWrapper(isActive = true) {
            if (activeItem != null) {
                DetailScreen(
                    item = activeItem,
                    isLoading = loading,
                    forceMergeVersions = forceMergeVersions,
                    trackSelectionSyncVersion = trackSelectionSyncVersion,
                    onBackPressed = handleBackNavigation,
                    onPlayClick = { audioStreamIndex, subtitleStreamIndex ->
                        startPlaybackForItem(
                            targetItem = activeItem,
                            fallbackItemId = fallbackItemId,
                            audioStreamIndex = audioStreamIndex,
                            subtitleStreamIndex = subtitleStreamIndex
                        )
                    },
                    onPlayFromBeginning = { audioStreamIndex, subtitleStreamIndex ->
                        startPlaybackForItem(
                            targetItem = activeItem,
                            fallbackItemId = fallbackItemId,
                            audioStreamIndex = audioStreamIndex,
                            subtitleStreamIndex = subtitleStreamIndex,
                            fromStart = true
                        )
                    },
                    onPlayAtPosition = { audioStreamIndex, subtitleStreamIndex, positionMs ->
                        startPlaybackForItem(
                            targetItem = activeItem,
                            fallbackItemId = fallbackItemId,
                            audioStreamIndex = audioStreamIndex,
                            subtitleStreamIndex = subtitleStreamIndex,
                            startPositionMs = positionMs
                        )
                    },
                    onRemoteTrailerClick = ::playRemoteTrailer,
                    onPreferredStreamIndexesChanged = { audioStreamIndex, subtitleStreamIndex ->
                        preferredAudioStreamIndex = audioStreamIndex
                        preferredSubtitleStreamIndex = subtitleStreamIndex
                    },
                    onPreferredMediaSourceIdChanged = { sourceId ->
                        preferredMediaSourceId = sourceId
                    },
                    onSimilarItemClick = onNavigateToDetail,
                    onVersionItemSelected = ::selectLocalVersion,
                    onPersonClick = onNavigateToPerson,
                    onTagClick = onNavigateToTag,
                    onCastButtonClick = ::openCastingDisplay,
                    onSeriesOverviewClick = ::navigateToSeriesOverview,
                    onSeasonClick = ::openSeasonDetail,
                    onItemDeleted = handleBackNavigation,
                    onPlayPart = { part ->
                        startPlaybackForItem(
                            targetItem = part,
                            fallbackItemId = part.id?.takeIf { it.isNotBlank() } ?: fallbackItemId,
                            audioStreamIndex = preferredAudioStreamIndex,
                            subtitleStreamIndex = preferredSubtitleStreamIndex,
                            // 选中的版本属于当前详情条目；CD2 等分段是独立条目，带上 CD1 的 MediaSourceId 会让
                            // PlaybackInfo 找不到对应源而无法播放，交给服务器选该分段自己的默认源。
                            mediaSourceId = preferredMediaSourceId.takeIf { part.id == activeItem.id },
                            // 分段卡片只出现在主条目详情页，把主条目带给播放器以取完整分段列表。
                            partsOwnerId = activeItem.id,
                            partsSourceId = preferredMediaSourceId
                        )
                    }
                )
            } else {
                DetailScreenSkeleton(onBackPressed = handleBackNavigation)
            }
        }
    }

    LaunchedEffect(itemId, activeServerId) {
        val snapshotKey = detailSnapshotKey(itemId, activeServerId, authRepository.getActiveSessionSnapshot().username)
        if (item == null) {
            // 内存里没有（进程被回收、冷启动）时用磁盘快照先把页面画出来，网络结果到达后再覆盖。
            PageSnapshotCache.read(context, snapshotKey, BaseItemDto.serializer())?.let { snapshot ->
                if (item == null) {
                    item = snapshot.value
                    isLoading = false
                }
            }
        }
        val hadItem = item != null
        try {
            if (!hadItem) {
                isLoading = true
            }
            error = null

            val result = loadDetailItem(
                itemId = itemId,
                activeServerId = activeServerId,
                mediaRepository = mediaRepository,
                seerrRepository = seerrRepository
            )
            result.fold(
                onSuccess = { fetchedItem ->
                    if (item != fetchedItem) item = fetchedItem
                    DetailPageCache.putItem(itemId, activeServerId, fetchedItem)
                    PageSnapshotCache.write(context, snapshotKey, fetchedItem, BaseItemDto.serializer())
                    isLoading = false
                    // STRM 首次入库尚未探测流信息时，后台静默触发一次 PlaybackInfo 补齐音轨/字幕选择。
                    if (fetchedItem.needsStrmStreamProbe()) {
                        val targetId = fetchedItem.id ?: itemId
                        val probed = mediaRepository.getPlaybackInfo(targetId).getOrNull()?.mediaSources.orEmpty()
                        if (probed.any { !it.mediaStreams.isNullOrEmpty() }) {
                            val current = item ?: fetchedItem
                            if (current.id == fetchedItem.id) {
                                val enriched = mergeStrmPlaybackStreams(current, probed)
                                item = enriched
                                DetailPageCache.putItem(itemId, activeServerId, enriched)
                                PageSnapshotCache.write(context, snapshotKey, enriched, BaseItemDto.serializer())
                            }
                        }
                    }
                },
                onFailure = { exception ->
                    if (!hadItem) {
                        error = exception.message
                    }
                    isLoading = false
                }
            )
        } catch (e: Exception) {
            if (!hadItem) {
                error = e.message
            }
            isLoading = false
        }
    }

    LaunchedEffect(currentScreen, episodeDetailId) {
        val targetEpisodeId = episodeDetailId
        if (currentScreen != "episode" || targetEpisodeId.isNullOrBlank()) {
            return@LaunchedEffect
        }

        try {
            isEpisodeLoading = true
            episodeError = null
            episodeItem = null

            val result = mediaRepository.getItemById(targetEpisodeId)
            result.fold(
                onSuccess = { fetchedEpisode ->
                    episodeItem = fetchedEpisode
                    isEpisodeLoading = false
                    if (fetchedEpisode.needsStrmStreamProbe()) {
                        val targetId = fetchedEpisode.id ?: targetEpisodeId
                        val probed = mediaRepository.getPlaybackInfo(targetId).getOrNull()?.mediaSources.orEmpty()
                        if (probed.any { !it.mediaStreams.isNullOrEmpty() } && episodeItem?.id == fetchedEpisode.id) {
                            episodeItem = mergeStrmPlaybackStreams(episodeItem ?: fetchedEpisode, probed)
                        }
                    }
                },
                onFailure = { exception ->
                    episodeError = exception.message
                    episodeItem = null
                    isEpisodeLoading = false
                }
            )
        } catch (e: Exception) {
            episodeError = e.message
            episodeItem = null
            isEpisodeLoading = false
        }
    }

    LaunchedEffect(userDataRefreshEvent) {
        val refreshEvent = userDataRefreshEvent ?: return@LaunchedEffect
        val refreshedItemId = refreshEvent.itemId ?: return@LaunchedEffect

        if (item?.id == refreshedItemId || itemId == refreshedItemId) {
            mediaRepository.getItemById(refreshedItemId).getOrNull()?.let { refreshedItem ->
                item = refreshedItem
                DetailPageCache.putItem(itemId, activeServerId, refreshedItem)
            }
        }

        if (episodeItem?.id == refreshedItemId || episodeDetailId == refreshedItemId) {
            mediaRepository.getItemById(refreshedItemId).getOrNull()?.let { refreshedEpisode ->
                episodeItem = refreshedEpisode
            }
        }
    }

    LaunchedEffect(castPlaybackState.isConnected, castPlaybackState.isCastingMedia) {
        if (castingDisplay && !castPlaybackState.isConnected) {
            castingDisplay = false
        }
        if (!castPlaybackState.isConnected) {
            castDisplayStreams = emptyList()
            castDisplayItem = null
            castDisplayArtworkUrl = null
            castDisplayAudioStreamIndex = null
            castDisplaySubtitleStreamIndex = null
            castTracks = false
        }
    }

    val interceptSystemBack = castingDisplay ||
        currentScreen == "season" ||
        (currentScreen == "episode" && seasonDetailData != null)

    BackHandler(enabled = interceptSystemBack) {
        handleBackNavigation()
    }

    if (error != null) {
        LaunchedEffect(Unit) {
            onBackPressed()
        }
    } else {
        Box(modifier = Modifier.fillMaxSize()) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(MaterialTheme.colorScheme.background)
            ) {
                DetailPane(
                    activeItem = item,
                    loading = isLoading,
                    fallbackItemId = itemId
                )

                AnimatedVisibility(
                    visible = currentScreen == "season" || currentScreen == "episode",
                    enter = fadeIn(animationSpec = tween(180, easing = FastOutSlowInEasing)),
                    exit = fadeOut(animationSpec = tween(140, easing = FastOutSlowInEasing))
                ) {
                    seasonDetailData?.let { seasonData ->
                        ScreenWrapper(isActive = true) {
                            SeasonDetailScreen(
                                seriesId = seasonData.seriesId,
                                seasonId = seasonData.seasonId,
                                seasonName = seasonData.seasonName,
                                initialHeroImageUrl = seasonData.initialHeroImageUrl,
                                initialLogoImageUrl = seasonData.initialLogoImageUrl,
                                onBackPressed = handleBackNavigation,
                                onEpisodeClick = { episodeId ->
                                    episodeDetailId = episodeId
                                    currentScreen = "episode"
                                },
                                onSeriesOverviewClick = ::navigateToSeriesOverview
                            )
                        }
                    }
                }

                AnimatedVisibility(
                    visible = currentScreen == "episode",
                    enter = fadeIn(animationSpec = tween(180, easing = FastOutSlowInEasing)),
                    exit = fadeOut(animationSpec = tween(140, easing = FastOutSlowInEasing))
                ) {
                    episodeDetailId?.let { episodeId ->
                        when {
                            episodeError != null -> {
                                LaunchedEffect(episodeError) {
                                    if (seasonDetailData != null) {
                                        currentScreen = "season"
                                        episodeError = null
                                    } else {
                                        onBackPressed()
                                    }
                                }
                            }

                            episodeItem != null -> DetailPane(
                                activeItem = episodeItem,
                                loading = isEpisodeLoading,
                                fallbackItemId = episodeId
                            )

                            else -> {
                                DetailScreenSkeleton(onBackPressed = handleBackNavigation)
                            }
                        }
                    }
                }
            }

            if (castingDisplay) {
                CastPlayback(
                    castState = castPlaybackState,
                    streams = castDisplayStreams,
                    fallbackArtworkUrl = castDisplayArtworkUrl,
                    selectedAudioStreamIndex = castDisplayAudioStreamIndex,
                    selectedSubtitleStreamIndex = castDisplaySubtitleStreamIndex,
                    isTrackSelectionUpdating = castTracks,
                    onDismissRequest = { castingDisplay = false },
                    onTogglePlayPause = { CastController.togglePlayPause(context) },
                    onStopCasting = { CastController.stopPlayback(context) },
                    onDisconnect = {
                        CastController.disconnect(context)
                        castingDisplay = false
                    },
                    onSeekTo = { seekPosition -> CastController.seekTo(context, seekPosition) },
                    onTrackSelectionChanged = { audioStreamIndex, subtitleStreamIndex ->
                        updateCastStreams(
                            audioStreamIndex = audioStreamIndex,
                            subtitleStreamIndex = subtitleStreamIndex
                        )
                    }
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DetailScreen(
    item: BaseItemDto,
    isLoading: Boolean = false,
    forceMergeVersions: Boolean = false,
    trackSelectionSyncVersion: Int = 0,
    onBackPressed: () -> Unit = {},
    onPlayClick: (Int?, Int?) -> Unit = { _, _ -> },
    onPlayFromBeginning: (Int?, Int?) -> Unit = { _, _ -> },
    onPlayAtPosition: (Int?, Int?, Long) -> Unit = { _, _, _ -> },
    onRemoteTrailerClick: (String, String?) -> Unit = { _, _ -> },
    onPreferredStreamIndexesChanged: (Int?, Int?) -> Unit = { _, _ -> },
    onPreferredMediaSourceIdChanged: (String?) -> Unit = {},
    onSimilarItemClick: (String) -> Unit = {},
    onVersionItemSelected: (String) -> Unit = {},
    onPersonClick: (String) -> Unit = {},
    onTagClick: (String) -> Unit = {},
    onCastButtonClick: () -> Unit = {},
    onSeriesOverviewClick: (String) -> Unit = {},
    onSeasonClick: (String, String, String?, String?, String?) -> Unit = { _, _, _, _, _ -> },
    onItemDeleted: () -> Unit = {},
    onPlayPart: (BaseItemDto) -> Unit = {}
) {
    DetailContent(
        item = item,
        isLoading = isLoading,
        forceMergeVersions = forceMergeVersions,
        trackSelectionSyncVersion = trackSelectionSyncVersion,
        onBackPressed = onBackPressed,
        onPlayClick = onPlayClick,
        onPlayFromBeginning = onPlayFromBeginning,
        onPlayAtPosition = onPlayAtPosition,
        onRemoteTrailerClick = onRemoteTrailerClick,
        onPreferredStreamIndexesChanged = onPreferredStreamIndexesChanged,
        onPreferredMediaSourceIdChanged = onPreferredMediaSourceIdChanged,
        onSimilarItemClick = onSimilarItemClick,
        onVersionItemSelected = onVersionItemSelected,
        onPersonClick = onPersonClick,
        onTagClick = onTagClick,
        onCastButtonClick = onCastButtonClick,
        onSeriesOverviewClick = onSeriesOverviewClick,
        onSeasonClick = onSeasonClick,
        onItemDeleted = onItemDeleted,
        onPlayPart = onPlayPart
    )
}

internal data class DetailScreenLayoutSpec(
    val heroHeight: Dp,
    val backdropHeight: Dp,
    val headerOffset: Dp,
    val contentTopPadding: Dp,
    val horizontalPadding: Dp,
    val contentMaxWidth: Dp?,
    val logoContainerHeight: Dp,
    val logoBottomSpacing: Dp
)

internal fun detailScreenLayoutSpec(
    isWidescreenLayout: Boolean,
    useTabletBackdropLayout: Boolean,
    screenWidthDp: Dp,
    screenHeightDp: Dp
): DetailScreenLayoutSpec {
    val horizontalPadding = if (isWidescreenLayout) 30.dp else 14.dp

    return DetailScreenLayoutSpec(
        heroHeight = 330.dp,
        backdropHeight = if (useTabletBackdropLayout) screenHeightDp else 330.dp,
        headerOffset = if (useTabletBackdropLayout) 0.dp else (-96).dp,
        contentTopPadding = if (useTabletBackdropLayout) 312.dp else 0.dp,
        horizontalPadding = horizontalPadding,
        contentMaxWidth = detailContentMaxWidth(
            screenWidthDp = screenWidthDp,
            horizontalPadding = horizontalPadding
        ),
        logoContainerHeight = if (isWidescreenLayout) 74.dp else 78.dp,
        logoBottomSpacing = if (isWidescreenLayout) 18.dp else 8.dp
    )
}

internal fun downloadFailure(
    state: ItemDownloadState? = null,
    rawMessage: String? = null
): String {
    state?.storageShortageInfo?.let { storage ->
        val fileSize = storage.fileSizeBytes?.let(::formatStorageBytesForDialog) ?: "Unknown"
        val available = formatStorageBytesForDialog(storage.availableBytes)
        val needed = formatStorageBytesForDialog(storage.neededBytes)
        return buildString {
            appendLine("Not enough storage space on this device.")
            appendLine()
            appendLine("File size: $fileSize")
            appendLine("Available: $available")
            append("Needed: $needed")
        }
    }

    val resolvedMessage = rawMessage?.trim().takeUnless { it.isNullOrBlank() }
        ?: state?.message?.trim().takeUnless { it.isNullOrBlank() }
    return resolvedMessage ?: "Download failed. Please try again."
}

internal fun formatStorageBytesForDialog(bytes: Long): String {
    val value = bytes.coerceAtLeast(0L).toDouble()
    val kb = 1024.0
    val mb = kb * 1024.0
    val gb = mb * 1024.0
    return when {
        value >= gb -> String.format(Locale.US, "%.2f GB", value / gb)
        value >= mb -> String.format(Locale.US, "%.1f MB", value / mb)
        value >= kb -> String.format(Locale.US, "%.1f KB", value / kb)
        else -> "${bytes.coerceAtLeast(0L)} B"
    }
}

internal suspend fun heroImageCandidates(
    item: BaseItemDto,
    mediaRepository: MediaRepository
): List<String> {
    val itemId = item.id ?: return emptyList()
    val seriesId = item.seriesId
    val candidates = mutableListOf<String>()

    fun addCandidate(url: String?) {
        if (!url.isNullOrBlank() && !candidates.contains(url)) {
            candidates.add(url)
        }
    }

    if (item.isSeerDetailItem()) {
        addCandidate(item.backdropImageUrl)
        addCandidate(item.imageUrl)
        return candidates
    }

    if (item.type == "Episode") {
        addCandidate(
            mediaRepository.getBackdropImageUrl(
                itemId = itemId,
                width = 1920,
                height = 1080,
                quality = 100,
                enableImageEnhancers = false,
                imageTag = item.imageTagFor(
                    imageType = "Backdrop",
                    targetItemId = itemId
                )
            ).first()
        )

        addCandidate(
            mediaRepository.getImageUrl(
                itemId = itemId,
                imageType = "Primary",
                width = 1920,
                height = 1080,
                quality = 100,
                enableImageEnhancers = false,
                imageTag = item.imageTagFor(
                    imageType = "Primary",
                    targetItemId = itemId
                )
            ).first()
        )

        addCandidate(
            mediaRepository.getImageUrl(
                itemId = itemId,
                imageType = "Thumb",
                width = 1920,
                height = 1080,
                quality = 100,
                enableImageEnhancers = false,
                imageTag = item.imageTagFor(
                    imageType = "Thumb",
                    targetItemId = itemId
                )
            ).first()
        )

        if (!seriesId.isNullOrBlank()) {
            addCandidate(
                mediaRepository.getBackdropImageUrl(
                    itemId = seriesId,
                    width = 1920,
                    height = 1080,
                    quality = 100,
                    enableImageEnhancers = false,
                    imageTag = item.imageTagFor(
                        imageType = "Backdrop",
                        targetItemId = seriesId
                    )
                ).first()
            )
            addCandidate(
                mediaRepository.getImageUrl(
                    itemId = seriesId,
                    imageType = "Primary",
                    width = 1920,
                    height = 1080,
                    quality = 100,
                    enableImageEnhancers = false,
                    imageTag = item.imageTagFor(
                        imageType = "Primary",
                        targetItemId = seriesId
                    )
                ).first()
            )
        }
    } else {
        addCandidate(
            mediaRepository.getBackdropImageUrl(
                itemId = itemId,
                width = 1200,
                height = 675,
                quality = 95,
                imageTag = item.imageTagFor(
                    imageType = "Backdrop",
                    targetItemId = itemId
                )
            ).first()
        )

        addCandidate(
            mediaRepository.getImageUrl(
                itemId = itemId,
                imageType = "Primary",
                width = 1200,
                height = 675,
                quality = 95,
                imageTag = item.imageTagFor(
                    imageType = "Primary",
                    targetItemId = itemId
                )
            ).first()
        )

    }

    return candidates
}

internal suspend fun logoImage(
    item: BaseItemDto,
    mediaRepository: MediaRepository
): String? {
    if (item.isSeerDetailItem()) return null

    val logoItemId = item.logoItemId() ?: return null
    val logoImageTag = item.imageTagFor(
        imageType = "Logo",
        targetItemId = logoItemId
    ) ?: return mediaRepository.getTmdbLogoUrl(item)

    return mediaRepository.getImageUrl(
        itemId = logoItemId,
        imageType = "Logo",
        width = 1200,
        quality = 95,
        imageTag = logoImageTag
    ).first()
}

internal fun BaseItemDto.logoItemId(): String? {
    return if (type == "Episode") {
        seriesId ?: id
    } else {
        id
    }
}

internal fun BaseItemPerson.isCreditType(expectedType: String): Boolean {
    return type.equals(expectedType, ignoreCase = true) ||
        role.equals(expectedType, ignoreCase = true)
}

internal fun episodeHeaderText(item: BaseItemDto): String? {
    if (item.type != "Episode") return null
    val title = item.name?.takeIf { it.isNotBlank() } ?: "Unknown"
    val season = item.parentIndexNumber
    val episode = item.indexNumber
    return when {
        season != null && episode != null -> "S${season}:E${episode} - $title"
        episode != null -> "Episode $episode - $title"
        else -> title
    }
}


internal data class SeriesSeasonSelectionDialogState(
    val availableBytes: Long,
    val options: List<StorageSelectionOption>,
    val episodesBySeasonId: Map<String, List<BaseItemDto>>
) {
    companion object {
        fun fromEstimate(estimate: BatchDownloadEstimate): SeriesSeasonSelectionDialogState {
            data class SeasonGroupSummary(
                val id: String,
                val title: String,
                val subtitle: String,
                val requiredBytes: Long,
                val seasonNumber: Int?,
                val episodes: List<BaseItemDto>
            )

            val grouped = estimate.candidates
                .filter { !it.item.id.isNullOrBlank() }
                .groupBy { candidate -> seasonGroupKey(candidate.item) }

            val groupedSummaries = grouped.map { (seasonId, candidates) ->
                val orderedCandidates = candidates.sortedWith(
                    compareBy<BatchDownloadCandidate>(
                        { it.item.parentIndexNumber ?: Int.MAX_VALUE },
                        { it.item.indexNumber ?: Int.MAX_VALUE },
                        { it.item.name.orEmpty() }
                    )
                )
                val firstItem = orderedCandidates.first().item
                val seasonNumber = firstItem.parentIndexNumber
                val title = when {
                    !firstItem.seasonName.isNullOrBlank() -> firstItem.seasonName.orEmpty()
                    seasonNumber != null -> "Season $seasonNumber"
                    else -> "Season"
                }

                val episodeCount = orderedCandidates.size
                val requiredBytes = orderedCandidates.sumOf { it.remainingBytes ?: 0L }

                SeasonGroupSummary(
                    id = seasonId,
                    title = title,
                    subtitle = episodeCountLabel(episodeCount),
                    requiredBytes = requiredBytes,
                    seasonNumber = seasonNumber,
                    episodes = orderedCandidates.map { it.item }
                )
            }.sortedWith(
                compareBy<SeasonGroupSummary>({ it.seasonNumber ?: Int.MAX_VALUE }, { it.title })
            )

            return SeriesSeasonSelectionDialogState(
                availableBytes = estimate.availableBytes,
                options = groupedSummaries.map { summary ->
                    StorageSelectionOption(
                        id = summary.id,
                        title = summary.title,
                        subtitle = summary.subtitle,
                        requiredBytes = summary.requiredBytes
                    )
                },
                episodesBySeasonId = groupedSummaries.associate { it.id to it.episodes }
            )
        }
    }
}

internal fun seasonGroupKey(item: BaseItemDto): String {
    return item.seasonId?.takeIf { it.isNotBlank() }
        ?: item.parentId?.takeIf { it.isNotBlank() }
        ?: item.parentIndexNumber?.let { "season_$it" }
        ?: "season_unknown_${item.id.orEmpty()}"
}

internal fun episodeCountLabel(count: Int): String {
    return "$count episode" + if (count == 1) "" else "s"
}

@Preview(showBackground = true, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
fun DetailScreenPreview() {
    MaterialTheme {
        val mockItem = BaseItemDto(
            id = "mock-id",
            name = "Seal Team",
            overview = "After his best friend is killed in a shark attack, Quinn, a lovable " +
                "yet tenacious seal assembles a SEAL TEAM to fight back against a gang of sharks.",
            productionYear = 2021,
            runTimeTicks = 6000000000L, // 1h 40m
            communityRating = 7.6f,
            officialRating = "TV-Y7",
            genres = listOf("Animation", "Family", "Adventure"),
            userData = null,
            people = null,
            studios = null,
            mediaStreams = listOf(
                MediaStream(
                    type = "Video",
                    codec = "h264",
                    width = 1920,
                    height = 1080
                ),
                MediaStream(
                    type = "Audio",
                    codec = "aac",
                    channels = 2,
                    language = "eng"
                )
            )
        )

        DetailContent(
            item = mockItem,
            onBackPressed = {},
            onPlayClick = { _, _ -> }
        )
    }
}

@Composable
fun DetailScreenSkeleton(
    onBackPressed: () -> Unit = {}
) {
    val scheme = MaterialTheme.colorScheme
    val isLightTheme = scheme.background.luminance() > 0.5f
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(scheme.background)
    ) {
        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            verticalArrangement = Arrangement.spacedBy(0.dp)
        ) {
            item {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(330.dp)
                        .then(
                            if (isLightTheme) {
                                Modifier.clip(RoundedCornerShape(bottomStart = 28.dp, bottomEnd = 28.dp))
                            } else {
                                Modifier
                            }
                        )
                ) {
                    ShimmerEffect(
                        modifier = Modifier.fillMaxSize(),
                        cornerRadius = 0f
                    )

                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(
                                Brush.verticalGradient(
                                    colors = listOf(
                                        scheme.background.copy(alpha = if (isLightTheme) 0.05f else 0.3f),
                                        scheme.background.copy(alpha = if (isLightTheme) 0.14f else 0.5f),
                                        scheme.background.copy(alpha = if (isLightTheme) 0.45f else 0.8f),
                                        scheme.background
                                    )
                                )
                            )
                    )

                }
            }

            item {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 14.dp)
                        .then(
                            if (isLightTheme) Modifier.padding(top = 18.dp)
                            else Modifier.offset(y = (-58).dp)
                        )
                ) {
                    ShimmerEffect(
                        modifier = Modifier
                            .fillMaxWidth(0.62f)
                            .height(62.dp),
                        cornerRadius = 10f
                    )

                    Spacer(modifier = Modifier.height(12.dp))

                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        ShimmerEffect(modifier = Modifier
                            .width(56.dp)
                            .height(16.dp), cornerRadius = 8f)
                        ShimmerEffect(modifier = Modifier
                            .width(42.dp)
                            .height(16.dp), cornerRadius = 8f)
                        ShimmerEffect(modifier = Modifier
                            .width(64.dp)
                            .height(16.dp), cornerRadius = 8f)
                        ShimmerEffect(modifier = Modifier
                            .width(50.dp)
                            .height(18.dp), cornerRadius = 8f)
                    }

                    Spacer(modifier = Modifier.height(8.dp))

                    ShimmerEffect(
                        modifier = Modifier
                            .fillMaxWidth(0.78f)
                            .height(14.dp),
                        cornerRadius = 8f
                    )

                    Spacer(modifier = Modifier.height(14.dp))

                    repeat(2) {
                        ShimmerEffect(
                            modifier = Modifier
                                .fillMaxWidth(0.82f)
                                .height(18.dp),
                            cornerRadius = 8f
                        )
                        Spacer(modifier = Modifier.height(8.dp))
                    }

                    ShimmerEffect(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(36.dp),
                        cornerRadius = 18f
                    )

                    Spacer(modifier = Modifier.height(14.dp))

                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        ShimmerEffect(
                            modifier = Modifier
                                .weight(1f)
                                .height(46.dp),
                            cornerRadius = 24f
                        )
                        ShimmerEffect(
                            modifier = Modifier
                                .weight(1f)
                                .height(46.dp),
                            cornerRadius = 24f
                        )
                    }

                    Spacer(modifier = Modifier.height(22.dp))

                    ShimmerEffect(
                        modifier = Modifier
                            .width(110.dp)
                            .height(22.dp),
                        cornerRadius = 10f
                    )
                    Spacer(modifier = Modifier.height(10.dp))
                    repeat(3) {
                        ShimmerEffect(
                            modifier = Modifier
                                .fillMaxWidth(if (it == 2) 0.72f else 1f)
                                .height(14.dp),
                            cornerRadius = 8f
                        )
                        Spacer(modifier = Modifier.height(6.dp))
                    }
                }
            }
        }

        BackButton(
            onClick = onBackPressed,
            modifier = Modifier.align(Alignment.TopStart)
        )
    }
}