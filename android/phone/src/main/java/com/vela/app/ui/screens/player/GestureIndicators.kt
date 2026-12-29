package com.vela.app.ui.screens.player

import android.content.res.Configuration
import android.graphics.Bitmap
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.VolumeDown
import androidx.compose.material.icons.automirrored.filled.VolumeOff
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.BrightnessHigh
import androidx.compose.material.icons.filled.BrightnessLow
import androidx.compose.material.icons.filled.BrightnessMedium
import androidx.compose.material.icons.rounded.FastForward
import androidx.compose.material.icons.rounded.FastRewind
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.player.core.ChapterMarker
import com.vela.player.core.PlayerConstants.GESTURE_INDICATOR_PADDING_DP
import com.vela.shared.ui.theme.velaMotion
import kotlin.math.max

enum class SeekSide {
    LEFT, CENTER, RIGHT
}

@Composable
fun GestureIndicators(
    modifier: Modifier = Modifier,
    volumeLevel: Float? = null,
    brightnessLevel: Float? = null,
    seekPosition: String? = null,
    seekSide: SeekSide = SeekSide.CENTER,
    swipeSeekPositionMs: Long? = null,
    swipeSeekAnchorMs: Long? = null,
    swipeSeekDurationMs: Long = 0L,
    bufferedPositionMs: Long = 0L,
    bufferedRanges: List<LongRange> = emptyList(),
    scrubPreviewFrame: Bitmap? = null,
    scrubPreviewSupported: Boolean = false,
    scrubPreviewLoading: Boolean = false,
    chapterMarkers: List<ChapterMarker> = emptyList(),
    holdSpeedLabel: String? = null,
    controlsVisible: Boolean = false,
    videoAspectRatio: Float = 16f / 9f,
    aspectZoomed: Boolean = false
) {
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    val motion = MaterialTheme.velaMotion
    val accent = overlayAccentColor()

    BoxWithConstraints(modifier = modifier.fillMaxSize()) {
        AnimatedVisibility(
            visible = volumeLevel != null,
            enter = fadeIn(motion.fastEffectsSpec()) + slideInHorizontally(motion.defaultSpatialSpec()) { it / 2 },
            exit = fadeOut(motion.fastEffectsSpec()) + slideOutHorizontally { it / 2 },
            modifier = Modifier.align(Alignment.CenterEnd)
        ) {
            volumeLevel?.let { level ->
                VolumeIndicator(
                    level = level,
                    accent = accent,
                    modifier = Modifier.padding(end = GESTURE_INDICATOR_PADDING_DP.dp)
                )
            }
        }

        AnimatedVisibility(
            visible = brightnessLevel != null,
            enter = fadeIn(motion.fastEffectsSpec()) + slideInHorizontally(motion.defaultSpatialSpec()) { -it / 2 },
            exit = fadeOut(motion.fastEffectsSpec()) + slideOutHorizontally { -it / 2 },
            modifier = Modifier.align(Alignment.CenterStart)
        ) {
            brightnessLevel?.let { level ->
                BrightnessIndicator(
                    level = level,
                    accent = accent,
                    modifier = Modifier.padding(start = GESTURE_INDICATOR_PADDING_DP.dp)
                )
            }
        }

        // ±秒提示居中落在画面左/右三分位；控制层可见时轻抬避让屏幕正中主传输圆钮。
        val seekOffsetX = when (seekSide) {
            SeekSide.LEFT -> -transportSeekCenterOffset(landscape)
            SeekSide.CENTER -> 0.dp
            SeekSide.RIGHT -> transportSeekCenterOffset(landscape)
        }
        val seekOffsetY = if (controlsVisible) (-64).dp else 0.dp
        AnimatedVisibility(
            visible = seekPosition != null && swipeSeekPositionMs == null,
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.85f),
            exit = fadeOut(motion.fastEffectsSpec()),
            modifier = Modifier
                .align(Alignment.Center)
                .offset(x = seekOffsetX, y = seekOffsetY)
        ) {
            seekPosition?.let { position ->
                SeekIndicator(
                    position = position,
                    forward = seekSide != SeekSide.LEFT
                )
            }
        }

        val swipeChapterLabel = swipeSeekPositionMs?.let { pos ->
            chapterMarkers
                .lastOrNull { it.positionMs <= pos }
                ?.label
                ?.takeIf { it.isNotBlank() }
        }
        val swipeShowsThumbnail = scrubPreviewFrame != null || scrubPreviewSupported
        val safeAspect = videoAspectRatio.takeIf { it.isFinite() && it > 0.1f }?.coerceIn(0.4f, 4f) ?: (16f / 9f)
        val fittedVideoHeight = (maxWidth / safeAspect).coerceAtMost(maxHeight)
        val portraitVideoTop = (maxHeight - fittedVideoHeight) / 2f
        val estimatedSwipeHudHeight = when {
            swipeShowsThumbnail && swipeChapterLabel != null -> 222.dp
            swipeShowsThumbnail -> 202.dp
            swipeChapterLabel != null -> 112.dp
            else -> 92.dp
        }
        val placeSwipeAboveVideo = !landscape && !aspectZoomed && portraitVideoTop >= 140.dp
        val swipeHudModifier = if (placeSwipeAboveVideo) {
            Modifier
                .align(Alignment.TopCenter)
                .padding(top = (portraitVideoTop - estimatedSwipeHudHeight - 16.dp).coerceAtLeast(44.dp))
        } else {
            Modifier
                .align(Alignment.Center)
                .padding(bottom = if (landscape) 24.dp else 56.dp)
        }

        AnimatedVisibility(
            visible = swipeSeekPositionMs != null && swipeSeekDurationMs > 0L,
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.92f),
            exit = fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastEffectsSpec(), targetScale = 0.95f),
            modifier = swipeHudModifier
        ) {
            val position = swipeSeekPositionMs ?: 0L
            val anchor = swipeSeekAnchorMs ?: position
            SwipeSeekHud(
                positionMs = position,
                anchorMs = anchor,
                durationMs = swipeSeekDurationMs,
                bufferedMs = bufferedPositionMs,
                bufferedRanges = bufferedRanges,
                previewFrame = scrubPreviewFrame,
                expectThumbnail = scrubPreviewSupported,
                previewLoading = scrubPreviewLoading,
                chapterLabel = swipeChapterLabel,
                accent = accent,
                landscape = landscape
            )
        }

        AnimatedVisibility(
            visible = holdSpeedLabel != null,
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.9f),
            exit = fadeOut(motion.fastEffectsSpec()),
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = maxHeight * 0.16f)
        ) {
            holdSpeedLabel?.let { label ->
                GesturePill {
                    Icon(
                        imageVector = Icons.Rounded.FastForward,
                        contentDescription = null,
                        tint = accent,
                        modifier = Modifier.size(20.dp)
                    )
                    Text(
                        text = label,
                        style = MaterialTheme.typography.titleSmall.merge(TabularNumbers),
                        fontWeight = FontWeight.SemiBold,
                        color = Color.White
                    )
                }
            }
        }
    }
}

