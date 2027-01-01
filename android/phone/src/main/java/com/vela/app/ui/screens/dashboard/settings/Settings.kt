package com.vela.app.ui.screens.dashboard.settings

import com.vela.shared.ui.components.common.VelaTonalIconBadge
import com.vela.shared.ui.components.common.bottomContentPadding
import com.vela.shared.ui.components.common.excludeBottom
import com.vela.shared.ui.components.common.velaPressScale
import android.os.Build
import android.content.Context
import android.content.Intent
import android.media.MediaCodecList
import android.net.Uri
import android.provider.Settings as AndroidSettings
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.LocalIndication
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.*
import androidx.compose.material.icons.rounded.*
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import com.vela.app.ui.screens.auth.ServerSwitchDialogsHost
import com.vela.app.ui.screens.auth.ServerSwitchViewModel
import com.vela.app.ui.screens.auth.rememberServerSwitchDialogsState
import com.vela.data.model.BaseItemDto
import com.vela.data.model.SeerrItemIds
import com.vela.data.model.SeerrRequestedItem
import com.vela.app.theme.AppThemeManager
import com.vela.shared.R
import com.vela.data.network.sameServerUrl
import com.vela.data.preferences.NetworkPreferences
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.SubscriptionRepository
import com.vela.data.repository.TraktRepository
import android.hardware.display.DisplayManager
import android.media.MediaCodecInfo
import android.view.Display
import android.widget.Toast
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.style.TextOverflow
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.ui.graphics.luminance
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.vela.shared.preferences.Preferences
import com.vela.app.BuildConfig
import com.vela.app.download.DownloadRepositoryProvider
import com.vela.app.ui.components.privacy.PrivateServerSession
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.player.preferences.PlayerPreferences

