package com.vela.app.ui.screens.dashboard.settings

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.MergeType
import androidx.compose.material.icons.rounded.AutoFixHigh
import androidx.compose.material.icons.rounded.Business
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Filter9Plus
import androidx.compose.material.icons.rounded.Groups
import androidx.compose.material.icons.rounded.Image
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Link
import androidx.compose.material.icons.rounded.PlayCircle
import androidx.compose.material.icons.rounded.Recommend
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material.icons.rounded.Tv
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material.icons.rounded.ViewCarousel
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LargeTopAppBar
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.vela.data.model.MediaVersionPreference
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.SeerrRepository
import com.vela.shared.R
import com.vela.shared.preferences.Preferences
import com.vela.shared.ui.components.common.bottomContentPadding
import com.vela.shared.ui.components.common.excludeBottom

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun InterfaceSettingsScreen(
    onBackPressed: () -> Unit = {}
) {
    val context = LocalContext.current
    val preferences = remember { Preferences(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val seerrRepository = remember { SeerrRepository(context.applicationContext) }
    val activeServerId by authRepository.getActiveServerId().collectAsStateWithLifecycle(initialValue = null)
    val currentServerType by authRepository.getServerType().collectAsStateWithLifecycle(initialValue = null)
    val isEmbyServer = currentServerType.equals("EMBY", ignoreCase = true)
    val isSeerrConnected = seerrRepository.getSavedConnectionInfo(activeServerId)?.isVerified == true

    val featureCarouselEnabled by preferences.FeatureCarouselEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isFeatureCarouselEnabled())
    val featureCarouselStyle by preferences.FeatureCarouselStyle()
        .collectAsStateWithLifecycle(initialValue = preferences.getFeatureCarouselStyle())
    val featureCarouselHeight by preferences.FeatureCarouselHeight()
        .collectAsStateWithLifecycle(initialValue = preferences.getFeatureCarouselHeight())
    val autoplayTrailersEnabled by preferences.autoplayTrailersEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isAutoplayTrailersEnabled())
    val showMyMediaOnHome by preferences.ShowMyMediaOnHomeEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isShowMyMediaOnHomeEnabled())
    val posterEnhancersEnabled by preferences.PosterEnhancersEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isPosterEnhancersEnabled())
    val continueWatchingEnabled by preferences.ContinueWatchingEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isContinueWatchingEnabled())
    val nextUpEnabled by preferences.NextUpEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isNextUpEnabled())
    val mergeVersionsEnabled by preferences.MergeVersionsEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isMergeVersionsEnabled())
    val preferredVersion by preferences.PreferredVersion()
        .collectAsStateWithLifecycle(initialValue = preferences.getPreferredVersion())
    val seerrStudiosEnabled by preferences.SeerrStudiosEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isSeerrStudiosEnabled())
    val seerrNetworksEnabled by preferences.SeerrNetworksEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isSeerrNetworksEnabled())
    val hideWatchedEnabled by preferences.HideWatchedEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isHideWatchedEnabled())
    val useEpisodeImagesEnabled by preferences.UseEpisodeImagesEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isUseEpisodeImagesEnabled())
    val showContinuePlayButtonEnabled by preferences.ShowContinuePlayButtonEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isShowContinuePlayButtonEnabled())
    val posterTitleAlignment by preferences.PosterTitleAlignment()
        .collectAsStateWithLifecycle(initialValue = preferences.getPosterTitleAlignment())
    val showPosterRatingEnabled by preferences.ShowPosterRatingEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isShowPosterRatingEnabled())
    val showPlayedMarkEnabled by preferences.ShowPlayedMarkEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isShowPlayedMarkEnabled())
    val showUnplayedCountEnabled by preferences.ShowUnplayedCountEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isShowUnplayedCountEnabled())
    val detailShowCastEnabled by preferences.DetailShowCastEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isDetailShowCastEnabled())
    val detailShowMediaInfoEnabled by preferences.DetailShowMediaInfoEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isDetailShowMediaInfoEnabled())
    val detailShowExternalLinksEnabled by preferences.DetailShowExternalLinksEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isDetailShowExternalLinksEnabled())
    val detailShowSimilarEnabled by preferences.DetailShowSimilarEnabled()
        .collectAsStateWithLifecycle(initialValue = preferences.isDetailShowSimilarEnabled())

    val scrollBehavior = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()

    Scaffold(
        modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            LargeTopAppBar(
                title = {
                    Text(
                        text = stringResource(R.string.settings_library_title),
                        fontWeight = FontWeight.Bold
                    )
                },
                navigationIcon = {
                    IconButton(onClick = onBackPressed) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                            contentDescription = stringResource(R.string.cd_back_button)
                        )
                    }
                },
                scrollBehavior = scrollBehavior,
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainer
                )
            )
        }
    ) { paddingValues ->
        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(paddingValues.excludeBottom()),
            contentPadding = PaddingValues(
                bottom = paddingValues.bottomContentPadding().calculateBottomPadding() + 24.dp
            )
        ) {
            item {
                SettingsGroup(
                    title = stringResource(R.string.home),
                    dividerInset = 72.dp,
                    rows = buildList {
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_feature_carousel),
                                subtitle = stringResource(R.string.interface_feature_carousel_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.ViewCarousel,
                                trailing = {
                                    Switch(
                                        checked = featureCarouselEnabled,
                                        onCheckedChange = preferences::setFeatureCarouselEnabled
                                    )
                                }
                            )
                        }
                        if (featureCarouselEnabled) {
                            add {
                                SegmentedSettingRow(
                                    label = stringResource(R.string.interface_feature_carousel_style),
                                    options = listOf(
                                        Preferences.FEATURE_CAROUSEL_STYLE_POSTER to stringResource(R.string.interface_feature_carousel_style_poster),
                                        Preferences.FEATURE_CAROUSEL_STYLE_BACKDROP to stringResource(R.string.interface_feature_carousel_style_backdrop)
                                    ),
                                    selectedKey = featureCarouselStyle,
                                    onSelect = preferences::setFeatureCarouselStyle
                                )
                            }
                            add {
                                SegmentedSettingRow(
                                    label = stringResource(R.string.interface_feature_carousel_height),
                                    options = listOf(
                                        Preferences.FEATURE_CAROUSEL_HEIGHT_LARGE to stringResource(R.string.interface_feature_carousel_height_large),
                                        Preferences.FEATURE_CAROUSEL_HEIGHT_MEDIUM to stringResource(R.string.interface_feature_carousel_height_medium),
                                        Preferences.FEATURE_CAROUSEL_HEIGHT_SMALL to stringResource(R.string.interface_feature_carousel_height_small)
                                    ),
                                    selectedKey = featureCarouselHeight,
                                    onSelect = preferences::setFeatureCarouselHeight
                                )
                            }
                            add {
                                SettingsRow(
                                    title = stringResource(R.string.interface_feature_carousel_autoplay_trailers),
                                    subtitle = stringResource(R.string.interface_feature_carousel_autoplay_trailers_subtitle),
                                    subtitleMaxLines = 2,
                                    trailing = {
                                        Switch(
                                            checked = autoplayTrailersEnabled,
                                            onCheckedChange = preferences::setFeatureCarouselAutoplayTrailersEnabled
                                        )
                                    }
                                )
                            }
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_show_my_media_on_home),
                                subtitle = stringResource(R.string.interface_show_my_media_on_home_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.VideoLibrary,
                                trailing = {
                                    Switch(
                                        checked = showMyMediaOnHome,
                                        onCheckedChange = preferences::setShowMyMediaOnHomeEnabled
                                    )
                                }
                            )
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_continue_watching),
                                subtitle = stringResource(R.string.interface_continue_watching_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.Schedule,
                                trailing = {
                                    Switch(
                                        checked = continueWatchingEnabled,
                                        onCheckedChange = preferences::setContinueWatchingEnabled
                                    )
                                }
                            )
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_next_up),
                                subtitle = stringResource(R.string.interface_next_up_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.SkipNext,
                                trailing = {
                                    Switch(
                                        checked = nextUpEnabled,
                                        onCheckedChange = preferences::setNextUpEnabled
                                    )
                                }
                            )
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_hide_watched),
                                subtitle = stringResource(R.string.interface_hide_watched_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.VisibilityOff,
                                trailing = {
                                    Switch(
                                        checked = hideWatchedEnabled,
                                        onCheckedChange = preferences::setHideWatchedEnabled
                                    )
                                }
                            )
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_use_episode_images),
                                subtitle = stringResource(R.string.interface_use_episode_images_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.Image,
                                trailing = {
                                    Switch(
                                        checked = useEpisodeImagesEnabled,
                                        onCheckedChange = preferences::setUseEpisodeImagesEnabled
                                    )
                                }
                            )
                        }
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_show_continue_play_button),
                                subtitle = stringResource(R.string.interface_show_continue_play_button_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.Rounded.PlayCircle,
                                trailing = {
                                    Switch(
                                        checked = showContinuePlayButtonEnabled,
                                        onCheckedChange = preferences::setShowContinuePlayButtonEnabled
                                    )
                                }
                            )
                        }
                    }
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.libraries),
                    dividerInset = 72.dp,
                    rows = buildList {
                        add {
                            SettingsRow(
                                title = stringResource(R.string.interface_merge_versions),
                                subtitle = stringResource(R.string.interface_merge_versions_subtitle),
                                subtitleMaxLines = 2,
                                icon = Icons.AutoMirrored.Rounded.MergeType,
                                trailing = {
                                    Switch(
                                        checked = mergeVersionsEnabled,
                                        onCheckedChange = preferences::setMergeVersionsEnabled
                                    )
                                }
                            )
                        }
                        add {
                            PreferredVersionRow(
                                selectedId = preferredVersion,
                                onSelected = preferences::setPreferredVersion
                            )
                        }
                        if (isEmbyServer) {
                            add {
                                SettingsRow(
                                    title = stringResource(R.string.interface_emby_poster_overlays),
                                    subtitle = stringResource(R.string.interface_emby_poster_overlays_subtitle),
                                    subtitleMaxLines = 2,
                                    icon = Icons.Rounded.AutoFixHigh,
                                    trailing = {
                                        Switch(
                                            checked = posterEnhancersEnabled,
                                            onCheckedChange = preferences::setPosterEnhancersEnabled
                                        )
                                    }
                                )
                            }
                        }
                    }
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.interface_section_poster),
                    dividerInset = 72.dp,
                    rows = listOf(
                        {
                            SegmentedSettingRow(
                                label = stringResource(R.string.interface_poster_title_alignment),
                                options = listOf(
                                    Preferences.POSTER_TITLE_ALIGN_CENTER to stringResource(R.string.interface_poster_title_align_center),
                                    Preferences.POSTER_TITLE_ALIGN_START to stringResource(R.string.interface_poster_title_align_start)
                                ),
                                selectedKey = posterTitleAlignment,
                                onSelect = preferences::setPosterTitleAlignment
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_show_poster_rating),
                                icon = Icons.Rounded.Star,
                                trailing = {
                                    Switch(
                                        checked = showPosterRatingEnabled,
                                        onCheckedChange = preferences::setShowPosterRatingEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_show_played_mark),
                                icon = Icons.Rounded.CheckCircle,
                                trailing = {
                                    Switch(
                                        checked = showPlayedMarkEnabled,
                                        onCheckedChange = preferences::setShowPlayedMarkEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_show_unplayed_count),
                                icon = Icons.Rounded.Filter9Plus,
                                trailing = {
                                    Switch(
                                        checked = showUnplayedCountEnabled,
                                        onCheckedChange = preferences::setShowUnplayedCountEnabled
                                    )
                                }
                            )
                        }
                    )
                )
            }

            item {
                SettingsGroup(
                    title = stringResource(R.string.interface_section_detail),
                    dividerInset = 72.dp,
                    rows = listOf(
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_detail_show_cast),
                                icon = Icons.Rounded.Groups,
                                trailing = {
                                    Switch(
                                        checked = detailShowCastEnabled,
                                        onCheckedChange = preferences::setDetailShowCastEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_detail_show_media_info),
                                icon = Icons.Rounded.Info,
                                trailing = {
                                    Switch(
                                        checked = detailShowMediaInfoEnabled,
                                        onCheckedChange = preferences::setDetailShowMediaInfoEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_detail_show_external_links),
                                icon = Icons.Rounded.Link,
                                trailing = {
                                    Switch(
                                        checked = detailShowExternalLinksEnabled,
                                        onCheckedChange = preferences::setDetailShowExternalLinksEnabled
                                    )
                                }
                            )
                        },
                        {
                            SettingsRow(
                                title = stringResource(R.string.interface_detail_show_similar),
                                icon = Icons.Rounded.Recommend,
                                trailing = {
                                    Switch(
                                        checked = detailShowSimilarEnabled,
                                        onCheckedChange = preferences::setDetailShowSimilarEnabled
                                    )
                                }
                            )
                        }
                    )
                )
            }

            if (isSeerrConnected) {
                item {
                    SettingsGroup(
                        title = stringResource(R.string.interface_seerr_settings),
                        dividerInset = 72.dp,
                        rows = listOf(
                            {
                                SettingsRow(
                                    title = stringResource(R.string.interface_seerr_studios),
                                    subtitle = stringResource(R.string.interface_seerr_studios_subtitle),
                                    subtitleMaxLines = 2,
                                    icon = Icons.Rounded.Business,
                                    trailing = {
                                        Switch(
                                            checked = seerrStudiosEnabled,
                                            onCheckedChange = preferences::setSeerrStudiosEnabled
                                        )
                                    }
                                )
                            },
                            {
                                SettingsRow(
                                    title = stringResource(R.string.interface_seerr_networks),
                                    subtitle = stringResource(R.string.interface_seerr_networks_subtitle),
                                    subtitleMaxLines = 2,
                                    icon = Icons.Rounded.Tv,
                                    trailing = {
                                        Switch(
                                            checked = seerrNetworksEnabled,
                                            onCheckedChange = preferences::setSeerrNetworksEnabled
                                        )
                                    }
                                )
                            }
                        )
                    )
                }
            }
        }
    }
}

