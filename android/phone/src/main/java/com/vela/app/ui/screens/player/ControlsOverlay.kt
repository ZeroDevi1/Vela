package com.vela.app.ui.screens.player

import android.content.Context
import android.content.res.Configuration
import android.graphics.Bitmap
import android.net.TrafficStats
import android.os.BatteryManager
import android.os.SystemClock
import android.text.format.DateFormat
import android.view.MotionEvent
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.AnimatedVisibilityScope
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.LocalIndication
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.layout.wrapContentSize
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.MenuBook
import androidx.compose.material.icons.automirrored.outlined.PlaylistPlay
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.KeyboardArrowLeft
import androidx.compose.material.icons.outlined.Add
import androidx.compose.material.icons.outlined.AspectRatio
import androidx.compose.material.icons.outlined.AvTimer
import androidx.compose.material.icons.outlined.Bedtime
import androidx.compose.material.icons.outlined.CropFree
import androidx.compose.material.icons.outlined.FitScreen
import androidx.compose.material.icons.outlined.FormatSize
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material.icons.outlined.PanoramaPhotosphere
import androidx.compose.material.icons.outlined.PhotoCamera
import androidx.compose.material.icons.outlined.PictureInPictureAlt
import androidx.compose.material.icons.outlined.Rotate90DegreesCw
import androidx.compose.material.icons.outlined.ScreenRotation
import androidx.compose.material.icons.outlined.Subtitles
import androidx.compose.material.icons.outlined.SwapHoriz
import androidx.compose.material.icons.outlined.ViewInAr
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.FastForward
import androidx.compose.material.icons.rounded.FastRewind
import androidx.compose.material.icons.rounded.Forward10
import androidx.compose.material.icons.rounded.Forward30
import androidx.compose.material.icons.rounded.Forward5
import androidx.compose.material.icons.rounded.GraphicEq
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.LockOpen
import androidx.compose.material.icons.rounded.MoreHoriz
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Remove
import androidx.compose.material.icons.rounded.Replay10
import androidx.compose.material.icons.rounded.Replay30
import androidx.compose.material.icons.rounded.Replay5
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material.icons.rounded.SkipPrevious
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Shadow
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInteropFilter
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import coil3.compose.AsyncImage
import coil3.request.ImageRequest
import com.vela.player.core.ChapterMarker
import com.vela.player.core.PlayerConstants.PROGRESS_BAR_HIT_HEIGHT_DP
import com.vela.player.preferences.PlayerBehaviorPreferences
import com.vela.player.preferences.PlayerButtons
import com.vela.shared.R
import com.vela.shared.ui.theme.velaMotion
import kotlinx.coroutines.delay
import java.util.Date
import java.util.Locale
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

private val ScrubPreviewWidth = 188.dp

/** 独立缓冲圈的暗场容器尺寸，供 [PlayerScreenSections] 与居中加载提示共用。 */
internal val TransportPlayButtonSize = 68.dp
internal val TransportSeekButtonSize = 52.dp

/** 手势双击 ±秒提示相对画面中心的水平距离。 */
internal fun transportSeekCenterOffset(landscape: Boolean): Dp = if (landscape) 136.dp else 96.dp

/** 播放器统一的缓冲加载圈。 */
@Composable
internal fun BufferingSpinner() {
    CircularProgressIndicator(
        color = Color.White,
        trackColor = Color.White.copy(alpha = 0.2f),
        strokeWidth = 3.dp,
        strokeCap = StrokeCap.Round,
        modifier = Modifier.size(36.dp)
    )
}

/** 播放器浮层统一使用白色系前景；视频画面颜色不可控，不能依赖主题的 onSurface。 */
private val OverlayContent = Color.White
private val OverlayContentMuted = Color.White.copy(alpha = 0.72f)
private val OverlayContentDisabled = Color.White.copy(alpha = 0.34f)

/** MD3 Expressive 暗场影院胶囊容器：深蓝黑低透底衬 + 细腻描边，兼顾 4K 零模糊开销与亮场对比度。 */
private val OverlayCapsuleFill = Color(0xFF0A0D16).copy(alpha = 0.62f)
private val OverlayCapsuleStroke = Color.White.copy(alpha = 0.14f)

/** 裸文字与传输图标的柔和阴影，确保亮色画面下保持清晰可读。 */
private val OverlayTextShadow = Shadow(
    color = Color.Black.copy(alpha = 0.52f),
    offset = Offset(0f, 1.5f),
    blurRadius = 4f
)

/** 倍速菜单提供的固定档位；ViewModel 会再夹到 0.25–4x。 */
private val PlaybackSpeedPresets = listOf(0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f)
private const val PlaybackSpeedStep = 0.25f
private const val PlaybackSpeedMin = 0.25f
private const val PlaybackSpeedMax = 4f

/** 定时关闭可选时长，单位分钟。 */
private val SleepTimerPresetsMinutes = listOf(15, 30, 45, 60, 90)

private val TabularNumbers = TextStyle(fontFeatureSettings = "tnum")

private enum class MoreMenuPage { Main, SleepTimer }

/**
 * 视频播放控制层（Vela 影院布局 × Android MD3 Expressive，按触屏人体工学分区）：
 *
 * - 顶部：左侧返回圆钮 +（横屏）剧集 Logo；右侧轻透暗场胶囊收拢解码、画中画、媒体信息、画面比例、旋屏、章节与更多；
 *   横屏旁随极轻单行「时间 · 电量 · 网速」弱提示，竖屏仅在顶栏下方弱显单行时间电量。
 * - 画面中央：高触达主传输区（上一集 / 快退 / 播放暂停 / 快进 / 下一集），采用 MD3 Expressive 按压形变圆钮；
 *   起播 / 缓冲时播放键平滑让位给居中加载圈，拖动进度时整体淡出。
 * - 底部三层：
 *   1. 全宽 Vela 标题块（弱化剧名 + 粗体单集 + HDR 微胶囊 + 右箭头）| 可选跳过片头胶囊
 *   2. 左侧当前时间 — MD3 Expressive 波浪 × Vela 品牌蓝渐变章节分段进度条（含片头片尾标记点与预览卡）— 右侧总时长 / 剩余时长
 *   3. 左侧辅助胶囊（倍速 · 截图 · 锁屏）| 右侧统一媒体胶囊（HQ · 选集 · 音轨 · 字幕）
 *
 * 拖动进度时仅保留进度条与预览卡，其余控件平滑淡出；锁定时仅在底部居中呈现解锁胶囊。
 */