/**
 * 设置首页。结构与 iOS 版统一（Vela 品牌）：分组卡片 + 单行条目，状态值显示在右侧。
 *
 * 分组：服务器 → 探索（仅应用首页，有对应页签时）→ 播放 → 连接 → 存储 → 通用 → 隐私 → 关于。
 * Android 独有的选项（语言、网络超时、仅 Wi-Fi 下载、Seerr）保留在对应分组中。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Settings(
    onLogout: () -> Unit = {},
    onNavigateToPlayerSettings: (PlayerSettingsPage) -> Unit = {},
    onNavigateToSubtitleSettings: () -> Unit = {},
    onNavigateToInterfaceSettings: () -> Unit = {},
    onNavigateToConnections: () -> Unit = {},
    /** 未登录根页面传入以切到服务器 tab；为 null（已进入服务器）时原地弹出切换弹窗，不离开当前会话。 */
    onNavigateToServers: (() -> Unit)? = null,
    /** 应用首页传入：切换服务器成功后进入该服务器。为 null 时（已在服务器内）由会话切换流程刷新当前页面。 */
    onServerSwitched: (() -> Unit)? = null,
    /** 应用首页的「发现」「订阅」页签；为 null 时不显示「探索」分组。 */
    onNavigateToDiscover: (() -> Unit)? = null,
    onNavigateToCalendar: (() -> Unit)? = null,
    onNavigateToDownloads: () -> Unit = {},
    onNavigateToCacheSettings: () -> Unit = {},
    onNavigateToAbout: () -> Unit = {},
    onNavigateToServerInfo: () -> Unit = {},
    onNavigateToPeach: () -> Unit = {},
    onNavigateToNavidrome: (String) -> Unit = {},
    onNavigateToRequestedItem: (BaseItemDto) -> Unit = {},
    onAddServer: () -> Unit = {},
    onAddUser: (serverUrl: String, serverName: String?) -> Unit = { _, _ -> },
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val uriHandler = LocalUriHandler.current
    val preferences = remember(context) { Preferences(context) }
    val themeMode by preferences.ThemeMode().collectAsStateWithLifecycle(
        initialValue = preferences.getThemeMode()
    )
    val dynamicColorEnabled by preferences.DynamicColorEnabled().collectAsStateWithLifecycle(
        initialValue = preferences.isDynamicColorEnabled()
    )
    val privacyModeEnabled by preferences.PrivacyModeEnabled().collectAsStateWithLifecycle(
        initialValue = preferences.isPrivacyModeEnabled()
    )
    val subscriptionRepo = remember(context) { SubscriptionRepository(context) }
    val traktRepo = remember(context) { TraktRepository.getInstance(context.applicationContext) }
    var moviePilotConnected by remember { mutableStateOf(subscriptionRepo.loggedIn) }
    var traktConnected by remember { mutableStateOf(traktRepo.loggedIn) }
    var showThemeDialog by remember { mutableStateOf(false) }
    val viewModel: SettingsViewModel = viewModel { SettingsViewModel(context) }
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(context.applicationContext as android.app.Application)
    }
    val serversViewModel: ServersViewModel = viewModel {
        ServersViewModel(context.applicationContext as android.app.Application)
    }
    val uiState by viewModel.uiState.collectAsState()
    val serverSwitchUiState by serverSwitchViewModel.uiState.collectAsState()
    val serversUiState by serversViewModel.uiState.collectAsState()
    val musicServers by serversViewModel.musicServers.collectAsStateWithLifecycle()
    val capabilities = remember(context) { detectVideoCapabilities(context) }
    val downloads by remember(context) {
        DownloadRepositoryProvider.getInstance(context).observeTrackedDownloads()
    }.collectAsState()
    val playerPreferences = remember(context) { PlayerPreferences(context) }
    var playerEngine by remember { mutableStateOf(playerPreferences.getPlayerEngine()) }
    val unlockedPrivateServerIds by PrivateServerSession.unlockedIds.collectAsState()
    val hasUnlockedPrivateServer = unlockedPrivateServerIds.isNotEmpty()
    val guardPrivateServer = rememberPrivateServerGuard()
    val listState = rememberLazyListState()
    val scrollBehavior = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()
    val serverSwitchDialogsState = rememberServerSwitchDialogsState()
    var configuringServerId by remember { mutableStateOf<String?>(null) }
    var pendingRemovalId by remember { mutableStateOf<String?>(null) }
    val serverActionsEnabled = !serversUiState.isBusy && !serverSwitchUiState.isBusy

    LaunchedEffect(serversUiState.actionError) {
        val error = serversUiState.actionError ?: return@LaunchedEffect
        Toast.makeText(context, error, Toast.LENGTH_LONG).show()
        serversViewModel.clearActionError()
    }

    var showNetworkDialog by remember { mutableStateOf(false) }
    var editingNetworkTimeout by remember { mutableStateOf<NetworkTimeoutField?>(null) }

    // 从播放设置返回时刷新非响应式的播放器引擎设置。
    val lifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                playerEngine = playerPreferences.getPlayerEngine()
                moviePilotConnected = subscriptionRepo.loggedIn
                traktConnected = traktRepo.loggedIn
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(uiState.activeServerId) {
        viewModel.reloadSeerrConnection()
    }

    /** 当前服务器打开配置；其他服务器切换过去（应用首页切换后进入该服务器）。 */
    fun onServerRowClick(server: AuthRepository.SavedServer) {
        guardPrivateServer(server) {
            when {
                server.id == uiState.activeServerId -> configuringServerId = server.id
                onServerSwitched != null -> serversViewModel.switchServer(server.id, onServerSwitched)
                else -> serverSwitchViewModel.switchServer(serverId = server.id, activeServerId = uiState.activeServerId)
            }
        }
    }

    Scaffold(
        modifier = modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            LargeTopAppBar(
                title = { Text(stringResource(R.string.settings), fontWeight = FontWeight.Bold) },
                scrollBehavior = scrollBehavior,
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainer
                )
            )
        }
    ) { innerPadding ->
        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding.excludeBottom()),
            state = listState,
            contentPadding = PaddingValues(bottom = 112.dp)
        ) {
            item {
                SettingsGroup(
                    title = stringResource(R.string.settings_server_label),
                    dividerInset = IconDividerInset,
                    rows = buildList {
                        uiState.savedServers.forEach { server ->
                            add {
                                ServerRow(
                                    server = server,
                                    isActive = server.id == uiState.activeServerId,
                                    enabled = serverActionsEnabled,
                                    onClick = { onServerRowClick(server) },
                                    onRemove = {
                                        guardPrivateServer(server) { pendingRemovalId = server.id }
                                    },
                                    onConfigure = {
                                        guardPrivateServer(server) {
                                            configuringServerId = server.id
                                        }
                                    }
                                )
                            }
                        }
                        musicServers.forEach { musicAccount ->
                            add {
                                SettingsRow(
                                    title = musicAccount.displayName,
                                    icon = Icons.Rounded.MusicNote,
                                    subtitle = listOf("Navidrome", musicAccount.username)
                                        .filter { it.isNotBlank() }
                                        .joinToString(" · "),
                                    enabled = serverActionsEnabled,
                                    trailing = {
                                        RemoveServerButton(musicAccount.displayName, serverActionsEnabled) {
                                            pendingRemovalId = musicAccount.accountKey
                                        }
                                    },
                                    onClick = { onNavigateToNavidrome(musicAccount.accountKey) }
                                )
                            }
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.settings_add_server),
                                icon = Icons.Rounded.Add,
                                titleColor = MaterialTheme.colorScheme.primary,
                                showChevron = false,
                                onClick = onNavigateToServers ?: onAddServer
                            )
                        }
                        val activeServer = uiState.savedServers.firstOrNull { it.id == uiState.activeServerId }
                        val activeServerAccessible = activeServer != null &&
                            (!activeServer.isPrivate || activeServer.id in unlockedPrivateServerIds)
                        if (activeServerAccessible && activeServer.serverTypeRaw.equals("PEACH", ignoreCase = true)) {
                            add {
                                SettingsRow(
                                    title = stringResource(R.string.peach_manage_title),
                                    icon = Icons.Rounded.AdminPanelSettings,
                                    onClick = onNavigateToPeach
                                )
                            }
                        }
                        if (uiState.isAdministrator == true && onNavigateToServers == null) {
                            add {
                                SettingsRow(
                                    title = stringResource(R.string.admin_panel),
                                    icon = Icons.Rounded.AdminPanelSettings,
                                    onClick = onNavigateToServerInfo
                                )
                            }
                        }
                    }
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.settings_section_explore),
                    dividerInset = IconDividerInset,
                    rows = buildList {
                        onNavigateToDiscover?.let { open ->
                            add { SettingsRow(title = stringResource(R.string.catalog_discover), icon = Icons.Rounded.Explore, onClick = open) }
                        }
                        onNavigateToCalendar?.let { open ->
                            add { SettingsRow(title = stringResource(R.string.settings_subscription_calendar), icon = Icons.Rounded.CalendarMonth, onClick = open) }
                        }
                    }
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.settings_section_playback),
                    rows = listOf(
                        // 与 iOS「设置 → 播放」相同的入口与顺序：播放 / 视频 / 音频 / 字幕 / 手势 / 界面，然后是媒体库配置。
                        { SettingsRow(title = stringResource(R.string.player_settings_title), onClick = { onNavigateToPlayerSettings(PlayerSettingsPage.PLAYBACK) }) },
                        { SettingsRow(title = stringResource(R.string.video_settings_title), onClick = { onNavigateToPlayerSettings(PlayerSettingsPage.VIDEO) }) },
                        { SettingsRow(title = stringResource(R.string.audio_settings_title), onClick = { onNavigateToPlayerSettings(PlayerSettingsPage.AUDIO) }) },
                        { SettingsRow(title = stringResource(R.string.subtitle_settings_title), onClick = onNavigateToSubtitleSettings) },
                        { SettingsRow(title = stringResource(R.string.gesture_settings_title), onClick = { onNavigateToPlayerSettings(PlayerSettingsPage.GESTURES) }) },
                        { SettingsRow(title = stringResource(R.string.player_ui_settings_title), onClick = { onNavigateToPlayerSettings(PlayerSettingsPage.INTERFACE) }) },
                        { SettingsRow(title = stringResource(R.string.settings_library_config), onClick = onNavigateToInterfaceSettings) },
                        { SettingsRow(title = stringResource(R.string.player_settings_player_engine), value = playerEngine) },
                        { SettingsRow(title = stringResource(R.string.settings_dolby_vision), value = supportText(capabilities.dolbyVision)) },
                        { SettingsRow(title = stringResource(R.string.settings_hdr10), value = supportText(capabilities.hdr10)) },
                        { SettingsRow(title = stringResource(R.string.settings_av1_hardware), value = supportText(capabilities.av1Hardware)) }
                    )
                )
            }

            item {
                // MoviePilot / Trakt / Seerr 的连接状态在一级行直接外显，与 Apple 端一致。
                val connectedText = stringResource(R.string.settings_status_connected)
                val disconnectedText = stringResource(R.string.settings_status_disconnected)
                val seerrConnected = uiState.seerr.status == SeerrConnectionStatus.CONNECTED ||
                    uiState.seerr.hasSavedConnection
                SettingsGroup(
                    title = stringResource(R.string.settings_connections),
                    rows = listOf(
                        {
                            SettingsRow(
                                title = "MoviePilot",
                                value = if (moviePilotConnected) connectedText else disconnectedText,
                                onClick = onNavigateToConnections
                            )
                        },
                        {
                            SettingsRow(
                                title = "Trakt",
                                value = if (traktConnected) connectedText else disconnectedText,
                                onClick = onNavigateToConnections
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.settings_seerr),
                                value = if (seerrConnected) connectedText else disconnectedText,
                                onClick = onNavigateToConnections
                            )
                        }
                    )
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.settings_section_storage),
                    rows = listOf(
                        {
                            SettingsRow(
                                title = stringResource(R.string.downloads),
                                value = stringResource(R.string.settings_downloads_count, downloads.count { it.isOfflineAvailable }),
                                onClick = onNavigateToDownloads
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.settings_wifi_only_downloads),
                                trailing = {
                                    Switch(
                                        checked = uiState.wifiOnlyDownloads,
                                        onCheckedChange = { viewModel.setWifiOnlyDownloads(it) }
                                    )
                                }
                            )
                        },
                        { SettingsRow(title = stringResource(R.string.settings_cache), onClick = onNavigateToCacheSettings) }
                    )
                )
            }

            item {
                val themeLabel = when (themeMode) {
                    Preferences.THEME_MODE_LIGHT -> stringResource(R.string.settings_theme_light)
                    Preferences.THEME_MODE_DARK -> stringResource(R.string.settings_theme_dark)
                    else -> stringResource(R.string.settings_theme_system)
                }
                SettingsGroup(
                    title = stringResource(R.string.settings_general),
                    rows = buildList {
                        add {
                            SettingsRow(
                                title = stringResource(R.string.settings_theme),
                                value = themeLabel,
                                onClick = { showThemeDialog = true }
                            )
                        }
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                            add {
                                SettingsRow(
                                    title = stringResource(R.string.settings_dynamic_color),
                                    subtitle = stringResource(R.string.settings_dynamic_color_subtitle),
                                    subtitleMaxLines = 2,
                                    trailing = {
                                        Switch(
                                            checked = dynamicColorEnabled,
                                            onCheckedChange = preferences::setDynamicColorEnabled
                                        )
                                    }
                                )
                            }
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.settings_language),
                                value = stringResource(R.string.settings_auto),
                                onClick = { openAppLanguageSettings(context) }
                            )
                        }
                        add { SettingsRow(title = stringResource(R.string.settings_network), onClick = { showNetworkDialog = true }) }
                    }
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.settings_section_privacy),
                    dividerInset = IconDividerInset,
                    rows = listOf(
                        {
                            SettingsRow(
                                title = stringResource(R.string.settings_privacy_mode),
                                icon = Icons.Rounded.VisibilityOff,
                                subtitle = stringResource(R.string.settings_privacy_mode_subtitle),
                                subtitleMaxLines = 2,
                                trailing = {
                                    Switch(
                                        checked = privacyModeEnabled,
                                        onCheckedChange = preferences::setPrivacyModeEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.settings_lock_private_servers),
                                icon = Icons.Rounded.Lock,
                                titleColor = MaterialTheme.colorScheme.primary,
                                showChevron = false,
                                enabled = hasUnlockedPrivateServer,
                                onClick = {
                                    PrivateServerSession.lockAll()
                                    com.vela.app.playback.PlaybackMediaSession.stop(context)
                                    Toast.makeText(context, R.string.settings_private_servers_locked, Toast.LENGTH_SHORT).show()
                                }
                            )
                        }
                    )
                )
            }

            item {
                SettingsGroup(
                    title = null,
                    footer = stringResource(R.string.settings_footer_license),
                    rows = listOf(
                        { SettingsRow(title = stringResource(R.string.settings_version), value = BuildConfig.VERSION_NAME) },
                        { SettingsRow(title = stringResource(R.string.about_title), onClick = onNavigateToAbout) },
                        {
                            SettingsRow(
                                title = stringResource(R.string.settings_project_home),
                                titleColor = MaterialTheme.colorScheme.primary,
                                showChevron = false,
                                onClick = { uriHandler.openUri(ProjectHomeUrl) }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.logout),
                                titleColor = MaterialTheme.colorScheme.error,
                                showChevron = false,
                                onClick = { viewModel.logout(onLogout) }
                            )
                        }
                    )
                )
            }
            item { Spacer(modifier = Modifier.height(24.dp)) }
        }
    }

    uiState.error?.let { error ->
        LaunchedEffect(error) {
            viewModel.clearError()
        }
    }

    if (showThemeDialog) {
        ThemeModeDialog(
            selectedMode = themeMode,
            onDismiss = { showThemeDialog = false },
            onSelect = { mode ->
                preferences.setThemeMode(mode)
                AppThemeManager.applyThemeMode(context, mode)
                showThemeDialog = false
            }
        )
    }

    if (showNetworkDialog) {
        NetworkSettingsDialog(
            requestTimeoutMs = uiState.requestTimeoutMs,
            connectionTimeoutMs = uiState.connectionTimeoutMs,
            socketTimeoutMs = uiState.socketTimeoutMs,
            onDismiss = { showNetworkDialog = false },
            onSelectField = { field ->
                showNetworkDialog = false
                editingNetworkTimeout = field
            }
        )
    }

    editingNetworkTimeout?.let { field ->
        val initialValue = when (field) {
            NetworkTimeoutField.REQUEST -> uiState.requestTimeoutMs
            NetworkTimeoutField.CONNECTION -> uiState.connectionTimeoutMs
            NetworkTimeoutField.SOCKET -> uiState.socketTimeoutMs
        }
        TimeoutValueDialog(
            field = field,
            initialValue = initialValue,
            onDismiss = { editingNetworkTimeout = null },
            onSave = { value ->
                when (field) {
                    NetworkTimeoutField.REQUEST -> viewModel.setRequestTimeoutMs(value)
                    NetworkTimeoutField.CONNECTION -> viewModel.setConnectionTimeoutMs(value)
                    NetworkTimeoutField.SOCKET -> viewModel.setSocketTimeoutMs(value)
                }
                editingNetworkTimeout = null
            }
        )
    }

    if (uiState.seerrRequestedItems.mediaType != null) {
        SeerrRequestedItemsDialog(
            state = uiState.seerrRequestedItems,
            onDismiss = viewModel::clearSeerrRequestedItems,
            onItemClick = { item ->
                viewModel.clearSeerrRequestedItems()
                onNavigateToRequestedItem(item.toBaseItem())
            }
        )
    }

    // 服务器配置（备注、私密、STRM、地址、线路），与 iOS 的服务器编辑页对应；与「服务器」页签共用同一实现。
    serversUiState.servers.firstOrNull { it.id == configuringServerId }?.let { server ->
        ServerConfigScreen(
            server = server,
            isBusy = serversUiState.isBusy,
            isSaving = serversUiState.isSavingConfig,
            onRemoveServer = { pendingRemovalId = server.id },
            onDismiss = { if (!serversUiState.isBusy) configuringServerId = null },
            onSave = { note, preferStrmOriginalPath, host, https, port, path, isPrivate ->
                serversViewModel.saveServerConfig(
                    serverId = server.id,
                    isPrivate = isPrivate,
                    note = note,
                    preferStrmOriginalPath = preferStrmOriginalPath,
                    host = host,
                    https = https,
                    port = port,
                    path = path,
                    onSuccess = { configuringServerId = null }
                )
            },
            onAddLine = { url, name -> serversViewModel.addServerLine(server.id, url, name) },
            onSwitchLine = { lineId -> serversViewModel.switchServerLine(server.id, lineId) },
            onRemoveLine = { lineId -> serversViewModel.removeServerLine(server.id, lineId) },
            onAutoSelect = { serversViewModel.autoSelectServerLine(server.id) },
            onSetAutoRoute = { enabled -> serversViewModel.setAutoRouteEnabled(server.id, enabled) }
        )
    }

    ServerRemovalDialog(
        targetId = pendingRemovalId,
        viewModel = serversViewModel,
        onDismiss = { pendingRemovalId = null },
        onRemoved = { configuringServerId = null },
        onSignedOut = onLogout
    )

    ServerSwitchDialogsHost(
        state = serverSwitchDialogsState,
        savedServers = uiState.savedServers,
        activeServerId = uiState.activeServerId,
        currentServerName = uiState.serverName,
        currentServerUrl = uiState.serverUrl,
        isSwitching = serverSwitchUiState.isBusy,
        onAddServer = onAddServer,
        onAddUser = onAddUser,
        onServerSelected = { server, dismissDialog ->
            guardPrivateServer(server) {
                serverSwitchViewModel.switchServer(
                    serverId = server.id,
                    activeServerId = uiState.activeServerId,
                    onSwitchComplete = dismissDialog
                )
            }
        },
        onRemoveServer = { id, complete ->
            serverSwitchViewModel.removeServer(id, complete, onSignedOut = onLogout)
        }
    )
}

