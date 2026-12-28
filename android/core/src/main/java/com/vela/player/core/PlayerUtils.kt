package com.vela.player.core

import android.app.ActivityManager
import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Uri
import android.os.Build
import android.util.Log
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.util.UnstableApi
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.datasource.DataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.MediaSource
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector
import androidx.media3.exoplayer.upstream.DefaultLoadErrorHandlingPolicy
import com.vela.player.video.HardwareAcceleration
import com.vela.player.video.HdrCapabilityManager
import com.vela.player.preferences.PlayerPreferences

/**
 * Player utility functions with device spatializer support.
 */
@UnstableApi
object PlayerUtils {
    private const val MEBIBYTE = 1024 * 1024
    private const val MAX_PLAYBACK_BUFFER_MS = 600_000
    private const val WIFI_MAX_PLAYBACK_BUFFER_MS = 900_000
    private const val MPV_LOW_RAM_CACHE_SIZE_MB = 192
    private const val MPV_MID_RAM_CACHE_SIZE_MB = 320
    private const val MPV_HIGH_RAM_CACHE_SIZE_MB = 512
    private const val LOW_RAM_TOTAL_BYTES = 4L * 1024L * 1024L * 1024L
    private const val MID_RAM_TOTAL_BYTES = 8L * 1024L * 1024L * 1024L
    private const val ASYNC_LOW_RAM_MAX_PLAYBACK_BUFFER_MS = 180_000
    private const val BATTERY_MAX_PLAYBACK_BUFFER_MS = 120_000
    private const val BATTERY_MIN_PLAYBACK_BUFFER_MS = 30_000
    private const val LOW_RAM_TARGET_BUFFER_BYTES = 128 * MEBIBYTE
    private const val MID_RAM_TARGET_BUFFER_BYTES = 320 * MEBIBYTE
    private const val HIGH_RAM_TARGET_BUFFER_BYTES = 512 * MEBIBYTE
    private const val DEFAULT_MIN_PLAYBACK_BUFFER_MS = 60_000
    private const val EXO_MAX_BACK_BUFFER_MS = 30_000
    private const val BUFFER_FOR_PLAYBACK_MS = 400
    private const val HIGH_BITRATE_BUFFER_FOR_PLAYBACK_MS = 1_500
    private const val BUFFER_FOR_PLAYBACK_AFTER_REBUFFER_MS = 2_000
    private const val MID_BITRATE_REBUFFER_MS = 3_500
    private const val HIGH_BITRATE_REBUFFER_MS = 6_000
    private const val ULTRA_HIGH_BITRATE_REBUFFER_MS = 10_000
    private const val MIN_LOADABLE_RETRY_COUNT = 8

    private fun buildTrackId(
        prefix: String,
        groupIndex: Int,
        trackIndex: Int
    ): String {
        return "${prefix}_${groupIndex}_${trackIndex}"
    }

    private fun languageCode(language: String?): String? {
        return language?.takeIf {
            it.isNotBlank() &&
                !it.equals("und", ignoreCase = true) &&
                !it.equals("unknown", ignoreCase = true)
        }
    }
    
