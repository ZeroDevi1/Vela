package com.vela.app.ui.screens.player

import android.text.format.DateFormat
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.focusable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.wrapContentSize
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Forward10
import androidx.compose.material.icons.filled.Forward30
import androidx.compose.material.icons.filled.Forward5
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.Replay
import androidx.compose.material.icons.filled.Replay10
import androidx.compose.material.icons.filled.Replay30
import androidx.compose.material.icons.filled.Replay5
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.SkipPrevious
import androidx.compose.material.icons.outlined.AspectRatio
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material.icons.outlined.Subtitles
import androidx.compose.material.icons.rounded.GraphicEq
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shadow
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.res.vectorResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import coil3.compose.AsyncImage
import coil3.request.ImageRequest
import com.vela.app.ui.screens.dashboard.media.TvClock
import com.vela.detail.SpatializationResult
import com.vela.player.core.ChapterMarker
import com.vela.shared.R
import java.util.Date
import java.util.Locale
import kotlin.math.max
import kotlin.math.min

private const val TV_SEEK_BAR_HEIGHT_DP = 24
private const val TV_SEEK_STEP_FRACTION = 0.01f

private val TvCapsuleFill = Color(0xFF0A0D16).copy(alpha = 0.68f)
private val TvCapsuleStroke = Color.White.copy(alpha = 0.14f)
private val TvTabularNumbers = TextStyle(fontFeatureSettings = "tnum")
private val TvTextShadow = Shadow(
    color = Color.Black.copy(alpha = 0.55f),
    offset = Offset(0f, 1.5f),
    blurRadius = 4f
)

/**
 * Android TV 播放控制层（Vela 极简影院三层布局 × 10-foot 遥控器焦点美学）：
 * - 顶栏：左上剧集 Logo + 右上系统时钟，中央画面零遮挡；
 * - 底栏三层：
 *   1. Vela 标题块（剧名 / 单集 + HDR / Spatial 微胶囊）| 预计结束时间
 *   2. 左右分置时间 — Vela 品牌蓝渐变章节分段进度条（支持方向键逐帧寻址）
 *   3. 左侧传输组（上一集 / 快退 / 播放暂停 / 快进 / 下一集）| 右侧 Vela 暗场分组胶囊（HQ · 音轨 · 字幕 · 画面比例 · 媒体信息）
 */
