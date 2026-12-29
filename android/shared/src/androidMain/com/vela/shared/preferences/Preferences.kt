package com.vela.shared.preferences

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.distinctUntilChanged

class Preferences(context: Context) {
    private val prefs: SharedPreferences =
        context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    companion object {
        private const val PREFS_NAME = "vela_download_prefs"
        private const val KEY_WIFI_ONLY_DOWNLOADS = "wifi_only_downloads"
        private const val KEY_FEATURE_CAROUSEL_ENABLED = "feature_carousel_enabled"
        private const val KEY_FEATURE_CAROUSEL_HEIGHT = "feature_carousel_height"
        private const val KEY_FEATURE_CAROUSEL_STYLE = "feature_carousel_style"
        private const val KEY_THEME_MODE = "theme_mode"
        private const val KEY_SHOW_MY_MEDIA_ON_HOME = "show_my_media_on_home"
        private const val KEY_POSTER_ENHANCERS_ENABLED = "poster_enhancers_enabled"
        private const val KEY_CONTINUE_WATCHING_ENABLED = "continue_watching_enabled"
        private const val KEY_NEXT_UP_ENABLED = "next_up_enabled"
        private const val KEY_USE_MY_MEDIA_TAB = "use_my_media_tab"
        private const val KEY_MERGE_VERSIONS_ENABLED = "merge_versions_enabled"
        private const val KEY_PREFERRED_VERSION = "preferred_media_version"
        private const val KEY_SEERR_STUDIOS_ENABLED = "seerr_studios_enabled"
        private const val KEY_SEERR_NETWORKS_ENABLED = "seerr_networks_enabled"
        private const val KEY_FEATURE_CAROUSEL_AUTOPLAY_TRAILERS = "feature_carousel_autoplay_trailers"
        private const val KEY_DYNAMIC_COLOR_ENABLED = "dynamic_color_enabled"
        private const val KEY_HIDE_WATCHED_ENABLED = "hide_watched_enabled"
        private const val KEY_USE_EPISODE_IMAGES_ENABLED = "use_episode_images_enabled"
        private const val KEY_SHOW_CONTINUE_PLAY_BUTTON = "show_continue_play_button"
        private const val KEY_POSTER_TITLE_ALIGNMENT = "poster_title_alignment"
        private const val KEY_SHOW_POSTER_RATING = "show_poster_rating"
        private const val KEY_SHOW_PLAYED_MARK = "show_played_mark"
        private const val KEY_SHOW_UNPLAYED_COUNT = "show_unplayed_count"
        private const val KEY_DETAIL_SHOW_CAST = "detail_show_cast"
        private const val KEY_DETAIL_SHOW_MEDIA_INFO = "detail_show_media_info"
        private const val KEY_DETAIL_SHOW_EXTERNAL_LINKS = "detail_show_external_links"
        private const val KEY_DETAIL_SHOW_SIMILAR = "detail_show_similar"
        private const val KEY_PRIVACY_MODE_ENABLED = "privacy_mode_enabled"

        const val POSTER_TITLE_ALIGN_CENTER = "center"
        const val POSTER_TITLE_ALIGN_START = "start"

        const val FEATURE_CAROUSEL_HEIGHT_LARGE = "large"
        const val FEATURE_CAROUSEL_HEIGHT_MEDIUM = "medium"
        const val FEATURE_CAROUSEL_HEIGHT_SMALL = "small"

        const val FEATURE_CAROUSEL_STYLE_POSTER = "poster"
        const val FEATURE_CAROUSEL_STYLE_BACKDROP = "backdrop"

        const val THEME_MODE_SYSTEM = "system"
        const val THEME_MODE_LIGHT = "light"
        const val THEME_MODE_DARK = "dark"
    }

    fun getThemeMode(): String {
        return normalizeThemeMode(prefs.getString(KEY_THEME_MODE, THEME_MODE_SYSTEM))
    }

    fun setThemeMode(mode: String) {
        prefs.edit().putString(KEY_THEME_MODE, normalizeThemeMode(mode)).apply()
    }

    fun ThemeMode(): Flow<String> = callbackFlow {
        trySend(getThemeMode())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_THEME_MODE) trySend(getThemeMode())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun getFeatureCarouselStyle(): String {
        return normalizeFeatureCarouselStyle(
            prefs.getString(KEY_FEATURE_CAROUSEL_STYLE, FEATURE_CAROUSEL_STYLE_POSTER)
        )
    }

    fun setFeatureCarouselStyle(style: String) {
        prefs.edit()
            .putString(KEY_FEATURE_CAROUSEL_STYLE, normalizeFeatureCarouselStyle(style))
            .apply()
    }