/**
 * 统一的进度跳转缩略图预览卡片：进度条拖动与屏幕中央横向滑动共用。
 *
 * 采用 MD3 Expressive 深色容器 + 微弱描边 + 强调色偏移胶囊；
 * 在 [expectThumbnail] 为 true 但首帧尚未解码完成时预留 16:9 占位流光，防止卡片高度跳变。
 */
@Composable
internal fun ScrubPreviewCard(
    frame: Bitmap?,
    expectThumbnail: Boolean,
    time: String,
    delta: String,
    accent: Color,
    modifier: Modifier = Modifier,
    isLoading: Boolean = false,
    totalTime: String? = null,
    chapterLabel: String? = null,
    cardWidth: Dp = 184.dp
) {
    val showThumbnailSlot = frame != null || expectThumbnail
    Surface(
        color = PreviewSurfaceFill,
        contentColor = Color.White,
        shape = RoundedCornerShape(20.dp),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.14f)),
        shadowElevation = 10.dp,
        modifier = modifier.width(cardWidth)
    ) {
        Column(modifier = Modifier.fillMaxWidth()) {
            if (showThumbnailSlot) {
                Box(
                    modifier = Modifier
                        .padding(start = 5.dp, end = 5.dp, top = 5.dp)
                        .fillMaxWidth()
                        .aspectRatio(16f / 9f)
                        .clip(RoundedCornerShape(15.dp))
                        .background(Color(0xFF15171D))
                ) {
                    if (frame != null && !frame.isRecycled) {
                        Image(
                            bitmap = frame.asImageBitmap(),
                            contentDescription = null,
                            contentScale = ContentScale.Crop,
                            modifier = Modifier.fillMaxSize()
                        )
                    } else {
                        PreviewFramePlaceholder(modifier = Modifier.fillMaxSize())
                    }
                    // 底部轻度暗角，让画面自然过渡到时间栏。
                    Box(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth()
                            .height(22.dp)
                            .background(
                                Brush.verticalGradient(
                                    colors = listOf(Color.Transparent, Color.Black.copy(alpha = 0.45f))
                                )
                            )
                    )
                    if (isLoading) {
                        Box(
                            modifier = Modifier
                                .align(Alignment.TopEnd)
                                .padding(6.dp)
                                .size(18.dp)
                                .clip(CircleShape)
                                .background(Color.Black.copy(alpha = 0.56f)),
                            contentAlignment = Alignment.Center
                        ) {
                            androidx.compose.material3.CircularProgressIndicator(
                                color = Color.White,
                                strokeWidth = 1.6.dp,
                                modifier = Modifier.size(11.dp)
                            )
                        }
                    }
                }
            }

            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 42.dp)
                    .padding(horizontal = 12.dp, vertical = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Text(
                        text = time,
                        style = MaterialTheme.typography.titleSmall.merge(TabularNumbers),
                        fontWeight = FontWeight.SemiBold,
                        color = Color.White
                    )
                    if (!totalTime.isNullOrBlank()) {
                        Text(
                            text = "/ $totalTime",
                            style = MaterialTheme.typography.labelMedium.merge(TabularNumbers),
                            color = Color.White.copy(alpha = 0.62f)
                        )
                    }
                    Surface(
                        color = accent.copy(alpha = 0.22f),
                        shape = CircleShape
                    ) {
                        Text(
                            text = delta,
                            style = MaterialTheme.typography.labelSmall.merge(TabularNumbers),
                            fontWeight = FontWeight.SemiBold,
                            color = accent,
                            modifier = Modifier.padding(horizontal = 7.dp, vertical = 2.dp)
                        )
                    }
                }
                chapterLabel?.let {
                    Text(
                        text = it,
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White.copy(alpha = 0.72f),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
        }
    }
}