@Composable
fun ControlsOverlay(
    title: String,
    mediaLogoUrl: String? = null,
    seasonEpisodeLabel: String? = null,
    chapterMarkers: List<ChapterMarker> = emptyList(),
    isPlaying: Boolean,
    currentPosition: Long,
    bufferedPosition: Long = 0L,
    duration: Long,
    onBackClick: () -> Unit,
    onPlayPause: () -> Unit,
    onSeek: (Float) -> Unit,
    modifier: Modifier = Modifier,
    spatializationResult: SpatializationResult? = null,
    isSpatialAudioEnabled: Boolean = false,
    isHdrEnabled: Boolean = false,
    onShowMediaInfo: () -> Unit = {},
    currentStreamingQuality: String = "",
    showPlaybackSettingsButton: Boolean = true,
    onShowPlaybackSettings: () -> Unit = {},
    onShowAudioTrackSelection: () -> Unit = {},
    onShowSubtitleTrackSelection: () -> Unit = {},
    onCycleAspectRatio: () -> Unit = {},
    onSeekBackward: () -> Unit = {},
    onSeekForward: () -> Unit = {},
    seekBackwardSeconds: Int = 30,
    seekForwardSeconds: Int = 30,
    canPlayPreviousEpisode: Boolean = false,
    canPlayNextEpisode: Boolean = false,
    onPlayPreviousEpisode: () -> Unit = {},
    onPlayNextEpisode: () -> Unit = {},
    onScrubStateChange: (Boolean) -> Unit = {}
) {
    val context = LocalContext.current
    val playPauseFocus = remember { FocusRequester() }

    val topScrim = remember {
        Brush.verticalGradient(
            colorStops = arrayOf(
                0f to Color.Black.copy(alpha = 0.56f),
                0.55f to Color.Black.copy(alpha = 0.18f),
                1f to Color.Transparent
            )
        )
    }
    val bottomScrim = remember {
        Brush.verticalGradient(
            colorStops = arrayOf(
                0f to Color.Transparent,
                0.35f to Color.Black.copy(alpha = 0.34f),
                1f to Color.Black.copy(alpha = 0.86f)
            )
        )
    }
    val logoRequest = remember(context, mediaLogoUrl) {
        mediaLogoUrl?.takeIf { it.isNotBlank() }?.let { url ->
            ImageRequest.Builder(context)
                .data(url)
                .size(coil3.size.Size(480, 140))
                .build()
        }
    }
    val endsAtText = remember(currentPosition / 60_000, duration) {
        if (duration <= 0 || currentPosition >= duration) null
        else DateFormat.getTimeFormat(context).format(Date(System.currentTimeMillis() + duration - currentPosition))
    }

    LaunchedEffect(Unit) {
        playPauseFocus.requestFocus()
    }

    Box(modifier = modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .fillMaxWidth()
                .height(128.dp)
                .background(topScrim)
        )
        Box(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .height(260.dp)
                .background(bottomScrim)
        )

        // 顶栏：左上作品 Logo + 右上极简时钟
        Row(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .fillMaxWidth()
                .padding(horizontal = 48.dp, vertical = 24.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            if (logoRequest != null) {
                AsyncImage(
                    model = logoRequest,
                    contentDescription = "$title logo",
                    contentScale = ContentScale.Fit,
                    alignment = Alignment.CenterStart,
                    modifier = Modifier
                        .height(42.dp)
                        .widthIn(min = 40.dp, max = 240.dp)
                )
            }
            Spacer(modifier = Modifier.weight(1f))
            TvClock()
        }

        // 底栏三层：Vela 标题块 → 左右分置时间 + 品牌蓝渐变章节分段进度条 → 左传输 / 右媒体胶囊
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 48.dp)
                .padding(bottom = 28.dp)
                .align(Alignment.BottomCenter),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            // 第一行：Vela 标题块 + HDR / Spatial 微胶囊 | 预计结束时间
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.Bottom,
                horizontalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(3.dp)
                ) {
                    if (!seasonEpisodeLabel.isNullOrBlank() && title.isNotBlank()) {
                        Text(
                            text = title,
                            color = Color.White.copy(alpha = 0.72f),
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Medium,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            style = TextStyle(shadow = TvTextShadow)
                        )
                    }
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Text(
                            text = seasonEpisodeLabel?.takeIf { it.isNotBlank() } ?: title,
                            color = Color.White,
                            fontSize = 22.sp,
                            fontWeight = FontWeight.SemiBold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            style = TextStyle(shadow = TvTextShadow),
                            modifier = Modifier.weight(1f, fill = false)
                        )
                        PlaybackBadges(
                            isHdrEnabled = isHdrEnabled,
                            isSpatialAudioEnabled = isSpatialAudioEnabled
                        )
                    }
                }
                endsAtText?.let { endsAt ->
                    Text(
                        text = stringResource(R.string.tv_detail_ends_at, endsAt),
                        color = Color.White.copy(alpha = 0.78f),
                        fontSize = 14.sp,
                        style = TvTabularNumbers.copy(shadow = TvTextShadow)
                    )
                }
            }

            // 第二行：左侧当前时间 — 全宽 Vela 品牌蓝章节分段进度条 — 右侧总时长
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                Text(
                    text = formatTime(currentPosition),
                    color = Color.White.copy(alpha = 0.92f),
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Medium,
                    style = TvTabularNumbers.copy(shadow = TvTextShadow)
                )
                TvSeekBar(
                    progress = if (duration > 0 && currentPosition >= 0) {
                        (currentPosition.toFloat() / duration.toFloat()).coerceIn(0f, 1f)
                    } else 0f,
                    bufferedProgress = if (duration > 0 && bufferedPosition > 0) {
                        (bufferedPosition.toFloat() / duration.toFloat()).coerceIn(0f, 1f)
                    } else 0f,
                    duration = duration,
                    chapterMarkers = chapterMarkers,
                    onSeek = onSeek,
                    onScrubStateChange = onScrubStateChange,
                    modifier = Modifier.weight(1f)
                )
                Text(
                    text = formatTime(if (duration > 0) duration else 0L),
                    color = Color.White.copy(alpha = 0.76f),
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Medium,
                    style = TvTabularNumbers.copy(shadow = TvTextShadow)
                )
            }

            // 第三行：左侧传输控制 | 右侧 Vela 暗场分组胶囊
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    if (canPlayPreviousEpisode) {
                        OsdButton(
                            onClick = onPlayPreviousEpisode,
                            icon = Icons.Filled.SkipPrevious,
                            contentDescription = stringResource(R.string.player_previous_episode),
                            bare = true
                        )
                    }
                    OsdButton(
                        onClick = onSeekBackward,
                        icon = replayIcon(seekBackwardSeconds),
                        contentDescription = "Rewind $seekBackwardSeconds seconds",
                        bare = true
                    )
                    OsdButton(
                        onClick = onPlayPause,
                        icon = if (isPlaying) Icons.Filled.Pause else Icons.Rounded.PlayArrow,
                        contentDescription = if (isPlaying) "Pause" else "Play",
                        size = 54.dp,
                        iconSize = 32.dp,
                        focusRequester = playPauseFocus,
                        bare = false
                    )
                    OsdButton(
                        onClick = onSeekForward,
                        icon = replayforwardIcon(seekForwardSeconds),
                        contentDescription = "Forward $seekForwardSeconds seconds",
                        bare = true,
                        iconModifier = Modifier.graphicsLayer {
                            if (seekForwardSeconds != 5 &&
                                seekForwardSeconds != 10 &&
                                seekForwardSeconds != 30
                            ) {
                                scaleX = -1f
                            }
                        }
                    )
                    if (canPlayNextEpisode) {
                        OsdButton(
                            onClick = onPlayNextEpisode,
                            icon = Icons.Filled.SkipNext,
                            contentDescription = stringResource(R.string.player_next_episode),
                            bare = true
                        )
                    }
                }

                Spacer(modifier = Modifier.weight(1f))

                Surface(
                    shape = CircleShape,
                    color = TvCapsuleFill,
                    border = BorderStroke(1.dp, TvCapsuleStroke)
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp),
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        if (showPlaybackSettingsButton) {
                            OsdTextBadgeButton(
                                label = "HQ",
                                contentDescription = "Playback Settings",
                                onClick = onShowPlaybackSettings
                            )
                        }
                        OsdButton(
                            onClick = onShowAudioTrackSelection,
                            icon = Icons.Rounded.GraphicEq,
                            contentDescription = "Audio Tracks",
                            size = 42.dp,
                            iconSize = 23.dp,
                            bare = true
                        )
                        OsdButton(
                            onClick = onShowSubtitleTrackSelection,
                            icon = Icons.Outlined.Subtitles,
                            contentDescription = "Subtitles",
                            size = 42.dp,
                            iconSize = 23.dp,
                            bare = true
                        )
                        OsdButton(
                            onClick = onCycleAspectRatio,
                            icon = Icons.Outlined.AspectRatio,
                            contentDescription = "Aspect Ratio",
                            size = 42.dp,
                            iconSize = 23.dp,
                            bare = true
                        )
                        OsdButton(
                            onClick = onShowMediaInfo,
                            icon = Icons.Outlined.Info,
                            contentDescription = "Media Info",
                            size = 42.dp,
                            iconSize = 23.dp,
                            bare = true
                        )
                    }
                }
            }
        }
    }
}

