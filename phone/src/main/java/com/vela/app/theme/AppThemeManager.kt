package com.vela.app.theme

import android.app.UiModeManager
import android.content.Context
import android.content.res.Configuration
import android.os.Build
import androidx.appcompat.app.AppCompatDelegate
import com.vela.shared.preferences.Preferences

/**
 * 同步应用内主题偏好到系统夜间模式：
 * - Android 12+ (API 31+) 通过 [UiModeManager.setApplicationNightMode] 持久化应用级深浅色，
 *   让系统绘制冷启动 Starting Window / SplashScreen 时直接命中用户选定主题；
 * - Android 11 及以下通过 [AppCompatDelegate.setDefaultNightMode] 保持兼容。
 */
object AppThemeManager {
    private const val LIGHT_WINDOW_BACKGROUND = 0xFFF5F7FB.toInt()
    private const val DARK_WINDOW_BACKGROUND = 0xFF0A0C12.toInt()

    fun applySavedThemeMode(context: Context) {
        applyThemeMode(context, Preferences(context).getThemeMode())
    }

    fun applyThemeMode(context: Context, mode: String) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val targetNightMode = when (mode) {
                Preferences.THEME_MODE_LIGHT -> UiModeManager.MODE_NIGHT_NO
                Preferences.THEME_MODE_DARK -> UiModeManager.MODE_NIGHT_YES
                else -> UiModeManager.MODE_NIGHT_AUTO
            }
            val uiModeManager = context.getSystemService(UiModeManager::class.java)
            runCatching {
                uiModeManager?.setApplicationNightMode(targetNightMode)
            }
        } else {
            val compatMode = when (mode) {
                Preferences.THEME_MODE_LIGHT -> AppCompatDelegate.MODE_NIGHT_NO
                Preferences.THEME_MODE_DARK -> AppCompatDelegate.MODE_NIGHT_YES
                else -> AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM
            }
            AppCompatDelegate.setDefaultNightMode(compatMode)
        }
    }

    fun resolveDarkTheme(context: Context, mode: String): Boolean {
        return when (mode) {
            Preferences.THEME_MODE_LIGHT -> false
            Preferences.THEME_MODE_DARK -> true
            else -> (context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) ==
                Configuration.UI_MODE_NIGHT_YES
        }
    }

    fun windowBackgroundColorInt(darkTheme: Boolean): Int {
        return if (darkTheme) DARK_WINDOW_BACKGROUND else LIGHT_WINDOW_BACKGROUND
    }
}
