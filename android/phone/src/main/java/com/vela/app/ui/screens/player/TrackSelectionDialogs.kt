package com.vela.app.ui.screens.player

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.LocalIndication
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.FormatSize
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.vela.app.player.vr.VrLayout
import com.vela.app.player.vr.VrLayoutParser
import com.vela.app.player.vr.VrProjection
import com.vela.app.player.vr.VrStereo
import com.vela.data.model.AudioTranscodeMode
import com.vela.player.core.AudioTrackInfo
import com.vela.player.core.SubtitleTrackInfo
import com.vela.player.core.TrackDetails
import com.vela.player.preferences.PlayerPreferences
import com.vela.shared.R
import com.vela.shared.ui.components.common.velaPressScale
import com.vela.shared.ui.theme.velaMotion
import kotlinx.coroutines.launch

@Composable
fun AudioTrackSelectionDialog(
    isVisible: Boolean,
    audioTracks: List<AudioTrackInfo>,
    currentAudioTrack: AudioTrackInfo?,
    onTrackSelected: (String) -> Unit,
    onDismiss: () -> Unit
) {
    if (!isVisible) return

    val muteLabel = stringResource(R.string.player_audio_mute)
    TrackSelectionDialog(
        title = stringResource(R.string.player_dialog_audio_title),
        helperText = stringResource(R.string.player_dialog_audio_summary),
        tracks = audioTracks,
        currentTrack = currentAudioTrack,
        onTrackSelected = onTrackSelected,
        onDismiss = onDismiss,
        trackKey = { track -> track.id },
        isTrackSelected = { track, selected -> track.id == selected?.id },
        trackDisplayInfo = { track ->
            if (TrackDetails.isMutedAudio(track)) {
                TrackDisplayInfo(
                    title = muteLabel,
                    subtitle = "",
                    description = ""
                )
            } else {
                val lines = TrackDetails.audioDialogLines(track)
                TrackDisplayInfo(
                    title = lines.first,
                    subtitle = lines.second,
                    description = lines.third
                )
            }
        }
    )
}

@Composable
fun SubtitleTrackSelectionDialog(
    isVisible: Boolean,
    subtitleTracks: List<SubtitleTrackInfo>,
    currentSubtitleTrack: SubtitleTrackInfo?,
    onTrackSelected: (String) -> Unit,
    onDismiss: () -> Unit,
    onAddLocalSubtitle: (() -> Unit)? = null,
    onShowSubtitleStyle: (() -> Unit)? = null,
    onShowSubtitleDelay: (() -> Unit)? = null
) {
    if (!isVisible) return

    // 字幕工具原先只藏在字幕按钮的长按菜单里，这里在面板顶部直接给出入口。
    val actions = listOfNotNull(
        onAddLocalSubtitle?.let {
            PanelAction(stringResource(R.string.player_subtitle_add_local), Icons.Rounded.Add, it)
        },
        onShowSubtitleStyle?.let {
            PanelAction(stringResource(R.string.player_subtitle_scale_position), Icons.Rounded.FormatSize, it)
        },
        onShowSubtitleDelay?.let {
            PanelAction(stringResource(R.string.player_subtitle_time_offset), Icons.Rounded.Schedule, it)
        }
    )
    val offLabel = stringResource(R.string.player_subtitle_off)
    TrackSelectionDialog(
        actions = actions,
        title = stringResource(R.string.player_dialog_subtitles_title),
        helperText = stringResource(R.string.player_dialog_subtitles_summary),
        tracks = subtitleTracks,
        currentTrack = currentSubtitleTrack,
        onTrackSelected = onTrackSelected,
        onDismiss = onDismiss,
        trackKey = { track -> track.id },
        isTrackSelected = { track, selected -> track.id == selected?.id },
        trackDisplayInfo = { track ->
            if (TrackDetails.isSubtitleOff(track)) {
                TrackDisplayInfo(
                    title = offLabel,
                    subtitle = "",
                    description = ""
                )
            } else {
                val lines = TrackDetails.subtitleDialogLines(track)
                TrackDisplayInfo(
                    title = lines.first,
                    subtitle = lines.second,
                    description = lines.third
                )
            }
        }
    )
}