private const val ProjectHomeUrl = "https://github.com/ZeroDevi1/Vela"

@Composable
private fun ThemeModeDialog(
    selectedMode: String,
    onDismiss: () -> Unit,
    onSelect: (String) -> Unit
) {
    val options = listOf(
        Preferences.THEME_MODE_SYSTEM to stringResource(R.string.settings_theme_system),
        Preferences.THEME_MODE_LIGHT to stringResource(R.string.settings_theme_light),
        Preferences.THEME_MODE_DARK to stringResource(R.string.settings_theme_dark)
    )
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.settings_theme)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                options.forEach { (mode, label) ->
                    val selected = mode == selectedMode
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { onSelect(mode) }
                            .padding(vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        RadioButton(
                            selected = selected,
                            onClick = { onSelect(mode) }
                        )
                        Spacer(modifier = Modifier.width(12.dp))
                        Text(
                            text = label,
                            style = MaterialTheme.typography.bodyLarge,
                            color = MaterialTheme.colorScheme.onSurface
                        )
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text(stringResource(R.string.cancel))
            }
        }
    )
}

/** 带图标的分组里，分隔线从文字起点开始。 */
private val IconDividerInset = 72.dp

private fun openAppLanguageSettings(context: Context) {
    val appLanguageIntent = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        Intent(AndroidSettings.ACTION_APP_LOCALE_SETTINGS).apply {
            data = Uri.fromParts("package", context.packageName, null)
        }
    } else {
        Intent(AndroidSettings.ACTION_LOCALE_SETTINGS)
    }
    val fallbackIntent = Intent(AndroidSettings.ACTION_LOCALE_SETTINGS)
    val intentToLaunch = when {
        appLanguageIntent.resolveActivity(context.packageManager) != null -> appLanguageIntent
        fallbackIntent.resolveActivity(context.packageManager) != null -> fallbackIntent
        else -> return
    }
    context.startActivity(intentToLaunch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
}