@Composable
private fun PreviewFramePlaceholder(modifier: Modifier = Modifier) {
    val transition = rememberInfiniteTransition(label = "previewPlaceholder")
    val shift by transition.animateFloat(
        initialValue = -1f,
        targetValue = 2f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 1200, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "previewPlaceholderShift"
    )
    Canvas(modifier = modifier) {
        val w = size.width
        val brush = Brush.linearGradient(
            colors = listOf(
                Color(0xFF171A21),
                Color(0xFF282D38),
                Color(0xFF171A21)
            ),
            start = Offset(w * (shift - 0.5f), 0f),
            end = Offset(w * (shift + 0.5f), size.height)
        )
        drawRect(brush)
    }
}

/** 手势提示统一的半透明 MD3 胶囊；不使用模糊，避免每帧离屏渲染。 */
@Composable
private fun GesturePill(
    modifier: Modifier = Modifier,
    content: @Composable RowScope.() -> Unit
) {
    Surface(
        color = GestureFill,
        contentColor = Color.White,
        shape = CircleShape,
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.12f)),
        shadowElevation = 6.dp,
        modifier = modifier
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            content = content
        )
    }
}

private val GestureFill = Color(0xFF111318).copy(alpha = 0.80f)
private val PreviewSurfaceFill = Color(0xFF111318).copy(alpha = 0.90f)
private val GestureTrackHeight = 168.dp
private val TabularNumbers = TextStyle(fontFeatureSettings = "tnum")

