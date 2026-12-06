package com.vela.shared.ui.components.common

import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/**
 * 共享呼吸脉冲动画：避免每个骨架色块独立创建 InfiniteTransition 与每帧分配 Gradient Brush，
 * 在 120Hz 滚动与首屏占位时保持零每帧堆分配。
 */
@Composable
fun rememberSkeletonPulseAlpha(): State<Float> {
    val transition = rememberInfiniteTransition(label = "skeletonPulse")
    return transition.animateFloat(
        initialValue = 0.42f,
        targetValue = 0.88f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 1050, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "skeletonPulseAlpha"
    )
}

@Composable
fun ShimmerEffect(
    modifier: Modifier = Modifier,
    cornerRadius: Float = 12f,
    shape: Shape = RoundedCornerShape(cornerRadius.dp),
    pulseAlpha: State<Float>? = null
) {
    val resolvedPulse = pulseAlpha ?: rememberSkeletonPulseAlpha()
    val surfaceColor = MaterialTheme.colorScheme.surfaceContainerHighest

    Box(
        modifier = modifier
            .graphicsLayer { alpha = resolvedPulse.value }
            .clip(shape)
            .background(surfaceColor)
    )
}

@Composable
fun ShimmerPosterCard(
    modifier: Modifier = Modifier,
    width: Dp = 112.dp,
    height: Dp = 214.dp,
    posterHeight: Dp = 166.dp,
    pulseAlpha: State<Float>? = null
) {
    val sharedPulse = pulseAlpha ?: rememberSkeletonPulseAlpha()
    Column(
        modifier = modifier
            .width(width)
            .height(height)
    ) {
        ShimmerEffect(
            modifier = Modifier
                .fillMaxWidth()
                .height(posterHeight),
            cornerRadius = 16f,
            pulseAlpha = sharedPulse
        )
        Spacer(modifier = Modifier.height(8.dp))
        ShimmerEffect(
            modifier = Modifier
                .fillMaxWidth(0.85f)
                .height(13.dp),
            cornerRadius = 6f,
            pulseAlpha = sharedPulse
        )
        Spacer(modifier = Modifier.height(6.dp))
        ShimmerEffect(
            modifier = Modifier
                .fillMaxWidth(0.5f)
                .height(11.dp),
            cornerRadius = 5f,
            pulseAlpha = sharedPulse
        )
    }
}

@Composable
fun ShimmerPosterRail(
    modifier: Modifier = Modifier,
    itemCount: Int = 5
) {
    // 整行骨架共享同一动画时钟，绘制阶段零分配。
    val sharedPulse = rememberSkeletonPulseAlpha()
    val indices = remember(itemCount) { List(itemCount) { it } }
    Column(
        modifier = modifier
            .fillMaxWidth()
            .padding(top = 8.dp, bottom = 8.dp)
    ) {
        ShimmerEffect(
            modifier = Modifier
                .padding(start = 16.dp)
                .width(160.dp)
                .height(20.dp),
            cornerRadius = 8f,
            pulseAlpha = sharedPulse
        )
        Spacer(modifier = Modifier.height(10.dp))
        LazyRow(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            contentPadding = PaddingValues(horizontal = 16.dp),
            userScrollEnabled = false
        ) {
            items(indices.size) { ShimmerPosterCard(pulseAlpha = sharedPulse) }
        }
    }
}
