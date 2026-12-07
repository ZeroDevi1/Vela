package com.vela.app.ui.components

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex

/**
 * 遥控器焦点高亮（MD3 for TV）：获得焦点时铺 tonal 容器底色、描高对比主题焦点环并轻微弹性抬升。
 *
 * 必须放在 `clickable` / `toggleable` / `focusable` 之前，`onFocusChanged` 才能观察到其后的焦点目标。
 * 判断用 `hasFocus`，行内子控件（Slider、默认值按钮等）获得焦点时整行同样高亮。
 *
 * @param shape 高亮底色与描边的形状，同时裁剪其后的点击水波纹。
 * @param scaleOnFocus 获得焦点时的轻微缩放比例，默认 1.02f 以增强 10 英尺远距反馈。
 */
fun Modifier.tvFocusHighlight(
    shape: Shape = RoundedCornerShape(14.dp),
    scaleOnFocus: Float = 1.02f
): Modifier = composed {
    var focused by remember { mutableStateOf(false) }
    val colorScheme = MaterialTheme.colorScheme
    val scale by animateFloatAsState(
        targetValue = if (focused) scaleOnFocus else 1f,
        animationSpec = spring(dampingRatio = 0.8f, stiffness = Spring.StiffnessMedium),
        label = "tv_focus_scale"
    )
    val fill by animateColorAsState(
        targetValue = if (focused) colorScheme.primaryContainer.copy(alpha = 0.34f) else Color.Transparent,
        label = "tv_focus_fill"
    )
    val stroke by animateColorAsState(
        targetValue = if (focused) colorScheme.primary else Color.Transparent,
        label = "tv_focus_stroke"
    )
    zIndex(if (focused) 1f else 0f)
        .graphicsLayer {
            scaleX = scale
            scaleY = scale
        }
        .onFocusChanged { focused = it.hasFocus }
        .border(width = 2.5.dp, color = stroke, shape = shape)
        .background(color = fill, shape = shape)
        .clip(shape)
}

/** 兼容旧引用的强调色常量；新代码请优先使用 `MaterialTheme.colorScheme.primary`。 */
val TvAccentGreen = Color(0xFF52B54B)

/**
 * 卡片式焦点（MD3 for TV）：获得焦点时使用主题强调色描 3dp 圆角焦点环、弹性放大并抬升绘制层级（zIndex），
 * 避免放大后的海报、剧照或演员卡片被相邻卡片遮挡。
 *
 * 与 [tvFocusHighlight] 一样须放在 `clickable` / `focusable` 之前；判断用 `hasFocus`，
 * 传给共享组件的 itemModifier 时内部子控件获得焦点同样生效。
 *
 * @param shape 描边形状，默认 MD3 中等圆角 12dp，同时裁剪其后的点击水波纹。
 */
fun Modifier.tvCardFocus(shape: Shape = RoundedCornerShape(12.dp)): Modifier = composed {
    var focused by remember { mutableStateOf(false) }
    val primaryColor = MaterialTheme.colorScheme.primary
    val scale by animateFloatAsState(
        targetValue = if (focused) 1.06f else 1f,
        animationSpec = spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMedium),
        label = "tv_card_focus_scale"
    )
    val borderColor by animateColorAsState(
        targetValue = if (focused) primaryColor else Color.Transparent,
        label = "tv_card_focus_border"
    )
    zIndex(if (focused) 1f else 0f)
        .graphicsLayer {
            scaleX = scale
            scaleY = scale
        }
        .onFocusChanged { focused = it.hasFocus }
        .border(width = 3.dp, color = borderColor, shape = shape)
        .clip(shape)
}
