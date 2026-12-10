package com.vela.app.player.mpv

import android.content.Context
import android.os.Build
import android.os.PowerManager

/**
 * Android 系统温控状态监听（API 29+）：
 * 识别设备进入中度/重度热节流区间，供播放器主动降载（轻量缩放、关闭 copy 回读、暂停后台扫帧与预取）
 * 并禁止发热掉帧反向回退为高功耗 CPU 软解。
 */
internal class MpvThermalMonitor(
    context: Context,
    private val onLevelChanged: (ThermalLevel) -> Unit
) {
    enum class ThermalLevel {
        NORMAL,
        MODERATE,
        SEVERE
    }

    private val appContext = context.applicationContext
    private val lock = Any()
    private var started = false
    private var platformListener: Any? = null

    @Volatile
    var currentLevel: ThermalLevel = readLevel(appContext)
        private set

    val isThrottled: Boolean
        get() = currentLevel != ThermalLevel.NORMAL

    fun start() {
        synchronized(lock) {
            if (started) return
            started = true
            val initial = readLevel(appContext)
            currentLevel = initial
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return
            val pm = appContext.getSystemService(Context.POWER_SERVICE) as? PowerManager ?: return
            val listener = PowerManager.OnThermalStatusChangedListener { status ->
                val next = mapPlatformStatus(status)
                val changed = synchronized(lock) {
                    if (!started || next == currentLevel) {
                        false
                    } else {
                        currentLevel = next
                        true
                    }
                }
                if (changed) {
                    onLevelChanged(next)
                }
            }
            val registered = runCatching {
                pm.addThermalStatusListener(listener)
                true
            }.getOrDefault(false)
            if (registered) {
                platformListener = listener
            }
        }
    }

    fun stop() {
        synchronized(lock) {
            if (!started) return
            started = false
            val listener = platformListener
            platformListener = null
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && listener is PowerManager.OnThermalStatusChangedListener) {
                val pm = appContext.getSystemService(Context.POWER_SERVICE) as? PowerManager
                runCatching { pm?.removeThermalStatusListener(listener) }
            }
        }
    }

    companion object {
        fun readLevel(context: Context): ThermalLevel {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return ThermalLevel.NORMAL
            val pm = context.applicationContext.getSystemService(Context.POWER_SERVICE) as? PowerManager
                ?: return ThermalLevel.NORMAL
            return runCatching { mapPlatformStatus(pm.currentThermalStatus) }
                .getOrDefault(ThermalLevel.NORMAL)
        }

        internal fun mapPlatformStatus(status: Int): ThermalLevel = when {
            status >= PowerManager.THERMAL_STATUS_SEVERE -> ThermalLevel.SEVERE
            status >= PowerManager.THERMAL_STATUS_MODERATE -> ThermalLevel.MODERATE
            else -> ThermalLevel.NORMAL
        }
    }
}
