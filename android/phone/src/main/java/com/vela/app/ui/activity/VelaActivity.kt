package com.vela.app.ui.activity

import android.animation.ObjectAnimator
import android.Manifest
import android.content.Intent
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.os.Build
import android.os.Bundle
import android.util.Log
import android.view.View
import android.view.animation.DecelerateInterpolator
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.vela.shared.preferences.Preferences
import androidx.core.animation.doOnEnd
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import androidx.hilt.lifecycle.viewmodel.compose.hiltViewModel
import androidx.lifecycle.lifecycleScope
import androidx.media3.common.util.UnstableApi
import com.vela.app.locale.AppLanguageManager
import com.vela.app.theme.AppThemeManager
import com.vela.app.ui.components.privacy.LocalRecentsPrivacyObscured
import com.vela.app.ui.components.privacy.PrivacyTransitionGuard
import com.vela.app.ui.components.privacy.RecentsPrivacySurface
import com.vela.app.ui.components.privacy.applyActivityPrivacyProtection
import com.vela.app.ui.components.privacy.isPrivateServerActive
import com.vela.app.ui.screens.music.MusicPlayback
import com.vela.shared.ui.theme.PosterDisplayPrefs
import com.vela.shared.ui.theme.VelaTheme
import com.vela.app.ui.navigation.AppNavigation
import com.vela.app.ui.splash.SplashScreen
import com.vela.app.ui.splash.SplashViewModel
import com.vela.auth.AuthStateManager
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.AuthRepositoryProvider
import dagger.hilt.android.AndroidEntryPoint
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.concurrent.atomic.AtomicBoolean

