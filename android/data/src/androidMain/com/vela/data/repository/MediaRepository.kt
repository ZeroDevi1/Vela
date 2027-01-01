package com.vela.data.repository

import android.content.Context
import android.net.Uri
import kotlin.coroutines.cancellation.CancellationException
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.stringPreferencesKey
import com.vela.data.DataModuleConfig
import com.vela.data.R
import com.vela.data.api.MediaServerApi
import com.vela.data.network.CatalogNetwork
import com.vela.data.datastore.DataStoreProvider
import com.vela.data.datastore.HomeSnapshotStore
import com.vela.data.model.AudioTranscodeMode
import com.vela.data.model.BaseItemDto
import com.vela.data.model.HomeLibrarySectionData
import com.vela.data.model.MediaExtra
import com.vela.data.model.PlaybackSegments
import com.vela.data.model.parseMediaSegments
import com.vela.data.model.PlaybackAuthContext
import com.vela.data.model.PlaybackUrlBuilder
import com.vela.data.model.PlaybackRequest
import com.vela.data.model.PlaybackStreamOptions
import com.vela.data.model.PersistedHomeSnapshot
import com.vela.data.model.QueryResult
import com.vela.data.model.PlaybackInfoRequest
import com.vela.data.model.PlaybackInfoResponse
import com.vela.data.model.RecommendationDto
import com.vela.data.model.STRM_PLAYBACK_USER_AGENT
import com.vela.data.model.SearchMediaType
import com.vela.data.model.isDiscImage
import com.vela.data.model.isStrmSource
import com.vela.data.model.parseStrmPlaylistUrl
import com.vela.data.model.selectedMediaSource
import com.vela.data.model.strmOriginalPlaybackUrl
import com.vela.data.model.ActivityLogResult
import com.vela.data.model.AdminSessionInfo
import com.vela.data.model.SeerrItemIds
import com.vela.data.model.SystemInfoFull
import com.vela.data.model.UserDto
import com.vela.data.model.UserConfiguration
import com.vela.data.model.DisplayPreferencesDto
import com.vela.data.model.toSearchQueries
import com.vela.data.network.HttpStatusException
import com.vela.data.network.NetworkModule
import com.vela.data.network.ServerType
import com.vela.data.network.serverTypeOf
import com.vela.data.network.tokenQueryParameter
import com.vela.data.peach.PeachApiException
import com.vela.data.peach.PeachArtwork
import com.vela.data.peach.PeachCredential
import com.vela.data.peach.PeachIds
import com.vela.data.peach.PeachImageUrls
import com.vela.data.peach.PeachMediaServerApi
import com.vela.data.network.sameServerUrl
import com.vela.data.network.trimTrailingSlash
import com.vela.data.preferences.NetworkPreferences
import com.vela.data.preferences.NetworkTimeoutConfig
import com.vela.data.security.AuthSessionIds
import com.vela.data.security.LEGACY_ACCESS_TOKEN_KEY
import com.vela.data.security.SecureSessionStore
import com.vela.data.util.buildServerUrl
import com.vela.data.util.getServerUrl
import java.nio.charset.StandardCharsets
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.isActive
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request

data class EpisodeNavigationIds(
    val previousEpisodeId: String? = null,
    val nextEpisodeId: String? = null
)

class MediaRepository(private val context: Context) {
    companion object {
        private val SERVER_URL_KEY = stringPreferencesKey("server_url")
        private val SERVER_TYPE_KEY = stringPreferencesKey("server_type")
        private val USER_ID_KEY = stringPreferencesKey("user_id")
        private val ACTIVE_SERVER_ID_KEY = stringPreferencesKey("active_server_id")
        private val PROVIDER_KEYS = listOf("Imdb", "Tmdb", "Tvdb")
        private const val DISPLAY_PREFERENCES_CLIENT = "emby"
        private const val STRM_PLAYLIST_PEEK_BYTES = 8_192L
        /** 同步访问外部刮削源并下载图片（如 RemoteSearch/Apply?ReplaceAllImages=true）的最低超时。 */
        private const val LONG_METADATA_TIMEOUT_MS = 180_000
        private const val LONG_METADATA_CONNECT_TIMEOUT_MS = 15_000
        /** STRM / 云挂载盘在 PlaybackInfo 期间可能同步触发服务端 ffprobe 或元数据刷新，常规 10s socket 超时极易断连。 */
        private const val PLAYBACK_INFO_TIMEOUT_MS = 60_000
        /** 短时复用刚完成的 PlaybackInfo（如详情页静默探测后紧接着点播），避免对 Jellyfin STRM 连续重复触发 ffprobe。 */
        private const val PLAYBACK_INFO_CACHE_TTL_MS = 45_000L
        private const val PLAYBACK_INFO_CACHE_MAX_SIZE = 32
        /** Jellyfin 条目 ID 的形态（无连字符 GUID）；Emby 的条目 ID 是纯数字，媒体源 ID 是 `mediasource_N`。 */
        private val JELLYFIN_ITEM_ID = Regex("[0-9a-fA-F]{32}")
    }

    private val strmPeekClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(8, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .build()
    }

    private val dataStore: DataStore<Preferences> = DataStoreProvider.getDataStore(context)
    private val networkPreferences = NetworkPreferences(context)
    private val secureSessionStore = SecureSessionStore(context)
    private val tmdbApi by lazy { CatalogNetwork.tmdb }

    private data class ImageAuthState(
        val serverUrl: String?,
        val serverType: ServerType? = null
    )

    private class ApiSession(val api: MediaServerApi, val config: SessionConfig) {
        operator fun component1() = api
        operator fun component2() = userId
        val userId get() = config.userId
        val serverType get() = config.serverType
    }

    private data class SuggestionsRoute(
        val endpoint: String,
        val userIdQuery: String?
    )

    private data class SessionConfig(
        val serverUrl: String,
        val serverType: ServerType?,
        val generation: Long,
        val accessToken: String?,
        val userId: String,
        val timeoutConfig: NetworkTimeoutConfig
    )

    data class ItemDownloadRequest(
        val itemId: String,
        val displayName: String,
        val downloadUrl: String,
        val authToken: String?,
        val fileExtension: String?,
        val estimatedBytes: Long = 0L,
        val isTranscodeResume: Boolean = false,
        val serverType: ServerType? = null
    )

    private data class PlaybackInfoCacheKey(
        val generation: Long,
        val baseUrl: String,
        val userId: String,
        val itemId: String,
        val mediaSourceId: String?,
        val maxStreamingBitrate: Int?,
        val audioStreamIndex: Int?,
        val subtitleStreamIndex: Int?,
        val audioTranscodeMode: AudioTranscodeMode,
        val maxVideoWidth: Int?
    )

    private data class PlaybackInfoCacheEntry(
        val response: PlaybackInfoResponse,
        val cachedAtMs: Long
    )

    private val playbackInfoCache = ConcurrentHashMap<PlaybackInfoCacheKey, PlaybackInfoCacheEntry>()
    private val inFlightPlaybackInfo = ConcurrentHashMap<PlaybackInfoCacheKey, CompletableDeferred<Result<PlaybackInfoResponse>>>()

    // 同账号重新登录也必须隔离上一会话中尚未返回的播放探测。
    @Volatile
    private var sessionGeneration = 0L

    @Volatile
    private var cachedSession: ApiSession? = null

    @Volatile
    private var cachedSessionConfig: SessionConfig? = null

    /** 剧集按季、集序号排列，用来确定上一集和下一集。 */
    private val episodeOrder = compareBy<BaseItemDto>(
        { it.parentIndexNumber ?: Int.MAX_VALUE },
        { it.indexNumber ?: Int.MAX_VALUE },
        { it.name.orEmpty() },
        { it.id.orEmpty() }
    )

    @Volatile
    private var cachedImageAuthState: ImageAuthState? = null

    private val _imageServerKey = MutableStateFlow<String?>(null)
    val imageServerKey: StateFlow<String?> = _imageServerKey.asStateFlow()

    private val sessionObserverScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private val homeSnapshotStore = HomeSnapshotStore(context.filesDir)
    private val theIntroDbClient = TheIntroDbClient(
        getSeriesItem = { seriesId -> getItemById(seriesId).getOrNull() }
    )
    private val introDbClient = IntroDbClient(
        getSeriesItem = { seriesId -> getItemById(seriesId).getOrNull() }
    )

    private val imageAuthStateFlow: Flow<ImageAuthState> = dataStore.data
        .map { preferences ->
            ImageAuthState(
                serverUrl = preferences[SERVER_URL_KEY]?.takeIf { it.isNotBlank() },
                serverType = serverTypeOf(preferences[SERVER_TYPE_KEY])
            )
        }
        .distinctUntilChanged()

    init {
        sessionObserverScope.launch {
            imageAuthStateFlow.collect { state ->
                updateCachedImageAuthState(state.serverUrl, state.serverType)
            }
        }
    }

    private fun ImageAuthState.toServerKey(): String? {
        val normalizedUrl = serverUrl?.trim()?.takeIf { it.isNotBlank() }?.let(::trimTrailingSlash)
            ?: return null
        return "$normalizedUrl|${serverType?.name.orEmpty()}"
    }

    private fun updateCachedImageAuthState(
        serverUrl: String?,
        serverType: ServerType?
    ): ImageAuthState {
        val normalizedUrl = serverUrl?.trim()?.takeIf { it.isNotBlank() }
        val state = ImageAuthState(
            serverUrl = normalizedUrl,
            serverType = if (normalizedUrl != null) serverType else null
        )
        cachedImageAuthState = state
        _imageServerKey.value = state.toServerKey()
        return state
    }

    /** 切换服务器、切换线路或退出登录后立即同步会话缓存，避免图片 URL 短暂命中旧服务器地址。 */
    internal fun syncSessionState(
        serverUrl: String?,
        serverType: ServerType?
    ) {
        synchronized(this) {
            sessionGeneration++
            cachedSession = null
            playbackInfoCache.clear()
            cachedSessionConfig = null
        }
        updateCachedImageAuthState(serverUrl, serverType)
    }

    suspend fun resolveImageServerKey(): String {
        return getImageAuthState().toServerKey().orEmpty()
    }

    /** 创建固定账户的阅读/音乐会话，调用方负责在退出账户时结束播放。 */
    suspend fun openLibrarySession(): LibraryMediaSession {
        val config = getSessionConfig() ?: throw IllegalStateException("请先连接媒体服务器")
        val token = config.accessToken?.takeIf { it.isNotBlank() }
            ?: throw IllegalStateException("登录已失效，请重新登录")
        val api = NetworkModule.createMediaServerApi(
            baseUrl = config.serverUrl, accessToken = token, serverType = config.serverType,
            storageDir = context.filesDir, timeoutConfig = config.timeoutConfig
        )
        val snapshot = AuthRepositoryProvider.getInstance(context).getActiveSessionSnapshot()
        val accountKey = snapshot.activeServerId
            ?: AuthSessionIds.buildServerId(config.serverUrl, config.userId)
        val isPrivate = snapshot.savedServers.firstOrNull { it.id == accountKey }?.isPrivate == true
        return LibraryMediaSession(
            accountKey = accountKey, baseUrl = config.serverUrl, userId = config.userId,
            serverType = config.serverType, accessToken = token, deviceId = NetworkModule.getClientDeviceId(), api = api,
            requestHeaders = mapOf("Authorization" to com.vela.data.model.AuthHeaderDto.fromServerType(
                config.serverType, NetworkModule.getClientDeviceId(), DataModuleConfig.CLIENT_VERSION, token
            ).asHeaderValue()),
            isPrivate = isPrivate
        )
    }

    private suspend fun getApi(): MediaServerApi? = getApiSession()?.api

    /**
     * 为同步调用外部元数据/图片/字幕提供方的接口提供延长超时会话。
     *
     * Jellyfin（ItemLookupController.ApplySearchCriteria）与 Emby（RemoteSearchService）
     * 在 `Items/RemoteSearch/Apply?ReplaceAllImages=true` 等接口上会同步完成远程刮削、
     * 图片下载与落盘后再返回 204，常规 10s socket / 30s call 超时极易触发 `Socket timeout has expired`。
     */
    private suspend fun getLongRunningApi(): MediaServerApi? =
        getSessionConfig()?.let { longRunningApi(it, LONG_METADATA_TIMEOUT_MS) }

    private fun longRunningApi(config: SessionConfig, minTimeoutMs: Int): MediaServerApi {
        val longTimeout = NetworkTimeoutConfig(
            requestTimeoutMs = maxOf(config.timeoutConfig.requestTimeoutMs, minTimeoutMs),
            connectionTimeoutMs = maxOf(config.timeoutConfig.connectionTimeoutMs, LONG_METADATA_CONNECT_TIMEOUT_MS),
            socketTimeoutMs = maxOf(config.timeoutConfig.socketTimeoutMs, minTimeoutMs)
        )
        return NetworkModule.createMediaServerApi(
            baseUrl = config.serverUrl,
            accessToken = config.accessToken,
            serverType = config.serverType,
            storageDir = context.filesDir,
            timeoutConfig = longTimeout
        )
    }

    private fun normalizeSubtitleStreamIndex(subtitleStreamIndex: Int?): Int? {
        return subtitleStreamIndex?.takeIf { it >= 0 }
    }

    private fun createPlaybackAuthContext(config: SessionConfig): PlaybackAuthContext {
        return PlaybackAuthContext(
            serverUrl = config.serverUrl,
            serverType = config.serverType,
            accessToken = config.accessToken,
            deviceId = NetworkModule.getClientDeviceId(),
            clientVersion = DataModuleConfig.CLIENT_VERSION
        )
    }

    private fun activePreferStrmOriginalPath(): Boolean {
        val snapshot = AuthRepositoryProvider.getInstance(context).getActiveSessionSnapshot()
        return snapshot.savedServers
            .firstOrNull { savedServer -> savedServer.id == snapshot.activeServerId }
            ?.preferStrmOriginalPath
            ?: true
    }

    private suspend fun getSessionConfig(): SessionConfig? {
        val generation = sessionGeneration
        val preferences = dataStore.data.first()
        val serverUrl = preferences[SERVER_URL_KEY]?.takeIf { it.isNotBlank() }
        val serverTypeRaw = preferences[SERVER_TYPE_KEY]
        val serverType = serverTypeRaw?.let {
            runCatching { ServerType.valueOf(it) }.getOrNull()
        }
        if (generation != sessionGeneration) return null
        if (cachedImageAuthState?.serverUrl != serverUrl || cachedImageAuthState?.serverType != serverType) {
            updateCachedImageAuthState(serverUrl, serverType)
        }
        if (serverUrl == null) return null
        val userId = preferences[USER_ID_KEY]?.takeIf { it.isNotBlank() } ?: return null
        val activeServerId = preferences[ACTIVE_SERVER_ID_KEY]?.takeIf { it.isNotBlank() }
        val accessToken = activeServerId?.let { secureSessionStore.getToken(it) }
            ?: secureSessionStore.getToken(AuthSessionIds.buildServerId(serverUrl, userId))
            ?: preferences[LEGACY_ACCESS_TOKEN_KEY]

        return SessionConfig(
            serverUrl = serverUrl,
            generation = generation,
            serverType = serverType,
            accessToken = accessToken,
            userId = userId,
            timeoutConfig = networkPreferences.getTimeoutConfig()
        ).also {
            cachedSessionConfig = it
        }
    }