@Composable
fun VrProjectionSelectionDialog(
    isVisible: Boolean,
    currentProjectionId: String?,
    onProjectionSelected: (String) -> Unit,
    onDismiss: () -> Unit
) {
    if (!isVisible) return

    val options = VrLayoutParser.manualOptions().map { layout ->
        VrProjectionOption(
            id = layout.id,
            label = vrLayoutLabel(layout)
        )
    }
    val selected = options.firstOrNull { it.id == currentProjectionId } ?: options.first()

    TrackSelectionDialog(
        title = stringResource(R.string.player_vr_projection_title),
        helperText = stringResource(R.string.player_vr_projection_summary),
        tracks = options,
        currentTrack = selected,
        onTrackSelected = onProjectionSelected,
        onDismiss = onDismiss,
        trackKey = { option -> option.id },
        isTrackSelected = { option, current -> option.id == current?.id },
        trackDisplayInfo = { option ->
            TrackDisplayInfo(
                title = option.label,
                subtitle = "",
                description = ""
            )
        }
    )
}

@Composable
private fun vrLayoutLabel(layout: VrLayout): String {
    return when (layout.projection) {
        VrProjection.HalfEquirect -> when (layout.stereo) {
            VrStereo.SideBySide -> stringResource(R.string.player_vr_layout_180_sbs)
            VrStereo.TopBottom -> stringResource(R.string.player_vr_layout_180_tb)
            VrStereo.Mono -> stringResource(R.string.player_vr_layout_180_mono)
        }
        VrProjection.Equirect -> when (layout.stereo) {
            VrStereo.SideBySide -> stringResource(R.string.player_vr_layout_360_sbs)
            VrStereo.TopBottom -> stringResource(R.string.player_vr_layout_360_tb)
            VrStereo.Mono -> stringResource(R.string.player_vr_layout_360_mono)
        }
        VrProjection.Fisheye -> when (layout.inputFov) {
            200 -> stringResource(R.string.player_vr_layout_fisheye_200_sbs)
            220 -> stringResource(R.string.player_vr_layout_fisheye_220_sbs)
            else -> stringResource(R.string.player_vr_layout_fisheye_190_sbs)
        }
    }
}

@Composable
fun StreamingQualitySelectionDialog(
    isVisible: Boolean,
    qualityOptions: List<String>,
    currentQuality: String,
    onQualitySelected: (String) -> Unit,
    onDismiss: () -> Unit
) {
    if (!isVisible) return

    val options = qualityOptions.map { quality ->
        val parsed = splitStreamingQualityLabel(quality)
        StreamingQualityOption(
            id = quality,
            label = parsed.first,
            trailing = parsed.second,
            description = if (quality.equals(PlayerPreferences.STREAMING_QUALITY_ORIGINAL, ignoreCase = true)) {
                stringResource(R.string.player_dialog_streaming_quality_original_summary)
            } else {
                ""
            }
        )
    }
    val selectedOption = options.firstOrNull { it.id == currentQuality }

    TrackSelectionDialog(
        title = stringResource(R.string.player_dialog_streaming_quality_title),
        helperText = stringResource(R.string.player_dialog_streaming_quality_summary),
        tracks = options,
        currentTrack = selectedOption,
        onTrackSelected = onQualitySelected,
        onDismiss = onDismiss,
        trackKey = { option -> option.id },
        isTrackSelected = { option, selected -> option.id == selected?.id },
        groupKey = { option -> option.label },
        trackDisplayInfo = { option ->
            TrackDisplayInfo(
                title = option.label,
                subtitle = option.description,
                description = "",
                trailingBadge = option.trailing
            )
        }
    )
}

