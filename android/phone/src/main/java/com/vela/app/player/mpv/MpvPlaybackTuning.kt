package com.vela.app.player.mpv

internal object MpvPlaybackTuning {
    private const val NORMAL_SPEED = 1.0
    private const val HIGH_SPEED_EPSILON = 0.01
    private const val SKIP_LOOP_FILTER_SPEED = 2.0
    private const val MAX_SURFACE_FRAME_RATE = 240.0
    const val MAX_WEAK_NETWORK_STALL_LEVEL = 3

    /**
     * 高码率与弱网下的重缓冲蓄水时长（秒）：
     * - 初次欠载按片源码率与是否有共享磁盘缓存选择温和门槛；
     * - 若短时间内反复触发欠载（[stallLevel] 升高），逐级拉高蓄水门槛，
     *   用一次稍长的缓冲换取更长的连续播放，避免蓝光 / VR 大体积片源每隔几秒就弹窗 loading；
     * - 受 [cacheTimeSeconds] 与内存前向缓冲容量 [forwardCacheMb] 双重约束，避免超过 RAM 上限死等。
     */
    fun cachePauseWaitSeconds(
        bitrate: Int?,
        cacheTimeSeconds: Int,
        hasDiskCache: Boolean = false,
        stallLevel: Int = 0,
        forwardCacheMb: Int? = null
    ): Int {
        val bps = bitrate ?: 0
        val level = stallLevel.coerceIn(0, MAX_WEAK_NETWORK_STALL_LEVEL)
        val requested = when (level) {
            0 -> if (hasDiskCache) {
                when {
                    bps >= 80_000_000 -> 6
                    bps >= 40_000_000 -> 4
                    bps >= 15_000_000 -> 2
                    else -> 1
                }
            } else {
                when {
                    bps >= 80_000_000 -> 8
                    bps >= 40_000_000 -> 6
                    bps >= 15_000_000 -> 3
                    else -> 1
                }
            }
            1 -> when {
                bps >= 80_000_000 -> 12
                bps >= 40_000_000 -> 10
                bps >= 15_000_000 -> 6
                else -> 4
            }
            2 -> when {
                bps >= 80_000_000 -> 18
                bps >= 40_000_000 -> 15
                bps >= 15_000_000 -> 10
                else -> 6
            }
            else -> when {
                bps >= 80_000_000 -> 25
                bps >= 40_000_000 -> 20
                bps >= 15_000_000 -> 14
                else -> 8
            }
        }
        val timeBounded = requested.coerceAtMost(cacheTimeSeconds.coerceAtLeast(1))
        if (forwardCacheMb == null || forwardCacheMb <= 0 || bps <= 0) {
            return timeBounded
        }
        // 留出 25% 内存余量给音轨、字幕与容器开销，确保蓄水目标始终在 demuxer-max-bytes 可达范围内。
        val bytesPerSec = (bps.toLong() / 8L).coerceAtLeast(1L)
        val safeForwardBytes = (forwardCacheMb.toLong() * 1024L * 1024L * 3L) / 4L
        val maxSecondsByMemory = (safeForwardBytes / bytesPerSec).toInt().coerceAtLeast(2)
        return timeBounded.coerceAtMost(maxSecondsByMemory)
    }

    /** 根据滚动窗口内欠载次数及实时速率判定弱网蓄水档位（0..3）。 */
    fun weakNetworkStallLevel(
        recentStallCount: Int,
        sourceBitrateBps: Int?,
        observedSpeedBytesPerSec: Double?
    ): Int {
        val baseLevel = (recentStallCount - 1).coerceIn(0, MAX_WEAK_NETWORK_STALL_LEVEL)
        val bps = sourceBitrateBps ?: 0
        val speedBps = observedSpeedBytesPerSec?.takeIf { it > 0.0 }?.times(8.0)
        // 高码率流首次欠载若实测下行已明显低于码率，直接升一档避免很快二次卡顿。
        val speedBelowBitrate = bps >= 40_000_000 && speedBps != null && speedBps < bps * 0.9
        return (if (speedBelowBitrate) maxOf(baseLevel, 1) else baseLevel)
            .coerceIn(0, MAX_WEAK_NETWORK_STALL_LEVEL)
    }