@Composable
fun ControlsOverlay(
    title: String,
    isPlaying: Boolean,
    positionMs: () -> Long,
    duration: Long,
    onBackClick: () -> Unit,
    onPlayPause: () -> Unit,
    onSeek: (Float) -> Unit,
    modifier: Modifier = Modifier,
    visibilityScope: AnimatedVisibilityScope? = null,
    bufferedMs: () -> Long = { 0L },
    bufferedRanges: () -> List<LongRange> = { emptyList() },
    pendingSeekTargetMs: () -> Long? = { null },
    isBuffering: Boolean = false,
    seasonEpisodeLabel: String? = null,
    seriesName: String? = null,
    logoUrl: String? = null,
    chapterMarkers: List<ChapterMarker> = emptyList(),
    segmentMarkersMs: List<Long> = emptyList(),
    isHdrEnabled: Boolean = false,
    hdrFormat: String = "",
    onShowMediaInfo: () -> Unit = {},
    isLocked: Boolean = false,
    onToggleLock: () -> Unit = {},
    showPlaybackSettingsButton: Boolean = true,
    onShowPlaybackSettings: () -> Unit = {},
    onShowAudioTrackSelection: () -> Unit = {},
    onShowSubtitleTrackSelection: () -> Unit = {},
    onAdjustVideoSize: () -> Unit = {},
    aspectZoomed: Boolean = false,
    onCycleAspectRatio: () -> Unit = {},
    onToggleOrientation: () -> Unit = {},
    onTitleClick: () -> Unit = {},
    onShowPlaylist: (() -> Unit)? = null,
    onSeekBackward: () -> Unit = {},
    onSeekForward: () -> Unit = {},
    seekBackwardSeconds: Int = 10,
    seekForwardSeconds: Int = 10,
    canPlayPreviousEpisode: Boolean = false,
    canPlayNextEpisode: Boolean = false,
    onPlayPreviousEpisode: () -> Unit = {},
    onPlayNextEpisode: () -> Unit = {},
    onAutoHideHoldChange: (Boolean) -> Unit = {},
    scrubPreviewFrame: Bitmap? = null,
    scrubPreviewSupported: Boolean = false,
    scrubPreviewLoading: Boolean = false,
    externalScrubbing: Boolean = false,
    onScrubPreviewPositionChange: (Long?) -> Unit = {},
    onEnterPip: () -> Unit = {},
    hardwareDecodingLabel: String? = null,
    onToggleHardwareDecoding: () -> Unit = {},
    onScreenshot: (() -> Unit)? = null,
    mpvEngineActive: Boolean = true,
    onSwitchPlayerEngine: (() -> Unit)? = null,
    videoRotationDegrees: Int = 0,
    onRotateVideo: (() -> Unit)? = null,
    onPlayPauseLongPress: (() -> Unit)? = null,
    sleepTimerDeadline: Long? = null,
    onSetSleepTimer: (Int?) -> Unit = {},
    onAddLocalSubtitle: () -> Unit = {},
    onShowSubtitleStyle: () -> Unit = {},
    onShowSubtitleDelay: () -> Unit = {},
    onShowChapters: () -> Unit = {},
    playbackSpeed: Float = 1f,
    onSetPlaybackSpeed: (Float) -> Unit = {},
    onUserInteraction: () -> Unit = {},
    skipActionLabel: String? = null,
    onSkipAction: () -> Unit = {},
    vrDetected: Boolean = false,
    vrFlatEnabled: Boolean = false,
    onToggleVrFlat: () -> Unit = {},
    vrGyroscopeEnabled: Boolean = false,
    /** null：设备没有陀螺仪，不显示「重力感应」开关。 */
    onToggleVrGyroscope: (() -> Unit)? = null,
    onShowVrProjection: () -> Unit = {},
    animateProgressWave: Boolean = true
) {
    val configuration = LocalConfiguration.current
    val landscape = configuration.orientation != Configuration.ORIENTATION_PORTRAIT
    val compactWidth = configuration.screenWidthDp < 520
    val motion = MaterialTheme.velaMotion
    var scrubProgress by remember { mutableStateOf<Float?>(null) }
    val isScrubbing by remember { derivedStateOf { scrubProgress != null } }
    var moreMenuOpen by remember { mutableStateOf(false) }
    var speedMenuOpen by remember { mutableStateOf(false) }
    val holdAutoHide = isScrubbing || externalScrubbing || moreMenuOpen || speedMenuOpen
    val currentOnAutoHideHoldChange by rememberUpdatedState(onAutoHideHoldChange)
    LaunchedEffect(holdAutoHide) { currentOnAutoHideHoldChange(holdAutoHide) }
    DisposableEffect(Unit) {
        onDispose { currentOnAutoHideHoldChange(false) }
    }

    // 拖动进度条或屏幕横滑调进度时淡出其余控件，让预览帧和时间轴成为唯一焦点；只在 graphicsLayer 读取，不触发重组。
    val secondaryChromeAlpha = animateFloatAsState(
        targetValue = if (isScrubbing || externalScrubbing) 0f else 1f,
        animationSpec = motion.defaultEffectsSpec(),
        label = "secondaryChromeAlpha"
    )
    val edgeInset = if (landscape) 20.dp else 14.dp
    val accent = overlayAccentColor()
    val accentDeep = overlayAccentDeepColor(accent)
    val overlayContext = LocalContext.current
    val buttons = remember { PlayerBehaviorPreferences(overlayContext).buttons }
    val hapticScrubBar = remember { PlayerBehaviorPreferences(overlayContext).hapticScrubBar }
    val hapticFeedback = LocalHapticFeedback.current

    val topEnter = slideInVertically(motion.defaultSpatialSpec()) { -it / 2 }
    val topExit = slideOutVertically(motion.fastEffectsSpec()) { -it / 3 }
    val bottomEnter = slideInVertically(motion.defaultSpatialSpec()) { it / 2 }
    val bottomExit = slideOutVertically(motion.fastEffectsSpec()) { it / 3 }

    Box(modifier = modifier.fillMaxSize()) {
        if (isLocked) {
            LockedUnlockPill(
                onClick = onToggleLock,
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .windowInsetsPadding(WindowInsets.navigationBars.only(WindowInsetsSides.Bottom))
                    .padding(bottom = if (landscape) 20.dp else 28.dp)
                    .enterExit(visibilityScope, bottomEnter, bottomExit)
            )
            return@Box
        }

        // 轻柔上下渐变遮罩：仅托底顶部与底部控件区，保持中央画面纯净通透。
        OverlayScrim(top = true, height = if (landscape) 116.dp else 140.dp)
        OverlayScrim(top = false, height = if (landscape) 184.dp else 224.dp)

        OverlayTopSection(
            landscape = landscape,
            compactWidth = compactWidth,
            edgeInset = edgeInset,
            logoUrl = logoUrl,
            hasChapters = chapterMarkers.isNotEmpty() && buttons.chapters,
            buttons = buttons,
            hardwareDecodingLabel = hardwareDecodingLabel,
            aspectZoomed = aspectZoomed,
            mpvEngineActive = mpvEngineActive,
            sleepTimerDeadline = sleepTimerDeadline,
            vrDetected = vrDetected,
            vrFlatEnabled = vrFlatEnabled,
            vrGyroscopeEnabled = vrGyroscopeEnabled,
            showMore = moreMenuOpen,
            onShowMoreChange = { moreMenuOpen = it },
            onBackClick = onBackClick,
            onToggleHardwareDecoding = onToggleHardwareDecoding,
            onEnterPip = onEnterPip,
            onShowMediaInfo = onShowMediaInfo,
            onCycleAspectRatio = onCycleAspectRatio,
            onToggleOrientation = onToggleOrientation,
            onShowChapters = onShowChapters,
            onSwitchPlayerEngine = onSwitchPlayerEngine,
            videoRotationDegrees = videoRotationDegrees,
            onRotateVideo = onRotateVideo,
            onSetSleepTimer = onSetSleepTimer,
            onAdjustVideoSize = onAdjustVideoSize,
            onAddLocalSubtitle = onAddLocalSubtitle,
            onShowSubtitleStyle = onShowSubtitleStyle,
            onShowSubtitleDelay = onShowSubtitleDelay,
            onToggleVrFlat = onToggleVrFlat,
            onToggleVrGyroscope = onToggleVrGyroscope,
            onShowVrProjection = onShowVrProjection,
            onUserInteraction = onUserInteraction,
            modifier = Modifier
                .align(Alignment.TopCenter)
                .enterExit(visibilityScope, topEnter, topExit)
                .graphicsLayer { alpha = secondaryChromeAlpha.value }
        )

        AspectRatioHint(
            aspectZoomed = aspectZoomed,
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = if (landscape) 72.dp else 92.dp)
        )

        // 触屏端几何正中主传输区：单手竖屏与双手横屏拇指均易直达，拖动进度时自动淡出让位给画面与预览卡。
        AnimatedVisibility(
            visible = !isScrubbing && !externalScrubbing,
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.92f),
            exit = fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastEffectsSpec(), targetScale = 0.94f),
            modifier = Modifier
                .align(Alignment.Center)
                .enterExit(
                    visibilityScope,
                    fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.92f),
                    fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastEffectsSpec(), targetScale = 0.94f)
                )
        ) {
            CenterTransportCluster(
                isPlaying = isPlaying,
                isBuffering = isBuffering,
                landscape = landscape,
                compactWidth = compactWidth,
                buttons = buttons,
                canPlayPreviousEpisode = canPlayPreviousEpisode && buttons.switchMedia,
                canPlayNextEpisode = canPlayNextEpisode && buttons.switchMedia,
                seekBackwardSeconds = seekBackwardSeconds,
                seekForwardSeconds = seekForwardSeconds,
                onPlayPause = onPlayPause,
                onPlayPauseLongPress = onPlayPauseLongPress,
                onSeekBackward = onSeekBackward,
                onSeekForward = onSeekForward,
                onPlayPreviousEpisode = onPlayPreviousEpisode,
                onPlayNextEpisode = onPlayNextEpisode
            )
        }

        OverlayBottomSection(
            positionMs = positionMs,
            bufferedMs = bufferedMs,
            bufferedRanges = bufferedRanges,
            pendingSeekTargetMs = pendingSeekTargetMs,
            duration = duration,
            scrubProgress = { scrubProgress },
            chapterMarkers = chapterMarkers,
            segmentMarkersMs = segmentMarkersMs,
            scrubPreviewFrame = scrubPreviewFrame,
            scrubPreviewSupported = scrubPreviewSupported,
            scrubPreviewLoading = scrubPreviewLoading,
            landscape = landscape,
            compactWidth = compactWidth,
            edgeInset = edgeInset,
            accent = accent,
            accentDeep = accentDeep,
            animateWave = isPlaying && !isBuffering && animateProgressWave,
            buttons = buttons,
            showPlaybackSettingsButton = showPlaybackSettingsButton,
            hasEpisodeNavigation = (canPlayPreviousEpisode || canPlayNextEpisode) && buttons.switchMedia,
            playbackSpeed = playbackSpeed,
            speedMenuOpen = speedMenuOpen,
            onSpeedMenuOpenChange = { speedMenuOpen = it },
            onSetPlaybackSpeed = onSetPlaybackSpeed,
            onScreenshot = onScreenshot,
            onToggleLock = onToggleLock,
            skipActionLabel = skipActionLabel,
            headline = episodeHeadline(seasonEpisodeLabel) ?: title,
            supportingText = seriesName?.takeIf {
                it.isNotBlank() && !seasonEpisodeLabel.isNullOrBlank()
            },
            hdrLabel = if (isHdrEnabled) osdHdrLabel(hdrFormat) else "",
            secondaryChromeAlpha = { secondaryChromeAlpha.value },
            onTitleClick = onTitleClick,
            onShowPlaylist = onShowPlaylist,
            onSeek = onSeek,
            onScrubProgressChange = { progress ->
                if (scrubProgress == null && progress != null && hapticScrubBar) {
                    hapticFeedback.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                }
                scrubProgress = progress
            },
            onScrubPreviewProgressChange = { progress ->
                onScrubPreviewPositionChange(
                    progress?.takeIf { duration > 0L }?.let { (duration * it).toLong() }
                )
            },
            onShowPlaybackSettings = onShowPlaybackSettings,
            onShowAudioTrackSelection = onShowAudioTrackSelection,
            onShowSubtitleTrackSelection = onShowSubtitleTrackSelection,
            onSkipAction = onSkipAction,
            onUserInteraction = onUserInteraction,
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .enterExit(visibilityScope, bottomEnter, bottomExit)
        )
    }
}

/** 在 [scope] 存在时为子区域声明独立的进出场动画；预览等无外层 AnimatedVisibility 时原样返回。 */
private fun Modifier.enterExit(
    scope: AnimatedVisibilityScope?,
    enter: EnterTransition,
    exit: ExitTransition
): Modifier = if (scope == null) {
    this
} else {
    with(scope) { this@enterExit.animateEnterExit(enter = enter, exit = exit) }
}

/**
 * 进度条等强调色。浮层永远压在深色 scrim 上，浅色主题的 primary 偏深、对比度不足，此时改用 inversePrimary。
 */
@Composable
internal fun overlayAccentColor(): Color {
    val scheme = MaterialTheme.colorScheme
    return if (scheme.primary.luminance() >= 0.35f) scheme.primary else scheme.inversePrimary
}

/**
 * Vela 品牌蓝渐变起色：与 [overlayAccentColor] 协同派生，保留 MD3 Dynamic Color 适配的同时呈现品牌深→亮过渡。
 */
@Composable
private fun overlayAccentDeepColor(accent: Color): Color {
    val deepBase = MaterialTheme.colorScheme.primaryContainer
    val tinted = lerp(deepBase, accent, 0.38f)
    return if (tinted.luminance() < 0.08f) lerp(Color(0xFF1565C0), accent, 0.35f) else tinted
}

@Composable
private fun BoxScope.OverlayScrim(top: Boolean, height: Dp) {
    val brush = remember(top) {
        val stops = if (top) {
            arrayOf(
                0f to Color.Black.copy(alpha = 0.62f),
                0.52f to Color.Black.copy(alpha = 0.24f),
                1f to Color.Transparent
            )
        } else {
            arrayOf(
                0f to Color.Transparent,
                0.38f to Color.Black.copy(alpha = 0.28f),
                1f to Color.Black.copy(alpha = 0.74f)
            )
        }
        Brush.verticalGradient(colorStops = stops)
    }
    Box(
        modifier = Modifier
            .align(if (top) Alignment.TopCenter else Alignment.BottomCenter)
            .fillMaxWidth()
            .height(height)
            .background(brush)
    )
}

/** Vela × MD3 Expressive 暗场胶囊容器：用于顶栏、底栏辅助组与底栏媒体组。 */
@Composable
private fun OverlayControlCapsule(
    modifier: Modifier = Modifier,
    horizontalPadding: Dp = 4.dp,
    spacing: Dp = 2.dp,
    content: @Composable RowScope.() -> Unit
) {
    Surface(
        shape = CircleShape,
        color = OverlayCapsuleFill,
        contentColor = OverlayContent,
        border = BorderStroke(0.75.dp, OverlayCapsuleStroke),
        modifier = modifier
    ) {
        Row(
            modifier = Modifier.padding(horizontal = horizontalPadding),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(spacing),
            content = content
        )
    }
}