@Composable
fun AudioTranscodingModeDialog(
    isVisible: Boolean,
    currentMode: AudioTranscodeMode,
    onModeSelected: (AudioTranscodeMode) -> Unit,
    onDismiss: () -> Unit
) {
    if (!isVisible) return

    val options = AudioTranscodeMode.entries.map { mode ->
        AudioTranscodingModeOption(
            id = mode.preferenceValue,
            mode = mode,
            label = mode.displayName,
            description = when (mode) {
                AudioTranscodeMode.AUTO -> stringResource(R.string.player_dialog_audio_mode_auto_summary)
                AudioTranscodeMode.STEREO -> stringResource(R.string.player_dialog_audio_mode_stereo_summary)
                AudioTranscodeMode.SURROUND_5_1 -> stringResource(R.string.player_dialog_audio_mode_surround_summary)
                AudioTranscodeMode.PASSTHROUGH -> stringResource(R.string.player_dialog_audio_mode_passthrough_summary)
            },
            channelSummary = when (mode.maxAudioChannels) {
                "2" -> stringResource(R.string.player_dialog_audio_mode_channels_2)
                "6" -> stringResource(R.string.player_dialog_audio_mode_channels_6)
                "8" -> stringResource(R.string.player_dialog_audio_mode_channels_8)
                else -> ""
            }
        )
    }
    val selectedOption = options.firstOrNull { it.mode == currentMode }

    TrackSelectionDialog(
        title = stringResource(R.string.player_dialog_audio_transcoding_title),
        helperText = stringResource(R.string.player_dialog_audio_transcoding_summary),
        tracks = options,
        currentTrack = selectedOption,
        onTrackSelected = { selectedId ->
            options.firstOrNull { it.id == selectedId }?.mode?.let(onModeSelected)
        },
        onDismiss = onDismiss,
        trackKey = { option -> option.id },
        isTrackSelected = { option, selected -> option.id == selected?.id },
        trackDisplayInfo = { option ->
            TrackDisplayInfo(
                title = option.label,
                subtitle = option.description,
                description = "",
                trailingBadge = option.channelSummary
            )
        }
    )
}

/**
 * 播放器内所有“单选列表”面板的统一外观：MD3 Expressive 分段列表 + Material You 动态语义色阶。
 *
 * 横屏从右侧浮层滑入，竖屏从底部升起并带顶部拖拽把手与下滑关闭手势；
 * 保留自定义沉浸 `Dialog` 宿主以防全屏播放时系统栏闪烁。
 * 通过 tonal surface 层级与柔和圆角形变区分未选/选中态，不再叠加多余描边。
 */
