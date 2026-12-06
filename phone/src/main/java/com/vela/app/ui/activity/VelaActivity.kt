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
import com.vela.shared.ui.theme.VelaTheme
import com.vela.app.ui.navigation.AppNavigation
import com.vela.app.ui.splash.SplashScreen
import com.vela.app.ui.splash.SplashViewModel
import com.vela.auth.AuthStateManager
import com.vela.data.repository.AuthRepositoryProvider
import dagger.hilt.android.AndroidEntryPoint
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import java.util.concurrent.atomic.AtomicBoolean

@UnstableApi
@AndroidEntryPoint
class VelaActivity : ComponentActivity() {
    private var openMusic by mutableStateOf(false)
    private var currentDarkTheme: Boolean = true
    private var appliedWindowBackgroundDarkTheme: Boolean? = null
    private var startupSessionLoaded by mutableStateOf(false)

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
            // 冷启动时先加载持久化会话并确保已保存服务器处于激活态，避免 NavHost 误落入服务器选择页。
            val authRepository = AuthRepositoryProvider.getInstance(this@VelaActivity)
            val snapshot = runCatching { authRepository.observeActiveSession().first() }.getOrNull()
            if (snapshot != null && snapshot.savedServers.isNotEmpty()) {
                val hasActive = snapshot.activeServerId != null &&
                    snapshot.savedServers.any { it.id == snapshot.activeServerId }
                if (!hasActive) {
                    val preferred = snapshot.savedServers.firstOrNull { !it.isPrivate }
                        ?: snapshot.savedServers.first()
                    runCatching { authRepository.switchServer(preferred.id) }
                    runCatching { authRepository.observeActiveSession().first() }
                }
            }
            authStateManager.checkAuthenticationState()
            startupSessionLoaded = true
            authCheckCompleted.set(true)
        }

        val preferences = Preferences(this)
        val initialThemeMode = preferences.getThemeMode()
        currentDarkTheme = AppThemeManager.resolveDarkTheme(this, initialThemeMode)
        applyWindowSurfaceBackground(currentDarkTheme)
        applyEdgeToEdgeSystemBars(currentDarkTheme)

        setContent {
            val themeMode by preferences.ThemeMode().collectAsStateWithLifecycle(
                initialValue = initialThemeMode
            )
            val systemDark = isSystemInDarkTheme()
            val darkTheme = when (themeMode) {
                Preferences.THEME_MODE_LIGHT -> false
                Preferences.THEME_MODE_DARK -> true
                else -> systemDark
            }
            VelaTheme(darkTheme = darkTheme) {
                LaunchedEffect(startupSessionLoaded) {
                    if (startupSessionLoaded) {
                        withFrameNanos { }
                        firstComposeCommitted.set(true)
                    }
                }

                SideEffect {
                    currentDarkTheme = darkTheme
                    applyWindowSurfaceBackground(darkTheme)
                    applyEdgeToEdgeSystemBars(darkTheme)
                }

                Surface(
                    modifier = Modifier.fillMaxSize(),
                    color = MaterialTheme.colorScheme.background
                ) {
                    val splashViewModel: SplashViewModel = hiltViewModel()
                    val shouldShowSplash by splashViewModel.shouldShowSplash.collectAsState()

                    Box(modifier = Modifier.fillMaxSize()) {
                        if (startupSessionLoaded) {
                            AppNavigation(openMusic = openMusic, onMusicOpened = { openMusic = false })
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

    override fun onResume() {
        super.onResume()
        applyEdgeToEdgeSystemBars(currentDarkTheme)
        window.decorView.post { applyEdgeToEdgeSystemBars(currentDarkTheme) }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            applyEdgeToEdgeSystemBars(currentDarkTheme)
        }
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
        private const val PREFS_NAME = "vela_app_prefs"
        private const val KEY_NOTIFICATION_PERMISSION_PROMPTED = "notification_permission_prompted"
    }
}
