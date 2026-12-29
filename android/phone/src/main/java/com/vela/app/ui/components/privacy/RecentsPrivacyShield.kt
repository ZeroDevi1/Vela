package com.vela.app.ui.components.privacy

import android.app.Activity
import android.os.Build
import android.os.SystemClock
import android.view.WindowManager
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.BlurredEdgeTreatment
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import com.vela.data.repository.AuthRepository

/** 当前宿主 Activity 是否处于多任务/后台隐私遮罩状态，供独立 Dialog 窗口（如图片查看器、服务器配置页）同步保护。 */
internal val LocalRecentsPrivacyObscured = compositionLocalOf { false }

/**
 * 标记主页面正在向应用内置播放器转场，避免淡入过渡期间主页面短暂闪现模糊遮罩；
 * 主页面进入 `onStop` 或回到 `onResume` 时立即清空。
 */
internal object PrivacyTransitionGuard {
    @Volatile
    private var openingPlayerAtMs: Long = 0L

    private const val TRANSITION_WINDOW_MS = 1_200L

    fun markOpeningPlayer() {
        openingPlayerAtMs = SystemClock.elapsedRealtime()
    }

    fun isOpeningPlayer(): Boolean {
        val markedAt = openingPlayerAtMs
        return markedAt > 0L && (SystemClock.elapsedRealtime() - markedAt) <= TRANSITION_WINDOW_MS
    }

    fun clear() {
        openingPlayerAtMs = 0L
    }
}

/** 判断会话快照中的当前活动服务器是否为私密服务器。 */
internal fun isPrivateServerActive(snapshot: AuthRepository.ActiveSessionSnapshot?): Boolean {
    if (snapshot == null) return false
    return snapshot.savedServers.firstOrNull { it.id == snapshot.activeServerId }?.isPrivate == true
}

/**
 * 在 Activity 窗口级别同步系统多任务快照与安全表面保护：
 * - `FLAG_SECURE`：保护窗口与 `SurfaceView` 视频层不被截屏、录屏或系统抓取预览；
 * - Android 13+ `setRecentsScreenshotEnabled(false)`：禁止 ActivityTaskManager 生成并缓存多任务缩略图。
 */
internal fun applyActivityPrivacyProtection(activity: Activity, enabled: Boolean) {
    if (enabled) {
        activity.window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
    } else {
        activity.window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
    }
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        activity.setRecentsScreenshotEnabled(!enabled)
    }
}

/**
 * 移动端多任务/后台实时模糊与遮罩容器：
 * - [obscured] 为 false 时零额外模糊开销直接渲染内容，保持子组合树稳定不重建；
 * - [obscured] 为 true 且 [opaqueOnly] 为 false（常规 UI / 全屏弹窗）时：
 *   Android 12+ 使用硬件加速 `Modifier.blur(28.dp)` 叠加半透明主题蒙层保护手势多任务实时卡片，
 *   Android 8.1–11 回退为完全不透明主题底色防止细节泄露；
 * - [opaqueOnly] 为 true（`PlayerActivity` 含 `SurfaceView` 视频层）时：
 *   使用完全不透明深色遮罩严密覆盖 `SurfaceView` 穿透区域，避免视频画面透过模糊层泄露。
 */
@Composable
internal fun RecentsPrivacySurface(
    obscured: Boolean,
    opaqueOnly: Boolean = false,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit
) {
    val canHardwareBlur = !opaqueOnly && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S
    Box(modifier = modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .then(
                    if (obscured && canHardwareBlur) {
                        Modifier.blur(
                            radius = 28.dp,
                            edgeTreatment = BlurredEdgeTreatment.Unbounded
                        )
                    } else {
                        Modifier
                    }
                )
        ) {
            content()
        }
        if (obscured) {
            val shieldColor = when {
                opaqueOnly -> Color(0xFF0A0A0D)
                canHardwareBlur -> MaterialTheme.colorScheme.background.copy(alpha = 0.72f)
                else -> MaterialTheme.colorScheme.background
            }
            val iconContainer = if (opaqueOnly) {
                Color.White.copy(alpha = 0.10f)
            } else {
                MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.72f)
            }
            val iconTint = if (opaqueOnly) {
                Color.White.copy(alpha = 0.78f)
            } else {
                MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.85f)
            }
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(shieldColor),
                contentAlignment = Alignment.Center
            ) {
                Box(
                    modifier = Modifier
                        .size(64.dp)
                        .clip(CircleShape)
                        .background(iconContainer),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Lock,
                        contentDescription = null,
                        tint = iconTint,
                        modifier = Modifier.size(28.dp)
                    )
                }
            }
        }
    }
}