/** HDR / 空间音频状态微胶囊，沿用 Vela 全端一致的胶囊语义。 */
@Composable
private fun PlaybackBadges(isHdrEnabled: Boolean, isSpatialAudioEnabled: Boolean) {
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        if (isHdrEnabled) {
            Surface(
                color = Color(0xFFFFB300).copy(alpha = 0.20f),
                shape = CircleShape,
                border = BorderStroke(0.75.dp, Color(0xFFFFB300).copy(alpha = 0.45f))
            ) {
                Text(
                    text = "HDR",
                    color = Color(0xFFFFDB8F),
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Bold,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp)
                )
            }
        }
        if (isSpatialAudioEnabled) {
            val colorScheme = MaterialTheme.colorScheme
            Surface(
                color = colorScheme.primary.copy(alpha = 0.22f),
                shape = CircleShape,
                border = BorderStroke(0.75.dp, colorScheme.primary.copy(alpha = 0.45f))
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp)
                ) {
                    Icon(
                        imageVector = ImageVector.vectorResource(R.drawable.ic_spatial_audio),
                        contentDescription = null,
                        tint = colorScheme.primary,
                        modifier = Modifier.size(13.dp)
                    )
                    Spacer(modifier = Modifier.width(4.dp))
                    Text(
                        text = "Spatial",
                        color = Color.White.copy(alpha = 0.92f),
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }
        }
    }
}