/** 胶囊内部按钮：保留 MD3 Expressive 按压弹性形变与水波纹，不额外叠底色块。 */
@Composable
private fun CapsuleActionButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    hitWidth: Dp = 38.dp,
    hitHeight: Dp = 38.dp,
    enabled: Boolean = true,
    isActive: Boolean = false,
    accent: Color = overlayAccentColor(),
    content: @Composable () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val motion = MaterialTheme.velaMotion
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.88f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "capsuleItemScale"
    )
    val cornerRadius by animateDpAsState(
        targetValue = if (pressed) 10.dp else hitHeight / 2,
        animationSpec = motion.fastSpatialSpec(),
        label = "capsuleItemCorner"
    )
    val shape = RoundedCornerShape(cornerRadius)
    Surface(
        onClick = onClick,
        enabled = enabled,
        shape = shape,
        color = Color.Transparent,
        contentColor = when {
            !enabled -> OverlayContentDisabled
            isActive -> accent
            else -> OverlayContent
        },
        interactionSource = interactionSource,
        modifier = modifier
            .size(width = hitWidth, height = hitHeight)
            .graphicsLayer {
                scaleX = scale.value
                scaleY = scale.value
            }
    ) {
        Box(contentAlignment = Alignment.Center) {
            content()
        }
    }
}

/** 屏幕正中主传输区（触屏专属）：按竖屏 / 横屏自动拉开拇指舒适间距，缓冲期间播放键让位给居中加载圈。 */
@Composable
private fun CenterTransportCluster(
    isPlaying: Boolean,
    isBuffering: Boolean,
    landscape: Boolean,
    compactWidth: Boolean,
    buttons: PlayerButtons,
    canPlayPreviousEpisode: Boolean,
    canPlayNextEpisode: Boolean,
    seekBackwardSeconds: Int,
    seekForwardSeconds: Int,
    onPlayPause: () -> Unit,
    onPlayPauseLongPress: (() -> Unit)?,
    onSeekBackward: () -> Unit,
    onSeekForward: () -> Unit,
    onPlayPreviousEpisode: () -> Unit,
    onPlayNextEpisode: () -> Unit,
    modifier: Modifier = Modifier
) {
    val hasEpisodeNavigation = canPlayPreviousEpisode || canPlayNextEpisode
    val playSize = if (compactWidth) 62.dp else TransportPlayButtonSize
    val seekSize = if (compactWidth) 48.dp else TransportSeekButtonSize
    val navSize = if (compactWidth) 40.dp else 44.dp
    val spacing = when {
        compactWidth -> 14.dp
        landscape -> 34.dp
        else -> 24.dp
    }

    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(spacing)
    ) {
        if (hasEpisodeNavigation) {
            OverlayCircleButton(
                onClick = onPlayPreviousEpisode,
                size = navSize,
                enabled = canPlayPreviousEpisode
            ) {
                Icon(
                    imageVector = Icons.Rounded.SkipPrevious,
                    contentDescription = stringResource(R.string.player_previous_episode),
                    modifier = Modifier.size(if (compactWidth) 22.dp else 24.dp)
                )
            }
        }
        if (buttons.seek) {
            OverlayCircleButton(
                onClick = onSeekBackward,
                size = seekSize
            ) {
                Icon(
                    imageVector = seekBackwardIcon(seekBackwardSeconds),
                    contentDescription = stringResource(R.string.player_cd_seek_backward, seekBackwardSeconds),
                    modifier = Modifier.size(if (compactWidth) 25.dp else 28.dp)
                )
            }
        }
        if (buttons.playPause) {
            CenterPlayPauseButton(
                isPlaying = isPlaying,
                isBuffering = isBuffering,
                size = playSize,
                onPlayPause = onPlayPause,
                onLongPress = onPlayPauseLongPress
            )
        }
        if (buttons.seek) {
            OverlayCircleButton(
                onClick = onSeekForward,
                size = seekSize
            ) {
                Icon(
                    imageVector = seekForwardIcon(seekForwardSeconds),
                    contentDescription = stringResource(R.string.player_cd_seek_forward, seekForwardSeconds),
                    modifier = Modifier.size(if (compactWidth) 25.dp else 28.dp)
                )
            }
        }
        if (hasEpisodeNavigation) {
            OverlayCircleButton(
                onClick = onPlayNextEpisode,
                size = navSize,
                enabled = canPlayNextEpisode
            ) {
                Icon(
                    imageVector = Icons.Rounded.SkipNext,
                    contentDescription = stringResource(R.string.player_next_episode),
                    modifier = Modifier.size(if (compactWidth) 22.dp else 24.dp)
                )
            }
        }
    }
}

/** 屏幕正中主播放 / 暂停键：MD3 Expressive 按压形变 + 弹性切换动画；缓冲期间平滑让位给居中加载圈并保持占位，避免左右快进键跳动。 */
@Composable
private fun CenterPlayPauseButton(
    isPlaying: Boolean,
    isBuffering: Boolean,
    size: Dp,
    onPlayPause: () -> Unit,
    onLongPress: (() -> Unit)?
) {
    val motion = MaterialTheme.velaMotion
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.90f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "centerPlayScale"
    )
    val cornerRadius by animateDpAsState(
        targetValue = if (pressed) size * 0.28f else size / 2,
        animationSpec = motion.fastSpatialSpec(),
        label = "centerPlayCorner"
    )
    val shape = RoundedCornerShape(cornerRadius)

    Box(
        modifier = Modifier.size(size),
        contentAlignment = Alignment.Center
    ) {
        AnimatedVisibility(
            visible = !isBuffering,
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.86f),
            exit = fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastEffectsSpec(), targetScale = 0.86f)
        ) {
            val baseModifier = Modifier
                .size(size)
                .graphicsLayer {
                    scaleX = scale.value
                    scaleY = scale.value
                }
            val iconContent: @Composable () -> Unit = {
                Box(contentAlignment = Alignment.Center) {
                    AnimatedContent(
                        targetState = isPlaying,
                        transitionSpec = {
                            (fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.72f))
                                .togetherWith(fadeOut(motion.fastEffectsSpec()) + scaleOut(targetScale = 0.72f))
                        },
                        contentAlignment = Alignment.Center,
                        label = "centerPlayPause"
                    ) { playing ->
                        Icon(
                            imageVector = if (playing) Icons.Rounded.Pause else Icons.Rounded.PlayArrow,
                            contentDescription = stringResource(if (playing) R.string.pause else R.string.play),
                            modifier = Modifier.size(size * 0.54f)
                        )
                    }
                }
            }
            if (onLongPress != null) {
                Surface(
                    shape = shape,
                    color = Color(0xFF0A0D16).copy(alpha = 0.68f),
                    contentColor = OverlayContent,
                    border = BorderStroke(0.85.dp, Color.White.copy(alpha = 0.20f)),
                    modifier = baseModifier
                        .clip(shape)
                        .combinedClickable(
                            interactionSource = interactionSource,
                            indication = LocalIndication.current,
                            onClick = onPlayPause,
                            onLongClick = onLongPress
                        ),
                    content = iconContent
                )
            } else {
                Surface(
                    onClick = onPlayPause,
                    shape = shape,
                    color = Color(0xFF0A0D16).copy(alpha = 0.68f),
                    contentColor = OverlayContent,
                    border = BorderStroke(0.85.dp, Color.White.copy(alpha = 0.20f)),
                    interactionSource = interactionSource,
                    modifier = baseModifier,
                    content = iconContent
                )
            }
        }
    }
}

/** 锁屏状态底部居中解锁胶囊。 */
@Composable
private fun LockedUnlockPill(
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val motion = MaterialTheme.velaMotion
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.92f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "unlockScale"
    )
    val cornerRadius by animateDpAsState(
        targetValue = if (pressed) 14.dp else 22.dp,
        animationSpec = motion.fastSpatialSpec(),
        label = "unlockCorner"
    )
    Surface(
        onClick = onClick,
        shape = RoundedCornerShape(cornerRadius),
        color = OverlayCapsuleFill,
        contentColor = OverlayContent,
        border = BorderStroke(0.75.dp, OverlayCapsuleStroke),
        interactionSource = interactionSource,
        modifier = modifier.graphicsLayer {
            scaleX = scale.value
            scaleY = scale.value
        }
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(7.dp)
        ) {
            Icon(
                imageVector = Icons.Rounded.Lock,
                contentDescription = null,
                modifier = Modifier.size(16.dp)
            )
            Text(
                text = stringResource(R.string.player_unlock),
                style = MaterialTheme.typography.labelLarge,
                fontWeight = FontWeight.SemiBold
            )
        }
    }
}

