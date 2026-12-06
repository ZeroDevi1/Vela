package com.vela.app.ui.screens.dashboard.search

import com.vela.data.peach.PeachSuggestion
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Dns
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.runtime.mutableStateOf
import androidx.lifecycle.viewmodel.compose.viewModel
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.app.ui.screens.auth.ServerSwitchViewModel
import com.vela.shared.ui.components.common.velaPressScale
import androidx.compose.material3.InputChipDefaults
import androidx.compose.material3.InputChip
import androidx.compose.material3.AssistChip
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.rounded.AllInclusive
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SearchBarDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.SoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.hilt.lifecycle.viewmodel.compose.hiltViewModel
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.vela.shared.R
import com.vela.shared.util.image.disableEmbyPosterEnhancers
import com.vela.data.model.BaseItemDto
import com.vela.data.model.SearchMediaType
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import coil3.imageLoader
import coil3.request.*
import kotlinx.coroutines.delay
import java.util.concurrent.ConcurrentHashMap

private object SearchBurstImagePrefetcher {
    private val prefetchedPrimary = ConcurrentHashMap.newKeySet<String>()

    fun clear() {
        prefetchedPrimary.clear()
    }

    suspend fun preload(
        items: List<BaseItemDto>,
        mediaRepository: com.vela.data.repository.MediaRepository,
        context: android.content.Context,
        enableImageEnhancers: Boolean
    ) {
        if (items.isEmpty()) return
        val imageLoader = context.imageLoader
        val distinctItems = items.asSequence()
            .filter { !it.id.isNullOrBlank() }
            .distinctBy { it.id }
            .toList()
            .take(36)

        suspend fun enqueuePrimary(item: BaseItemDto) {
            val itemId = item.id ?: return
            if (!prefetchedPrimary.add(itemId)) return

            val itemEnhancersEnabled = if (item.type.equals("Episode", ignoreCase = true)) {
                false
            } else {
                enableImageEnhancers
            }

            val primaryUrl = mediaRepository.getImageUrlString(
                itemId = itemId,
                imageType = "Primary",
                width = 300,
                height = 450,
                quality = 80,
                enableImageEnhancers = itemEnhancersEnabled
            )

            if (!primaryUrl.isNullOrBlank()) {
                imageLoader.enqueue(
                    ImageRequest.Builder(context)
                        .data(primaryUrl)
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

        distinctItems.take(10).forEach { item ->
            enqueuePrimary(item)
        }

        if (distinctItems.size > 10) {
            delay(200)
            distinctItems.drop(10).forEach { item ->
                enqueuePrimary(item)
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SearchContainer(
    onNavigateToDetail: (BaseItemDto) -> Unit = {},
    onNavigateToSearchCategory: (SearchMediaType, String, String) -> Unit = { _, _, _ -> },
    onCancel: () -> Unit = {},
    onAddServer: () -> Unit = {},
    viewModel: SearchViewModel = hiltViewModel()
) {
    var multiSource by androidx.compose.runtime.saveable.rememberSaveable { androidx.compose.runtime.mutableStateOf(false) }
    if (multiSource) {
        com.vela.app.ui.screens.catalog.CatalogNavigationHost(onNavigateToDetail) { openCatalog ->
            FederatedSearchScreen(onNavigateToDetail, onBack = { multiSource = false }, onCatalog = openCatalog)
        }
        return
    }
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()
    val searchQuery by viewModel.searchQuery.collectAsStateWithLifecycle()
    val selectedDiscoveryTab by viewModel.selectedDiscoveryTab.collectAsStateWithLifecycle()
    val selectedSearchTypes by viewModel.selectedSearchTypes.collectAsStateWithLifecycle()

    val context = LocalContext.current
    val authRepository = remember(context) { AuthRepositoryProvider.getInstance(context) }
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(context.applicationContext as android.app.Application)
    }
    val guardPrivateServer = rememberPrivateServerGuard()
    var serverMenuExpanded by remember { mutableStateOf(false) }
    val sessionSnapshot by authRepository.observeActiveSession().collectAsStateWithLifecycle(
        initialValue = authRepository.getActiveSessionSnapshot()
    )
    val activeServerId = sessionSnapshot.activeServerId
    val serverTitle = remember(sessionSnapshot.savedServers, sessionSnapshot.activeServerId, sessionSnapshot.serverName) {
        sessionSnapshot.savedServers.firstOrNull { it.id == sessionSnapshot.activeServerId }?.displayName()
            ?: sessionSnapshot.serverName
    } ?: stringResource(R.string.search)
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val disablePosterEnhancers = disableEmbyPosterEnhancers()
    val focusRequester = remember { FocusRequester() }
    val keyboardController = LocalSoftwareKeyboardController.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val isSearchActive = searchQuery.isNotEmpty()
    val hasSearchResults = remember(
        uiState.movieResults,
        uiState.showResults,
        uiState.episodeResults,
        uiState.seerrMovieResults,
        uiState.seerrShowResults
    ) {
        uiState.movieResults.isNotEmpty() ||
            uiState.showResults.isNotEmpty() ||
            uiState.episodeResults.isNotEmpty() ||
            uiState.seerrMovieResults.isNotEmpty() ||
            uiState.seerrShowResults.isNotEmpty()
    }
    val moviesTitle = stringResource(R.string.movies)
    val showsTitle = stringResource(R.string.search_results_shows)
    val episodesTitle = stringResource(R.string.search_results_episodes)
    val burstPrefetchItems = remember(
        isSearchActive,
        uiState.movieResults,
        uiState.showResults,
        uiState.episodeResults
    ) {
        if (isSearchActive) {
            buildList {
                addAll(uiState.movieResults.take(12))
                addAll(uiState.showResults.take(12))
                addAll(uiState.episodeResults.take(12))
            }.filter { it.id != null && !it.name.isNullOrBlank() }
                .distinctBy { it.id }
        } else {
            emptyList()
        }
    }

    LaunchedEffect(disablePosterEnhancers) {
        SearchBurstImagePrefetcher.clear()
    }

    LaunchedEffect(activeServerId) {
        viewModel.refreshSeerrConnectionState(activeServerId)
    }

    DisposableEffect(lifecycleOwner, activeServerId) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                viewModel.refreshSeerrConnectionState(activeServerId)
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(burstPrefetchItems.hashCode(), disablePosterEnhancers) {
        if (burstPrefetchItems.isEmpty()) return@LaunchedEffect
        SearchBurstImagePrefetcher.preload(
            items = burstPrefetchItems,
            mediaRepository = mediaRepository,
            context = context,
            enableImageEnhancers = !disablePosterEnhancers
        )
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(MaterialTheme.colorScheme.background)
    ) {
        if (isSearchActive) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .statusBarsPadding()
                    .padding(top = 172.dp)
            ) {
                if (uiState.isSearching) {
                    SearchResultsViewSkeleton()
                } else if (hasSearchResults) {
                    SearchResultsView(
                        uiState = uiState,
                        onItemClick = onNavigateToDetail,
                        onCategoryClick = { type ->
                            val query = searchQuery.trim()
                            if (query.isNotEmpty()) {
                                val title = when (type) {
                                    SearchMediaType.MOVIE -> moviesTitle
                                    SearchMediaType.SERIES -> showsTitle
                                    SearchMediaType.EPISODE -> episodesTitle
                                }
                                onNavigateToSearchCategory(type, query, title)
                            }
                        },
                        modifier = Modifier.fillMaxSize()
                    )
                } else {
                    Box(
                        modifier = Modifier.fillMaxSize(),
                        contentAlignment = Alignment.Center
                    ) {
                        EmptySearchState(
                            message = uiState.error ?: stringResource(R.string.search_no_results)
                        )
                    }
                }
            }
        } else {
            val showSeerrDiscovery = selectedDiscoveryTab.seerrCategory != null && uiState.isSeerrConnected &&
                (uiState.seerrDiscoveryLoading || uiState.seerrDiscoveryItems.isNotEmpty())
            ImmersiveSection(
                movies = if (showSeerrDiscovery) uiState.seerrDiscoveryItems else uiState.suggestions,
                isLoading = if (showSeerrDiscovery) uiState.seerrDiscoveryLoading else uiState.SuggestionsLoading,
                onItemClick = { item ->
                    onNavigateToDetail(item.withJellyfinNavigationId())
                },
                modifier = Modifier.fillMaxSize(),
                discoveryTabs = if (uiState.isSeerrConnected) SearchDiscoveryTab.entries.toList() else listOf(SearchDiscoveryTab.SUGGESTIONS),
                selectedDiscoveryTab = selectedDiscoveryTab,
                onDiscoveryTabClick = viewModel::selectDiscoveryTab,
                discoveryTabsTopPadding = 128.dp
            )
        }

        Column(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(top = 8.dp)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    text = serverTitle,
                    style = MaterialTheme.typography.headlineMedium,
                    fontWeight = FontWeight.Bold,
                    color = MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
                Row(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Surface(
                        onClick = { multiSource = true },
                        shape = CircleShape,
                        color = MaterialTheme.colorScheme.surfaceContainerLowest,
                        tonalElevation = 2.dp,
                        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)),
                        modifier = Modifier.size(40.dp)
                    ) {
                        Box(contentAlignment = Alignment.Center) {
                            Icon(
                                imageVector = Icons.Rounded.AllInclusive,
                                contentDescription = stringResource(R.string.catalog_source_title),
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(20.dp)
                            )
                        }
                    }

                    Box {
                        val switcherInteraction = remember { MutableInteractionSource() }
                        Surface(
                            onClick = { serverMenuExpanded = true },
                            interactionSource = switcherInteraction,
                            shape = CircleShape,
                            color = MaterialTheme.colorScheme.surfaceContainerLowest,
                            tonalElevation = 2.dp,
                            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)),
                            modifier = Modifier
                                .size(40.dp)
                                .velaPressScale(switcherInteraction, pressedScale = 0.92f)
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Icon(
                                    imageVector = Icons.Rounded.Dns,
                                    contentDescription = stringResource(R.string.home_menu_switch_server),
                                    tint = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.size(20.dp)
                                )
                            }
                        }

                        DropdownMenu(
                            expanded = serverMenuExpanded,
                            onDismissRequest = { serverMenuExpanded = false },
                            shape = RoundedCornerShape(22.dp),
                            containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
                        ) {
                            if (sessionSnapshot.savedServers.isNotEmpty()) {
                                Text(
                                    text = stringResource(R.string.home_menu_switch_server),
                                    style = MaterialTheme.typography.labelMedium,
                                    fontWeight = FontWeight.SemiBold,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp)
                                )
                            }
                            sessionSnapshot.savedServers.forEach { server ->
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
                                        serverMenuExpanded = false
                                        if (!isCurrent) {
                                            guardPrivateServer(server) {
                                                serverSwitchViewModel.switchServer(
                                                    serverId = server.id,
                                                    activeServerId = activeServerId
                                                )
                                            }
                                        }
                                    }
                                )
                            }
                            if (sessionSnapshot.savedServers.isNotEmpty()) {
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
                                    serverMenuExpanded = false
                                    onAddServer()
                                }
                            )
                        }
                    }
                }
            }

            Spacer(modifier = Modifier.height(8.dp))

            SearchBar(
                query = searchQuery,
                onQueryChange = viewModel::updateSearchQuery,
                onCancel = {
                    if (searchQuery.isNotEmpty()) {
                        viewModel.updateSearchQuery("")
                        keyboardController?.hide()
                    } else {
                        onCancel()
                    }
                },
                showCancel = isSearchActive,
                onSearch = viewModel::executeSearch,
                focusRequester = focusRequester,
                keyboardController = keyboardController,
                modifier = Modifier.padding(horizontal = 16.dp)
            )

            if (isSearchActive && uiState.isPeach) {
                PeachSuggestionChips(
                    suggestions = uiState.peachSuggestions,
                    onSuggestion = { suggestion ->
                        val itemId = suggestion.itemId
                        if (itemId != null) {
                            onNavigateToDetail(
                                BaseItemDto(
                                    id = itemId,
                                    name = suggestion.value,
                                    type = if (suggestion.kind == "asset") "Movie" else "Person"
                                )
                            )
                        } else {
                            viewModel.searchFor(suggestion.value)
                        }
                    },
                    modifier = Modifier.padding(top = 8.dp)
                )
            } else if (!isSearchActive && uiState.isPeach && uiState.peachHistory.isNotEmpty()) {
                PeachHistoryChips(
                    history = uiState.peachHistory,
                    onSearch = viewModel::searchFor,
                    onRemove = viewModel::forgetPeachSearch,
                    modifier = Modifier.padding(top = 8.dp)
                )
            } else if (isSearchActive) {
                SearchTypeChips(
                    selectedTypes = selectedSearchTypes,
                    onToggle = viewModel::toggleSearchType,
                    modifier = Modifier.padding(start = 16.dp, top = 8.dp, end = 16.dp)
                )
            }
        }
    }
}

