package com.vela.shared.ui.components.common

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.AddCircle
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material.icons.rounded.FavoriteBorder
import androidx.compose.material.icons.rounded.LocalMovies
import androidx.compose.material.icons.rounded.PauseCircle
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.data.model.SeerrRequestState
import com.vela.shared.R
import com.vela.shared.ui.theme.velaMotion

enum class DetailDownloadActionState {
    Idle,
    Downloading,
    Queued,
    Completed,
    Paused,
    Unavailable
}

@Composable
fun DetailPlayActionButton(
    text: String,
    isPartiallyWatched: Boolean,
    resumeProgress: Float,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val interactionSource = remember { MutableInteractionSource() }
    val cornerRadius = rememberExpressiveCornerRadius(
        interactionSource = interactionSource,
        restingRadius = 24.dp,
        pressedRadius = 14.dp
    )
    val scheme = MaterialTheme.colorScheme
    val motion = MaterialTheme.velaMotion
    val animatedProgress by animateFloatAsState(
        targetValue = resumeProgress.coerceIn(0f, 1f),
        animationSpec = motion.defaultSpatialSpec(),
        label = "detailResumeProgress"
    )

    Button(
        onClick = onClick,
        interactionSource = interactionSource,
        modifier = modifier.velaPressScale(interactionSource, pressedScale = 0.96f),
        shape = RoundedCornerShape(cornerRadius),
        colors = ButtonDefaults.buttonColors(
            containerColor = if (isPartiallyWatched) scheme.surfaceContainerHighest else scheme.primary,
            contentColor = scheme.onPrimary
        ),
        contentPadding = PaddingValues(0.dp)
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            if (isPartiallyWatched) {
                Box(
                    modifier = Modifier
                        .fillMaxHeight()
                        .fillMaxWidth(animatedProgress)
                        .background(scheme.primary)
                )
            }

            DetailPlayActionButtonContent(
                text = text,
                isPartiallyWatched = isPartiallyWatched,
                iconTint = if (isPartiallyWatched) scheme.onSurface else scheme.onPrimary,
                textColor = if (isPartiallyWatched) scheme.onSurface else scheme.onPrimary,
                modifier = Modifier.fillMaxSize()
            )

            if (isPartiallyWatched) {
                DetailPlayActionButtonContent(
                    text = text,
                    isPartiallyWatched = true,
                    iconTint = scheme.onPrimary,
                    textColor = scheme.onPrimary,
                    modifier = Modifier
                        .fillMaxSize()
                        .drawWithContent {
                            clipRect(right = size.width * animatedProgress) {
                                this@drawWithContent.drawContent()
                            }
                        }
                )
            }
        }
    }
}

@Composable
private fun DetailPlayActionButtonContent(
    text: String,
    isPartiallyWatched: Boolean,
    iconTint: Color,
    textColor: Color,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier.padding(horizontal = 14.dp),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (isPartiallyWatched) {
            Icon(
                painter = painterResource(R.drawable.ic_resume_playback),
                contentDescription = stringResource(R.string.detail_continue_playback),
                modifier = Modifier.size(22.dp),
                tint = iconTint
            )
        } else {
            Icon(
                imageVector = Icons.Rounded.PlayArrow,
                contentDescription = stringResource(R.string.play),
                modifier = Modifier.size(22.dp),
                tint = iconTint
            )
        }
        Spacer(modifier = Modifier.width(6.dp))
        Text(
            text = text,
            style = MaterialTheme.typography.labelLarge,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            color = textColor
        )
    }
}

