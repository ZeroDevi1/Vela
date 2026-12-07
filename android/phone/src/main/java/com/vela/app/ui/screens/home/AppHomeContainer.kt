package com.vela.app.ui.screens.home

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.AllInclusive
import androidx.compose.material.icons.outlined.CalendarMonth
import androidx.compose.material.icons.outlined.Dns
import androidx.compose.material.icons.outlined.Explore
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.rounded.AllInclusive
import androidx.compose.material.icons.rounded.CalendarMonth
import androidx.compose.material.icons.rounded.Dns
import androidx.compose.material.icons.rounded.Explore
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.ShortNavigationBar
import androidx.compose.material3.ShortNavigationBarItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.vela.app.ui.screens.catalog.CalendarScreen
import com.vela.app.ui.screens.catalog.CatalogNavigationHost
import com.vela.app.ui.screens.catalog.CatalogScreen
import com.vela.app.ui.screens.dashboard.media.ContentType
import com.vela.app.ui.screens.dashboard.search.FederatedViewScreen
import com.vela.app.ui.screens.dashboard.settings.PlayerSettingsPage
import com.vela.app.ui.screens.dashboard.settings.ServersScreen
import com.vela.app.ui.screens.dashboard.settings.Settings
import com.vela.data.model.BaseItemDto
import com.vela.shared.R
import com.vela.shared.ui.theme.velaMotion

private enum class AppHomeTab(
    val labelRes: Int,
    val selectedIcon: ImageVector,
    val unselectedIcon: ImageVector
) {
    SERVERS(R.string.settings_server_label, Icons.Rounded.Dns, Icons.Outlined.Dns),
    DISCOVER(R.string.catalog_discover, Icons.Rounded.Explore, Icons.Outlined.Explore),
    CALENDAR(R.string.sub_tab, Icons.Rounded.CalendarMonth, Icons.Outlined.CalendarMonth),
    FEDERATED(R.string.federated_search_title, Icons.Rounded.AllInclusive, Icons.Outlined.AllInclusive),
    SETTINGS(R.string.settings, Icons.Rounded.Settings, Icons.Outlined.Settings)
}

/**
 * 应用级首页不依赖某个活动服务器；Scaffold 统一管理导航栏与安全区，内容页不再猜测底栏高度。
 */
