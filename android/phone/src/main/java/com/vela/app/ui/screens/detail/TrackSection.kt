package com.vela.app.ui.screens.detail

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.BorderStroke
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.vela.app.ui.components.common.ApplyDialogEdgeToEdgeWindow
import com.vela.data.model.MediaStream
import com.vela.player.core.TrackDetails
import com.vela.player.core.mediaStreamDisplayTitles
import com.vela.shared.R

@Composable
internal fun TrackSection(
    isWidescreenLayout: Boolean,
    displayedSelectedVideo: String,
    videoOptions: List<String>,
    videoInlineMetaText: String?,
    selectedAudio: String,
    audioOptions: List<String>,
    selectedSubtitle: String,
    subtitleOptions: List<String>,
    onVideoOptionSelected: (String) -> Unit,
    onAudioOptionSelected: (String) -> Unit,
    onSubtitleOptionSelected: (String) -> Unit,
    modifier: Modifier = Modifier
) {
    val hasVideoSection = videoOptions.isNotEmpty()
    val hasAudioSection = audioOptions.isNotEmpty()
    val hasSubtitleSection = subtitleOptions.size > 1
    val trackFieldCount = listOf(hasVideoSection, hasAudioSection, hasSubtitleSection)
        .count { it }
    val tabletTrackFieldMaxWidth = when (trackFieldCount) {
        3 -> 230.dp
        2 -> 300.dp
        else -> 360.dp
    }

    val videoLabel = stringResource(R.string.detail_video_fallback)
    val audioLabel = stringResource(R.string.detail_audio_fallback)
    val subtitleLabel = stringResource(R.string.detail_subtitle_fallback)

    if (isWidescreenLayout) {
        if (hasVideoSection || hasAudioSection || hasSubtitleSection) {
            Row(
                modifier = modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(14.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                if (hasVideoSection) {
                    val sharesRow = hasSubtitleSection || hasAudioSection
                    TrackField(
                        modifier = if (sharesRow) {
                            Modifier.widthIn(max = tabletTrackFieldMaxWidth)
                        } else {
                            Modifier.fillMaxWidth()
                        },
                        label = videoLabel,
                        selectedOption = displayedSelectedVideo,
                        options = videoOptions,
                        inlineMetaText = videoInlineMetaText,
                        singleValueFillWidth = !sharesRow,
                        onOptionSelected = onVideoOptionSelected
                    )
                }

                if (hasAudioSection) {
                    val sharesRow = hasSubtitleSection || hasVideoSection
                    TrackField(
                        modifier = if (sharesRow) {
                            Modifier.widthIn(max = tabletTrackFieldMaxWidth)
                        } else {
                            Modifier.fillMaxWidth()
                        },
                        label = audioLabel,
                        selectedOption = selectedAudio,
                        options = audioOptions,
                        singleValueFillWidth = !sharesRow,
                        onOptionSelected = onAudioOptionSelected
                    )
                }

                if (hasSubtitleSection) {
                    val sharesRow = hasVideoSection || hasAudioSection
                    TrackField(
                        modifier = if (sharesRow) {
                            Modifier.widthIn(max = tabletTrackFieldMaxWidth)
                        } else {
                            Modifier.fillMaxWidth()
                        },
                        label = subtitleLabel,
                        selectedOption = selectedSubtitle,
                        options = subtitleOptions,
                        singleValueFillWidth = !sharesRow,
                        onOptionSelected = onSubtitleOptionSelected
                    )
                }

                Spacer(modifier = Modifier.weight(1f))
            }
        }
    } else {
        if (hasVideoSection) {
            TrackField(
                label = videoLabel,
                selectedOption = displayedSelectedVideo,
                options = videoOptions,
                inlineMetaText = videoInlineMetaText,
                onOptionSelected = onVideoOptionSelected
            )
        }

        if (hasVideoSection && hasAudioSection) {
            Spacer(modifier = Modifier.height(4.dp))
        }

        if (hasAudioSection) {
            TrackField(
                label = audioLabel,
                selectedOption = selectedAudio,
                options = audioOptions,
                onOptionSelected = onAudioOptionSelected
            )
        }

        if (hasSubtitleSection) {
            Spacer(modifier = Modifier.height(4.dp))
            TrackField(
                label = subtitleLabel,
                selectedOption = selectedSubtitle,
                options = subtitleOptions,
                onOptionSelected = onSubtitleOptionSelected
            )
        }
    }
}


@Composable
internal fun DetailInfoRow(
    label: String,
    value: String,
    fillWidth: Boolean = true
) {
    val scheme = MaterialTheme.colorScheme
    Row(
        modifier = if (fillWidth) Modifier.fillMaxWidth() else Modifier,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = "$label  ",
            fontSize = 13.sp,
            color = scheme.onSurface,
            fontWeight = FontWeight.SemiBold
        )
        Text(
            text = value,
            fontSize = 13.sp,
            color = scheme.onSurfaceVariant,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
internal fun TrackField(
    label: String,
    selectedOption: String,
    options: List<String>,
    modifier: Modifier = Modifier,
    inlineMetaText: String? = null,
    singleValueFillWidth: Boolean = true,
    onOptionSelected: (String) -> Unit
) {
    if (options.isEmpty()) return

    Box(modifier = modifier) {
        if (options.size > 1) {
            OptionSelectorRow(
                label = label,
                selectedOption = selectedOption,
                options = options,
                inlineMetaText = inlineMetaText,
                onOptionSelected = onOptionSelected
            )
        } else {
            val formattedFirst = TrackDetails.singleLineOption(localizedTrackOption(options.first()))
            val value = if (!inlineMetaText.isNullOrBlank()) {
                "$formattedFirst / $inlineMetaText"
            } else {
                formattedFirst
            }
            DetailInfoRow(
                label = label,
                value = value,
                fillWidth = singleValueFillWidth
            )
        }
    }
}

private data class TrackBadge(val keyword: String, val res: Int, val w: Int, val h: Int)

private val trackBadges = listOf(
    TrackBadge("HDR10+", R.drawable.hdr10plus_badge, 56, 20),
    TrackBadge("HDR 10+", R.drawable.hdr10plus_badge, 56, 20),
    TrackBadge("HDR10", R.drawable.hdr10_badge, 52, 20),
    TrackBadge("HDR 10", R.drawable.hdr10_badge, 52, 20),
    TrackBadge("HDR", R.drawable.hdr_badge, 44, 20),
    TrackBadge("Dolby Vision", R.drawable.dolby_vision_badge, 56, 22),
    TrackBadge("DoVi", R.drawable.dolby_vision_badge, 56, 22),
    TrackBadge("Dolby Atmos", R.drawable.ic_dolby_atmos, 22, 22),
    TrackBadge("Atmos", R.drawable.ic_dolby_atmos, 22, 22),
)

private val hdrRes = setOf(R.drawable.hdr_badge, R.drawable.hdr10_badge, R.drawable.hdr10plus_badge)

private fun matchingBadges(option: String): List<TrackBadge> {
    val text = option.lowercase()
    val used = mutableSetOf<Int>()
    return trackBadges.filter { badge ->
        if (badge.res in used) return@filter false
        val match = text.contains(badge.keyword.lowercase())
        if (match) {
            used.add(badge.res)
            if (badge.res in hdrRes) used.addAll(hdrRes)
        }
        match
    }
}

@Composable
internal fun OptionSelectorRow(
    label: String,
    selectedOption: String,
    options: List<String>,
    inlineMetaText: String? = null,
    onOptionSelected: (String) -> Unit
) {
    var showDialog by remember { mutableStateOf(false) }
    val scheme = MaterialTheme.colorScheme
    val isLightTheme = scheme.background.luminance() > 0.5f

    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = "$label  ",
            fontSize = 13.sp,
            color = scheme.onSurface,
            fontWeight = FontWeight.SemiBold
        )
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(min = 38.dp)
                .clickable { showDialog = true },
            color = if (isLightTheme) scheme.surfaceContainerLowest else scheme.surfaceContainerHigh,
            shape = RoundedCornerShape(16.dp),
            border = BorderStroke(1.dp, scheme.outlineVariant.copy(alpha = if (isLightTheme) 0.7f else 0.35f))
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 10.dp, vertical = 5.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                val displayText = buildString {
                    append(
                        TrackDetails.singleLineOption(
                            localizedTrackOption(selectedOption.ifBlank { options.firstOrNull().orEmpty() })
                        )
                    )
                    if (!inlineMetaText.isNullOrBlank()) append(" / $inlineMetaText")
                }
                Text(
                    text = displayText,
                    color = scheme.onSurface,
                    fontSize = 13.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
                Icon(
                    imageVector = Icons.Rounded.KeyboardArrowDown,
                    contentDescription = null,
                    tint = scheme.onSurfaceVariant,
                    modifier = Modifier.size(18.dp)
                )
            }
        }
    }

    if (showDialog) {
        Dialog(
            onDismissRequest = { showDialog = false },
            properties = DialogProperties(
                usePlatformDefaultWidth = false,
                decorFitsSystemWindows = false
            )
        ) {
            ApplyDialogEdgeToEdgeWindow()
            Surface(
                modifier = Modifier.fillMaxWidth(0.92f).widthIn(max = 420.dp),
                shape = RoundedCornerShape(24.dp),
                color = scheme.surfaceContainerLow,
                border = BorderStroke(1.dp, scheme.outlineVariant.copy(alpha = 0.55f))
            ) {
                Column(modifier = Modifier.padding(20.dp)) {
                    Text(
                        text = label,
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.Bold,
                        color = scheme.onSurface,
                        textAlign = TextAlign.Center,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Spacer(modifier = Modifier.height(14.dp))
                    Column(
                        modifier = Modifier.heightIn(max = 380.dp).verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        options.forEach { option ->
                            val isSelected = option == selectedOption
                            val badges = remember(option) { matchingBadges(option) }
                            val shape = RoundedCornerShape(12.dp)
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .then(
                                        if (isSelected) Modifier
                                            .background(scheme.secondaryContainer, shape)
                                            .border(1.dp, scheme.primary.copy(alpha = 0.35f), shape)
                                        else Modifier
                                    )
                                    .clip(shape)
                                    .clickable {
                                        onOptionSelected(option)
                                        showDialog = false
                                    }
                                    .padding(horizontal = 12.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                val (primary, secondary) = TrackDetails.splitOptionLines(localizedTrackOption(option))
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = primary,
                                        fontSize = 13.sp,
                                        color = if (isSelected) scheme.onSecondaryContainer else scheme.onSurface.copy(alpha = 0.85f),
                                        fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Normal,
                                        maxLines = 2,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                    if (!secondary.isNullOrBlank()) {
                                        Text(
                                            text = secondary,
                                            fontSize = 11.sp,
                                            color = if (isSelected) {
                                                scheme.onSecondaryContainer.copy(alpha = 0.78f)
                                            } else {
                                                scheme.onSurfaceVariant
                                            },
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                            modifier = Modifier.padding(top = 2.dp)
                                        )
                                    }
                                }
                                badges.forEach { badge ->
                                    Spacer(modifier = Modifier.width(4.dp))
                                    Box(
                                        modifier = Modifier
                                            .height(badge.h.dp)
                                            .widthIn(min = badge.w.dp)
                                            .background(Color.White.copy(alpha = 0.92f), RoundedCornerShape(4.dp))
                                            .border(0.5.dp, scheme.outlineVariant.copy(alpha = 0.45f), RoundedCornerShape(4.dp))
                                            .padding(horizontal = 3.dp, vertical = 2.dp),
                                        contentAlignment = Alignment.Center
                                    ) {
                                        Image(
                                            painter = painterResource(badge.res),
                                            contentDescription = null,
                                            modifier = Modifier.heightIn(max = (badge.h - 4).dp),
                                            contentScale = ContentScale.Fit
                                        )
                                    }
                                }
                                if (isSelected) {
                                    Spacer(modifier = Modifier.width(8.dp))
                                    Icon(
                                        imageVector = Icons.Default.Check,
                                        contentDescription = null,
                                        tint = scheme.primary,
                                        modifier = Modifier.size(16.dp)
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

internal fun buildVideoOptions(streams: List<MediaStream>): List<String> {
    return OptionLabels(mediaStreamDisplayTitles(streams, "Video"))
}

internal fun buildAudioOptions(streams: List<MediaStream>): List<String> {
    val trackOptions = OptionLabels(
        streams
            .filter { it.type == "Audio" }
            .sortedBy { it.index ?: Int.MAX_VALUE }
            .map(TrackDetails::audioOptionLabel)
    )
    return listOf(TrackDetails.AUDIO_MUTE_OPTION) + trackOptions
}

/** 默认音轨选项，跳过静音项。 */
internal fun defaultAudioOption(streams: List<MediaStream>): String {
    return buildAudioOptions(streams).firstOrNull { it != TrackDetails.AUDIO_MUTE_OPTION }.orEmpty()
}

@Composable
internal fun localizedTrackOption(option: String): String {
    return when (option) {
        TrackDetails.AUDIO_MUTE_OPTION -> stringResource(R.string.player_audio_mute)
        TrackDetails.SUBTITLE_OFF_OPTION -> stringResource(R.string.player_subtitle_off)
        else -> option
    }
}

internal fun buildSubtitleOptions(streams: List<MediaStream>): List<String> {
    val options = mutableListOf("Off")
    options += streams
        .filter { it.type == "Subtitle" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
        .map(TrackDetails::subtitleOptionLabel)
    return OptionLabels(options)
}

internal fun buildDefaultSubtitleOption(streams: List<MediaStream>): String {
    return streams
        .filter { it.type == "Subtitle" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
        .firstOrNull { it.isDefault == true }
        ?.let(TrackDetails::subtitleOptionLabel)
        ?: "Off"
}



internal fun OptionLabels(options: List<String>): List<String> {
    val counts = mutableMapOf<String, Int>()
    return options.map { option ->
        val seen = (counts[option] ?: 0) + 1
        counts[option] = seen
        if (seen == 1) option else "$option ($seen)"
    }
}


internal fun AudioStreamIndex(
    streams: List<MediaStream>,
    selectedOption: String
): Int? {
    if (selectedOption == TrackDetails.AUDIO_MUTE_OPTION) return -1
    val audioStreams = streams
        .filter { it.type == "Audio" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
    if (audioStreams.isEmpty()) return null
    if (selectedOption.isBlank()) return audioStreams.firstOrNull()?.index
    val audioOptions = buildAudioOptions(streams).filter { it != TrackDetails.AUDIO_MUTE_OPTION }
    val optionOrdinal = audioOptions.indexOf(selectedOption)
    if (optionOrdinal < 0 || optionOrdinal >= audioStreams.size) return null
    return audioStreams[optionOrdinal].index
}

internal fun SubtitleStreamIndex(
    streams: List<MediaStream>,
    selectedOption: String
): Int? {
    if (selectedOption == "Off") return -1

    val subtitleStreams = streams
        .filter { it.type == "Subtitle" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
    if (subtitleStreams.isEmpty()) return null
    if (selectedOption.isBlank()) return subtitleStreams.firstOrNull()?.index
    val subtitleOptions = buildSubtitleOptions(streams).drop(1)
    val optionOrdinal = subtitleOptions.indexOf(selectedOption)
    if (optionOrdinal < 0 || optionOrdinal >= subtitleStreams.size) return null
    return subtitleStreams[optionOrdinal].index
}

internal fun AudioStreamIndex(
    streams: List<MediaStream>,
    streamIndex: Int?
): String? {
    if (streamIndex == null) return null
    if (streamIndex == -1) return TrackDetails.AUDIO_MUTE_OPTION

    val audioStreams = streams
        .filter { it.type == "Audio" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
    val streamOrdinal = audioStreams.indexOfFirst { it.index == streamIndex }
    if (streamOrdinal < 0) return null
    return buildAudioOptions(streams)
        .filter { it != TrackDetails.AUDIO_MUTE_OPTION }
        .getOrNull(streamOrdinal)
}

internal fun SubtitleStreamIndex(
    streams: List<MediaStream>,
    streamIndex: Int?
): String? {
    if (streamIndex == null) return null
    if (streamIndex == -1) return "Off"

    val subtitleStreams = streams
        .filter { it.type == "Subtitle" }
        .sortedBy { it.index ?: Int.MAX_VALUE }
    val streamOrdinal = subtitleStreams.indexOfFirst { it.index == streamIndex }
    if (streamOrdinal < 0) return null
    val subtitleOptions = buildSubtitleOptions(streams).drop(1)
    return subtitleOptions.getOrNull(streamOrdinal)
}