@Composable
fun DetailDownloadActionButton(
    state: DetailDownloadActionState,
    progress: Float,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    iconOnly: Boolean = false
) {
    val interactionSource = remember { MutableInteractionSource() }
    val cornerRadius = rememberExpressiveCornerRadius(
        interactionSource = interactionSource,
        restingRadius = 24.dp,
        pressedRadius = 14.dp
    )
    val scheme = MaterialTheme.colorScheme
    val motion = MaterialTheme.velaMotion
    val containerColor by animateColorAsState(
        targetValue = when (state) {
            DetailDownloadActionState.Completed -> scheme.primaryContainer
            DetailDownloadActionState.Downloading -> scheme.secondaryContainer
            else -> scheme.surfaceContainerHigh
        },
        animationSpec = motion.defaultEffectsSpec(),
        label = "downloadBtnBg"
    )
    val contentColor by animateColorAsState(
        targetValue = when (state) {
            DetailDownloadActionState.Completed -> scheme.onPrimaryContainer
            DetailDownloadActionState.Downloading -> scheme.onSecondaryContainer
            else -> scheme.onSurface
        },
        animationSpec = motion.defaultEffectsSpec(),
        label = "downloadBtnFg"
    )

    OutlinedButton(
        onClick = onClick,
        interactionSource = interactionSource,
        modifier = modifier.velaPressScale(interactionSource, pressedScale = 0.95f),
        shape = RoundedCornerShape(cornerRadius),
        border = BorderStroke(1.dp, scheme.outlineVariant.copy(alpha = 0.6f)),
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = containerColor,
            contentColor = contentColor
        ),
        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 0.dp)
    ) {
        AnimatedContent(
            targetState = state,
            transitionSpec = {
                (fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.88f)) togetherWith
                    (fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastEffectsSpec(), targetScale = 0.92f))
            },
            label = "download_button_state"
        ) { targetState ->
            when (targetState) {
                DetailDownloadActionState.Downloading -> {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.Center
                    ) {
                        CircularProgressIndicator(
                            progress = { progress.coerceIn(0f, 0.99f) },
                            modifier = Modifier.size(18.dp),
                            strokeWidth = 2.dp,
                            color = scheme.primary
                        )
                        if (!iconOnly) {
                            Spacer(modifier = Modifier.width(6.dp))
                            Text(
                                text = "${(progress * 100).toInt()}%",
                                style = MaterialTheme.typography.labelLarge,
                                fontWeight = FontWeight.Medium
                            )
                        }
                    }
                }

                DetailDownloadActionState.Queued -> {
                    DetailDownloadLabelContent(
                        icon = Icons.Rounded.Download,
                        label = stringResource(R.string.downloads_status_queued),
                        tint = contentColor,
                        textColor = contentColor,
                        iconOnly = iconOnly
                    )
                }

                DetailDownloadActionState.Completed -> {
                    DetailDownloadLabelContent(
                        icon = Icons.Rounded.CheckCircle,
                        label = stringResource(R.string.downloads_status_downloaded),
                        fontSize = 12.sp,
                        tint = scheme.primary,
                        textColor = contentColor,
                        iconOnly = iconOnly
                    )
                }

                DetailDownloadActionState.Paused -> {
                    DetailDownloadLabelContent(
                        icon = Icons.Rounded.PauseCircle,
                        label = stringResource(R.string.downloads_status_paused),
                        tint = scheme.tertiary,
                        textColor = contentColor,
                        iconOnly = iconOnly
                    )
                }

                DetailDownloadActionState.Unavailable -> {
                    DetailDownloadLabelContent(
                        icon = Icons.Rounded.Download,
                        label = stringResource(R.string.settings_unavailable),
                        tint = scheme.onSurfaceVariant,
                        textColor = scheme.onSurfaceVariant,
                        iconOnly = iconOnly
                    )
                }

                DetailDownloadActionState.Idle -> {
                    DetailDownloadLabelContent(
                        icon = Icons.Rounded.Download,
                        label = stringResource(R.string.downloads_action_download),
                        tint = contentColor,
                        textColor = contentColor,
                        iconOnly = iconOnly
                    )
                }
            }
        }
    }
}

@Composable
private fun DetailDownloadLabelContent(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    modifier: Modifier = Modifier,
    iconSize: Dp = 18.dp,
    fontSize: androidx.compose.ui.unit.TextUnit = 14.sp,
    tint: Color = Color.White,
    textColor: Color = Color.White,
    iconOnly: Boolean = false
) {
    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center
    ) {
        Icon(
            imageVector = icon,
            contentDescription = label,
            modifier = Modifier.size(iconSize),
            tint = tint
        )
        if (!iconOnly) {
            Spacer(modifier = Modifier.width(6.dp))
            Text(
                text = label,
                fontSize = fontSize,
                fontWeight = FontWeight.Medium,
                color = textColor,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }
    }
}