@Composable
fun AppHomeContainer(
    onServerSwitched: () -> Unit,
    onNavigateToDetail: (BaseItemDto) -> Unit,
    onNavigateToViewAll: (String, String?, String) -> Unit = { _, _, _ -> },
    onLogout: () -> Unit = {},
    onNavigateToPlayerSettings: (PlayerSettingsPage) -> Unit = {},
    onNavigateToSubtitleSettings: () -> Unit = {},
    onNavigateToInterfaceSettings: () -> Unit = {},
    onNavigateToConnections: () -> Unit = {},
    onNavigateToDownloads: () -> Unit = {},
    onNavigateToCacheSettings: () -> Unit = {},
    onNavigateToAbout: () -> Unit = {},
    onNavigateToNavidrome: (String) -> Unit = {},
    onNavigateToServerInfo: () -> Unit = {},
    onNavigateToPeach: () -> Unit = {},
    onAddUser: (serverUrl: String, serverName: String?) -> Unit = { _, _ -> }
) {
    var selectedTab by rememberSaveable { mutableStateOf(AppHomeTab.SERVERS) }

    CatalogNavigationHost(onNavigateToDetail) { openCatalog ->
        Scaffold(
            containerColor = MaterialTheme.colorScheme.background,
            // 子页面各自拥有 top app bar；外层只分配底部导航空间，避免状态栏 inset 被消费两次。
            contentWindowInsets = WindowInsets(0, 0, 0, 0),
            bottomBar = {
                AppHomeNavigationBar(
                    selectedTab = selectedTab,
                    onSelected = { selectedTab = it }
                )
            }
        ) { contentPadding ->
            val contentModifier = Modifier
                .fillMaxSize()
                .padding(contentPadding)

            val motion = MaterialTheme.velaMotion
            AnimatedContent(
                targetState = selectedTab,
                transitionSpec = {
                    val direction = if (targetState.ordinal >= initialState.ordinal) 1 else -1
                    (fadeIn(motion.defaultEffectsSpec()) +
                        scaleIn(motion.defaultSpatialSpec(), initialScale = 0.975f) +
                        slideInHorizontally(motion.defaultSpatialSpec()) { width ->
                            (width * 0.05f * direction).toInt()
                        })
                        .togetherWith(
                            fadeOut(motion.fastEffectsSpec()) +
                                slideOutHorizontally(motion.fastSpatialSpec()) { width ->
                                    -(width * 0.03f * direction).toInt()
                                }
                        )
                },
                label = "app_home_tab"
            ) { activeTab ->
                when (activeTab) {
                    AppHomeTab.SERVERS -> ServersScreen(
                        onServerSwitched = onServerSwitched,
                        onNavigateToNavidrome = onNavigateToNavidrome,
                        onAddUser = onAddUser,
                        modifier = contentModifier
                    )
                    AppHomeTab.DISCOVER -> CatalogScreen(onNavigateToDetail, openCatalog, contentModifier)
                    AppHomeTab.CALENDAR -> CalendarScreen(onNavigateToDetail, openCatalog, onNavigateToConnections, contentModifier)
                    AppHomeTab.FEDERATED -> FederatedViewScreen(
                        onNavigateToDetail = onNavigateToDetail,
                        onCatalog = openCatalog,
                        onNavigateToLibrary = { library ->
                            val contentType = when (library.collectionType) {
                                "movies" -> ContentType.MOVIES
                                "tvshows" -> ContentType.SERIES
                                "music" -> ContentType.MUSIC
                                "books" -> ContentType.BOOKS
                                else -> ContentType.ALL
                            }
                            onNavigateToViewAll(contentType.name, library.id, library.name.orEmpty())
                        },
                        modifier = contentModifier
                    )
                    AppHomeTab.SETTINGS -> Settings(
                        onLogout = {
                            selectedTab = AppHomeTab.SERVERS
                            onLogout()
                        },
                        onNavigateToPlayerSettings = onNavigateToPlayerSettings,
                        onNavigateToSubtitleSettings = onNavigateToSubtitleSettings,
                        onNavigateToInterfaceSettings = onNavigateToInterfaceSettings,
                        onNavigateToConnections = onNavigateToConnections,
                        onNavigateToServers = { selectedTab = AppHomeTab.SERVERS },
                        onServerSwitched = onServerSwitched,
                        onNavigateToDiscover = { selectedTab = AppHomeTab.DISCOVER },
                        onNavigateToCalendar = { selectedTab = AppHomeTab.CALENDAR },
                        onNavigateToDownloads = onNavigateToDownloads,
                        onNavigateToCacheSettings = onNavigateToCacheSettings,
                        onNavigateToAbout = onNavigateToAbout,
                        onNavigateToServerInfo = onNavigateToServerInfo,
                        onNavigateToPeach = onNavigateToPeach,
                        onNavigateToRequestedItem = onNavigateToDetail,
                        onAddServer = { selectedTab = AppHomeTab.SERVERS },
                        onAddUser = onAddUser,
                        modifier = contentModifier
                    )
                }
            }
        }
    }
}

@Composable
private fun AppHomeNavigationBar(
    selectedTab: AppHomeTab,
    onSelected: (AppHomeTab) -> Unit
) {
    val haptic = LocalHapticFeedback.current
    val motion = MaterialTheme.velaMotion
    Column {
        HorizontalDivider(
            thickness = 0.5.dp,
            color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.35f)
        )
        // M3 Expressive 的 flexible navigation bar：64dp 高、药丸指示器 + 图标弹性回弹。
        ShortNavigationBar(
            containerColor = MaterialTheme.colorScheme.surfaceContainer
        ) {
            AppHomeTab.entries.forEach { tab ->
                val isSelected = selectedTab == tab
                val iconScale by animateFloatAsState(
                    targetValue = if (isSelected) 1.08f else 1f,
                    animationSpec = motion.fastSpatialSpec(),
                    label = "homeTabScale"
                )
                ShortNavigationBarItem(
                    selected = isSelected,
                    onClick = {
                        if (!isSelected) {
                            haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                        }
                        onSelected(tab)
                    },
                    icon = {
                        Icon(
                            imageVector = if (isSelected) tab.selectedIcon else tab.unselectedIcon,
                            contentDescription = null,
                            modifier = Modifier.graphicsLayer {
                                scaleX = iconScale
                                scaleY = iconScale
                            }
                        )
                    },
                    label = { Text(stringResource(tab.labelRes), maxLines = 1) }
                )
            }
        }
    }
}