    private suspend fun getApiSession(): ApiSession? =
        getSessionConfig()?.let { apiSession(it) }

    private fun apiSession(config: SessionConfig): ApiSession {
        cachedSession?.takeIf { it.config == config }?.let { return it }
        return synchronized(this) {
            cachedSession?.takeIf { it.config == config } ?: ApiSession(
                api = NetworkModule.createMediaServerApi(
                    baseUrl = config.serverUrl,
                    accessToken = config.accessToken,
                    serverType = config.serverType,
                    storageDir = context.filesDir,
                    timeoutConfig = config.timeoutConfig
                ),
                config = config
            ).also { cachedSession = it }
        }
    }

    private fun buildSnapshotKey(config: SessionConfig): String {
        return "${trimTrailingSlash(config.serverUrl)}|${config.userId}"
    }

    fun getPersistedHomeSnapshot(): PersistedHomeSnapshot? {
        return homeSnapshotStore.getPersistedHomeSnapshot()
    }

    suspend fun loadPersistedHomeSnapshot(
        maxAgeMs: Long? = null
    ): PersistedHomeSnapshot? {
        val config = getSessionConfig() ?: return null
        return homeSnapshotStore.loadPersistedHomeSnapshot(
            expectedSnapshotKey = buildSnapshotKey(config),
            maxAgeMs = maxAgeMs
        )
    }

    data class PlaybackPermissions(val video: Boolean, val audio: Boolean)

    /** 转码权限来自同一份用户策略，离线起播只读已有快照。 */
    suspend fun playbackPermissions(offline: Boolean = false): PlaybackPermissions {
        val config = getSessionConfig() ?: return PlaybackPermissions(false, false)
        val key = buildSnapshotKey(config)
        val snapshot = homeSnapshotStore.loadPersistedHomeSnapshot(key)
        val video = snapshot?.isVideoTranscodingAllowed
        val audio = snapshot?.isAudioTranscodingAllowed
        if (offline || (video != null && audio != null)) {
            return PlaybackPermissions(video == true, audio == true)
        }
        val user = getCurrentUser(apiSession(config)).getOrNull()
            ?: return PlaybackPermissions(video == true, audio == true)
        val permissions = PlaybackPermissions(
            user.policy?.enableVideoPlaybackTranscoding ?: true,
            user.policy?.enableAudioPlaybackTranscoding ?: true
        )
        if (config.generation == sessionGeneration) {
            homeSnapshotStore.persistHomeSnapshot(
                snapshotKey = key,
                isVideoTranscodingAllowed = permissions.video,
                isAudioTranscodingAllowed = permissions.audio
            )
        }
        return permissions
    }

    suspend fun persistHomeSnapshot(
        featuredHomeItems: List<BaseItemDto>? = null,
        continueWatchingItems: List<BaseItemDto>? = null,
        nextUpItems: List<BaseItemDto>? = null,
        homeLibrarySections: List<HomeLibrarySectionData>? = null,
        myMediaLibraries: List<BaseItemDto>? = null,
        username: String? = null,
        serverName: String? = null,
        serverUrl: String? = null,
        profileImageUrl: String? = null,
        isAdministrator: Boolean? = null,
        isVideoTranscodingAllowed: Boolean? = null,
        isAudioTranscodingAllowed: Boolean? = null,
        isSyncTranscodingAllowed: Boolean? = null
    ) {
        val config = getSessionConfig() ?: return
        homeSnapshotStore.persistHomeSnapshot(
            snapshotKey = buildSnapshotKey(config),
            featuredHomeItems = featuredHomeItems,
            continueWatchingItems = continueWatchingItems,
            nextUpItems = nextUpItems,
            homeLibrarySections = homeLibrarySections,
            myMediaLibraries = myMediaLibraries,
            username = username,
            serverName = serverName,
            serverUrl = serverUrl,
            profileImageUrl = profileImageUrl,
            isAdministrator = isAdministrator,
            isVideoTranscodingAllowed = isVideoTranscodingAllowed,
            isAudioTranscodingAllowed = isAudioTranscodingAllowed,
            isSyncTranscodingAllowed = isSyncTranscodingAllowed
        )
    }

    suspend fun clearPersistedHomeSnapshot() {
        homeSnapshotStore.clearPersistedHomeSnapshot()
    }

