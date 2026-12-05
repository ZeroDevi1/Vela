package com.vela.shared.ui.components.common

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowForward
import androidx.compose.material.icons.automirrored.rounded.KeyboardArrowRight
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.shared.ui.theme.velaMotion

/**
 * M3 Expressive 按压弹簧缩放修饰符。
 *
 * 仅在 `graphicsLayer` 绘制阶段读取动画值，不触发内容重组；可复用于海报卡片、列表行与操作按钮。
 */
fun Modifier.velaPressScale(
    interactionSource: MutableInteractionSource,
    pressedScale: Float = 0.96f
): Modifier = composed {
    val pressed by interactionSource.collectIsPressedAsState()
    val scale = animateFloatAsState(
        targetValue = if (pressed) pressedScale else 1f,
        animationSpec = MaterialTheme.velaMotion.fastSpatialSpec(),
        label = "velaPressScale"
    )
    this.graphicsLayer {
        val s = scale.value
        scaleX = s
        scaleY = s
    }
}

/**
 * M3 Expressive 按压态圆角形变：静息时偏柔和，按下时向紧凑圆角收拢，呼应 Android MD3 触感反馈。
 */
@Composable
fun rememberExpressiveCornerRadius(
    interactionSource: MutableInteractionSource,
    restingRadius: Dp = 24.dp,
    pressedRadius: Dp = 14.dp
): Dp {
    val pressed by interactionSource.collectIsPressedAsState()
    val radius by animateDpAsState(
        targetValue = if (pressed) pressedRadius else restingRadius,
        animationSpec = MaterialTheme.velaMotion.fastSpatialSpec(),
        label = "velaExpressiveCorner"
    )
    return radius
}

/**
 * M3 Expressive 色调图标徽章：在设置项、底部表单和卡片前提供层次分明的圆角方形容器。
 */
@Composable
fun VelaTonalIconBadge(
    icon: ImageVector,
    modifier: Modifier = Modifier,
    containerColor: Color = MaterialTheme.colorScheme.secondaryContainer,
    contentColor: Color = MaterialTheme.colorScheme.onSecondaryContainer,
    size: Dp = 40.dp,
    iconSize: Dp = 20.dp,
    cornerRadius: Dp = 14.dp
) {
    Surface(
        modifier = modifier.size(size),
        shape = RoundedCornerShape(cornerRadius),
        color = containerColor,
        contentColor = contentColor
    ) {
        Box(contentAlignment = Alignment.Center) {
            Icon(
                imageVector = icon,
                contentDescription = null,
                modifier = Modifier.size(iconSize)
            )
        }
    }
}

/**
 * M3 Expressive 区块标题栏：左侧强调排版，右侧支持数量胶囊（如「81 ›」）或轻量圆形箭头入口。
 */
@Composable
fun VelaSectionHeader(
    title: String,
    modifier: Modifier = Modifier,
    actionContentDescription: String? = null,
    countBadge: Int? = null,
    onActionClick: (() -> Unit)? = null
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = title,
            style = MaterialTheme.typography.titleLarge,
            fontWeight = FontWeight.Bold,
            color = MaterialTheme.colorScheme.onSurface,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f)
        )
        if (onActionClick != null) {
            Spacer(modifier = Modifier.width(12.dp))
            val interactionSource = remember { MutableInteractionSource() }
            Surface(
                onClick = onActionClick,
                interactionSource = interactionSource,
                shape = CircleShape,
                color = MaterialTheme.colorScheme.surfaceContainerHigh,
                contentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                border = BorderStroke(
                    width = 1.dp,
                    color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.35f)
                ),
                modifier = Modifier
                    .heightIn(min = 32.dp)
                    .velaPressScale(interactionSource, pressedScale = 0.92f)
            ) {
                Row(
                    modifier = Modifier.padding(
                        horizontal = if (countBadge != null) 10.dp else 8.dp,
                        vertical = 5.dp
                    ),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(2.dp)
                ) {
                    if (countBadge != null) {
                        Text(
                            text = countBadge.toString(),
                            style = MaterialTheme.typography.labelMedium,
                            fontWeight = FontWeight.SemiBold,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                    Icon(
                        imageVector = if (countBadge != null) {
                            Icons.AutoMirrored.Rounded.KeyboardArrowRight
                        } else {
                            Icons.AutoMirrored.Rounded.ArrowForward
                        },
                        contentDescription = actionContentDescription,
                        tint = if (countBadge != null) {
                            MaterialTheme.colorScheme.onSurfaceVariant
                        } else {
                            MaterialTheme.colorScheme.primary
                        },
                        modifier = Modifier.size(16.dp)
                    )
                }
            }
        }
    }
}

/**
 * M3 Expressive 胶囊页签行：选中项以弹簧驱动平滑切换至 `secondaryContainer` 药丸底色与圆角形变。
 */
@Composable
fun <T> VelaPillTabRow(
    tabs: List<T>,
    selectedTab: T,
    label: @Composable (T) -> String,
    onSelected: (T) -> Unit,
    modifier: Modifier = Modifier,
    contentPadding: PaddingValues = PaddingValues(horizontal = 16.dp, vertical = 4.dp)
) {
    val motion = MaterialTheme.velaMotion
    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(contentPadding),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        tabs.forEach { tab ->
            val selected = tab == selectedTab
            val interactionSource = remember { MutableInteractionSource() }
            val containerColor by animateColorAsState(
                targetValue = if (selected) {
                    MaterialTheme.colorScheme.secondaryContainer
                } else {
                    MaterialTheme.colorScheme.surfaceContainer
                },
                animationSpec = motion.defaultEffectsSpec(),
                label = "pillTabBg"
            )
            val contentColor by animateColorAsState(
                targetValue = if (selected) {
                    MaterialTheme.colorScheme.onSecondaryContainer
                } else {
                    MaterialTheme.colorScheme.onSurfaceVariant
                },
                animationSpec = motion.defaultEffectsSpec(),
                label = "pillTabFg"
            )
            val cornerRadius by animateDpAsState(
                targetValue = if (selected) 20.dp else 14.dp,
                animationSpec = motion.fastSpatialSpec(),
                label = "pillTabCorner"
            )
            val borderColor by animateColorAsState(
                targetValue = if (selected) {
                    MaterialTheme.colorScheme.primary.copy(alpha = 0.35f)
                } else {
                    MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.3f)
                },
                animationSpec = motion.fastEffectsSpec(),
                label = "pillTabBorder"
            )

            Surface(
                onClick = { onSelected(tab) },
                interactionSource = interactionSource,
                shape = RoundedCornerShape(cornerRadius),
                color = containerColor,
                contentColor = contentColor,
                border = BorderStroke(1.dp, borderColor),
                modifier = Modifier
                    .heightIn(min = 40.dp)
                    .velaPressScale(interactionSource, pressedScale = 0.94f)
            ) {
                Box(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 9.dp),
                    contentAlignment = Alignment.Center
                ) {
                    Text(
                        text = label(tab),
                        style = MaterialTheme.typography.labelLarge,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                        maxLines = 1
                    )
                }
            }
        }
    }
}
