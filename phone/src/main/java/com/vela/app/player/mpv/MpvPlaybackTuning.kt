package com.vela.app.player.mpv

internal object MpvPlaybackTuning {
    private const val NORMAL_SPEED = 1.0
    private const val HIGH_SPEED_EPSILON = 0.01
    private const val SKIP_LOOP_FILTER_SPEED = 2.0
    private const val MAX_SURFACE_FRAME_RATE = 240.0

    /** 高码率文件耗尽缓存后按码率分档攒够一段再恢复，避免 1 秒微缓存导致频繁碎片卡顿；有磁盘缓存时收紧恢复门槛。 */
    fun cachePauseWaitSeconds(bitrate: Int?, cacheTimeSeconds: Int, hasDiskCache: Boolean = false): Int {
        val bps = bitrate ?: 0
        val requested = if (hasDiskCache) {
            when {
                bps >= 40_000_000 -> 4
                bps >= 15_000_000 -> 2
                else -> 1
            }
        } else {
            when {
                bps >= 40_000_000 -> 6
                bps >= 15_000_000 -> 3
                else -> 1
            }
        }
        return requested.coerceAtMost(cacheTimeSeconds.coerceAtLeast(1))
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
            (forwardCacheMb / 4).coerceIn(24, 64)
        } else {
            (forwardCacheMb / 3).coerceIn(32, 128)
        }
    }

    /** 软解倍速或重负载软解时放宽非关键精度，降低 CPU 峰值压力。 */
    fun useFastSoftwareDecode(speed: Double, heavySource: Boolean, isSoftwareDecoding: Boolean): Boolean {
        return speed >= 1.5 || (isSoftwareDecoding && heavySource)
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
    fun skipLoopFilter(speed: Double): Boolean {
        return speed >= SKIP_LOOP_FILTER_SPEED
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
