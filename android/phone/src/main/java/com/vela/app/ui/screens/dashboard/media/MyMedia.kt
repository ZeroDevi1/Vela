package com.vela.app.ui.screens.dashboard.media

import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.CheckCircleOutline
import androidx.compose.material.icons.rounded.Dns
import androidx.compose.material.icons.rounded.EmojiEvents
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Movie
import androidx.compose.material.icons.rounded.Tv
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LargeTopAppBar
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import coil3.compose.AsyncImage
import coil3.request.CachePolicy
import coil3.request.ImageRequest
import coil3.request.crossfade
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.app.ui.screens.auth.ServerSwitchViewModel
import com.vela.data.model.BaseItemDto
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.shared.R
import com.vela.shared.ui.components.common.excludeBottom
import com.vela.shared.ui.components.common.velaPressScale
import com.vela.shared.util.image.disableEmbyPosterEnhancers
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private data class MyMediaDiscoverEntry(
    val feed: DiscoverFeed,
    val labelRes: Int,
    val icon: ImageVector,
    val iconTint: @Composable () -> Color
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MyMedia(
    onLibraryClick: (ContentType, String?, String) -> Unit = { _, _, _ -> },
    onDiscoverFeedClick: (String) -> Unit = {},
    onAddServer: () -> Unit = {}
) {
    var libraryViews by remember { mutableStateOf<List<BaseItemDto>>(emptyList()) }
    var isLoading by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }

    val context = LocalContext.current
    val appContext = remember(context) { context.applicationContext }
    val mediaRepository = remember(appContext) { MediaRepositoryProvider.getInstance(appContext) }
    val authRepository = remember(appContext) { AuthRepositoryProvider.getInstance(appContext) }
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(appContext as android.app.Application)
    }
    val guardPrivateServer = rememberPrivateServerGuard()
    val sessionSnapshot by authRepository.observeActiveSession()
        .collectAsStateWithLifecycle(initialValue = authRepository.getActiveSessionSnapshot())
    val gridState = rememberLazyGridState()
    val coroutineScope = rememberCoroutineScope()
    val libraryImageUrls = remember { mutableStateMapOf<String, String?>() }
    val disablePosterEnhancers = disableEmbyPosterEnhancers()
    val scrollBehavior = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()

    val libraryCountText = if (libraryViews.isNotEmpty()) {
        pluralStringResource(
            R.plurals.my_media_libraries_available,
            libraryViews.size,
            libraryViews.size
        )
    } else {
        null
    }

    val discoverEntries = remember {
        listOf(
            MyMediaDiscoverEntry(
                feed = DiscoverFeed.RECOMMENDATIONS,
                labelRes = R.string.my_media_for_you,
                icon = Icons.Rounded.AutoAwesome,
                iconTint = { Color(0xFFF5B400) }
            ),
            MyMediaDiscoverEntry(
                feed = DiscoverFeed.WATCHED,
                labelRes = R.string.my_media_watched,
                icon = Icons.Rounded.CheckCircleOutline,
                iconTint = { MaterialTheme.colorScheme.primary }
            ),
            MyMediaDiscoverEntry(
                feed = DiscoverFeed.AWARDS,
                labelRes = R.string.my_media_awards,
                icon = Icons.Rounded.EmojiEvents,
                iconTint = { Color(0xFFFF8A3D) }
            )
        )
    }

    suspend fun loadLibraries() {
        isLoading = libraryViews.isEmpty()
        error = null
        try {
            val result = withContext(Dispatchers.IO) { mediaRepository.getUserViews() }
            result.fold(
                onSuccess = { queryResult ->
                    val validViews = queryResult.items?.filter {
                        it.id != null &&
                            !it.name.isNullOrBlank() &&
                            it.collectionType != "playlists" &&
                            it.collectionType != "livetv" &&
                            it.collectionType != "folders" &&
                            (it.type == "CollectionFolder" || it.type == "Folder")
                    } ?: emptyList()

                    libraryViews = validViews
                    isLoading = false
                    error = null
                },
                onFailure = { throwable ->
                    error = throwable.message ?: context.getString(R.string.my_media_load_error)
                    isLoading = false
                }
            )
        } catch (e: Exception) {
            error = e.message ?: context.getString(R.string.my_media_unknown_error)
            isLoading = false
        }
    }

    val activeImageServerKey by mediaRepository.imageServerKey.collectAsStateWithLifecycle()

    LaunchedEffect(sessionSnapshot.activeServerId, sessionSnapshot.serverUrl, disablePosterEnhancers) {
        libraryImageUrls.clear()
        loadLibraries()
    }

    LaunchedEffect(sessionSnapshot.activeServerId, sessionSnapshot.serverUrl, activeImageServerKey, libraryViews, disablePosterEnhancers) {
        val idsToLoad = libraryViews
            .mapNotNull { it.id }
            .filterNot { libraryImageUrls.containsKey(it) }

        if (idsToLoad.isEmpty()) return@LaunchedEffect

        // 先走零协程同步快路径瞬间解析全部封面 URL，仅在冷启动未命中或切服瞬态时回退异步 IO。
        val unresolved = ArrayList<String>()
        for (itemId in idsToLoad) {
            val fastUrl = mediaRepository.getImageUrlStringFast(
                itemId = itemId,
                width = 600,
                height = 500,
                quality = 90,
                enableImageEnhancers = !disablePosterEnhancers
            )
            if (fastUrl != null) {
                libraryImageUrls[itemId] = fastUrl
            } else {
                unresolved.add(itemId)
            }
        }
        if (unresolved.isNotEmpty()) {
            val resolved = withContext(Dispatchers.IO) {
                unresolved.associateWith { itemId ->
                    runCatching {
                        mediaRepository.getImageUrlString(
                            itemId = itemId,
                            width = 600,
                            height = 500,
                            quality = 90,
                            enableImageEnhancers = !disablePosterEnhancers
                        )
                    }.getOrNull()
                }
            }
            resolved.forEach { (id, url) -> libraryImageUrls[id] = url }
        }
    }

    Scaffold(
        modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            LargeTopAppBar(
                title = {
                    Column {
                        Text(
                            text = stringResource(R.string.my_media),
                            fontWeight = FontWeight.Bold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                        if (!libraryCountText.isNullOrBlank() && scrollBehavior.state.collapsedFraction < 0.5f) {
                            Text(
                                text = libraryCountText,
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                maxLines = 1
                            )
                        }
                    }
                },
                actions = {
                    MyMediaServerSwitcherAction(
                        savedServers = sessionSnapshot.savedServers,
                        activeServerId = sessionSnapshot.activeServerId,
                        onSelectServer = { server ->
                            guardPrivateServer(server) {
                                serverSwitchViewModel.switchServer(
                                    serverId = server.id,
                                    activeServerId = sessionSnapshot.activeServerId
                                )
                            }
                        },
                        onAddServer = onAddServer
                    )
                },
                scrollBehavior = scrollBehavior,
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainer
                )
            )
        }
    ) { innerPadding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding.excludeBottom())
        ) {
            when {
                isLoading -> {
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(2),
                        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = 112.dp),
                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                        verticalArrangement = Arrangement.spacedBy(20.dp),
                        modifier = Modifier.fillMaxSize()
                    ) {
                        item(span = { GridItemSpan(maxLineSpan) }) {
                            DiscoverEntryChipRow(
                                entries = discoverEntries,
                                onEntryClick = { entry -> onDiscoverFeedClick(entry.feed.name) }
                            )
                        }
                        items(6) { index ->
                            LibraryCardSkeleton(animationDelay = index * 100)
                        }
                    }
                }

                error != null -> {
                    Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            modifier = Modifier.padding(32.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.ErrorOutline,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.error,
                                modifier = Modifier.size(48.dp)
                            )
                            Spacer(modifier = Modifier.height(16.dp))
                            Text(
                                text = stringResource(R.string.my_media_load_error),
                                style = MaterialTheme.typography.titleMedium,
                                fontWeight = FontWeight.SemiBold,
                                color = MaterialTheme.colorScheme.onSurface,
                                textAlign = TextAlign.Center
                            )
                            Text(
                                text = error ?: stringResource(R.string.my_media_unknown_error),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                textAlign = TextAlign.Center,
                                modifier = Modifier.padding(top = 8.dp)
                            )
                            Button(
                                onClick = { coroutineScope.launch { loadLibraries() } },
                                modifier = Modifier.padding(top = 20.dp)
                            ) {
                                Text(stringResource(R.string.try_again))
                            }
                        }
                    }
                }

                libraryViews.isEmpty() -> {
                    Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            modifier = Modifier.padding(32.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.VideoLibrary,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f),
                                modifier = Modifier.size(60.dp)
                            )
                            Spacer(modifier = Modifier.height(14.dp))
                            Text(
                                text = stringResource(R.string.my_media_empty_title),
                                style = MaterialTheme.typography.titleMedium,
                                color = MaterialTheme.colorScheme.onSurface
                            )
                            Text(
                                text = stringResource(R.string.my_media_empty_message),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                textAlign = TextAlign.Center,
                                modifier = Modifier.padding(top = 4.dp)
                            )
                        }
                    }
                }

                else -> {
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(2),
                        state = gridState,
                        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 112.dp),
                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                        verticalArrangement = Arrangement.spacedBy(20.dp),
                        modifier = Modifier.fillMaxSize()
                    ) {
                        item(
                            key = "discover_entries",
                            span = { GridItemSpan(maxLineSpan) }
                        ) {
                            DiscoverEntryChipRow(
                                entries = discoverEntries,
                                onEntryClick = { entry -> onDiscoverFeedClick(entry.feed.name) }
                            )
                        }

                        itemsIndexed(
                            items = libraryViews,
                            key = { index, library ->
                                "${library.id ?: "${library.name.orEmpty()}_${library.collectionType.orEmpty()}"}_$index"
                            }
                        ) { _, library ->
                            VisualLibraryCard(
                                library = library,
                                imageUrl = library.id?.let { id -> libraryImageUrls[id] },
                                onClick = {
                                    val contentType = when (library.collectionType) {
                                        "movies" -> ContentType.MOVIES
                                        "tvshows" -> ContentType.SERIES
                                        "music" -> ContentType.MUSIC
                                        "books" -> ContentType.BOOKS
                                        else -> ContentType.ALL
                                    }
                                    onLibraryClick(
                                        contentType,
                                        library.id,
                                        library.name ?: context.getString(R.string.my_media_library_fallback)
                                    )
                                }
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun MyMediaServerSwitcherAction(
    savedServers: List<com.vela.data.repository.AuthRepository.SavedServer>,
    activeServerId: String?,
    onSelectServer: (com.vela.data.repository.AuthRepository.SavedServer) -> Unit,
    onAddServer: () -> Unit
) {
    var expanded by remember { mutableStateOf(false) }
    val interactionSource = remember { MutableInteractionSource() }
    val activeServerName = remember(savedServers, activeServerId) {
        savedServers.firstOrNull { it.id == activeServerId }?.displayName()
    }

    Box(modifier = Modifier.padding(end = 10.dp)) {
        Surface(
            onClick = { expanded = true },
            interactionSource = interactionSource,
            shape = CircleShape,
            color = MaterialTheme.colorScheme.surfaceContainerLowest,
            tonalElevation = 2.dp,
            shadowElevation = 1.dp,
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)),
            modifier = Modifier
                .height(40.dp)
                .velaPressScale(interactionSource, pressedScale = 0.94f)
        ) {
            Row(
                modifier = Modifier.padding(horizontal = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                Icon(
                    imageVector = Icons.Rounded.Dns,
                    contentDescription = stringResource(R.string.home_menu_switch_server),
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(18.dp)
                )
                if (!activeServerName.isNullOrBlank()) {
                    Text(
                        text = activeServerName,
                        style = MaterialTheme.typography.labelLarge,
                        fontWeight = FontWeight.SemiBold,
                        color = MaterialTheme.colorScheme.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.widthIn(max = 104.dp)
                    )
                }
                Icon(
                    imageVector = Icons.Rounded.KeyboardArrowDown,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(16.dp)
                )
            }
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
                text = { Text(stringResource(R.string.home_menu_add_server)) },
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
        }
    }
}

@Composable
private fun DiscoverEntryChipRow(
    entries: List<MyMediaDiscoverEntry>,
    onEntryClick: (MyMediaDiscoverEntry) -> Unit
) {
    LazyRow(
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = 4.dp, bottom = 4.dp)
    ) {
        items(entries, key = { it.feed.name }) { entry ->
            val interactionSource = remember { MutableInteractionSource() }
            Surface(
                onClick = { onEntryClick(entry) },
                interactionSource = interactionSource,
                shape = CircleShape,
                color = MaterialTheme.colorScheme.surfaceContainerLowest,
                tonalElevation = 2.dp,
                shadowElevation = 1.dp,
                border = BorderStroke(
                    width = 1.dp,
                    color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.42f)
                ),
                modifier = Modifier.velaPressScale(interactionSource, pressedScale = 0.94f)
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Icon(
                        imageVector = entry.icon,
                        contentDescription = null,
                        tint = entry.iconTint(),
                        modifier = Modifier.size(18.dp)
                    )
                    Text(
                        text = stringResource(entry.labelRes),
                        style = MaterialTheme.typography.labelLarge,
                        fontWeight = FontWeight.SemiBold,
                        color = MaterialTheme.colorScheme.onSurface,
                        maxLines = 1
                    )
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun VisualLibraryCard(
    library: BaseItemDto,
    imageUrl: String?,
    onClick: () -> Unit
) {
    val context = LocalContext.current
    val interactionSource = remember { MutableInteractionSource() }

    val itemCount = when {
        library.childCount != null && library.childCount!! > 0 -> library.childCount!!
        library.recursiveItemCount != null && library.recursiveItemCount!! > 0 -> library.recursiveItemCount!!
        else -> 0
    }
    val cardShape = RoundedCornerShape(18.dp)
    val imageRequest = remember(context, imageUrl) {
        imageUrl?.takeIf { it.isNotBlank() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .crossfade(false)
                .memoryCachePolicy(CachePolicy.ENABLED)
                .diskCachePolicy(CachePolicy.ENABLED)
                .networkCachePolicy(CachePolicy.ENABLED)
                .build()
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .velaPressScale(interactionSource, pressedScale = 0.96f)
    ) {
        Card(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(1.2f),
            shape = cardShape,
            border = BorderStroke(
                width = 0.75.dp,
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.4f)
            ),
            colors = CardDefaults.cardColors(
                containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
            ),
            elevation = CardDefaults.cardElevation(
                defaultElevation = 2.dp,
                pressedElevation = 4.dp
            ),
            interactionSource = interactionSource,
            onClick = onClick
        ) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .clip(cardShape)
            ) {
                if (imageRequest != null) {
                    AsyncImage(
                        model = imageRequest,
                        contentDescription = library.name,
                        modifier = Modifier.fillMaxSize(),
                        contentScale = ContentScale.Crop
                    )
                } else {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(MaterialTheme.colorScheme.surfaceContainerHigh),
                        contentAlignment = Alignment.Center
                    ) {
                        Icon(
                            imageVector = getLibraryIcon(library.collectionType),
                            contentDescription = null,
                            tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.55f),
                            modifier = Modifier.size(32.dp)
                        )
                    }
                }

                if (itemCount > 0) {
                    Surface(
                        shape = CircleShape,
                        color = Color.Black.copy(alpha = 0.56f),
                        border = BorderStroke(0.5.dp, Color.White.copy(alpha = 0.18f)),
                        modifier = Modifier
                            .align(Alignment.BottomEnd)
                            .padding(8.dp)
                    ) {
                        Text(
                            text = itemCount.toString(),
                            style = MaterialTheme.typography.labelSmall,
                            fontWeight = FontWeight.SemiBold,
                            color = Color.White,
                            modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                        )
                    }
                }
            }
        }

        val libraryName = library.name ?: stringResource(R.string.my_media_library_fallback)
        val subtitle = if (itemCount > 0) {
            pluralStringResource(R.plurals.my_media_items_count, itemCount, itemCount)
        } else {
            getLibraryTypeText(library.collectionType)
        }

        Text(
            text = libraryName,
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            color = MaterialTheme.colorScheme.onSurface,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 8.dp, start = 2.dp, end = 2.dp)
        )
        Text(
            text = subtitle,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 2.dp, start = 2.dp, end = 2.dp)
        )
    }
}