@Composable
private fun OverlayTopSection(
    landscape: Boolean,
    compactWidth: Boolean,
    edgeInset: Dp,
    logoUrl: String?,
    hasChapters: Boolean,
    buttons: PlayerButtons,
    hardwareDecodingLabel: String?,
    aspectZoomed: Boolean,
    mpvEngineActive: Boolean,
    sleepTimerDeadline: Long?,
    vrDetected: Boolean,
    vrFlatEnabled: Boolean,
    vrGyroscopeEnabled: Boolean,
    showMore: Boolean,
    onShowMoreChange: (Boolean) -> Unit,
    onBackClick: () -> Unit,
    onToggleHardwareDecoding: () -> Unit,
    onEnterPip: () -> Unit,
    onShowMediaInfo: () -> Unit,
    onCycleAspectRatio: () -> Unit,
    onToggleOrientation: () -> Unit,
    onShowChapters: () -> Unit,
    onSwitchPlayerEngine: (() -> Unit)?,
    videoRotationDegrees: Int,
    onRotateVideo: (() -> Unit)?,
    onSetSleepTimer: (Int?) -> Unit,
    onAdjustVideoSize: () -> Unit,
    onAddLocalSubtitle: () -> Unit,
    onShowSubtitleStyle: () -> Unit,
    onShowSubtitleDelay: () -> Unit,
    onToggleVrFlat: () -> Unit,
    onToggleVrGyroscope: (() -> Unit)?,
    onShowVrProjection: () -> Unit,
    onUserInteraction: () -> Unit,
    modifier: Modifier = Modifier
) {
    val itemSize = if (compactWidth) 36.dp else 40.dp
    val iconSize = if (compactWidth) 19.dp else 20.dp
    val showExpandedTopButtons = landscape || !compactWidth

    Column(
        modifier = modifier
            .fillMaxWidth()
            .windowInsetsPadding(
                WindowInsets.displayCutout.only(
                    if (landscape) {
                        WindowInsetsSides.Horizontal + WindowInsetsSides.Top
                    } else {
                        WindowInsetsSides.Top
                    }
                )
            )
            .clickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = null,
                onClick = onUserInteraction
            )
            .padding(start = edgeInset, end = edgeInset, top = if (landscape) 12.dp else 10.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            OverlayCircleButton(onClick = onBackClick, size = itemSize) {
                Icon(
                    imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                    contentDescription = stringResource(R.string.cd_back_button),
                    modifier = Modifier.size(iconSize)
                )
            }
            if (landscape && !compactWidth && !logoUrl.isNullOrBlank()) {
                MediaLogo(
                    url = logoUrl,
                    modifier = Modifier.padding(start = 2.dp)
                )
            }
            Spacer(Modifier.weight(1f))

            if (landscape) {
                PlayerStatusHint(showTransferRate = true)
            }

            OverlayControlCapsule(
                horizontalPadding = if (compactWidth) 3.dp else 4.dp,
                spacing = if (compactWidth) 0.dp else 2.dp
            ) {
                if (hardwareDecodingLabel != null) {
                    DecoderCapsuleChip(
                        label = hardwareDecodingLabel,
                        hitHeight = itemSize,
                        onClick = onToggleHardwareDecoding
                    )
                }
                if (buttons.pictureInPicture) {
                    CapsuleActionButton(onClick = onEnterPip, hitWidth = itemSize, hitHeight = itemSize) {
                        Icon(
                            imageVector = Icons.Outlined.PictureInPictureAlt,
                            contentDescription = stringResource(R.string.player_pip),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                }
                if (showExpandedTopButtons) {
                    CapsuleActionButton(onClick = onShowMediaInfo, hitWidth = itemSize, hitHeight = itemSize) {
                        Icon(
                            imageVector = Icons.Outlined.Info,
                            contentDescription = stringResource(R.string.player_media_info),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                }
                if (showExpandedTopButtons && buttons.zoom) {
                    CapsuleActionButton(onClick = onCycleAspectRatio, hitWidth = itemSize, hitHeight = itemSize) {
                        Icon(
                            imageVector = if (aspectZoomed) Icons.Outlined.FitScreen else Icons.Outlined.CropFree,
                            contentDescription = stringResource(R.string.player_aspect_ratio),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                }
                if (buttons.rotate) {
                    CapsuleActionButton(onClick = onToggleOrientation, hitWidth = itemSize, hitHeight = itemSize) {
                        Icon(
                            imageVector = Icons.Outlined.ScreenRotation,
                            contentDescription = stringResource(R.string.player_cd_toggle_orientation),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                }
                if (showExpandedTopButtons && hasChapters) {
                    CapsuleActionButton(onClick = onShowChapters, hitWidth = itemSize, hitHeight = itemSize) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Outlined.MenuBook,
                            contentDescription = stringResource(R.string.player_chapters),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                }
                Box {
                    CapsuleActionButton(
                        onClick = {
                            onUserInteraction()
                            onShowMoreChange(true)
                        },
                        hitWidth = itemSize,
                        hitHeight = itemSize
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.MoreHoriz,
                            contentDescription = stringResource(R.string.player_more),
                            modifier = Modifier.size(iconSize)
                        )
                    }
                    OverlayMoreMenu(
                        expanded = showMore,
                        onDismissRequest = { onShowMoreChange(false) },
                        hasChapters = hasChapters && !showExpandedTopButtons,
                        showAspectCycle = buttons.zoom && !showExpandedTopButtons,
                        aspectZoomed = aspectZoomed,
                        mpvEngineActive = mpvEngineActive,
                        sleepTimerDeadline = sleepTimerDeadline,
                        vrDetected = vrDetected,
                        vrFlatEnabled = vrFlatEnabled,
                        vrGyroscopeEnabled = vrGyroscopeEnabled,
                        onSwitchPlayerEngine = onSwitchPlayerEngine,
                        videoRotationDegrees = videoRotationDegrees,
                        onRotateVideo = onRotateVideo,
                        onSetSleepTimer = onSetSleepTimer,
                        onShowMediaInfo = onShowMediaInfo,
                        onShowChapters = onShowChapters,
                        onCycleAspectRatio = onCycleAspectRatio,
                        onAdjustVideoSize = onAdjustVideoSize,
                        onAddLocalSubtitle = onAddLocalSubtitle,
                        onShowSubtitleStyle = onShowSubtitleStyle,
                        onShowSubtitleDelay = onShowSubtitleDelay,
                        onToggleVrFlat = onToggleVrFlat,
                        onToggleVrGyroscope = onToggleVrGyroscope,
                        onShowVrProjection = onShowVrProjection
                    )
                }
            }
        }

        // 竖屏沉浸隐藏系统栏时，在顶栏右下方极其克制地弱显单行时间与电量。
        if (!landscape) {
            PlayerStatusHint(
                showTransferRate = false,
                modifier = Modifier
                    .align(Alignment.End)
                    .padding(top = 6.dp, end = 6.dp)
            )
        }
    }
}

/** 横屏左上角的剧集 Logo；精巧尺寸与顶栏圆钮协调对齐。 */
@Composable
private fun MediaLogo(url: String, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val request = remember(context, url) {
        ImageRequest.Builder(context)
            .data(url)
            .size(coil3.size.Size(420, 120))
            .build()
    }
    AsyncImage(
        model = request,
        contentDescription = null,
        contentScale = ContentScale.Fit,
        alignment = Alignment.CenterStart,
        modifier = modifier
            .height(36.dp)
            .widthIn(max = 176.dp)
    )
}

/** 解码方式胶囊徽标：点按在硬解与软解之间切换，风格与底部 HQ 徽标统一。 */
@Composable
private fun DecoderCapsuleChip(
    label: String,
    hitHeight: Dp,
    onClick: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val motion = MaterialTheme.velaMotion
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.88f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "decoderChipScale"
    )
    Box(
        modifier = Modifier
            .height(hitHeight)
            .clip(CircleShape)
            .clickable(
                interactionSource = interactionSource,
                indication = LocalIndication.current,
                onClick = onClick
            )
            .padding(horizontal = 7.dp)
            .graphicsLayer {
                scaleX = scale.value
                scaleY = scale.value
            },
        contentAlignment = Alignment.Center
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall.merge(TabularNumbers),
            fontWeight = FontWeight.Bold,
            fontSize = 10.5.sp,
            letterSpacing = 0.2.sp,
            color = OverlayContent.copy(alpha = 0.92f),
            maxLines = 1,
            modifier = Modifier
                .border(1.dp, OverlayContent.copy(alpha = 0.72f), RoundedCornerShape(5.dp))
                .padding(horizontal = 5.dp, vertical = 1.5.dp)
        )
    }
}

/**
 * 极轻单行状态弱提示（时间 · 电量 · 可选网速）：无色块、无底框，与 Vela 影院顶栏保持克制呼吸感。
 */
@Composable
private fun PlayerStatusHint(
    showTransferRate: Boolean,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val timeFormat = remember(context) { DateFormat.getTimeFormat(context) }
    var battery by remember { mutableIntStateOf(readBatteryPercent(context)) }
    var charging by remember { mutableStateOf(isBatteryCharging(context)) }
    var clock by remember { mutableStateOf(timeFormat.format(Date())) }
    var speedLabel by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(showTransferRate) {
        var lastRx = TrafficStats.getTotalRxBytes()
        var lastTime = SystemClock.elapsedRealtime()
        while (true) {
            delay(if (showTransferRate) 2_000L else 15_000L)
            if (showTransferRate) {
                val now = SystemClock.elapsedRealtime()
                val rx = TrafficStats.getTotalRxBytes()
                speedLabel = if (rx >= 0L && lastRx >= 0L) {
                    val rate = (rx - lastRx).coerceAtLeast(0L) * 1000.0 / (now - lastTime).coerceAtLeast(1L)
                    if (rate >= 1024.0) formatTransferRate(rate) else null
                } else {
                    null
                }
                lastRx = rx
                lastTime = now
            } else {
                speedLabel = null
            }
            clock = timeFormat.format(Date())
            battery = readBatteryPercent(context)
            charging = isBatteryCharging(context)
        }
    }

    val parts = buildList {
        add(clock)
        if (battery >= 0) {
            add(if (charging) "$battery%⚡" else "$battery%")
        }
        if (showTransferRate && !speedLabel.isNullOrBlank()) {
            add(speedLabel!!)
        }
    }

    Text(
        text = parts.joinToString(" · "),
        style = MaterialTheme.typography.labelSmall.merge(TabularNumbers).copy(
            fontSize = 11.5.sp,
            fontWeight = FontWeight.Medium,
            shadow = OverlayTextShadow
        ),
        color = if (battery in 0..15 && !charging) Color(0xFFFF8A80) else OverlayContentMuted,
        maxLines = 1,
        modifier = modifier
    )
}

private fun readBatteryPercent(context: Context): Int {
    val manager = context.getSystemService(Context.BATTERY_SERVICE) as? BatteryManager
    return manager?.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY)?.takeIf { it in 0..100 } ?: -1
}

private fun isBatteryCharging(context: Context): Boolean {
    val manager = context.getSystemService(Context.BATTERY_SERVICE) as? BatteryManager
    return manager?.isCharging == true
}

/** 画面比例切换后的短暂提示；首次组合不提示，只在比例实际变化时出现 1.2 秒。 */
@Composable
private fun AspectRatioHint(aspectZoomed: Boolean, modifier: Modifier = Modifier) {
    val motion = MaterialTheme.velaMotion
    var shownFor by remember { mutableStateOf(aspectZoomed) }
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(aspectZoomed) {
        if (shownFor == aspectZoomed) return@LaunchedEffect
        shownFor = aspectZoomed
        visible = true
        delay(1_200)
        visible = false
    }
    AnimatedVisibility(
        visible = visible,
        enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.9f),
        exit = fadeOut(motion.defaultEffectsSpec()),
        modifier = modifier
    ) {
        Surface(
            shape = CircleShape,
            color = OverlayCapsuleFill,
            contentColor = OverlayContent,
            border = BorderStroke(0.75.dp, OverlayCapsuleStroke)
        ) {
            Text(
                text = stringResource(if (aspectZoomed) R.string.player_aspect_zoom else R.string.player_aspect_fit),
                style = MaterialTheme.typography.labelLarge,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
            )
        }
    }
}

@Composable
private fun OverlayMoreMenu(
    expanded: Boolean,
    onDismissRequest: () -> Unit,
    hasChapters: Boolean,
    showAspectCycle: Boolean,
    aspectZoomed: Boolean,
    mpvEngineActive: Boolean,
    sleepTimerDeadline: Long?,
    vrDetected: Boolean,
    vrFlatEnabled: Boolean,
    vrGyroscopeEnabled: Boolean,
    onSwitchPlayerEngine: (() -> Unit)?,
    videoRotationDegrees: Int,
    onRotateVideo: (() -> Unit)?,
    onSetSleepTimer: (Int?) -> Unit,
    onShowMediaInfo: () -> Unit,
    onShowChapters: () -> Unit,
    onCycleAspectRatio: () -> Unit,
    onAdjustVideoSize: () -> Unit,
    onAddLocalSubtitle: () -> Unit,
    onShowSubtitleStyle: () -> Unit,
    onShowSubtitleDelay: () -> Unit,
    onToggleVrFlat: () -> Unit,
    onToggleVrGyroscope: (() -> Unit)?,
    onShowVrProjection: () -> Unit
) {
    var page by remember { mutableStateOf(MoreMenuPage.Main) }
    LaunchedEffect(expanded) {
        if (expanded) page = MoreMenuPage.Main
    }
    val dismissThen: (() -> Unit) -> Unit = { action ->
        onDismissRequest()
        action()
    }
    OverlayMenu(expanded = expanded, onDismissRequest = onDismissRequest) {
        when (page) {
            MoreMenuPage.Main -> {
                if (onSwitchPlayerEngine != null) {
                    OverlayMenuItem(
                        text = stringResource(
                            if (mpvEngineActive) R.string.player_use_exoplayer else R.string.player_use_mpv
                        ),
                        icon = Icons.Outlined.SwapHoriz,
                        onClick = { dismissThen(onSwitchPlayerEngine) }
                    )
                }
                OverlayMenuItem(
                    text = stringResource(R.string.player_sleep_timer),
                    icon = Icons.Outlined.Bedtime,
                    trailingText = sleepTimerDeadline?.let { deadline ->
                        val remainingMinutes = ceil(
                            (deadline - SystemClock.elapsedRealtime()).coerceAtLeast(0L) / 60_000.0
                        ).toInt()
                        stringResource(R.string.player_sleep_timer_minutes, remainingMinutes)
                    },
                    showChevron = true,
                    onClick = { page = MoreMenuPage.SleepTimer }
                )
                OverlayMenuItem(
                    text = stringResource(R.string.player_media_info),
                    icon = Icons.Outlined.Info,
                    onClick = { dismissThen(onShowMediaInfo) }
                )
                if (hasChapters) {
                    OverlayMenuItem(
                        text = stringResource(R.string.player_chapters),
                        icon = Icons.AutoMirrored.Outlined.MenuBook,
                        onClick = { dismissThen(onShowChapters) }
                    )
                }
                if (showAspectCycle) {
                    OverlayMenuItem(
                        text = stringResource(R.string.player_aspect_ratio),
                        icon = if (aspectZoomed) Icons.Outlined.FitScreen else Icons.Outlined.CropFree,
                        trailingText = stringResource(
                            if (aspectZoomed) R.string.player_aspect_zoom else R.string.player_aspect_fit
                        ),
                        onClick = { dismissThen(onCycleAspectRatio) }
                    )
                }
                OverlayMenuItem(
                    text = stringResource(R.string.player_adjust_video_size),
                    icon = Icons.Outlined.AspectRatio,
                    onClick = { dismissThen(onAdjustVideoSize) }
                )
                if (onRotateVideo != null) {
                    OverlayMenuItem(
                        text = stringResource(R.string.player_rotate_video),
                        icon = Icons.Outlined.Rotate90DegreesCw,
                        trailingText = videoRotationDegrees.takeIf { it != 0 }?.let {
                            stringResource(R.string.player_rotate_video_degrees, it)
                        },
                        onClick = onRotateVideo
                    )
                }
                HorizontalDivider(
                    modifier = Modifier.padding(vertical = 4.dp),
                    color = MaterialTheme.colorScheme.outlineVariant
                )
                OverlayMenuItem(
                    text = stringResource(R.string.player_subtitle_add_local),
                    icon = Icons.Outlined.Add,
                    onClick = { dismissThen(onAddLocalSubtitle) }
                )
                OverlayMenuItem(
                    text = stringResource(R.string.player_subtitle_scale_position),
                    icon = Icons.Outlined.FormatSize,
                    onClick = { dismissThen(onShowSubtitleStyle) }
                )
                OverlayMenuItem(
                    text = stringResource(R.string.player_subtitle_time_offset),
                    icon = Icons.Outlined.AvTimer,
                    onClick = { dismissThen(onShowSubtitleDelay) }
                )
                if (vrDetected) {
                    HorizontalDivider(
                        modifier = Modifier.padding(vertical = 4.dp),
                        color = MaterialTheme.colorScheme.outlineVariant
                    )
                    OverlayMenuItem(
                        text = stringResource(R.string.player_vr_chip_enable),
                        icon = Icons.Outlined.ViewInAr,
                        checked = vrFlatEnabled,
                        onClick = onToggleVrFlat
                    )
                    if (onToggleVrGyroscope != null) {
                        OverlayMenuItem(
                            text = stringResource(R.string.player_vr_gyroscope),
                            icon = Icons.Outlined.ScreenRotation,
                            checked = vrGyroscopeEnabled,
                            onClick = onToggleVrGyroscope
                        )
                    }
                    OverlayMenuItem(
                        text = stringResource(R.string.player_vr_projection_title),
                        icon = Icons.Outlined.PanoramaPhotosphere,
                        onClick = { dismissThen(onShowVrProjection) }
                    )
                }
            }
            MoreMenuPage.SleepTimer -> {
                DropdownMenuItem(
                    text = {
                        Text(
                            text = stringResource(R.string.player_sleep_timer),
                            style = MaterialTheme.typography.titleSmall
                        )
                    },
                    leadingIcon = {
                        Icon(Icons.AutoMirrored.Rounded.KeyboardArrowLeft, contentDescription = null)
                    },
                    onClick = { page = MoreMenuPage.Main },
                    modifier = Modifier.widthIn(min = 220.dp)
                )
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                OverlayMenuItem(
                    text = stringResource(R.string.player_sleep_timer_off),
                    icon = null,
                    checked = sleepTimerDeadline == null,
                    onClick = {
                        onDismissRequest()
                        onSetSleepTimer(null)
                    }
                )
                SleepTimerPresetsMinutes.forEach { minutes ->
                    OverlayMenuItem(
                        text = stringResource(R.string.player_sleep_timer_minutes, minutes),
                        icon = null,
                        onClick = {
                            onDismissRequest()
                            onSetSleepTimer(minutes)
                        }
                    )
                }
            }
        }
    }
}

/**
 * Vela 标志性底部标题块：弱化剧名 + 粗体单集 / 片名 + HDR 微型胶囊 + 右箭头，点按直达元数据面板。
 */
@Composable
private fun OverlayTitle(
    headline: String,
    supportingText: String?,
    hdrLabel: String,
    compact: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier
            .clip(RoundedCornerShape(10.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 2.dp, horizontal = 2.dp),
        verticalAlignment = Alignment.Bottom
    ) {
        Column(
            modifier = Modifier.weight(1f, fill = false),
            verticalArrangement = Arrangement.spacedBy(2.dp)
        ) {
            if (!supportingText.isNullOrBlank()) {
                Text(
                    text = supportingText,
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.Medium,
                        shadow = OverlayTextShadow
                    ),
                    color = OverlayContent.copy(alpha = 0.68f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                Text(
                    text = headline,
                    style = (if (compact) MaterialTheme.typography.titleSmall else MaterialTheme.typography.titleMedium).copy(
                        fontWeight = FontWeight.SemiBold,
                        shadow = OverlayTextShadow
                    ),
                    color = OverlayContent,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false)
                )
                if (hdrLabel.isNotBlank()) {
                    HdrBadge(label = hdrLabel)
                }
                Icon(
                    imageVector = Icons.Rounded.ChevronRight,
                    contentDescription = null,
                    tint = OverlayContent.copy(alpha = 0.65f),
                    modifier = Modifier.size(16.dp)
                )
            }
        }
    }
}

@Composable
private fun HdrBadge(label: String) {
    val isDolby = label.equals("DV", ignoreCase = true) || label.contains("Dolby", ignoreCase = true)
    val displayLabel = if (isDolby) "Dolby Vision" else label
    val textColor = if (isDolby) Color(0xFFFFDB8F) else OverlayContent.copy(alpha = 0.92f)
    val fillColor = if (isDolby) Color(0xFFFF9800).copy(alpha = 0.22f) else Color.White.copy(alpha = 0.14f)
    val strokeColor = if (isDolby) Color(0xFFFF9800).copy(alpha = 0.44f) else Color.White.copy(alpha = 0.26f)
    Text(
        text = displayLabel,
        style = MaterialTheme.typography.labelSmall.copy(
            fontSize = 9.5.sp,
            fontWeight = FontWeight.Bold,
            letterSpacing = 0.2.sp
        ),
        color = textColor,
        maxLines = 1,
        modifier = Modifier
            .background(fillColor, CircleShape)
            .border(0.75.dp, strokeColor, CircleShape)
            .padding(horizontal = 6.dp, vertical = 2.dp)
    )
}

/** 底栏辅助胶囊内的倍速按钮：自定义倍速时以主题强调色高亮，点按展开预设与 ±0.25× 微调。 */
@Composable
private fun SpeedCapsuleButton(
    speed: Float,
    hitHeight: Dp,
    menuOpen: Boolean,
    accent: Color,
    onMenuOpenChange: (Boolean) -> Unit,
    onSetPlaybackSpeed: (Float) -> Unit,
    onUserInteraction: () -> Unit
) {
    val isCustom = abs(speed - 1f) > 0.01f
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val motion = MaterialTheme.velaMotion
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.88f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "speedChipScale"
    )
    Box {
        Box(
            modifier = Modifier
                .height(hitHeight)
                .widthIn(min = hitHeight)
                .clip(CircleShape)
                .clickable(
                    interactionSource = interactionSource,
                    indication = LocalIndication.current
                ) {
                    onUserInteraction()
                    onMenuOpenChange(true)
                }
                .padding(horizontal = 8.dp)
                .graphicsLayer {
                    scaleX = scale.value
                    scaleY = scale.value
                },
            contentAlignment = Alignment.Center
        ) {
            Text(
                text = formatPlaybackSpeed(speed),
                style = MaterialTheme.typography.labelMedium.merge(TabularNumbers),
                fontWeight = if (isCustom) FontWeight.Bold else FontWeight.SemiBold,
                color = if (isCustom) accent else OverlayContent.copy(alpha = 0.92f),
                maxLines = 1
            )
        }
        OverlayMenu(expanded = menuOpen, onDismissRequest = { onMenuOpenChange(false) }) {
            Text(
                text = stringResource(R.string.player_playback_speed),
                style = MaterialTheme.typography.labelLarge,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
            )
            PlaybackSpeedPresets.forEach { preset ->
                OverlayMenuItem(
                    text = formatPlaybackSpeed(preset),
                    icon = null,
                    checked = abs(speed - preset) < 0.01f,
                    onClick = {
                        onMenuOpenChange(false)
                        onSetPlaybackSpeed(preset)
                    }
                )
            }
            HorizontalDivider(
                modifier = Modifier.padding(vertical = 4.dp),
                color = MaterialTheme.colorScheme.outlineVariant
            )
            OverlayMenuItem(
                text = "${stringResource(R.string.player_speed_increase)} (+0.25×)",
                icon = Icons.Rounded.Add,
                onClick = {
                    if (speed < PlaybackSpeedMax - 0.001f) {
                        onSetPlaybackSpeed(steppedSpeed(speed, PlaybackSpeedStep))
                    }
                }
            )
            OverlayMenuItem(
                text = "${stringResource(R.string.player_speed_decrease)} (-0.25×)",
                icon = Icons.Rounded.Remove,
                onClick = {
                    if (speed > PlaybackSpeedMin + 0.001f) {
                        onSetPlaybackSpeed(steppedSpeed(speed, -PlaybackSpeedStep))
                    }
                }
            )
        }
    }
}

/** 按步长调整倍速并对齐到 0.05x，消除浮点累加误差。 */
private fun steppedSpeed(speed: Float, delta: Float): Float =
    (((speed + delta) * 20f).roundToInt() / 20f).coerceIn(PlaybackSpeedMin, PlaybackSpeedMax)

@Composable
private fun OverlayBottomSection(
    positionMs: () -> Long,
    bufferedMs: () -> Long,
    bufferedRanges: () -> List<LongRange>,
    pendingSeekTargetMs: () -> Long?,
    duration: Long,
    scrubProgress: () -> Float?,
    chapterMarkers: List<ChapterMarker>,
    segmentMarkersMs: List<Long>,
    scrubPreviewFrame: Bitmap?,
    scrubPreviewSupported: Boolean,
    scrubPreviewLoading: Boolean,
    landscape: Boolean,
    compactWidth: Boolean,
    edgeInset: Dp,
    accent: Color,
    accentDeep: Color,
    animateWave: Boolean,
    buttons: PlayerButtons,
    showPlaybackSettingsButton: Boolean,
    hasEpisodeNavigation: Boolean,
    playbackSpeed: Float,
    speedMenuOpen: Boolean,
    onSpeedMenuOpenChange: (Boolean) -> Unit,
    onSetPlaybackSpeed: (Float) -> Unit,
    onScreenshot: (() -> Unit)?,
    onToggleLock: () -> Unit,
    skipActionLabel: String?,
    headline: String,
    supportingText: String?,
    hdrLabel: String,
    secondaryChromeAlpha: () -> Float,
    onTitleClick: () -> Unit,
    onShowPlaylist: (() -> Unit)?,
    onSeek: (Float) -> Unit,
    onScrubProgressChange: (Float?) -> Unit,
    onScrubPreviewProgressChange: (Float?) -> Unit,
    onShowPlaybackSettings: () -> Unit,
    onShowAudioTrackSelection: () -> Unit,
    onShowSubtitleTrackSelection: () -> Unit,
    onSkipAction: () -> Unit,
    onUserInteraction: () -> Unit,
    modifier: Modifier = Modifier
) {
    val bottomPillHitSize = if (compactWidth) 36.dp else 40.dp
    val mediaIconSize = if (compactWidth) 19.dp else 20.dp
    val utilityIconSize = if (compactWidth) 17.5.dp else 18.5.dp

    val progressProvider: () -> Float = {
        if (duration > 0L) (positionMs().toFloat() / duration).coerceIn(0f, 1f) else 0f
    }
    val bufferedProvider: () -> Float = {
        if (duration > 0L) (bufferedMs().toFloat() / duration).coerceIn(0f, 1f) else 0f
    }

    val timeContext = LocalContext.current
    var showRemaining by rememberSaveable { mutableStateOf(PlayerBehaviorPreferences(timeContext).showRemainingTime) }

    Column(
        modifier = modifier
            .fillMaxWidth()
            .then(
                if (landscape) {
                    Modifier
                        .windowInsetsPadding(WindowInsets.displayCutout.only(WindowInsetsSides.Horizontal))
                        .windowInsetsPadding(WindowInsets.navigationBars.only(WindowInsetsSides.Bottom))
                } else {
                    Modifier.windowInsetsPadding(WindowInsets.navigationBars)
                }
            )
            .clickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = null,
                onClick = onUserInteraction
            )
            .padding(start = edgeInset, end = edgeInset, bottom = if (landscape) 12.dp else 16.dp),
        verticalArrangement = Arrangement.spacedBy(if (landscape) 4.dp else 6.dp)
    ) {
        // 第一行：全宽 Vela 标题块（剧名 + 单集 + HDR）| 可选跳过片头胶囊（不常驻占位，长标题完整展示）
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .graphicsLayer { alpha = secondaryChromeAlpha() },
            verticalAlignment = Alignment.Bottom,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            OverlayTitle(
                headline = headline,
                supportingText = supportingText,
                hdrLabel = hdrLabel,
                compact = compactWidth,
                onClick = onTitleClick,
                modifier = Modifier.weight(1f)
            )
            if (!skipActionLabel.isNullOrBlank()) {
                Button(
                    onClick = onSkipAction,
                    shape = CircleShape,
                    colors = ButtonDefaults.buttonColors(
                        containerColor = OverlayContent,
                        contentColor = Color(0xFF0A0D16)
                    ),
                    contentPadding = PaddingValues(start = 12.dp, end = 14.dp, top = 6.dp, bottom = 6.dp),
                    modifier = Modifier.height(34.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.SkipNext,
                        contentDescription = null,
                        modifier = Modifier.size(16.dp)
                    )
                    Spacer(Modifier.width(4.dp))
                    Text(
                        text = skipActionLabel,
                        style = MaterialTheme.typography.labelMedium,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }
        }

        // 第二行：左侧当前时间 — Vela × MD3 Expressive 波浪章节分段进度条 — 右侧总时长 / 剩余时长
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            PlaybackCurrentTimeLabel(
                positionMs = positionMs,
                duration = duration,
                scrubProgress = scrubProgress
            )
            WavySeekBar(
                progress = progressProvider,
                bufferedProgress = bufferedProvider,
                bufferedRanges = bufferedRanges,
                pendingSeekTargetMs = pendingSeekTargetMs,
                duration = duration,
                chapterMarkers = chapterMarkers,
                segmentMarkersMs = segmentMarkersMs,
                previewFrame = scrubPreviewFrame,
                expectThumbnail = scrubPreviewSupported,
                previewLoading = scrubPreviewLoading,
                accent = accent,
                accentDeep = accentDeep,
                animateWave = animateWave,
                onSeek = onSeek,
                onScrubProgressChange = onScrubProgressChange,
                onScrubPreviewProgressChange = onScrubPreviewProgressChange,
                modifier = Modifier.weight(1f)
            )
            PlaybackDurationLabel(
                positionMs = positionMs,
                duration = duration,
                scrubProgress = scrubProgress,
                showRemaining = showRemaining,
                onToggleMode = {
                    showRemaining = !showRemaining
                    onUserInteraction()
                }
            )
        }

        // 第三行：左侧辅助胶囊（倍速 · 截图 · 锁屏）| 右侧统一媒体胶囊（HQ · 选集 · 音轨 · 字幕）
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .graphicsLayer { alpha = secondaryChromeAlpha() },
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OverlayControlCapsule(
                horizontalPadding = if (compactWidth) 3.dp else 4.dp,
                spacing = if (compactWidth) 0.dp else 2.dp
            ) {
                if (buttons.speed) {
                    SpeedCapsuleButton(
                        speed = playbackSpeed,
                        hitHeight = bottomPillHitSize,
                        menuOpen = speedMenuOpen,
                        accent = accent,
                        onMenuOpenChange = onSpeedMenuOpenChange,
                        onSetPlaybackSpeed = onSetPlaybackSpeed,
                        onUserInteraction = onUserInteraction
                    )
                }
                if (onScreenshot != null && buttons.screenshot) {
                    CapsuleActionButton(
                        onClick = onScreenshot,
                        hitWidth = bottomPillHitSize,
                        hitHeight = bottomPillHitSize
                    ) {
                        Icon(
                            imageVector = Icons.Outlined.PhotoCamera,
                            contentDescription = stringResource(R.string.player_screenshot),
                            modifier = Modifier.size(utilityIconSize)
                        )
                    }
                }
                CapsuleActionButton(
                    onClick = onToggleLock,
                    hitWidth = bottomPillHitSize,
                    hitHeight = bottomPillHitSize
                ) {
                    Icon(
                        imageVector = Icons.Rounded.LockOpen,
                        contentDescription = stringResource(R.string.player_lock),
                        modifier = Modifier.size(utilityIconSize)
                    )
                }
            }

            Spacer(Modifier.weight(1f))

            BottomMediaCapsule(
                showPlaybackSettingsButton = showPlaybackSettingsButton,
                showEpisodes = hasEpisodeNavigation || onShowPlaylist != null,
                hitSize = bottomPillHitSize,
                iconSize = mediaIconSize,
                compact = compactWidth,
                onShowPlaybackSettings = onShowPlaybackSettings,
                onShowEpisodes = onShowPlaylist ?: onTitleClick,
                onShowAudioTrackSelection = onShowAudioTrackSelection,
                onShowSubtitleTrackSelection = onShowSubtitleTrackSelection
            )
        }
    }
}