    /**
     * Create ExoPlayer instance with optimal settings including spatial audio support and HDR fallback
     * Spatial audio follows system device spatializer state
     * HDR/Dolby Vision automatically falls back to compatible formats (no more black screens!)
     */
    @UnstableApi
    fun createPlayer(
        context: Context,
        bufferOverride: PlaybackBufferOverride? = null,
        renderersFactory: HardwareAcceleration? = null,
        sourceBitrateBps: Int? = null
    ): ExoPlayer {
        val playerPreferences = PlayerPreferences(context)

        try {
            // Configure AudioAttributes to let system spatializer decide when active
            val audioAttributesBuilder = AudioAttributes.Builder()
                .setUsage(C.USAGE_MEDIA)
                .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                audioAttributesBuilder.setSpatializationBehavior(C.SPATIALIZATION_BEHAVIOR_AUTO)
            }
            val audioAttributes = audioAttributesBuilder.build()

            val factory = renderersFactory ?: HardwareAcceleration(context)
            val loadControl = createLoadControl(
                context = context,
                playerPreferences = playerPreferences,
                bufferOverride = bufferOverride,
                unconstrainedCache = isUnmeteredNetwork(context),
                sourceBitrateBps = sourceBitrateBps
            )
            
            val playerBuilder = ExoPlayer.Builder(context)
                .setRenderersFactory(factory) // Use custom factory with fallback support
                .setLoadControl(loadControl)
                .setAudioAttributes(audioAttributes, true)
                .setHandleAudioBecomingNoisy(true)
                .setWakeMode(C.WAKE_MODE_LOCAL)
                .setSeekBackIncrementMs(10000)
                .setSeekForwardIncrementMs(10000)
            
            // Apply battery optimization if enabled
            if (playerPreferences.isBatteryOptimizationEnabled()) {
                Log.d("PlayerUtils", "Applying battery optimization settings")
                applyBatteryOptimization(playerBuilder)
            }
            return playerBuilder.setTrackSelector(DefaultTrackSelector(context)).build()
        } catch (e: Exception) {
            Log.e("PlayerUtils", "Player creation failed", e)
            throw e // Re-throw to let caller handle it
        }
    }

    data class PlaybackBufferOverride(
        val minBufferMs: Int,
        val maxBufferMs: Int,
        val bufferForPlaybackMs: Int,
        val bufferForPlaybackAfterRebufferMs: Int
    )

    data class PlaybackCacheBudget(
        val cacheTimeSeconds: Int,
        val cacheSizeMb: Int,
        val unconstrained: Boolean
    )

    fun isUnmeteredNetwork(context: Context): Boolean {
        val connectivityManager = context.applicationContext
            .getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
            ?: return false
        val activeNetwork = connectivityManager.activeNetwork ?: return false
        val capabilities = connectivityManager.getNetworkCapabilities(activeNetwork) ?: return false
        return capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
            capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
    }

    fun playbackCacheBudget(
        context: Context,
        playerPreferences: PlayerPreferences = PlayerPreferences(context)
    ): PlaybackCacheBudget {
        val totalRam = context.deviceTotalMemoryBytes()
        // MPV 的包队列常驻内存，长时间预读交给磁盘，按用户设置限制前向时长。
        val ramTierSizeMb = when {
            context.isLowRamDevice() || totalRam in 1L..LOW_RAM_TOTAL_BYTES -> MPV_LOW_RAM_CACHE_SIZE_MB
            totalRam == 0L || totalRam <= MID_RAM_TOTAL_BYTES -> MPV_MID_RAM_CACHE_SIZE_MB
            else -> MPV_HIGH_RAM_CACHE_SIZE_MB
        }
        return PlaybackCacheBudget(
            cacheTimeSeconds = playerPreferences.getPlayerCacheTimeSeconds(),
            cacheSizeMb = ramTierSizeMb,
            unconstrained = true
        )
    }
    
    /**
     * Apply battery optimization settings to the player
     */
    @UnstableApi
    private fun applyBatteryOptimization(
        playerBuilder: ExoPlayer.Builder
    ) {
        try {
            // Set lower wake mode for battery saving
            playerBuilder.setWakeMode(C.WAKE_MODE_NONE)
            
        } catch (e: Exception) {
        }
    }

    /**
     * 计算播放器共享磁盘缓存预算（MiB），兼顾长片段连续缓存与设备剩余存储安全余量。
     */
    fun diskCacheSizeMb(
        context: Context,
        playerPreferences: PlayerPreferences = PlayerPreferences(context)
    ): Int {
        val appContext = context.applicationContext
        val desiredMb = playerPreferences.getPlayerCacheSizeMb()
        // SimpleCache 由所有读写方共用，运行中提高设置也不能超出已创建的淘汰器容量。
        val activeMb = PlayerCacheManager.activeCacheSizeMb
        if (activeMb > 0) return minOf(desiredMb, activeMb)
        val usableMb = runCatching {
            (appContext.cacheDir.usableSpace / (1024L * 1024L)).toInt()
        }.getOrDefault(0)
        val storageCapMb = if (usableMb > 0) (usableMb / 3).coerceAtLeast(PlayerPreferences.MIN_PLAYER_CACHE_SIZE_MB) else desiredMb
        return minOf(desiredMb, storageCapMb).coerceIn(
            PlayerPreferences.MIN_PLAYER_CACHE_SIZE_MB,
            PlayerPreferences.MAX_PLAYER_CACHE_SIZE_MB
        )
    }

    @UnstableApi
    fun createStreamingMediaSource(
        context: Context,
        mediaItem: MediaItem,
        requestHeaders: Map<String, String> = emptyMap()
    ): MediaSource {
        val cacheSizeMb = diskCacheSizeMb(context)
        val dataSourceFactory = PlayerCacheManager.createDataSourceFactory(
            context = context,
            cacheSizeMb = cacheSizeMb,
            defaultRequestHeaders = requestHeaders
        )
        return DefaultMediaSourceFactory(dataSourceFactory)
            .setLoadErrorHandlingPolicy(DefaultLoadErrorHandlingPolicy(MIN_LOADABLE_RETRY_COUNT))
            .createMediaSource(mediaItem)
    }

    /**
     * 提供读取播放器磁盘缓存的数据源工厂。
     *
     * MPV 直放与进度预览可用相同缓存键打开同一条直链，复用已缓存的字节并把缺失的字节写回。
     *
     * @param context 任意上下文，内部只保留 applicationContext
     * @param requestHeaders 打开直链时附带的请求头
     * @param timeoutMs 连接与读取超时，单位毫秒
     * @return 读穿播放器缓存的数据源工厂
     */
    /** 供 MPV 大小探测与流媒体共享的 302 重定向 URL 缓存拦截器。 */
    @UnstableApi
    fun streamingRedirectInterceptor(): okhttp3.Interceptor = PlayerCacheManager.redirectCacheInterceptor

    @UnstableApi
    fun createCachedDataSourceFactory(
        context: Context,
        requestHeaders: Map<String, String> = emptyMap(),
        timeoutMs: Int? = null
    ): DataSource.Factory {
        val cacheSizeMb = diskCacheSizeMb(context)
        return PlayerCacheManager.createDataSourceFactory(
            context = context,
            cacheSizeMb = cacheSizeMb,
            defaultRequestHeaders = requestHeaders,
            timeoutMs = timeoutMs
        )
    }

    @UnstableApi
    fun prefetchStreamingMedia(
        context: Context,
        streamUri: Uri,
        cacheKey: String?,
        maxBytes: Long,
        requestHeaders: Map<String, String> = emptyMap()
    ) {
        PlayerCacheManager.prefetchToCache(
            context = context,
            uri = streamUri,
            cacheKey = cacheKey,
            maxBytes = maxBytes,
            defaultRequestHeaders = requestHeaders
        )
    }

    @UnstableApi
    fun prefetchStreamingRange(
        context: Context,
        streamUri: Uri,
        cacheKey: String?,
        startPosition: Long,
        maxBytes: Long,
        requestHeaders: Map<String, String> = emptyMap(),
        timeoutMs: Int? = null,
        shouldContinue: () -> Boolean = { true },
        onProgress: ((Long) -> Unit)? = null
    ): Long {
        return PlayerCacheManager.prefetchRangeToCache(
            context = context,
            uri = streamUri,
            cacheKey = cacheKey,
            startPosition = startPosition,
            maxBytes = maxBytes,
            defaultRequestHeaders = requestHeaders,
            timeoutMs = timeoutMs,
            shouldContinue = shouldContinue,
            onProgress = onProgress
        )
    }

    @UnstableApi
    fun getContiguousCachedBytes(
        context: Context,
        cacheKey: String,
        position: Long,
        maxLength: Long
    ): Long {
        return PlayerCacheManager.getContiguousCachedBytes(
            context = context,
            cacheKey = cacheKey,
            position = position,
            maxLength = maxLength
        )
    }

    @UnstableApi
    fun getCachedByteRanges(
        context: Context,
        cacheKey: String,
        totalSize: Long
    ): List<LongRange> {
        return PlayerCacheManager.getCachedByteRanges(
            context = context,
            cacheKey = cacheKey,
            totalSize = totalSize
        )
    }

    fun exoBufferBudgetBytes(context: Context): Int =
        exoBufferBudgetBytes(context, context.isLowRamDevice(), context.deviceTotalMemoryBytes())

    private fun exoBufferBudgetBytes(context: Context, lowRamDevice: Boolean, totalRam: Long): Int {
        val deviceTargetBytes = when {
            lowRamDevice || (totalRam in 1L..LOW_RAM_TOTAL_BYTES) -> LOW_RAM_TARGET_BUFFER_BYTES
            totalRam == 0L || totalRam <= MID_RAM_TOTAL_BYTES -> MID_RAM_TARGET_BUFFER_BYTES
            else -> HIGH_RAM_TARGET_BUFFER_BYTES
        }

        // 电视和部分手机的应用堆远小于物理内存，不能单按设备 RAM 给 ExoPlayer 分配缓冲。
        val heapMb = (context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager)?.memoryClass
        return if (heapMb != null && heapMb > 0) {
            minOf(deviceTargetBytes.toLong(), heapMb.toLong() * MEBIBYTE / 2).toInt()
        } else {
            deviceTargetBytes
        }
    }

    @UnstableApi
    private fun createLoadControl(
        context: Context,
        playerPreferences: PlayerPreferences,
        bufferOverride: PlaybackBufferOverride? = null,
        unconstrainedCache: Boolean = false,
        sourceBitrateBps: Int? = null
    ): DefaultLoadControl {
        val requestedCacheTimeMs = playerPreferences.getPlayerCacheTimeSeconds() * 1000
        val batteryOptimizationEnabled = playerPreferences.isBatteryOptimizationEnabled()
        val asyncMediaCodecEnabled = playerPreferences.isHardwareAccelerationEnabled() &&
            playerPreferences.isAsyncMediaCodecEnabled()
        val lowRamDevice = context.isLowRamDevice()
        val totalRam = context.deviceTotalMemoryBytes()
        val bitrate = sourceBitrateBps ?: 0
        val maxPlaybackBufferMs = when {
            batteryOptimizationEnabled -> BATTERY_MAX_PLAYBACK_BUFFER_MS
            lowRamDevice || (totalRam in 1L..LOW_RAM_TOTAL_BYTES) -> ASYNC_LOW_RAM_MAX_PLAYBACK_BUFFER_MS
            unconstrainedCache -> WIFI_MAX_PLAYBACK_BUFFER_MS
            else -> MAX_PLAYBACK_BUFFER_MS
        }
        val maxBufferMs = when {
            bufferOverride != null -> bufferOverride.maxBufferMs
            else -> minOf(requestedCacheTimeMs, maxPlaybackBufferMs)
        }
        // 持续滑动高水位：非省电模式下把 minBufferMs 抬高至 maxBufferMs 的 2/3，
        // 避免 DefaultLoadControl 填满后停止拉流、等缓冲掉回 15s 才重新续流导致的锯齿式卡顿。
        val continuousFloorMs = if (batteryOptimizationEnabled) {
            BATTERY_MIN_PLAYBACK_BUFFER_MS
        } else {
            maxOf(DEFAULT_MIN_PLAYBACK_BUFFER_MS, (maxBufferMs * 2) / 3)
        }
        val minBufferMs = bufferOverride?.minBufferMs?.coerceAtMost(maxBufferMs)
            ?: minOf(maxBufferMs, continuousFloorMs)
        val defaultStartBufferMs = when {
            batteryOptimizationEnabled -> 1_500
            bitrate >= 40_000_000 -> HIGH_BITRATE_BUFFER_FOR_PLAYBACK_MS
            else -> BUFFER_FOR_PLAYBACK_MS
        }
        val playbackBufferMs = bufferOverride?.bufferForPlaybackMs?.coerceAtMost(minBufferMs)
            ?: minOf(defaultStartBufferMs, minBufferMs)
        // 高码率片源（蓝光 / VR）欠载后拉高恢复蓄水门槛，减少弱网下每隔几秒反复 loading。
        val defaultRebufferMs = when {
            bitrate >= 80_000_000 -> ULTRA_HIGH_BITRATE_REBUFFER_MS
            bitrate >= 40_000_000 -> HIGH_BITRATE_REBUFFER_MS
            bitrate >= 15_000_000 -> MID_BITRATE_REBUFFER_MS
            batteryOptimizationEnabled -> 5_000
            else -> BUFFER_FOR_PLAYBACK_AFTER_REBUFFER_MS
        }
        val rebufferPlaybackMs = bufferOverride?.bufferForPlaybackAfterRebufferMs
            ?.coerceAtMost(minBufferMs)
            ?: minOf(defaultRebufferMs, minBufferMs)

        val targetBufferBytes = exoBufferBudgetBytes(context, lowRamDevice, totalRam)
        // 回看和前向数据共用分配器。高码率下固定保留两分钟会挤占恢复播放所需的空间。
        val backBufferMs = if (bitrate > 0) {
            minOf(EXO_MAX_BACK_BUFFER_MS.toLong(), targetBufferBytes.toLong() * 8_000L / bitrate / 4).toInt()
        } else {
            10_000
        }

        Log.d(
            "PlayerUtils",
            "Load control: requested=${requestedCacheTimeMs}ms unconstrained=$unconstrainedCache " +
                "async=$asyncMediaCodecEnabled " +
                "lowRam=$lowRamDevice battery=$batteryOptimizationEnabled min=${minBufferMs}ms " +
                "max=${maxBufferMs}ms start=${playbackBufferMs}ms " +
                "rebuffer=${rebufferPlaybackMs}ms back=${backBufferMs}ms targetBytes=$targetBufferBytes"
        )

        return DefaultLoadControl.Builder()
            .setBufferDurationsMs(
                minBufferMs,
                maxBufferMs,
                playbackBufferMs,
                rebufferPlaybackMs
            )
            .setBackBuffer(backBufferMs, false)
            .setTargetBufferBytes(targetBufferBytes)
            .setPrioritizeTimeOverSizeThresholds(false)
            .build()
    }

    private fun Context.isLowRamDevice(): Boolean {
        return (getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager)
            ?.isLowRamDevice == true
    }

    private fun Context.deviceTotalMemoryBytes(): Long {
        val am = applicationContext.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            ?: return 0L
        val info = ActivityManager.MemoryInfo()
        return runCatching {
            am.getMemoryInfo(info)
            info.totalMem
        }.getOrDefault(0L)
    }
    
    /**
     * Get HDR capability information for display in UI
     */
    fun getHdrCapabilityInfo(context: Context): String {
        return HdrCapabilityManager.getDetailedHdrInfo(context)
    }
    
    /**
     * Analyze video format and get fallback information
     */
    fun analyzeVideoFormatForPlayback(
        context: Context, 
        mimeType: String?, 
        codec: String?, 
        colorInfo: String? = null
    ): String {
        val videoFormat = HdrCapabilityManager.analyzeVideoFormat(mimeType, codec, colorInfo)
        val deviceSupport = HdrCapabilityManager.getDeviceHdrSupport(context)
        val bestFormat = HdrCapabilityManager.getBestPlayableFormat(context, videoFormat)
        
        return HdrCapabilityManager.getPlaybackFormatDescription(deviceSupport, videoFormat, bestFormat)
    }
    
    /**
     * Check if HDR content will play without black screens on this device
     */
    fun willHdrContentPlayCorrectly(context: Context, mimeType: String?, codec: String?): Boolean {
        val videoFormat = HdrCapabilityManager.analyzeVideoFormat(mimeType, codec)
        val bestFormat = HdrCapabilityManager.getBestPlayableFormat(context, videoFormat)
        
        // If we can play the content in some format (even fallback), it won't be a black screen
        return bestFormat.mimeType.isNotEmpty()
    }

    /**
     * Format time in MM:SS format
     */
    fun formatTime(timeMs: Long): String {
        val totalSeconds = timeMs / 1000
        val minutes = totalSeconds / 60
        val seconds = totalSeconds % 60
        return String.format("%02d:%02d", minutes, seconds)
    }
    
    /**
     * Format time with hours if needed
     */
    fun formatTimeWithHours(timeMs: Long): String {
        val totalSeconds = timeMs / 1000
        val hours = totalSeconds / 3600
        val minutes = (totalSeconds % 3600) / 60
        val seconds = totalSeconds % 60
        
        return if (hours > 0) {
            String.format("%d:%02d:%02d", hours, minutes, seconds)
        } else {
            String.format("%02d:%02d", minutes, seconds)
        }
    }

    /**
     * Get available audio tracks from ExoPlayer
     */
    @UnstableApi
    fun getAvailableAudioTracks(exoPlayer: ExoPlayer): List<AudioTrackInfo> {
        val tracks = mutableListOf(TrackDetails.mutedAudioTrack())
        val currentTracks = exoPlayer.currentTracks

        currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type == C.TRACK_TYPE_AUDIO) {
                for (i in 0 until group.mediaTrackGroup.length) {
                    val format = group.mediaTrackGroup.getFormat(i)
                    val language = languageCode(format.language)
                    val label = format.label?.takeIf { it.isNotBlank() }.orEmpty()

                    tracks.add(
                        AudioTrackInfo(
                            id = buildTrackId(
                                prefix = "audio",
                                groupIndex = groupIndex,
                                trackIndex = i
                            ),
                            label = label,
                            language = language,
                            channelCount = format.channelCount,
                            codec = format.codecs,
                            playerTrackId = buildTrackId(
                                prefix = "audio",
                                groupIndex = groupIndex,
                                trackIndex = i
                            )
                        )
                    )
                }
            }
        }

        return tracks
    }

    /**
     * Get available subtitle tracks from ExoPlayer
     */
    @UnstableApi
    fun getAvailableSubtitleTracks(exoPlayer: ExoPlayer): List<SubtitleTrackInfo> {
        val tracks = mutableListOf<SubtitleTrackInfo>()

        tracks.add(
            SubtitleTrackInfo(
                id = "off",
                label = "Off",
                language = null,
                isForced = false,
                isDefault = false,
                playerTrackId = "off",
                streamIndex = -1
            )
        )

        val currentTracks = exoPlayer.currentTracks
        currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type == C.TRACK_TYPE_TEXT) {
                for (i in 0 until group.mediaTrackGroup.length) {
                    val format = group.mediaTrackGroup.getFormat(i)
                    val language = languageCode(format.language)
                    val isForced = format.selectionFlags and C.SELECTION_FLAG_FORCED != 0
                    val isDefault = format.selectionFlags and C.SELECTION_FLAG_DEFAULT != 0
                    val label = format.label?.takeIf { it.isNotBlank() }.orEmpty()
                    tracks.add(
                        SubtitleTrackInfo(
                            id = buildTrackId(
                                prefix = "subtitle",
                                groupIndex = groupIndex,
                                trackIndex = i
                            ),
                            label = label,
                            language = language,
                            isForced = isForced,
                            isDefault = isDefault,
                            playerTrackId = buildTrackId(
                                prefix = "subtitle",
                                groupIndex = groupIndex,
                                trackIndex = i
                            )
                        )
                    )
                }
            }
        }
        return tracks
    }

    /**
     * Get available video tracks from ExoPlayer
     */
    @UnstableApi
    fun getAvailableVideoTracks(exoPlayer: ExoPlayer): List<VideoTrackInfo> {
        val tracks = mutableListOf<VideoTrackInfo>()
        val currentTracks = exoPlayer.currentTracks

        currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type == C.TRACK_TYPE_VIDEO) {
                for (i in 0 until group.mediaTrackGroup.length) {
                    val format = group.mediaTrackGroup.getFormat(i)

                    val label = when {
                        format.height > 0 -> "${format.height}p"
                        format.width > 0 && format.height > 0 -> "${format.width}x${format.height}"
                        format.label != null -> format.label!!
                        else -> "Video Track ${i + 1}"
                    }

                    tracks.add(
                        VideoTrackInfo(
                            id = buildTrackId(
                                prefix = "video",
                                groupIndex = groupIndex,
                                trackIndex = i
                            ),
                            label = label,
                            width = format.width,
                            height = format.height,
                            codec = format.codecs
                        )
                    )
                }
            }
        }
        return tracks
    }

    /**
     * 音频输出是否被手动关闭。
     *
     * @param exoPlayer 当前播放器
     * @return 音轨类型被禁用时为 true
     */
    @UnstableApi
    private fun isAudioMuted(exoPlayer: ExoPlayer): Boolean {
        val selector = exoPlayer.trackSelector as? DefaultTrackSelector ?: return false
        return C.TRACK_TYPE_AUDIO in selector.parameters.disabledTrackTypes
    }

    /**
     * Get currently selected audio track
     */
    @UnstableApi
    fun getCurrentAudioTrack(exoPlayer: ExoPlayer): AudioTrackInfo? {
        if (isAudioMuted(exoPlayer)) return TrackDetails.mutedAudioTrack()
        val currentTracks = exoPlayer.currentTracks

        currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type == C.TRACK_TYPE_AUDIO) {
                for (i in 0 until group.mediaTrackGroup.length) {
                    if (group.isTrackSelected(i)) {
                        val format = group.mediaTrackGroup.getFormat(i)
                        val language = languageCode(format.language)
                        val label = format.label?.takeIf { it.isNotBlank() }.orEmpty()

                        return AudioTrackInfo(
                            id = buildTrackId(
                                prefix = "audio",
                                groupIndex = groupIndex,
                                trackIndex = i
                            ),
                            label = label,
                            language = language,
                            channelCount = format.channelCount,
                            codec = format.codecs,
                            playerTrackId = buildTrackId(
                                prefix = "audio",
                                groupIndex = groupIndex,
                                trackIndex = i
                            )
                        )
                    }
                }
            }
        }
        return null
    }

    /**
     * Get currently selected subtitle track
     */
    @UnstableApi
    fun getCurrentSubtitleTrack(exoPlayer: ExoPlayer): SubtitleTrackInfo? {
        val currentTracks = exoPlayer.currentTracks

        currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type == C.TRACK_TYPE_TEXT) {
                for (i in 0 until group.mediaTrackGroup.length) {
                    if (group.isTrackSelected(i)) {
                        val format = group.mediaTrackGroup.getFormat(i)
                        val language = languageCode(format.language)
                        val isForced = format.selectionFlags and C.SELECTION_FLAG_FORCED != 0
                        val isDefault = format.selectionFlags and C.SELECTION_FLAG_DEFAULT != 0
                        val label = format.label?.takeIf { it.isNotBlank() }.orEmpty()

                        return SubtitleTrackInfo(
                            id = buildTrackId(
                                prefix = "subtitle",
                                groupIndex = groupIndex,
                                trackIndex = i
                            ),
                            label = label,
                            language = language,
                            isForced = isForced,
                            isDefault = isDefault,
                            playerTrackId = buildTrackId(
                                prefix = "subtitle",
                                groupIndex = groupIndex,
                                trackIndex = i
                            )
                        )
                    }
                }
            }
        }

        return SubtitleTrackInfo(
            id = "off",
            label = "Off",
            language = null,
            isForced = false,
            isDefault = false,
            playerTrackId = "off",
            streamIndex = -1
        )
    }

    /**
     * Log active audio playback details for diagnostics.
     */
    @UnstableApi
    fun logAudioPlaybackDiagnostics(exoPlayer: ExoPlayer, reason: String = "track_update") {
        try {
            var selectedAudio: Triple<Int, Int, androidx.media3.common.Format>? = null
            exoPlayer.currentTracks.groups.forEachIndexed { groupIndex, group ->
                if (selectedAudio != null || group.type != C.TRACK_TYPE_AUDIO) return@forEachIndexed
                val trackIndex = (0 until group.mediaTrackGroup.length)
                    .firstOrNull(group::isTrackSelected)
                    ?: return@forEachIndexed
                selectedAudio = Triple(groupIndex, trackIndex, group.mediaTrackGroup.getFormat(trackIndex))
            }

            val (groupIndex, trackIndex, format) = selectedAudio ?: run {
                Log.d("PlayerUtils", "Audio diagnostics ($reason): no selected audio track")
                return
            }

            val trackId = buildTrackId(prefix = "audio", groupIndex = groupIndex, trackIndex = trackIndex)
            val channels = if (format.channelCount > 0) format.channelCount.toString() else "unknown"
            val sampleRate = if (format.sampleRate > 0) "${format.sampleRate} Hz" else "unknown"
            val bitrate = if (format.bitrate > 0) "${format.bitrate / 1000} kbps" else "unknown"
            val codec = format.codecs ?: format.sampleMimeType ?: "unknown"
            val language = format.language ?: "und"

            Log.d(
                "PlayerUtils",
                "Audio diagnostics ($reason): track=$trackId, codec=$codec, language=$language, channels=$channels, sampleRate=$sampleRate, bitrate=$bitrate"
            )
        } catch (e: Exception) {
            Log.e("PlayerUtils", "Failed audio diagnostics logging ($reason)", e)
        }
    }

    /**
     * Select audio track by ID
     */
    @UnstableApi
    fun selectAudioTrack(exoPlayer: ExoPlayer, trackId: String) {
        try {
            val trackSelector = exoPlayer.trackSelector as? DefaultTrackSelector ?: return
            if (trackId == TrackDetails.AUDIO_OFF_ID) {
                val mutedParams = trackSelector.parameters
                    .buildUpon()
                    .clearOverridesOfType(C.TRACK_TYPE_AUDIO)
                    .setTrackTypeDisabled(C.TRACK_TYPE_AUDIO, true)
                    .build()
                trackSelector.setParameters(mutedParams)
                Log.d("PlayerUtils", "Muted audio")
                return
            }
            val currentTracks = exoPlayer.currentTracks

            currentTracks.groups.forEachIndexed { groupIndex, group ->
                if (group.type == C.TRACK_TYPE_AUDIO) {
                    for (i in 0 until group.mediaTrackGroup.length) {
                        val currentId = buildTrackId(
                            prefix = "audio",
                            groupIndex = groupIndex,
                            trackIndex = i
                        )

                        if (currentId == trackId) {
                            val override = TrackSelectionOverride(
                                group.mediaTrackGroup,
                                listOf(i)
                            )

                            val newParams = trackSelector.parameters
                                .buildUpon()
                                .clearOverridesOfType(C.TRACK_TYPE_AUDIO)
                                .setTrackTypeDisabled(C.TRACK_TYPE_AUDIO, false)
                                .addOverride(override)
                                .build()

                            trackSelector.setParameters(newParams)

                            Log.d("PlayerUtils", "Selected audio track: $trackId")
                            return
                        }
                    }
                }
            }
        } catch (e: Exception) {
            Log.e("PlayerUtils", "Failed to select audio track: $trackId", e)
        }
    }

    /**
     * Select subtitle track by ID
     */
    @UnstableApi
    fun selectSubtitleTrack(exoPlayer: ExoPlayer, trackId: String) {
        try {
            val trackSelector = exoPlayer.trackSelector as? DefaultTrackSelector ?: return

            if (trackId == "off") {
                val newParams = trackSelector.parameters
                    .buildUpon()
                    .clearOverridesOfType(C.TRACK_TYPE_TEXT)
                    .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
                    .build()

                trackSelector.setParameters(newParams)
                Log.d("PlayerUtils", "Disabled subtitles")
                return
            }

            val currentTracks = exoPlayer.currentTracks

            currentTracks.groups.forEachIndexed { groupIndex, group ->
                if (group.type == C.TRACK_TYPE_TEXT) {
                    for (i in 0 until group.mediaTrackGroup.length) {
                        val currentId = buildTrackId(
                            prefix = "subtitle",
                            groupIndex = groupIndex,
                            trackIndex = i
                        )

                        if (currentId == trackId) {
                            val override = TrackSelectionOverride(
                                group.mediaTrackGroup,
                                listOf(i)
                            )

                            val newParams = trackSelector.parameters
                                .buildUpon()
                                .clearOverridesOfType(C.TRACK_TYPE_TEXT)
                                .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false)
                                .addOverride(override)
                                .build()

                            trackSelector.setParameters(newParams)
                            Log.d("PlayerUtils", "Selected subtitle track: $trackId")
                            return
                        }
                    }
                }
            }
        } catch (e: Exception) {
            Log.e("PlayerUtils", "Failed to select subtitle track: $trackId", e)
        }
    }
}
