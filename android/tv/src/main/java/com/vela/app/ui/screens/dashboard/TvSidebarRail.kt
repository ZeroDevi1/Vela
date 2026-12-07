package com.vela.app.ui.screens.dashboard

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Explore
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material.icons.rounded.FavoriteBorder
import androidx.compose.material.icons.rounded.Home
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.shared.R

internal sealed class DashboardDestination(
    val route: String,
    val labelRes: Int,
    val selectedIcon: ImageVector,
    val unselectedIcon: ImageVector
) {
    data object Home : DashboardDestination(
        route = "dashboard_home",
        labelRes = R.string.home,
        selectedIcon = Icons.Rounded.Home,
        unselectedIcon = Icons.Rounded.Home
    )

    data object Library : DashboardDestination(
        route = "dashboard_library",
        labelRes = R.string.dashboard_discover,
        selectedIcon = Icons.Rounded.Explore,
        unselectedIcon = Icons.Rounded.Explore
    )

    data object Search : DashboardDestination(
        route = "dashboard_search",
        labelRes = R.string.search,
        selectedIcon = Icons.Rounded.Search,
        unselectedIcon = Icons.Rounded.Search
    )

    data object Favorites : DashboardDestination(
        route = "dashboard_favorites",
        labelRes = R.string.favorites,
        selectedIcon = Icons.Rounded.Favorite,
        unselectedIcon = Icons.Rounded.FavoriteBorder
    )

    data object Settings : DashboardDestination(
        route = "dashboard_settings",
        labelRes = R.string.settings,
        selectedIcon = Icons.Rounded.Settings,
        unselectedIcon = Icons.Rounded.Settings
    )
}

// 侧边栏 5 项顺序与手机端、iOS 端统一：首页 / 探索 / 收藏 / 设置 / 搜索。
internal fun onlineDestinations(): List<DashboardDestination> = listOf(
    DashboardDestination.Home,
    DashboardDestination.Library,
    DashboardDestination.Favorites,
    DashboardDestination.Settings,
    DashboardDestination.Search
)

internal fun offlineDestinations(): List<DashboardDestination> = listOf(
    DashboardDestination.Home,
    DashboardDestination.Settings
)

/**
 * TV 端 MD3 侧边导航栏：
 * - 失焦收起为 60dp 胶囊图标栏，聚焦时弹性展开至 192dp 显示 10 英尺可读标签；
 * - 内部采用 `focusGroup()` 并拦截左/顶/底越界方向键，避免遥控器焦点跑丢；
 * - 选中项使用 MD3 `secondaryContainer` 胶囊，聚焦项使用高对比 `primary` 胶囊与轻微缩放；
 * - 在已选中的导航项按确认键或右键时直接进入右侧内容区。
 */
@Composable
internal fun TvSidebarRail(
    destinations: List<DashboardDestination>,
    currentRoute: String,
    entryFocusRequester: FocusRequester? = null,
    onMoveRight: () -> Boolean,
    onDestinationSelected: (DashboardDestination) -> Unit,
    onRailFocusChanged: (Boolean) -> Unit = {},
    modifier: Modifier = Modifier
) {
    var railHasFocus by remember { mutableStateOf(false) }
    val colorScheme = MaterialTheme.colorScheme
    val railWidth by animateDpAsState(
        targetValue = if (railHasFocus) 192.dp else 60.dp,
        animationSpec = spring(dampingRatio = 0.84f, stiffness = Spring.StiffnessMediumLow),
        label = "tv_sidebar_width"
    )
    val containerColor by animateColorAsState(
        targetValue = if (railHasFocus) {
            colorScheme.surfaceContainerLow.copy(alpha = 0.96f)
        } else {
            colorScheme.surfaceContainerLow.copy(alpha = 0.72f)
        },
        label = "tv_sidebar_bg"
    )

    Surface(
        modifier = modifier.width(railWidth),
        shape = RoundedCornerShape(24.dp),
        color = containerColor,
        tonalElevation = if (railHasFocus) 6.dp else 2.dp,
        border = BorderStroke(
            width = 1.dp,
            color = colorScheme.outlineVariant.copy(alpha = if (railHasFocus) 0.45f else 0.22f)
        )
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .onFocusChanged {
                    railHasFocus = it.hasFocus
                    onRailFocusChanged(it.hasFocus)
                }
                .focusGroup()
                .padding(horizontal = 8.dp, vertical = 12.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            destinations.forEachIndexed { index, destination ->
                val isSelected = currentRoute == destination.route
                TvSidebarItem(
                    destination = destination,
                    isSelected = isSelected,
                    isFirst = index == 0,
                    isLast = index == destinations.lastIndex,
                    entryFocusRequester = if (isSelected) entryFocusRequester else null,
                    showLabel = railHasFocus,
                    onMoveRight = onMoveRight,
                    onClick = {
                        if (isSelected) {
                            if (!onMoveRight()) {
                                onDestinationSelected(destination)
                            }
                        } else {
                            onDestinationSelected(destination)
                        }
                    }
                )
            }
        }
    }
}

@Composable
private fun TvSidebarItem(
    destination: DashboardDestination,
    isSelected: Boolean,
    isFirst: Boolean,
    isLast: Boolean,
    entryFocusRequester: FocusRequester?,
    showLabel: Boolean,
    onMoveRight: () -> Boolean,
    onClick: () -> Unit
) {
    val colorScheme = MaterialTheme.colorScheme
    var isFocused by remember(destination.route) { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.03f else 1f,
        animationSpec = spring(dampingRatio = 0.8f, stiffness = Spring.StiffnessMedium),
        label = "tv_sidebar_item_scale"
    )
    val pillColor by animateColorAsState(
        targetValue = when {
            isFocused -> colorScheme.primary
            isSelected -> colorScheme.secondaryContainer
            else -> Color.Transparent
        },
        label = "tv_sidebar_item_bg"
    )
    val contentColor by animateColorAsState(
        targetValue = when {
            isFocused -> colorScheme.onPrimary
            isSelected -> colorScheme.onSecondaryContainer
            else -> colorScheme.onSurfaceVariant
        },
        label = "tv_sidebar_item_fg"
    )
    val pillShape = RoundedCornerShape(999.dp)

    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(44.dp)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .then(
                if (entryFocusRequester != null) {
                    Modifier.focusRequester(entryFocusRequester)
                } else {
                    Modifier
                }
            )
            .onPreviewKeyEvent { keyEvent ->
                if (keyEvent.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false
                when (keyEvent.key) {
                    Key.DirectionRight -> onMoveRight()
                    Key.DirectionLeft -> true
                    Key.DirectionUp -> isFirst
                    Key.DirectionDown -> isLast
                    else -> false
                }
            }
            .onFocusChanged { state ->
                isFocused = state.isFocused
            }
            .clip(pillShape)
            .background(pillColor, pillShape)
            .clickable(onClick = onClick)
            .padding(horizontal = if (showLabel) 14.dp else 0.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = if (showLabel) Arrangement.Start else Arrangement.Center
    ) {
        Icon(
            imageVector = if (isSelected || isFocused) destination.selectedIcon else destination.unselectedIcon,
            contentDescription = stringResource(destination.labelRes),
            tint = contentColor,
            modifier = Modifier.size(22.dp)
        )
        if (showLabel) {
            Text(
                text = stringResource(destination.labelRes),
                color = contentColor,
                style = MaterialTheme.typography.labelLarge,
                fontWeight = if (isSelected || isFocused) FontWeight.SemiBold else FontWeight.Medium,
                fontSize = 14.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(start = 12.dp)
            )
        }
    }
}