@Composable
private fun BottomMediaCapsule(
    showPlaybackSettingsButton: Boolean,
    showEpisodes: Boolean,
    hitSize: Dp,
    iconSize: Dp,
    compact: Boolean,
    onShowPlaybackSettings: () -> Unit,
    onShowEpisodes: () -> Unit,
    onShowAudioTrackSelection: () -> Unit,
    onShowSubtitleTrackSelection: () -> Unit,
    modifier: Modifier = Modifier
) {
    OverlayControlCapsule(
        modifier = modifier,
        horizontalPadding = if (compact) 3.dp else 4.dp,
        spacing = if (compact) 0.dp else 2.dp
    ) {
        if (showPlaybackSettingsButton) {
            CapsuleActionButton(
                onClick = onShowPlaybackSettings,
                hitWidth = hitSize,
                hitHeight = hitSize
            ) {
                Text(
                    text = "HQ",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Bold,
                        letterSpacing = 0.2.sp
                    ),
                    color = OverlayContent.copy(alpha = 0.92f),
                    maxLines = 1,
                    modifier = Modifier
                        .border(1.2.dp, OverlayContent.copy(alpha = 0.84f), RoundedCornerShape(4.dp))
                        .padding(horizontal = 4.5.dp, vertical = 1.5.dp)
                )
            }
        }
        if (showEpisodes) {
            CapsuleActionButton(
                onClick = onShowEpisodes,
                hitWidth = hitSize,
                hitHeight = hitSize
            ) {
                Icon(
                    imageVector = Icons.AutoMirrored.Outlined.PlaylistPlay,
                    contentDescription = stringResource(R.string.player_episodes),
                    modifier = Modifier.size(iconSize + 2.dp)
                )
            }
        }
        CapsuleActionButton(
            onClick = onShowAudioTrackSelection,
            hitWidth = hitSize,
            hitHeight = hitSize
        ) {
            Icon(
                imageVector = Icons.Rounded.GraphicEq,
                contentDescription = stringResource(R.string.player_dialog_audio_title),
                modifier = Modifier.size(iconSize)
            )
        }
        CapsuleActionButton(
            onClick = onShowSubtitleTrackSelection,
            hitWidth = hitSize,
            hitHeight = hitSize
        ) {
            Icon(
                imageVector = Icons.Outlined.Subtitles,
                contentDescription = stringResource(R.string.player_dialog_subtitles_title),
                modifier = Modifier.size(iconSize)
            )
        }
    }
}