    /** 超高码率片源起播前预攒缓存，避免开播即欠载；中高码率保持秒开，仅在欠载重缓冲时拉高恢复门槛。 */
    fun shouldPrebufferOnStart(bitrate: Int?, pauseWaitSeconds: Int): Boolean {
        return (bitrate ?: 0) >= 40_000_000 && pauseWaitSeconds > 1
    }

    /**
     * 计算 demuxer 后向缓存上限（MiB）。
     * 已启用共享磁盘缓存时回跳可命中磁盘，大幅收敛内存占用；无磁盘缓存时适度保留后向内存。
     */
    fun demuxerBackCacheMb(forwardCacheMb: Int, hasDiskCache: Boolean): Int {
        return if (hasDiskCache) {
            (forwardCacheMb / 3).coerceIn(64, 256)
        } else {
            (forwardCacheMb / 2).coerceIn(128, 512)
        }
    }

    /** 软解倍速、重负载软解、低端机或大码率蓝光软解时放宽非关键精度，降低约 25–35% CPU 峰值压力。 */
    fun useFastSoftwareDecode(
        speed: Double,
        heavySource: Boolean,
        isSoftwareDecoding: Boolean,
        lowEndDevice: Boolean = false,
        highBitrate: Boolean = false
    ): Boolean {
        return speed >= 1.5 || (isSoftwareDecoding && (heavySource || lowEndDevice || highBitrate))
    }

    fun seekFlags(exact: Boolean, preferFastSeek: Boolean): String {
        // absolute 默认也是精确跳转；快速路径必须显式指定 keyframes。
        return if (exact && !preferFastSeek) "absolute+exact" else "absolute+keyframes"
    }

    fun isHighSpeed(speed: Double): Boolean {
        return speed > NORMAL_SPEED + HIGH_SPEED_EPSILON
    }

    fun interpolation(smoothMotion: Boolean, speed: Double): String {
        return if (smoothMotion && !isHighSpeed(speed)) "yes" else "no"
    }

    fun videoSync(smoothMotion: Boolean, speed: Double): String {
        return if (smoothMotion && !isHighSpeed(speed)) "display-resample" else "audio"
    }

    /**
     * 倍速时也只在 vo 端丢帧：decoder 丢帧按解码进度随机丢 B 帧，配合硬解时出帧间隔忽长忽短，
     * 2x 下画面明显一顿一顿；vo 端只丢真正迟到的帧，节奏更均匀。
     */
    const val FRAMEDROP = "vo"

    /**
     * 软解高倍速时跳过非关键帧的环路滤波，省下约 20~30% CPU，画质损失在快进中不明显。
     * 不再跳过非参考帧（`vd-lavc-skipframe=nonref`）：b-pyramid 片源约一半帧是非参考 B 帧，
     * 跳掉后出帧间隔不均，2x 下比轻微掉帧更不连贯。硬解不受这两个选项影响。
     */
    fun skipLoopFilter(
        speed: Double,
        isSoftwareDecoding: Boolean = false,
        lowEndDevice: Boolean = false,
        highBitrate: Boolean = false
    ): Boolean {
        return speed >= SKIP_LOOP_FILTER_SPEED || (isSoftwareDecoding && (lowEndDevice || highBitrate))
    }

    /**
     * 向系统声明的帧率取实际上屏帧率（片源帧率 × 倍速）。
     *
     * 只按片源帧率声明时，60fps 片源 2x 需要 120fps 上屏，屏幕却被锁在 60Hz，mpv 只能每隔一两帧
     * 丢一帧，画面卡顿不连贯；24/30fps 片源同理会落到不能整除的刷新率上。未知或异常时返回 null。
     */
    fun surfaceFrameRate(videoFps: Double, speed: Double): Float? {
        if (videoFps !in 1.0..MAX_SURFACE_FRAME_RATE) return null
        val effective = videoFps * speed.coerceAtLeast(NORMAL_SPEED)
        return effective.coerceAtMost(MAX_SURFACE_FRAME_RATE).toFloat()
    }
}