/**
 * TV 遥控器焦点圆形按钮：未聚焦时保持通透轻盈（裸图标或轻暗底），获得 D-pad 焦点时弹出主题主色与高对比光环并弹性放大。
 */
@Composable
private fun OsdButton(
    onClick: () -> Unit,
    icon: ImageVector,
    contentDescription: String,
    size: Dp = 44.dp,
    iconSize: Dp = 26.dp,
    focusRequester: FocusRequester? = null,
    bare: Boolean = false,
    iconModifier: Modifier = Modifier
) {
    val colorScheme = MaterialTheme.colorScheme
    var isFocused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.12f else 1f,
        animationSpec = spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMedium),
        label = "osd_button_scale"
    )
    val bgColor by animateColorAsState(
        targetValue = when {
            isFocused -> colorScheme.primary
            bare -> Color.Transparent
            else -> TvCapsuleFill
        },
        label = "osd_button_bg"
    )
    val ringColor by animateColorAsState(
        targetValue = when {
            isFocused -> Color.White.copy(alpha = 0.88f)
            bare -> Color.Transparent
            else -> TvCapsuleStroke
        },
        label = "osd_button_ring"
    )

    Box(
        modifier = Modifier
            .size(size)
            .zIndex(if (isFocused) 1f else 0f)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .then(focusRequester?.let { Modifier.focusRequester(it) } ?: Modifier)
            .onFocusChanged { isFocused = it.isFocused }
            .onPreviewKeyEvent { event ->
                if (event.type == KeyEventType.KeyDown) {
                    when (event.key) {
                        Key.Enter, Key.NumPadEnter, Key.DirectionCenter -> {
                            onClick()
                            true
                        }
                        else -> false
                    }
                } else false
            }
            .focusable()
            .border(width = if (isFocused) 2.dp else 1.dp, color = ringColor, shape = CircleShape)
            .background(color = bgColor, shape = CircleShape),
        contentAlignment = Alignment.Center
    ) {
        Icon(
            imageVector = icon,
            contentDescription = contentDescription,
            tint = if (isFocused) colorScheme.onPrimary else Color.White,
            modifier = iconModifier.size(iconSize)
        )
    }
}