private fun seekBackwardIcon(seconds: Int): ImageVector = when (seconds) {
    5 -> Icons.Rounded.Replay5
    10 -> Icons.Rounded.Replay10
    30 -> Icons.Rounded.Replay30
    else -> Icons.Rounded.FastRewind
}

private fun seekForwardIcon(seconds: Int): ImageVector = when (seconds) {
    5 -> Icons.Rounded.Forward5
    10 -> Icons.Rounded.Forward10
    30 -> Icons.Rounded.Forward30
    else -> Icons.Rounded.FastForward
}

/** 进度条左侧当前时间（独立子组合，刷新时只重组这一段文字）。 */
@Composable
private fun PlaybackCurrentTimeLabel(
    positionMs: () -> Long,
    duration: Long,
    scrubProgress: () -> Float?
) {
    val displayedPosition = scrubProgress()
        ?.takeIf { duration > 0L }
        ?.let { (duration * it).toLong() }
        ?: positionMs()
    Text(
        text = formatTime(displayedPosition.coerceAtLeast(0L)),
        style = MaterialTheme.typography.labelMedium.merge(TabularNumbers).copy(
            fontSize = 12.sp,
            fontWeight = FontWeight.Medium,
            shadow = OverlayTextShadow
        ),
        color = OverlayContent.copy(alpha = 0.92f),
        maxLines = 1
    )
}

