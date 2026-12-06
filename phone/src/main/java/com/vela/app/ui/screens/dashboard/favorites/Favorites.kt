package com.vela.app.ui.screens.dashboard.favorites

import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.FavoriteBorder
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.LargeTopAppBar
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.app.ui.screens.auth.ServerSwitchViewModel
import com.vela.app.ui.screens.dashboard.home.LibraryItemCard
import com.vela.app.ui.screens.dashboard.home.ServerQuickMenuButton
import com.vela.app.ui.screens.dashboard.media.ContentType
import com.vela.data.model.BaseItemDto
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.shared.R
import com.vela.shared.ui.components.common.VelaSectionHeader
import com.vela.shared.ui.components.common.excludeBottom
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal const val FAVORITES_VIEW_ALL_PARENT_ID = "__favorites__"

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Favorites(
    onItemClick: (BaseItemDto) -> Unit = {},
    onNavigateToViewAll: (ContentType, String?, String) -> Unit = { _, _, _ -> },
    onProfileClick: () -> Unit = {},
    onNavigateToDownloads: () -> Unit = {},
    onAddServer: () -> Unit = {}
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(context.applicationContext as android.app.Application)
    }
    val guardPrivateServer = rememberPrivateServerGuard()
    val listState = rememberLazyListState()
    val scrollBehavior = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()

    val sessionSnapshot by authRepository.observeActiveSession()
        .collectAsState(initial = authRepository.getActiveSessionSnapshot())
    val serverTypeRaw = sessionSnapshot.serverType
    var profileImageUrl by remember(sessionSnapshot.activeServerId) { mutableStateOf<String?>(null) }
    LaunchedEffect(sessionSnapshot.activeServerId) {
        val url = withContext(Dispatchers.IO) { mediaRepository.getUserProfileImageUrl() }
        if (!url.isNullOrBlank()) profileImageUrl = url
    }

    var favorites by remember { mutableStateOf<List<BaseItemDto>>(emptyList()) }
    var isLoading by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }
    var refreshKey by remember { mutableIntStateOf(0) }

    LaunchedEffect(refreshKey, sessionSnapshot.activeServerId) {
        isLoading = true
        error = null
        val result = withContext(Dispatchers.IO) { mediaRepository.getFavoriteItems() }
        result.fold(
            onSuccess = { queryResult ->
                favorites = queryResult.items.orEmpty()
                isLoading = false
            },
            onFailure = { throwable ->
                favorites = emptyList()
                error = throwable.message ?: context.getString(R.string.favorites_load_failed)
                isLoading = false
            }
        )
    }

    val movies = remember(favorites) { favorites.filter { it.type == "Movie" } }
    val shows = remember(favorites) { favorites.filter { it.type == "Series" } }
    val episodes = remember(favorites) { favorites.filter { it.type == "Episode" } }

    val moviesTitle = stringResource(R.string.movies)
    val showsTitle = stringResource(R.string.search_results_shows)
    val episodesTitle = stringResource(R.string.search_results_episodes)

    Scaffold(
        modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            LargeTopAppBar(
                title = {
                    Text(
                        text = stringResource(R.string.favorites),
                        fontWeight = FontWeight.Bold
                    )
                },
                actions = {
                    ServerQuickMenuButton(
                        imageUrl = profileImageUrl,
                        serverTypeRaw = serverTypeRaw,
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
                        onNavigateToDownloads = onNavigateToDownloads,
                        onAddServer = onAddServer,
                        onOpenAccountOverview = onProfileClick,
                        modifier = Modifier.padding(end = 10.dp)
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
                    FavoritesLoadingSkeleton()
                }

                error != null -> {
                    Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center
                    ) {
                        Column(
                            modifier = Modifier.padding(horizontal = 28.dp),
                            horizontalAlignment = Alignment.CenterHorizontally
                        ) {
                            Text(
                                text = stringResource(R.string.favorites_load_failed),
                                style = MaterialTheme.typography.titleMedium,
                                fontWeight = FontWeight.SemiBold,
                                color = MaterialTheme.colorScheme.onSurface,
                                textAlign = TextAlign.Center
                            )
                            Text(
                                text = error ?: stringResource(R.string.favorites_unknown_error),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                textAlign = TextAlign.Center,
                                modifier = Modifier.padding(top = 8.dp)
                            )
                            Button(
                                onClick = { refreshKey++ },
                                modifier = Modifier.padding(top = 20.dp)
                            ) {
                                Text(text = stringResource(R.string.try_again))
                            }
                        }
                    }
                }

                favorites.isEmpty() -> {
                    Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center
                    ) {
                        Column(
                            modifier = Modifier.padding(horizontal = 28.dp),
                            horizontalAlignment = Alignment.CenterHorizontally
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.FavoriteBorder,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f),
                                modifier = Modifier.size(60.dp)
                            )
                            Spacer(modifier = Modifier.height(14.dp))
                            Text(
                                text = stringResource(R.string.favorites_empty_title),
                                style = MaterialTheme.typography.titleMedium,
                                fontWeight = FontWeight.Medium,
                                color = MaterialTheme.colorScheme.onSurface
                            )
                            Text(
                                text = stringResource(R.string.favorites_empty_message),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                textAlign = TextAlign.Center,
                                modifier = Modifier.padding(top = 6.dp)
                            )
                        }
                    }
                }

                else -> {
                    LazyColumn(
                        state = listState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(top = 4.dp, bottom = 112.dp),
                        verticalArrangement = Arrangement.spacedBy(16.dp)
                    ) {
                        if (movies.isNotEmpty()) {
                            item(key = "section_movies") {
                                FavoriteSection(
                                    title = moviesTitle,
                                    items = movies,
                                    mediaRepository = mediaRepository,
                                    isEpisodes = false,
                                    onViewAllClick = {
                                        onNavigateToViewAll(ContentType.MOVIES, FAVORITES_VIEW_ALL_PARENT_ID, moviesTitle)
                                    },
                                    onItemClick = onItemClick
                                )
                            }
                        }

                        if (shows.isNotEmpty()) {
                            item(key = "section_shows") {
                                FavoriteSection(
                                    title = showsTitle,
                                    items = shows,
                                    mediaRepository = mediaRepository,
                                    isEpisodes = false,
                                    onViewAllClick = {
                                        onNavigateToViewAll(ContentType.SERIES, FAVORITES_VIEW_ALL_PARENT_ID, showsTitle)
                                    },
                                    onItemClick = onItemClick
                                )
                            }
                        }

                        if (episodes.isNotEmpty()) {
                            item(key = "section_episodes") {
                                FavoriteSection(
                                    title = episodesTitle,
                                    items = episodes,
                                    mediaRepository = mediaRepository,
                                    isEpisodes = true,
                                    onViewAllClick = {
                                        onNavigateToViewAll(ContentType.EPISODES, FAVORITES_VIEW_ALL_PARENT_ID, episodesTitle)
                                    },
                                    onItemClick = onItemClick
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun FavoriteSection(
    title: String,
    items: List<BaseItemDto>,
    mediaRepository: MediaRepository,
    isEpisodes: Boolean,
    onViewAllClick: () -> Unit,
    onItemClick: (BaseItemDto) -> Unit
) {
    Column(modifier = Modifier.fillMaxWidth()) {
        VelaSectionHeader(
            title = title,
            actionContentDescription = stringResource(R.string.dashboard_view_all),
            countBadge = items.size,
            onActionClick = onViewAllClick
        )

        LazyRow(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 6.dp)
        ) {
            itemsIndexed(
                items = items,
                key = { index, item ->
                    "${item.id ?: "${item.name}_${item.type}_${item.indexNumber ?: index}"}_$index"
                }
            ) { _, item ->
                LibraryItemCard(
                    item = item,
                    mediaRepository = mediaRepository,
                    disableImageEnhancers = isEpisodes,
                    watchedFeedStyle = isEpisodes,
                    onClick = { if (item.id != null) onItemClick(item) }
                )
            }
        }
    }
}

@Composable
private fun FavoritesLoadingSkeleton() {
    val transition = rememberInfiniteTransition(label = "favorites_skeleton")
    val shimmer by transition.animateFloat(
        initialValue = 0.35f,
        targetValue = 0.75f,
        animationSpec = infiniteRepeatable(
            animation = tween(950),
            repeatMode = RepeatMode.Reverse
        ),
        label = "favorites_skeleton_alpha"
    )
    val baseColor = MaterialTheme.colorScheme.surfaceContainerHigh

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(top = 8.dp, bottom = 112.dp),
        verticalArrangement = Arrangement.spacedBy(24.dp)
    ) {
        items(3) {
            Column {
                Box(
                    modifier = Modifier
                        .padding(horizontal = 16.dp)
                        .fillMaxWidth(0.35f)
                        .height(22.dp)
                        .clip(RoundedCornerShape(7.dp))
                        .background(baseColor.copy(alpha = shimmer))
                )
                Spacer(modifier = Modifier.height(10.dp))
                LazyRow(
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    items(4) {
                        Column(modifier = Modifier.width(112.dp)) {
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .aspectRatio(0.68f)
                                    .clip(RoundedCornerShape(16.dp))
                                    .background(baseColor.copy(alpha = shimmer))
                            )
                            Spacer(modifier = Modifier.height(8.dp))
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth(0.85f)
                                    .height(12.dp)
                                    .clip(RoundedCornerShape(6.dp))
                                    .background(baseColor.copy(alpha = shimmer * 0.85f))
                            )
                        }
                    }
                }
            }
        }
    }
}