private fun SeerrRequestedItem.toBaseItem(): BaseItemDto {
    return BaseItemDto(
        id = localItemId ?: SeerrItemIds.detailId(tmdbId, mediaType),
        name = title,
        type = if (mediaType.equals("tv", ignoreCase = true)) "Series" else "Movie",
        providerIds = mapOf("tmdb" to tmdbId),
        productionYear = productionYear,
        imageUrl = posterUrl
    )
}

// MARK: - 分组列表组件（与 iOS 设置页的分组样式一致）

/**
 * 一个分组：小号灰色标题 + 圆角卡片，条目之间插入分隔线。
 *
 * @param title 分组标题；null 时只留出间距。
 * @param footer 卡片下方的说明文字。
 * @param dividerInset 分隔线左缩进：无图标条目与文字对齐为 20dp，带图标的分组传 [IconDividerInset]。
 * @param rows 各条目；由分组统一插入分隔线，条目自身不关心位置。
 */
@Composable
internal fun SettingsGroup(
    title: String?,
    rows: List<@Composable () -> Unit>,
    footer: String? = null,
    dividerInset: Dp = 20.dp
) {
    if (rows.isEmpty()) return
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp)
    ) {
        if (title != null) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.SemiBold,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(start = 16.dp, top = 22.dp, bottom = 8.dp)
            )
        } else {
            Spacer(modifier = Modifier.height(24.dp))
        }
        val isLightTheme = MaterialTheme.colorScheme.background.luminance() > 0.5f
        val groupContainerColor = if (isLightTheme) {
            MaterialTheme.colorScheme.surfaceContainerLowest
        } else {
            MaterialTheme.colorScheme.surfaceContainer
        }
        Surface(
            shape = RoundedCornerShape(24.dp),
            color = groupContainerColor,
            tonalElevation = if (isLightTheme) 0.dp else 1.dp,
            border = BorderStroke(
                width = 0.75.dp,
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = if (isLightTheme) 0.30f else 0.35f)
            )
        ) {
            Column(modifier = Modifier.fillMaxWidth()) {
                rows.forEachIndexed { index, row ->
                    if (index > 0) {
                        HorizontalDivider(
                            modifier = Modifier.padding(start = dividerInset),
                            thickness = 0.5.dp,
                            color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.6f)
                        )
                    }
                    row()
                }
            }
        }
        if (footer != null) {
            Text(
                text = footer,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(start = 20.dp, end = 20.dp, top = 8.dp)
            )
        }
    }
}