/** 进度条右侧总时长 / 剩余时长：点按在两种显示间切换。 */
@Composable
private fun PlaybackDurationLabel(
    positionMs: () -> Long,
    duration: Long,
    scrubProgress: () -> Float?,
    showRemaining: Boolean,
    onToggleMode: () -> Unit
) {
    val displayedPosition = scrubProgress()
        ?.takeIf { duration > 0L }
        ?.let { (duration * it).toLong() }
        ?: positionMs()
    val label = when {
        duration <= 0L -> "--:--"
        showRemaining -> "-" + formatTime((duration - displayedPosition).coerceAtLeast(0L))
        else -> formatTime(duration)
    }
    Text(
        text = label,
        style = MaterialTheme.typography.labelMedium.merge(TabularNumbers).copy(
            fontSize = 12.sp,
            fontWeight = FontWeight.Medium,
            shadow = OverlayTextShadow
        ),
        color = OverlayContent.copy(alpha = 0.74f),
        maxLines = 1,
        modifier = Modifier
            .clip(RoundedCornerShape(6.dp))
            .clickable(onClick = onToggleMode)
            .padding(vertical = 4.dp, horizontal = 2.dp)
    )
}

@Composable
private fun OverlayMenu(
    expanded: Boolean,
    onDismissRequest: () -> Unit,
    content: @Composable () -> Unit
) {
    DropdownMenu(
        expanded = expanded,
        onDismissRequest = onDismissRequest,
        shape = RoundedCornerShape(16.dp),
        containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
    ) {
        content()
    }
}

/**
 * 浮层菜单项。[checked] 为 null 时是普通动作；非 null 时为开关/单选，选中显示勾。
 * [showChevron] 表示点击后进入二级页面。
 */
@Composable
private fun OverlayMenuItem(
    text: String,
    icon: ImageVector?,
    onClick: () -> Unit,
    checked: Boolean? = null,
    trailingText: String? = null,
    showChevron: Boolean = false
) {
    DropdownMenuItem(
        text = { Text(text, style = MaterialTheme.typography.bodyLarge) },
        onClick = onClick,
        leadingIcon = icon?.let { { Icon(it, contentDescription = null) } },
        trailingIcon = when {
            checked == true -> {
                { Icon(Icons.Rounded.Check, contentDescription = null) }
            }
            trailingText != null || showChevron -> {
                {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        trailingText?.let {
                            Text(
                                text = it,
                                style = MaterialTheme.typography.labelLarge,
                                color = MaterialTheme.colorScheme.primary
                            )
                        }
                        if (showChevron) {
                            Icon(
                                imageVector = Icons.Rounded.ChevronRight,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                    }
                }
            }
            else -> null
        },
        modifier = Modifier.widthIn(min = 220.dp)
    )
}

/**
 * 圆形暗场按钮（返回按钮等）：采用 MD3 Expressive 按压形变（圆形收成圆角方形并轻缩放），
 * 与胶囊容器共享同一暗场表面与细描边。
 */
@Composable
private fun OverlayCircleButton(
    onClick: () -> Unit,
    size: Dp,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    restingCornerRadius: Dp = size / 2,
    content: @Composable () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val motion = MaterialTheme.velaMotion
    val scale = animateFloatAsState(
        targetValue = if (pressed) 0.9f else 1f,
        animationSpec = motion.fastSpatialSpec(),
        label = "overlayButtonScale"
    )
    val cornerRadius by animateDpAsState(
        targetValue = if (pressed) size * 0.28f else restingCornerRadius,
        animationSpec = motion.fastSpatialSpec(),
        label = "overlayButtonCorner"
    )
    val shape = RoundedCornerShape(cornerRadius)
    Surface(
        onClick = onClick,
        enabled = enabled,
        shape = shape,
        color = OverlayCapsuleFill,
        contentColor = if (enabled) OverlayContent else OverlayContentDisabled,
        border = BorderStroke(0.75.dp, OverlayCapsuleStroke),
        interactionSource = interactionSource,
        modifier = modifier
            .size(size)
            .graphicsLayer {
                scaleX = scale.value
                scaleY = scale.value
            }
    ) {
        Box(contentAlignment = Alignment.Center) {
            content()
        }
    }
}

/**
 * Vela × MD3 Expressive 进度条：
 * - 保留 Android MD3 Expressive 标志性流动波浪已播轨（暂停或拖动时平滑收直）；
 * - 融合 Vela 品牌蓝渐变已播段、章节分段底轨、银白已缓冲区间、片头/片尾高亮圆点标记与预缓冲信标；
 * - 拖动时轨道平滑加粗、竖向圆角手柄拉长并亮起主题微光，上方浮出缩略图预览卡。
 *
 * [progress] / [bufferedProgress] 只在绘制阶段读取，进度刷新只触发重绘、不触发重组。
 */
@Composable
private fun WavySeekBar(
    progress: () -> Float,
    bufferedProgress: () -> Float,
    bufferedRanges: () -> List<LongRange>,
    pendingSeekTargetMs: () -> Long?,
    duration: Long,
    chapterMarkers: List<ChapterMarker>,
    segmentMarkersMs: List<Long>,
    previewFrame: Bitmap?,
    expectThumbnail: Boolean,
    previewLoading: Boolean,
    accent: Color,
    accentDeep: Color,
    animateWave: Boolean,
    onSeek: (Float) -> Unit,
    onScrubProgressChange: (Float?) -> Unit,
    onScrubPreviewProgressChange: (Float?) -> Unit,
    modifier: Modifier = Modifier
) {
    var scrubProgress by remember { mutableFloatStateOf(0f) }
    var dragActive by remember { mutableStateOf(false) }
    var widthPx by remember { mutableIntStateOf(0) }
    var anchorProgress by remember { mutableFloatStateOf(0f) }
    val density = LocalDensity.current
    val motion = MaterialTheme.velaMotion
    val trackThickness = animateDpAsState(
        targetValue = if (dragActive) 6.5.dp else 4.dp,
        animationSpec = motion.fastSpatialSpec(),
        label = "seekTrackThickness"
    )
    val handleHeight = animateDpAsState(
        targetValue = if (dragActive) 24.dp else 16.dp,
        animationSpec = motion.fastSpatialSpec(),
        label = "seekHandleHeight"
    )
    val waveActive = animateWave && !dragActive
    val amplitude = animateDpAsState(
        targetValue = if (waveActive) 2.6.dp else 0.dp,
        animationSpec = motion.defaultSpatialSpec(),
        label = "seekWaveAmplitude"
    )
    // 相位只在绘制阶段读取：波浪流动只重绘进度条，不重组任何 composable。
    val phase = remember { mutableFloatStateOf(0f) }
    LaunchedEffect(waveActive) {
        if (!waveActive) return@LaunchedEffect
        var lastFrame = withFrameNanos { it }
        while (true) {
            withFrameNanos { now ->
                val deltaSeconds = (now - lastFrame) / 1_000_000_000f
                lastFrame = now
                phase.floatValue = (phase.floatValue + deltaSeconds * WavePhaseRadiansPerSecond) % (2f * PI.toFloat())
            }
        }
    }
    val chapterFractions = remember(chapterMarkers, duration) {
        if (duration > 0L) chapterMarkers.map { it.positionMs.toFloat() / duration }.sorted() else emptyList()
    }
    val segmentFractions = remember(segmentMarkersMs, duration) {
        if (duration > 0L) {
            segmentMarkersMs
                .filter { it > 0L && it < duration }
                .map { it.toFloat() / duration }
                .distinct()
                .sorted()
        } else {
            emptyList()
        }
    }
    val wavePath = remember { Path() }
    val previewWidthPx = with(density) { ScrubPreviewWidth.roundToPx() }
    val hasPreviewSlot = previewFrame != null || expectThumbnail
    val previewYOffsetPx = with(density) {
        (if (hasPreviewSlot) (-168).dp else (-66).dp).roundToPx()
    }
    val renderedProgress: () -> Float = {
        if (dragActive) scrubProgress.coerceIn(0f, 1f) else progress().coerceIn(0f, 1f)
    }

    Box(
        modifier = modifier
            .height(PROGRESS_BAR_HIT_HEIGHT_DP.dp)
            .onSizeChanged { widthPx = it.width }
            .pointerInteropFilter { event ->
                if (widthPx <= 0) return@pointerInteropFilter false

                val newProgress = (event.x / widthPx.toFloat()).coerceIn(0f, 1f)
                when (event.actionMasked) {
                    MotionEvent.ACTION_DOWN -> {
                        dragActive = true
                        anchorProgress = progress().coerceIn(0f, 1f)
                        scrubProgress = newProgress
                        onScrubProgressChange(scrubProgress)
                        onScrubPreviewProgressChange(scrubProgress)
                        true
                    }
                    MotionEvent.ACTION_MOVE -> {
                        scrubProgress = newProgress
                        onScrubProgressChange(scrubProgress)
                        onScrubPreviewProgressChange(scrubProgress)
                        true
                    }
                    MotionEvent.ACTION_UP -> {
                        scrubProgress = newProgress
                        dragActive = false
                        onSeek(scrubProgress)
                        onScrubProgressChange(null)
                        onScrubPreviewProgressChange(null)
                        true
                    }
                    MotionEvent.ACTION_CANCEL -> {
                        dragActive = false
                        onScrubProgressChange(null)
                        onScrubPreviewProgressChange(null)
                        true
                    }
                    else -> false
                }
            },
        contentAlignment = Alignment.Center
    ) {
        Canvas(modifier = Modifier.fillMaxSize()) {
            val targetProgress = pendingSeekTargetMs()?.takeIf { duration > 0L }?.let {
                (it.toFloat() / duration.toFloat()).coerceIn(0f, 1f)
            }
            val rangeFractions = if (duration > 0L) {
                bufferedRanges().map { range ->
                    val s = (range.first.toFloat() / duration.toFloat()).coerceIn(0f, 1f)
                    val e = (range.last.toFloat() / duration.toFloat()).coerceIn(s, 1f)
                    s to e
                }
            } else {
                emptyList()
            }
            drawWavyTrack(
                progress = renderedProgress(),
                bufferedProgress = bufferedProgress(),
                bufferedRangeFractions = rangeFractions,
                pendingTargetProgress = targetProgress,
                chapterFractions = chapterFractions,
                segmentFractions = segmentFractions,
                trackThicknessPx = trackThickness.value.toPx(),
                handleHeightPx = handleHeight.value.toPx(),
                amplitudePx = amplitude.value.toPx(),
                phase = phase.floatValue,
                dragging = dragActive,
                accent = accent,
                accentDeep = accentDeep,
                path = wavePath
            )
        }

        AnimatedVisibility(
            visible = dragActive && duration > 0L && widthPx > 0,
            modifier = Modifier
                .align(Alignment.TopStart)
                .wrapContentSize(unbounded = true)
                .zIndex(1f)
                .offset {
                    val thumbCenterX = (widthPx * renderedProgress()).roundToInt()
                    val maxPreviewX = (widthPx - previewWidthPx).coerceAtLeast(0)
                    IntOffset(
                        x = (thumbCenterX - previewWidthPx / 2).coerceIn(0, maxPreviewX),
                        y = previewYOffsetPx
                    )
                },
            enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = 0.92f),
            exit = fadeOut(motion.fastEffectsSpec())
        ) {
            val targetMs = (duration * scrubProgress.coerceIn(0f, 1f)).toLong()
            val deltaMs = targetMs - (duration * anchorProgress.coerceIn(0f, 1f)).toLong()
            val chapterLabel = chapterMarkers
                .lastOrNull { it.positionMs <= targetMs }
                ?.label
                ?.takeIf { it.isNotBlank() }
            ScrubPreviewCard(
                frame = previewFrame,
                expectThumbnail = expectThumbnail,
                isLoading = previewLoading,
                time = formatTime(targetMs),
                delta = formatSignedOffset(deltaMs),
                chapterLabel = chapterLabel,
                accent = accent,
                cardWidth = ScrubPreviewWidth
            )
        }
    }
}

