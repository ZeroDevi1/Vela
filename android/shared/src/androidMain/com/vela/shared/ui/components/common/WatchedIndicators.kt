package com.vela.shared.ui.components.common

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.shared.R
import com.vela.shared.ui.theme.LocalPosterDisplayPrefs
import com.vela.shared.ui.theme.velaMotion

@Composable
fun WatchedIndicatorBadge(
    modifier: Modifier = Modifier
) {
    if (!LocalPosterDisplayPrefs.current.showPlayedMark) return
    Surface(
        modifier = modifier.size(20.dp),
        shape = RoundedCornerShape(10.dp),
        color = MaterialTheme.colorScheme.primary,
        contentColor = MaterialTheme.colorScheme.onPrimary
    ) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier.fillMaxSize()
        ) {
            Icon(
                imageVector = Icons.Rounded.Check,
                contentDescription = stringResource(R.string.watched),
                modifier = Modifier.size(12.dp)
            )
        }
    }
}

@Composable
fun WatchedActionButton(
    isWatched: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    size: Dp = 28.dp
) {
    val interactionSource = remember { MutableInteractionSource() }
    val motion = MaterialTheme.velaMotion
    val scheme = MaterialTheme.colorScheme
    val visualSize by animateDpAsState(
        targetValue = if (isWatched) size * 0.88f else size,
        animationSpec = motion.fastSpatialSpec(),
        label = "watchedSize"
    )
    val cornerRadius by animateDpAsState(
        targetValue = if (isWatched) size * 0.32f else size / 2f,
        animationSpec = motion.fastSpatialSpec(),
        label = "watchedCorner"
    )
    val containerColor by animateColorAsState(
        targetValue = if (isWatched) scheme.primary else Color.Black.copy(alpha = 0.34f),
        animationSpec = motion.fastEffectsSpec(),
        label = "watchedBg"
    )
    val iconTint by animateColorAsState(
        targetValue = if (isWatched) scheme.onPrimary else Color.White,
        animationSpec = motion.fastEffectsSpec(),
        label = "watchedTint"
    )
    val iconSize = if (isWatched) size * 0.50f else size * 0.54f

    Box(
        modifier = modifier
            .size(size)
            .velaPressScale(interactionSource, pressedScale = 0.86f)
            .clickable(
                interactionSource = interactionSource,
                indication = null,
                onClick = onClick
            ),
        contentAlignment = Alignment.Center
    ) {
        Surface(
            modifier = Modifier.size(visualSize),
            shape = RoundedCornerShape(cornerRadius),
            color = containerColor,
            border = BorderStroke(
                1.dp,
                if (isWatched) Color.Transparent else Color.White.copy(alpha = 0.24f)
            )
        ) {
            Box(
                contentAlignment = Alignment.Center,
                modifier = Modifier.fillMaxSize()
            ) {
                Icon(
                    imageVector = Icons.Rounded.Check,
                    contentDescription = stringResource(
                        if (isWatched) R.string.watched else R.string.unwatched
                    ),
                    tint = iconTint,
                    modifier = Modifier.size(iconSize)
                )
            }
        }
    }
}
