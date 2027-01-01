package com.vela.app.ui.navigation

import android.widget.Toast
import com.vela.app.ui.screens.dashboard.settings.PlayerSettingsPage
import androidx.activity.BackEventCompat
import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.AnimatedContentScope
import androidx.compose.animation.AnimatedContentTransitionScope
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.spring
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.navigation.NamedNavArgument
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.NavGraphBuilder
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.vela.app.ui.components.privacy.ServerPrivacyGate
import com.vela.shared.ui.components.common.excludeBottom
import com.vela.app.ui.player.findActivity
import com.vela.app.ui.screens.dashboard.DashboardContainer
import com.vela.app.ui.screens.dashboard.home.CachedData
import com.vela.data.network.ServerLineSwitchReason
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.shared.R
import com.vela.app.ui.screens.auth.AuthScreen
import com.vela.app.ui.screens.detail.DetailScreenContainer
import com.vela.app.ui.screens.detail.PersonScreenContainer
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import com.vela.app.ui.screens.catalog.CalendarScreen
import com.vela.app.ui.screens.catalog.CatalogNavigationHost
import com.vela.app.ui.screens.catalog.CatalogScreen
import com.vela.app.ui.screens.dashboard.media.Discover
import com.vela.app.ui.screens.dashboard.media.DiscoverFeed
import com.vela.app.ui.screens.dashboard.settings.ServersScreen
import com.vela.app.ui.screens.dashboard.settings.DownloadsScreen
import com.vela.app.ui.screens.dashboard.settings.CacheSettingsScreen
import com.vela.app.ui.screens.dashboard.settings.ConnectionsSettingsScreen
import com.vela.app.ui.screens.admin.ServerInfoScreen
import com.vela.app.ui.screens.peach.PeachBrowsePages
import com.vela.app.ui.screens.peach.PeachBrowseScreen
import com.vela.app.ui.screens.peach.PeachManageScreen
import com.vela.data.peach.PeachIds
import com.vela.app.ui.screens.peach.PeachWebScreen
import com.vela.app.ui.screens.dashboard.settings.AboutScreen
import com.vela.app.ui.screens.dashboard.settings.PlayerSettingsScreen
import com.vela.app.ui.screens.dashboard.settings.SubtitleSettingsScreen
import com.vela.app.ui.screens.dashboard.settings.InterfaceSettingsScreen
import com.vela.app.ui.activity.PlayerActivity
import com.vela.app.player.mpv.MpvWarmPool
import androidx.media3.common.util.UnstableApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.coroutines.cancellation.CancellationException
import com.vela.data.model.BaseItemDto
import com.vela.data.model.isAudioItem
import com.vela.data.model.isBookItem
import com.vela.app.ui.screens.library.MediaLibraryKind
import com.vela.app.ui.screens.library.MediaLibraryScreen
import com.vela.app.ui.screens.music.MusicPlayback
import com.vela.app.ui.screens.music.MusicMiniPlayer
import com.vela.app.ui.screens.music.MusicNowPlayingScreen
import com.vela.app.ui.screens.music.NavidromeScreen

/**
 * 应用内预测性返回的手势状态。手势进行中，被返回的页面按 M3 规范跟手缩小、向手势侧平移、圆角渐显；
 * 松手提交后保持最后的形变，与 popExit 叠加继续退场，不会弹回原尺寸再缩小。
 *
 * HyperOS 有时只发开始/提交、不发进度：此时 [progress] 始终为 0，提交后照常完整播放 popExit。
 */
@Stable
private class NavBackPreview {
    /** 正在被返回的页面；null 表示没有进行中的返回手势。 */
    var entryId by mutableStateOf<String?>(null)

    /** 已缓动的手势进度，0..1。 */
    var progress by mutableFloatStateOf(0f)

    /** 手势起始边缘，取值见 [BackEventCompat.EDGE_LEFT] / [BackEventCompat.EDGE_RIGHT]。 */
    var swipeEdge by mutableIntStateOf(BackEventCompat.EDGE_LEFT)
}

/** M3 预测性返回：页面最多缩到 90%。 */
private const val BACK_PREVIEW_MIN_SCALE = 0.9f

/** 预测性返回的进度缓动，前段跟手更灵敏。 */
private val BackPreviewEasing = CubicBezierEasing(0.1f, 0.1f, 0f, 1f)