/**
 * 单行条目：可选图标 + 标题 + 右侧状态值 / 自定义控件 + 箭头。
 *
 * @param titleColor 操作类条目（添加服务器、项目主页、退出登录）用强调色或错误色，不显示箭头。
 * @param enabled 为 false 时变灰且不可点击（如没有已解锁的私密服务器时的「立即锁定」）。
 */
@Composable
internal fun SettingsRow(
    title: String,
    icon: ImageVector? = null,
    subtitle: String? = null,
    subtitleMaxLines: Int = 1,
    value: String? = null,
    titleColor: Color = MaterialTheme.colorScheme.onSurface,
    enabled: Boolean = true,
    trailing: @Composable (() -> Unit)? = null,
    onClick: (() -> Unit)? = null,
    showChevron: Boolean = onClick != null
) {
    val alpha = if (enabled) 1f else 0.38f
    val interactionSource = remember { MutableInteractionSource() }
    val clickable = onClick != null && enabled
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 54.dp)
            .then(
                if (clickable) {
                    Modifier
                        .velaPressScale(interactionSource, pressedScale = 0.985f)
                        .clickable(
                            interactionSource = interactionSource,
                            indication = LocalIndication.current,
                            onClick = onClick
                        )
                } else {
                    Modifier
                }
            )
            .padding(horizontal = 18.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (icon != null) {
            VelaTonalIconBadge(
                icon = icon,
                containerColor = MaterialTheme.colorScheme.secondaryContainer.copy(alpha = alpha),
                contentColor = MaterialTheme.colorScheme.onSecondaryContainer.copy(alpha = alpha),
                size = 38.dp,
                iconSize = 20.dp,
                cornerRadius = 12.dp
            )
            Spacer(modifier = Modifier.width(16.dp))
        }
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                color = titleColor.copy(alpha = alpha),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            if (!subtitle.isNullOrBlank()) {
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = subtitleMaxLines,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
        if (value != null) {
            Text(
                text = value,
                style = MaterialTheme.typography.bodyLarge,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
                modifier = Modifier.padding(start = 12.dp)
            )
        }
        trailing?.invoke()
        if (showChevron && onClick != null) {
            Icon(
                imageVector = Icons.AutoMirrored.Rounded.KeyboardArrowRight,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.6f),
                modifier = Modifier
                    .padding(start = 6.dp)
                    .size(20.dp)
            )
        }
    }
}

