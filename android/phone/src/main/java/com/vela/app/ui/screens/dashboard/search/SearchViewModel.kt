package com.vela.app.ui.screens.dashboard.search

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.vela.data.model.BaseItemDto
import com.vela.data.model.SeerrDiscoveryCategory
import com.vela.data.model.SeerrItemIds
import com.vela.data.model.SeerrRecommendationTitle
import com.vela.data.model.SearchMediaType
import com.vela.data.model.filterSeerTitles
import com.vela.data.peach.PeachRepository
import com.vela.data.peach.PeachSuggestion
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.SeerrRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.delay
import kotlinx.coroutines.Job
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import java.util.Locale
import javax.inject.Inject

private val defaultSearchTypes = setOf(
    SearchMediaType.MOVIE,
    SearchMediaType.SERIES,
    SearchMediaType.EPISODE
)

@HiltViewModel
class SearchViewModel @Inject constructor(
    @param:ApplicationContext private val context: Context,
    private val mediaRepository: MediaRepository
) : ViewModel() {
    private val authRepository = AuthRepositoryProvider.getInstance(context)
    private val seerrRepository = SeerrRepository(context)
    private val peachRepository = PeachRepository.getInstance(context)
    private var peachSuggestJob: Job? = null

    private val _uiState = MutableStateFlow(SearchUiState())
    val uiState: StateFlow<SearchUiState> = _uiState.asStateFlow()

    private val _searchQuery = MutableStateFlow("")
    val searchQuery: StateFlow<String> = _searchQuery.asStateFlow()

    private val _selectedDiscoveryTab = MutableStateFlow(SearchDiscoveryTab.SUGGESTIONS)
    val selectedDiscoveryTab: StateFlow<SearchDiscoveryTab> = _selectedDiscoveryTab.asStateFlow()

    private val _selectedSearchTypes = MutableStateFlow(defaultSearchTypes)
    val selectedSearchTypes: StateFlow<Set<SearchMediaType>> = _selectedSearchTypes.asStateFlow()

    private var searchJob: Job? = null
    private var suggestionsJob: Job? = null
    private var discoveryJob: Job? = null
    private var seerrScopeId: String? = authRepository.getActiveSessionSnapshot().activeServerId

    init {
        loadsuggestions()
        refreshSeerrConnectionState()
        refreshPeachHistory()
    }

    /** Peach 服务器：读取与网页共享的搜索历史；其他服务器清空 Peach 状态。 */
    fun refreshPeachHistory() {
        val account = seerrScopeId
        viewModelScope.launch {
            val isPeach = mediaRepository.peachApi() != null
            val history = if (isPeach) runCatching { peachRepository.searchHistory() }.getOrDefault(emptyList()) else emptyList()
            if (account != seerrScopeId) return@launch
            _uiState.value = _uiState.value.copy(
                isPeach = isPeach,
                peachHistory = history,
                peachSuggestions = if (isPeach) _uiState.value.peachSuggestions else emptyList()
            )
        }
    }

    fun forgetPeachSearch(query: String) {
        viewModelScope.launch {
            runCatching { peachRepository.forgetSearch(query) }
            _uiState.value = _uiState.value.copy(peachHistory = _uiState.value.peachHistory - query)
        }
    }

    /** 选中历史或补全里的一个词：填入并立即搜索。 */
    fun searchFor(query: String) {
        updateSearchQuery(query)
        executeSearch()
    }

    private fun rememberPeachSearch(query: String) {
        if (!_uiState.value.isPeach || query.isBlank()) return
        viewModelScope.launch {
            runCatching { peachRepository.rememberSearch(query) }
            val trimmed = query.trim()
            _uiState.value = _uiState.value.copy(
                peachHistory = (listOf(trimmed) + _uiState.value.peachHistory.filterNot { it == trimmed }).take(20)
            )
        }
    }

    fun selectDiscoveryTab(tab: SearchDiscoveryTab) {
        if (_selectedDiscoveryTab.value == tab &&
            (tab.seerrCategory == null || _uiState.value.seerrDiscoveryItems.isNotEmpty())
        ) {
            return
        }
        _selectedDiscoveryTab.value = tab
        tab.seerrCategory?.let(::loadSeerrDiscovery)
    }

    fun updateSearchQuery(query: String) {
        if (_searchQuery.value == query) return
        _searchQuery.value = query

        searchJob?.cancel()

        peachSuggestJob?.cancel()
        if (query.isNotBlank()) {
            _uiState.value = _uiState.value.copy(
                isSearching = true,
                error = null
            )
            searchJob = viewModelScope.launch {
                delay(300)
                searchAndCategorize(query)
            }
            if (_uiState.value.isPeach) {
                peachSuggestJob = viewModelScope.launch {
                    delay(200)
                    val suggestions = runCatching { peachRepository.suggestions(query) }.getOrDefault(emptyList())
                    ensureActive()
                    _uiState.value = _uiState.value.copy(peachSuggestions = suggestions)
                }
            }
        } else {
            _uiState.value = _uiState.value.copy(peachSuggestions = emptyList())
            _uiState.value = _uiState.value.copy(
                movieResults = emptyList(),
                showResults = emptyList(),
                episodeResults = emptyList(),
                seerrMovieResults = emptyList(),
                seerrShowResults = emptyList(),
                isSearching = false,
                error = null
            )
        }
    }

    fun toggleSearchType(type: SearchMediaType) {
        val currentTypes = _selectedSearchTypes.value
        val nextTypes = if (type in currentTypes) {
            currentTypes - type
        } else {
            currentTypes + type
        }
        if (nextTypes.isEmpty() || nextTypes == currentTypes) return

        _selectedSearchTypes.value = nextTypes
        if (_searchQuery.value.isNotBlank()) {
            executeSearch()
        }
    }

    fun executeSearch() {
        val query = _searchQuery.value
        if (query.isNotBlank()) {
            rememberPeachSearch(query)
            searchJob?.cancel()
            searchJob = viewModelScope.launch {
                searchAndCategorize(query)
            }
        }
    }

    private suspend fun searchAndCategorize(query: String): Unit = coroutineScope {
        _uiState.value = _uiState.value.copy(isSearching = true, error = null)
        val activeServerId = authRepository.getActiveSessionSnapshot().activeServerId
        val selectedTypes = _selectedSearchTypes.value
        val seerr = async(Dispatchers.IO) {
            if (SearchMediaType.MOVIE in selectedTypes || SearchMediaType.SERIES in selectedTypes) {
                fetchSeerrTitles(query, activeServerId)
            } else emptyList()
        }
        val isPeach = authRepository.getActiveSessionSnapshot().serverType.equals("PEACH", ignoreCase = true)
        val serverItems = withContext(Dispatchers.IO) {
            mediaRepository.searchItems(
                searchTerm = query,
                selectedTypes = selectedTypes,
                limit = 60
            ).getOrNull()?.let { items ->
                // Peach 还会匹配标签和番号，保留服务端全文检索结果。
                if (isPeach) items else filterSearchItems(items, query)
            }
        }

        fun stillCurrent(): Boolean {
            ensureActive()
            return authRepository.getActiveSessionSnapshot().activeServerId == activeServerId &&
                _searchQuery.value == query && _selectedSearchTypes.value == selectedTypes
        }

        // 优先展示媒体库命中，不等待可选的外部检索或首字母目录。
        val published = !serverItems.isNullOrEmpty() && !seerr.isCompleted
        if (published && stillCurrent()) {
            applySearchResults(serverItems.orEmpty(), emptyList(), query, selectedTypes)
        }
        val localItems = serverItems
        val titles = seerr.await()
        if (!stillCurrent()) return@coroutineScope
        if (localItems == null && titles.isEmpty()) {
            _uiState.value = _uiState.value.copy(
                isSearching = false,
                error = context.getString(com.vela.shared.R.string.search_failed)
            )
        } else if (!published || titles.isNotEmpty()) {
            applySearchResults(localItems.orEmpty(), titles, query, selectedTypes)
        }
    }

    private fun loadsuggestions() {
        suggestionsJob?.cancel()
        suggestionsJob = viewModelScope.launch {
            _uiState.value = _uiState.value.copy(SuggestionsLoading = true)

            try {
                mediaRepository.getSuggestions(
                    mediaType = "Movie,Series",
                    limit = 15
                ).fold(
                    onSuccess = { suggestions ->
                        ensureActive()
                        _uiState.value = _uiState.value.copy(
                            suggestions = suggestions,
                            SuggestionsLoading = false,
                            error = null
                        )
                    },
                    onFailure = { error ->
                        ensureActive()
                        _uiState.value = _uiState.value.copy(
                            SuggestionsLoading = false,
                            error = error.message
                        )
                    }
                )

            } catch (e: Exception) {
                ensureActive()
                _uiState.value = _uiState.value.copy(
                    SuggestionsLoading = false,
                    error = e.message
                )
            }
        }
    }

    fun refreshSeerrConnectionState(activeServerId: String? = authRepository.getActiveSessionSnapshot().activeServerId) {
        val scopeId = activeServerId?.takeIf { it.isNotBlank() }
        val scopeChanged = seerrScopeId != scopeId
        val wasSeerrConnected = _uiState.value.isSeerrConnected
        seerrScopeId = scopeId
        if (scopeChanged) {
            searchJob?.cancel()
            suggestionsJob?.cancel()
            discoveryJob?.cancel()
            peachSuggestJob?.cancel()
            _uiState.value = SearchUiState()
            _selectedDiscoveryTab.value = SearchDiscoveryTab.SUGGESTIONS
            if (scopeId != null) {
                loadsuggestions()
                refreshPeachHistory()
                val query = _searchQuery.value
                if (query.isNotBlank()) searchJob = viewModelScope.launch { searchAndCategorize(query) }
            }
        }
        val isSeerrConnected = scopeId != null &&
            seerrRepository.getSavedConnectionInfo(scopeId)?.isVerified == true

        if (!isSeerrConnected) {
            _selectedDiscoveryTab.value = SearchDiscoveryTab.SUGGESTIONS
            _uiState.value = _uiState.value.copy(
                isSeerrConnected = false,
                seerrMovieResults = emptyList(),
                seerrShowResults = emptyList(),
                seerrDiscoveryItems = emptyList(),
                seerrDiscoveryLoading = false
            )
            return
        }

        _uiState.value = _uiState.value.copy(
            isSeerrConnected = true,
            seerrDiscoveryItems = if (scopeChanged) emptyList() else _uiState.value.seerrDiscoveryItems
        )

        if (_searchQuery.value.isNotBlank() && !wasSeerrConnected && !scopeChanged) {
            executeSearch()
            return
        }

        val category = _selectedDiscoveryTab.value.seerrCategory ?: return
        if ((scopeChanged || _uiState.value.seerrDiscoveryItems.isEmpty()) && !_uiState.value.seerrDiscoveryLoading) {
            loadSeerrDiscovery(category)
        }
    }

    private fun loadSeerrDiscovery(category: SeerrDiscoveryCategory) {
        discoveryJob?.cancel()
        discoveryJob = viewModelScope.launch {
            _uiState.value = _uiState.value.copy(
                seerrDiscoveryLoading = true
            )

            val activeServerId = authRepository.getActiveSessionSnapshot().activeServerId
            val scopeId = activeServerId?.takeIf { it.isNotBlank() }
            val isSeerrConnected = seerrRepository.getSavedConnectionInfo(activeServerId)?.isVerified == true
            if (scopeId == null || !isSeerrConnected) {
                _uiState.value = _uiState.value.copy(
                    isSeerrConnected = false,
                    seerrDiscoveryItems = emptyList(),
                    seerrDiscoveryLoading = false,
                )
                return@launch
            }

            _uiState.value = _uiState.value.copy(isSeerrConnected = true)

            seerrRepository.getDiscoveryTitles(
                scopeId = scopeId,
                category = category,
                limit = 20
            ).fold(
                onSuccess = { titles ->
                    if (seerrScopeId == scopeId && _selectedDiscoveryTab.value.seerrCategory == category) {
                        _uiState.value = _uiState.value.copy(
                            seerrDiscoveryItems = titles.toDiscoveryItems(),
                            seerrDiscoveryLoading = false
                        )
                    }
                },
                onFailure = {
                    if (seerrScopeId == scopeId && _selectedDiscoveryTab.value.seerrCategory == category) {
                        _uiState.value = _uiState.value.copy(
                            seerrDiscoveryItems = emptyList(),
                            seerrDiscoveryLoading = false
                        )
                    }
                }
            )
        }
    }

    private fun List<SeerrRecommendationTitle>.toDiscoveryItems(): List<BaseItemDto> =
        distinctBy { title -> "${title.mediaType}:${title.tmdbId}" }
            .map { title ->
                BaseItemDto(
                    id = SeerrItemIds.detailId(tmdbId = title.tmdbId, mediaType = title.mediaType),
                    name = title.title,
                    type = if (title.mediaType.equals("tv", ignoreCase = true)) "Series" else "Movie",
                    providerIds = buildMap {
                        put("tmdb", title.tmdbId)
                        title.jellyfinMediaId?.takeIf { it.isNotBlank() }?.let { put("jellyfin", it) }
                    },
                    productionYear = title.productionYear,
                    communityRating = title.voteAverage?.toFloat(),
                    imageUrl = title.posterUrl
                )
            }

    private fun filterSearchItems(items: List<BaseItemDto>, query: String): List<BaseItemDto> {
        return items
            .mapNotNull { item ->
                bestSearchMatch(query, item.name, item.originalTitle)?.let { match -> item to match }
            }
            .sortedBy { (_, match) -> match.priority }
            .map { (item, _) -> item }
    }

    private fun applySearchResults(
        localItems: List<BaseItemDto>,
        seerrTitles: List<SeerrRecommendationTitle>,
        query: String,
        selectedTypes: Set<SearchMediaType>
    ) {
        val movieResults = localItems.resultsFor(SearchMediaType.MOVIE, selectedTypes)
        val showResults = localItems.resultsFor(SearchMediaType.SERIES, selectedTypes)
        val episodeResults = localItems.resultsFor(SearchMediaType.EPISODE, selectedTypes)

        _uiState.value = _uiState.value.copy(
            movieResults = movieResults,
            showResults = showResults,
            episodeResults = episodeResults,
            seerrMovieResults = if (SearchMediaType.MOVIE in selectedTypes) {
                buildSeerrResults(
                    seerrTitles = seerrTitles,
                    mediaType = "movie",
                    query = query,
                    localItems = movieResults
                )
            } else {
                emptyList()
            },
            seerrShowResults = if (SearchMediaType.SERIES in selectedTypes) {
                buildSeerrResults(
                    seerrTitles = seerrTitles,
                    mediaType = "tv",
                    query = query,
                    localItems = showResults
                )
            } else {
                emptyList()
            },
            isSearching = false,
            error = null
        )
    }

    private fun buildSeerrResults(
        seerrTitles: List<SeerrRecommendationTitle>,
        mediaType: String,
        query: String,
        localItems: List<BaseItemDto>
    ): List<SeerrRecommendationTitle> {
        if (seerrTitles.isEmpty()) return emptyList()

        val matchedTitles = seerrTitles
            .filter { title -> title.mediaType.equals(mediaType, ignoreCase = true) }
            .mapNotNull { title ->
                bestSearchMatch(query, title.title)?.let { match -> title to match }
            }
            .sortedBy { (_, match) -> match.priority }
            .map { (title, _) -> title }
            .distinctBy { title -> title.tmdbId }

        return filterSeerTitles(
            seerrTitles = matchedTitles,
            localItems = localItems
        ).take(12)
    }

    private fun bestSearchMatch(query: String, vararg texts: String?): SearchMatch? {
        return texts
            .filterNotNull()
            .mapNotNull { text -> textSearchMatch(text, query) }
            .minByOrNull { match -> match.priority }
    }

    private val searchSeparators = Regex("[\\s\\p{Punct}]+")

    private fun textSearchMatch(
        text: String,
        query: String
    ): SearchMatch? {
        val trimmedQuery = query.trim()
        if (text.isBlank() || trimmedQuery.isBlank()) return null

        val lowerQuery = trimmedQuery.lowercase(Locale.getDefault())
        val normalizedQuery = trimmedQuery.normalizedSearchKey()
        val lowerText = text.lowercase(Locale.getDefault())
        val normalizedText = text.normalizedSearchKey()
        val queryWords = lowerQuery
            .split(searchSeparators)
            .filter { word -> word.isNotBlank() }
        val tokens = lowerText.split(searchSeparators).filter { token -> token.isNotBlank() }
        val allWordsMatch = queryWords.isNotEmpty() && queryWords.all { word ->
            tokens.any { token ->
                token == word || token.startsWith(word) || token.contains(word)
            }
        }

        return when {
            normalizedText == normalizedQuery -> SearchMatch.EXACT
            lowerText == lowerQuery -> SearchMatch.EXACT_TEXT
            lowerText.contains(lowerQuery) -> SearchMatch.PHRASE
            normalizedText.contains(normalizedQuery) -> SearchMatch.NORMALIZED_PHRASE
            allWordsMatch -> SearchMatch.ALL_WORDS
            queryWords.size == 1 && tokens.any { token ->
                token.startsWith(queryWords.first()) || token.contains(queryWords.first())
            } -> SearchMatch.SINGLE_WORD
            else -> null
        }
    }

    private fun String.normalizedSearchKey(): String {
        return lowercase(Locale.getDefault()).replace(searchSeparators, "")
    }

    private suspend fun fetchSeerrTitles(
        query: String,
        activeServerId: String?
    ): List<SeerrRecommendationTitle> {
        val scopeId = activeServerId?.takeIf { it.isNotBlank() } ?: return emptyList()
        if (seerrRepository.getSavedConnectionInfo(scopeId)?.isVerified != true) return emptyList()

        return seerrRepository.searchTitles(
            scopeId = scopeId,
            query = query,
            limit = 20
        ).getOrElse { emptyList() }
    }

    private enum class SearchMatch(val priority: Int) {
        EXACT(0),
        EXACT_TEXT(1),
        PHRASE(2),
        NORMALIZED_PHRASE(3),
        ALL_WORDS(4),
        SINGLE_WORD(5)
    }

}