@Composable
private fun PredictiveBackScene(
    entry: NavBackStackEntry,
    backPreview: NavBackPreview,
    content: @Composable () -> Unit
) {
    // 页面离开组合（popExit 播完）时清掉手势状态，下一次返回从头开始。
    DisposableEffect(entry.id) {
        onDispose {
            if (backPreview.entryId == entry.id) {
                backPreview.entryId = null
                backPreview.progress = 0f
            }
        }
    }
    Box(
        modifier = Modifier
            .fillMaxSize()
            .graphicsLayer {
                // 只在绘制阶段读取手势状态，跟手过程不触发重组。
                val progress = if (backPreview.entryId == entry.id) backPreview.progress else 0f
                if (progress <= 0f) {
                    clip = false
                    return@graphicsLayer
                }
                val scale = 1f - (1f - BACK_PREVIEW_MIN_SCALE) * progress
                scaleX = scale
                scaleY = scale
                // 向手势侧平移，最大位移为宽度的 1/20 减 8dp（M3 规范）。
                val maxShift = (size.width / 20f - 8.dp.toPx()).coerceAtLeast(0f)
                val direction = if (backPreview.swipeEdge == BackEventCompat.EDGE_LEFT) 1f else -1f
                translationX = direction * maxShift * progress
                shape = RoundedCornerShape(32.dp * progress)
                clip = true
                shadowElevation = 12.dp.toPx() * progress
            }
    ) {
        content()
    }
}

private val LocalNavBackPreview = staticCompositionLocalOf { NavBackPreview() }
private val LocalServerPrivacyCancel = staticCompositionLocalOf<() -> Unit> { {} }

/** 归属于当前活动媒体服务器内容的路由；进入或进程恢复到这些路由时受私密服务器门控保护。 */
private val SERVER_SCOPED_ROUTE_PREFIXES = setOf(
    "dashboard",
    "media_library",
    "player",
    "detail",
    "episode",
    "person",
    "viewall",
    "peach_manage",
    "peach",
    "peach_web",
    "server_info"
)

private fun isServerScopedRoute(route: String): Boolean {
    val base = route.substringBefore('?').substringBefore('/')
    return base in SERVER_SCOPED_ROUTE_PREFIXES
}

private fun NavGraphBuilder.scene(
    route: String,
    arguments: List<NamedNavArgument> = emptyList(),
    enterTransition: (
        AnimatedContentTransitionScope<NavBackStackEntry>.() -> EnterTransition
    )? = null,
    exitTransition: (
        AnimatedContentTransitionScope<NavBackStackEntry>.() -> ExitTransition
    )? = null,
    content: @Composable AnimatedContentScope.(NavBackStackEntry) -> Unit
) {
    composable(
        route = route,
        arguments = arguments,
        enterTransition = enterTransition,
        exitTransition = exitTransition,
        popEnterTransition = { NavTransitions.popEnter() },
        popExitTransition = { NavTransitions.popExit() }
    ) { entry ->
        val animatedScope = this
        val requiresPrivacyGate = isServerScopedRoute(route)
        PredictiveBackScene(entry = entry, backPreview = LocalNavBackPreview.current) {
            if (requiresPrivacyGate) {
                val activity = LocalContext.current.findActivity()
                val onCancelPrivacyGate = LocalServerPrivacyCancel.current
                ServerPrivacyGate(
                    activity = activity,
                    onCancel = onCancelPrivacyGate
                ) {
                    animatedScope.content(entry)
                }
            } else {
                animatedScope.content(entry)
            }
        }
    }
}

private fun NavController.enterDashboard() {
    navigate("dashboard") {
        launchSingleTop = true
        popUpTo(0) { inclusive = true }
    }
}

private fun NavController.openServerPicker() {
    if (!popBackStack("servers", inclusive = false)) {
        navigate("servers") {
            launchSingleTop = true
        }
    }
}

private fun NavController.openViewAll(
    contentType: String,
    parentId: String?,
    title: String,
    searchTerm: String? = null,
    tag: String? = null,
    initialSort: String? = null
) {
    // Peach 的「浏览」入口是原生页面，不是海报墙。
    PeachIds.hubPage(parentId)?.let { page ->
        navigate("peach/$page")
        return
    }
    if (contentType in setOf("MUSIC", "BOOKS")) {
        navigate("media_library/$contentType?libraryId=${android.net.Uri.encode(parentId.orEmpty())}")
        return
    }
    val encodedTitle = java.net.URLEncoder.encode(title, "UTF-8")
    val params = buildList {
        when {
            contentType.contains("GENRE") && parentId != null -> add("genreId=$parentId")
            parentId != null -> add("parentId=$parentId")
        }
        add("title=$encodedTitle")
        searchTerm?.takeIf { it.isNotBlank() }?.let {
            add("searchTerm=${java.net.URLEncoder.encode(it, "UTF-8")}")
        }
        tag?.takeIf { it.isNotBlank() }?.let {
            add("tag=${java.net.URLEncoder.encode(it, "UTF-8")}")
        }
        initialSort?.let { add("initialSort=$it") }
    }
    navigate("viewall/$contentType?${params.joinToString("&")}")
}

