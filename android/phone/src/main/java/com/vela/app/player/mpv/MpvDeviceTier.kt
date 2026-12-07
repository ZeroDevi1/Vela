package com.vela.app.player.mpv

import android.app.ActivityManager
import android.content.Context
import android.os.Build

/**
 * 设备视频播放性能档位（启动后按硬件规格判定一次）。
 *
 * 用于在不牺牲旗舰画质的前提下，为中低端设备自动启用极致零拷贝直出管线、
 * 降低显存带宽与后台抢占，让不同档位硬件都能获得接近 iOS 原生播放器的稳帧体验。
 */
internal enum class MpvDeviceTier {
    /** 低内存（≤ 4GB / LowRam）或弱性能 SoC：全程走零拷贝单 Pass 直采，禁用后台高耗任务。 */
    LOW,
    /** 中端设备（4~6GB RAM / 中等媒体性能等级）：4K 与高帧率片源起播即走轻量直出。 */
    MID,
    /** 旗舰设备（> 6GB RAM 且 8 核 / 高媒体性能等级）：常规 4K24/30 保留用户滤镜，4K48+ 与 VR 自动直出。 */
    HIGH;

    companion object {
        private const val LOW_RAM_BYTES = 4_500_000_000L
        private const val MID_RAM_BYTES = 6_800_000_000L

        @Volatile
        private var cachedTier: MpvDeviceTier? = null

        fun detect(context: Context): MpvDeviceTier {
            cachedTier?.let { return it }
            val appContext = context.applicationContext
            val am = appContext.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            val memInfo = ActivityManager.MemoryInfo()
            val hasMemInfo = runCatching {
                am?.getMemoryInfo(memInfo)
                am != null
            }.getOrDefault(false)
            val totalRam = if (hasMemInfo) memInfo.totalMem else 0L
            val isLowRam = am?.isLowRamDevice == true
            val cpuCores = Runtime.getRuntime().availableProcessors()
            val mediaPerfClass = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                Build.VERSION.MEDIA_PERFORMANCE_CLASS
            } else {
                0
            }

            val resolved = classify(
                isLowRam = isLowRam,
                totalRamBytes = totalRam,
                cpuCores = cpuCores,
                mediaPerformanceClass = mediaPerfClass
            )
            cachedTier = resolved
            return resolved
        }

        internal fun classify(
            isLowRam: Boolean,
            totalRamBytes: Long,
            cpuCores: Int,
            mediaPerformanceClass: Int
        ): MpvDeviceTier {
            if (isLowRam || cpuCores <= 4 || (totalRamBytes in 1L..LOW_RAM_BYTES)) {
                return LOW
            }
            if (mediaPerformanceClass >= Build.VERSION_CODES.TIRAMISU && totalRamBytes > MID_RAM_BYTES && cpuCores >= 8) {
                return HIGH
            }
            if (totalRamBytes > MID_RAM_BYTES && cpuCores >= 8) {
                return HIGH
            }
            return MID
        }
    }
}