    suspend fun getLatestItems(
        parentId: String? = null,
        includeItemTypes: String? = "Movie,Series",
        limit: Int? = 20,
        fields: String? = "ChildCount,RecursiveItemCount,EpisodeCount,Genres,CommunityRating,ProductionYear,OfficialRating,Overview"
    ): Result<List<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))

            val response = session.api.getLatestItems(
                userId = session.userId,
                parentId = parentId,
                includeItemTypes = includeItemTypes,
                limit = limit,
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_latest_items_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getSuggestions(
        mediaType: String = "Movie,Series",
        limit: Int = 15,
        fields: String? = "ChildCount,RecursiveItemCount,EpisodeCount,Genres,CommunityRating,ProductionYear,Overview"
    ): Result<List<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            val route = SuggestionsEndpoint(
                serverType = session.serverType,
                userId = session.userId
            )
            val isEmby = route.userIdQuery == null
            val response = session.api.getSuggestions(
                endpoint = route.endpoint,
                userId = route.userIdQuery,
                mediaType = null,
                type = if (isEmby) null else mediaType,
                includeItemTypes = if (isEmby) mediaType else null,
                limit = limit,
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                val items = response.body()!!.items
                    .orEmpty()
                    .asSequence()
                    .filter { it.id != null && !it.name.isNullOrBlank() }
                    .distinctBy { it.id }
                    .take(limit)
                    .toList()
                Result.success(items)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_suggestions_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getMovieRecommendations(
        parentId: String? = null,
        categoryLimit: Int = 8,
        itemLimit: Int = 16,
        fields: String? = "Genres,CommunityRating,ProductionYear,Overview,SeriesName,SeriesId,ParentIndexNumber,IndexNumber,EpisodeCount,RecursiveItemCount,ChildCount,UserData,People"
    ): Result<List<RecommendationDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getMovieRecommendations(
                userId = userId,
                parentId = parentId,
                categoryLimit = categoryLimit,
                itemLimit = itemLimit,
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                val recommendations = response.body().orEmpty()
                    .map { row ->
                        row.copy(
                            items = row.items
                                .orEmpty()
                                .filter { item -> item.id != null && !item.name.isNullOrBlank() }
                                .distinctBy { item -> item.id }
                        )
                    }
                    .filter { it.items.orEmpty().isNotEmpty() }
                Result.success(recommendations)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_movie_recommendations_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun SuggestionsEndpoint(
        serverType: ServerType?,
        userId: String
    ): SuggestionsRoute {
        val isEmby = serverType == ServerType.EMBY
        return if (isEmby) {
            SuggestionsRoute(endpoint = "Users/$userId/Suggestions", userIdQuery = null)
        } else {
            SuggestionsRoute(endpoint = "Items/Suggestions", userIdQuery = userId)
        }
    }

    suspend fun getItemById(itemId: String): Result<BaseItemDto> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val detailFields = "People,Studios,Genres,Overview,ChildCount,RecursiveItemCount,EpisodeCount,SeriesName,SeriesId,OfficialRating,UserData,Chapters,ProviderIds,IndexNumber,ParentIndexNumber,PremiereDate,SeasonName,SeasonId,RemoteTrailers,MediaStreams,MediaSources,ExternalUrls,Tags,Path,DateCreated,Video3DFormat,PartCount,ProductionLocations,EndDate"
            val response = api.getItemById(
                userId = userId,
                itemId = itemId,
                fields = detailFields
            )

            if (response.isSuccessful && response.body() != null) {
                val item = response.body()!!
                val mappedItem = if (
                    item.type == "Episode" &&
                    item.officialRating.isNullOrBlank() &&
                    !item.seriesId.isNullOrBlank()
                ) {
                    val seriesResponse = api.getItemById(
                        userId = userId,
                        itemId = item.seriesId!!,
                        fields = "OfficialRating"
                    )

                    val seriesRating = seriesResponse.body()
                        ?.officialRating
                        ?.takeIf { it.isNotBlank() }

                    if (seriesResponse.isSuccessful && seriesRating != null) {
                        item.copy(officialRating = seriesRating)
                    } else {
                        item
                    }
                } else {
                    item
                }

                Result.success(mappedItem)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_item_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getCommunityPlaybackSegments(item: BaseItemDto): Result<PlaybackSegments?> {
        val theIntroDbSegments = try {
            theIntroDbClient.getPlaybackSegments(item)
        } catch (e: Exception) {
            null
        }
        if (theIntroDbSegments?.intro != null) {
            return Result.success(theIntroDbSegments)
        }

        val introDbSegments = try {
            introDbClient.getPlaybackSegments(item)
        } catch (e: Exception) {
            return Result.failure(e)
        }

        val mergedSegments = when {
            theIntroDbSegments == null && introDbSegments == null -> null
            theIntroDbSegments == null -> introDbSegments
            introDbSegments?.intro == null -> theIntroDbSegments.takeIf { it.hasAnySegments() }
            else -> theIntroDbSegments.copy(intro = theIntroDbSegments.intro ?: introDbSegments.intro)
        }

        return Result.success(mergedSegments)
    }

    /**
     * 查询同一电影或同一集的库内版本；媒体源由详情页独立选择，不转换成条目 ID。
     * @param item 当前详情条目；仅支持有 ID 的 Movie/Episode。
     * @return 当前条目及匹配的真实库条目；不支持的类型返回空列表，请求失败返回失败结果。
     */
    suspend fun getLocalVersions(item: BaseItemDto): Result<List<BaseItemDto>> {
        return try {
            // 先确认可查询的条目身份，无外部 ID 时只保留当前条目。
            val itemType = item.type?.takeIf { type ->
                type.equals("Movie", ignoreCase = true) ||
                    type.equals("Episode", ignoreCase = true)
            } ?: return Result.success(emptyList())

            if (item.id.isNullOrBlank()) {
                return Result.success(emptyList())
            }

            val providerLookup = item.localVersionLookup()
                ?: return Result.success(listOf(item))

            val result = getUserItems(
                includeItemTypes = itemType,
                recursive = true,
                anyProviderIdEquals = providerLookup,
                limit = 100,
                fields = "MediaStreams,MediaSources,UserData,ProviderIds"
            )

            if (result.isFailure) {
                return Result.failure(result.exceptionOrNull() ?: Exception("Failed to fetch local versions"))
            }

            // 服务端筛选结果仍需校验身份和季集；媒体源 ID 不能用于 getItemById。
            val versions = matchingLocalVersions(item, result.getOrThrow().items.orEmpty())

            Result.success(versions)
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getSimilarItems(
        itemId: String,
        limit: Int = 12,
        fields: String? = "Overview,Genres,CommunityRating,ProductionYear,OfficialRating,SeriesName,SeriesId,UserData"
    ): Result<List<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getSimilarItems(
                itemId = itemId,
                userId = userId,
                limit = limit,
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                val queryResult = response.body()!!
                Result.success(queryResult.items.orEmpty().filter { it.id != itemId })
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_similar_items_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * 多 CD 影片的完整分段列表（主条目在前），不是分段影片时返回空列表。
     * 服务器只在主条目上返回 AdditionalParts，[ownerId] 须是主条目；分段条目是附属条目，
     * 不会出现在继续观看、搜索等列表里，只能从主条目详情页进入，调用方总能拿到主条目 ID。
     *
     * @param ownerSourceId 主条目要播放的版本（媒体源 ID）；多版本条目的分段挂在具体版本上，含义见 [getAdditionalParts]。
     */
    suspend fun getPartsPlaylist(ownerId: String, ownerSourceId: String? = null): List<BaseItemDto> {
        val parts = getAdditionalParts(ownerId, ownerSourceId).getOrNull().orEmpty()
        if (parts.isEmpty()) return emptyList()
        val owner = getItemById(ownerId).getOrNull() ?: return emptyList()
        return listOf(owner) + parts
    }

    /**
     * [itemId] 的附加分段（不含条目自身）；不是分段影片或请求被服务器拒绝时为空列表。
     *
     * @param mediaSourceId 选中的版本。同一条目下「平面版 + 分 CD 的 VR 版」这类多版本，分段只属于其中一个版本，
     *   按条目 ID 查询只能得到主版本的分段。Jellyfin 的版本媒体源 ID 就是该版本的条目 ID（32 位十六进制），
     *   此时按版本查询；Emby 的媒体源 ID（`mediasource_N`）不是条目 ID，仍按 [itemId] 查询。
     */
    suspend fun getAdditionalParts(itemId: String, mediaSourceId: String? = null): Result<List<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val queryId = mediaSourceId?.takeIf(JELLYFIN_ITEM_ID::matches) ?: itemId
            val response = api.getAdditionalParts(itemId = queryId, userId = userId)
            if (response.isSuccessful) {
                Result.success(
                    response.body()?.items.orEmpty().filter { part ->
                        !part.id.isNullOrBlank() && part.id != itemId && part.id != queryId
                    }
                )
            } else {
                Result.success(emptyList())
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getUserItems(
        parentId: String? = null,
        personIds: String? = null,
        genres: String? = null,
        genreIds: String? = null,
        includeItemTypes: String? = null,
        recursive: Boolean? = null,
        sortBy: String? = null,
        sortOrder: String? = null,
        limit: Int? = null,
        startIndex: Int? = null,
        filters: String? = null,
        anyProviderIdEquals: String? = null,
        tags: String? = null,
        fields: String? = "ChildCount,RecursiveItemCount,EpisodeCount,Genres,CommunityRating,ProductionYear,OfficialRating,Overview"
    ): Result<QueryResult<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getUserItems(
                userId = userId,
                parentId = parentId,
                personIds = personIds,
                genres = genres,
                genreIds = genreIds,
                includeItemTypes = includeItemTypes,
                recursive = recursive,
                sortBy = sortBy,
                sortOrder = sortOrder,
                limit = limit,
                startIndex = startIndex,
                filters = filters,
                anyProviderIdEquals = anyProviderIdEquals,
                tags = tags,
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_items_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun loadWatchedItems(includeItemTypes: String): Result<List<BaseItemDto>> {
        val expectedTypes = includeItemTypes.split(',').map { it.trim() }.toSet()
        val result = getUserItems(
            includeItemTypes = includeItemTypes,
            recursive = true,
            sortBy = "DatePlayed",
            sortOrder = "Descending",
            filters = "IsPlayed",
            fields = "SeriesName,SeriesId,EpisodeCount,RecursiveItemCount,ChildCount,IndexNumber,ParentIndexNumber,ProductionYear,RunTimeTicks,Overview,ProviderIds,UserData"
        ).getOrElse { return Result.failure(it) }

        return runCatching {
            val items = result.items.orEmpty()
                .filter { item ->
                    item.id != null &&
                        !item.name.isNullOrBlank() &&
                        item.type in expectedTypes &&
                        item.userData?.played == true
                }

            if (expectedTypes == setOf("Episode")) {
                val seriesById = getWatchedSeriesById(items.mapNotNull { it.seriesId })
                items
                    .filter { item -> item.watchedEpisodeTmdbKey(seriesById) != null }
                    .distinctBy { item -> item.watchedEpisodeTmdbKey(seriesById) }
            } else {
                items
                    .filter { item -> item.watchedTmdbKey() != null }
                    .distinctBy { item -> item.watchedTmdbKey() }
            }
        }
    }

    suspend fun loadSeriesForWatchedEpisodes(watchedEpisodes: List<BaseItemDto>): Result<List<BaseItemDto>> {
        val orderedSeriesIds = watchedEpisodes.mapNotNull { it.seriesId }.distinct()
        if (orderedSeriesIds.isEmpty()) return Result.success(emptyList())

        return runCatching {
            val seriesById = getWatchedSeriesById(orderedSeriesIds)
            orderedSeriesIds.mapNotNull(seriesById::get)
                .filter { item -> item.watchedTmdbKey() != null }
                .distinctBy { item -> item.watchedTmdbKey() }
        }
    }

    private suspend fun getWatchedSeriesById(seriesIds: List<String>): Map<String, BaseItemDto> {
        return seriesIds.distinct()
            .mapNotNull { seriesId -> getItemById(seriesId).getOrNull() }
            .filter { item -> item.id != null && !item.name.isNullOrBlank() && item.type == "Series" }
            .associateBy { item -> item.id.orEmpty() }
    }

    private fun BaseItemDto.watchedEpisodeTmdbKey(seriesById: Map<String, BaseItemDto>): String? {
        val seriesTmdb = seriesId?.let(seriesById::get)?.tmdbProviderId() ?: return null
        val season = parentIndexNumber ?: return null
        val episode = indexNumber ?: return null
        return "Episode:tmdb:$seriesTmdb:s$season:e$episode"
    }

    private fun BaseItemDto.watchedTmdbKey(): String? {
        return tmdbProviderId()?.let { "${type.orEmpty()}:tmdb:$it" }
    }

    private fun BaseItemDto.tmdbProviderId(): String? {
        return providerIds.orEmpty()
            .entries
            .firstOrNull { (key, value) -> key.equals("Tmdb", ignoreCase = true) && value.isNotBlank() }
            ?.value
    }

    suspend fun getItemsForPerson(
        personId: String,
        limit: Int = 500
    ): Result<List<BaseItemDto>> {
        return getUserItems(
            personIds = personId,
            includeItemTypes = "Movie,Series,Episode",
            recursive = true,
            sortBy = "SortName",
            sortOrder = "Ascending",
            limit = limit,
            fields = "Genres,CommunityRating,CriticRating,ProductionYear,Overview,SeriesName,SeriesId,ParentIndexNumber,IndexNumber,EpisodeCount,RecursiveItemCount,ChildCount,UserData,DateCreated,PremiereDate,OfficialRating,RunTimeTicks,MediaSources,SortName"
        ).map { result ->
            result.items
                .orEmpty()
                .filter { it.id != null && !it.name.isNullOrBlank() }
                .distinctBy { it.id }
        }
    }

    suspend fun getFavoriteItems(
        includeItemTypes: String? = "Movie,Series,Episode",
        limit: Int? = null,
        startIndex: Int? = null
    ): Result<QueryResult<BaseItemDto>> {
        return getUserItems(
            includeItemTypes = includeItemTypes,
            recursive = true,
            sortBy = "DateCreated",
            sortOrder = "Descending",
            limit = limit,
            startIndex = startIndex,
            filters = "IsFavorite",
            fields = "SeriesName,SeriesId,EpisodeCount,RecursiveItemCount,ChildCount,IndexNumber,ParentIndexNumber,ProductionYear,RunTimeTicks,Overview,DateCreated"
        )
    }

    suspend fun setFavoriteStatus(itemId: String, isFavorite: Boolean): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = if (isFavorite) {
                api.markAsFavorite(userId = userId, itemId = itemId)
            } else {
                api.unmarkAsFavorite(userId = userId, itemId = itemId)
            }

            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(
                    Exception(
                        "Failed to ${if (isFavorite) "favorite" else "unfavorite"} item: ${response.code()} - ${response.message()}"
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun setPlayedStatus(itemId: String, isPlayed: Boolean): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = if (isPlayed) {
                api.markAsPlayed(userId = userId, itemId = itemId)
            } else {
                api.unmarkAsPlayed(userId = userId, itemId = itemId)
            }

            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(
                    Exception(
                        "Failed to ${if (isPlayed) "mark item watched" else "mark item unwatched"}: ${response.code()} - ${response.message()}"
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun setSeriesPlayedStatus(seriesId: String, isPlayed: Boolean): Result<Unit> {
        return setPlayedStatus(itemId = seriesId, isPlayed = isPlayed)
    }

    suspend fun refreshItemMetadata(
        itemId: String,
        recursive: Boolean = true,
        metadataRefreshMode: String = "Default",
        imageRefreshMode: String = "Default",
        replaceAllMetadata: Boolean = false
    ): Result<Unit> {
        return try {
            val api = getLongRunningApi()
                ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = NetworkModule.withoutLineFailover {
                api.refreshItem(
                    itemId = itemId,
                    recursive = recursive,
                    metadataRefreshMode = metadataRefreshMode,
                    imageRefreshMode = imageRefreshMode,
                    replaceAllMetadata = replaceAllMetadata
                )
            }
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception("Failed to refresh item: ${response.code()} - ${response.message()}"))
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun deleteLibraryItem(itemId: String): Result<Unit> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.deleteItem(itemId)
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception("Failed to delete item: ${response.code()} - ${response.message()}"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun setItemLocked(itemId: String, locked: Boolean): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val itemResponse = api.getItemById(userId = userId, itemId = itemId)
            val item = itemResponse.body()
                ?: return Result.failure(Exception(string(R.string.media_error_fetch_item_failed, itemResponse.code())))
            val response = api.updateItem(itemId, item.copy(lockData = locked))
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception("Failed to update lock: ${response.code()} - ${response.message()}"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun clearItemIdentification(itemId: String): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val itemResponse = api.getItemById(userId = userId, itemId = itemId)
            val item = itemResponse.body()
                ?: return Result.failure(Exception(string(R.string.media_error_fetch_item_failed, itemResponse.code())))
            val response = api.updateItem(itemId, item.copy(providerIds = emptyMap()))
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception("Failed to remove identification: ${response.code()} - ${response.message()}"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * 识别：用名称/年份/外部 ID 向服务端的元数据提供方搜索候选。
     *
     * @param searchType RemoteSearch 路径段，见 [com.vela.data.model.remoteSearchTypeFor]
     */
    suspend fun searchRemoteMetadata(
        itemId: String,
        searchType: String,
        searchInfo: com.vela.data.model.RemoteSearchInfo
    ): Result<List<com.vela.data.model.RemoteSearchResult>> = remoteMetadataCall(
        action = "search metadata",
        longRunning = true
    ) { api ->
        api.remoteSearch(
            searchType = searchType,
            query = com.vela.data.model.RemoteSearchQuery(itemId = itemId, searchInfo = searchInfo)
        )
    }.map { it.orEmpty() }

    /** 应用识别结果；服务端在返回前会同步完成元数据刷新与图片替换。 */
    suspend fun applyRemoteMetadata(
        itemId: String,
        result: com.vela.data.model.RemoteSearchResult,
        replaceAllImages: Boolean
    ): Result<Unit> = remoteMetadataCall(
        action = "apply metadata",
        longRunning = true
    ) { api ->
        api.applyRemoteSearchResult(itemId, result, replaceAllImages)
    }.map { }

    suspend fun getRemoteImageProviders(itemId: String): Result<List<com.vela.data.model.RemoteImageProviderInfo>> =
        remoteMetadataCall(
            action = "load remote image providers",
            longRunning = true
        ) { api ->
            api.getRemoteImageProviders(itemId)
        }.map { it.orEmpty() }

    suspend fun getRemoteImages(
        itemId: String,
        imageType: com.vela.data.model.RemoteImageType,
        providerName: String? = null,
        includeAllLanguages: Boolean = false,
        startIndex: Int? = null,
        limit: Int? = null
    ): Result<com.vela.data.model.RemoteImageResult> = remoteMetadataCall(
        action = "load remote images",
        longRunning = true
    ) { api ->
        api.getRemoteImages(
            itemId = itemId,
            imageType = imageType.apiValue,
            providerName = providerName,
            includeAllLanguages = includeAllLanguages,
            startIndex = startIndex,
            limit = limit
        )
    }.map { it ?: com.vela.data.model.RemoteImageResult() }

    suspend fun downloadRemoteImage(
        itemId: String,
        imageType: com.vela.data.model.RemoteImageType,
        image: com.vela.data.model.RemoteImageInfo
    ): Result<Unit> {
        val url = image.url?.takeIf { it.isNotBlank() }
            ?: return Result.failure(IllegalArgumentException("Remote image has no url"))
        return remoteMetadataCall(
            action = "download remote image",
            longRunning = true
        ) { api ->
            api.downloadRemoteImage(
                itemId = itemId,
                imageType = imageType.apiValue,
                imageUrl = url,
                providerName = image.providerName
            )
        }.map { }
    }

    suspend fun getExternalIdInfos(itemId: String): Result<List<com.vela.data.model.ExternalIdInfo>> =
        remoteMetadataCall("load external ids") { api -> api.getExternalIdInfos(itemId) }.map { it.orEmpty() }

    suspend fun getItemImages(itemId: String): Result<List<com.vela.data.model.ItemImageInfo>> =
        remoteMetadataCall("load item images") { api -> api.getItemImages(itemId) }.map { it.orEmpty() }

    /**
     * 调整同类型图片顺序；跨多位移动时按相邻位置逐步交换，确保 Jellyfin（交换语义）与 Emby（插入移动语义）结果一致。
     */
    suspend fun updateItemImageIndex(
        itemId: String,
        imageType: String,
        imageIndex: Int,
        newIndex: Int
    ): Result<Unit> {
        if (imageIndex == newIndex) return Result.success(Unit)
        val step = if (newIndex > imageIndex) 1 else -1
        var current = imageIndex
        while (current != newIndex) {
            val next = current + step
            val stepResult = remoteMetadataCall("reorder images") { api ->
                api.updateItemImageIndex(itemId, imageType, current, next)
            }.map { }
            if (stepResult.isFailure) return stepResult
            current = next
        }
        return Result.success(Unit)
    }

    suspend fun deleteItemImage(itemId: String, imageType: String, imageIndex: Int?): Result<Unit> =
        remoteMetadataCall("delete image") { api -> api.deleteItemImage(itemId, imageType, imageIndex) }.map { }

    /**
     * 上传本地图片。Base64 编码在后台线程完成，大图（数 MB）不会占用主线程。
     *
     * @param mimeType 例如 `image/jpeg`、`image/png`
     */
    suspend fun uploadItemImage(
        itemId: String,
        imageType: String,
        bytes: ByteArray,
        mimeType: String
    ): Result<Unit> {
        val encoded = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Default) {
            android.util.Base64.encodeToString(bytes, android.util.Base64.NO_WRAP)
        }
        return remoteMetadataCall("upload image", longRunning = true) { api ->
            api.uploadItemImage(itemId, imageType, encoded, mimeType)
        }.map { }
    }

    /** 读取条目的原始 JSON，供元数据编辑整份回写。 */
    suspend fun getItemJson(itemId: String): Result<kotlinx.serialization.json.JsonObject> {
        val session = getApiSession()
            ?: return Result.failure(Exception(string(R.string.data_error_user_id_not_available)))
        return remoteMetadataCall("load item", session = session) { api ->
            api.getItemJson(session.userId, itemId)
        }.mapCatching {
            it ?: error("Empty item response")
        }
    }

    suspend fun updateItemJson(itemId: String, item: kotlinx.serialization.json.JsonObject): Result<Unit> =
        remoteMetadataCall("update item") { api -> api.updateItemJson(itemId, item) }.map { }

    suspend fun searchRemoteSubtitles(
        itemId: String,
        language: String,
        mediaSourceId: String?
    ): Result<List<com.vela.data.model.RemoteSubtitleInfo>> =
        remoteMetadataCall("search subtitles", longRunning = true) { api ->
            api.searchRemoteSubtitles(itemId, language, mediaSourceId)
        }.map { it.orEmpty() }

    suspend fun downloadRemoteSubtitle(itemId: String, subtitleId: String, mediaSourceId: String?): Result<Unit> =
        remoteMetadataCall("download subtitle", longRunning = true) { api ->
            api.downloadRemoteSubtitle(itemId, subtitleId, mediaSourceId)
        }.map { }

    suspend fun deleteSubtitle(itemId: String, mediaSourceId: String?, streamIndex: Int): Result<Unit> =
        remoteMetadataCall("delete subtitle") { api ->
            api.deleteSubtitle(itemId, mediaSourceId, streamIndex)
        }.map { }

    suspend fun getCultures(): Result<List<com.vela.data.model.CultureInfo>> =
        remoteMetadataCall("load cultures") { api -> api.getCultures() }.map { it.orEmpty() }

    /**
     * 管理接口的统一包装：非 2xx 转为带状态码的 [HttpStatusException]，便于界面区分无权限。
     *
     * @param longRunning 涉及服务端同步访问外部元数据/图片/字幕提供方时置为 true，
     *   使用更长的读写与总超时并抑制线路故障切换，避免外部刮削慢被误判成服务器失联。
     */
    private suspend inline fun <T> remoteMetadataCall(
        action: String,
        longRunning: Boolean = false,
        session: ApiSession? = null,
        crossinline call: suspend (com.vela.data.api.MediaServerApi) -> com.vela.data.network.ApiResponse<T>
    ): Result<T?> {
        return try {
            val api = session?.api ?: (if (longRunning) getLongRunningApi() else getApi())
                ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = if (longRunning) {
                NetworkModule.withoutLineFailover { call(api) }
            } else {
                call(api)
            }
            if (response.isSuccessful) {
                Result.success(response.body())
            } else {
                Result.failure(
                    HttpStatusException(
                        statusCode = response.code(),
                        message = "Failed to $action: ${response.code()} - ${response.message()}"
                    )
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getPlaylists(): Result<List<BaseItemDto>> {
        return getUserItems(
            includeItemTypes = "Playlist",
            recursive = true,
            sortBy = "SortName",
            sortOrder = "Ascending",
            fields = "ChildCount,RecursiveItemCount,UserData"
        ).map { result ->
            result.items.orEmpty().filter { it.id != null && !it.name.isNullOrBlank() }
        }
    }

    suspend fun addItemsToPlaylist(playlistId: String, itemIds: List<String>): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.addToPlaylist(
                playlistId = playlistId,
                ids = itemIds.joinToString(","),
                userId = userId
            )
            if (response.isSuccessful) Result.success(Unit)
            else Result.failure(Exception("Failed to add to playlist: ${response.code()} - ${response.message()}"))
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun createPlaylistWithItems(name: String, itemIds: List<String>): Result<String?> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.createPlaylist(
                name = name,
                ids = itemIds.joinToString(","),
                userId = userId
            )
            if (response.isSuccessful) Result.success(response.body()?.id)
            else Result.failure(Exception("Failed to create playlist: ${response.code()} - ${response.message()}"))
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun addItemsToCollection(collectionId: String, itemIds: List<String>): Result<Unit> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.addToCollection(
                collectionId = collectionId,
                ids = itemIds.joinToString(",")
            )
            if (response.isSuccessful) Result.success(Unit)
            else Result.failure(Exception("Failed to add to collection: ${response.code()} - ${response.message()}"))
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun createCollectionWithItems(name: String, itemIds: List<String>): Result<String?> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.createCollection(
                name = name,
                ids = itemIds.joinToString(",")
            )
            if (response.isSuccessful) Result.success(response.body()?.id)
            else Result.failure(Exception("Failed to create collection: ${response.code()} - ${response.message()}"))
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun resolvePlayableItemId(item: BaseItemDto): Result<String> {
        val itemId = item.id?.takeIf { it.isNotBlank() }
            ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
        if (!item.type.equals("Series", ignoreCase = true)) {
            return Result.success(itemId)
        }
        return getEpisodes(seriesId = itemId).mapCatching { episodes ->
            episodes
                .sortedWith(
                    compareBy<BaseItemDto>(
                        { it.parentIndexNumber ?: Int.MAX_VALUE },
                        { it.indexNumber ?: Int.MAX_VALUE }
                    )
                )
                .firstOrNull { !it.id.isNullOrBlank() }
                ?.id
                ?: throw IllegalStateException("No playable episodes")
        }
    }

    private suspend fun loadUserViews(session: ApiSession, includeHidden: Boolean? = null) = coroutineScope {
        val user = async { getCurrentUser(session).getOrNull() }
        val response = session.api.getUserViews(session.userId, includeHidden = includeHidden)
        if (!response.isSuccessful || response.body() == null) {
            user.cancel()
            response to null
        } else {
            response to user.await()?.configuration
        }
    }

    suspend fun getUserViews(): Result<QueryResult<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            val (response, configuration) = loadUserViews(session)
            if (response.isSuccessful && response.body() != null) {
                val queryResult = response.body()!!
                val orderedViewIds = configuration?.orderedViews
                val excludedIds = configuration?.myMediaExcludes.orEmpty().toSet()
                val views = queryResult.items
                    ?.orderedViews(orderedViewIds)
                    ?.filter { view -> view.id !in excludedIds }

                Result.success(queryResult.copy(items = views))
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_views_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getManageableUserViews(): Result<List<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            val (response, configuration) = loadUserViews(session, includeHidden = true)
            if (response.isSuccessful && response.body() != null) {
                val orderedViewIds = configuration?.orderedViews
                Result.success(
                    response.body()!!
                        .items
                        .orEmpty()
                        .filter { library ->
                            val type = library.type
                            val collectionType = library.collectionType
                            !library.id.isNullOrBlank() &&
                                !library.name.isNullOrBlank() &&
                                collectionType != "boxsets" &&
                                collectionType != "playlists" &&
                                collectionType != "folders" &&
                                (type == "CollectionFolder" || type == "Folder")
                        }
                        .orderedViews(orderedViewIds)
                )
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_views_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getLibrarySortPreferences(parentId: String): Result<DisplayPreferencesDto> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val displayPreferencesId = parentId.takeIf { it.isNotBlank() } ?: return Result.failure(
                Exception(string(R.string.data_error_api_not_available))
            )
            val response = api.getDisplayPreferences(
                displayPreferencesId = displayPreferencesId,
                userId = userId,
                client = DISPLAY_PREFERENCES_CLIENT
            )
            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_info_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun saveLibrarySortPreferences(
        parentId: String,
        sortBy: String,
        sortOrder: String
    ): Result<Unit> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val displayPreferencesId = parentId.takeIf { it.isNotBlank() } ?: return Result.failure(
                Exception(string(R.string.data_error_api_not_available))
            )
            val current = api.getDisplayPreferences(
                displayPreferencesId = displayPreferencesId,
                userId = userId,
                client = DISPLAY_PREFERENCES_CLIENT
            ).body()
            val response = api.updateDisplayPreferences(
                displayPreferencesId = displayPreferencesId,
                userId = userId,
                client = DISPLAY_PREFERENCES_CLIENT,
                preferences = (current ?: DisplayPreferencesDto()).copy(
                    id = current?.id ?: displayPreferencesId,
                    sortBy = sortBy,
                    sortOrder = sortOrder,
                    client = DISPLAY_PREFERENCES_CLIENT,
                    customPrefs = (current?.customPrefs ?: emptyMap()) + mapOf(
                        "SortBy" to sortBy,
                        "SortOrder" to sortOrder
                    )
                )
            )
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_info_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun setLibraryHidden(libraryId: String, hidden: Boolean): Result<Unit> {
        val targetId = libraryId.takeIf { it.isNotBlank() }
            ?: return Result.failure(Exception(string(R.string.data_error_user_id_not_available)))
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val (api, userId) = session
            val current = getCurrentUser(session).getOrNull()?.configuration
                ?: return Result.failure(Exception(string(R.string.data_error_user_id_not_available)))
            val excludes = current.myMediaExcludes.orEmpty().toMutableSet()
            if (hidden) {
                excludes.add(targetId)
            } else {
                excludes.remove(targetId)
            }
            val response = api.updateUserConfiguration(
                userId = userId,
                configuration = current.copy(myMediaExcludes = excludes.toList())
            )
            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_user_info_failed, response.code())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun List<BaseItemDto>.orderedViews(orderedViewIds: List<String>?): List<BaseItemDto> {
        val orderedLookup = orderedViewIds
            .orEmpty()
            .mapIndexedNotNull { index, viewId ->
                viewId.takeIf { it.isNotBlank() }?.let { it to index }
            }
            .toMap()

        if (orderedLookup.isEmpty()) return this

        return mapIndexed { originalIndex, item -> originalIndex to item }
            .sortedWith(
                compareBy<Pair<Int, BaseItemDto>> { (_, item) ->
                    orderedLookup[item.id] ?: Int.MAX_VALUE
                }.thenBy { (originalIndex, _) ->
                    originalIndex
                }
            )
            .map { (_, item) -> item }
    }

    suspend fun getHomeLibrarySections(
        maxLibraries: Int? = null,
        itemsPerLibrary: Int = 20
    ): Result<List<HomeLibrarySectionData>> = coroutineScope {
        val viewsResult = getUserViews()
        viewsResult.fold(
            onSuccess = { queryResult ->
                val libraries = queryResult.items
                    .orEmpty()
                    .asSequence()
                    .filter { library ->
                        val libraryId = library.id
                        val libraryName = library.name
                        val type = library.type
                        val collectionType = library.collectionType
                        libraryId != null &&
                            !libraryName.isNullOrBlank() &&
                            collectionType != "boxsets" &&
                            collectionType != "playlists" &&
                            collectionType != "folders" &&
                            (type == "CollectionFolder" || type == "Folder") &&
                            (collectionType == "movies" || collectionType == "tvshows" || collectionType == null)
                    }
                    .distinctBy { it.id }
                    .let { sequence ->
                        if (maxLibraries != null) sequence.take(maxLibraries) else sequence
                    }
                    .toList()

                if (libraries.isEmpty()) {
                    return@fold Result.success(emptyList<HomeLibrarySectionData>())
                }

                val session = getApiSession() ?: return@fold Result.failure(
                    Exception(string(R.string.data_error_session_not_available))
                )
                val fields = "SeriesName,SeriesId,EpisodeCount,RecursiveItemCount,ChildCount,ProductionYear,EndDate,IndexNumber,ParentIndexNumber,UserData"
                val sectionFetchSemaphore = Semaphore(4)

                val sections = libraries.map { library ->
                    async(Dispatchers.IO) {
                        sectionFetchSemaphore.withPermit {
                            val libraryId = library.id ?: return@withPermit null
                            val includeItemTypes = when (library.collectionType) {
                                "movies" -> "Movie"
                                "tvshows" -> "Episode,Series"
                                else -> "Movie,Series,Episode"
                            }

                            val latestItemsResponse = runCatching {
                                session.api.getLatestItems(
                                    userId = session.userId,
                                    parentId = libraryId,
                                    includeItemTypes = includeItemTypes,
                                    limit = itemsPerLibrary,
                                    fields = fields
                                )
                            }.getOrNull()

                            val latestItems: List<BaseItemDto> =
                                if (latestItemsResponse?.isSuccessful == true) {
                                    latestItemsResponse.body().orEmpty()
                                } else {
                                    emptyList()
                                }

                            val items = latestItems
                                .asSequence()
                                .filter { it.id != null && !it.name.isNullOrBlank() }
                                .distinctBy { it.id }
                                .toList()

                            HomeLibrarySectionData(
                                library = library,
                                items = items
                            )
                        }
                    }
                }.awaitAll()
                    .filterNotNull()
                    .filter { it.items.isNotEmpty() }

                Result.success(sections)
            },
            onFailure = { error ->
                Result.failure(error)
            }
        )
    }

    private suspend fun getImageAuthState(): ImageAuthState {
        val preferences = dataStore.data.first()
        return updateCachedImageAuthState(
            serverUrl = preferences[SERVER_URL_KEY]?.takeIf { it.isNotBlank() },
            serverType = serverTypeOf(preferences[SERVER_TYPE_KEY])
        )
    }

    /**
     * 零协程同步构建图片 URL 快路径：直接读取内存会话快照，避免每张海报卡片在滚动时额外启动 IO 协程与二次重组。
     * 仅在冷启动尚未预热会话或切换服务器瞬态不一致时返回 null，由调用方回退到挂起版 [getImageUrlString]。
     */
    fun getImageUrlStringFast(
        itemId: String,
        imageType: String = "Primary",
        width: Int? = null,
        height: Int? = null,
        quality: Int? = 90,
        enableImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): String? {
        if (itemId.isBlank()) return null
        val snapshot = AuthRepositoryProvider.getInstance(context).getActiveSessionSnapshot()
        val snapshotUrl = snapshot.serverUrl?.takeIf { it.isNotBlank() }
        val snapshotType = serverTypeOf(snapshot.serverType)
        val cached = cachedImageAuthState
        val authState = when {
            cached != null && !cached.serverUrl.isNullOrBlank() -> {
                if (
                    snapshotUrl != null &&
                    (
                        !sameServerUrl(cached.serverUrl, snapshotUrl) ||
                            (snapshotType != null && cached.serverType != null && cached.serverType != snapshotType)
                        )
                ) {
                    return null
                }
                cached
            }
            snapshotUrl != null -> ImageAuthState(serverUrl = snapshotUrl, serverType = snapshotType)
            else -> cachedSessionConfig?.let { ImageAuthState(it.serverUrl, it.serverType) } ?: return null
        }
        return buildImageUrlString(
            authState = authState,
            itemId = itemId,
            imageType = imageType,
            width = width,
            height = height,
            quality = quality,
            enableImageEnhancers = enableImageEnhancers,
            imageTag = imageTag
        )
    }

    suspend fun getImageUrlString(
        itemId: String,
        imageType: String = "Primary",
        width: Int? = null,
        height: Int? = null,
        quality: Int? = 90,
        enableImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): String? {
        return buildImageUrlString(
            authState = getImageAuthState(),
            itemId = itemId,
            imageType = imageType,
            width = width,
            height = height,
            quality = quality,
            enableImageEnhancers = enableImageEnhancers,
            imageTag = imageTag
        )
    }

    private fun buildImageUrlString(
        authState: ImageAuthState,
        itemId: String,
        imageType: String,
        width: Int?,
        height: Int?,
        quality: Int?,
        enableImageEnhancers: Boolean,
        imageTag: String?
    ): String? {
        val serverUrl = authState.serverUrl
        if (serverUrl.isNullOrEmpty() || itemId.isBlank()) {
            return null
        }
        if (authState.serverType == ServerType.PEACH) {
            return peachImageUrl(serverUrl, itemId, imageType, imageTag)
        }

        val queryParams = ArrayList<Pair<String, String?>>(6)
        width?.let { queryParams.add((if (height == null) "maxWidth" else "fillWidth") to it.toString()) }
        height?.let { queryParams.add((if (width == null) "maxHeight" else "fillHeight") to it.toString()) }
        quality?.let { queryParams.add("quality" to it.toString()) }
        imageTag?.takeIf { it.isNotBlank() }?.let { queryParams.add("tag" to it) }
        if (!enableImageEnhancers) {
            queryParams.add("HasImageEnhancers" to "false")
            queryParams.add("EnableImageEnhancers" to "false")
        }
        return buildServerUrl(baseUrl = serverUrl, encodedPath = "Items/$itemId/Images/$imageType", queryParams = queryParams)
    }

    /**
     * 解析远程候选图（`RemoteImageInfo.thumbnailUrl`/`url` 或 `RemoteSearchResult.imageUrl`）的预览地址对：
     * - 返回 `primaryUrl to fallbackUrl`；
     * - 相对地址按当前服务器补全并附带认证参数；
     * - Emby 优先走官方 `Images/Remote` 服务端代理，失败回退直连（解决手机端无法直连 TMDB/Fanart/插件地址）；
     * - Jellyfin 10.9+ 已移除 `Images/Remote`，优先直连原地址，失败时回退代理以兼容旧版或内网代理。
     */
    suspend fun resolveRemoteImagePreviewUrls(rawUrl: String?): Pair<String, String?>? {
        val trimmed = rawUrl?.trim()?.takeIf { it.isNotEmpty() } ?: return null
        val config = getSessionConfig()
        val baseUrl = config?.serverUrl?.takeIf { it.isNotBlank() }
        val token = config?.accessToken?.takeIf { it.isNotBlank() }
        val serverType = config?.serverType
        val isAbsoluteHttp = trimmed.startsWith("http://", ignoreCase = true) ||
            trimmed.startsWith("https://", ignoreCase = true)
        if (!isAbsoluteHttp) {
            val resolved = baseUrl?.let { getServerUrl(it, trimmed) } ?: return null
            val authed = if (
                token != null &&
                !resolved.contains("api_key=", ignoreCase = true) &&
                !resolved.contains("ApiKey=", ignoreCase = true)
            ) {
                Uri.parse(resolved).buildUpon()
                    .appendQueryParameter(serverType.tokenQueryParameter, token)
                    .build()
                    .toString()
            } else {
                resolved
            }
            return authed to null
        }
        if (baseUrl == null || serverType == ServerType.PEACH) {
            return trimmed to null
        }
        val proxyUrl = buildServerUrl(
            baseUrl = baseUrl,
            encodedPath = "Images/Remote",
            queryParams = listOf(
                "imageUrl" to trimmed,
                serverType.tokenQueryParameter to token
            )
        )
        return if (serverType == ServerType.EMBY) {
            proxyUrl to trimmed
        } else {
            trimmed to proxyUrl
        }
    }

    /** Peach 没有 Logo；海报、缩略图与背景都取官方封面或预览拼图，背景取大图档。 */
    private fun peachImageUrl(serverUrl: String, itemId: String, imageType: String, imageTag: String?): String? {
        if (imageType.equals("Logo", ignoreCase = true)) return null
        return PeachImageUrls.imageUrl(
            baseUrl = serverUrl,
            itemId = itemId,
            imageTag = imageTag,
            coverKey = PeachArtwork.coverKey(itemId),
            large = imageType.equals("Backdrop", ignoreCase = true)
        )
    }

    suspend fun getTmdbLogoUrl(item: BaseItemDto): String? = withContext(Dispatchers.IO) {
        val lookupItem = if (item.type.equals("Episode", ignoreCase = true) && !item.seriesId.isNullOrBlank()) {
            getItemById(item.seriesId!!).getOrNull() ?: item
        } else {
            item
        }
        val tmdbId = lookupItem.providerIds
            ?.entries
            ?.firstOrNull { (key, value) ->
                key.equals("tmdb", ignoreCase = true) && value.isNotBlank()
            }
            ?.value
            ?: return@withContext null
        val tmdbType = when {
            lookupItem.type.equals("Series", ignoreCase = true) -> "tv"
            lookupItem.type.equals("Movie", ignoreCase = true) -> "movie"
            else -> return@withContext null
        }
        tmdbApi.titleLogoUrl(tmdbType, tmdbId)
    }

    suspend fun getTmdbExtras(item: BaseItemDto): List<MediaExtra> = withContext(Dispatchers.IO) {
        val lookupItem = if (item.type.equals("Episode", ignoreCase = true) && !item.seriesId.isNullOrBlank()) {
            getItemById(item.seriesId!!).getOrNull() ?: item
        } else {
            item
        }
        val tmdbId = lookupItem.providerIds
            ?.entries
            ?.firstOrNull { (key, value) ->
                key.equals("tmdb", ignoreCase = true) && value.isNotBlank()
            }
            ?.value
            ?: return@withContext emptyList()
        val tmdbType = when {
            lookupItem.type.equals("Series", ignoreCase = true) -> "tv"
            lookupItem.type.equals("Movie", ignoreCase = true) -> "movie"
            else -> return@withContext emptyList()
        }
        tmdbApi.fetchExtras(tmdbType, tmdbId)
    }

    fun getImageUrl(
        itemId: String,
        imageType: String = "Primary",
        width: Int? = null,
        height: Int? = null,
        quality: Int? = 90,
        enableImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): Flow<String?> {
        return imageAuthStateFlow.map { authState ->
            val serverUrl = authState.serverUrl
            if (serverUrl != null && itemId.isNotEmpty() && authState.serverType == ServerType.PEACH) {
                peachImageUrl(serverUrl, itemId, imageType, imageTag)
            } else if (serverUrl != null && itemId.isNotEmpty()) {
                val queryParams = mutableListOf<Pair<String, String?>>()
                width?.let { queryParams.add((if (height == null) "maxWidth" else "fillWidth") to it.toString()) }
                height?.let { queryParams.add((if (width == null) "maxHeight" else "fillHeight") to it.toString()) }
                quality?.let { queryParams.add("quality" to it.toString()) }
                imageTag?.takeIf { it.isNotBlank() }?.let { queryParams.add("tag" to it) }
                if (!enableImageEnhancers) {
                    queryParams.add("HasImageEnhancers" to "false")
                    queryParams.add("EnableImageEnhancers" to "false")
                }
                buildServerUrl(baseUrl = serverUrl, encodedPath = "Items/$itemId/Images/$imageType", queryParams = queryParams)
            } else {
                null
            }
        }
    }

    fun getBackdropImageUrl(
        itemId: String,
        imageIndex: Int = 0,
        width: Int? = null,
        height: Int? = null,
        quality: Int? = 90,
        enableImageEnhancers: Boolean = true,
        imageTag: String? = null
    ): Flow<String?> {
        return imageAuthStateFlow.map { authState ->
            val serverUrl = authState.serverUrl
            if (serverUrl != null && itemId.isNotEmpty() && authState.serverType == ServerType.PEACH) {
                peachImageUrl(serverUrl, itemId, "Backdrop", imageTag)
            } else if (serverUrl != null && itemId.isNotEmpty()) {
                val queryParams = mutableListOf<Pair<String, String?>>()
                width?.let { queryParams.add((if (height == null) "maxWidth" else "fillWidth") to it.toString()) }
                height?.let { queryParams.add((if (width == null) "maxHeight" else "fillHeight") to it.toString()) }
                quality?.let { queryParams.add("quality" to it.toString()) }
                imageTag?.takeIf { it.isNotBlank() }?.let { queryParams.add("tag" to it) }
                if (!enableImageEnhancers) {
                    queryParams.add("HasImageEnhancers" to "false")
                    queryParams.add("EnableImageEnhancers" to "false")
                }
                buildServerUrl(baseUrl = serverUrl, encodedPath = "Items/$itemId/Images/Backdrop/$imageIndex", queryParams = queryParams)
            } else {
                null
            }
        }
    }

    suspend fun getRecentlyAddedMovies(limit: Int = 10): Result<List<BaseItemDto>> {
        return getLatestItems(
            includeItemTypes = "Movie",
            limit = limit,
            fields = "ChildCount,RecursiveItemCount,EpisodeCount,Genres,CommunityRating,ProductionYear,Overview"
        )
    }

    suspend fun getRecentlyAddedSeries(limit: Int = 10): Result<List<BaseItemDto>> {
        return getLatestItems(
            includeItemTypes = "Series",
            limit = limit,
            fields = "ChildCount,RecursiveItemCount,EpisodeCount,Genres,CommunityRating,ProductionYear,Overview"
        )
    }

    suspend fun getRecentlyAddedEpisodes(limit: Int = 10): Result<List<BaseItemDto>> {
        return getLatestItems(
            includeItemTypes = "Episode",
            limit = limit
        )
    }

    suspend fun getGenres(
        parentId: String? = null,
        includeItemTypes: String? = null,
        recursive: Boolean? = true,
        sortBy: String? = "SortName",
        sortOrder: String? = "Ascending"
    ): Result<List<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getGenres(
                userId = userId,
                parentId = parentId,
                includeItemTypes = includeItemTypes,
                recursive = recursive,
                sortBy = sortBy,
                sortOrder = sortOrder,
                enableTotalRecordCount = true,
                enableImages = false
            )

            if (response.isSuccessful && response.body() != null) {
                val body = response.body()!!
                val items = body.items ?: emptyList()

                Result.success(items)
            } else {
                val errorMsg = "Failed to fetch genres: ${response.code()} - ${response.message()}"

                Result.failure(Exception(errorMsg))
            }
        } catch (e: Exception) {

            Result.failure(e)
        }
    }

    /**
     * Get filtered genres like the official Jellyfin web client
     * This filters out redundant individual genres when compound genres exist
     */
    suspend fun getFilteredGenres(
        parentId: String? = null,
        includeItemTypes: String? = null,
        recursive: Boolean? = true,
        sortBy: String? = "SortName",
        sortOrder: String? = "Ascending"
    ): Result<List<BaseItemDto>> {
        return try {
            val genresResult = getGenres(parentId, includeItemTypes, recursive, sortBy, sortOrder)

            genresResult.fold(
                onSuccess = { genres ->
                    val filteredGenres = filterRedundantGenres(genres, includeItemTypes)
                    Result.success(filteredGenres)
                },
                onFailure = { exception ->
                    Result.failure(exception)
                }
            )
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Filter out redundant individual genres when compound genres exist
     * Based on how the official Jellyfin web client handles genre display
     */
    private fun filterRedundantGenres(genres: List<BaseItemDto>, includeItemTypes: String? = null): List<BaseItemDto> {
        val genreNames = genres.mapNotNull { it.name }.toSet()

        // Define compound genre patterns and their individual components
        // Based on common TMDB/TVDB genre patterns
        val compoundGenreMap = mapOf(
            "Action & Adventure" to setOf("Action", "Adventure"),
            "Sci-Fi & Fantasy" to setOf("Sci-Fi", "Science Fiction", "Fantasy", "Sci Fi", "SciFi"),
            "Crime & Mystery" to setOf("Crime", "Mystery"),
            "Comedy & Drama" to setOf("Comedy", "Drama"),
            "Horror & Thriller" to setOf("Horror", "Thriller"),
            "Romance & Drama" to setOf("Romance", "Drama"),
            "War & Politics" to setOf("War", "Politics"),
            "Kids & Family" to setOf("Kids", "Family", "Children"),
            "News & Documentary" to setOf("News", "Documentary"),
            "Reality & Talk Show" to setOf("Reality", "Talk Show", "Talk"),
            "Soap & Drama" to setOf("Soap", "Drama")
        )

        // Additional genre consolidation rules (prefer one over the other)
        val genreConsolidationMap = mapOf(
            "Talk" to setOf("Talk-Show", "Talk Show"),
            "Reality" to setOf("Reality TV", "Reality-TV"),
            "Mystery" to setOf("Thriller"),
            "Animation" to setOf("Anime")
        )

        // Find which compound genres actually exist in the data
        val existingCompoundGenres = genreNames.filter { genreName ->
            compoundGenreMap.keys.any { compound ->
                genreName.equals(compound, ignoreCase = true)
            }
        }

        // Collect all individual genres that should be filtered out
        val genresToFilter = mutableSetOf<String>()
        existingCompoundGenres.forEach { compoundGenre ->
            compoundGenreMap.entries.find {
                it.key.equals(compoundGenre, ignoreCase = true)
            }?.value?.let { individuals ->
                genresToFilter.addAll(individuals)
            }
        }

        // Also handle any other " & " patterns dynamically
        val dynamicCompoundGenres = genreNames.filter {
            it.contains(" & ") && !compoundGenreMap.keys.any { compound ->
                it.equals(compound, ignoreCase = true)
            }
        }

        dynamicCompoundGenres.forEach { compound ->
            val parts = compound.split(" & ").map { it.trim() }
            genresToFilter.addAll(parts)
        }

        // Apply genre consolidation rules
        genreConsolidationMap.forEach { (preferredGenre, genresToMerge) ->
            // If the preferred genre exists, filter out the genres to merge
            if (genreNames.any { it.equals(preferredGenre, ignoreCase = true) }) {
                genresToFilter.addAll(genresToMerge)
            }
        }

        // Additional filtering for TV Shows - exclude Romance and Game Show
        val tvShowExcludedGenres = setOf("Romance", "Game Show", "Game-Show")
        val isTVShows = includeItemTypes?.contains("Series", ignoreCase = true) == true

        // Filter the genres
        return genres.filter { genre ->
            val genreName = genre.name ?: return@filter false

            // Exclude specific genres for TV Shows
            if (isTVShows && tvShowExcludedGenres.any { it.equals(genreName, ignoreCase = true) }) {
                return@filter false
            }

            // Always keep compound genres
            if (genreName.contains(" & ")) {
                true
            } else {
                // Keep individual genres only if they're not part of any compound genre
                !genresToFilter.any { filterGenre ->
                    genreName.equals(filterGenre, ignoreCase = true)
                }
            }
        }.sortedBy { it.name } // Sort alphabetically for consistent display
    }

    suspend fun getItemsByGenre(
        genreId: String,
        includeItemTypes: String? = null,
        limit: Int? = 20
    ): Result<List<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))

            val response = session.api.getItemsByGenre(
                userId = session.userId,
                genreIds = genreId,
                includeItemTypes = includeItemTypes,
                recursive = true,
                limit = limit,
                sortBy = "DateCreated",
                sortOrder = "Descending",
                fields = "Genres,RecursiveItemCount,ChildCount,EpisodeCount,ProductionYear,PremiereDate,EndDate,SeriesName,SeriesId"
            )

            if (response.isSuccessful && response.body() != null) {
                val body = response.body()!!
                val items = body.items ?: emptyList()

                Result.success(items)
            } else {
                val errorMsg = "Failed to fetch items by genreId '$genreId': ${response.code()} - ${response.message()}"

                Result.failure(Exception(errorMsg))
            }
        } catch (e: Exception) {
            Result.failure(Exception(string(R.string.media_error_fetch_items_by_genre_failed, genreId, e.message.orEmpty()), e))
        }
    }

    suspend fun getResumeItemsPage(
        parentId: String? = null,
        includeItemTypes: String? = "Movie,Series,Episode",
        limit: Int? = null,
        startIndex: Int? = null,
        fields: String? = "ChildCount,RecursiveItemCount,EpisodeCount,SeriesName,SeriesId,ProductionYear,ProviderIds"
    ): Result<QueryResult<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))

            val response = session.api.getResumeItems(
                userId = session.userId,
                parentId = parentId,
                includeItemTypes = includeItemTypes,
                limit = limit,
                startIndex = startIndex,
                recursive = true,
                sortBy = "DatePlayed",
                sortOrder = "Descending",
                fields = fields
            )

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_resume_items_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getResumeItems(
        parentId: String? = null,
        includeItemTypes: String? = "Movie,Series,Episode",
        limit: Int? = null,
        startIndex: Int? = null,
        fields: String? = "ChildCount,RecursiveItemCount,EpisodeCount,SeriesName,SeriesId,ProductionYear,ProviderIds"
    ): Result<List<BaseItemDto>> {
        return getResumeItemsPage(
            parentId = parentId,
            includeItemTypes = includeItemTypes,
            limit = limit,
            startIndex = startIndex,
            fields = fields
        ).map { it.items ?: emptyList() }
    }

    suspend fun getNextUpItemsPage(
        seriesId: String? = null,
        parentId: String? = null,
        limit: Int? = null,
        startIndex: Int? = null,
        fields: String? = "Overview,SeriesName,SeriesId,SeasonName,SeasonId,ProviderIds,ProductionYear"
    ): Result<QueryResult<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            val legacyNextUp = if (session.serverType == ServerType.EMBY) true else null

            val response = session.api.getNextUp(
                userId = session.userId,
                seriesId = seriesId,
                parentId = parentId,
                limit = limit,
                startIndex = startIndex,
                legacyNextUp = legacyNextUp,
                fields = fields,
                enableUserData = true,
                enableImages = true
            )

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_next_up_items_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getNextUpItems(
        seriesId: String? = null,
        parentId: String? = null,
        limit: Int? = null,
        startIndex: Int? = null,
        fields: String? = "Overview,SeriesName,SeriesId,SeasonName,SeasonId,ProviderIds,ProductionYear"
    ): Result<List<BaseItemDto>> {
        return getNextUpItemsPage(
            seriesId = seriesId,
            parentId = parentId,
            limit = limit,
            startIndex = startIndex,
            fields = fields
        ).map { it.items ?: emptyList() }
    }

    suspend fun getSeasons(seriesId: String): Result<List<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getSeasons(
                seriesId = seriesId,
                userId = userId,
                fields = "ChildCount,RecursiveItemCount,EpisodeCount"
            )

            if (response.isSuccessful && response.body() != null) {
                val queryResult = response.body()!!
                Result.success(queryResult.items ?: emptyList())
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_seasons_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getEpisodes(
        seriesId: String,
        seasonId: String? = null,
        limit: Int? = null,
        startIndex: Int? = null,
        adjacentTo: String? = null
    ): Result<List<BaseItemDto>> {
        return try {
            val (api, userId) = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val response = api.getEpisodes(
                seriesId = seriesId,
                userId = userId,
                seasonId = seasonId,
                fields = "Overview,MediaStreams,SeriesName,SeriesId,SeasonName,SeasonId,UserData,RunTimeTicks,IndexNumber,ParentIndexNumber,PremiereDate",
                limit = limit,
                startIndex = startIndex,
                adjacentTo = adjacentTo
            )

            if (response.isSuccessful && response.body() != null) {
                val queryResult = response.body()!!
                Result.success(queryResult.items ?: emptyList())
            } else {
                Result.failure(Exception(string(R.string.media_error_fetch_episodes_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * 读取 Jellyfin / Emby 的媒体片段，用于跳过片头和片尾。
     *
     * 先按当前服务器的路径请求，404 时再试另一条兼容路径。
     *
     * @param itemId 媒体条目 Id
     * @return 服务器给出的片段；未登录或两边都没有该接口时为 null
     */
    suspend fun getServerPlaybackSegments(itemId: String): PlaybackSegments? {
        if (itemId.isBlank()) return null
        val config = getSessionConfig() ?: return null
        val endpoints = if (config.serverType == com.vela.data.network.ServerType.EMBY) {
            listOf("Items/$itemId/MediaSegments", "MediaSegments/$itemId")
        } else {
            listOf("MediaSegments/$itemId", "Items/$itemId/MediaSegments")
        }
        for (endpoint in endpoints) {
            val body = authorizedGetText(config, endpoint) ?: continue
            return parseMediaSegments(body)
        }
        return null
    }

    /**
     * 找出当前集的上一集和下一集。
     *
     * 优先用两边都支持的 AdjacentTo，只取相邻几集。旧服务器忽略该参数时，再按季集序号分页查找。
     *
     * @param currentItemId 正在播放的条目 Id
     * @return 相邻集 Id；不是剧集或服务器没有相邻集时为空
     */
    suspend fun getEpisodeNavigationIds(currentItemId: String): EpisodeNavigationIds {
        val currentItem = getItemById(currentItemId).getOrNull()
            ?: return EpisodeNavigationIds()
        if (!currentItem.type.equals("Episode", ignoreCase = true)) return EpisodeNavigationIds()

        val seriesId = currentItem.seriesId ?: return EpisodeNavigationIds()
        val adjacent = getEpisodes(seriesId = seriesId, adjacentTo = currentItemId, limit = 3)
            .getOrNull()
            .orEmpty()
            .sortedWith(episodeOrder)
        if (adjacent.any { it.id == currentItemId }) {
            return navigationAround(currentItemId, adjacent)
        }

        val orderedEpisodes = loadEpisodePages(seriesId)
        if (orderedEpisodes.isEmpty()) return EpisodeNavigationIds()
        return navigationAround(currentItemId, orderedEpisodes)
    }

    private suspend fun loadEpisodePages(seriesId: String): List<BaseItemDto> {
        val pageSize = 200
        val episodes = mutableListOf<BaseItemDto>()
        var startIndex = 0
        while (startIndex <= 5_000) {
            val page = getEpisodes(
                seriesId = seriesId,
                limit = pageSize,
                startIndex = startIndex
            ).getOrNull().orEmpty()
            if (page.isEmpty()) break
            episodes += page
            if (page.size < pageSize) break
            startIndex += page.size
        }
        return episodes.sortedWith(episodeOrder)
    }

    private fun navigationAround(currentItemId: String, episodes: List<BaseItemDto>): EpisodeNavigationIds {
        val currentIndex = episodes.indexOfFirst { it.id == currentItemId }
        if (currentIndex < 0) return EpisodeNavigationIds()
        return EpisodeNavigationIds(
            previousEpisodeId = episodes.getOrNull(currentIndex - 1)?.id
                ?.takeIf { it.isNotBlank() && it != currentItemId },
            nextEpisodeId = episodes.getOrNull(currentIndex + 1)?.id
                ?.takeIf { it.isNotBlank() && it != currentItemId }
        )
    }

    private suspend fun authorizedGetText(
        config: SessionConfig,
        encodedPath: String
    ): String? {
        return authorizedGetBytes(config, encodedPath)?.let { bytes ->
            runCatching { bytes.toString(Charsets.UTF_8) }.getOrNull()?.takeIf { it.isNotBlank() }
        }
    }

    private suspend fun authorizedGetBytes(
        config: SessionConfig,
        encodedPath: String
    ): ByteArray? {
        val url = buildServerUrl(baseUrl = config.serverUrl, encodedPath = encodedPath)
        return withContext(Dispatchers.IO) {
            runCatching {
                val request = Request.Builder()
                    .url(url)
                    .header("User-Agent", STRM_PLAYBACK_USER_AGENT)
                    .apply {
                        config.accessToken?.takeIf { it.isNotBlank() }?.let { token ->
                            header(
                                "Authorization",
                                com.vela.data.model.AuthHeaderDto.fromServerType(
                                    serverType = config.serverType,
                                    deviceId = NetworkModule.getClientDeviceId(),
                                    version = DataModuleConfig.CLIENT_VERSION,
                                    accessToken = token
                                ).asHeaderValue()
                            )
                        }
                    }
                    .build()
                strmPeekClient.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) return@runCatching null
                    response.body?.bytes()?.takeIf { it.isNotEmpty() }
                }
            }.getOrNull()
        }
    }

    suspend fun getNextEpisodeId(currentItemId: String): String? {
        return getEpisodeNavigationIds(currentItemId).nextEpisodeId
    }

    suspend fun getCurrentUser(): Result<UserDto> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            getCurrentUser(session)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private suspend fun getCurrentUser(session: ApiSession): Result<UserDto> {
        return try {
            val response = session.api.getUserById(session.userId)

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                val statusCode = response.code()
                Result.failure(
                    HttpStatusException(
                        statusCode = statusCode,
                        statusMessage = response.message(),
                        message = string(R.string.media_error_fetch_user_info_failed, statusCode)
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getUserProfileImageUrl(primaryImageTag: String? = null): String? {
        val config = getSessionConfig()
        val serverUrl = config?.serverUrl
        val userId = config?.userId
        if (config?.serverType == ServerType.PEACH) return null

        return if (serverUrl != null && userId != null) {
            buildServerUrl(
                baseUrl = serverUrl,
                encodedPath = "Users/$userId/Images/Primary",
                queryParams = listOf("tag" to primaryImageTag)
            )
        } else {
            null
        }
    }

    // Player-related methods

    private fun findCachedPlaybackInfo(
        key: PlaybackInfoCacheKey,
        nowMs: Long = System.currentTimeMillis()
    ): PlaybackInfoResponse? {
        playbackInfoCache[key]?.let { entry ->
            if (nowMs - entry.cachedAtMs <= PLAYBACK_INFO_CACHE_TTL_MS) {
                return entry.response
            }
            playbackInfoCache.remove(key, entry)
        }
        // 详情页静默探测未指定 mediaSourceId 时，若紧接着按版本原画直放 STRM 或挂载盘文件，可直接复用已探测结果。
        if (
            key.mediaSourceId != null &&
            key.maxStreamingBitrate == null &&
            key.maxVideoWidth == null &&
            key.audioStreamIndex == null &&
            key.subtitleStreamIndex == null &&
            key.audioTranscodeMode == AudioTranscodeMode.AUTO
        ) {
            val baseKey = key.copy(mediaSourceId = null)
            playbackInfoCache[baseKey]?.let { entry ->
                if (nowMs - entry.cachedAtMs <= PLAYBACK_INFO_CACHE_TTL_MS) {
                    val sources = entry.response.mediaSources.orEmpty()
                    val matched = sources.firstOrNull { it.id == key.mediaSourceId }
                    val reusableDirectPlay = matched != null && (
                        matched.strmOriginalPlaybackUrl() != null ||
                            (matched.supportsDirectPlay == true && !matched.isDiscImage() && !matched.mediaStreams.isNullOrEmpty())
                        )
                    if (reusableDirectPlay) {
                        return entry.response
                    }
                } else {
                    playbackInfoCache.remove(baseKey, entry)
                }
            }
        }
        return null
    }

    private fun storeCachedPlaybackInfo(
        key: PlaybackInfoCacheKey,
        response: PlaybackInfoResponse,
        nowMs: Long = System.currentTimeMillis()
    ) {
        if (playbackInfoCache.size >= PLAYBACK_INFO_CACHE_MAX_SIZE) {
            playbackInfoCache.entries.removeIf { nowMs - it.value.cachedAtMs > PLAYBACK_INFO_CACHE_TTL_MS }
            if (playbackInfoCache.size >= PLAYBACK_INFO_CACHE_MAX_SIZE) {
                val oldest = playbackInfoCache.entries.minByOrNull { it.value.cachedAtMs }?.key
                if (oldest != null) playbackInfoCache.remove(oldest)
            }
        }
        playbackInfoCache[key] = PlaybackInfoCacheEntry(response = response, cachedAtMs = nowMs)
    }

    /**
     * Get playback information for a media item
     */
    suspend fun getPlaybackInfo(
        itemId: String,
        maxStreamingBitrate: Int? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        mediaSourceId: String? = null,
        maxVideoWidth: Int? = null
    ): Result<com.vela.data.model.PlaybackInfoResponse> {
        return try {
            val config = getSessionConfig() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            loadPlaybackInfo(config, itemId, maxStreamingBitrate, audioStreamIndex, subtitleStreamIndex,
                audioTranscodeMode, mediaSourceId, maxVideoWidth)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private suspend fun loadPlaybackInfo(
        config: SessionConfig,
        itemId: String,
        maxStreamingBitrate: Int? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        mediaSourceId: String? = null,
        maxVideoWidth: Int? = null
    ): Result<PlaybackInfoResponse> {
        return try {
            val userId = config.userId
            val serverUrl = config.serverUrl
            val normalizedAudioStreamIndex = audioStreamIndex?.takeIf { it >= 0 }
            val normalizedSubtitleStreamIndex = normalizeSubtitleStreamIndex(subtitleStreamIndex)
            val cacheKey = PlaybackInfoCacheKey(
                generation = config.generation,
                baseUrl = serverUrl,
                userId = userId,
                itemId = itemId,
                mediaSourceId = mediaSourceId,
                maxStreamingBitrate = maxStreamingBitrate,
                audioStreamIndex = normalizedAudioStreamIndex,
                subtitleStreamIndex = normalizedSubtitleStreamIndex,
                audioTranscodeMode = audioTranscodeMode,
                maxVideoWidth = maxVideoWidth
            )
            findCachedPlaybackInfo(cacheKey)?.let { cached ->
                return Result.success(cached)
            }

            // 合并并发中的同参数请求（如详情页后台探测未返回时用户立即点击播放）。
            val existingDeferred = inFlightPlaybackInfo[cacheKey]
            if (existingDeferred != null) {
                try {
                    return existingDeferred.await()
                } catch (e: CancellationException) {
                    if (!currentCoroutineContext().isActive) throw e
                    // 前序发起方（如退出详情页）被取消时，当前协程继续独立发起请求。
                }
            }
            if (
                mediaSourceId != null &&
                maxStreamingBitrate == null &&
                maxVideoWidth == null &&
                normalizedAudioStreamIndex == null &&
                normalizedSubtitleStreamIndex == null &&
                audioTranscodeMode == AudioTranscodeMode.AUTO
            ) {
                val baseDeferred = inFlightPlaybackInfo[cacheKey.copy(mediaSourceId = null)]
                if (baseDeferred != null) {
                    try {
                        val probed = baseDeferred.await().getOrNull()
                        val matched = probed?.mediaSources.orEmpty().firstOrNull { it.id == mediaSourceId }
                        if (probed != null && matched != null && matched.strmOriginalPlaybackUrl() != null) {
                            return Result.success(probed)
                        }
                    } catch (e: CancellationException) {
                        if (!currentCoroutineContext().isActive) throw e
                    }
                }
            }
            val deferred = CompletableDeferred<Result<PlaybackInfoResponse>>()
            val raced = inFlightPlaybackInfo.putIfAbsent(cacheKey, deferred)
            if (raced != null) {
                try {
                    return raced.await()
                } catch (e: CancellationException) {
                    if (!currentCoroutineContext().isActive) throw e
                }
            }

            val result = try {
                val api = longRunningApi(config, PLAYBACK_INFO_TIMEOUT_MS)
                // 最大码率只是服务端决策的上限，不能因此无条件关闭直播放能力。
                // 否则所有配置过码率上限的媒体都会变成 HLS，内嵌字幕轨和容器 PTS 随之丢失。
                val enableDirectPlay = true
                val enableDirectStream = true
                val enableTranscoding = true
                val deviceProfile = PlaybackDeviceProfileFactory.create(
                    maxStreamingBitrate = maxStreamingBitrate?.toLong(),
                    audioTranscodeMode = audioTranscodeMode,
                    maxVideoWidth = maxVideoWidth,
                    capabilities = DeviceDecodeCapabilityProbe.probe(context)
                )
                // POST 携带 DeviceProfile，是字幕交付方式与直播放能力的唯一事实源；GET 仅用于旧服务端回退。
                val playbackInfoRequest = PlaybackInfoRequest(
                    userId = userId,
                    mediaSourceId = mediaSourceId,
                    maxStreamingBitrate = maxStreamingBitrate?.toLong(),
                    audioStreamIndex = normalizedAudioStreamIndex,
                    subtitleStreamIndex = normalizedSubtitleStreamIndex,
                    enableDirectPlay = enableDirectPlay,
                    enableDirectStream = enableDirectStream,
                    enableTranscoding = enableTranscoding,
                    deviceProfile = deviceProfile
                )

                // PlaybackInfo 在 STRM/挂载盘下慢响应属于服务端探测耗时，不计入多线路故障切换。
                val postResponse = NetworkModule.withoutLineFailover {
                    api.getPlaybackInfoPost(
                        itemId = itemId,
                        request = playbackInfoRequest
                    )
                }

                val fetched = if (postResponse.isSuccessful && postResponse.body() != null) {
                    val responseBody = PlaybackUrlBuilder.playbackInfoUrls(
                        serverUrl = serverUrl,
                        playbackInfo = postResponse.body()!!
                    )
                    storeCachedPlaybackInfo(cacheKey, responseBody)
                    Result.success(responseBody)
                } else {
                    val getResponse = NetworkModule.withoutLineFailover {
                        api.getPlaybackInfoGet(
                            itemId = itemId,
                            userId = userId,
                            maxStreamingBitrate = maxStreamingBitrate,
                            audioStreamIndex = normalizedAudioStreamIndex,
                            subtitleStreamIndex = normalizedSubtitleStreamIndex,
                            enableDirectPlay = enableDirectPlay,
                            enableDirectStream = enableDirectStream,
                            enableTranscoding = enableTranscoding
                        )
                    }

                    if (getResponse.isSuccessful && getResponse.body() != null) {
                        val responseBody = PlaybackUrlBuilder.playbackInfoUrls(
                            serverUrl = serverUrl,
                            playbackInfo = getResponse.body()!!
                        )
                        storeCachedPlaybackInfo(cacheKey, responseBody)
                        Result.success(responseBody)
                    } else {
                        Result.failure(
                            Exception(
                                "Failed to fetch playback info: POST ${postResponse.code()} / GET ${getResponse.code()}"
                            )
                        )
                    }
                }
                deferred.complete(fetched)
                fetched
            } catch (e: CancellationException) {
                deferred.cancel(e)
                throw e
            } catch (e: Exception) {
                val failure = Result.failure<PlaybackInfoResponse>(e)
                deferred.complete(failure)
                failure
            } finally {
                inFlightPlaybackInfo.remove(cacheKey, deferred)
                if (!deferred.isCompleted) {
                    deferred.cancel()
                }
            }
            result
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Build authenticated direct-download request data for DownloadManager.
     */
    suspend fun getItemDownloadRequest(itemId: String): Result<ItemDownloadRequest> {
        return try {
            val config = getSessionConfig() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            if (config.serverType == ServerType.PEACH) {
                val item = getItemById(itemId).getOrNull()
                // 下载复用外部播放的限时票据地址：单作品、6 小时有效，不携带长期凭据。
                return Result.success(
                    ItemDownloadRequest(
                        itemId = itemId,
                        displayName = item?.name?.takeIf { it.isNotBlank() } ?: "peach_$itemId",
                        downloadUrl = peachExternalPlaybackUrl(itemId),
                        authToken = null,
                        fileExtension = item?.container,
                        estimatedBytes = item?.mediaSources?.firstOrNull()?.size ?: 0L,
                        serverType = ServerType.PEACH
                    )
                )
            }
            val serverUrl = config.serverUrl
            val accessToken = config.accessToken
            if (accessToken.isNullOrBlank()) {
                return Result.failure(Exception(string(R.string.data_error_access_token_not_available)))
            }

            val item = getItemById(itemId).getOrNull()
            val itemDisplayName = item?.name?.takeIf { it.isNotBlank() }
            val itemExtension = when {
                !item?.container.isNullOrBlank() -> item?.container
                else -> item?.path
                    ?.substringAfterLast('.', missingDelimiterValue = "")
                    ?.takeIf { it.isNotBlank() }
            }?.trimStart('.')
                ?.lowercase()

            val needsPlaybackInfo = itemDisplayName.isNullOrBlank() || itemExtension.isNullOrBlank()
            val mediaSource = if (needsPlaybackInfo) {
                loadPlaybackInfo(config, itemId).getOrNull()?.mediaSources?.firstOrNull()
            } else {
                null
            }

            val displayName = itemDisplayName
                ?: mediaSource?.name?.takeIf { it.isNotBlank() }
                ?: "vela_$itemId"

            val extension = itemExtension
                ?: mediaSource?.container
                    ?.trimStart('.')
                    ?.lowercase()

            val downloadUrl = buildServerUrl(
                baseUrl = serverUrl,
                encodedPath = "Items/$itemId/Download",
                queryParams = listOf("name" to displayName)
            )

            Result.success(
                ItemDownloadRequest(
                    itemId = itemId,
                    displayName = displayName,
                    downloadUrl = downloadUrl,
                    authToken = accessToken,
                    serverType = config.serverType,
                    fileExtension = extension
                )
            )
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getTranscodedDownloadRequest(
        itemId: String,
        maxBitrate: Int,
        maxHeight: Int,
        audioStreamIndex: Int? = null,
        startTimeTicks: Long? = null
    ): Result<ItemDownloadRequest> {
        return try {
            val config = getSessionConfig()
                ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
            if (config.serverType == ServerType.PEACH) return getItemDownloadRequest(itemId)
            val serverUrl = config.serverUrl
            val accessToken = config.accessToken
            if (accessToken.isNullOrBlank()) {
                return Result.failure(Exception(string(R.string.data_error_access_token_not_available)))
            }

            val item = getItemById(itemId).getOrNull()
            val displayName = item?.name?.takeIf { it.isNotBlank() } ?: "vela_$itemId"

            val playbackInfo = loadPlaybackInfo(
                config = config,
                itemId = itemId,
                maxStreamingBitrate = maxBitrate
            ).getOrElse {
                return Result.failure(it)
            }

            val mediaSource = playbackInfo.mediaSources?.firstOrNull()
                ?: return Result.failure(Exception("No media source available"))

            val mediaSourceId = mediaSource.id ?: itemId
            val container = "mp4"
            val audioBitrate = 192_000

            val queryParams = mutableListOf<Pair<String, String?>>(
                "mediaSourceId" to mediaSourceId,
                "VideoCodec" to "h264",
                "AudioCodec" to "aac",
                "VideoBitRate" to maxBitrate.toString(),
                "AudioBitRate" to audioBitrate.toString(),
                "MaxHeight" to maxHeight.toString(),
                "TranscodingMaxAudioChannels" to "2",
                "EnableAutoStreamCopy" to "true",
                "AllowVideoStreamCopy" to "true",
                "AllowAudioStreamCopy" to "true",
                "BreakOnNonKeyFrames" to "true",
                "PlaySessionId" to playbackInfo.playSessionId
            )
            if (audioStreamIndex != null) {
                queryParams.add("AudioStreamIndex" to audioStreamIndex.toString())
            }
            if (startTimeTicks != null && startTimeTicks > 0L) {
                queryParams.add("StartTimeTicks" to startTimeTicks.toString())
            }

            val downloadUrl = buildServerUrl(
                baseUrl = serverUrl,
                encodedPath = "Videos/$itemId/stream.$container",
                queryParams = queryParams
            )

            val runtimeTicks = item?.runTimeTicks ?: mediaSource.runTimeTicks ?: 0L
            val runtimeSeconds = runtimeTicks / 10_000_000.0
            val sourceBitrate = mediaSource.bitrate ?: 0
            val effectiveVideoBitrate = if (sourceBitrate > 0) {
                minOf(maxBitrate, sourceBitrate)
            } else {
                maxBitrate
            }
            val estimatedBytes = ((effectiveVideoBitrate.toLong() + audioBitrate) * runtimeSeconds / 8.0).toLong()
                .coerceAtLeast(0L)

            Result.success(
                ItemDownloadRequest(
                    itemId = itemId,
                    displayName = displayName,
                    downloadUrl = downloadUrl,
                    authToken = accessToken,
                    serverType = config.serverType,
                    fileExtension = container,
                    estimatedBytes = estimatedBytes,
                    isTranscodeResume = startTimeTicks != null && startTimeTicks > 0L
                )
            )
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getPlaybackRequest(
        itemId: String,
        maxStreamingBitrate: Int? = null,
        maxStreamingHeight: Int? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        playbackInfo: com.vela.data.model.PlaybackInfoResponse? = null,
        includeAccessToken: Boolean = false,
        mediaSourceId: String? = null,
        forceTranscode: Boolean = false
    ): Result<PlaybackRequest> {
        val config = getSessionConfig() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
        if (config.serverType == ServerType.PEACH) {
            return getPeachPlaybackRequest(config, itemId, mediaSourceId, playbackInfo)
        }
        val authContext = createPlaybackAuthContext(config)
        val activePlaybackInfo = playbackInfo ?: run {
            val playbackInfoResult = loadPlaybackInfo(
                config = config,
                itemId = itemId,
                maxStreamingBitrate = maxStreamingBitrate,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                audioTranscodeMode = audioTranscodeMode,
                mediaSourceId = mediaSourceId
            )
            if (playbackInfoResult.isFailure) {
                return Result.failure(
                    playbackInfoResult.exceptionOrNull() ?: Exception(string(R.string.data_error_playback_info_failed))
                )
            }
            playbackInfoResult.getOrNull()
        } ?: return Result.failure(Exception(string(R.string.data_error_playback_info_not_available)))

        val playbackInfo = resolveStrmPlaybackInfo(itemId, activePlaybackInfo, authContext, mediaSourceId)
        return PlaybackUrlBuilder.createLocalPlaybackRequest(
            context = context,
            authContext = authContext,
            itemId = itemId,
            playbackInfo = playbackInfo,
            options = PlaybackStreamOptions(
                maxStreamingBitrate = maxStreamingBitrate,
                maxStreamingHeight = maxStreamingHeight,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                audioTranscodeMode = audioTranscodeMode,
                includeAccessToken = includeAccessToken,
                preferStrmOriginalPath = activePreferStrmOriginalPath(),
                mediaSourceId = mediaSourceId,
                forceTranscode = forceTranscode
            )
        )
    }

    suspend fun getCastStreamingUrl(
        itemId: String,
        maxStreamingBitrate: Int? = null,
        maxStreamingHeight: Int? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        playbackInfo: com.vela.data.model.PlaybackInfoResponse? = null,
        mediaSourceId: String? = null
    ): Result<String> {
        val config = getSessionConfig() ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
        if (config.serverType == ServerType.PEACH) {
            return runCatching { peachExternalPlaybackUrl(itemId) }
        }
        val authContext = createPlaybackAuthContext(config)
        val activePlaybackInfo = playbackInfo ?: run {
            val playbackInfoResult = loadPlaybackInfo(
                config = config,
                itemId = itemId,
                maxStreamingBitrate = maxStreamingBitrate,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                audioTranscodeMode = audioTranscodeMode,
                mediaSourceId = mediaSourceId
            )
            if (playbackInfoResult.isFailure) {
                return Result.failure(
                    playbackInfoResult.exceptionOrNull() ?: Exception(string(R.string.data_error_playback_info_failed))
                )
            }
            playbackInfoResult.getOrNull()
        } ?: return Result.failure(Exception(string(R.string.data_error_playback_info_not_available)))

        val playbackInfo = resolveStrmPlaybackInfo(itemId, activePlaybackInfo, authContext, mediaSourceId)
        return PlaybackUrlBuilder.createCastStreamingUrl(
            context = context,
            authContext = authContext,
            itemId = itemId,
            playbackInfo = playbackInfo,
            options = PlaybackStreamOptions(
                maxStreamingBitrate = maxStreamingBitrate,
                maxStreamingHeight = maxStreamingHeight,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                audioTranscodeMode = audioTranscodeMode,
                preferStrmOriginalPath = activePreferStrmOriginalPath(),
                mediaSourceId = mediaSourceId
            )
        )
    }

    /** 当前会话是 Peach 时的适配器；否则为 null。 */
    suspend fun peachApi(): PeachMediaServerApi? = getApiSession()?.api as? PeachMediaServerApi

    /**
     * Peach 选流：`/api/stream-plan` 按会话返回 range 直链或 HLS 列表，播放器带 Peach 的
     * 鉴权头请求。会话 ID 取自 PlaybackInfo 的 `playSessionId`，停止上报时据此释放服务端转码。
     */
    private suspend fun getPeachPlaybackRequest(
        config: SessionConfig,
        itemId: String,
        mediaSourceId: String?,
        playbackInfo: PlaybackInfoResponse?
    ): Result<PlaybackRequest> {
        val api = apiSession(config).api as? PeachMediaServerApi
            ?: return Result.failure(Exception(string(R.string.data_error_session_not_available)))
        val credentialHeaders = (PeachCredential.decode(config.accessToken) ?: PeachCredential.Open).headers()
        // 关注帖子与库外预告片不经选流，直接播放代理地址。
        try {
            api.directStreamUrl(itemId)?.let { url ->
                return Result.success(PlaybackRequest(url = url, requestHeaders = credentialHeaders))
            }
        } catch (error: PeachApiException) {
            return Result.failure(Exception(error.message, error))
        }
        val assetId = PeachIds.assetId(mediaSourceId) ?: PeachIds.assetId(itemId)
            ?: return Result.failure(Exception(string(R.string.data_error_no_media_source_available)))
        val session = playbackInfo?.playSessionId ?: UUID.randomUUID().toString()
        return try {
            val plan = api.streamPlan(assetId, session)
            Result.success(PlaybackRequest(url = api.peach.absoluteUrl(plan.src), requestHeaders = credentialHeaders))
        } catch (error: PeachApiException) {
            val message = when (error.status) {
                415 -> string(R.string.data_error_peach_disc_image)
                410 -> string(R.string.data_error_peach_stream_cancelled)
                else -> error.message
            }
            Result.failure(Exception(message, error))
        }
    }

    /** Peach 外部播放票据：投屏、外部播放器与下载共用，地址里不含长期凭据。 */
    suspend fun peachExternalPlaybackUrl(itemId: String): String {
        val api = peachApi() ?: throw IllegalStateException(string(R.string.data_error_session_not_available))
        val assetId = PeachIds.assetId(itemId) ?: throw IllegalArgumentException(string(R.string.data_error_no_media_source_available))
        val ticket = api.peach.post("/api/external-playback", query = listOf("id" to assetId))
        val path = ticket["url"]?.let { (it as? kotlinx.serialization.json.JsonPrimitive)?.content }
            ?: throw IllegalStateException(string(R.string.data_error_playback_info_not_available))
        return api.peach.absoluteUrl(path)
    }

    private suspend fun resolveStrmPlaybackInfo(
        itemId: String,
        playbackInfo: PlaybackInfoResponse,
        authContext: PlaybackAuthContext,
        mediaSourceId: String? = null
    ): PlaybackInfoResponse {
        val sources = playbackInfo.mediaSources.orEmpty()
        val source = playbackInfo.selectedMediaSource(mediaSourceId) ?: return playbackInfo
        if (!source.isStrmSource()) return playbackInfo
        if (source.strmOriginalPlaybackUrl() != null) return playbackInfo
        val resolvedUrl = fetchStrmPlaylistUrl(itemId, authContext) ?: return playbackInfo
        val rewritten = source.copy(path = resolvedUrl)
        val rewrittenSources = sources.map { candidate ->
            if (candidate.id == source.id) rewritten else candidate
        }
        return playbackInfo.copy(mediaSources = rewrittenSources)
    }

    private suspend fun fetchStrmPlaylistUrl(
        itemId: String,
        authContext: PlaybackAuthContext
    ): String? {
        val downloadUrl = buildServerUrl(
            baseUrl = authContext.serverUrl,
            encodedPath = "Items/$itemId/Download"
        )
        return withContext(Dispatchers.IO) {
            runCatching {
                val request = Request.Builder()
                    .url(downloadUrl)
                    .header("Range", "bytes=0-${STRM_PLAYLIST_PEEK_BYTES - 1}")
                    .header("User-Agent", STRM_PLAYBACK_USER_AGENT)
                    .apply {
                        authContext.accessToken?.takeIf { it.isNotBlank() }?.let { token ->
                            header("Authorization", com.vela.data.model.AuthHeaderDto.fromServerType(
                                serverType = authContext.serverType,
                                deviceId = authContext.deviceId,
                                version = authContext.clientVersion,
                                accessToken = token
                            ).asHeaderValue())
                        }
                    }
                    .build()
                strmPeekClient.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) return@runCatching null
                    val contentType = response.header("Content-Type").orEmpty()
                    if (contentType.startsWith("video/", ignoreCase = true) ||
                        contentType.startsWith("audio/", ignoreCase = true)
                    ) {
                        return@runCatching null
                    }
                    val source = response.body?.source() ?: return@runCatching null
                    source.request(STRM_PLAYLIST_PEEK_BYTES)
                    val size = minOf(source.buffer.size, STRM_PLAYLIST_PEEK_BYTES)
                    if (size <= 0L) return@runCatching null
                    parseStrmPlaylistUrl(source.readString(size, StandardCharsets.UTF_8))
                }
            }.getOrNull()
        }
    }

    /**
     * Get available audio tracks for a media item
     */
    suspend fun getAudioTracks(itemId: String): Result<List<com.vela.data.model.MediaStream>> {
        return try {
            val playbackInfoResult = getPlaybackInfo(itemId)
            if (playbackInfoResult.isFailure) {
                return Result.failure(playbackInfoResult.exceptionOrNull() ?: Exception(string(R.string.data_error_playback_info_failed)))
            }

            val playbackInfo = playbackInfoResult.getOrNull()
            val mediaSource = playbackInfo?.mediaSources?.firstOrNull()
            val audioStreams = mediaSource?.mediaStreams?.filter { it.type == "Audio" } ?: emptyList()

            Result.success(audioStreams)
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Get available video tracks for a media item
     */
    suspend fun getVideoTracks(itemId: String): Result<List<com.vela.data.model.MediaStream>> {
        return try {
            val playbackInfoResult = getPlaybackInfo(itemId)
            if (playbackInfoResult.isFailure) {
                return Result.failure(playbackInfoResult.exceptionOrNull() ?: Exception(string(R.string.data_error_playback_info_failed)))
            }

            val playbackInfo = playbackInfoResult.getOrNull()
            val mediaSource = playbackInfo?.mediaSources?.firstOrNull()
            val videoStreams = mediaSource?.mediaStreams?.filter { it.type == "Video" } ?: emptyList()

            Result.success(videoStreams)
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Get available subtitle tracks for a media item
     */
    suspend fun getSubtitleTracks(itemId: String): Result<List<com.vela.data.model.MediaStream>> {
        return try {
            val playbackInfoResult = getPlaybackInfo(itemId)
            if (playbackInfoResult.isFailure) {
                return Result.failure(playbackInfoResult.exceptionOrNull() ?: Exception(string(R.string.data_error_playback_info_failed)))
            }

            val playbackInfo = playbackInfoResult.getOrNull()
            val mediaSource = playbackInfo?.mediaSources?.firstOrNull()
            val subtitleStreams = mediaSource?.mediaStreams?.filter { it.type == "Subtitle" } ?: emptyList()

            Result.success(subtitleStreams)
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getTmdbTitleDetail(tmdbId: String, mediaType: String): Result<BaseItemDto> {
        val normalizedType = if (mediaType.equals("tv", ignoreCase = true)) "tv" else "movie"
        val detail = tmdbApi.titleDetail(normalizedType, tmdbId)
            ?: return Result.failure(Exception("Title details unavailable"))
        val title = detail.title?.takeIf { it.isNotBlank() }
            ?: detail.name?.takeIf { it.isNotBlank() }
            ?: return Result.failure(Exception("Title details unavailable"))
        val releaseDate = detail.releaseDate?.takeIf { it.isNotBlank() }
            ?: detail.firstAirDate?.takeIf { it.isNotBlank() }
        val runtimeMinutes = (detail.runtime ?: detail.episodeRunTime.firstOrNull())?.takeIf { it > 0 }

        return Result.success(
            BaseItemDto(
                id = SeerrItemIds.detailId(tmdbId, normalizedType),
                name = title,
                overview = detail.overview?.takeIf { it.isNotBlank() },
                type = if (normalizedType == "tv") "Series" else "Movie",
                productionYear = releaseDate?.take(4)?.toIntOrNull(),
                premiereDate = releaseDate,
                communityRating = detail.voteAverage?.toFloat(),
                runTimeTicks = runtimeMinutes?.toLong()?.times(600_000_000L),
                genres = detail.genres.mapNotNull { genre -> genre.name?.takeIf { it.isNotBlank() } },
                taglines = listOfNotNull(detail.tagline?.takeIf { it.isNotBlank() }),
                providerIds = mapOf("tmdb" to tmdbId),
                imageUrl = tmdbImageUrl(detail.posterPath, "w780"),
                backdropImageUrl = tmdbImageUrl(detail.backdropPath, "w1280")
            )
        )
    }

    private fun tmdbImageUrl(path: String?, size: String): String? {
        val cleaned = path?.takeIf { it.isNotBlank() } ?: return null
        return "https://image.tmdb.org/t/p/$size/${cleaned.removePrefix("/")}"
    }

    suspend fun findLocalItemIdsByTmdb(tmdbIds: List<String>): Map<String, String> {
        val ids = tmdbIds.filter { it.isNotBlank() }.distinct()
        if (ids.isEmpty()) return emptyMap()
        return try {
            val (api, userId) = getApiSession() ?: return emptyMap()
            val result = mutableMapOf<String, String>()
            ids.chunked(20).forEach { batch ->
                val response = api.getUserItems(
                    userId = userId,
                    includeItemTypes = "Movie,Series",
                    recursive = true,
                    limit = batch.size * 2,
                    anyProviderIdEquals = batch.joinToString(",") { "Tmdb.$it" },
                    fields = "ProviderIds"
                )
                response.body()?.items.orEmpty().forEach { item ->
                    val tmdb = item.providerIds?.entries
                        ?.firstOrNull { (key, value) -> key.equals("tmdb", ignoreCase = true) && value.isNotBlank() }
                        ?.value
                    val localId = item.id?.takeIf { it.isNotBlank() }
                    if (tmdb != null && localId != null && !result.containsKey(tmdb)) {
                        result[tmdb] = localId
                    }
                }
            }
            result
        } catch (e: Exception) {
            emptyMap()
        }
    }

    /**
     * Search for items using Jellyfin's search API
     */
    suspend fun searchItems(
        searchTerm: String,
        includeItemTypes: String? = "Movie,Series",
        limit: Int? = 50,
        startIndex: Int? = null,
        sortBy: String? = null,
        sortOrder: String? = null,
        genres: String? = null
    ): Result<List<BaseItemDto>> {
        return searchItemPage(
            searchTerm = searchTerm,
            includeItemTypes = includeItemTypes,
            limit = limit,
            startIndex = startIndex,
            sortBy = sortBy,
            sortOrder = sortOrder,
            genres = genres
        ).map { it.items.orEmpty() }
    }

    suspend fun searchItemPage(
        searchTerm: String,
        includeItemTypes: String? = "Movie,Series",
        limit: Int? = 50,
        startIndex: Int? = null,
        sortBy: String? = null,
        sortOrder: String? = null,
        genres: String? = null
    ): Result<QueryResult<BaseItemDto>> {
        return try {
            val session = getApiSession() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            searchPage(session, searchTerm, includeItemTypes, limit, startIndex, sortBy, sortOrder, genres)
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private suspend fun searchPage(
        session: ApiSession,
        searchTerm: String,
        includeItemTypes: String?,
        limit: Int?,
        startIndex: Int? = null,
        sortBy: String? = null,
        sortOrder: String? = null,
        genres: String? = null
    ): Result<QueryResult<BaseItemDto>> {
        return try {
            val (api, userId) = session
            val searchFields =
                "ChildCount,RecursiveItemCount,EpisodeCount,SeriesName,SeriesId,Genres,CommunityRating,ProductionYear,Overview,IndexNumber,ParentIndexNumber"

            var response = api.searchItems(
                userId = userId,
                searchTerm = searchTerm,
                includeItemTypes = includeItemTypes,
                recursive = true,
                limit = limit,
                startIndex = startIndex,
                sortBy = sortBy,
                sortOrder = sortOrder,
                genres = genres,
                fields = searchFields
            )

            val firstPage = startIndex == null || startIndex == 0
            if (
                firstPage &&
                searchTerm.any { it in 'A'..'Z' || it in 'a'..'z' } &&
                (!response.isSuccessful || response.body()?.items?.isEmpty() == true)
            ) {
                response = api.searchItemsByName(
                    userId = userId,
                    nameStartsWith = searchTerm,
                    includeItemTypes = includeItemTypes,
                    recursive = true,
                    limit = limit,
                    fields = searchFields
                )
            }

            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(Exception(string(R.string.media_error_search_items_failed, response.code(), response.message())))
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun searchItems(
        searchTerm: String,
        selectedTypes: Set<SearchMediaType>,
        limit: Int? = 60
    ): Result<List<BaseItemDto>> = coroutineScope {
        val searchQueries = selectedTypes.toSearchQueries()
        if (searchQueries.isEmpty()) {
            return@coroutineScope Result.success(emptyList())
        }

        val session = try {
            getApiSession() ?: return@coroutineScope Result.failure(Exception(string(R.string.data_error_api_not_available)))
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            return@coroutineScope Result.failure(e)
        }
        val results = searchQueries.map { (includeItemTypes, timeoutMs) ->
            async {
                withTimeoutOrNull(timeoutMs) {
                    searchPage(session, searchTerm, includeItemTypes, limit).getOrNull()?.let { it.items.orEmpty() }
                }
            }
        }.awaitAll()

        val items = results
            .filterNotNull()
            .flatten()
            .distinctBy { item -> item.id ?: "${item.type}:${item.name}" }

        if (items.isEmpty() && results.all { it == null }) {
            Result.failure(Exception(string(R.string.media_error_search_items_failed, 0, "Search timed out")))
        } else {
            Result.success(items)
        }
    }

    // Session reporting methods for playback progress tracking

    /**
     * Report playback start to Jellyfin server
     */
    suspend fun reportPlaybackStart(
        itemId: String,
        playSessionId: String? = null,
        mediaSourceId: String? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        positionTicks: Long? = null,
        playMethod: String? = null
    ): Result<Unit> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val request = com.vela.data.model.PlaybackStartRequest(
                itemId = itemId,
                playSessionId = playSessionId,
                mediaSourceId = mediaSourceId,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                positionTicks = positionTicks,
                playMethod = playMethod
            )

            val response = api.reportPlaybackStart(request)

            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception(string(R.string.media_error_report_playback_start_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Report playback progress to Jellyfin server
     */
    suspend fun reportPlaybackProgress(
        itemId: String,
        positionTicks: Long,
        playSessionId: String? = null,
        mediaSourceId: String? = null,
        audioStreamIndex: Int? = null,
        subtitleStreamIndex: Int? = null,
        isPaused: Boolean = false,
        isMuted: Boolean = false,
        volumeLevel: Int? = null,
        playMethod: String? = null
    ): Result<Unit> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val request = com.vela.data.model.PlaybackProgressRequest(
                itemId = itemId,
                positionTicks = positionTicks,
                playSessionId = playSessionId,
                mediaSourceId = mediaSourceId,
                audioStreamIndex = audioStreamIndex,
                subtitleStreamIndex = subtitleStreamIndex,
                isPaused = isPaused,
                isMuted = isMuted,
                volumeLevel = volumeLevel,
                playMethod = playMethod
            )

            val response = api.reportPlaybackProgress(request)

            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception(string(R.string.media_error_report_playback_progress_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    /**
     * Report playback stopped to Jellyfin server
     */
    suspend fun reportPlaybackStopped(
        itemId: String,
        positionTicks: Long? = null,
        playSessionId: String? = null,
        mediaSourceId: String? = null,
        failed: Boolean = false
    ): Result<Unit> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))

            val request = com.vela.data.model.PlaybackStoppedRequest(
                itemId = itemId,
                positionTicks = positionTicks,
                playSessionId = playSessionId,
                mediaSourceId = mediaSourceId,
                failed = failed
            )

            val response = api.reportPlaybackStopped(request)

            if (response.isSuccessful) {
                Result.success(Unit)
            } else {
                Result.failure(Exception(string(R.string.media_error_report_playback_stopped_failed, response.code(), response.message())))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun BaseItemDto.localVersionLookup(): String? {
        val ids = providerIds.orEmpty()
        return PROVIDER_KEYS.firstNotNullOfOrNull { key ->
            ids.entries
                .firstOrNull { (providerKey, value) ->
                    providerKey.equals(key, ignoreCase = true) && value.isNotBlank()
                }
                ?.value
                ?.let { value -> "$key.$value" }
        }
    }

    suspend fun getSystemInfo(): Result<SystemInfoFull> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.getSystemInfo()
            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(
                    HttpStatusException(
                        statusCode = response.code(),
                        statusMessage = response.message(),
                        message = "Failed to fetch system info: ${response.code()}"
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getActiveSessions(): Result<List<AdminSessionInfo>> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.getActiveSessions()
            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(
                    HttpStatusException(
                        statusCode = response.code(),
                        statusMessage = response.message(),
                        message = "Failed to fetch sessions: ${response.code()}"
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun getActivityLog(startIndex: Int? = null, limit: Int? = null): Result<ActivityLogResult> {
        return try {
            val api = getApi() ?: return Result.failure(Exception(string(R.string.data_error_api_not_available)))
            val response = api.getActivityLog(startIndex = startIndex, limit = limit)
            if (response.isSuccessful && response.body() != null) {
                Result.success(response.body()!!)
            } else {
                Result.failure(
                    HttpStatusException(
                        statusCode = response.code(),
                        statusMessage = response.message(),
                        message = "Failed to fetch activity log: ${response.code()}"
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun string(resId: Int, vararg formatArgs: Any): String =
        context.getString(resId, *formatArgs)

}

// Extension functions for BaseItemDto
/**
 * Extension function to get image URL for BaseItemDto
 * Returns the item ID which will be used by the image loader to construct the full URL
 */
fun BaseItemDto.getImageUrl(imageType: String = "Primary"): String {
    // Return the item ID - the LazyImageLoader will handle constructing the full URL
    return this.id ?: ""
}

/**
 * Get formatted runtime string from ticks
 */
fun BaseItemDto.getFormattedRuntime(): String {
    return runTimeTicks?.let { ticks ->
        val minutes = (ticks / 600000000).toInt()
        val hours = minutes / 60
        val remainingMinutes = minutes % 60
        if (hours > 0) "${hours}h ${remainingMinutes}m" else "${minutes}m"
    } ?: ""
}

/**
 * Get formatted year and genre string
 */
fun BaseItemDto.getYearAndGenre(): String {
    val year = productionYear?.toString() ?: "Unknown"
    val genre = genres?.firstOrNull() ?: "Unknown"
    return "$year | $genre"
}

/**
 * Get formatted rating string
 */
fun BaseItemDto.getFormattedRating(): String? {
    return communityRating?.let { rating ->
        String.format("%.1f", rating)
    }
}

/**
 * Get resume position in ticks from user data
 */
fun BaseItemDto.getResumePositionTicks(): Long? {
    return userData?.playbackPositionTicks
}

/**
 * Check if item is resumable (has a saved position and is not finished)
 */
fun BaseItemDto.isResumable(): Boolean {
    val positionTicks = userData?.playbackPositionTicks ?: return false
    val totalTicks = runTimeTicks ?: return false

    // Consider item resumable if position is > 0 and < 95% of total runtime
    return positionTicks > 0 && positionTicks < (totalTicks * 0.95)
}

/**
 * Get resume position as percentage (0.0 to 1.0)
 */
fun BaseItemDto.getResumePercentage(): Double {
    val positionTicks = userData?.playbackPositionTicks ?: return 0.0
    val totalTicks = runTimeTicks ?: return 0.0

    return if (totalTicks > 0) {
        (positionTicks.toDouble() / totalTicks.toDouble()).coerceIn(0.0, 1.0)
    } else {
        0.0
    }
}

/**
 * Get formatted resume position as time string (e.g., "15:30")
 */
fun BaseItemDto.getFormattedResumePosition(): String? {
    val positionTicks = userData?.playbackPositionTicks ?: return null
    val seconds = (positionTicks / 10_000_000).toInt()
    val minutes = seconds / 60
    val hours = minutes / 60

    return if (hours > 0) {
        String.format("%d:%02d:%02d", hours, minutes % 60, seconds % 60)
    } else {
        String.format("%d:%02d", minutes, seconds % 60)
    }
}