@Composable
private fun SwipeSeekHud(
    positionMs: Long,
    anchorMs: Long,
    durationMs: Long,
    bufferedMs: Long,
    bufferedRanges: List<LongRange>,
    previewFrame: Bitmap?,
    expectThumbnail: Boolean,
    previewLoading: Boolean,
    chapterLabel: String?,
    accent: Color,
    landscape: Boolean,
    modifier: Modifier = Modifier
) {
    val progress = if (durationMs > 0L) {
        (positionMs.toFloat() / durationMs.toFloat()).coerceIn(0f, 1f)
    } else {
        0f
    }
    val bufferedProgress = if (durationMs > 0L) {
        (bufferedMs.toFloat() / durationMs.toFloat()).coerceIn(0f, 1f)
    } else {
        0f
    }
    val cardWidth = if (landscape) 220.dp else 196.dp
    val deltaMs = positionMs - anchorMs

    Column(
        modifier = modifier.widthIn(min = cardWidth, max = 264.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        ScrubPreviewCard(
            frame = previewFrame,
            expectThumbnail = expectThumbnail,
            isLoading = previewLoading,
            time = formatPlaybackTime(positionMs),
            totalTime = formatPlaybackTime(durationMs),
            delta = formatSignedOffset(deltaMs),
            chapterLabel = chapterLabel,
            accent = accent,
            cardWidth = cardWidth
        )

        // M3 Expressive 滑动进度轨道：同步显示多段长片段缓冲余量、目标进度与竖向胶囊手柄。
        Surface(
            color = GestureFill,
            shape = CircleShape,
            border = BorderStroke(1.dp, Color.White.copy(alpha = 0.12f)),
            modifier = Modifier
                .width(cardWidth)
                .height(22.dp)
        ) {
            Canvas(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(horizontal = 12.dp)
            ) {
                val trackHeight = 5.dp.toPx()
                val handleWidth = 4.dp.toPx()
                val handleHeight = 13.dp.toPx()
                val handleGap = 3.dp.toPx()
                val centerY = size.height / 2f
                val start = handleWidth / 2f
                val end = size.width - handleWidth / 2f
                val span = (end - start).coerceAtLeast(0f)
                val handleX = start + span * progress
                val activeEnd = handleX - handleWidth / 2f - handleGap
                val inactiveStart = handleX + handleWidth / 2f + handleGap
                val bufferedX = start + span * bufferedProgress
                val r = trackHeight / 2f

                if (activeEnd > start) {
                    drawRoundRect(
                        color = accent,
                        topLeft = Offset(start, centerY - r),
                        size = Size(activeEnd - start, trackHeight),
                        cornerRadius = CornerRadius(r, r)
                    )
                }
                if (end > inactiveStart) {
                    drawRoundRect(
                        color = Color(0xFF5A5A60).copy(alpha = 0.50f),
                        topLeft = Offset(inactiveStart, centerY - r),
                        size = Size(end - inactiveStart, trackHeight),
                        cornerRadius = CornerRadius(r, r)
                    )
                }
                val bufferedColor = Color(0xFFC8C8CE).copy(alpha = 0.84f)
                if (durationMs > 0L) {
                    bufferedRanges.forEach { range ->
                        val rs = max(inactiveStart, start + span * (range.first.toFloat() / durationMs.toFloat()).coerceIn(0f, 1f))
                        val re = kotlin.math.min(end, start + span * (range.last.toFloat() / durationMs.toFloat()).coerceIn(0f, 1f))
                        if (re > rs) {
                            drawRoundRect(
                                color = bufferedColor,
                                topLeft = Offset(rs, centerY - r),
                                size = Size(re - rs, trackHeight),
                                cornerRadius = CornerRadius(r, r)
                            )
                        }
                    }
                }
                if (bufferedX > inactiveStart) {
                    drawRoundRect(
                        color = bufferedColor,
                        topLeft = Offset(inactiveStart, centerY - r),
                        size = Size(kotlin.math.min(end, bufferedX) - inactiveStart, trackHeight),
                        cornerRadius = CornerRadius(r, r)
                    )
                }
                drawRoundRect(
                    color = Color.White,
                    topLeft = Offset(handleX - handleWidth / 2f, centerY - handleHeight / 2f),
                    size = Size(handleWidth, handleHeight),
                    cornerRadius = CornerRadius(handleWidth / 2f, handleWidth / 2f)
                )
            }
        }
    }
}

internal fun formatPlaybackTime(timeMs: Long): String {
    val totalSeconds = timeMs.coerceAtLeast(0L) / 1000
    val hours = totalSeconds / 3600
    val minutes = (totalSeconds % 3600) / 60
    val seconds = totalSeconds % 60
    return if (hours > 0) {
        String.format(java.util.Locale.US, "%d:%02d:%02d", hours, minutes, seconds)
    } else {
        String.format(java.util.Locale.US, "%02d:%02d", minutes, seconds)
    }
}

@Composable
private fun VolumeIndicator(
    level: Float,
    accent: Color,
    modifier: Modifier = Modifier
) {
    val volumeIcon = when {
        level <= 0f -> Icons.AutoMirrored.Filled.VolumeOff
        level <= 0.5f -> Icons.AutoMirrored.Filled.VolumeDown
        else -> Icons.AutoMirrored.Filled.VolumeUp
    }

    GestureIndicatorCard(
        icon = volumeIcon,
        value = "${(level * 100).toInt()}%",
        progress = level,
        accent = accent,
        modifier = modifier
    )
}

@Composable
private fun BrightnessIndicator(
    level: Float,
    accent: Color,
    modifier: Modifier = Modifier
) {
    val brightnessIcon = when {
        level <= 0.3f -> Icons.Filled.BrightnessLow
        level <= 0.7f -> Icons.Filled.BrightnessMedium
        else -> Icons.Filled.BrightnessHigh
    }

    GestureIndicatorCard(
        icon = brightnessIcon,
        value = "${(level * 100).toInt()}%",
        progress = level,
        accent = accent,
        modifier = modifier
    )
}

@Composable
private fun SeekIndicator(
    position: String,
    forward: Boolean,
    modifier: Modifier = Modifier
) {
    GesturePill(modifier = modifier) {
        Icon(
            imageVector = if (forward) Icons.Rounded.FastForward else Icons.Rounded.FastRewind,
            contentDescription = null,
            tint = Color.White,
            modifier = Modifier.size(20.dp)
        )
        Text(
            text = position,
            style = MaterialTheme.typography.titleSmall.merge(TabularNumbers),
            fontWeight = FontWeight.SemiBold,
            color = Color.White
        )
    }
}

/**
 * 音量/亮度提示：MD3 Expressive 竖向胶囊自下而上填充，图标固定在底部并随覆盖态切换对比色。
 */
@Composable
private fun GestureIndicatorCard(
    icon: ImageVector,
    value: String,
    progress: Float,
    accent: Color,
    modifier: Modifier = Modifier
) {
    val level = progress.coerceIn(0f, 1f)
    val motion = MaterialTheme.velaMotion
    val animatedLevel by animateFloatAsState(
        targetValue = level,
        animationSpec = motion.fastSpatialSpec(),
        label = "gestureLevel"
    )
    Column(
        modifier = modifier.padding(16.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Surface(
            color = GestureFill,
            shape = CircleShape,
            border = BorderStroke(1.dp, Color.White.copy(alpha = 0.12f))
        ) {
            Text(
                text = value,
                style = MaterialTheme.typography.labelMedium.merge(TabularNumbers),
                fontWeight = FontWeight.SemiBold,
                color = Color.White,
                modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp)
            )
        }
        Surface(
            shape = RoundedCornerShape(26.dp),
            color = GestureFill,
            border = BorderStroke(1.dp, Color.White.copy(alpha = 0.14f)),
            shadowElevation = 6.dp,
            modifier = Modifier
                .width(52.dp)
                .height(GestureTrackHeight)
        ) {
            Box(
                modifier = Modifier.fillMaxSize(),
                contentAlignment = Alignment.BottomCenter
            ) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .fillMaxHeight(animatedLevel)
                        .background(accent)
                )
                Icon(
                    imageVector = icon,
                    contentDescription = null,
                    tint = if (animatedLevel * GestureTrackHeight.value > 26f) {
                        MaterialTheme.colorScheme.onPrimary
                    } else {
                        Color.White
                    },
                    modifier = Modifier
                        .padding(bottom = 14.dp)
                        .size(24.dp)
                )
            }
        }
    }
}