/** 服务器条目：私密服务器显示锁图标；当前服务器打勾，点按打开配置，其余点按切换。 */
@Composable
private fun ServerRow(
    server: AuthRepository.SavedServer,
    isActive: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
    onRemove: () -> Unit,
    onConfigure: () -> Unit
) {
    val kind = when {
        server.serverTypeRaw.equals("EMBY", ignoreCase = true) -> "Emby"
        server.serverTypeRaw.equals("JELLYFIN", ignoreCase = true) -> "Jellyfin"
        server.serverTypeRaw.equals("PEACH", ignoreCase = true) -> "Peach"
        else -> server.serverTypeRaw
    }
    val host = server.activeLine()?.url?.let { runCatching { Uri.parse(it).host }.getOrNull() } ?: server.serverUrl
    SettingsRow(
        title = server.displayName(),
        enabled = enabled,
        icon = if (server.isPrivate) Icons.Rounded.Lock else Icons.Rounded.Dns,
        subtitle = listOf(kind, server.username, host).filter { it.isNotBlank() }.joinToString(" · "),
        trailing = {
            if (isActive) {
                Icon(
                    imageVector = Icons.Rounded.Check,
                    contentDescription = stringResource(R.string.settings_switch_server),
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(22.dp)
                )
            }
            RemoveServerButton(server.displayName(), enabled, onRemove)
            IconButton(enabled = enabled, onClick = onConfigure) {
                Icon(
                    imageVector = Icons.AutoMirrored.Rounded.KeyboardArrowRight,
                    contentDescription = stringResource(R.string.settings_server_config),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.6f)
                )
            }
        },
        showChevron = false,
        onClick = onClick
    )
}