@Composable
private fun SearchTypeChips(
    selectedTypes: Set<SearchMediaType>,
    onToggle: (SearchMediaType) -> Unit,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        SearchMediaType.entries.forEach { type ->
            val selected = type in selectedTypes
            FilterChip(
                selected = selected,
                onClick = { onToggle(type) },
                label = { Text(type.label()) },
                leadingIcon = if (selected) {
                    {
                        Icon(
                            imageVector = Icons.Default.Check,
                            contentDescription = null,
                            modifier = Modifier.size(FilterChipDefaults.IconSize)
                        )
                    }
                } else {
                    null
                }
            )
        }
    }
}

@Composable
private fun SearchMediaType.label(): String = when (this) {
    SearchMediaType.MOVIE -> stringResource(R.string.movies)
    SearchMediaType.SERIES -> stringResource(R.string.search_results_shows)
    SearchMediaType.EPISODE -> stringResource(R.string.search_results_episodes)
}

private fun BaseItemDto.withJellyfinNavigationId(): BaseItemDto {
    val jellyfinMediaId = providerIds?.get("jellyfin")?.takeIf { it.isNotBlank() } ?: return this
    return copy(id = jellyfinMediaId)
}

@Composable
fun SearchDiscoveryTab.label(): String = when (this) {
    SearchDiscoveryTab.SUGGESTIONS -> stringResource(R.string.suggestions)
    SearchDiscoveryTab.TRENDING -> stringResource(R.string.search_discover_trending)
    SearchDiscoveryTab.POPULAR_MOVIES -> stringResource(R.string.search_discover_popular_movies)
    SearchDiscoveryTab.POPULAR_SHOWS -> stringResource(R.string.search_discover_popular_shows)
    SearchDiscoveryTab.UPCOMING_MOVIES -> stringResource(R.string.search_discover_upcoming_movies)
    SearchDiscoveryTab.UPCOMING_SHOWS -> stringResource(R.string.search_discover_upcoming_shows)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SearchBar(
    query: String,
    onQueryChange: (String) -> Unit,
    onCancel: () -> Unit,
    showCancel: Boolean = false,
    onSearch: () -> Unit,
    focusRequester: FocusRequester,
    keyboardController: SoftwareKeyboardController?,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        // M3 InputField 固定单行并把 IME 动作声明为 Search；容器使用半透明表面色以融合推荐背景。
        SearchBarDefaults.InputField(
            query = query,
            onQueryChange = onQueryChange,
            onSearch = {
                keyboardController?.hide()
                onSearch()
            },
            expanded = false,
            onExpandedChange = {},
            placeholder = { Text(stringResource(R.string.search_hint_unified)) },
            leadingIcon = {
                Icon(
                    imageVector = Icons.Default.Search,
                    contentDescription = null
                )
            },
            trailingIcon = if (query.isNotEmpty()) {
                {
                    IconButton(onClick = { onQueryChange("") }) {
                        Icon(
                            imageVector = Icons.Default.Close,
                            contentDescription = stringResource(R.string.clear_search)
                        )
                    }
                }
            } else {
                null
            },
            colors = SearchBarDefaults.inputFieldColors(
                focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.88f),
                unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.72f)
            ),
            modifier = Modifier
                .weight(1f)
                .focusRequester(focusRequester)
        )

        if (showCancel) {
            TextButton(onClick = onCancel) {
                Text(text = stringResource(R.string.cancel))
            }
        }
    }
}

