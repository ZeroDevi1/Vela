package com.vela.app.ui.components.common

import android.os.Build
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetDefaults
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.SheetState
import androidx.compose.material3.contentColorFor
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.Velocity
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.view.WindowCompat

/**
 * 为独立 Dialog / ModalBottomSheet 窗口配置边到边沉浸（透明系统栏、关闭对比度蒙层），
 * 并在指定 [lightNavigationBars] / [lightStatusBars] 时同步状态栏与手势条前景图标明暗；
 * 全屏表单页弹窗可传入 [clearDim] = true 清除默认窗口暗色遮罩。
 */
@Composable
fun ApplyDialogEdgeToEdgeWindow(
    lightNavigationBars: Boolean? = null,
    lightStatusBars: Boolean? = null,
    clearDim: Boolean = false
) {
    val view = LocalView.current
    SideEffect {
        val window = (view.parent as? DialogWindowProvider)?.window ?: return@SideEffect
        WindowCompat.setDecorFitsSystemWindows(window, false)
        @Suppress("DEPRECATION")
        window.statusBarColor = android.graphics.Color.TRANSPARENT
        @Suppress("DEPRECATION")
        window.navigationBarColor = android.graphics.Color.TRANSPARENT
        if (clearDim) {
            window.setDimAmount(0f)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            window.isNavigationBarContrastEnforced = false
            window.isStatusBarContrastEnforced = false
        }
        val controller = WindowCompat.getInsetsController(window, view)
        if (lightNavigationBars != null) {
            controller.isAppearanceLightNavigationBars = lightNavigationBars
        }
        if (lightStatusBars != null) {
            controller.isAppearanceLightStatusBars = lightStatusBars
        }
    }
}

/** 获取底部系统手势条（小白条）高度加上 [extra] 的留白，用于列表 `contentPadding`。 */
@Composable
fun navigationBarBottomPadding(extra: Dp = 0.dp): Dp =
    WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding() + extra

/**
 * 拦截内部滚动列表撞底或未拖拉面板时撞顶的残余惯性速度，
 * 避免 Material3 1.4 的 `ModalBottomSheet` 在 `onPostFling` 中用欠阻尼弹簧把已展开面板弹飞并上下回弹，
 * 同时保留从顶部下拉拖动面板关闭的正常手势。
 */
@Composable
private fun rememberBottomSheetBounceBlocker(): NestedScrollConnection = remember {
    object : NestedScrollConnection {
        private var draggedSheetDown = false

        override fun onPostScroll(
            consumed: Offset,
            available: Offset,
            source: NestedScrollSource
        ): Offset {
            if (source == NestedScrollSource.UserInput) {
                if (available.y > 0f) {
                    draggedSheetDown = true
                } else if (available.y < 0f) {
                    draggedSheetDown = false
                }
            }
            return Offset.Zero
        }

        override suspend fun onPostFling(consumed: Velocity, available: Velocity): Velocity {
            val wasDraggedDown = draggedSheetDown
            draggedSheetDown = false
            if (available.y < 0f) return available
            if (available.y > 0f && !wasDraggedDown) return available
            return Velocity.Zero
        }
    }
}

/**
 * 项目统一底部弹窗封装：
 * - 关闭 Dialog 窗口导航栏对比度蒙层并默认将 `contentWindowInsets` 归零，让底板与滚动内容自然延伸至小白条下方；
 * - 默认为 `Surface` 外层增加 `statusBarsPadding()`，防止高面板圆角顶边压住状态栏；
 * - 启用手势时自动挂载防回弹嵌套滚动拦截器，避免 Material3 1.4 列表惯性滑到底/顶时整板上下回弹。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun VelaModalBottomSheet(
    onDismissRequest: () -> Unit,
    modifier: Modifier = Modifier,
    sheetState: SheetState = rememberModalBottomSheetState(),
    sheetMaxWidth: Dp = BottomSheetDefaults.SheetMaxWidth,
    sheetGesturesEnabled: Boolean = true,
    shape: Shape = BottomSheetDefaults.ExpandedShape,
    containerColor: Color = BottomSheetDefaults.ContainerColor,
    contentColor: Color = contentColorFor(containerColor),
    tonalElevation: Dp = 0.dp,
    scrimColor: Color = BottomSheetDefaults.ScrimColor,
    dragHandle: @Composable (() -> Unit)? = { BottomSheetDefaults.DragHandle() },
    contentWindowInsets: @Composable () -> WindowInsets = { WindowInsets(0, 0, 0, 0) },
    properties: ModalBottomSheetProperties = ModalBottomSheetDefaults.properties,
    content: @Composable ColumnScope.() -> Unit
) {
    val bounceBlocker = if (sheetGesturesEnabled) rememberBottomSheetBounceBlocker() else null
    ModalBottomSheet(
        onDismissRequest = onDismissRequest,
        modifier = Modifier.statusBarsPadding().then(modifier),
        sheetState = sheetState,
        sheetMaxWidth = sheetMaxWidth,
        sheetGesturesEnabled = sheetGesturesEnabled,
        shape = shape,
        containerColor = containerColor,
        contentColor = contentColor,
        tonalElevation = tonalElevation,
        scrimColor = scrimColor,
        dragHandle = dragHandle,
        contentWindowInsets = contentWindowInsets,
        properties = properties
    ) {
        ApplyDialogEdgeToEdgeWindow(lightNavigationBars = containerColor.luminance() > 0.5f)
        if (bounceBlocker != null) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .nestedScroll(bounceBlocker),
                content = content
            )
        } else {
            content()
        }
    }
}