@Composable
private fun SegmentedSettingRow(
    label: String,
    options: List<Pair<String, String>>,
    selectedKey: String,
    onSelect: (String) -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 18.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
            options.forEachIndexed { index, (key, title) ->
                SegmentedButton(
                    selected = selectedKey == key,
                    onClick = { onSelect(key) },
                    shape = SegmentedButtonDefaults.itemShape(index = index, count = options.size),
                    label = { Text(title, maxLines = 1) }
                )
            }
        }
    }
}

@Composable
private fun PreferredVersionRow(
    selectedId: String,
    onSelected: (String) -> Unit
) {
    val labels = mapOf(
        MediaVersionPreference.DEFAULT to stringResource(R.string.interface_version_default),
        MediaVersionPreference.BEST_RESOLUTION to stringResource(R.string.interface_version_best_resolution),
        MediaVersionPreference.BEST_BITRATE to stringResource(R.string.interface_version_best_bitrate),
        MediaVersionPreference.BEST_DYNAMIC_RANGE to stringResource(R.string.interface_version_best_dynamic_range),
        MediaVersionPreference.UHD_4K to "4K",
        MediaVersionPreference.FULL_HD_1080 to "1080P",
        MediaVersionPreference.HD_720 to "720P"
    )
    val selected = MediaVersionPreference.fromId(selectedId)
    var expanded by remember { mutableStateOf(false) }

    Box {
        SettingsRow(
            title = stringResource(R.string.interface_preferred_version),
            subtitle = stringResource(R.string.interface_preferred_version_subtitle),
            subtitleMaxLines = 2,
            icon = Icons.AutoMirrored.Rounded.MergeType,
            value = labels.getValue(selected),
            onClick = { expanded = true }
        )
        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            containerColor = MaterialTheme.colorScheme.surfaceContainerHigh
        ) {
            MediaVersionPreference.entries.forEach { option ->
                DropdownMenuItem(
                    text = { Text(labels.getValue(option)) },
                    trailingIcon = if (option == selected) {
                        {
                            Icon(
                                imageVector = Icons.Rounded.Check,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary
                            )
                        }
                    } else {
                        null
                    },
                    onClick = {
                        expanded = false
                        onSelected(option.id)
                    }
                )
            }
        }
    }
}