@Composable
private fun <T> TrackSelectionDialog(
    title: String,
    helperText: String,
    tracks: List<T>,
    currentTrack: T?,
    onTrackSelected: (String) -> Unit,
    onDismiss: () -> Unit,
    trackKey: (T) -> String,
    isTrackSelected: (T, T?) -> Boolean,
    trackDisplayInfo: (T) -> TrackDisplayInfo,
    groupKey: ((T) -> String)? = null,
    actions: List<PanelAction> = emptyList()
) where T : Any {
    val colorScheme = MaterialTheme.colorScheme
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(
            usePlatformDefaultWidth = false,
            decorFitsSystemWindows = false
        )
    ) {
        HideSystemBarsForDialogWindow()

        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.48f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = onDismiss
                )
        ) {
            val isLandscape = maxWidth > maxHeight
            val motion = MaterialTheme.velaMotion
            val density = LocalDensity.current
            val scope = rememberCoroutineScope()
            val dismissThresholdPx = with(density) { 72.dp.toPx() }
            val dragOffsetY = remember { Animatable(0f) }
            val visibleState = remember { MutableTransitionState(false) }.apply { targetState = true }
            val listState = rememberLazyListState()
            val selectedIndex = remember(tracks, currentTrack) {
                tracks.indexOfFirst { isTrackSelected(it, currentTrack) }
            }
            LaunchedEffect(selectedIndex, tracks.size) {
                if (selectedIndex > 2) {
                    listState.scrollToItem((selectedIndex - 2).coerceAtLeast(0))
                }
            }

            val panelModifier = if (isLandscape) {
                Modifier
                    .align(Alignment.CenterEnd)
                    .fillMaxHeight()
                    .width(PanelWidth)
                    .padding(PanelInset)
            } else {
                Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .heightIn(max = maxHeight * 0.66f)
                    .graphicsLayer { translationY = dragOffsetY.value }
            }
            val panelShape = if (isLandscape) {
                RoundedCornerShape(28.dp)
            } else {
                RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp)
            }
            val panelBorder = if (isLandscape) {
                BorderStroke(1.dp, colorScheme.outlineVariant.copy(alpha = 0.28f))
            } else {
                null
            }

            AnimatedVisibility(
                visibleState = visibleState,
                modifier = panelModifier,
                enter = fadeIn(motion.defaultEffectsSpec()) + if (isLandscape) {
                    slideInHorizontally(motion.defaultSpatialSpec()) { it / 3 }
                } else {
                    slideInVertically(motion.defaultSpatialSpec()) { it / 3 }
                }
            ) {
                Surface(
                    shape = panelShape,
                    color = colorScheme.surfaceContainerLow,
                    contentColor = colorScheme.onSurface,
                    border = panelBorder,
                    shadowElevation = if (isLandscape) 16.dp else 12.dp,
                    modifier = Modifier
                        // 吞掉面板内部点击，避免穿透到背景触发关闭。
                        .clickable(
                            interactionSource = remember { MutableInteractionSource() },
                            indication = null,
                            onClick = {}
                        )
                ) {
                    Column(
                        modifier = if (isLandscape) {
                            Modifier.fillMaxHeight()
                        } else {
                            Modifier.navigationBarsPadding()
                        }
                    ) {
                        val headerDragModifier = if (!isLandscape) {
                            Modifier.pointerInput(onDismiss) {
                                detectVerticalDragGestures(
                                    onVerticalDrag = { _, dragAmount ->
                                        val next = (dragOffsetY.value + dragAmount).coerceAtLeast(0f)
                                        scope.launch { dragOffsetY.snapTo(next) }
                                    },
                                    onDragEnd = {
                                        if (dragOffsetY.value >= dismissThresholdPx) {
                                            onDismiss()
                                        } else {
                                            scope.launch {
                                                dragOffsetY.animateTo(0f, motion.fastSpatialSpec())
                                            }
                                        }
                                    },
                                    onDragCancel = {
                                        scope.launch {
                                            dragOffsetY.animateTo(0f, motion.fastSpatialSpec())
                                        }
                                    }
                                )
                            }
                        } else {
                            Modifier
                        }

                        Column(modifier = headerDragModifier) {
                            if (!isLandscape) {
                                SheetDragHandle()
                            }
                            PanelHeader(
                                title = title,
                                helperText = helperText,
                                isLandscape = isLandscape,
                                onClose = onDismiss
                            )
                        }

                        if (actions.isNotEmpty()) {
                            PanelActions(actions = actions)
                        }
                        if (tracks.isEmpty()) {
                            EmptyState()
                        } else {
                            LazyColumn(
                                state = listState,
                                contentPadding = PaddingValues(
                                    start = 16.dp,
                                    end = 16.dp,
                                    top = 2.dp,
                                    bottom = 20.dp
                                ),
                                verticalArrangement = Arrangement.spacedBy(2.dp)
                            ) {
                                itemsIndexed(
                                    items = tracks,
                                    key = { _, track -> trackKey(track) }
                                ) { index, track ->
                                    val displayInfo = trackDisplayInfo(track)
                                    val trackId = trackKey(track)
                                    val currentGroup = groupKey?.invoke(track)
                                    val prevGroup = if (index > 0) groupKey?.invoke(tracks[index - 1]) else null
                                    val nextGroup = if (index < tracks.lastIndex) groupKey?.invoke(tracks[index + 1]) else null
                                    val isGroupStart = index == 0 || (groupKey != null && currentGroup != prevGroup)
                                    val isGroupEnd = index == tracks.lastIndex || (groupKey != null && currentGroup != nextGroup)
                                    val hasGroupGapAbove = index > 0 && isGroupStart
                                    ExpressiveGroupedTrackRow(
                                        title = displayInfo.title,
                                        subtitle = displayInfo.subtitle,
                                        description = displayInfo.description,
                                        trailingBadge = displayInfo.trailingBadge,
                                        isGroupStart = isGroupStart,
                                        isGroupEnd = isGroupEnd,
                                        hasGroupGapAbove = hasGroupGapAbove,
                                        isSelected = isTrackSelected(track, currentTrack),
                                        onSelected = { onTrackSelected(trackId) }
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

private val PanelWidth = 368.dp
private val PanelInset = 12.dp

/** 面板顶部的快捷操作，例如字幕面板里的“添加本地字幕”。 */
internal data class PanelAction(
    val label: String,
    val icon: ImageVector,
    val onClick: () -> Unit
)

@Composable
private fun SheetDragHandle() {
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = 12.dp, bottom = 4.dp),
        contentAlignment = Alignment.Center
    ) {
        Box(
            modifier = Modifier
                .width(32.dp)
                .height(4.dp)
                .clip(CircleShape)
                .background(MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.40f))
        )
    }
}

@Composable
private fun HideSystemBarsForDialogWindow() {
    val view = LocalView.current
    DisposableEffect(view) {
        val window = (view.parent as? DialogWindowProvider)?.window
        window?.let { dialogWindow ->
            val controller = WindowCompat.getInsetsController(dialogWindow, dialogWindow.decorView)
            controller.hide(WindowInsetsCompat.Type.systemBars())
            controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
        onDispose { }
    }
}

@Composable
private fun PanelHeader(
    title: String,
    helperText: String,
    isLandscape: Boolean,
    onClose: () -> Unit
) {
    val colorScheme = MaterialTheme.colorScheme
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(
                start = 20.dp,
                end = if (isLandscape) 16.dp else 20.dp,
                top = if (isLandscape) 16.dp else 6.dp,
                bottom = 14.dp
            ),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Column(
            modifier = Modifier.weight(1f),
            verticalArrangement = Arrangement.spacedBy(2.dp)
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
                color = colorScheme.onSurface,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            if (helperText.isNotBlank()) {
                Text(
                    text = helperText,
                    style = MaterialTheme.typography.bodySmall,
                    color = colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
        if (isLandscape) {
            val closeInteraction = remember { MutableInteractionSource() }
            Surface(
                onClick = onClose,
                interactionSource = closeInteraction,
                shape = CircleShape,
                color = colorScheme.surfaceContainerHigh,
                contentColor = colorScheme.onSurfaceVariant,
                modifier = Modifier
                    .size(32.dp)
                    .velaPressScale(closeInteraction, pressedScale = 0.90f)
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Icon(
                        imageVector = Icons.Rounded.Close,
                        contentDescription = stringResource(R.string.settings_close),
                        modifier = Modifier.size(18.dp)
                    )
                }
            }
        }
    }
}

@Composable
private fun PanelActions(actions: List<PanelAction>) {
    val colorScheme = MaterialTheme.colorScheme
    LazyRow(
        contentPadding = PaddingValues(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        modifier = Modifier.padding(bottom = 12.dp)
    ) {
        items(actions, key = { it.label }) { action ->
            val interactionSource = remember { MutableInteractionSource() }
            Surface(
                onClick = action.onClick,
                interactionSource = interactionSource,
                shape = CircleShape,
                color = colorScheme.surfaceContainerHigh,
                contentColor = colorScheme.onSurface,
                modifier = Modifier
                    .heightIn(min = 36.dp)
                    .velaPressScale(interactionSource, pressedScale = 0.95f)
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 7.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Icon(
                        imageVector = action.icon,
                        contentDescription = null,
                        tint = colorScheme.primary,
                        modifier = Modifier.size(16.dp)
                    )
                    Text(
                        text = action.label,
                        style = MaterialTheme.typography.labelLarge,
                        color = colorScheme.onSurface
                    )
                }
            }
        }
    }
}

@Composable
private fun ExpressiveGroupedTrackRow(
    title: String,
    subtitle: String,
    description: String,
    trailingBadge: String,
    isGroupStart: Boolean,
    isGroupEnd: Boolean,
    hasGroupGapAbove: Boolean,
    isSelected: Boolean,
    onSelected: () -> Unit
) {
    val colorScheme = MaterialTheme.colorScheme
    val motion = MaterialTheme.velaMotion
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()

    // MD3 Expressive 分段列表：分组首尾 20dp、组内接缝统一保持 4dp（无论是否选中），避免中间项选中时接缝出现错位缺口。
    val targetTopRadius = when {
        isGroupStart -> if (pressed) 16.dp else 20.dp
        else -> if (pressed) 8.dp else 4.dp
    }
    val targetBottomRadius = when {
        isGroupEnd -> if (pressed) 16.dp else 20.dp
        else -> if (pressed) 8.dp else 4.dp
    }
    val topRadius by animateDpAsState(
        targetValue = targetTopRadius,
        animationSpec = motion.fastSpatialSpec(),
        label = "groupedRowTopRadius"
    )
    val bottomRadius by animateDpAsState(
        targetValue = targetBottomRadius,
        animationSpec = motion.fastSpatialSpec(),
        label = "groupedRowBottomRadius"
    )
    val containerColor by animateColorAsState(
        targetValue = if (isSelected) colorScheme.secondaryContainer else colorScheme.surfaceContainerHigh,
        animationSpec = motion.defaultEffectsSpec(),
        label = "groupedRowContainer"
    )

    val rowShape = RoundedCornerShape(
        topStart = topRadius,
        topEnd = topRadius,
        bottomStart = bottomRadius,
        bottomEnd = bottomRadius
    )
    val primaryText = if (isSelected) colorScheme.onSecondaryContainer else colorScheme.onSurface
    val secondaryText = if (isSelected) {
        colorScheme.onSecondaryContainer.copy(alpha = 0.78f)
    } else {
        colorScheme.onSurfaceVariant
    }
    val supporting = listOf(subtitle, description).filter { it.isNotBlank() }

    Surface(
        shape = rowShape,
        color = containerColor,
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = if (hasGroupGapAbove) 10.dp else 0.dp)
            .velaPressScale(interactionSource, pressedScale = 0.985f)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(min = 52.dp)
                .selectable(
                    selected = isSelected,
                    interactionSource = interactionSource,
                    indication = LocalIndication.current,
                    role = Role.RadioButton,
                    onClick = onSelected
                )
                .padding(horizontal = 18.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                if (title.isNotEmpty()) {
                    Text(
                        text = title,
                        style = MaterialTheme.typography.bodyLarge,
                        fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Medium,
                        color = primaryText,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
                supporting.forEach { line ->
                    Text(
                        text = line,
                        style = MaterialTheme.typography.bodySmall,
                        color = secondaryText,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
            if (trailingBadge.isNotBlank()) {
                Text(
                    text = trailingBadge,
                    style = MaterialTheme.typography.labelMedium.merge(
                        TextStyle(fontFeatureSettings = "tnum")
                    ),
                    fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Medium,
                    color = if (isSelected) colorScheme.onSecondaryContainer else colorScheme.onSurfaceVariant,
                    maxLines = 1
                )
            }
            if (isSelected) {
                Box(
                    modifier = Modifier
                        .size(22.dp)
                        .clip(CircleShape)
                        .background(colorScheme.primary),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Check,
                        contentDescription = null,
                        tint = colorScheme.onPrimary,
                        modifier = Modifier.size(14.dp)
                    )
                }
            }
        }
    }
}

/**
 * 将 `"4K (200 Mbps)"` 拆分为主标签 `"4K"` 与右侧码率标签 `"200 Mbps"`，提升画质列表扫读效率。
 */
private fun splitStreamingQualityLabel(raw: String): Pair<String, String> {
    val trimmed = raw.trim()
    val openIdx = trimmed.lastIndexOf('(')
    if (openIdx <= 0 || !trimmed.endsWith(')')) return trimmed to ""
    val head = trimmed.substring(0, openIdx).trim()
    val tail = trimmed.substring(openIdx + 1, trimmed.length - 1).trim()
    return if (head.isNotEmpty() && tail.isNotEmpty()) head to tail else trimmed to ""
}

@Composable
private fun EmptyState() {
    Text(
        text = stringResource(R.string.player_dialog_no_tracks_available),
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.padding(horizontal = 20.dp, vertical = 24.dp)
    )
}

private data class TrackDisplayInfo(
    val title: String,
    val subtitle: String,
    val description: String = "",
    val trailingBadge: String = ""
)

private data class VrProjectionOption(
    val id: String,
    val label: String
)

private data class StreamingQualityOption(
    val id: String,
    val label: String,
    val trailing: String,
    val description: String
)

private data class AudioTranscodingModeOption(
    val id: String,
    val mode: AudioTranscodeMode,
    val label: String,
    val description: String,
    val channelSummary: String
)