@Composable
private fun PeachSuggestionChips(
    suggestions: List<PeachSuggestion>,
    onSuggestion: (PeachSuggestion) -> Unit,
    modifier: Modifier = Modifier
) {
    LazyRow(
        modifier = modifier.fillMaxWidth(),
        contentPadding = PaddingValues(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        items(suggestions, key = { "${it.kind}:${it.entityId ?: it.assetId ?: it.value}" }) { suggestion ->
            AssistChip(
                onClick = { onSuggestion(suggestion) },
                label = {
                    Text(
                        listOfNotNull(suggestion.groupLabel, suggestion.value).joinToString(" · "),
                        maxLines = 1
                    )
                }
            )
        }
    }
}

@Composable
private fun PeachHistoryChips(
    history: List<String>,
    onSearch: (String) -> Unit,
    onRemove: (String) -> Unit,
    modifier: Modifier = Modifier
) {
    LazyRow(
        modifier = modifier.fillMaxWidth(),
        contentPadding = PaddingValues(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        items(history, key = { it }) { query ->
            InputChip(
                selected = false,
                onClick = { onSearch(query) },
                label = { Text(query, maxLines = 1) },
                trailingIcon = {
                    Icon(
                        imageVector = Icons.Default.Close,
                        contentDescription = stringResource(R.string.peach_remove),
                        modifier = Modifier
                            .size(InputChipDefaults.IconSize)
                            .clickable { onRemove(query) }
                    )
                }
            )
        }
    }
}