fun NavController.openPeachPage(page: String, arg: String? = null, title: String? = null) {
    val params = listOfNotNull(
        arg?.let { "arg=${android.net.Uri.encode(it)}" },
        title?.let { "title=${android.net.Uri.encode(it)}" }
    )
    navigate("peach/$page" + if (params.isEmpty()) "" else "?" + params.joinToString("&"))
}

private fun NavController.openMediaItem(item: BaseItemDto, mergeVersions: Boolean = false) {
    val id = item.id ?: return
    val kind = when {
        item.isBookItem() -> "BOOKS"
        item.isAudioItem() || item.type in setOf("MusicAlbum", "MusicArtist") -> "MUSIC"
        else -> null
    }
    when {
        kind != null -> navigate("media_library/$kind?itemId=${android.net.Uri.encode(id)}")
        // Peach 的出镜者、厂牌、系列等实体用资料页展示其作品。
        item.type == "Person" || PeachIds.entity(id) != null -> navigate("person/${android.net.Uri.encode(id)}")
        else -> navigate("detail/$id${if (mergeVersions) "?mergeVersions=true" else ""}")
    }
}

@UnstableApi
@Composable
fun AppNavigation(
    initialSessionSnapshot: AuthRepository.ActiveSessionSnapshot? = null,
    openMusic: Boolean = false,
    onMusicOpened: () -> Unit = {}
) {
    val navController = rememberNavController()
    val context = LocalContext.current
    val authRepository = remember(context) { AuthRepositoryProvider.getInstance(context) }
    val mediaRepository = remember(context) { MediaRepositoryProvider.getInstance(context) }

    fun openNowPlaying() {
        if (MusicPlayback.state.value.item != null) {
            navController.navigate("music_now_playing") { launchSingleTop = true }
        }
    }

    LaunchedEffect(authRepository) {
        authRepository.lineSwitchEvents.collect { event ->
            mediaRepository.clearPersistedHomeSnapshot()
            CachedData.clearAllCache()
            val lineName = event.customName.ifBlank {
                context.getString(
                    if (event.isLan) R.string.settings_server_line_lan else R.string.settings_server_line_wan
                )
            }
            val message = context.getString(
                if (event.reason == ServerLineSwitchReason.FAILOVER) {
                    R.string.settings_server_line_switched_failover
                } else {
                    R.string.settings_server_line_switched_network
                },
                lineName
            )
            Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
        }
    }

    LaunchedEffect(openMusic) {
        if (openMusic) {
            openNowPlaying()
            onMusicOpened()
        }
    }

    val backPreview = remember { NavBackPreview() }
    val cancelServerPrivacyGate = remember(navController) {
        { navController.openServerPicker() }
    }
    CompositionLocalProvider(
        LocalNavBackPreview provides backPreview,
        LocalServerPrivacyCancel provides cancelServerPrivacyGate
    ) {
    Column(modifier = Modifier.fillMaxSize()) {
        val musicState by MusicPlayback.state.collectAsState()
        val currentEntry by navController.currentBackStackEntryAsState()
        val canPopNav = currentEntry != null && navController.previousBackStackEntry != null
        SideEffect {
            // NavHost 自带的预测性返回在提交时按已拖动比例计算剩余时长，HyperOS 不发进度时会一帧结束；
            // 关掉它，由下面的 PredictiveBackHandler 自己做跟手预览，提交后 popBackStack 播完整 popExit。
            navController.enableOnBackPressed(false)
        }
        val backScope = rememberCoroutineScope()
        PredictiveBackHandler(enabled = canPopNav) { backEvents ->
            val entryId = navController.currentBackStackEntry?.id
            backPreview.entryId = entryId
            backPreview.progress = 0f
            try {
                backEvents.collect { event ->
                    backPreview.swipeEdge = event.swipeEdge
                    backPreview.progress = BackPreviewEasing.transform(event.progress)
                }
                navController.popBackStack()
            } catch (cancel: CancellationException) {
                // 手势取消：弹回原样。本协程已取消，回弹放到界面作用域里执行。
                val from = backPreview.progress
                backScope.launch {
                    animate(from, 0f, animationSpec = spring(stiffness = Spring.StiffnessMediumLow)) { value, _ ->
                        if (backPreview.entryId == entryId) backPreview.progress = value
                    }
                    if (backPreview.entryId == entryId) backPreview.entryId = null
                }
                throw cancel
            }
        }

    // 参考 Vela for iOS：有已保存服务器时直接进入当前服务器主界面（取消首页选服务器环节），
    // 仅在首次使用或已清空全部服务器时进入添加服务器页。
    val resolvedInitialSessionSnapshot = remember(authRepository, initialSessionSnapshot) {
        initialSessionSnapshot ?: authRepository.getActiveSessionSnapshot()
    }
    val initialStartDestination = remember(resolvedInitialSessionSnapshot) {
        if (resolvedInitialSessionSnapshot.savedServers.isNotEmpty()) "dashboard" else "server_connection"
    }

    NavHost(
        navController = navController,
        startDestination = initialStartDestination,
        modifier = Modifier.weight(1f).fillMaxWidth(),
        enterTransition = { NavTransitions.enter() },
        exitTransition = { NavTransitions.exit() },
        popEnterTransition = { NavTransitions.popEnter() },
        popExitTransition = { NavTransitions.popExit() }
    ) {
            scene(
                "splash",
                enterTransition = { NavTransitions.enter() },
                exitTransition = {
                    if (targetState.destination.route == "server_connection") {
                        ExitTransition.None
                    } else {
                        NavTransitions.exit()
                    }
                }
            ) {
                AuthScreen(
                    preferSavedServers = true,
                    onAddServer = {
                        navController.navigate("server_connection") {
                            popUpTo("splash") { inclusive = true }
                            launchSingleTop = true
                        }
                    },
                    onAuthSuccess = {
                        navController.enterDashboard()
                    }
                )
            }

            scene(
                "auth",
                enterTransition = {
                    if (initialState.destination.route == "dashboard") {
                        EnterTransition.None
                    } else {
                        NavTransitions.enter()
                    }
                },
                exitTransition = {
                    if (targetState.destination.route == "server_connection") {
                        ExitTransition.None
                    } else {
                        NavTransitions.exit()
                    }
                }
            ) {
                AuthScreen(
                    preferSavedServers = true,
                    onAddServer = {
                        navController.navigate("server_connection") {
                            popUpTo("auth") { inclusive = true }
                            launchSingleTop = true
                        }
                    },
                    onAuthSuccess = {
                        navController.enterDashboard()
                    }
                )
            }

            scene(
                "server_connection",
                enterTransition = {
                    if (
                        initialState.destination.route == "auth" ||
                        initialState.destination.route == "splash"
                    ) {
                        EnterTransition.None
                    } else {
                        NavTransitions.enter()
                    }
                },
                exitTransition = { NavTransitions.exit() }
            ) {
                AuthScreen(
                    onAuthSuccess = {
                        navController.enterDashboard()
                    }
                )
            }

            scene(
                "add_user?serverUrl={serverUrl}&serverName={serverName}",
                arguments = listOf(
                    navArgument("serverUrl") {
                        type = NavType.StringType
                        defaultValue = ""
                    },
                    navArgument("serverName") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    }
                ),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val encodedServerUrl = backStackEntry.arguments?.getString("serverUrl").orEmpty()
                val serverUrl = runCatching {
                    java.net.URLDecoder.decode(encodedServerUrl, "UTF-8")
                }.getOrDefault(encodedServerUrl)
                val encodedServerName = backStackEntry.arguments?.getString("serverName")
                val serverName = encodedServerName?.let { encodedName ->
                    runCatching { java.net.URLDecoder.decode(encodedName, "UTF-8") }
                        .getOrDefault(encodedName)
                }?.takeIf { it.isNotBlank() }

                AuthScreen(
                    serverUrl = serverUrl.takeIf { it.isNotBlank() },
                    serverName = serverName,
                    startAtLogin = serverUrl.isNotBlank(),
                    onAuthSuccess = {
                        navController.enterDashboard()
                    }
                )
            }

            scene(
                "dashboard",
                enterTransition = { NavTransitions.enter() },
                exitTransition = {
                    if (targetState.destination.route == "auth") {
                        ExitTransition.None
                    } else {
                        NavTransitions.exit()
                    }
                }
            ) {
                LaunchedEffect(Unit) {
                    delay(750L)
                    MpvWarmPool.warmIfPreferred(context.applicationContext)
                }

                DashboardContainer(
                    onLogout = {
                        navController.navigate("server_connection") {
                            launchSingleTop = true
                            popUpTo(0) { inclusive = true }
                        }
                    },
                    onNavigateToPlayerSettings = { page ->
                        navController.navigate("player_settings/${page.route}")
                    },
                    onNavigateToSubtitleSettings = {
                        navController.navigate("subtitle_settings")
                    },
                    onNavigateToInterfaceSettings = {
                        navController.navigate("interface_settings")
                    },
                    onNavigateToConnections = {
                        navController.navigate("connections_settings")
                    },
                    onNavigateToServers = {
                        navController.openServerPicker()
                    },
                    onNavigateToDownloads = {
                        navController.navigate("downloads")
                    },
                    onNavigateToCacheSettings = {
                        navController.navigate("cache_settings")
                    },
                    onNavigateToAbout = {
                        navController.navigate("about")
                    },
                    onNavigateToServerInfo = {
                        navController.navigate("server_info")
                    },
                    onNavigateToPeach = {
                        navController.navigate("peach_manage")
                    },
                    onAddServer = {
                        navController.navigate("server_connection") {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToDiscover = {
                        navController.navigate("catalog_discover") {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToCalendar = {
                        navController.navigate("subscription_calendar") {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToDiscoverFeed = { feed ->
                        navController.navigate("discover_feed/$feed") {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToNavidrome = { accountKey ->
                        val playing = MusicPlayback.state.value.session
                        if (playing != null && playing.accountKey != accountKey) MusicPlayback.stop()
                        navController.navigate("navidrome/${android.net.Uri.encode(accountKey)}") { launchSingleTop = true }
                    },
                    onAddUser = { serverUrl, serverName ->
                        val encodedServerUrl = java.net.URLEncoder.encode(serverUrl, "UTF-8")
                        val encodedServerName = java.net.URLEncoder.encode(serverName.orEmpty(), "UTF-8")
                        navController.navigate(
                            "add_user?serverUrl=$encodedServerUrl&serverName=$encodedServerName"
                        ) {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToDetail = { item -> navController.openMediaItem(item) },
                    onNavigateToMergedDetail = { item -> navController.openMediaItem(item, mergeVersions = true) },
                    onNavigateToViewAll = { contentType, parentId, title ->
                        navController.openViewAll(contentType, parentId, title)
                    },
                    onNavigateToRecentlyAdded = { contentType, parentId, title ->
                        navController.openViewAll(contentType, parentId, title, initialSort = "DateCreated")
                    },
                    onNavigateToSearchCategory = { contentType, searchTerm, title ->
                        navController.openViewAll(
                            contentType = contentType,
                            parentId = null,
                            title = title,
                            searchTerm = searchTerm
                        )
                    },
                    onNavigateToPlayer = { itemId ->
                        PlayerActivity.start(context, itemId)
                    }
                )
            }

            scene(
                "navidrome/{accountKey}",
                arguments = listOf(navArgument("accountKey") { type = NavType.StringType })
            ) { entry ->
                NavidromeScreen(
                    accountKey = requireNotNull(entry.arguments?.getString("accountKey")),
                    onOpenPlayer = ::openNowPlaying,
                    onSwitchServer = { navController.openServerPicker() },
                    onAbout = { navController.navigate("about") }
                )
            }

            scene("music_now_playing") {
                MusicNowPlayingScreen(onBack = { navController.popBackStack() })
            }

            scene(
                "media_library/{kind}?libraryId={libraryId}&itemId={itemId}",
                arguments = listOf(
                    navArgument("kind") { type = NavType.StringType },
                    navArgument("libraryId") { type = NavType.StringType; nullable = true; defaultValue = null },
                    navArgument("itemId") { type = NavType.StringType; nullable = true; defaultValue = null }
                )
            ) { entry ->
                MediaLibraryScreen(
                    kind = if (entry.arguments?.getString("kind") == "BOOKS") MediaLibraryKind.BOOKS else MediaLibraryKind.MUSIC,
                    libraryId = entry.arguments?.getString("libraryId")?.takeIf { it.isNotBlank() },
                    initialItemId = entry.arguments?.getString("itemId")?.takeIf { it.isNotBlank() },
                    onOpenPlayer = ::openNowPlaying,
                    onBack = { navController.popBackStack() }
                )
            }

            scene(
                "player/{itemId}?fromStart={fromStart}",
                arguments = listOf(
                    navArgument("itemId") { type = NavType.StringType },
                    navArgument("fromStart") {
                        type = NavType.BoolType
                        defaultValue = false
                    }
                ),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val itemId = backStackEntry.arguments?.getString("itemId")
                val fromStart = backStackEntry.arguments?.getBoolean("fromStart") ?: false

                if (!itemId.isNullOrBlank()) {
                    val playerContext = LocalContext.current
                    LaunchedEffect(itemId, fromStart) {
                        PlayerActivity.start(
                            context = playerContext,
                            mediaId = itemId,
                            startFromBeginning = fromStart
                        )
                        navController.popBackStack()
                    }
                } else {
                    LaunchedEffect(Unit) {
                        navController.popBackStack()
                    }
                }
            }

            scene(
                "detail/{itemId}?mergeVersions={mergeVersions}",
                arguments = listOf(
                    navArgument("itemId") { type = NavType.StringType },
                    navArgument("mergeVersions") {
                        type = NavType.BoolType
                        defaultValue = false
                    }
                ),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val itemId = backStackEntry.arguments?.getString("itemId")
                val forceMergeVersions = backStackEntry.arguments?.getBoolean("mergeVersions") ?: false

                if (itemId != null) {
                    DetailScreenContainer(
                        itemId = itemId,
                        forceMergeVersions = forceMergeVersions,
                        onNavigateToDetail = { selectedItemId ->
                            if (selectedItemId != itemId) {
                                navController.navigate("detail/$selectedItemId")
                            }
                        },
                        onNavigateToPerson = { personId ->
                            if (personId != itemId) {
                                navController.navigate("person/$personId")
                            }
                        },
                        onNavigateToTag = { tag ->
                            navController.openViewAll(
                                contentType = "ALL",
                                parentId = null,
                                title = tag,
                                tag = tag
                            )
                        },
                        onBackPressed = {
                            navController.popBackStack()
                        }
                    )
                } else {
                    LaunchedEffect(Unit) {
                        navController.popBackStack()
                    }
                }
            }

            scene(
                "episode/{episodeId}",
                arguments = listOf(navArgument("episodeId") { type = NavType.StringType }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val episodeId = backStackEntry.arguments?.getString("episodeId")

                if (episodeId != null) {
                    DetailScreenContainer(
                        itemId = episodeId,
                        onNavigateToDetail = { selectedItemId ->
                            if (selectedItemId != episodeId) {
                                navController.navigate("detail/$selectedItemId")
                            }
                        },
                        onNavigateToPerson = { personId ->
                            if (personId != episodeId) {
                                navController.navigate("person/$personId")
                            }
                        },
                        onNavigateToTag = { tag ->
                            navController.openViewAll(
                                contentType = "ALL",
                                parentId = null,
                                title = tag,
                                tag = tag
                            )
                        },
                        onBackPressed = {
                            navController.popBackStack()
                        }
                    )
                } else {
                    LaunchedEffect(Unit) {
                        navController.popBackStack()
                    }
                }
            }

            scene(
                "person/{personId}",
                arguments = listOf(navArgument("personId") { type = NavType.StringType }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val personId = backStackEntry.arguments?.getString("personId")

                if (personId != null) {
                    PersonScreenContainer(
                        personId = personId,
                        onBackPressed = {
                            navController.popBackStack()
                        },
                        onItemClick = { selectedItemId ->
                            navController.navigate("detail/$selectedItemId")
                        },
                        onPlayItem = { itemId ->
                            PlayerActivity.start(context, itemId)
                        },
                        onOpenPeachPage = { page, arg, title -> navController.openPeachPage(page, arg, title) }
                    )
                } else {
                    LaunchedEffect(Unit) {
                        navController.popBackStack()
                    }
                }
            }

            scene(
                "viewall/{contentType}?parentId={parentId}&title={title}&genreId={genreId}&searchTerm={searchTerm}&tag={tag}&initialSort={initialSort}",
                arguments = listOf(
                    navArgument("contentType") { type = NavType.StringType },
                    navArgument("parentId") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    },
                    navArgument("title") {
                        type = NavType.StringType
                        defaultValue = "View All"
                    },
                    navArgument("genreId") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    },
                    navArgument("searchTerm") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    },
                    navArgument("tag") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    },
                    navArgument("initialSort") {
                        type = NavType.StringType
                        nullable = true
                        defaultValue = null
                    }
                ),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                val contentTypeString = backStackEntry.arguments?.getString("contentType") ?: "ALL"
                val parentId = backStackEntry.arguments?.getString("parentId")
                val genreId = backStackEntry.arguments?.getString("genreId")
                val searchTerm = backStackEntry.arguments?.getString("searchTerm")?.let {
                    java.net.URLDecoder.decode(it, "UTF-8")
                }?.takeIf { it.isNotBlank() }
                val tag = backStackEntry.arguments?.getString("tag")?.let {
                    java.net.URLDecoder.decode(it, "UTF-8")
                }?.takeIf { it.isNotBlank() }
                val title = backStackEntry.arguments?.getString("title")?.let {
                    java.net.URLDecoder.decode(it, "UTF-8")
                } ?: "View All"

                val contentType = when (contentTypeString.uppercase()) {
                    "MOVIES" -> com.vela.app.ui.screens.dashboard.media.ContentType.MOVIES
                    "SERIES" -> com.vela.app.ui.screens.dashboard.media.ContentType.SERIES
                    "EPISODES" -> com.vela.app.ui.screens.dashboard.media.ContentType.EPISODES
                    "MOVIES_GENRE" -> com.vela.app.ui.screens.dashboard.media.ContentType.MOVIES_GENRE
                    "TVSHOWS_GENRE" -> com.vela.app.ui.screens.dashboard.media.ContentType.TVSHOWS_GENRE
                    "SEERR_STUDIO" -> com.vela.app.ui.screens.dashboard.media.ContentType.SEERR_STUDIO
                    "SEERR_NETWORK" -> com.vela.app.ui.screens.dashboard.media.ContentType.SEERR_NETWORK
                    "AWARD" -> com.vela.app.ui.screens.dashboard.media.ContentType.AWARD
                    else -> com.vela.app.ui.screens.dashboard.media.ContentType.ALL
                }

                com.vela.app.ui.screens.dashboard.media.ViewAllScreen(
                    contentType = contentType,
                    parentId = parentId,
                    genreId = genreId,
                    searchTerm = searchTerm,
                    tag = tag,
                    title = title,
                    initialSort = backStackEntry.arguments?.getString("initialSort"),
                    onBackPressed = { navController.popBackStack() },
                    onItemClick = { item ->
                        item.id?.let { itemId ->
                            val mergeVersions = parentId == com.vela.app.ui.screens.dashboard.media.WATCHED_VIEW_ALL_PARENT_ID
                            navController.openMediaItem(item, mergeVersions)
                        }
                    },
                    onPlayFromBeginning = { itemId ->
                        PlayerActivity.start(
                            context = context,
                            mediaId = itemId,
                            startFromBeginning = true
                        )
                    }
                )
            }

            scene(
                "player_settings/{page}",
                arguments = listOf(navArgument("page") { type = NavType.StringType }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { entry ->
                PlayerSettingsScreen(
                    page = PlayerSettingsPage.fromRoute(entry.arguments?.getString("page")),
                    onBackPressed = {
                        navController.popBackStack()
                    },
                    onNavigateToPage = { subPage ->
                        navController.navigate("player_settings/${subPage.route}")
                    }
                )
            }

            scene(
                "subtitle_settings",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                SubtitleSettingsScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }

            scene(
                "downloads",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                DownloadsScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }

            scene(
                "interface_settings",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                InterfaceSettingsScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }

            scene(
                "catalog_discover",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                ExploreSubPageScaffold(
                    title = androidx.compose.ui.res.stringResource(R.string.catalog_discover),
                    onBack = { navController.popBackStack() }
                ) { contentModifier ->
                    CatalogNavigationHost(onLibrary = { item -> navController.openMediaItem(item) }) { openCatalog ->
                        CatalogScreen(
                            onLibrary = { item -> navController.openMediaItem(item) },
                            onCatalog = openCatalog,
                            modifier = contentModifier
                        )
                    }
                }
            }

            scene(
                "subscription_calendar",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                ExploreSubPageScaffold(
                    title = androidx.compose.ui.res.stringResource(R.string.settings_subscription_calendar),
                    onBack = { navController.popBackStack() }
                ) { contentModifier ->
                    CatalogNavigationHost(onLibrary = { item -> navController.openMediaItem(item) }) { openCatalog ->
                        CalendarScreen(
                            onLibrary = { item -> navController.openMediaItem(item) },
                            onCatalog = openCatalog,
                            onConnections = { navController.navigate("connections_settings") },
                            modifier = contentModifier
                        )
                    }
                }
            }

            scene(
                "discover_feed/{feed}",
                arguments = listOf(navArgument("feed") { type = NavType.StringType }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { entry ->
                val feedName = entry.arguments?.getString("feed").orEmpty()
                val initialFeed = remember(feedName) {
                    runCatching { DiscoverFeed.valueOf(feedName) }.getOrDefault(DiscoverFeed.RECOMMENDATIONS)
                }
                Discover(
                    initialFeed = initialFeed,
                    onBackPressed = { navController.popBackStack() },
                    onItemClick = { item -> navController.openMediaItem(item) },
                    onWatchedItemClick = { item -> navController.openMediaItem(item, mergeVersions = true) },
                    onNavigateToViewAll = { contentType, parentId, title ->
                        navController.openViewAll(contentType.name, parentId, title)
                    }
                )
            }

            scene(
                "servers",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                ServersScreen(
                    onSignedOut = {
                        navController.navigate("server_connection") {
                            launchSingleTop = true
                            popUpTo(0) { inclusive = true }
                        }
                    },
                    onServerSwitched = {
                        if (MusicPlayback.state.value.session is com.vela.data.navidrome.NavidromeSession) MusicPlayback.stop()
                        navController.enterDashboard()
                    },
                    onNavigateToNavidrome = { accountKey ->
                        val playing = MusicPlayback.state.value.session
                        if (playing != null && playing.accountKey != accountKey) MusicPlayback.stop()
                        navController.navigate("navidrome/${android.net.Uri.encode(accountKey)}") { launchSingleTop = true }
                    },
                    onAddUser = { serverUrl, serverName ->
                        val encodedServerUrl = java.net.URLEncoder.encode(serverUrl, "UTF-8")
                        val encodedServerName = java.net.URLEncoder.encode(serverName.orEmpty(), "UTF-8")
                        navController.navigate(
                            "add_user?serverUrl=$encodedServerUrl&serverName=$encodedServerName"
                        ) {
                            launchSingleTop = true
                        }
                    }
                )
            }

            scene(
                "connections_settings",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                ConnectionsSettingsScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    },
                    onNavigateToRequestedItem = { item ->
                        navController.openMediaItem(item)
                    }
                )
            }

            scene(
                "cache_settings",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                CacheSettingsScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }

            scene(
                "about",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                AboutScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }

            scene(
                "peach_manage?section={section}",
                arguments = listOf(navArgument("section") { type = NavType.StringType; nullable = true; defaultValue = null }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                PeachManageScreen(
                    section = backStackEntry.arguments?.getString("section"),
                    onBack = { navController.popBackStack() },
                    onOpenSection = { section -> navController.navigate("peach_manage?section=${section.route}") },
                    onOpenWeb = { path ->
                        navController.navigate("peach_web?path=${java.net.URLEncoder.encode(path, "UTF-8")}")
                    },
                    onOpenBrowse = { navController.openPeachPage(PeachBrowsePages.HUB) },
                    onOpenItem = { item -> navController.openMediaItem(item) }
                )
            }

            scene(
                "peach/{page}?arg={arg}&title={title}",
                arguments = listOf(
                    navArgument("page") { type = NavType.StringType },
                    navArgument("arg") { type = NavType.StringType; nullable = true; defaultValue = null },
                    navArgument("title") { type = NavType.StringType; nullable = true; defaultValue = null }
                ),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                PeachBrowseScreen(
                    page = backStackEntry.arguments?.getString("page") ?: PeachBrowsePages.HUB,
                    arg = backStackEntry.arguments?.getString("arg"),
                    title = backStackEntry.arguments?.getString("title"),
                    onBack = { navController.popBackStack() },
                    onOpenPage = { page, arg, title -> navController.openPeachPage(page, arg, title) },
                    onOpenItem = { item -> navController.openMediaItem(item) }
                )
            }

            scene(
                "peach_web?path={path}",
                arguments = listOf(navArgument("path") { type = NavType.StringType; defaultValue = "/" }),
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) { backStackEntry ->
                PeachWebScreen(
                    path = backStackEntry.arguments?.getString("path") ?: "/",
                    onBack = { navController.popBackStack() }
                )
            }

            scene(
                "server_info",
                enterTransition = { NavTransitions.enter() },
                exitTransition = { NavTransitions.exit() }
            ) {
                ServerInfoScreen(
                    onBackPressed = {
                        navController.popBackStack()
                    }
                )
            }
        }
        val route = currentEntry?.destination?.route
        if (musicState.item != null && route?.startsWith("media_library/") != true &&
            route?.startsWith("navidrome/") != true && route != "music_now_playing") {
            MusicMiniPlayer(
                onOpen = ::openNowPlaying,
                modifier = Modifier.navigationBarsPadding()
            )
        }
    }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ExploreSubPageScaffold(
    title: String,
    onBack: () -> Unit,
    content: @Composable (Modifier) -> Unit
) {
    Scaffold(
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = { Text(title) },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                            contentDescription = androidx.compose.ui.res.stringResource(R.string.cd_back_button)
                        )
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background
                )
            )
        }
    ) { innerPadding ->
        val contentPadding = innerPadding.excludeBottom()
        content(
            Modifier
                .fillMaxSize()
                .padding(contentPadding)
                .consumeWindowInsets(contentPadding)
        )
    }
}