/** 波浪流动速度：每秒推进的相位（弧度），约 1.6 秒流过一个波长。 */
private const val WavePhaseRadiansPerSecond = (2 * PI / 1.6).toFloat()

private val TrackHandle = Color.White
private val TrackBuffered = Color.White.copy(alpha = 0.50f)
private val TrackInactive = Color.White.copy(alpha = 0.22f)

private fun DrawScope.drawWavyTrack(
    progress: Float,
    bufferedProgress: Float,
    bufferedRangeFractions: List<Pair<Float, Float>>,
    pendingTargetProgress: Float?,
    chapterFractions: List<Float>,
    segmentFractions: List<Float>,
    trackThicknessPx: Float,
    handleHeightPx: Float,
    amplitudePx: Float,
    phase: Float,
    dragging: Boolean,
    accent: Color,
    accentDeep: Color,
    path: Path
) {
    val handleWidth = (if (dragging) 5.dp else 4.dp).toPx()
    val handleGap = 3.5.dp.toPx()
    val chapterGap = 4.dp.toPx()
    val minChapterSpacing = 8.dp.toPx()
    val wavelength = 28.dp.toPx()
    val start = handleWidth / 2
    val end = size.width - handleWidth / 2
    val width = (end - start).coerceAtLeast(0f)
    val centerY = size.height / 2

    val handleX = start + width * progress
    val activeEnd = handleX - handleWidth / 2 - handleGap
    val inactiveStart = handleX + handleWidth / 2 + handleGap

    val playedBrush = Brush.horizontalGradient(
        colors = listOf(accentDeep, accent),
        startX = start,
        endX = max(handleX, start + 1f)
    )

    if (activeEnd > start) {
        if (amplitudePx < 0.25f) {
            drawLine(
                brush = playedBrush,
                start = Offset(start, centerY),
                end = Offset(activeEnd, centerY),
                strokeWidth = trackThicknessPx,
                cap = StrokeCap.Round
            )
        } else {
            path.reset()
            val step = 2.dp.toPx()
            val k = 2f * PI.toFloat() / wavelength
            val rampLength = wavelength / 2
            var x = start
            path.moveTo(x, centerY)
            while (x < activeEnd) {
                x = min(x + step, activeEnd)
                val ramp = ((x - start) / rampLength).coerceIn(0f, 1f)
                path.lineTo(x, centerY + amplitudePx * ramp * sin(k * (x - start) - phase))
            }
            drawPath(
                path = path,
                brush = playedBrush,
                style = Stroke(width = trackThicknessPx, cap = StrokeCap.Round, join = StrokeJoin.Round)
            )
        }
    }

    val segments = buildList {
        var segmentStart = start
        var lastCut = Float.NEGATIVE_INFINITY
        chapterFractions.forEach { fraction ->
            if (fraction <= 0f || fraction >= 1f) return@forEach
            val x = start + width * fraction
            if (x - lastCut < minChapterSpacing || x - segmentStart < minChapterSpacing) return@forEach
            add(segmentStart to x - chapterGap / 2)
            segmentStart = x + chapterGap / 2
            lastCut = x
        }
        add(segmentStart to end)
    }

    fun drawRange(from: Float, to: Float, color: Color) {
        if (to <= from) return
        segments.forEach { (segStart, segEnd) ->
            val left = max(segStart, from)
            val right = min(segEnd, to)
            val length = right - left
            if (length < 0.5f) return@forEach
            val radius = min(trackThicknessPx, length) / 2
            drawRoundRect(
                color = color,
                topLeft = Offset(left, centerY - trackThicknessPx / 2),
                size = Size(length, trackThicknessPx),
                cornerRadius = CornerRadius(radius, radius)
            )
        }
    }

    // 1. 完整未缓冲暗轨
    drawRange(inactiveStart, end, TrackInactive)

    // 2. 叠画所有已落盘/内存缓存区间
    bufferedRangeFractions.forEach { (startFraction, endFraction) ->
        val rangeStart = max(inactiveStart, start + width * startFraction)
        val rangeEnd = min(end, start + width * endFraction)
        if (rangeEnd > rangeStart) {
            drawRange(rangeStart, rangeEnd, TrackBuffered)
        }
    }
    val bufferedX = start + width * bufferedProgress
    if (bufferedX > inactiveStart) {
        drawRange(inactiveStart, min(end, bufferedX), TrackBuffered)
    }

    // 3. Vela 标志性片头 / 片尾区段轻标记圆点
    if (segmentFractions.isNotEmpty() && width > 0f) {
        val dotRadius = (if (dragging) 3.4.dp else 2.5.dp).toPx()
        segmentFractions.forEach { fraction ->
            val x = (start + width * fraction).coerceIn(start + dotRadius, end - dotRadius)
            drawCircle(
                color = Color.White.copy(alpha = 0.92f),
                radius = dotRadius,
                center = Offset(x, centerY)
            )
        }
    }

    // 4. 后台预缓冲跳转目标位置信标
    pendingTargetProgress?.let { targetFraction ->
        val targetX = start + width * targetFraction
        drawCircle(
            color = accent.copy(alpha = 0.38f),
            radius = trackThicknessPx * 1.35f,
            center = Offset(targetX, centerY)
        )
        drawCircle(
            color = Color.White,
            radius = trackThicknessPx * 0.68f,
            center = Offset(targetX, centerY)
        )
    }

    // 5. MD3 Expressive 竖向圆角手柄 + 拖动品牌光晕
    if (dragging) {
        val haloWidth = handleWidth + 10.dp.toPx()
        val haloHeight = handleHeightPx + 8.dp.toPx()
        drawRoundRect(
            color = accent.copy(alpha = 0.30f),
            topLeft = Offset(handleX - haloWidth / 2, centerY - haloHeight / 2),
            size = Size(haloWidth, haloHeight),
            cornerRadius = CornerRadius(haloWidth / 2, haloWidth / 2)
        )
    }
    drawRoundRect(
        color = TrackHandle,
        topLeft = Offset(handleX - handleWidth / 2, centerY - handleHeightPx / 2),
        size = Size(handleWidth, handleHeightPx),
        cornerRadius = CornerRadius(handleWidth / 2, handleWidth / 2)
    )
}

/**
 * 把服务端的 `S1:E18 - 标题` 整理成 `S1E18 · 标题` 这样的单行标题；不是剧集格式时返回 null。
 */
@Composable
private fun episodeHeadline(seasonEpisodeLabel: String?): String? {
    val label = seasonEpisodeLabel?.trim()?.takeIf { it.isNotEmpty() } ?: return null
    val separator = label.indexOf(" - ")
    val code = (if (separator >= 0) label.substring(0, separator) else label).replace(":E", "E")
    val name = if (separator >= 0) label.substring(separator + 3).trim() else ""
    return if (name.isEmpty()) code else stringResource(R.string.player_episode_headline, code, name)
}

/**
 * 把拖动偏移格式化成带符号的时间。
 */
internal fun formatSignedOffset(deltaMs: Long): String {
    val sign = if (deltaMs < 0) "-" else "+"
    return sign + formatTime(abs(deltaMs))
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

private fun formatPlaybackSpeed(speed: Float): String {
    val hundredths = (speed * 100f).roundToInt()
    return when {
        hundredths % 100 == 0 -> "${hundredths / 100}×"
        hundredths % 10 == 0 -> String.format(Locale.US, "%.1f×", speed)
        else -> String.format(Locale.US, "%.2f×", speed)
    }
}

private fun osdHdrLabel(format: String): String {
    val trimmedFormat = format.trim()
    return when {
        trimmedFormat.contains("dolby vision", ignoreCase = true) -> "DV"
        trimmedFormat.contains("hdr10+", ignoreCase = true) -> "HDR10+"
        trimmedFormat.contains("hdr10", ignoreCase = true) -> "HDR10"
        trimmedFormat.contains("hlg", ignoreCase = true) -> "HLG"
        trimmedFormat.equals("hdr", ignoreCase = true) -> "HDR"
        else -> ""
    }
}

@Preview(
    name = "Controls - Landscape",
    showBackground = true,
    widthDp = 800,
    heightDp = 380,
    backgroundColor = 0xFF1B2433
)
@Composable
private fun ControlsOverlayPreviewLandscape() {
    ControlsOverlay(
        title = "我猜到开头 却猜不到结局",
        seriesName = "爱情公寓",
        seasonEpisodeLabel = "S02:E01 - 我猜到开头 却猜不到结局",
        chapterMarkers = listOf(
            ChapterMarker(positionMs = 90_000L, label = "片头"),
            ChapterMarker(positionMs = 600_000L, label = "第二幕"),
            ChapterMarker(positionMs = 1_200_000L, label = "片尾")
        ),
        segmentMarkersMs = listOf(90_000L, 180_000L, 1_200_000L),
        isPlaying = true,
        positionMs = { 1_010_000L },
        bufferedMs = { 1_100_000L },
        duration = 1_295_000L,
        isHdrEnabled = true,
        hdrFormat = "Dolby Vision",
        hardwareDecodingLabel = "HW+",
        onScreenshot = {},
        onBackClick = { },
        onPlayPause = { },
        onSeek = { },
        canPlayPreviousEpisode = true,
        canPlayNextEpisode = true,
        skipActionLabel = "跳过片头"
    )
}

@Preview(
    name = "Controls - Portrait",
    showBackground = true,
    widthDp = 400,
    heightDp = 860,
    backgroundColor = 0xFF1B2433
)
@Composable
private fun ControlsOverlayPreviewPortrait() {
    ControlsOverlay(
        title = "我猜到开头 却猜不到结局",
        seriesName = "爱情公寓",
        seasonEpisodeLabel = "S02:E01 - 我猜到开头 却猜不到结局",
        isPlaying = false,
        positionMs = { 3_600_000L },
        duration = 8_880_000L,
        onBackClick = { },
        onPlayPause = { },
        onSeek = { },
        canPlayPreviousEpisode = true,
        canPlayNextEpisode = true,
        playbackSpeed = 1.5f
    )
}