@UnstableApi
@AndroidEntryPoint
class VelaActivity : ComponentActivity() {
    private var openMusic by mutableStateOf(false)
    private var currentDarkTheme: Boolean = true
    private var appliedWindowBackgroundDarkTheme: Boolean? = null
    private var appliedPrivacyProtection: Boolean? = null
    private var isActivityPaused by mutableStateOf(false)
    private var isActivityStopped by mutableStateOf(false)
    private var isTopResumed by mutableStateOf(true)
    private var suppressBlurDuringPlayerLaunch by mutableStateOf(false)
    private var startupSessionSnapshot by mutableStateOf<AuthRepository.ActiveSessionSnapshot?>(null)

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        if (intent.action == com.vela.app.ui.screens.music.MusicPlaybackService.ACTION_OPEN_MUSIC) openMusic = true
    }


    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { /* no-op */ }

    private val appPrefs by lazy {
        getSharedPreferences(PREFS_NAME, MODE_PRIVATE)
    }

    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(AppLanguageManager.wrapContext(newBase))
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        val splashScreen = installSplashScreen()
        splashScreen.setOnExitAnimationListener { splashScreenView ->
            // 系统冷启动屏平滑淡出，避免与首屏内容之间硬切跳变；doOnEnd 覆盖正常结束与取消两条路径。
            runCatching {
                ObjectAnimator.ofFloat(splashScreenView.view, View.ALPHA, 1f, 0f).apply {
                    duration = 180L
                    interpolator = DecelerateInterpolator()
                    doOnEnd { splashScreenView.remove() }
                    start()
                }
            }.onFailure {
                splashScreenView.remove()
            }
        }

        super.onCreate(savedInstanceState)
        openMusic = intent.action == com.vela.app.ui.screens.music.MusicPlaybackService.ACTION_OPEN_MUSIC
        AppLanguageManager.applySavedLanguage(this)
        requestNotificationPermission()

        val authStateManager = AuthStateManager.getInstance(this)
        val authCheckCompleted = AtomicBoolean(false)
        val firstComposeCommitted = AtomicBoolean(false)
        splashScreen.setKeepOnScreenCondition {
            !authCheckCompleted.get() ||
                !firstComposeCommitted.get()
        }

        lifecycleScope.launch {
            // 冷启动时在 IO 线程加载持久化会话并刷新内存缓存，确保 NavHost 首帧不会因竞态误落入服务器连接页。
            val authRepository = AuthRepositoryProvider.getInstance(this@VelaActivity)
            var snapshot = runCatching { authRepository.loadActiveSessionSnapshot() }
                .onFailure { error ->
                    Log.w(TAG, "Failed to load persisted auth session on startup", error)
                }
                .getOrNull()
            if (snapshot != null && snapshot.savedServers.isNotEmpty()) {
                val hasActive = snapshot.activeServerId != null &&
                    snapshot.savedServers.any { it.id == snapshot.activeServerId }
                if (!hasActive) {
                    val preferred = snapshot.savedServers.firstOrNull { !it.isPrivate }
                        ?: snapshot.savedServers.first()
                    runCatching {
                        withContext(Dispatchers.IO) {
                            authRepository.switchServer(preferred.id)
                        }
                    }.onFailure { error ->
                        Log.w(TAG, "Failed to activate saved server on startup", error)
                    }
                    snapshot = runCatching { authRepository.loadActiveSessionSnapshot() }
                        .onFailure { error ->
                            Log.w(TAG, "Failed to reload auth session after switching server", error)
                        }
                        .getOrNull()
                        ?: snapshot
                }
            }
            withContext(Dispatchers.IO) {
                authStateManager.checkAuthenticationState()
            }
            startupSessionSnapshot = snapshot ?: authRepository.getActiveSessionSnapshot()
            authCheckCompleted.set(true)
        }

        val preferences = Preferences(this)
        val authRepository = AuthRepositoryProvider.getInstance(this)
        val initialPrivacyProtected = preferences.isPrivacyModeEnabled() && (
            isPrivateServerActive(authRepository.getActiveSessionSnapshot()) ||
                MusicPlayback.state.value.session?.isPrivate == true
            )
        syncPrivacyProtection(initialPrivacyProtected)
        val initialThemeMode = preferences.getThemeMode()
        currentDarkTheme = AppThemeManager.resolveDarkTheme(this, initialThemeMode)
        applyWindowSurfaceBackground(currentDarkTheme)
        applyEdgeToEdgeSystemBars(currentDarkTheme)

        setContent {
            val privacyModeEnabled by preferences.PrivacyModeEnabled().collectAsStateWithLifecycle(
                initialValue = preferences.isPrivacyModeEnabled()
            )
            val activeSessionSnapshot by remember(authRepository) {
                authRepository.observeActiveSession()
            }.collectAsStateWithLifecycle(initialValue = null)
            val musicState by MusicPlayback.state.collectAsStateWithLifecycle()
            val resolvedPrivacySession = activeSessionSnapshot
                ?: startupSessionSnapshot
                ?: authRepository.getActiveSessionSnapshot()
            val isPrivateContext = isPrivateServerActive(resolvedPrivacySession) ||
                musicState.session?.isPrivate == true
            val shouldProtectRecents = privacyModeEnabled && isPrivateContext
            val isRecentsObscured = shouldProtectRecents && (
                isActivityStopped ||
                    (!suppressBlurDuringPlayerLaunch && (isActivityPaused || !isTopResumed))
                )
            val themeMode by preferences.ThemeMode().collectAsStateWithLifecycle(
                initialValue = initialThemeMode
            )
            val dynamicColorEnabled by preferences.DynamicColorEnabled().collectAsStateWithLifecycle(
                initialValue = preferences.isDynamicColorEnabled()
            )
            val posterTitleAlignment by preferences.PosterTitleAlignment().collectAsStateWithLifecycle(
                initialValue = preferences.getPosterTitleAlignment()
            )
            val showPosterRating by preferences.ShowPosterRatingEnabled().collectAsStateWithLifecycle(
                initialValue = preferences.isShowPosterRatingEnabled()
            )
            val showPlayedMark by preferences.ShowPlayedMarkEnabled().collectAsStateWithLifecycle(
                initialValue = preferences.isShowPlayedMarkEnabled()
            )
            val showUnplayedCount by preferences.ShowUnplayedCountEnabled().collectAsStateWithLifecycle(
                initialValue = preferences.isShowUnplayedCountEnabled()
            )
            val posterDisplayPrefs = remember(
                posterTitleAlignment,
                showPosterRating,
                showPlayedMark,
                showUnplayedCount
            ) {
                PosterDisplayPrefs(
                    titleAlignStart = posterTitleAlignment == Preferences.POSTER_TITLE_ALIGN_START,
                    showRating = showPosterRating,
                    showPlayedMark = showPlayedMark,
                    showUnplayedCount = showUnplayedCount
                )
            }
            val systemDark = isSystemInDarkTheme()
            val darkTheme = when (themeMode) {
                Preferences.THEME_MODE_LIGHT -> false
                Preferences.THEME_MODE_DARK -> true
                else -> systemDark
            }
            VelaTheme(
                darkTheme = darkTheme,
                dynamicColor = dynamicColorEnabled,
                posterDisplayPrefs = posterDisplayPrefs
            ) {
                val initialSessionSnapshot = startupSessionSnapshot
                LaunchedEffect(initialSessionSnapshot != null) {
                    if (initialSessionSnapshot != null) {
                        withFrameNanos { }
                        firstComposeCommitted.set(true)
                    }
                }

                SideEffect {
                    currentDarkTheme = darkTheme
                    applyWindowSurfaceBackground(darkTheme)
                    applyEdgeToEdgeSystemBars(darkTheme)
                    syncPrivacyProtection(shouldProtectRecents)
                }

                Surface(
                    modifier = Modifier.fillMaxSize(),
                    color = MaterialTheme.colorScheme.background
                ) {
                    CompositionLocalProvider(LocalRecentsPrivacyObscured provides isRecentsObscured) {
                        RecentsPrivacySurface(obscured = isRecentsObscured) {
                            val splashViewModel: SplashViewModel = hiltViewModel()
                            val shouldShowSplash by splashViewModel.shouldShowSplash.collectAsState()

                            Box(modifier = Modifier.fillMaxSize()) {
                                if (initialSessionSnapshot != null) {
                                    AppNavigation(
                                        initialSessionSnapshot = initialSessionSnapshot,
                                        openMusic = openMusic,
                                        onMusicOpened = { openMusic = false }
                                    )
                                }
                                if (shouldShowSplash) {
                                    SplashScreen(
                                        onSplashComplete = {
                                            splashViewModel.onSplashComplete()
                                        }
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        PrivacyTransitionGuard.clear()
        suppressBlurDuringPlayerLaunch = false
        isActivityPaused = false
        isActivityStopped = false
        if (!isInMultiWindowMode) {
            isTopResumed = true
        }
        applyEdgeToEdgeSystemBars(currentDarkTheme)
        window.decorView.post { applyEdgeToEdgeSystemBars(currentDarkTheme) }
    }

    override fun onPause() {
        if (PrivacyTransitionGuard.isOpeningPlayer()) {
            suppressBlurDuringPlayerLaunch = true
        }
        isActivityPaused = true
        super.onPause()
    }

    override fun onStop() {
        PrivacyTransitionGuard.clear()
        suppressBlurDuringPlayerLaunch = false
        isActivityStopped = true
        super.onStop()
    }

    override fun onTopResumedActivityChanged(isTopResumedActivity: Boolean) {
        super.onTopResumedActivityChanged(isTopResumedActivity)
        if (!isTopResumedActivity && PrivacyTransitionGuard.isOpeningPlayer()) {
            suppressBlurDuringPlayerLaunch = true
        }
        isTopResumed = isTopResumedActivity
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            applyEdgeToEdgeSystemBars(currentDarkTheme)
        }
    }

    private fun syncPrivacyProtection(enabled: Boolean) {
        if (appliedPrivacyProtection == enabled) return
        appliedPrivacyProtection = enabled
        applyActivityPrivacyProtection(this, enabled)
    }

    private fun applyWindowSurfaceBackground(darkTheme: Boolean) {
        if (appliedWindowBackgroundDarkTheme == darkTheme) return
        appliedWindowBackgroundDarkTheme = darkTheme
        window.setBackgroundDrawable(
            ColorDrawable(AppThemeManager.windowBackgroundColorInt(darkTheme))
        )
    }

    private fun applyEdgeToEdgeSystemBars(darkTheme: Boolean) {
        val barStyle = if (darkTheme) {
            SystemBarStyle.dark(Color.TRANSPARENT)
        } else {
            SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT)
        }
        enableEdgeToEdge(
            statusBarStyle = barStyle,
            navigationBarStyle = barStyle
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            window.isNavigationBarContrastEnforced = false
        }
        WindowCompat.getInsetsController(window, window.decorView).apply {
            isAppearanceLightStatusBars = !darkTheme
            isAppearanceLightNavigationBars = !darkTheme
        }
    }

    private fun requestNotificationPermission() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return

        if (appPrefs.getBoolean(KEY_NOTIFICATION_PERMISSION_PROMPTED, false)) return

        appPrefs.edit().putBoolean(KEY_NOTIFICATION_PERMISSION_PROMPTED, true).apply()

        if (ContextCompat.checkSelfPermission(
                this,
                Manifest.permission.POST_NOTIFICATIONS
            ) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    companion object {
        private const val TAG = "VelaActivity"
        private const val PREFS_NAME = "vela_app_prefs"
        private const val KEY_NOTIFICATION_PERMISSION_PROMPTED = "notification_permission_prompted"
    }
}