@Composable
private fun RemoveServerButton(name: String, enabled: Boolean, onClick: () -> Unit) {
    IconButton(enabled = enabled, onClick = onClick) {
        Icon(
            imageVector = Icons.Rounded.Delete,
            contentDescription = stringResource(R.string.settings_delete_server_named, name),
            tint = MaterialTheme.colorScheme.error,
            modifier = Modifier.size(20.dp)
        )
    }
}

@Composable
private fun supportText(supported: Boolean): String =
    stringResource(if (supported) R.string.settings_supported else R.string.settings_unsupported)

/** 本机视频能力：杜比视界解码器、屏幕 HDR10、AV1 硬件解码。与 iOS 设置页的三项能力对应。 */
private data class DeviceVideoCapabilities(
    val dolbyVision: Boolean,
    val hdr10: Boolean,
    val av1Hardware: Boolean
)

private fun detectVideoCapabilities(context: Context): DeviceVideoCapabilities {
    val decoders = runCatching {
        MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { !it.isEncoder }
    }.getOrDefault(emptyList())
    fun hasDecoder(mimeType: String, hardwareOnly: Boolean): Boolean = decoders.any { info ->
        info.supportedTypes.any { it.equals(mimeType, ignoreCase = true) } && (!hardwareOnly || info.isHardwareDecoder())
    }
    return DeviceVideoCapabilities(
        dolbyVision = hasDecoder("video/dolby-vision", hardwareOnly = false),
        hdr10 = Display.HdrCapabilities.HDR_TYPE_HDR10 in displayHdrTypes(context),
        av1Hardware = hasDecoder("video/av01", hardwareOnly = true)
    )
}

