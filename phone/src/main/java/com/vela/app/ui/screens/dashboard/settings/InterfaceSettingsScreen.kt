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
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material.icons.rounded.Tv
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material.icons.rounded.ViewCarousel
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