@Composable
private fun LibraryCardSkeleton(
    animationDelay: Int = 0
) {
    val infiniteTransition = rememberInfiniteTransition(label = "shimmer")
    val shimmerAlpha by infiniteTransition.animateFloat(
        initialValue = 0.35f,
        targetValue = 0.75f,
        animationSpec = infiniteRepeatable(
            animation = tween(1100, delayMillis = animationDelay),
            repeatMode = RepeatMode.Reverse
        ),
        label = "shimmerAlpha"
    )
    val baseColor = MaterialTheme.colorScheme.surfaceContainerHigh

    Column(modifier = Modifier.fillMaxWidth()) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(1.2f)
                .clip(RoundedCornerShape(16.dp))
                .background(baseColor.copy(alpha = shimmerAlpha))
        )
        Spacer(modifier = Modifier.height(8.dp))
        Box(
            modifier = Modifier
                .fillMaxWidth(0.65f)
                .height(14.dp)
                .clip(RoundedCornerShape(6.dp))
                .background(baseColor.copy(alpha = shimmerAlpha))
        )
        Spacer(modifier = Modifier.height(5.dp))
        Box(
            modifier = Modifier
                .fillMaxWidth(0.35f)
                .height(11.dp)
                .clip(RoundedCornerShape(4.dp))
                .background(baseColor.copy(alpha = shimmerAlpha * 0.8f))
        )
    }
}

private fun getLibraryIcon(collectionType: String?): ImageVector {
    return when (collectionType?.lowercase()) {
        "movies" -> Icons.Rounded.Movie
        "tvshows" -> Icons.Rounded.Tv
        else -> Icons.Rounded.VideoLibrary
    }
}

@Composable
private fun getLibraryTypeText(collectionType: String?): String {
    return when (collectionType?.lowercase()) {
        "movies" -> stringResource(R.string.movies)
        "tvshows" -> stringResource(R.string.tv_shows)
        else -> stringResource(R.string.my_media_library_type_library)
    }
}