/** API 29 起系统直接给出；更早的版本按软件解码器的命名约定排除。 */
private fun MediaCodecInfo.isHardwareDecoder(): Boolean =
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
        isHardwareAccelerated
    } else {
        !name.startsWith("OMX.google.", ignoreCase = true) && !name.startsWith("c2.android.", ignoreCase = true)
    }

/** 主屏幕支持的 HDR 类型；`hdrCapabilities` 在 API 34 被标记废弃，但仍是 API 27 起通用的查询方式。 */
@Suppress("DEPRECATION")
private fun displayHdrTypes(context: Context): IntArray {
    val displayManager = context.getSystemService(Context.DISPLAY_SERVICE) as? DisplayManager ?: return IntArray(0)
    val display = displayManager.getDisplay(Display.DEFAULT_DISPLAY) ?: return IntArray(0)
    return display.hdrCapabilities?.supportedHdrTypes ?: IntArray(0)
}

@Preview(showBackground = true)
@Composable
fun SettingsPreview() {
    Settings()
}

private enum class NetworkTimeoutField(val titleRes: Int) {
    REQUEST(R.string.settings_request_timeout),
    CONNECTION(R.string.settings_connection_timeout),
    SOCKET(R.string.settings_socket_timeout)
}

@Composable
private fun NetworkSettingsDialog(
    requestTimeoutMs: Int,
    connectionTimeoutMs: Int,
    socketTimeoutMs: Int,
    onDismiss: () -> Unit,
    onSelectField: (NetworkTimeoutField) -> Unit
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.settings_network)) },
        text = {
            Column {
                NetworkDialogItem(
                    title = stringResource(R.string.settings_request_timeout),
                    value = "$requestTimeoutMs ms",
                    onClick = { onSelectField(NetworkTimeoutField.REQUEST) }
                )
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                NetworkDialogItem(
                    title = stringResource(R.string.settings_connection_timeout),
                    value = "$connectionTimeoutMs ms",
                    onClick = { onSelectField(NetworkTimeoutField.CONNECTION) }
                )
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                NetworkDialogItem(
                    title = stringResource(R.string.settings_socket_timeout),
                    value = "$socketTimeoutMs ms",
                    onClick = { onSelectField(NetworkTimeoutField.SOCKET) }
                )
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text(stringResource(R.string.settings_close))
            }
        }
    )
}

@Composable
private fun NetworkDialogItem(
    title: String,
    value: String,
    onClick: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.onSurface
            )
            Text(
                text = value,
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
        Icon(
            imageVector = Icons.Rounded.ChevronRight,
            contentDescription = null,
            tint = MaterialTheme.colorScheme.onSurfaceVariant
        )
    }
}

@Composable
private fun TimeoutValueDialog(
    field: NetworkTimeoutField,
    initialValue: Int,
    onDismiss: () -> Unit,
    onSave: (Int) -> Unit
) {
    var textValue by remember(initialValue) { mutableStateOf(initialValue.toString()) }
    val parsedValue = textValue.toIntOrNull()
    val isValid = parsedValue != null &&
        parsedValue in NetworkPreferences.MIN_TIMEOUT_MS..NetworkPreferences.MAX_TIMEOUT_MS
    val hasValidationError = textValue.isNotBlank() && !isValid

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(field.titleRes)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = textValue,
                    onValueChange = { input ->
                        textValue = input.filter { it.isDigit() }.take(6)
                    },
                    label = { Text(stringResource(R.string.settings_milliseconds)) },
                    singleLine = true,
                    isError = hasValidationError,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                )
                Text(
                    text = stringResource(
                        R.string.settings_allowed_range_ms,
                        NetworkPreferences.MIN_TIMEOUT_MS,
                        NetworkPreferences.MAX_TIMEOUT_MS
                    ),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                if (hasValidationError) {
                    Text(
                        text = stringResource(R.string.settings_enter_valid_milliseconds),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error
                    )
                }
            }
        },
        confirmButton = {
            TextButton(
                enabled = isValid,
                onClick = { parsedValue?.let(onSave) }
            ) {
                Text(stringResource(R.string.settings_apply))
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text(stringResource(R.string.cancel))
            }
        }
    )
}
