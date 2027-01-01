package com.vela.app.ui.screens.dashboard.media

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.vela.app.cache.PageSnapshotCache
import com.vela.app.ui.screens.dashboard.favorites.FAVORITES_VIEW_ALL_PARENT_ID
import com.vela.data.model.AwardMode
import com.vela.data.model.BaseItemDto
import com.vela.data.model.QueryResult
import com.vela.data.model.SeerrItemIds
import com.vela.data.repository.AwardsRepositoryProvider
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.data.repository.SeerrRepository
import com.vela.shared.playback.UserDataRefreshSignals
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal const val RESUME_VIEW_ALL_PARENT_ID = "__resume__"
internal const val NEXT_UP_VIEW_ALL_PARENT_ID = "__next_up__"

private val FirstPageSerializer = QueryResult.serializer(BaseItemDto.serializer())

/** 进程内记住的管理员身份：再次进入媒体库时菜单立即可用，后台请求结果到达后再校正。 */
@Volatile
private var cachedAdministrator: Pair<String, Boolean>? = null

@HiltViewModel
class ViewAllViewModel @Inject constructor(
    @param:ApplicationContext private val context: Context
) : ViewModel() {

    private lateinit var mediaRepository: MediaRepository
    private val seerrRepository = SeerrRepository(context)
    private val awardsRepository = AwardsRepositoryProvider.getInstance(context)
    private val authRepository = com.vela.data.repository.AuthRepositoryProvider.getInstance(context)

    private val _uiState = MutableStateFlow(ViewAllUiState())
    val uiState: StateFlow<ViewAllUiState> = _uiState.asStateFlow()

    private val _items = MutableStateFlow<List<BaseItemDto>>(emptyList())
    val items: StateFlow<List<BaseItemDto>> = _items.asStateFlow()

    private var nextOffset = 0
    private val pageSize = 60
    private var totalItems = 0
    private var hasMorePages = true
    private var currentRequestKey: String? = null
    private var loadJob: Job? = null
    /** 正在用网络结果校正快照第一页；期间不翻页，否则会取消校正请求并从错误的页码续翻。 */
    private var revalidatingSnapshot = false
    private var ensureJob: Job? = null
    private var adminJob: Job? = null
    @Volatile
    private var loadGeneration = 0
    private var folderStack: List<LibraryFolderNav> = emptyList()
    private var drilledGenre: LibraryGenreNav? = null
    private var activeSearchTerm: String? = null
    private var activeTag: String? = null
    private val sortMemory by lazy {
        context.getSharedPreferences("vela_library_sort", Context.MODE_PRIVATE)
    }

    private fun repository(): MediaRepository {
        if (!::mediaRepository.isInitialized) {
            mediaRepository = MediaRepositoryProvider.getInstance(context)
        }
        return mediaRepository
    }

    fun ensureItemsLoaded(
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null,
        searchTerm: String? = null,
        tag: String? = null,
        initialSort: String? = null
    ) {
        activeSearchTerm = searchTerm?.takeIf { it.isNotBlank() }
        activeTag = tag?.takeIf { it.isNotBlank() }
        val requestKey = requestKey(contentType, parentId, genreId)
        val alreadyLoaded = currentRequestKey == requestKey &&
            (_items.value.isNotEmpty() || _uiState.value.recommendationSections.isNotEmpty())
        if (alreadyLoaded || (currentRequestKey == requestKey && (ensureJob?.isActive == true || loadJob?.isActive == true))) {
            return
        }
        if (currentRequestKey != requestKey) {
            loadGeneration++
            loadJob?.cancel()
            revalidatingSnapshot = false
        }
        currentRequestKey = requestKey
        ensureJob?.cancel()
        // 管理员身份只影响长按菜单，和列表请求并行，不能挡在首屏前面多等一次往返。
        val serverId = authRepository.getActiveSessionSnapshot().activeServerId
        adminJob?.cancel()
        _uiState.value = _uiState.value.copy(isAdministrator = cachedAdministrator?.takeIf { it.first == serverId }?.second == true)
        adminJob = viewModelScope.launch {
            if (serverId == null) return@launch
            val isAdmin = withContext(Dispatchers.IO) {
                repository().getCurrentUser().getOrNull()?.policy?.isAdministrator
            } ?: return@launch
            if (serverId != authRepository.getActiveSessionSnapshot().activeServerId) return@launch
            cachedAdministrator = serverId to isAdmin
            _uiState.value = _uiState.value.copy(isAdministrator = isAdmin)
        }
        ensureJob = viewModelScope.launch {
            val overrideSort = initialSort?.let(::matchedLibrarySortBy)
            if (overrideSort != null) {
                // 临时排序只影响这次浏览：不读也不写库排序偏好，用户在页内改排序后照常保存。
                _uiState.value = _uiState.value.copy(sortBy = overrideSort, sortOrder = "Descending")
            } else {
                loadLibrarySortPreferences(parentId)
            }
            loadItems(contentType, parentId, refresh = true, genreId = genreId)
        }
    }

    fun refreshIfPopulated(
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null
    ) {
        if (_items.value.isEmpty() && _uiState.value.recommendationSections.isEmpty()) {
            return
        }
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun setBrowseTab(
        tab: LibraryBrowseTab,
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null
    ) {
        if (_uiState.value.browseTab == tab) return
        folderStack = emptyList()
        drilledGenre = null
        _uiState.value = _uiState.value.copy(
            browseTab = tab,
            folderTitle = null,
            canGoBackInFolder = false
        )
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun openFolder(
        folder: BaseItemDto,
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null
    ) {
        val folderId = folder.id?.takeIf { it.isNotBlank() } ?: return
        folderStack = folderStack + LibraryFolderNav(folderId, folder.name.orEmpty())
        _uiState.value = _uiState.value.copy(
            folderTitle = folder.name,
            canGoBackInFolder = true,
            browseTab = LibraryBrowseTab.FOLDERS
        )
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun openGenre(
        genre: BaseItemDto,
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null
    ) {
        val id = genre.id?.takeIf { it.isNotBlank() } ?: return
        drilledGenre = LibraryGenreNav(id, genre.name.orEmpty())
        _uiState.value = _uiState.value.copy(
            folderTitle = genre.name,
            canGoBackInFolder = true,
            browseTab = LibraryBrowseTab.GENRES
        )
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun popBrowseLevel(
        contentType: ContentType,
        parentId: String? = null,
        genreId: String? = null
    ): Boolean {
        return when {
            folderStack.isNotEmpty() -> {
                folderStack = folderStack.dropLast(1)
                _uiState.value = _uiState.value.copy(
                    folderTitle = folderStack.lastOrNull()?.name,
                    canGoBackInFolder = folderStack.isNotEmpty() || drilledGenre != null
                )
                loadItems(contentType, parentId, refresh = true, genreId = genreId)
                true
            }
            drilledGenre != null -> {
                drilledGenre = null
                _uiState.value = _uiState.value.copy(
                    folderTitle = null,
                    canGoBackInFolder = false
                )
                loadItems(contentType, parentId, refresh = true, genreId = genreId)
                true
            }
            else -> false
        }
    }

    fun loadItems(
        contentType: ContentType,
        parentId: String? = null,
        refresh: Boolean = false,
        genreId: String? = null
    ) {
        currentRequestKey = requestKey(contentType, parentId, genreId)

        if (refresh) {
            nextOffset = 0
            hasMorePages = true
        }

        if (!refresh && (!hasMorePages || loadJob?.isActive == true)) return

        loadJob?.cancel()
        val generation = ++loadGeneration
        val offset = nextOffset
        loadJob = viewModelScope.launch {
            val snapshotKey = if (refresh) firstPageSnapshotKey(contentType, parentId, genreId) else null
            // 首屏先用上次的快照秒开，网络结果回来后再覆盖；快照命中时静默刷新，不显示下拉刷新圈。
            var showingSnapshot = false
            if (snapshotKey != null && _items.value.isEmpty()) {
                PageSnapshotCache.read(context, snapshotKey, FirstPageSerializer)?.let { snapshot ->
                    if (generation != loadGeneration) return@launch
                    val rawItems = snapshot.value.items.orEmpty()
                    val cachedItems = filterGenres(rawItems, _uiState.value)
                    if (cachedItems.isNotEmpty()) {
                        _items.value = cachedItems
                        nextOffset = rawItems.size
                        totalItems = snapshot.value.totalRecordCount ?: nextOffset
                        showingSnapshot = true
                        revalidatingSnapshot = true
                    }
                }
            }
            val showRefresh = refresh && _items.value.isNotEmpty() && !showingSnapshot
            _uiState.value = _uiState.value.copy(
                isLoading = !showRefresh && !showingSnapshot,
                isRefreshing = showRefresh,
                totalItems = if (showingSnapshot) totalItems else _uiState.value.totalItems,
                error = null
            )
            try {

            try {
                val repo = repository()
                withContext(Dispatchers.IO) {
                    val selectedGenres = _uiState.value.selectedGenres
                        .toList()
                        .sorted()
                        .joinToString("|")
                        .ifBlank { null }
                    val selectedGenreIds = drilledGenre?.id ?: genreId?.takeIf { it.isNotBlank() }
                    val isWatchedRequest = parentId == WATCHED_VIEW_ALL_PARENT_ID
                    val isFavoritesRequest = parentId == FAVORITES_VIEW_ALL_PARENT_ID
                    val browseTab = _uiState.value.browseTab
                    var result = loadQuery(
                        repo = repo,
                        contentType = contentType,
                        parentId = parentId,
                        selectedGenres = selectedGenres,
                        selectedGenreIds = selectedGenreIds,
                        isWatchedRequest = isWatchedRequest,
                        isFavoritesRequest = isFavoritesRequest,
                        browseTab = browseTab,
                        offset = offset
                    )
                    if (generation != loadGeneration) return@withContext
                    if (
                        result.isFailure &&
                        isUnsupportedLibrarySort(result.exceptionOrNull()) &&
                        _uiState.value.sortBy != "DateCreated" &&
                        browseTab.supportsSort()
                    ) {
                        _uiState.value = _uiState.value.copy(
                            sortBy = "DateCreated",
                            sortOrder = "Descending"
                        )
                        result = loadQuery(
                            repo = repo,
                            contentType = contentType,
                            parentId = parentId,
                            selectedGenres = selectedGenres,
                            selectedGenreIds = selectedGenreIds,
                            isWatchedRequest = isWatchedRequest,
                            isFavoritesRequest = isFavoritesRequest,
                            browseTab = browseTab,
                            offset = offset
                        )
                    }

                    result.fold(
                        onSuccess = { queryResult ->
                            if (generation != loadGeneration) return@withContext
                            val rawItems = queryResult.items.orEmpty()
                            val newItems = filterGenres(rawItems, _uiState.value)
                            val next = offset + rawItems.size
                            val total = queryResult.totalRecordCount ?: next
                            val pagingTab = browseTab.supportsSort() ||
                                (browseTab == LibraryBrowseTab.GENRES && drilledGenre != null)
                            val more = rawItems.isNotEmpty() && !isWatchedRequest &&
                                contentType != ContentType.AWARD &&
                                browseTab != LibraryBrowseTab.RECOMMENDED &&
                                pagingTab &&
                                next < total

                            if (snapshotKey != null && newItems.isNotEmpty()) {
                                PageSnapshotCache.write(
                                    context,
                                    snapshotKey,
                                    queryResult,
                                    FirstPageSerializer
                                )
                            }
                            withContext(Dispatchers.Main) {
                                if (generation != loadGeneration) return@withContext
                                if (refresh) {
                                    // 与快照相同则不替换，避免网格无意义地整体重组。
                                    if (_items.value != newItems) _items.value = newItems
                                } else {
                                    _items.value = _items.value + newItems
                                }
                                nextOffset = next
                                totalItems = total
                                hasMorePages = more
                                _uiState.value = _uiState.value.copy(
                                    isLoading = false,
                                    isRefreshing = false,
                                    totalItems = totalItems,
                                    hasMorePages = hasMorePages
                                )
                            }
                        },
                        onFailure = { exception ->
                            if (exception.isCancellation()) throw exception
                            withContext(Dispatchers.Main) {
                                if (generation != loadGeneration) return@withContext
                                if (showingSnapshot) {
                                    // 弱网/离线：保留快照，不覆盖成错误页。快照即第一页，翻页从第二页继续。
                                    hasMorePages = nextOffset < totalItems
                                    _uiState.value = _uiState.value.copy(
                                        isLoading = false,
                                        isRefreshing = false,
                                        hasMorePages = hasMorePages
                                    )
                                } else {
                                    _uiState.value = _uiState.value.copy(
                                        isLoading = false,
                                        isRefreshing = false,
                                        error = exception.message ?: "Unknown error occurred"
                                    )
                                }
                            }
                        }
                    )
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                if (generation != loadGeneration) return@launch
                if (showingSnapshot) hasMorePages = nextOffset < totalItems
                _uiState.value = _uiState.value.copy(
                    isLoading = false,
                    isRefreshing = false,
                    error = if (showingSnapshot) null else e.message ?: "Unknown error occurred"
                )
            }
            } finally {
                if (generation == loadGeneration) revalidatingSnapshot = false
            }
        }
    }

    /**
     * 第一页快照的键：服务器、账号与决定结果内容的全部条件（类型、库、文件夹/类型钻取、排序、筛选、搜索、标签）。
     * 任一条件不同都视为不同的页，保证快照内容与当前条件一致。
     */
    private fun firstPageSnapshotKey(contentType: ContentType, parentId: String?, genreId: String?): String {
        val session = authRepository.getActiveSessionSnapshot()
        val state = _uiState.value
        return listOf(
            "library-v2",
            session.activeServerId,
            session.username,
            contentType.name,
            parentId,
            genreId,
            state.browseTab.name,
            folderStack.lastOrNull()?.id,
            drilledGenre?.id,
            state.sortBy,
            state.sortOrder,
            state.selectedGenres.sorted().joinToString("|"),
            activeSearchTerm,
            activeTag
        ).joinToString("\u001F") { it.orEmpty() }
    }

    private fun filterGenres(items: List<BaseItemDto>, state: ViewAllUiState): List<BaseItemDto> {
        if (state.selectedGenres.size <= 1 || state.browseTab != LibraryBrowseTab.ITEMS) return items
        return items.filter { it.genres.orEmpty().containsAll(state.selectedGenres) }
    }

    private suspend fun loadQuery(
        repo: MediaRepository,
        contentType: ContentType,
        parentId: String?,
        selectedGenres: String?,
        selectedGenreIds: String?,
        isWatchedRequest: Boolean,
        isFavoritesRequest: Boolean,
        browseTab: LibraryBrowseTab,
        offset: Int
    ): Result<QueryResult<BaseItemDto>> {
        val effectiveParentId = folderStack.lastOrNull()?.id ?: parentId
        val includeTypes = libraryIncludeTypes(contentType)
        return when {
            contentType == ContentType.SEERR_STUDIO -> seerrRepository.getStudios(
                scopeId = authRepository.getActiveSessionSnapshot().activeServerId.orEmpty(),
                studioId = parentId.orEmpty(),
                limit = pageSize,
                startIndex = offset
            )
            contentType == ContentType.SEERR_NETWORK -> seerrRepository.getNetworks(
                scopeId = authRepository.getActiveSessionSnapshot().activeServerId.orEmpty(),
                networkId = parentId.orEmpty(),
                limit = pageSize,
                startIndex = offset
            )
            contentType == ContentType.AWARD -> loadAwardItems(parentId)
            browseTab == LibraryBrowseTab.RECOMMENDED -> loadRecommendations(repo, contentType, parentId)
            browseTab == LibraryBrowseTab.TRAILERS -> repo.getUserItems(
                parentId = parentId,
                includeItemTypes = "Trailer",
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                limit = pageSize,
                startIndex = offset,
                recursive = true,
                fields = LIBRARY_ITEM_FIELDS
            )
            browseTab == LibraryBrowseTab.COLLECTIONS -> repo.getUserItems(
                parentId = parentId,
                includeItemTypes = "BoxSet",
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                limit = pageSize,
                startIndex = offset,
                recursive = true,
                fields = LIBRARY_ITEM_FIELDS
            )
            browseTab == LibraryBrowseTab.GENRES && drilledGenre == null -> {
                repo.getFilteredGenres(
                    parentId = parentId,
                    includeItemTypes = includeTypes
                ).map { genres ->
                    QueryResult(items = genres, totalRecordCount = genres.size, startIndex = 0)
                }
            }
            browseTab == LibraryBrowseTab.FOLDERS -> repo.getUserItems(
                parentId = effectiveParentId,
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                limit = pageSize,
                startIndex = offset,
                recursive = false,
                fields = LIBRARY_ITEM_FIELDS
            )
            parentId == RESUME_VIEW_ALL_PARENT_ID -> repo.getResumeItemsPage(
                limit = pageSize,
                startIndex = offset
            )
            parentId == NEXT_UP_VIEW_ALL_PARENT_ID -> repo.getNextUpItemsPage(
                limit = pageSize,
                startIndex = offset
            )
            isWatchedRequest -> when (contentType) {
                ContentType.MOVIES -> repo.loadWatchedItems("Movie")
                    .map { QueryResult(items = it, totalRecordCount = it.size, startIndex = 0) }
                ContentType.SERIES -> repo.loadWatchedItems("Episode")
                    .mapCatching { repo.loadSeriesForWatchedEpisodes(it).getOrThrow() }
                    .map { QueryResult(items = it, totalRecordCount = it.size, startIndex = 0) }
                ContentType.EPISODES -> repo.loadWatchedItems("Episode")
                    .map { QueryResult(items = it, totalRecordCount = it.size, startIndex = 0) }
                else -> repo.getUserItems(
                    parentId = parentId,
                    includeItemTypes = includeTypes,
                    sortBy = _uiState.value.sortBy,
                    sortOrder = _uiState.value.sortOrder,
                    limit = pageSize,
                    startIndex = offset,
                    recursive = true,
                    fields = LIBRARY_ITEM_FIELDS
                )
            }
            isFavoritesRequest -> repo.getFavoriteItems(includeItemTypes = includeTypes)
            !activeSearchTerm.isNullOrBlank() -> repo.searchItemPage(
                searchTerm = activeSearchTerm!!,
                includeItemTypes = includeTypes,
                limit = pageSize,
                startIndex = offset,
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                genres = selectedGenres
            )
            !activeTag.isNullOrBlank() -> repo.getUserItems(
                parentId = parentId,
                genres = selectedGenres,
                genreIds = selectedGenreIds,
                includeItemTypes = includeTypes,
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                limit = pageSize,
                startIndex = offset,
                recursive = true,
                tags = activeTag,
                fields = LIBRARY_ITEM_FIELDS
            )
            else -> repo.getUserItems(
                parentId = parentId,
                genres = selectedGenres,
                genreIds = selectedGenreIds,
                includeItemTypes = includeTypes,
                sortBy = _uiState.value.sortBy,
                sortOrder = _uiState.value.sortOrder,
                limit = pageSize,
                startIndex = offset,
                recursive = true,
                fields = LIBRARY_ITEM_FIELDS
            )
        }
    }

    private suspend fun loadRecommendations(
        repo: MediaRepository,
        contentType: ContentType,
        parentId: String?
    ): Result<QueryResult<BaseItemDto>> {
        val sections = if (contentType == ContentType.SERIES) {
            repo.getSuggestions(mediaType = "Series", limit = 24)
                .map { items ->
                    listOf(
                        LibraryRecommendationSection(
                            recommendationType = null,
                            baselineName = null,
                            items = items
                        )
                    ).filter { it.items.isNotEmpty() }
                }
        } else {
            repo.getMovieRecommendations(
                parentId = parentId,
                categoryLimit = 8,
                itemLimit = 18
            ).map { rows ->
                rows.map { row ->
                    LibraryRecommendationSection(
                        recommendationType = row.recommendationType,
                        baselineName = row.baselineItemName,
                        items = row.items.orEmpty()
                    )
                }.filter { it.items.isNotEmpty() }
            }.recoverCatching { error ->
                val fallback = repo.getSuggestions(mediaType = "Movie", limit = 24).getOrElse { throw error }
                listOf(
                    LibraryRecommendationSection(
                        recommendationType = null,
                        baselineName = null,
                        items = fallback
                    )
                ).filter { it.items.isNotEmpty() }
            }
        }

        return sections.map { loaded ->
            withContext(Dispatchers.Main) {
                _uiState.value = _uiState.value.copy(recommendationSections = loaded)
            }
            val flat = loaded.flatMap { it.items }.distinctBy { it.id }
            QueryResult(items = flat, totalRecordCount = flat.size, startIndex = 0)
        }
    }

    private fun libraryIncludeTypes(contentType: ContentType): String {
        return when (contentType) {
            ContentType.MOVIES, ContentType.MOVIES_GENRE -> "Movie"
            ContentType.SERIES, ContentType.TVSHOWS_GENRE -> "Series"
            ContentType.EPISODES -> "Episode"
            else -> "Movie,Series"
        }
    }

    private suspend fun loadAwardItems(parentId: String?): Result<QueryResult<BaseItemDto>> {
        val parts = parentId?.split("_").orEmpty()
        val qid = parts.getOrNull(0)?.takeIf { it.isNotBlank() }
            ?: return Result.success(QueryResult(items = emptyList(), totalRecordCount = 0, startIndex = 0))
        val mode = if (parts.getOrNull(1) == AwardMode.NOMINEES.name) AwardMode.NOMINEES else AwardMode.WINNERS
        val refs = awardsRepository.getCategoryRefs(listOf(qid), mode)[qid].orEmpty()
        val items = awardsRepository.hydrate(refs, limit = refs.size).map { title ->
            BaseItemDto(
                id = title.jellyfinMediaId?.takeIf { it.isNotBlank() }
                    ?: SeerrItemIds.detailId(title.tmdbId, title.mediaType),
                name = title.title,
                type = if (title.mediaType == "tv") "Series" else "Movie",
                productionYear = title.productionYear,
                providerIds = mapOf("tmdb" to title.tmdbId),
                imageUrl = title.posterUrl
            )
        }
        return Result.success(QueryResult(items = items, totalRecordCount = items.size, startIndex = 0))
    }

    fun loadMoreItems(contentType: ContentType, parentId: String? = null, genreId: String? = null) {
        if (revalidatingSnapshot) return
        loadItems(contentType, parentId, refresh = false, genreId = genreId)
    }

    private suspend fun loadLibrarySortPreferences(parentId: String?) {
        val memoryKey = librarySortMemoryKey(
            serverId = authRepository.getActiveSessionSnapshot().activeServerId,
            parentId = parentId,
            searchTerm = activeSearchTerm,
            tag = activeTag
        )
        val localSort = memoryKey?.let(::readLocalSort)
        if (localSort != null) {
            _uiState.value = _uiState.value.copy(
                sortBy = localSort.first,
                sortOrder = localSort.second
            )
            return
        }
        val libraryId = parentId?.takeIf {
            it.isNotBlank() &&
                it != WATCHED_VIEW_ALL_PARENT_ID &&
                it != FAVORITES_VIEW_ALL_PARENT_ID
        } ?: return
        val prefs = withContext(Dispatchers.IO) {
            repository().getLibrarySortPreferences(libraryId).getOrNull()
        } ?: return
        val sortBy = prefs.resolvedLibrarySortBy() ?: return
        val sortOrder = prefs.resolvedLibrarySortOrder(_uiState.value.sortOrder)
        _uiState.value = _uiState.value.copy(
            sortBy = sortBy,
            sortOrder = sortOrder
        )
        memoryKey?.let { writeLocalSort(it, sortBy, sortOrder) }
    }

    fun setSort(sortBy: String, sortOrder: String, contentType: ContentType, parentId: String? = null, genreId: String? = null) {
        _uiState.value = _uiState.value.copy(sortBy = sortBy, sortOrder = sortOrder)
        val memoryKey = librarySortMemoryKey(
            serverId = authRepository.getActiveSessionSnapshot().activeServerId,
            parentId = parentId,
            searchTerm = activeSearchTerm,
            tag = activeTag
        )
        memoryKey?.let { writeLocalSort(it, sortBy, sortOrder) }
        viewModelScope.launch {
            parentId
                ?.takeIf { it.isNotBlank() && it != WATCHED_VIEW_ALL_PARENT_ID && it != FAVORITES_VIEW_ALL_PARENT_ID }
                ?.let { libraryId ->
                    withContext(Dispatchers.IO) {
                        repository().saveLibrarySortPreferences(
                            parentId = libraryId,
                            sortBy = sortBy,
                            sortOrder = sortOrder
                        )
                    }
                }
        }
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    private fun readLocalSort(key: String): Pair<String, String>? {
        val sortBy = matchedLibrarySortBy(sortMemory.getString("$key.sortBy", null)) ?: return null
        val sortOrder = librarySortOrder(
            sortMemory.getString("$key.sortOrder", null),
            _uiState.value.sortOrder
        )
        return sortBy to sortOrder
    }

    private fun writeLocalSort(key: String, sortBy: String, sortOrder: String) {
        sortMemory.edit()
            .putString("$key.sortBy", sortBy)
            .putString("$key.sortOrder", sortOrder)
            .apply()
    }

    fun toggleGenreFilter(genre: String, contentType: ContentType, parentId: String? = null, genreId: String? = null) {
        val currentGenres = LinkedHashSet(_uiState.value.selectedGenres)
        if (currentGenres.contains(genre)) {
            currentGenres.remove(genre)
        } else {
            currentGenres.add(genre)
        }
        _uiState.value = _uiState.value.copy(selectedGenres = currentGenres)
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun clearFilters(contentType: ContentType, parentId: String? = null, genreId: String? = null) {
        _uiState.value = _uiState.value.copy(selectedGenres = emptySet())
        loadItems(contentType, parentId, refresh = true, genreId = genreId)
    }

    fun clearActionMessage() {
        _uiState.value = _uiState.value.copy(actionMessage = null)
    }

    fun updateLocalItem(itemId: String, transform: (BaseItemDto) -> BaseItemDto) {
        _items.value = _items.value.map { item ->
            if (item.id == itemId) transform(item) else item
        }
        _uiState.value = _uiState.value.copy(
            recommendationSections = _uiState.value.recommendationSections.map { section ->
                section.copy(
                    items = section.items.map { item ->
                        if (item.id == itemId) transform(item) else item
                    }
                )
            }
        )
    }

    fun removeLocalItem(itemId: String) {
        _items.value = _items.value.filterNot { it.id == itemId }
        _uiState.value = _uiState.value.copy(
            recommendationSections = _uiState.value.recommendationSections.map { section ->
                section.copy(items = section.items.filterNot { it.id == itemId })
            },
            totalItems = (_uiState.value.totalItems - 1).coerceAtLeast(0)
        )
    }

    fun showActionResult(success: Boolean, detail: String? = null) {
        _uiState.value = _uiState.value.copy(
            actionMessage = detail ?: if (success) "ok" else "error"
        )
    }

    fun notifyUserData(itemId: String?, played: Boolean? = null) {
        UserDataRefreshSignals.notifyUserDataChanged(itemId, played)
    }

    private fun requestKey(contentType: ContentType, parentId: String?, genreId: String?): String {
        return listOf(
            authRepository.getActiveSessionSnapshot().activeServerId.orEmpty(),
            contentType.name,
            parentId.orEmpty(),
            genreId.orEmpty(),
            activeSearchTerm.orEmpty(),
            activeTag.orEmpty(),
            _uiState.value.browseTab.name,
            folderStack.lastOrNull()?.id.orEmpty(),
            drilledGenre?.id.orEmpty(),
            _uiState.value.sortBy,
            _uiState.value.sortOrder
        ).joinToString("|")
    }

    private fun isUnsupportedLibrarySort(error: Throwable?): Boolean {
        val message = error?.message.orEmpty()
        return message.contains(": 500") ||
            message.endsWith("500") ||
            message.contains(" 500")
    }

    private fun Throwable.isCancellation(): Boolean {
        var current: Throwable? = this
        while (current != null) {
            if (current is CancellationException) return true
            current = current.cause
        }
        return false
    }
}

data class ViewAllUiState(
    val isLoading: Boolean = false,
    val error: String? = null,
    val sortBy: String = "DateCreated",
    val sortOrder: String = "Descending",
    val selectedGenres: Set<String> = emptySet(),
    val totalItems: Int = 0,
    val hasMorePages: Boolean = true,
    val isRefreshing: Boolean = false,
    val browseTab: LibraryBrowseTab = LibraryBrowseTab.ITEMS,
    val folderTitle: String? = null,
    val canGoBackInFolder: Boolean = false,
    val isAdministrator: Boolean = false,
    val actionMessage: String? = null,
    val recommendationSections: List<LibraryRecommendationSection> = emptyList()
)

enum class ContentType {
    ALL, MUSIC, BOOKS, MOVIES, SERIES, EPISODES, MOVIES_GENRE, TVSHOWS_GENRE, SEERR_STUDIO, SEERR_NETWORK, AWARD
}

fun ContentType.isSeerrCatalog(): Boolean =
    this == ContentType.SEERR_STUDIO || this == ContentType.SEERR_NETWORK

fun ContentType.isLibraryCatalog(): Boolean =
    this == ContentType.ALL ||
        this == ContentType.MOVIES ||
        this == ContentType.SERIES ||
        this == ContentType.EPISODES

fun ContentType.isGenreCatalog(): Boolean =
    this == ContentType.MOVIES_GENRE ||
        this == ContentType.TVSHOWS_GENRE