    fun FeatureCarouselStyle(): Flow<String> = callbackFlow {
        trySend(getFeatureCarouselStyle())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_FEATURE_CAROUSEL_STYLE) trySend(getFeatureCarouselStyle())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isShowMyMediaOnHomeEnabled(): Boolean {
        return prefs.getBoolean(KEY_SHOW_MY_MEDIA_ON_HOME, true)
    }

    fun setShowMyMediaOnHomeEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_SHOW_MY_MEDIA_ON_HOME, enabled).apply()
    }

    fun ShowMyMediaOnHomeEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isShowMyMediaOnHomeEnabled())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_SHOW_MY_MEDIA_ON_HOME) trySend(isShowMyMediaOnHomeEnabled())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isWifiOnlyDownloadsEnabled(): Boolean {
        return prefs.getBoolean(KEY_WIFI_ONLY_DOWNLOADS, false)
    }

    fun setWifiOnlyDownloadsEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_WIFI_ONLY_DOWNLOADS, enabled).apply()
    }

    fun isFeatureCarouselEnabled(): Boolean {
        return prefs.getBoolean(KEY_FEATURE_CAROUSEL_ENABLED, true)
    }

    fun setFeatureCarouselEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_FEATURE_CAROUSEL_ENABLED, enabled).apply()
    }

    fun FeatureCarouselEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isFeatureCarouselEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_FEATURE_CAROUSEL_ENABLED) {
                trySend(isFeatureCarouselEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun getFeatureCarouselHeight(): String {
        return normalizeFeatureCarouselHeight(
            prefs.getString(KEY_FEATURE_CAROUSEL_HEIGHT, FEATURE_CAROUSEL_HEIGHT_LARGE)
        )
    }

    fun setFeatureCarouselHeight(height: String) {
        prefs.edit()
            .putString(KEY_FEATURE_CAROUSEL_HEIGHT, normalizeFeatureCarouselHeight(height))
            .apply()
    }

    fun FeatureCarouselHeight(): Flow<String> = callbackFlow {
        trySend(getFeatureCarouselHeight())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_FEATURE_CAROUSEL_HEIGHT) {
                trySend(getFeatureCarouselHeight())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isAutoplayTrailersEnabled(): Boolean {
        return prefs.getBoolean(KEY_FEATURE_CAROUSEL_AUTOPLAY_TRAILERS, false)
    }

    fun setFeatureCarouselAutoplayTrailersEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_FEATURE_CAROUSEL_AUTOPLAY_TRAILERS, enabled).apply()
    }

    fun autoplayTrailersEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isAutoplayTrailersEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_FEATURE_CAROUSEL_AUTOPLAY_TRAILERS) {
                trySend(isAutoplayTrailersEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isPosterEnhancersEnabled(): Boolean {
        return prefs.getBoolean(KEY_POSTER_ENHANCERS_ENABLED, false)
    }

    fun setPosterEnhancersEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_POSTER_ENHANCERS_ENABLED, enabled).apply()
    }

    fun PosterEnhancersEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isPosterEnhancersEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_POSTER_ENHANCERS_ENABLED) {
                trySend(isPosterEnhancersEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isContinueWatchingEnabled(): Boolean {
        return prefs.getBoolean(KEY_CONTINUE_WATCHING_ENABLED, true)
    }

    fun setContinueWatchingEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_CONTINUE_WATCHING_ENABLED, enabled).apply()
    }

    fun ContinueWatchingEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isContinueWatchingEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_CONTINUE_WATCHING_ENABLED) {
                trySend(isContinueWatchingEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isNextUpEnabled(): Boolean {
        return prefs.getBoolean(KEY_NEXT_UP_ENABLED, true)
    }

    fun setNextUpEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_NEXT_UP_ENABLED, enabled).apply()
    }

    fun NextUpEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isNextUpEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_NEXT_UP_ENABLED) {
                trySend(isNextUpEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isUseMyMediaTabEnabled(): Boolean {
        return prefs.getBoolean(KEY_USE_MY_MEDIA_TAB, true)
    }

    fun setUseMyMediaTabEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_USE_MY_MEDIA_TAB, enabled).apply()
    }

    fun UseMyMediaTabEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isUseMyMediaTabEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_USE_MY_MEDIA_TAB) {
                trySend(isUseMyMediaTabEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    /** 「视频首选版本」的持久化 id（见 `com.vela.data.model.MediaVersionPreference`）；默认 "default"。 */
    fun getPreferredVersion(): String = prefs.getString(KEY_PREFERRED_VERSION, "default") ?: "default"

    fun setPreferredVersion(id: String) {
        prefs.edit().putString(KEY_PREFERRED_VERSION, id).apply()
    }

    fun PreferredVersion(): Flow<String> = callbackFlow {
        trySend(getPreferredVersion())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_PREFERRED_VERSION) trySend(getPreferredVersion())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isMergeVersionsEnabled(): Boolean {
        return prefs.getBoolean(KEY_MERGE_VERSIONS_ENABLED, false)
    }

    fun setMergeVersionsEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_MERGE_VERSIONS_ENABLED, enabled).apply()
    }

    fun MergeVersionsEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isMergeVersionsEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_MERGE_VERSIONS_ENABLED) {
                trySend(isMergeVersionsEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isSeerrStudiosEnabled(): Boolean {
        return prefs.getBoolean(KEY_SEERR_STUDIOS_ENABLED, true)
    }

    fun setSeerrStudiosEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_SEERR_STUDIOS_ENABLED, enabled).apply()
    }

    fun SeerrStudiosEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isSeerrStudiosEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_SEERR_STUDIOS_ENABLED) {
                trySend(isSeerrStudiosEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    fun isSeerrNetworksEnabled(): Boolean {
        return prefs.getBoolean(KEY_SEERR_NETWORKS_ENABLED, true)
    }

    fun setSeerrNetworksEnabled(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_SEERR_NETWORKS_ENABLED, enabled).apply()
    }

    fun SeerrNetworksEnabled(): Flow<Boolean> = callbackFlow {
        trySend(isSeerrNetworksEnabled())

        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == KEY_SEERR_NETWORKS_ENABLED) {
                trySend(isSeerrNetworksEnabled())
            }
        }

        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    private fun booleanFlow(key: String, read: () -> Boolean): Flow<Boolean> = callbackFlow {
        trySend(read())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, changed ->
            if (changed == key) trySend(read())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    private fun stringFlow(key: String, read: () -> String): Flow<String> = callbackFlow {
        trySend(read())
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, changed ->
            if (changed == key) trySend(read())
        }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    /** Android 12+ Material You 壁纸动态配色；默认关闭以保持 Vela 品牌一致性。 */
    fun isDynamicColorEnabled(): Boolean = prefs.getBoolean(KEY_DYNAMIC_COLOR_ENABLED, false)
    fun setDynamicColorEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_DYNAMIC_COLOR_ENABLED, enabled).apply() }
    fun DynamicColorEnabled(): Flow<Boolean> = booleanFlow(KEY_DYNAMIC_COLOR_ENABLED, ::isDynamicColorEnabled)

    /** 首页轮播与最近添加隐藏已观看条目（继续观看不受影响）。 */
    fun isHideWatchedEnabled(): Boolean = prefs.getBoolean(KEY_HIDE_WATCHED_ENABLED, false)
    fun setHideWatchedEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_HIDE_WATCHED_ENABLED, enabled).apply() }
    fun HideWatchedEnabled(): Flow<Boolean> = booleanFlow(KEY_HIDE_WATCHED_ENABLED, ::isHideWatchedEnabled)

    /** 继续观看 / 接下来单集卡片优先显示集截图。 */
    fun isUseEpisodeImagesEnabled(): Boolean = prefs.getBoolean(KEY_USE_EPISODE_IMAGES_ENABLED, true)
    fun setUseEpisodeImagesEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_USE_EPISODE_IMAGES_ENABLED, enabled).apply() }
    fun UseEpisodeImagesEnabled(): Flow<Boolean> = booleanFlow(KEY_USE_EPISODE_IMAGES_ENABLED, ::isUseEpisodeImagesEnabled)

    /** 继续观看卡片叠加快捷播放按钮，点击直接续播。 */
    fun isShowContinuePlayButtonEnabled(): Boolean = prefs.getBoolean(KEY_SHOW_CONTINUE_PLAY_BUTTON, false)
    fun setShowContinuePlayButtonEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_SHOW_CONTINUE_PLAY_BUTTON, enabled).apply() }
    fun ShowContinuePlayButtonEnabled(): Flow<Boolean> = booleanFlow(KEY_SHOW_CONTINUE_PLAY_BUTTON, ::isShowContinuePlayButtonEnabled)

    /** 海报卡片标题对齐方式（center / start）。 */
    fun getPosterTitleAlignment(): String =
        if (prefs.getString(KEY_POSTER_TITLE_ALIGNMENT, POSTER_TITLE_ALIGN_CENTER) == POSTER_TITLE_ALIGN_START) {
            POSTER_TITLE_ALIGN_START
        } else {
            POSTER_TITLE_ALIGN_CENTER
        }
    fun setPosterTitleAlignment(alignment: String) {
        val value = if (alignment == POSTER_TITLE_ALIGN_START) POSTER_TITLE_ALIGN_START else POSTER_TITLE_ALIGN_CENTER
        prefs.edit().putString(KEY_POSTER_TITLE_ALIGNMENT, value).apply()
    }
    fun PosterTitleAlignment(): Flow<String> = stringFlow(KEY_POSTER_TITLE_ALIGNMENT, ::getPosterTitleAlignment)

    fun isShowPosterRatingEnabled(): Boolean = prefs.getBoolean(KEY_SHOW_POSTER_RATING, true)
    fun setShowPosterRatingEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_SHOW_POSTER_RATING, enabled).apply() }
    fun ShowPosterRatingEnabled(): Flow<Boolean> = booleanFlow(KEY_SHOW_POSTER_RATING, ::isShowPosterRatingEnabled)

    fun isShowPlayedMarkEnabled(): Boolean = prefs.getBoolean(KEY_SHOW_PLAYED_MARK, true)
    fun setShowPlayedMarkEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_SHOW_PLAYED_MARK, enabled).apply() }
    fun ShowPlayedMarkEnabled(): Flow<Boolean> = booleanFlow(KEY_SHOW_PLAYED_MARK, ::isShowPlayedMarkEnabled)

    fun isShowUnplayedCountEnabled(): Boolean = prefs.getBoolean(KEY_SHOW_UNPLAYED_COUNT, true)
    fun setShowUnplayedCountEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_SHOW_UNPLAYED_COUNT, enabled).apply() }
    fun ShowUnplayedCountEnabled(): Flow<Boolean> = booleanFlow(KEY_SHOW_UNPLAYED_COUNT, ::isShowUnplayedCountEnabled)

    fun isDetailShowCastEnabled(): Boolean = prefs.getBoolean(KEY_DETAIL_SHOW_CAST, true)
    fun setDetailShowCastEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_DETAIL_SHOW_CAST, enabled).apply() }
    fun DetailShowCastEnabled(): Flow<Boolean> = booleanFlow(KEY_DETAIL_SHOW_CAST, ::isDetailShowCastEnabled)

    fun isDetailShowMediaInfoEnabled(): Boolean = prefs.getBoolean(KEY_DETAIL_SHOW_MEDIA_INFO, true)
    fun setDetailShowMediaInfoEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_DETAIL_SHOW_MEDIA_INFO, enabled).apply() }
    fun DetailShowMediaInfoEnabled(): Flow<Boolean> = booleanFlow(KEY_DETAIL_SHOW_MEDIA_INFO, ::isDetailShowMediaInfoEnabled)

    fun isDetailShowExternalLinksEnabled(): Boolean = prefs.getBoolean(KEY_DETAIL_SHOW_EXTERNAL_LINKS, true)
    fun setDetailShowExternalLinksEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_DETAIL_SHOW_EXTERNAL_LINKS, enabled).apply() }
    fun DetailShowExternalLinksEnabled(): Flow<Boolean> = booleanFlow(KEY_DETAIL_SHOW_EXTERNAL_LINKS, ::isDetailShowExternalLinksEnabled)

    fun isDetailShowSimilarEnabled(): Boolean = prefs.getBoolean(KEY_DETAIL_SHOW_SIMILAR, true)
    fun setDetailShowSimilarEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_DETAIL_SHOW_SIMILAR, enabled).apply() }
    fun DetailShowSimilarEnabled(): Flow<Boolean> = booleanFlow(KEY_DETAIL_SHOW_SIMILAR, ::isDetailShowSimilarEnabled)

    /** 移动端隐私模式：当前为私密服务器时，在多任务后台界面保护（模糊/隐藏）页面与播放画面，默认开启。 */
    fun isPrivacyModeEnabled(): Boolean = prefs.getBoolean(KEY_PRIVACY_MODE_ENABLED, true)
    fun setPrivacyModeEnabled(enabled: Boolean) { prefs.edit().putBoolean(KEY_PRIVACY_MODE_ENABLED, enabled).apply() }
    fun PrivacyModeEnabled(): Flow<Boolean> = booleanFlow(KEY_PRIVACY_MODE_ENABLED, ::isPrivacyModeEnabled)

    private fun normalizeFeatureCarouselHeight(height: String?): String {
        return when (height) {
            FEATURE_CAROUSEL_HEIGHT_SMALL -> FEATURE_CAROUSEL_HEIGHT_SMALL
            FEATURE_CAROUSEL_HEIGHT_MEDIUM -> FEATURE_CAROUSEL_HEIGHT_MEDIUM
            else -> FEATURE_CAROUSEL_HEIGHT_LARGE
        }
    }

    private fun normalizeFeatureCarouselStyle(style: String?): String {
        return when (style) {
            FEATURE_CAROUSEL_STYLE_BACKDROP -> FEATURE_CAROUSEL_STYLE_BACKDROP
            else -> FEATURE_CAROUSEL_STYLE_POSTER
        }
    }

    private fun normalizeThemeMode(mode: String?): String {
        return when (mode) {
            THEME_MODE_LIGHT -> THEME_MODE_LIGHT
            THEME_MODE_DARK -> THEME_MODE_DARK
            else -> THEME_MODE_SYSTEM
        }
    }
}