/** 媒体胶囊内的文字徽标按钮（如 HQ）：保持与 Vela 全端一致的画质入口识别度。 */
@Composable
private fun OsdTextBadgeButton(
    label: String,
    contentDescription: String,
    onClick: () -> Unit,
    size: Dp = 42.dp
) {
    val colorScheme = MaterialTheme.colorScheme
    var isFocused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (isFocused) 1.12f else 1f,
        animationSpec = spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMedium),
        label = "osd_badge_scale"
    )
    val bgColor by animateColorAsState(
        targetValue = if (isFocused) colorScheme.primary else Color.Transparent,
        label = "osd_badge_bg"
    )
    val ringColor by animateColorAsState(
        targetValue = if (isFocused) Color.White.copy(alpha = 0.88f) else Color.Transparent,
        label = "osd_badge_ring"
    )

    Box(
        modifier = Modifier
            .size(size)
            .zIndex(if (isFocused) 1f else 0f)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .onFocusChanged { isFocused = it.isFocused }
            .onPreviewKeyEvent { event ->
                if (event.type == KeyEventType.KeyDown) {
                    when (event.key) {
                        Key.Enter, Key.NumPadEnter, Key.DirectionCenter -> {
                            onClick()
                            true
                        }
                        else -> false
                    }
                } else false
            }
            .focusable()
            .border(width = 2.dp, color = ringColor, shape = CircleShape)
            .background(color = bgColor, shape = CircleShape),
        contentAlignment = Alignment.Center
    ) {
        val contentTint = if (isFocused) colorScheme.onPrimary else Color.White.copy(alpha = 0.92f)
        Text(
            text = label,
            color = contentTint,
            fontSize = 11.sp,
            fontWeight = FontWeight.Bold,
            letterSpacing = 0.3.sp,
            modifier = Modifier
                .border(1.3.dp, contentTint, RoundedCornerShape(4.dp))
                .padding(horizontal = 4.5.dp, vertical = 1.5.dp)
        )
    }
}