@Composable
fun SeerrRequestActionButton(
    requestState: SeerrRequestState,
    isBusy: Boolean,
    busyLabel: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val isRequested = requestState == SeerrRequestState.REQUESTED
    val interactionSource = remember { MutableInteractionSource() }
    val cornerRadius = rememberExpressiveCornerRadius(
        interactionSource = interactionSource,
        restingRadius = 24.dp,
        pressedRadius = 14.dp
    )
    val scheme = MaterialTheme.colorScheme
    Button(
        onClick = onClick,
        enabled = !isRequested && !isBusy,
        interactionSource = interactionSource,
        modifier = modifier.velaPressScale(interactionSource, pressedScale = 0.96f),
        shape = RoundedCornerShape(cornerRadius),
        colors = ButtonDefaults.buttonColors(
            containerColor = if (isRequested) scheme.surfaceContainerHigh else scheme.primary,
            contentColor = if (isRequested) scheme.onSurface else scheme.onPrimary,
            disabledContainerColor = scheme.surfaceContainerHigh,
            disabledContentColor = scheme.onSurfaceVariant
        ),
        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 0.dp)
    ) {
        when {
            isBusy -> {
                CircularProgressIndicator(
                    modifier = Modifier.size(18.dp),
                    strokeWidth = 2.dp,
                    color = scheme.primary
                )
                Spacer(modifier = Modifier.width(8.dp))
                Text(
                    text = busyLabel,
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }

            isRequested -> {
                Icon(
                    imageVector = Icons.Rounded.Schedule,
                    contentDescription = stringResource(R.string.detail_seerr_requested),
                    modifier = Modifier.size(20.dp),
                    tint = scheme.primary
                )
                Spacer(modifier = Modifier.width(8.dp))
                Text(
                    text = stringResource(R.string.detail_seerr_requested),
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }

            else -> {
                Icon(
                    imageVector = Icons.Rounded.AddCircle,
                    contentDescription = stringResource(R.string.detail_seerr_request),
                    modifier = Modifier.size(20.dp)
                )
                Spacer(modifier = Modifier.width(8.dp))
                Text(
                    text = stringResource(R.string.detail_seerr_request),
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
    }
}

@Composable
fun SeerrRequestButtonRow(
    requestState: SeerrRequestState,
    isBusy: Boolean,
    busyLabel: String,
    onRequestClick: () -> Unit,
    hasTrailer: Boolean,
    onTrailerClick: () -> Unit,
    buttonHeight: Dp,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier,
        horizontalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        SeerrRequestActionButton(
            requestState = requestState,
            isBusy = isBusy,
            busyLabel = busyLabel,
            onClick = onRequestClick,
            modifier = Modifier
                .weight(1f)
                .height(buttonHeight)
        )
        if (hasTrailer) {
            DetailTrailerButton(
                onClick = onTrailerClick,
                size = buttonHeight
            )
        }
    }
}

@Composable
fun FavoriteActionButton(
    isFavorite: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    size: Dp = 46.dp
) {
    val interactionSource = remember { MutableInteractionSource() }
    val motion = MaterialTheme.velaMotion
    val scheme = MaterialTheme.colorScheme
    val cornerRadius = rememberExpressiveCornerRadius(
        interactionSource = interactionSource,
        restingRadius = if (isFavorite) 16.dp else size / 2,
        pressedRadius = 12.dp
    )
    val containerColor by animateColorAsState(
        targetValue = if (isFavorite) scheme.tertiaryContainer else scheme.surfaceContainerHigh,
        animationSpec = motion.defaultEffectsSpec(),
        label = "favoriteBg"
    )
    val iconTint by animateColorAsState(
        targetValue = if (isFavorite) Color(0xFFFF5E7E) else scheme.onSurface,
        animationSpec = motion.defaultEffectsSpec(),
        label = "favoriteTint"
    )
    val iconScale by animateFloatAsState(
        targetValue = if (isFavorite) 1.12f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "favoriteIconScale"
    )

    OutlinedButton(
        onClick = onClick,
        interactionSource = interactionSource,
        modifier = modifier
            .size(size)
            .velaPressScale(interactionSource, pressedScale = 0.90f),
        shape = RoundedCornerShape(cornerRadius),
        border = BorderStroke(
            1.dp,
            if (isFavorite) Color(0xFFFF5E7E).copy(alpha = 0.35f) else scheme.outlineVariant.copy(alpha = 0.6f)
        ),
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = containerColor,
            contentColor = iconTint
        ),
        contentPadding = PaddingValues(0.dp)
    ) {
        Icon(
            imageVector = if (isFavorite) Icons.Rounded.Favorite else Icons.Rounded.FavoriteBorder,
            contentDescription = if (isFavorite) {
                stringResource(R.string.detail_unfavorite)
            } else {
                stringResource(R.string.favorite)
            },
            modifier = Modifier
                .size(20.dp)
                .graphicsLayer {
                    scaleX = iconScale
                    scaleY = iconScale
                },
            tint = iconTint
        )
    }
}

@Composable
fun DetailTrailerButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    size: Dp = 46.dp
) {
    val interactionSource = remember { MutableInteractionSource() }
    val cornerRadius = rememberExpressiveCornerRadius(
        interactionSource = interactionSource,
        restingRadius = size / 2,
        pressedRadius = 12.dp
    )
    val scheme = MaterialTheme.colorScheme
    OutlinedButton(
        onClick = onClick,
        interactionSource = interactionSource,
        modifier = modifier
            .size(size)
            .velaPressScale(interactionSource, pressedScale = 0.92f),
        shape = RoundedCornerShape(cornerRadius),
        border = BorderStroke(1.dp, scheme.outlineVariant.copy(alpha = 0.6f)),
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = scheme.surfaceContainerHigh,
            contentColor = scheme.onSurface
        ),
        contentPadding = PaddingValues(0.dp)
    ) {
        Icon(
            imageVector = Icons.Rounded.LocalMovies,
            contentDescription = stringResource(R.string.detail_play_trailer),
            modifier = Modifier.size(22.dp),
            tint = scheme.onSurface
        )
    }
}