private fun List<BaseItemDto>.resultsFor(
    type: SearchMediaType,
    selectedTypes: Set<SearchMediaType>
): List<BaseItemDto> =
    if (type in selectedTypes) {
        val limit = if (type == SearchMediaType.EPISODE) 40 else 20
        filter { it.type == type.serverValue }.take(limit)
    } else {
        emptyList()
    }

enum class SearchDiscoveryTab(val seerrCategory: SeerrDiscoveryCategory?) {
    SUGGESTIONS(null),
    TRENDING(SeerrDiscoveryCategory.TRENDING),
    POPULAR_MOVIES(SeerrDiscoveryCategory.POPULAR_MOVIES),
    POPULAR_SHOWS(SeerrDiscoveryCategory.POPULAR_SHOWS),
    UPCOMING_MOVIES(SeerrDiscoveryCategory.UPCOMING_MOVIES),
    UPCOMING_SHOWS(SeerrDiscoveryCategory.UPCOMING_SHOWS)
}

data class SearchUiState(
    val suggestions: List<BaseItemDto> = emptyList(),
    val movieResults: List<BaseItemDto> = emptyList(),
    val showResults: List<BaseItemDto> = emptyList(),
    val episodeResults: List<BaseItemDto> = emptyList(),
    val seerrMovieResults: List<SeerrRecommendationTitle> = emptyList(),
    val seerrShowResults: List<SeerrRecommendationTitle> = emptyList(),
    val seerrDiscoveryItems: List<BaseItemDto> = emptyList(),
    val isSeerrConnected: Boolean = false,
    val isSearching: Boolean = false,
    val SuggestionsLoading: Boolean = false,
    val seerrDiscoveryLoading: Boolean = false,
    val error: String? = null,
    val isPeach: Boolean = false,
    val peachHistory: List<String> = emptyList(),
    val peachSuggestions: List<PeachSuggestion> = emptyList()
)