@Composable
private fun TvSeekBar(
    progress: Float,
    bufferedProgress: Float = 0f,
    duration: Long,
    chapterMarkers: List<ChapterMarker>,
    onSeek: (Float) -> Unit,
    onScrubStateChange: (Boolean) -> Unit,
    modifier: Modifier = Modifier
) {
    var isFocused by remember { mutableStateOf(false) }
    var scrubProgress by remember { mutableFloatStateOf(progress.coerceIn(0f, 1f)) }
    var isScrubbing by remember { mutableStateOf(false) }

    LaunchedEffect(progress) {
        if (!isScrubbing) {
            scrubProgress = progress.coerceIn(0f, 1f)
        }
    }

    val trackHeightDp by animateFloatAsState(
        targetValue = if (isFocused) 8.5f else 5f,
        label = "tvSeekTrackHeight"
    )
    val chapterFractions = remember(chapterMarkers, duration) {
        if (duration > 0L) chapterMarkers.map { it.positionMs.toFloat() / duration }.sorted() else emptyList()
    }

    Box(
        modifier = modifier
            .height(TV_SEEK_BAR_HEIGHT_DP.dp)
            .onFocusChanged {
                isFocused = it.isFocused
                if (!it.isFocused && isScrubbing) {
                    isScrubbing = false
                    scrubProgress = progress.coerceIn(0f, 1f)
                    onScrubStateChange(false)
                }
            }
            .onPreviewKeyEvent { event ->
                if (!isFocused) return@onPreviewKeyEvent false
                if (event.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false

                when (event.key) {
                    Key.DirectionLeft -> {
                        if (!isScrubbing) {
                            isScrubbing = true
                            scrubProgress = progress.coerceIn(0f, 1f)
                            onScrubStateChange(true)
                        }
                        scrubProgress = (scrubProgress - TV_SEEK_STEP_FRACTION).coerceIn(0f, 1f)
                        true
                    }
                    Key.DirectionRight -> {
                        if (!isScrubbing) {
                            isScrubbing = true
                            scrubProgress = progress.coerceIn(0f, 1f)
                            onScrubStateChange(true)
                        }
                        scrubProgress = (scrubProgress + TV_SEEK_STEP_FRACTION).coerceIn(0f, 1f)
                        true
                    }
                    Key.Enter, Key.NumPadEnter, Key.DirectionCenter -> {
                        if (isScrubbing) {
                            isScrubbing = false
                            onSeek(scrubProgress)
                            onScrubStateChange(false)
                        }
                        true
                    }
                    Key.Back -> {
                        if (isScrubbing) {
                            isScrubbing = false
                            scrubProgress = progress.coerceIn(0f, 1f)
                            onScrubStateChange(false)
                            true
                        } else false
                    }
                    else -> false
                }
            }
            .focusable()
    ) {
        val renderedProgress = scrubProgress.coerceIn(0f, 1f)
        val seekAccent = MaterialTheme.colorScheme.primary
        val seekDeep = lerp(MaterialTheme.colorScheme.primaryContainer, seekAccent, 0.35f)

        Canvas(
            modifier = Modifier
                .fillMaxWidth()
                .height(TV_SEEK_BAR_HEIGHT_DP.dp)
                .align(Alignment.Center)
        ) {
            val yOffset = size.height / 2
            val trackInset = 6.dp.toPx()
            val start = trackInset
            val end = size.width - trackInset
            val trackWidth = (end - start).coerceAtLeast(0f)
            val currentTrackHeight = trackHeightDp.dp.toPx()
            val chapterGap = 4.5.dp.toPx()
            val minChapterSpacing = 10.dp.toPx()

            val segments = buildList {
                var segStart = start
                var lastCut = Float.NEGATIVE_INFINITY
                chapterFractions.forEach { fraction ->
                    if (fraction <= 0f || fraction >= 1f) return@forEach
                    val x = start + trackWidth * fraction
                    if (x - lastCut < minChapterSpacing || x - segStart < minChapterSpacing) return@forEach
                    add(segStart to x - chapterGap / 2)
                    segStart = x + chapterGap / 2
                    lastCut = x
                }
                add(segStart to end)
            }

            fun drawSegmentedRange(from: Float, to: Float, color: Color) {
                if (to <= from) return
                segments.forEach { (segStart, segEnd) ->
                    val left = max(segStart, from)
                    val right = min(segEnd, to)
                    val length = right - left
                    if (length < 0.5f) return@forEach
                    val radius = min(currentTrackHeight, length) / 2
                    drawRoundRect(
                        color = color,
                        topLeft = Offset(left, yOffset - currentTrackHeight / 2),
                        size = Size(length, currentTrackHeight),
                        cornerRadius = CornerRadius(radius, radius)
                    )
                }
            }

            // 未播放章节分段底轨
            drawSegmentedRange(start, end, Color.White.copy(alpha = if (isFocused) 0.28f else 0.22f))

            // 已缓冲段
            val renderedBuffered = bufferedProgress.coerceIn(0f, 1f)
            if (renderedBuffered > renderedProgress) {
                drawSegmentedRange(start, start + trackWidth * renderedBuffered, Color.White.copy(alpha = 0.52f))
            }

            // Vela 品牌蓝渐变已播放段
            val progressX = start + trackWidth * renderedProgress
            if (renderedProgress > 0f && progressX > start) {
                drawLine(
                    brush = Brush.horizontalGradient(
                        colors = listOf(seekDeep, seekAccent),
                        startX = start,
                        endX = max(progressX, start + 1f)
                    ),
                    start = Offset(start, yOffset),
                    end = Offset(progressX, yOffset),
                    strokeWidth = currentTrackHeight,
                    cap = StrokeCap.Round
                )
            }

            // 白色圆点滑块 + 聚焦品牌光晕
            if (isFocused) {
                drawCircle(
                    color = seekAccent.copy(alpha = 0.36f),
                    radius = 12.dp.toPx(),
                    center = Offset(progressX, yOffset)
                )
            }
            drawCircle(
                color = Color.White,
                radius = (if (isFocused) 7.5.dp else 5.5.dp).toPx(),
                center = Offset(progressX, yOffset)
            )
        }

        AnimatedVisibility(
            visible = isScrubbing && duration > 0L,
            modifier = Modifier
                .align(Alignment.TopCenter)
                .wrapContentSize(unbounded = true)
                .offset(y = (-42).dp),
            enter = fadeIn(),
            exit = fadeOut()
        ) {
            Surface(
                color = TvCapsuleFill,
                shape = CircleShape,
                border = BorderStroke(1.dp, TvCapsuleStroke),
                shadowElevation = 6.dp
            ) {
                Text(
                    text = formatTime((duration * renderedProgress).toLong()),
                    color = Color.White,
                    fontSize = 15.sp,
                    fontWeight = FontWeight.SemiBold,
                    style = TvTabularNumbers,
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 6.dp)
                )
            }
        }
    }
}

