package com.vela.app

import com.vela.data.network.ServerTrust
import android.app.Activity
import android.app.Application
import android.content.ComponentCallbacks2
import android.content.Context
import android.os.Bundle
import coil3.PlatformContext
import coil3.ImageLoader
import coil3.SingletonImageLoader
import com.vela.app.locale.AppLanguageManager
import com.vela.app.player.mpv.MpvWarmPool
import com.vela.app.theme.AppThemeManager
import com.vela.app.util.logging.CrashHandler
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.shared.util.image.ImageLoaderConfig
import dagger.hilt.android.HiltAndroidApp

@HiltAndroidApp
class VelaApplication : Application(), SingletonImageLoader.Factory {

    private var startedActivityCount = 0

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(AppLanguageManager.wrapContext(base))
    }

    override fun onCreate() {
        super.onCreate()
        // 用户确认过指纹的自签证书（如 Peach 源码部署）对 OkHttp 与播放器的 HttpsURLConnection 都生效。
        ServerTrust.install(this)
        AppLanguageManager.applySavedLanguage(this)
        AppThemeManager.applySavedThemeMode(this)

        // Initialize crash handler for better crash log collection
        CrashHandler.initialize(this)
        AuthRepositoryProvider.getInstance(this)

        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityStarted(activity: Activity) {
                startedActivityCount++
            }

            override fun onActivityStopped(activity: Activity) {
                startedActivityCount = (startedActivityCount - 1).coerceAtLeast(0)
                if (startedActivityCount == 0 && !activity.isChangingConfigurations) {
                    // 应用整体进入后台时释放闲置 MPV 预热实例，避免后台常驻 native 线程耗电发热。
                    MpvWarmPool.release()
                }
            }

            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) = Unit
            override fun onActivityResumed(activity: Activity) = Unit
            override fun onActivityPaused(activity: Activity) = Unit
            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit
            override fun onActivityDestroyed(activity: Activity) = Unit
        })
    }

    override fun onTrimMemory(level: Int) {
        super.onTrimMemory(level)
        if (level >= ComponentCallbacks2.TRIM_MEMORY_UI_HIDDEN) {
            MpvWarmPool.release()
        }
    }

    override fun newImageLoader(context: PlatformContext): ImageLoader {
        return ImageLoaderConfig.createOptimizedImageLoader(context)
    }
}