private fun replayIcon(seconds: Int): ImageVector {
    return when (seconds) {
        5 -> Icons.Filled.Replay5
        10 -> Icons.Filled.Replay10
        30 -> Icons.Filled.Replay30
        else -> Icons.Filled.Replay
    }
}

private fun replayforwardIcon(seconds: Int): ImageVector {
    return when (seconds) {
        5 -> Icons.Filled.Forward5
        10 -> Icons.Filled.Forward10
        30 -> Icons.Filled.Forward30
        else -> Icons.Filled.Replay
    }
}

private fun formatTime(timeMs: Long): String {
    val totalSeconds = timeMs / 1000
    val hours = totalSeconds / 3600
    val minutes = (totalSeconds % 3600) / 60
    val seconds = totalSeconds % 60

    return if (hours > 0) {
        String.format(Locale.US, "%d:%02d:%02d", hours, minutes, seconds)
    } else {
        String.format(Locale.US, "%02d:%02d", minutes, seconds)
    }
}

@Preview(
    name = "TV Controls - Playing",
    showBackground = true,
    widthDp = 960,
    heightDp = 540,
    backgroundColor = 0xFF000000
)
@Composable
fun ControlsOverlayPreviewPlaying() {
    ControlsOverlay(
        title = "爱情公寓",
        seasonEpisodeLabel = "S02E01 · 我猜到开头 却猜不到结局",
        chapterMarkers = listOf(
            ChapterMarker(positionMs = 540000L, label = "Chapter 1"),
            ChapterMarker(positionMs = 1740000L, label = "Chapter 2"),
            ChapterMarker(positionMs = 3120000L, label = "Chapter 3")
        ),
        isPlaying = true,
        currentPosition = 1800000L,
        duration = 8280000L,
        onBackClick = { },
        onPlayPause = { },
        onSeek = { },
        spatializationResult = SpatializationResult(
            canSpatialize = true,
            reason = "Content and device support spatial audio",
            spatialFormat = "Dolby Atmos"
        ),
        isSpatialAudioEnabled = true,
        isHdrEnabled = true,
        onShowMediaInfo = { },
        onShowAudioTrackSelection = { },
        onShowSubtitleTrackSelection = { },
        onCycleAspectRatio = { },
        onSeekBackward = { },
        onSeekForward = { },
        canPlayPreviousEpisode = true,
        canPlayNextEpisode = true
    )
}

@Preview(
    name = "TV Controls - Paused",
    showBackground = true,
    widthDp = 960,
    heightDp = 540,
    backgroundColor = 0xFF000000
)
@Composable
fun ControlsOverlayPreviewPaused() {
    ControlsOverlay(
        title = "Inception",
        chapterMarkers = listOf(
            ChapterMarker(positionMs = 600000L, label = "Dream 1"),
            ChapterMarker(positionMs = 2520000L, label = "Dream 2"),
            ChapterMarker(positionMs = 5100000L, label = "Dream 3")
        ),
        isPlaying = false,
        currentPosition = 3600000L,
        duration = 8880000L,
        onBackClick = { },
        onPlayPause = { },
        onSeek = { },
        spatializationResult = SpatializationResult(
            canSpatialize = true,
            reason = "Content and device support spatial audio",
            spatialFormat = "DTS:X"
        ),
        isSpatialAudioEnabled = false,
        onShowMediaInfo = { },
        onShowAudioTrackSelection = { },
        onShowSubtitleTrackSelection = { },
        onCycleAspectRatio = { },
        onSeekBackward = { },
        onSeekForward = { }
    )
}
