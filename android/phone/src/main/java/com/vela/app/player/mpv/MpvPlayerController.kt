package com.vela.app.player.mpv

import android.content.Context
import android.graphics.Bitmap
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.system.Os
import android.util.Log
import android.view.Surface
import androidx.annotation.MainThread
import androidx.media3.common.util.UnstableApi
import com.vela.app.player.vr.VrFlattenFilter
import com.vela.app.player.vr.VrLayout
import com.vela.data.model.MediaStream
import com.vela.player.core.PlayerUtils
import com.vela.player.preferences.PlayerPreferences
import com.vela.player.video.HdrCapabilityManager
import `is`.xyz.mpv.MPVLib
import `is`.xyz.mpv.MPVLib.MpvEvent
import `is`.xyz.mpv.MPVLib.MpvFormat
import java.io.File
import java.util.concurrent.Executors
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.asCoroutineDispatcher
import java.util.Locale
import kotlin.math.abs

class MpvPlayerController(
    context: Context,
    private val hardwareDecoding: String,
    private val videoOutput: String,
    private val audioOutput: String,
    listener: Listener
) : MPVLib.EventObserver {

    companion object {
        private const val SUBTITLE_LOG_TAG = "JellyCine-Sub"
        private const val DOLBY_LOG_TAG = "MpvDolby"
        private const val COLOR_LOG_TAG = "JellyCine-Color"
        private const val VR_LOG_TAG = "JellyCine-VR"
        private const val VR_LOOK_RELOAD_MS = 32L
        private const val VR_DYNAMIC_LOOK_MIN_INTERVAL_HIGH_MS = 16L
        private const val VR_DYNAMIC_LOOK_MIN_INTERVAL_LOW_MS = 20L
        private const val HEALTH_SAMPLE_INTERVAL_MS = 1_500L
        private const val PERFORMANCE_LOG_TAG = "Vela-Playback"
        private const val PERFORMANCE_LOG_INTERVAL_MS = 15_000L
        /** 起播或 seek 后的宽限期（毫秒），期间触发的缓冲不计入弱网欠载升级。 */
        private const val STALL_SEEK_GRACE_MS = 2_500L
        /** 弱网重复欠载统计的滚动时间窗口（120 秒）。 */
        private const val WEAK_NETWORK_STALL_WINDOW_MS = 120_000L
        /** 连续流畅播放且缓存充裕超过该时长后，逐步回落弱网蓄水档位。 */
        private const val WEAK_NETWORK_RECOVERY_MS = 75_000L
        private const val WEAK_NETWORK_RECOVERY_BUFFER_MS = 20_000L

        /**
         * mpv 是进程级单例（[MPVLib] 持有唯一句柄）。创建要初始化 GPU 上下文，销毁要等解码/网络线程退出，
         * 都可能阻塞上百毫秒，因此统一放到这条单线程上串行执行：既不卡主线程（转场、旋转保持流畅），
         * 又保证新实例一定在上一个实例销毁完成之后才创建。
         *
         * 构造 [MpvPlayerController] 必须在此 dispatcher 上进行。
         */
        private val lifecycleExecutor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "mpv-lifecycle")
        }
        val LifecycleDispatcher: CoroutineDispatcher = lifecycleExecutor.asCoroutineDispatcher()
    }

    interface Listener {
        fun onBuffering()
        fun onReady()
        fun onEnded()
        /** 网络流远未到片尾时提前收到 eof-reached，由调用方按当前位置自动重连恢复。 */
        fun onPrematureEof(positionMs: Long) = Unit
        /** 播放中因弱网反复欠载触发蓄水档位变化时回调（0..3）。 */
        fun onWeakNetworkStall(stallLevel: Int) = Unit
    }

    private val appContext = context.applicationContext
    @Volatile
    private var released = false
    @Volatile
    private var mpvInitialized = false
    private val propertyCacheLock = Any()
    private val appliedProperties = HashMap<String, String>(48)
    private var nextMaintenanceAtMs = 0L
    @Volatile
    private var ready = false
    @Volatile
    private var pausedForCache = false
    private val stallStateLock = Any()
    private val recentStallTimestamps = ArrayDeque<Long>()
    @Volatile
    var weakNetworkStallLevel: Int = 0
        private set
    @Volatile
    var activeCachePauseWaitSeconds: Int = 1
        private set
    @Volatile
    private var stallSeekGraceUntilMs = 0L
    private var lastStallOrRecoveryAtMs = 0L
    private var restartStartedAtMs = 0L
    // 只在 mpv 事件线程读写；按单调时钟限流，seek 不会触发日志风暴。
    private var lastPerformanceLogMs = 0L
    // 以下三项在 mpv 事件线程更新，主线程和预览预生成的 IO 协程都会读取。
    @Volatile
    private var durationMs: Long = 0L
    @Volatile
    private var positionMs: Long = 0L
    @Volatile
    private var cacheAheadMs: Long = 0L
    @Volatile
    private var sourceBitrate: Int? = null
    @Volatile
    private var playWhenReady = true
    private var pendingSubtitleUrls: List<String> = emptyList()
    private var pendingSelectedSubtitleUrl: String? = null
    private var pendingSubtitleTrackId: String? = null
    private var preferFastSeek = false
    private var pendingRemoteHttpPlayback = false
    @Volatile
    private var playbackDescriptor: ParcelFileDescriptor? = null
    @Volatile
    private var retiringDescriptor: ParcelFileDescriptor? = null
    private var descriptorFallbackCommand: Array<String>? = null
    private var surfaceWidth = 0
    private var surfaceHeight = 0
    @Volatile
    private var zoomEnabled = false
    @Volatile
    private var videoRotationDegrees = 0
    @Volatile
    private var videoDisplayAspect = PlayerPreferences.DEFAULT_VIDEO_ASPECT

    /** 当前视频在考虑旋转后的有效显示宽高比（供竖屏字幕黑边定位与预览卡片定位共用）。 */
    val videoAspectRatio: Float
        get() = effectiveVideoAspect()
    private var subtitleFontFamily: String = "sans-serif"
    private val playerPreferences = PlayerPreferences(context.applicationContext)
    private val isLowMemoryDevice = MpvCodecPolicy.isLowMemoryDevice(appContext)
    private val deviceTier = MpvDeviceTier.detect(appContext)
    private val vrDynamicLookMinIntervalMs = if (deviceTier == MpvDeviceTier.LOW) {
        VR_DYNAMIC_LOOK_MIN_INTERVAL_LOW_MS
    } else {
        VR_DYNAMIC_LOOK_MIN_INTERVAL_HIGH_MS
    }
    private var lastDolbyRuntimePath: String? = null
    private var colorPolicyStreams: List<MediaStream>? = null
    private var requestedHwdec: String = hardwareDecoding
    @Volatile
    private var effectiveHwdec: String = hardwareDecoding
    /** 当前片源是否超高像素；见 [MpvRenderLoad]。 */
    @Volatile
    private var heavySource = false
    /** 当前片源是否达到 4K 48fps+ 高吞吐级别；起播或探测到帧率后自动置位。 */
    @Volatile
    private var highThroughputSource = false
    /** 保护 [fastRenderApplied] 及随之写入的缩放/去色带选项。 */
    private val renderQualityLock = Any()
    /** 最近一次写给 mpv 的是否为轻量渲染；尚未写过时为 null。 */
    private var fastRenderApplied: Boolean? = null
    @Volatile
    private var runtimeFastRender = false
    @Volatile
    private var runtimeSkipColorCopy = false
    @Volatile
    private var runtimeSoftwareFallback = false
    @Volatile
    private var thermalThrottled = MpvThermalMonitor.readLevel(appContext) != MpvThermalMonitor.ThermalLevel.NORMAL
    private val thermalMonitor = MpvThermalMonitor(appContext) { level ->
        onThermalLevelChanged(level)
    }
    @Volatile
    private var currentSpeed = 1.0
    private var lastAppliedInterpolation: String? = null
    private var lastAppliedVideoSync: String? = null
    private var lastAppliedFramedrop: String? = null
    private var lastAppliedSkipLoopFilter: String? = null
    private var lastAppliedFastSoftwareDecode: String? = null
    private var vrShaderActive = false
    /** gpu-next 上视角走动态 uniform；gpu 上视角烘焙进 #define，需换文件重载。 */
    private var vrDynamicLook = false
    /**
     * VR 转平面期间临时改用 gpu-next：vo=gpu 不支持动态参数，每次视角变化都要写新着色器并整段重编译，
     * 拖动时约 30 次/秒，渲染线程编译导致掉帧，松手后还有缓存写盘的卡顿。关闭转平面后恢复用户设置的 vo。
     */
    @Volatile
    private var vrForcedGpuNext = false
    /** 杜比视界片源临时切至 gpu-next（libplacebo 才支持 Profile 5 IPTPQc2 重塑与 RPU 映射），非 DV 片源恢复用户设置。 */
    @Volatile
    private var dolbyForcedGpuNext = false
    /** 运行时经 mpv 属性探测到的杜比视界状态（用于服务端未提供完整 MediaStreams 的 STRM/直链兜底）。 */
    @Volatile
    private var runtimeDolbyVision = false
    @Volatile
    private var runtimeDolbyVisionCopyRequired = false
    /** Surface 已挂上；未挂时只记下要用的 vo，由 [attachSurface] 生效，避免 mpv 在无窗口时建 vo。 */
    @Volatile
    private var surfaceAttached = false
    /** 当前挂载的 Surface，用于向系统声明视频帧率；见 [applySurfaceFrameRate]。 */
    @Volatile
    private var attachedSurface: Surface? = null
    /** 片源帧率（mpv `container-fps`），未知时为 0。 */
    @Volatile
    private var videoFps = 0.0
    /** 识别容器 pts 损坏的片源；访问须持有自身锁（load 在调用线程，日志在 mpv 事件线程）。 */
    private val brokenPtsDetector = MpvBrokenPtsDetector()
    /** 运行时掉帧/卡顿自适应降载守卫；与 [brokenPtsDetector] 共用锁或仅在 mpv 事件线程访问。 */
    private val healthGuard = MpvPlaybackHealthGuard()
    @Volatile
    private var lastHealthSampleAtMs = 0L
    private var lastSampledVoDrops = -1L
    private var lastSampledDecDrops = -1L
    private var healthFullCheckTick = 0
    @Volatile
    private var canRepairBrokenPts = false
    private var softwarePtsRepair = false
    private val ptsLogObserver = object : MPVLib.LogObserver {
        override fun logMessage(prefix: String, level: Int, text: String) {
            onMpvLog(prefix, text)
        }
    }

    /** 当前应使用的 vo：VR 转平面或杜比视界期间为 gpu-next，否则为用户设置。 */
    private val effectiveVideoOutput: String
        get() = if (vrForcedGpuNext || dolbyForcedGpuNext) {
            PlayerPreferences.MPV_VIDEO_OUTPUT_GPU_NEXT
        } else {
            videoOutput
        }
    private var lastVrShaderSource: String? = null
    private var lastVrShaderOpts: String? = null
    private var lastVrDynamicDispatchMs = 0L
    private val vrLookHandler = Handler(Looper.getMainLooper())
    private var vrLookScheduled = false
    private val applyPendingVrLook = Runnable {
        vrLookScheduled = false
        val look = pendingVrLook
        pendingVrLook = null
        look?.let { applyVrLook(it) }
    }
    private var pendingVrLook: VrLook? = null
    private val vrShaderTemplate: String? by lazy {
        runCatching {
            appContext.assets.open(VrFlattenFilter.SHADER_ASSET).bufferedReader().use { it.readText() }
        }.onFailure { error ->
            Log.e(VR_LOG_TAG, "failed to read VR flatten shader", error)
        }.getOrNull()
    }
    @Volatile
    private var listener: Listener = listener

    val isPlaying: Boolean
        get() = ready && playWhenReady && !pausedForCache

    val currentPosition: Long
        get() = positionMs

    val duration: Long
        get() = durationMs

    val bufferedPosition: Long
        get() = (positionMs + cacheAheadMs).coerceAtLeast(positionMs)

    val bufferAheadMs: Long
        get() = cacheAheadMs

    val isPausedForCache: Boolean
        get() = pausedForCache

    /** 当前设备是否处于中度/重度热节流状态。 */
    val isThermallyThrottled: Boolean
        get() = thermalThrottled

    /** 当前是否已触发轻量渲染降载（热节流或运行时掉帧降级），用于让出后台缩略图扫帧等并发重负载。 */
    val isRenderDegraded: Boolean
        get() = runtimeFastRender || thermalThrottled

    /** 弱网蓄水重缓冲期间返回当前缓冲蓄水进度（0..1）；非蓄水状态返回 null。 */
    fun bufferingCushionProgress(): Float? {
        if (released || !pausedForCache) return null
        val waitSecs = activeCachePauseWaitSeconds
        if (waitSecs <= 1) return null
        return (cacheAheadMs.toFloat() / (waitSecs * 1_000f)).coerceIn(0f, 0.99f)
    }

    /** mpv 当前解复用器读取速率（字节/秒），不可用时返回 null。 */
    fun currentCacheSpeedBytesPerSec(): Double? {
        if (released) return null
        return MPVLib.getPropertyDouble("cache-speed")?.takeIf { it >= 0.0 }
    }

    init {
        thermalMonitor.start()
        thermalThrottled = thermalMonitor.isThrottled
        MPVLib.create(appContext)
        configureMpv()
        MPVLib.init()
        mpvInitialized = true
        MPVLib.addObserver(this)
        MPVLib.addLogObserver(ptsLogObserver)
        MPVLib.observeProperty("time-pos", MpvFormat.MPV_FORMAT_DOUBLE)
        MPVLib.observeProperty("duration", MpvFormat.MPV_FORMAT_DOUBLE)
        MPVLib.observeProperty("demuxer-cache-duration", MpvFormat.MPV_FORMAT_DOUBLE)
        MPVLib.observeProperty("paused-for-cache", MpvFormat.MPV_FORMAT_FLAG)
        MPVLib.observeProperty("eof-reached", MpvFormat.MPV_FORMAT_FLAG)
        MPVLib.observeProperty("container-fps", MpvFormat.MPV_FORMAT_DOUBLE)
    }

    @MainThread
    fun load(
        url: String,
        requestHeaders: Map<String, String>,
        subtitleUrls: List<String>,
        audioTrackId: String?,
        subtitleTrackId: String?,
        selectedSubtitleUrl: String?,
        startPositionMs: Long?,
        startPlayback: Boolean,
        opticalDiscPlayback: Boolean,
        remoteHttpPlayback: Boolean = false,
        bitrate: Int? = null,
        descriptor: ParcelFileDescriptor? = null,
        keepVrGpuNext: Boolean = false
    ) {
        if (released) {
            descriptor?.close()
            return
        }
        val previousDescriptor = playbackDescriptor
        if (previousDescriptor != null && previousDescriptor !== descriptor) {
            closeRetiringDescriptor()
            retiringDescriptor = previousDescriptor
        }
        playbackDescriptor = descriptor
        sourceBitrate = bitrate
        ready = false
        pausedForCache = false
        resetWeakNetworkStallState()
        positionMs = startPositionMs?.coerceAtLeast(0L) ?: 0L
        cacheAheadMs = 0L
        restartStartedAtMs = SystemClock.elapsedRealtime()
        nextMaintenanceAtMs = 0L
        playWhenReady = startPlayback
        preferFastSeek = opticalDiscPlayback
        pendingRemoteHttpPlayback = remoteHttpPlayback
        runtimeFastRender = false
        runtimeSkipColorCopy = false
        runtimeSoftwareFallback = false
        runtimeDolbyVision = false
        runtimeDolbyVisionCopyRequired = false
        highThroughputSource = MpvRenderLoad.isHighThroughputSource(colorPolicyStreams)
        applyCachePolicy(asOptions = false, initialLoad = true)
        pendingSubtitleUrls = subtitleUrls
        pendingSelectedSubtitleUrl = selectedSubtitleUrl
        pendingSubtitleTrackId = subtitleTrackId?.takeUnless { it == "no" }
        lastDolbyRuntimePath = null
        clearVrFlattenShader(keepVo = keepVrGpuNext)
        updateDolbyVideoOutput()
        resetBrokenPtsRepair()
        MPVLib.setPropertyBoolean("pause", true)
        listener.onBuffering()
        applyRemoteStreamOptions(remoteHttpPlayback)
        applyHttpRequestHeaders(requestHeaders)
        applyColorHwdec()
        applyDolbyDecodeOptions(asOptions = false)
        applySpeedPerformance(currentSpeed)
        val needsEmbeddedSubtitleProbe =
            selectedSubtitleUrl == null && pendingSubtitleTrackId != null
        if (needsEmbeddedSubtitleProbe && !remoteHttpPlayback) {
            // 该选项是每个媒体文件的运行时属性；只写初始化 option 不会影响本次 loadfile。
            setMpv("demuxer-lavf-probe-info", "yes")
        }
        val loadOptions = buildList {
            // 直接从续播点加载，避免先缓冲片头，再在 FILE_LOADED 后重新 seek 和回溯字幕。
            add("start=${positionMs / 1000.0}")
            audioTrackId?.let { add("aid=$it") }
            if (selectedSubtitleUrl == null) {
                subtitleTrackId?.let { add("sid=$it") }
            }
            if (opticalDiscPlayback) {
                add("hr-seek=no")
                add("stream-buffer-size=1MiB")
            }
        }
        val input = descriptor?.let { "fd://${it.fd}" } ?: url
        val loadCommand = arrayOf("loadfile", input, "replace", "-1", loadOptions.joinToString(","))
        descriptorFallbackCommand = if (descriptor == null) null else loadCommand.copyOf().apply { this[1] = url }
        MPVLib.command(loadCommand)
        Log.i(
            SUBTITLE_LOG_TAG,
            "load sid=$subtitleTrackId selectedUrl=${MPVPlayer.redactPlaybackSecret(selectedSubtitleUrl)} " +
                "external=${subtitleUrls.size} remote=$remoteHttpPlayback headers=${requestHeaders.keys.sorted()}"
        )
    }

    fun setListener(listener: Listener) {
        this.listener = listener
    }

    fun attachSurface(surface: Surface, width: Int, height: Int) {
        if (released) return
        MPVLib.attachSurface(surface)
        MPVLib.setOptionString("force-window", "yes")
        MPVLib.setOptionString("vo", effectiveVideoOutput)
        surfaceAttached = true
        attachedSurface = surface
        applySurfaceFrameRate()
        if (width > 0 && height > 0) {
            surfaceWidth = width
            surfaceHeight = height
            MPVLib.setPropertyString("android-surface-size", "${width}x$height")
            applySubtitleWindowMargins()
            applySubtitleLayout()
            applyVrAspect()
        }
    }

    fun resizeSurface(width: Int, height: Int) {
        if (!released && width > 0 && height > 0) {
            surfaceWidth = width
            surfaceHeight = height
            MPVLib.setPropertyString("android-surface-size", "${width}x$height")
            applySubtitleWindowMargins()
            applySubtitleLayout()
            applyVrAspect()
        }
    }

    /**
     * VR 转平面时让画面铺满播放区域（与 iOS 版一致）：着色器按输出尺寸（`OUTPUT.w/h`）渲染视口，
     * 但 mpv 仍按源视频宽高比摆放画面，竖屏时只剩中间一条。把显示宽高比覆盖为播放区域的宽高比即可铺满；
     * 关闭 VR 时恢复按源视频宽高比（"no"）。
     */
    private fun applyVrAspect() {
        if (released) return
        val aspect = if (vrShaderActive && surfaceWidth > 0 && surfaceHeight > 0) {
            "%.6f".format(Locale.US, surfaceWidth.toDouble() / surfaceHeight)
        } else {
            "no"
        }
        setMpv("video-aspect-override", aspect)
    }

    fun screenshotToFile(path: String) {
        if (released) return
        MPVLib.command(arrayOf("screenshot-to-file", path, "subtitles"))
    }

    /** 画面顺时针旋转角度（0 / 90 / 180 / 270）；mpv 按旋转后的宽高比适配窗口，字幕不随画面旋转。 */
    fun setVideoRotation(degrees: Int) {
        if (released) return
        videoRotationDegrees = ((degrees % 360) + 360) % 360
        setMpv("video-rotate", degrees.toString())
        applySubtitleWindowMargins()
        applySubtitleLayout()
    }

    fun setZoomMode(enabled: Boolean) {
        if (released) return
        zoomEnabled = enabled
        setMpv("panscan", if (enabled) "1" else "0")
        applySubtitleWindowMargins()
        applySubtitleLayout()
    }

    fun applySubtitlePreferences() {
        if (released) return
        setMpv("sub-visibility", "yes")
        val compatible = playerPreferences.isSubtitleAssCompatible()
        // 非兼容模式剥掉 ASS 样式按纯文本渲染：字幕文件的 WrapStyle=2（不自动换行）无法通过样式覆盖改掉，
        // 长句会冲出屏幕；纯文本渲染使用 mpv 默认的智能换行，并完全套用应用的字体、字号与位置。
        setMpv("sub-ass", if (compatible) "yes" else "no")
        val edgeType = playerPreferences.getSubtitleEdgeType()
        val backgroundColor = playerPreferences.getSubtitleBackgroundColor()
        setMpv("sub-ass-override", PlayerPreferences.mpvAssOverride(compatible))
        applySubtitleWindowMargins()
        setMpv(
            "sub-ass-force-style",
            PlayerPreferences.mpvAssForceStyle(
                fontFamily = subtitleFontFamily,
                edgeType = edgeType,
                backgroundColor = backgroundColor,
                compatible = compatible
            )
        )
        MPVLib.setPropertyDouble(
            "sub-delay",
            playerPreferences.getSubtitleDelayMs() / 1000.0
        )
        applySubtitleLayout()
        if (compatible) {
            return
        }
        setMpv("sub-bold", "no")
        setMpv("sub-italic", "no")
        setMpv("sub-blur", "0")
        setMpv(
            "sub-color",
            mpvColor(
                color = playerPreferences.getSubtitleTextColor(),
                opacityPercent = playerPreferences.getSubtitleTextOpacityPercent()
            )
        )
        setMpv(
            "sub-back-color",
            mpvBackgroundColor(backgroundColor)
        )
        applySubtitleEdge(edgeType)
    }

    fun detachSurface() {
        if (released) return
        surfaceAttached = false
        clearSurfaceFrameRate()
        MPVLib.setOptionString("vo", "null")
        MPVLib.setOptionString("force-window", "no")
        MPVLib.detachSurface()
    }

    fun play() {
        if (released) return
        playWhenReady = true
        MPVLib.setPropertyBoolean("pause", false)
    }

    fun pause() {
        if (released) return
        playWhenReady = false
        MPVLib.setPropertyBoolean("pause", true)
    }

    fun grabThumbnail(dimension: Int): Bitmap? {
        if (released) return null
        return MPVLib.grabThumbnail(dimension)
    }

    fun seekTo(positionMs: Long, exact: Boolean = true) {
        if (released) return
        val targetMs = positionMs.coerceAtLeast(0L)
        ready = false
        this.positionMs = targetMs
        cacheAheadMs = 0L
        restartStartedAtMs = SystemClock.elapsedRealtime()
        stallSeekGraceUntilMs = restartStartedAtMs + STALL_SEEK_GRACE_MS
        listener.onBuffering()
        val flags = MpvPlaybackTuning.seekFlags(exact, preferFastSeek)
        // 先暂停输出再执行跳转，等 MPV_EVENT_PLAYBACK_RESTART 音画帧完全对齐后再恢复，
        // 避免跳转解码期间画面短暂冻结而音频继续播放的割裂感。
        MPVLib.setPropertyBoolean("pause", true)
        // mpv 也会在 seek 后应用起播预缓冲；跳转只等首批可播放数据，实际欠载仍由 mpv 处理。
        MPVLib.setPropertyBoolean("cache-pause-initial", false)
        Log.i(PERFORMANCE_LOG_TAG, "seek targetMs=$targetMs flags=$flags")
        MPVLib.command(
            arrayOf("seek", (targetMs / 1000.0).toString(), flags)
        )
    }

    fun setHardwareDecoding(mode: String) {
        if (released) return
        synchronized(brokenPtsDetector) {
            requestedHwdec = mode
            softwarePtsRepair = false
            runtimeSkipColorCopy = false
            runtimeSoftwareFallback = false
        }
        applyColorHwdec()
        applyDolbyDecodeOptions(asOptions = false)
        applySpeedPerformance(currentSpeed)
    }

    fun applyStreamColorPolicy(mediaStreams: List<MediaStream>?) {
        if (released) return
        colorPolicyStreams = mediaStreams
        updateDolbyVideoOutput()
        applyColorHwdec()
        applyDolbyDecodeOptions(asOptions = false)
        applyRenderLoad(mediaStreams)
    }

    private fun requiresDolbyCopyPath(): Boolean {
        return runtimeDolbyVisionCopyRequired ||
            DolbyVisionMpv.needsDolbyVisionCopyPath(colorPolicyStreams)
    }

    private fun updateDolbyVideoOutput() {
        if (released) return
        val needsGpuNext = runtimeDolbyVision ||
            runtimeDolbyVisionCopyRequired ||
            DolbyVisionMpv.isDolbyVisionStream(colorPolicyStreams)
        if (needsGpuNext) {
            if (!dolbyForcedGpuNext && videoOutput != PlayerPreferences.MPV_VIDEO_OUTPUT_GPU_NEXT) {
                dolbyForcedGpuNext = true
                if (surfaceAttached) {
                    setMpv("vo", PlayerPreferences.MPV_VIDEO_OUTPUT_GPU_NEXT)
                }
                Log.i(DOLBY_LOG_TAG, "forced vo=gpu-next for Dolby Vision playback")
            }
        } else if (dolbyForcedGpuNext) {
            dolbyForcedGpuNext = false
            if (surfaceAttached && !vrForcedGpuNext) {
                setMpv("vo", videoOutput)
            }
        }
    }

    /** 按片源像素量、帧率与设备档位切换缩放/去色带/插帧/FBO，高吞吐或低端设备起播即直出。 */
    private fun applyRenderLoad(mediaStreams: List<MediaStream>?) {
        heavySource = MpvRenderLoad.isHeavySource(mediaStreams)
        highThroughputSource = MpvRenderLoad.isHighThroughputRuntime(mediaStreams, videoFps)
        applyRenderQuality(force = true)
        val fbo = MpvRenderLoad.fboFormatForDevice(
            tier = deviceTier,
            mediaStreams = mediaStreams,
            vrFlattenActive = vrShaderActive,
            highThroughputSource = highThroughputSource,
            thermalThrottled = thermalThrottled
        )
        setMpv("fbo-format", fbo)
        applySpeedPerformance(currentSpeed)
        Log.i(
            COLOR_LOG_TAG,
            "render tier=$deviceTier heavy=$heavySource highThroughput=$highThroughputSource vr=$vrShaderActive thermal=$thermalThrottled fbo=$fbo"
        )
    }

    /** 温控等级变化时主动升降渲染与解码拷贝负载：热节流时即刻切单 Pass 轻量渲染、8bit FBO 与零拷贝硬解，并关插帧。 */
    private fun onThermalLevelChanged(level: MpvThermalMonitor.ThermalLevel) {
        val throttled = level != MpvThermalMonitor.ThermalLevel.NORMAL
        if (throttled == thermalThrottled) return
        thermalThrottled = throttled
        if (released) return
        applyRenderQuality(force = true)
        setMpv(
            "fbo-format",
            MpvRenderLoad.fboFormatForDevice(
                tier = deviceTier,
                mediaStreams = colorPolicyStreams,
                vrFlattenActive = vrShaderActive,
                highThroughputSource = highThroughputSource,
                thermalThrottled = throttled
            )
        )
        applyColorHwdec()
        applyDolbyDecodeOptions(asOptions = false)
        applySpeedPerformance(currentSpeed)
        Log.w(PERFORMANCE_LOG_TAG, "thermal level=$level throttled=$throttled")
    }

    /**
     * 按设备档位、当前片源和倍速选择缩放与后处理：低端机、超高像素、4K 48fps+、VR 转平面、
     * 高帧率倍速或运行时掉帧降载时走零拷贝单 Pass 轻量路径，其余恢复用户设置。
     *
     * 倍速和片源帧率变化时都会调用（分别在主线程和 mpv 事件线程），结果不变时不重复写选项。
     *
     * @param force 用户设置或片源可能已变化时为 true，跳过"结果不变"的判断
     */
    private fun applyRenderQuality(force: Boolean = false) {
        var restoreDynamicPeak = false
        synchronized(renderQualityLock) {
            val fast = runtimeFastRender || thermalThrottled || vrShaderActive || MpvRenderLoad.needsFastRenderForDevice(
                tier = deviceTier,
                heavySource = heavySource,
                highThroughputSource = highThroughputSource,
                mediaStreams = colorPolicyStreams,
                videoFps = videoFps,
                speed = currentSpeed,
                sourceBitrate = sourceBitrate
            )
            if (!force && fast == fastRenderApplied) return
            val wasFast = fastRenderApplied == true
            fastRenderApplied = fast
            if (fast) {
                setMpv("scale", MpvRenderLoad.FAST_SCALER)
                setMpv("dscale", MpvRenderLoad.FAST_SCALER)
                setMpv("deband", "no")
                setMpv("dither-depth", "no")
                setMpv("correct-downscaling", "no")
                setMpv("linear-downscaling", "no")
                setMpv("sigmoid-upscaling", "no")
                setMpv("hdr-compute-peak", "no")
            } else {
                setMpv("scale", playerPreferences.getMpvUpscaleFilter())
                setMpv("dscale", playerPreferences.getMpvDownscaleFilter())
                setMpv("deband", if (playerPreferences.getMpvDeband()) "yes" else "no")
                setMpv("dither-depth", "auto")
                if (wasFast) restoreDynamicPeak = true
            }
            setMpv("cscale", MpvRenderLoad.FAST_SCALER)
        }
        if (restoreDynamicPeak) {
            applyDolbyRuntimeOptions(force = true)
        }
    }

    private fun applyColorHwdec() {
        val dolbyCopyRequired = requiresDolbyCopyPath()
        val resolved = synchronized(brokenPtsDetector) {
            val allowCopy = dolbyCopyRequired || (
                !runtimeSkipColorCopy &&
                    !thermalThrottled &&
                    MpvRenderLoad.allowsCopyColorPath(deviceTier, colorPolicyStreams)
                )
            val mode = when {
                softwarePtsRepair || runtimeSoftwareFallback || MpvCodecPolicy.requiresNativeSoftwareDecode(colorPolicyStreams) -> {
                    PlayerPreferences.MPV_HARDWARE_DECODING_NONE
                }
                dolbyCopyRequired && requestedHwdec != PlayerPreferences.MPV_HARDWARE_DECODING_NONE -> {
                    PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY
                }
                !allowCopy -> {
                    if (requestedHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY) {
                        PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC
                    } else {
                        requestedHwdec
                    }
                }
                else -> HevcHwdecColor.hardwareDecoding(requestedHwdec, colorPolicyStreams)
            }
            effectiveHwdec = mode
            setMpv("hwdec", MpvCodecPolicy.runtimeHwdecOption(mode))
            applyDecodeQueuePolicy(mode, asOptions = false)
            mode
        }
        Log.i(
            COLOR_LOG_TAG,
            "hwdec=$resolved requested=$requestedHwdec tier=$deviceTier streams=${colorPolicyStreams?.size ?: 0} " +
                "dolbyCopy=$dolbyCopyRequired " +
                "colorCopy=${!runtimeSkipColorCopy && MpvRenderLoad.allowsCopyColorPath(deviceTier, colorPolicyStreams) && HevcHwdecColor.needsCopyColorPath(colorPolicyStreams)}"
        )
    }

    private fun applyDecodeQueuePolicy(mode: String, asOptions: Boolean) {
        val config = MpvCodecPolicy.videoQueueConfig(mode, isLowMemoryDevice)
        val enabled = if (config.enabled) "yes" else "no"
        if (asOptions) {
            MPVLib.setOptionString("vd-queue-enable", enabled)
            MPVLib.setOptionString("vd-queue-max-secs", config.maxSecs)
            MPVLib.setOptionString("vd-queue-max-samples", config.maxSamples)
            MPVLib.setOptionString("vd-queue-max-bytes", config.maxBytes)
        } else {
            setMpv("vd-queue-enable", enabled)
            setMpv("vd-queue-max-secs", config.maxSecs)
            setMpv("vd-queue-max-samples", config.maxSamples)
            setMpv("vd-queue-max-bytes", config.maxBytes)
        }
    }

    private fun logHwdecColor(stage: String) {
        Log.i(
            COLOR_LOG_TAG,
            "$stage hwdec=${MPVLib.getPropertyString("hwdec")} " +
                "hwdec-current=${MPVLib.getPropertyString("hwdec-current")} " +
                "colormatrix=${MPVLib.getPropertyString("video-params/colormatrix")} " +
                "primaries=${MPVLib.getPropertyString("video-params/primaries")} " +
                "output-matrix=${MPVLib.getPropertyString("video-out-params/colormatrix")} " +
                "output-primaries=${MPVLib.getPropertyString("video-out-params/primaries")} " +
                "dropped=${MPVLib.getPropertyString("frame-drop-count")} " +
                "cache=${MPVLib.getPropertyString("demuxer-cache-duration")} " +
                "vf=${MPVLib.getPropertyString("vf")}"
        )
    }

    /**
     * 开启/关闭 VR 转平面。hook 读取的是 mpv 的 RGB 中间纹理，零拷贝 mediacodec 也能处理，
     * 因此不切 mediacodec-copy（8K 下每帧约 50MB 回读）。
     */
    fun setVrFlattenShader(
        layout: VrLayout?,
        yaw: Float = 0f,
        pitch: Float = 0f,
        outputFov: Float = VrFlattenFilter.DEFAULT_OUTPUT_FOV
    ) {
        if (released) return
        vrLookHandler.removeCallbacks(applyPendingVrLook)
        vrLookScheduled = false
        pendingVrLook = null
        if (layout == null) {
            clearVrFlattenShader()
            return
        }
        if (!isGpuNextOutput()) {
            // 切换 vo 会重建一次渲染输出（开启时一次性的短暂停顿），换来拖动视角零重编译。
            vrForcedGpuNext = true
            if (surfaceAttached) setMpv("vo", PlayerPreferences.MPV_VIDEO_OUTPUT_GPU_NEXT)
        }
        vrDynamicLook = true
        vrShaderActive = true
        val source = vrShaderSource(VrLook(layout, yaw, pitch, outputFov)) ?: return
        if (vrDynamicLook) {
            // 先写参数再装载，避免首帧用 PARAM 默认值渲染。
            val initialOpts = VrFlattenFilter.lookShaderOpts(yaw, pitch, outputFov)
            lastVrShaderOpts = initialOpts
            lastVrDynamicDispatchMs = SystemClock.elapsedRealtime()
            setMpv("glsl-shader-opts", initialOpts)
        }
        reloadVrShader(source)
        applyVrAspect()
        setMpv(
            "fbo-format",
            MpvRenderLoad.fboFormatForDevice(
                tier = deviceTier,
                mediaStreams = colorPolicyStreams,
                vrFlattenActive = true,
                highThroughputSource = highThroughputSource,
                thermalThrottled = thermalThrottled
            )
        )
        applyRenderQuality(force = true)
        applySpeedPerformance(currentSpeed)
    }

    fun setVrLook(
        layout: VrLayout,
        yaw: Float,
        pitch: Float,
        outputFov: Float
    ) {
        if (released || !vrShaderActive) return
        val look = VrLook(layout, yaw, pitch, outputFov)
        if (vrDynamicLook) {
            val nextOpts = VrFlattenFilter.lookShaderOpts(yaw, pitch, outputFov)
            if (nextOpts == lastVrShaderOpts && !vrLookScheduled) return
            val elapsed = SystemClock.elapsedRealtime() - lastVrDynamicDispatchMs
            if (elapsed >= vrDynamicLookMinIntervalMs && !vrLookScheduled) {
                applyVrLook(look, preformattedOpts = nextOpts)
                return
            }
            pendingVrLook = look
            if (!vrLookScheduled) {
                vrLookScheduled = true
                val delayMs = (vrDynamicLookMinIntervalMs - elapsed).coerceIn(1L, vrDynamicLookMinIntervalMs)
                vrLookHandler.postDelayed(applyPendingVrLook, delayMs)
            }
            return
        }
        pendingVrLook = look
        // 重编译路径：合并一帧内的手势；不能每次重置计时，否则连续拖动直到松手才更新。
        if (!vrLookScheduled) {
            vrLookScheduled = true
            vrLookHandler.postDelayed(applyPendingVrLook, VR_LOOK_RELOAD_MS)
        }
    }

    private fun applyVrLook(look: VrLook, preformattedOpts: String? = null) {
        if (released || !vrShaderActive) return
        if (vrDynamicLook) {
            val opts = preformattedOpts ?: VrFlattenFilter.lookShaderOpts(look.yaw, look.pitch, look.outputFov)
            if (opts == lastVrShaderOpts) return
            lastVrShaderOpts = opts
            lastVrDynamicDispatchMs = SystemClock.elapsedRealtime()
            // 动态参数仅更新运行期属性即可生效，避免 setMpv 双写加重核心锁竞争。
            MPVLib.setPropertyString("glsl-shader-opts", opts)
        } else {
            vrShaderSource(look)?.let(::reloadVrShader)
        }
    }

    private fun clearVrFlattenShader(keepVo: Boolean = false) {
        vrLookHandler.removeCallbacks(applyPendingVrLook)
        vrLookScheduled = false
        pendingVrLook = null
        lastVrShaderSource = null
        lastVrShaderOpts = null
        lastVrDynamicDispatchMs = 0L
        vrShaderActive = false
        if (!released) {
            applyVrAspect()
            MPVLib.command(arrayOf("change-list", "glsl-shaders", "clr", ""))
            synchronized(propertyCacheLock) { appliedProperties.remove("glsl-shader-opts") }
            MPVLib.setPropertyString("glsl-shader-opts", "")
            if (!keepVo && vrForcedGpuNext) {
                vrForcedGpuNext = false
                if (surfaceAttached) setMpv("vo", effectiveVideoOutput)
            }
            setMpv(
                "fbo-format",
                MpvRenderLoad.fboFormatForDevice(
                    tier = deviceTier,
                    mediaStreams = colorPolicyStreams,
                    vrFlattenActive = false,
                    highThroughputSource = highThroughputSource,
                    thermalThrottled = thermalThrottled
                )
            )
            applyRenderQuality(force = true)
            applySpeedPerformance(currentSpeed)
        }
    }

    private fun isGpuNextOutput(): Boolean {
        if (vrForcedGpuNext || dolbyForcedGpuNext) return true
        val vo = MPVLib.getPropertyString("current-vo")?.takeIf { it.isNotBlank() } ?: videoOutput
        return vo == PlayerPreferences.MPV_VIDEO_OUTPUT_GPU_NEXT
    }

    private fun vrShaderSource(look: VrLook): String? {
        val template = vrShaderTemplate ?: return null
        return VrFlattenFilter.shaderSource(
            template,
            look.layout,
            look.yaw,
            look.pitch,
            look.outputFov,
            dynamicLook = vrDynamicLook
        )
    }

    private fun reloadVrShader(source: String) {
        if (released || source == lastVrShaderSource) return
        val shader = writeVrShader(source) ?: return
        lastVrShaderSource = source
        MPVLib.command(arrayOf("change-list", "glsl-shaders", "set", shader.absolutePath))
        Log.i(
            VR_LOG_TAG,
            "glsl hook=${shader.name} dynamic=$vrDynamicLook hwdec=${MPVLib.getPropertyString("hwdec")}"
        )
    }

    private fun writeVrShader(source: String): File? {
        val dir = appContext.filesDir.resolve("mpv-shaders").apply { mkdirs() }
        val dest = dir.resolve(VrFlattenFilter.shaderFileName(source))
        return runCatching {
            if (!dest.exists()) {
                // mpv 已缓存过的旧变体不再需要磁盘文件；只保留当前一份。
                dir.listFiles { file -> file.name.startsWith(VrFlattenFilter.SHADER_FILE_PREFIX) }
                    ?.forEach { it.delete() }
                dest.writeText(source)
            }
            dest
        }.onFailure { error ->
            Log.e(VR_LOG_TAG, "failed to write VR flatten shader", error)
        }.getOrNull()
    }

    private data class VrLook(
        val layout: VrLayout,
        val yaw: Float,
        val pitch: Float,
        val outputFov: Float
    )

    fun setVolume(volume: Float) {
        if (!released) {
            MPVLib.setPropertyDouble("volume", (volume.coerceIn(0f, 1f) * 100f).toDouble())
        }
    }

    fun setSpeed(speed: Double, retunePerformance: Boolean = true) {
        if (released) return
        val value = speed.coerceIn(0.25, 4.0)
        currentSpeed = value
        MPVLib.setPropertyDouble("speed", value)
        applySurfaceFrameRate()
        applyRenderQuality()
        if (retunePerformance) {
            // 倍速 >= 1.5x 时若仍在走 mediacodec-copy（CPU 回读每帧），主动切零拷贝避免内存带宽瓶颈与严重发热；
            // 但杜比视界 Profile 5 依赖 copy 保留 IPTPQc2/RPU，切零拷贝会导致画面绿紫，因此豁免。
            if (
                value >= 1.5 &&
                !runtimeSkipColorCopy &&
                !requiresDolbyCopyPath() &&
                effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY
            ) {
                runtimeSkipColorCopy = true
                applyColorHwdec()
                applyDolbyDecodeOptions(asOptions = false)
            }
            applySpeedPerformance(value)
        } else {
            // 长按预览不切 video-sync / framedrop 以免清缓冲掉帧，但仍关闭插帧减轻 GPU 瞬时压力。
            val smoothMotion = deviceTier != MpvDeviceTier.LOW &&
                playerPreferences.getMpvSmoothMotion() &&
                !heavySource &&
                !highThroughputSource &&
                !runtimeFastRender &&
                !thermalThrottled &&
                !vrShaderActive
            val targetInterpolation = MpvPlaybackTuning.interpolation(smoothMotion, value)
            if (targetInterpolation != lastAppliedInterpolation) {
                lastAppliedInterpolation = targetInterpolation
                MPVLib.setPropertyString("interpolation", targetInterpolation)
            }
        }
    }

    fun selectAudioTrack(trackId: String) {
        if (!released) {
            MPVLib.setPropertyString("aid", trackId)
        }
    }

    fun selectSubtitleTrack(trackId: String, externalUrl: String?) {
        if (released) return
        if (trackId == "no") {
            MPVLib.setPropertyString("sid", "no")
            return
        }
        if (externalUrl != null) {
            addSubtitleTrack(externalUrl, "select")
        } else {
            MPVLib.setPropertyString("sid", trackId)
        }
        applySubtitlePreferences()
    }

    fun release() {
        if (released) return
        released = true
        thermalMonitor.stop()
        vrLookHandler.removeCallbacks(applyPendingVrLook)
        vrLookScheduled = false
        MpvWarmPool.notifyReleased(this)
        runCatching { MPVLib.removeObserver(this) }
        runCatching { MPVLib.removeLogObserver(ptsLogObserver) }
        // released 已置位，此后主线程上的所有调用都会提前返回；Surface 由 ANativeWindow 引用计数保活，
        // 即使 SurfaceView 先销毁，后台 detach 也只会得到可忽略的 EGL 错误。
        lifecycleExecutor.execute {
            runCatching { MPVLib.detachSurface() }
            runCatching { MPVLib.destroy() }
            closeRetiringDescriptor()
            runCatching { playbackDescriptor?.close() }
            playbackDescriptor = null
        }
    }

    private fun closeRetiringDescriptor() {
        val stale = retiringDescriptor ?: return
        retiringDescriptor = null
        runCatching { stale.close() }
    }

    /** 换片时恢复默认时间戳策略与健康守卫，等新片源加载完成再处理日志与丢帧。 */
    private fun resetBrokenPtsRepair() {
        synchronized(brokenPtsDetector) {
            canRepairBrokenPts = false
            softwarePtsRepair = false
            lastHealthSampleAtMs = 0L
            lastSampledVoDrops = -1L
            lastSampledDecDrops = -1L
            healthFullCheckTick = 0
            brokenPtsDetector.reset()
            healthGuard.reset()
            setMpv("correct-pts", "yes")
        }
    }

    /**
     * 硬解持续收到坏时间戳时，有可用的标称帧率才按固定帧间隔补时间戳。
     * 未知帧率时保留时间戳校正，交给软解重排，避免 mpv 按默认 25 fps 生成时间戳。
     * 同时监听硬解报错日志，在连续硬解失败时触发向软解回退。
     */
    private fun onMpvLog(prefix: String, text: String) {
        if (released) return
        if (MpvBrokenPtsDetector.matches(prefix, text)) {
            var switchedToSoftware = false
            synchronized(brokenPtsDetector) {
                if (!canRepairBrokenPts || brokenPtsDetector.triggered) return
                val hwdecCurrent = MPVLib.getPropertyString("hwdec-current")
                if (hwdecCurrent.isNullOrEmpty() || hwdecCurrent == "no") return
                if (!brokenPtsDetector.onLog(prefix, text, SystemClock.elapsedRealtime())) return

                val fps = MPVLib.getPropertyDouble("container-fps")
                if (fps != null && fps in 1.0..240.0) {
                    setMpv("correct-pts", "no")
                    Log.w(COLOR_LOG_TAG, "broken video pts on hwdec=$hwdecCurrent fps=$fps; correct-pts=no")
                } else {
                    softwarePtsRepair = true
                    effectiveHwdec = PlayerPreferences.MPV_HARDWARE_DECODING_NONE
                    setMpv("hwdec", PlayerPreferences.MPV_HARDWARE_DECODING_NONE)
                    applyDecodeQueuePolicy(PlayerPreferences.MPV_HARDWARE_DECODING_NONE, asOptions = false)
                    switchedToSoftware = true
                    Log.w(COLOR_LOG_TAG, "broken video pts on hwdec=$hwdecCurrent fps=$fps; use software decoding")
                }
            }
            if (switchedToSoftware) {
                applySpeedPerformance(currentSpeed)
            }
            return
        }

        val action = synchronized(brokenPtsDetector) {
            if (!canRepairBrokenPts) return@synchronized MpvPlaybackHealthGuard.Action.None
            healthGuard.onLog(
                prefix = prefix,
                text = text,
                nowMs = SystemClock.elapsedRealtime(),
                hwdecCurrent = MPVLib.getPropertyString("hwdec-current"),
                canSoftwareFallback = canSoftwareFallbackNow(),
                cacheAheadMs = cacheAheadMs,
                thermalThrottled = thermalThrottled
            )
        }
        if (action != MpvPlaybackHealthGuard.Action.None) {
            applyHealthAction(action)
        }
    }

    private fun canSoftwareFallbackNow(): Boolean {
        return MpvCodecPolicy.canSoftwareDecodeSmoothly(
            mediaStreams = colorPolicyStreams,
            runtimeWidth = MPVLib.getPropertyInt("video-params/w"),
            runtimeHeight = MPVLib.getPropertyInt("video-params/h")
        )
    }

    private fun checkRuntimeSoftwareDecodeRequired() {
        if (released || effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_NONE) return
        val pixelFormat = MPVLib.getPropertyString("video-params/pixelformat")
        val codec = MPVLib.getPropertyString("video-codec")
        val width = MPVLib.getPropertyInt("video-params/w")
        val height = MPVLib.getPropertyInt("video-params/h")
        val needsSw = MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
            pixelFormat = pixelFormat,
            codec = codec,
            width = width,
            height = height
        )
        if (needsSw) {
            Log.w(
                PERFORMANCE_LOG_TAG,
                "runtime irregular video format detected (pixFmt=$pixelFormat codec=$codec size=${width}x${height}); switching to native software decoding"
            )
            applyHealthAction(MpvPlaybackHealthGuard.Action.FallbackToSoftware)
        }
    }

    override fun eventProperty(property: String) = Unit

    override fun eventProperty(property: String, value: String) = Unit

    override fun eventProperty(property: String, value: Long) {
        eventProperty(property, value.toDouble())
    }

    override fun eventProperty(property: String, value: Double) {
        when (property) {
            "time-pos" -> {
                // 回溯期间会读到目标之前的 PTS，不能把它作为续播进度写回服务器。
                if (ready) positionMs = (value * 1000.0).toLong().coerceAtLeast(0L)
                // 60~120fps 下合并健康检查、弱网衰减与性能日志为单次时钟门控，避免每帧多次系统调用与锁检查。
                val now = SystemClock.elapsedRealtime()
                if (now >= nextMaintenanceAtMs) {
                    nextMaintenanceAtMs = now + HEALTH_SAMPLE_INTERVAL_MS
                    evaluatePlaybackHealth(now)
                    maybeDecayWeakNetworkStallLevel(now)
                    logPlaybackPerformance(now)
                }
            }
            "duration" -> durationMs = (value * 1000.0).toLong().coerceAtLeast(0L)
            "demuxer-cache-duration" -> cacheAheadMs = (value * 1000.0).toLong().coerceAtLeast(0L)
            "container-fps" -> if (abs(value - videoFps) > 0.05) {
                videoFps = value
                val upgradedHighThroughput = MpvRenderLoad.isHighThroughputRuntime(
                    mediaStreams = colorPolicyStreams,
                    runtimeFps = value,
                    runtimeWidth = MPVLib.getPropertyInt("video-params/w"),
                    runtimeHeight = MPVLib.getPropertyInt("video-params/h")
                )
                if (upgradedHighThroughput && !highThroughputSource) {
                    highThroughputSource = true
                    setMpv(
                        "fbo-format",
                        MpvRenderLoad.fboFormatForDevice(
                            tier = deviceTier,
                            mediaStreams = colorPolicyStreams,
                            vrFlattenActive = vrShaderActive,
                            highThroughputSource = true,
                            thermalThrottled = thermalThrottled
                        )
                    )
                    if (
                        !runtimeSkipColorCopy &&
                        !requiresDolbyCopyPath() &&
                        effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY
                    ) {
                        runtimeSkipColorCopy = true
                        applyColorHwdec()
                        applyDolbyDecodeOptions(asOptions = false)
                        Log.i(COLOR_LOG_TAG, "runtime high-throughput fps=$value; switched mediacodec-copy to zero-copy")
                    }
                }
                applySurfaceFrameRate()
                applyRenderQuality()
            }
        }
    }

    private fun evaluatePlaybackHealth(now: Long = SystemClock.elapsedRealtime()) {
        if (released || !ready || !playWhenReady || pausedForCache || !canRepairBrokenPts) return
        if (now - lastHealthSampleAtMs < HEALTH_SAMPLE_INTERVAL_MS) return
        synchronized(brokenPtsDetector) {
            if (!canRepairBrokenPts || now - lastHealthSampleAtMs < HEALTH_SAMPLE_INTERVAL_MS) return
            lastHealthSampleAtMs = now
        }
        val voDrops = MPVLib.getPropertyInt("frame-drop-count")?.toLong() ?: 0L
        val decoderDrops = MPVLib.getPropertyInt("decoder-frame-drop-count")?.toLong() ?: 0L
        val dropsIncreased = (lastSampledVoDrops >= 0L && voDrops > lastSampledVoDrops) ||
            (lastSampledDecDrops >= 0L && decoderDrops > lastSampledDecDrops)
        lastSampledVoDrops = voDrops
        lastSampledDecDrops = decoderDrops
        healthFullCheckTick++
        // 正常零掉帧时避免频繁同步查询 avsync/hwdec-current 争抢 mpv 核心锁；仅掉帧或低频巡检时查询。
        val needsFullCheck = dropsIncreased || healthFullCheckTick >= 4
        if (needsFullCheck) healthFullCheckTick = 0
        val avSyncAbs = if (needsFullCheck) MPVLib.getPropertyDouble("avsync")?.let(::abs) else null
        val hwdecCurrent = if (needsFullCheck) MPVLib.getPropertyString("hwdec-current") else effectiveHwdec
        val fastActive = synchronized(renderQualityLock) { fastRenderApplied == true }
        val sample = MpvPlaybackHealthGuard.Sample(
            nowMs = now,
            voDrops = voDrops,
            decoderDrops = decoderDrops,
            avSyncAbsSec = avSyncAbs,
            cacheAheadMs = cacheAheadMs,
            hwdecCurrent = hwdecCurrent,
            fastRenderActive = fastActive,
            canSoftwareFallback = if (dropsIncreased) canSoftwareFallbackNow() else false,
            playbackSpeed = currentSpeed,
            thermalThrottled = thermalThrottled
        )
        val action = synchronized(brokenPtsDetector) {
            if (!canRepairBrokenPts) MpvPlaybackHealthGuard.Action.None else healthGuard.onSample(sample)
        }
        if (action != MpvPlaybackHealthGuard.Action.None) {
            applyHealthAction(action)
        }
    }

    private fun applyHealthAction(action: MpvPlaybackHealthGuard.Action) {
        when (action) {
            MpvPlaybackHealthGuard.Action.None -> Unit
            MpvPlaybackHealthGuard.Action.DegradeRender -> {
                runtimeFastRender = true
                applyRenderQuality(force = true)
                applySpeedPerformance(currentSpeed)
                Log.w(PERFORMANCE_LOG_TAG, "health guard: degraded render to fast scaler")
            }
            MpvPlaybackHealthGuard.Action.SwitchCopyToZeroCopy -> {
                if (requiresDolbyCopyPath()) {
                    Log.w(PERFORMANCE_LOG_TAG, "health guard: kept mediacodec-copy to preserve Dolby Vision color")
                    return
                }
                runtimeSkipColorCopy = true
                applyColorHwdec()
                applyDolbyDecodeOptions(asOptions = false)
                Log.w(PERFORMANCE_LOG_TAG, "health guard: switched mediacodec-copy to zero-copy")
            }
            MpvPlaybackHealthGuard.Action.FallbackToSoftware -> {
                runtimeSoftwareFallback = true
                applyColorHwdec()
                applyDolbyDecodeOptions(asOptions = false)
                applySpeedPerformance(currentSpeed)
                Log.w(PERFORMANCE_LOG_TAG, "health guard: fell back to native software decoding")
            }
        }
    }

    /**
     * 低频诊断：缓存耗尽与有缓存却掉帧是不同瓶颈。计数为累计值，应比较相邻采样的增量。
     * 不记录播放地址、headers、文件名或账号；未知属性保留 null，不能当作没有掉帧。
     */
    private fun logPlaybackPerformance(now: Long = SystemClock.elapsedRealtime()) {
        if (released) return
        if (now - lastPerformanceLogMs < PERFORMANCE_LOG_INTERVAL_MS) return
        lastPerformanceLogMs = now
        Log.i(
            PERFORMANCE_LOG_TAG,
            "hwdec=${MPVLib.getPropertyString("hwdec-current")} " +
                "sourceFps=$videoFps speed=$currentSpeed bufferMs=$cacheAheadMs " +
                "pausedForCache=${MPVLib.getPropertyString("paused-for-cache")} " +
                "inputBps=${MPVLib.getPropertyString("cache-speed")} " +
                "resumeSeconds=${MPVLib.getPropertyString("cache-pause-wait")} " +
                "prebuffer=${MPVLib.getPropertyString("cache-pause-initial")} " +
                "readerIdle=${MPVLib.getPropertyString("demuxer-cache-idle")} " +
                "voDrops=${MPVLib.getPropertyString("frame-drop-count")} " +
                "decoderDrops=${MPVLib.getPropertyString("decoder-frame-drop-count")} " +
                "avsync=${MPVLib.getPropertyString("avsync")} " +
                "thermal=$thermalThrottled"
        )
    }

    /** mpv 估算的实际输出帧率（`estimated-vf-fps`）；未知时为 null。OSD「实时帧率」使用。 */
    fun estimatedFrameRate(): Double? {
        if (released) return null
        return MPVLib.getPropertyString("estimated-vf-fps")?.toDoubleOrNull()?.takeIf { it > 0 }
    }

    /**
     * 向系统声明视频帧率，让屏幕切到能整除它的刷新率（60fps → 60/120Hz，24fps → 120Hz）。
     *
     * mpv 直接往 SurfaceView 送帧，不像 ExoPlayer 会自动调用 `Surface.setFrameRate`；高刷手机常驻 90Hz 时，
     * 60fps 片源只能按 1、2、1、2 个 vsync 交替上屏（11ms / 22ms），平移镜头明显抖动卡顿。
     * 倍速时按实际上屏帧率声明（见 [MpvPlaybackTuning.surfaceFrameRate]）。
     * 只在无缝切换时生效（同一显示模式组内切换不黑屏）；帧率未知或异常时不声明，交给系统默认策略。
     */
    private fun applySurfaceFrameRate() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return
        val surface = attachedSurface ?: return
        val fps = MpvPlaybackTuning.surfaceFrameRate(videoFps, currentSpeed) ?: return
        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                surface.setFrameRate(
                    fps,
                    Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                    Surface.CHANGE_FRAME_RATE_ONLY_IF_SEAMLESS
                )
            } else {
                surface.setFrameRate(fps, Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
            }
        }.onSuccess {
            Log.i(COLOR_LOG_TAG, "surface frame rate=$fps")
        }.onFailure { error ->
            Log.w(COLOR_LOG_TAG, "surface setFrameRate($fps) failed", error)
        }
    }

    /** 解除帧率声明，避免 Surface 复用到下一段播放（或画面离开后）仍锁定刷新率。 */
    private fun clearSurfaceFrameRate() {
        val surface = attachedSurface ?: return
        attachedSurface = null
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R || !surface.isValid) return
        runCatching { surface.setFrameRate(0f, Surface.FRAME_RATE_COMPATIBILITY_DEFAULT) }
    }

    override fun eventProperty(property: String, value: Boolean) {
        when (property) {
            "paused-for-cache" -> {
                pausedForCache = value
                Log.i(PERFORMANCE_LOG_TAG, "paused-for-cache=$value bufferMs=$cacheAheadMs stallLevel=$weakNetworkStallLevel")
                if (value) {
                    onPausedForCacheEntered()
                    listener.onBuffering()
                } else if (ready && MPVLib.getPropertyBoolean("seeking") != true) {
                    listener.onReady()
                }
            }
            "eof-reached" -> {
                if (value) {
                    val posMs = currentPosition
                    if (pendingRemoteHttpPlayback && durationMs > 60_000L && posMs in 0L until (durationMs - 15_000L)) {
                        listener.onPrematureEof(posMs)
                    } else {
                        listener.onEnded()
                    }
                }
            }
        }
    }

    override fun event(eventId: Int) {
        when (eventId) {
            MpvEvent.MPV_EVENT_END_FILE -> {
                synchronized(brokenPtsDetector) { canRepairBrokenPts = false }
                closeRetiringDescriptor()
                descriptorFallbackCommand?.let { command ->
                    descriptorFallbackCommand = null
                    runCatching { playbackDescriptor?.close() }
                    playbackDescriptor = null
                    MPVLib.command(command)
                }
            }
            MpvEvent.MPV_EVENT_FILE_LOADED -> {
                descriptorFallbackCommand = null
                closeRetiringDescriptor()
                synchronized(brokenPtsDetector) { canRepairBrokenPts = true }
                durationMs = (MPVLib.getPropertyDouble("duration")?.times(1000.0))
                    ?.toLong()
                    ?.coerceAtLeast(0L)
                    ?: 0L
                pendingSubtitleUrls
                    .filterNot { subtitleUrl -> subtitleUrl == pendingSelectedSubtitleUrl }
                    .forEach { subtitleUrl ->
                        addSubtitleTrack(subtitleUrl, "auto")
                    }
                pendingSelectedSubtitleUrl?.let { subtitleUrl ->
                    addSubtitleTrack(subtitleUrl, "select")
                }
                if (pendingSelectedSubtitleUrl == null) {
                    pendingSubtitleTrackId?.let { trackId ->
                        MPVLib.setPropertyString("sid", trackId)
                    }
                }
                pendingSubtitleUrls = emptyList()
                pendingSelectedSubtitleUrl = null
                pendingSubtitleTrackId = null
                refreshVideoDisplayAspect()
                applySubtitlePreferences()
                applyDolbyDecodeOptions(asOptions = false)
                applyDolbyRuntimeOptions()
                checkRuntimeSoftwareDecodeRequired()
                logHwdecColor("FILE_LOADED")
                logSubtitleTracks("FILE_LOADED")
            }
            MpvEvent.MPV_EVENT_SEEK -> {
                val now = SystemClock.elapsedRealtime()
                if (ready) restartStartedAtMs = now
                stallSeekGraceUntilMs = now + STALL_SEEK_GRACE_MS
                ready = false
                cacheAheadMs = 0L
                synchronized(brokenPtsDetector) {
                    lastHealthSampleAtMs = 0L
                    healthGuard.onReadyOrSeek(SystemClock.elapsedRealtime())
                }
                nextMaintenanceAtMs = 0L
                listener.onBuffering()
            }
            MpvEvent.MPV_EVENT_PLAYBACK_RESTART -> {
                // 旧的 restart 事件可能在下一次 seek 已开始后才送达。
                if (MPVLib.getPropertyBoolean("seeking") == true) return
                val firstReady = !ready
                MPVLib.getPropertyDouble("time-pos")?.let {
                    positionMs = (it * 1000.0).toLong().coerceAtLeast(0L)
                }
                ready = true
                pausedForCache = MPVLib.getPropertyBoolean("paused-for-cache") == true
                synchronized(brokenPtsDetector) {
                    lastHealthSampleAtMs = 0L
                    healthGuard.onReadyOrSeek(SystemClock.elapsedRealtime())
                }
                nextMaintenanceAtMs = 0L
                if (playWhenReady) {
                    MPVLib.setPropertyBoolean("pause", false)
                }
                if (pausedForCache) listener.onBuffering() else listener.onReady()
                if (firstReady) {
                    Log.i(
                        PERFORMANCE_LOG_TAG,
                        "ready positionMs=$positionMs waitMs=${SystemClock.elapsedRealtime() - restartStartedAtMs}"
                    )
                    logSubtitleTracks("READY")
                }
            }
            MpvEvent.MPV_EVENT_VIDEO_RECONFIG -> {
                if (refreshVideoDisplayAspect()) {
                    applySubtitleWindowMargins()
                    applySubtitleLayout()
                }
                applyDolbyRuntimeOptions()
                checkRuntimeSoftwareDecodeRequired()
                logHwdecColor("VIDEO_RECONFIG")
            }
            MpvEvent.MPV_EVENT_SHUTDOWN -> Unit
            else -> Unit
        }
    }

    private fun configureMpv() {
        val shaderCacheDir = appContext.cacheDir.resolve("mpv-shaders")
        shaderCacheDir.mkdirs()

        MPVLib.setOptionString("gpu-shader-cache", "yes")
        MPVLib.setOptionString("gpu-shader-cache-dir", shaderCacheDir.path)
        MPVLib.setOptionString("icc-cache-dir", shaderCacheDir.path)
        MPVLib.setOptionString("config", "no")
        MPVLib.setOptionString("load-scripts", "no")
        MPVLib.setOptionString("load-auto-profiles", "no")
        MPVLib.setOptionString("load-stats-overlay", "no")
        MPVLib.setOptionString("load-console", "no")
        MPVLib.setOptionString("load-commands", "no")
        MPVLib.setOptionString("load-select", "no")
        MPVLib.setOptionString("load-positioning", "no")
        // 关闭客户端完全不使用的内置 OSD、键鼠输入与音频封面流，消除逐帧 OSD 检查与初始化开销（画面效果不变）。
        MPVLib.setOptionString("osc", "no")
        MPVLib.setOptionString("osd-bar", "no")
        MPVLib.setOptionString("osd-level", "0")
        MPVLib.setOptionString("audio-display", "no")
        MPVLib.setOptionString("input-default-bindings", "no")
        MPVLib.setOptionString("input-vo-keyboard", "no")
        MPVLib.setOptionString("input-cursor", "no")

        val startFast = deviceTier == MpvDeviceTier.LOW || thermalThrottled
        val upscaleFilter = if (startFast) MpvRenderLoad.FAST_SCALER else playerPreferences.getMpvUpscaleFilter()
        val downscaleFilter = if (startFast) MpvRenderLoad.FAST_SCALER else playerPreferences.getMpvDownscaleFilter()
        val deband = !startFast && playerPreferences.getMpvDeband()

        MPVLib.setOptionString("profile", "fast")
        MPVLib.setOptionString("terminal", "no")
        // vo=error：GPU 着色器编译失败只在 vo 层报错；vd=warn 用于捕获硬解异常回退；sub 降到 warn 消除每句字幕的 JNI 日志风暴。
        MPVLib.setOptionString("msg-level", "all=no,cplayer=warn,ffmpeg=error,vd=warn,sub=warn,demux=warn,vo=error")
        MPVLib.setOptionString("vo", "null")
        MPVLib.setOptionString("gpu-api", "opengl")
        MPVLib.setOptionString("gpu-context", "android")
        MPVLib.setOptionString("opengl-es", "yes")
        MPVLib.setOptionString("swapchain-depth", MpvRenderLoad.swapchainDepth(deviceTier).toString())
        // 延迟 1 帧回读 HDR 峰值，消除 GPU 管线每帧同步等待（画质无损）；软解启用直接渲染减少帧拷贝。
        MPVLib.setOptionString("allow-delayed-peak-detect", "yes")
        MPVLib.setOptionString("demuxer-thread", "yes")
        MPVLib.setOptionString("vd-lavc-dr", "yes")
        MPVLib.setOptionString(
            "hwdec-extra-frames",
            when (deviceTier) {
                MpvDeviceTier.LOW -> "4"
                MpvDeviceTier.MID -> "6"
                MpvDeviceTier.HIGH -> "8"
            }
        )
        MPVLib.setOptionString("scale", upscaleFilter)
        MPVLib.setOptionString("dscale", downscaleFilter)
        MPVLib.setOptionString("cscale", MpvRenderLoad.FAST_SCALER)
        MPVLib.setOptionString("deband", if (deband) "yes" else "no")
        if (startFast) {
            MPVLib.setOptionString("dither-depth", "no")
            MPVLib.setOptionString("correct-downscaling", "no")
            MPVLib.setOptionString("linear-downscaling", "no")
            MPVLib.setOptionString("sigmoid-upscaling", "no")
            MPVLib.setOptionString("fbo-format", MpvRenderLoad.HEAVY_FBO_FORMAT)
        }
        MPVLib.setOptionString("target-prim", playerPreferences.getMpvTargetPrim())
        MPVLib.setOptionString("target-trc", playerPreferences.getMpvTargetTrc())
        MPVLib.setOptionString("video-output-levels", playerPreferences.getMpvOutputLevels())
        MPVLib.setOptionString(
            "hdr-compute-peak",
            if (!startFast && playerPreferences.getMpvDynamicPeak()) "yes" else "no"
        )
        applyDolbyDecodeOptions(asOptions = true)
        MPVLib.setOptionString("tscale", "oversample")
        MPVLib.setOptionString("autosync", "30")
        applySpeedPerformance(1.0, asOptions = true)
        MPVLib.setOptionString("ao", audioOutput)
        MPVLib.setOptionString("ad-queue-enable", "yes")
        MPVLib.setOptionString("ad-queue-max-secs", "1")
        MPVLib.setOptionString("ad-queue-max-bytes", "16MiB")
        MPVLib.setOptionString("hwdec", MpvCodecPolicy.runtimeHwdecOption(hardwareDecoding))
        MPVLib.setOptionString("hwdec-codecs", MpvCodecPolicy.resolveHardwareCodecs())
        MPVLib.setOptionString("hwdec-software-fallback", "5")
        MPVLib.setOptionString("vd-lavc-threads", MpvCodecPolicy.softwareDecodeThreads().toString())
        MPVLib.setOptionString("vd-lavc-check-hw-profile", "yes")
        applyDecodeQueuePolicy(hardwareDecoding, asOptions = true)
        MPVLib.setOptionString("tls-verify", "no")
        MPVLib.setOptionString("keep-open", "no")
        MPVLib.setOptionString("cache", "yes")
        MPVLib.setOptionString("force-seekable", "yes")
        MPVLib.setOptionString("network-timeout", "30")
        MPVLib.setOptionString("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_on_http_error=4xx,5xx,reconnect_delay_max=10")
        MPVLib.setOptionString("stream-buffer-size", if (deviceTier == MpvDeviceTier.LOW) "4MiB" else "8MiB")
        applyCachePolicy(asOptions = true)
        MPVLib.setOptionString("index", "default")
        MPVLib.setOptionString("hr-seek", "yes")
        // 不强制 lavf：MPV 原生 MKV demuxer 才能稳定保留内嵌 ASS、附件字体与容器 PTS。
        MPVLib.setOptionString("demuxer-mkv-probe-start-time", "no")
        MPVLib.setOptionString("demuxer-mkv-probe-video-duration", "no")
        // 沿用 mpv 的索引回溯策略与窗口；强制回读 60 秒会让网盘上的高码率 MKV 跳转等待上百秒。
        MPVLib.setOptionString("demuxer-mkv-subtitle-preroll", "index")
        // 音轨/字幕轨选择依赖完整流信息，不能用 nostreams 牺牲正确性换取少量探测速度。
        MPVLib.setOptionString("demuxer-lavf-probe-info", "yes")
        MPVLib.setOptionString("demuxer-lavf-probesize", "5MiB")
        MPVLib.setOptionString("demuxer-lavf-analyzeduration", "5")
        MPVLib.setOptionString("demuxer-lavf-o", "fflags=+discardcorrupt+genpts")
        MPVLib.setOptionString("sub-ass", if (playerPreferences.isSubtitleAssCompatible()) "yes" else "no")
        MPVLib.setOptionString("embeddedfonts", "yes")
        MPVLib.setOptionString("sub-ass-use-video-data", "aspect-ratio")
        MPVLib.setOptionString("sub-scale-with-window", "no")
        MPVLib.setOptionString("sub-font-size", "55")
        MPVLib.setOptionString("keepaspect", "yes")
        applySubtitleWindowMargins()
        configureSubtitleFonts()
        MPVLib.setOptionString("ytdl", "no")
        applySubtitlePreferences()
    }

    @OptIn(UnstableApi::class)
    fun refreshCachePolicy() {
        if (!released) {
            applyCachePolicy(asOptions = false)
            if (pendingRemoteHttpPlayback) {
                MPVLib.setPropertyString("cache", "yes")
                MPVLib.setPropertyString("force-seekable", "yes")
            }
        }
    }

    @OptIn(UnstableApi::class)
    private fun applyRemoteStreamOptions(remoteHttpPlayback: Boolean) {
        if (remoteHttpPlayback) {
            setMpv("demuxer-lavf-probesize", "5MiB")
            setMpv("demuxer-lavf-analyzeduration", "5")
            setMpv("demuxer-lavf-probe-info", "yes")
            MPVLib.setPropertyString("cache", "yes")
            MPVLib.setPropertyString("force-seekable", "yes")
            applyCachePolicy(asOptions = false)
        } else {
            // 服务端静态流同样是 HTTP，MKV 的字幕轨/字体附件可能超过 64KiB 探测窗口。
            setMpv("demuxer-lavf-probesize", "5MiB")
            setMpv("demuxer-lavf-analyzeduration", "5")
            setMpv("demuxer-lavf-probe-info", "yes")
        }
    }

    private fun applyDolbyDecodeOptions(asOptions: Boolean) {
        val deviceSupport = HdrCapabilityManager.getDeviceHdrSupport(appContext)
        val options = DolbyVisionMpv.decodeOptions(
            convertDv7ToDv81 = playerPreferences.isDolbyDv7ToDv81Enabled(),
            deviceSupportsDolbyVision = deviceSupport == HdrCapabilityManager.HdrSupport.DOLBY_VISION
        )
        // operating_rate 是 MediaCodec 解码器的私有选项，软解不认，只在有效硬解路径时附加。
        val operatingRate = MpvRenderLoad.decoderOperatingRateForDevice(
            tier = deviceTier,
            mediaStreams = colorPolicyStreams,
            sourceBitrate = sourceBitrate,
            runtimeFps = videoFps
        )
            ?.takeIf { effectiveHwdec != PlayerPreferences.MPV_HARDWARE_DECODING_NONE }
            ?.let { "operating_rate=$it" }
        val vdLavcO = listOfNotNull(options.vdLavcO.takeIf { it.isNotBlank() }, operatingRate).joinToString(",")
        Log.i(
            DOLBY_LOG_TAG,
            "decode path=${options.playbackPath} vf=${options.vf.ifBlank { "<none>" }} " +
                "vd-lavc-o=${vdLavcO.ifBlank { "<none>" }}"
        )
        val vf = if (runtimeSkipColorCopy || thermalThrottled || !MpvRenderLoad.allowsCopyColorPath(deviceTier, colorPolicyStreams)) {
            options.vf
        } else {
            HevcHwdecColor.composedVf(options.vf, colorPolicyStreams)
        }
        Log.i(
            COLOR_LOG_TAG,
            "hwdec=${MPVLib.getPropertyString("hwdec")} vf=${vf.ifBlank { "<none>" }} " +
                "colorCopy=${!runtimeSkipColorCopy && HevcHwdecColor.needsCopyColorPath(colorPolicyStreams)}"
        )
        if (asOptions) {
            MPVLib.setOptionString("vf", vf)
            MPVLib.setOptionString("vd-lavc-o", vdLavcO)
        } else {
            setMpv("vf", vf)
            setMpv("vd-lavc-o", vdLavcO)
        }
    }

    private fun applyDolbyRuntimeOptions(force: Boolean = false) {
        if (released) return
        val codec = MPVLib.getPropertyString("video-codec")
        val format = MPVLib.getPropertyString("video-format")
        val colorMatrix = MPVLib.getPropertyString("video-params/colormatrix")
        val detectedRuntimeDv = DolbyVisionMpv.isDolbyVisionTrack(
            codec = codec,
            format = format,
            doviFlag = null,
            colorMatrix = colorMatrix
        )
        val detectedRuntimeCopy = DolbyVisionMpv.isDolbyVisionColorMatrix(colorMatrix)
        var policyChanged = false
        if (detectedRuntimeDv && !runtimeDolbyVision) {
            runtimeDolbyVision = true
            policyChanged = true
        }
        if (detectedRuntimeCopy && !runtimeDolbyVisionCopyRequired) {
            runtimeDolbyVisionCopyRequired = true
            policyChanged = true
        }
        if (policyChanged) {
            updateDolbyVideoOutput()
            applyColorHwdec()
        }
        val isDolbyVision = detectedRuntimeDv || DolbyVisionMpv.isDolbyVisionStream(colorPolicyStreams)
        val options = DolbyVisionMpv.runtimeOptions(
            isDolbyVisionContent = isDolbyVision,
            brightnessEnhancement = playerPreferences.isDolbyBrightnessEnhancementEnabled(),
            dynamicPeakEnabled = playerPreferences.getMpvDynamicPeak()
        )
        val fastActive = synchronized(renderQualityLock) { fastRenderApplied == true }
        val hdrComputePeak = if (fastActive) "no" else options.hdrComputePeak
        if (!force && options.playbackPath == lastDolbyRuntimePath && !fastActive) {
            return
        }
        lastDolbyRuntimePath = options.playbackPath
        Log.i(
            DOLBY_LOG_TAG,
            "runtime path=${options.playbackPath} hdr-compute-peak=$hdrComputePeak " +
                "tone-mapping-max-boost=${options.toneMappingMaxBoost}"
        )
        setMpv("hdr-compute-peak", hdrComputePeak)
        setMpv("tone-mapping-max-boost", options.toneMappingMaxBoost)
    }

    private fun applyHttpRequestHeaders(requestHeaders: Map<String, String>) {
        // User-Agent 走 mpv 专用 user-agent 属性，其余头走 http-header-fields，避免部分 CDN 收到重复 UA 或默认 lavf UA。
        setMpv("user-agent", MPVPlayer.userAgent(requestHeaders).orEmpty())
        setMpv("http-header-fields", MPVPlayer.httpHeaderFields(requestHeaders, excludeUserAgent = true).orEmpty())
    }

    private fun resetWeakNetworkStallState() {
        val now = SystemClock.elapsedRealtime()
        synchronized(stallStateLock) {
            recentStallTimestamps.clear()
            weakNetworkStallLevel = 0
            stallSeekGraceUntilMs = now + STALL_SEEK_GRACE_MS
            lastStallOrRecoveryAtMs = now
        }
    }

    @OptIn(UnstableApi::class)
    private fun onPausedForCacheEntered() {
        if (released || !ready || !playWhenReady) return
        val now = SystemClock.elapsedRealtime()
        if (now < stallSeekGraceUntilMs || MPVLib.getPropertyBoolean("seeking") == true) return
        val observedSpeed = MPVLib.getPropertyDouble("cache-speed")
        val nextLevel = synchronized(stallStateLock) {
            while (recentStallTimestamps.isNotEmpty() && now - recentStallTimestamps.first() > WEAK_NETWORK_STALL_WINDOW_MS) {
                recentStallTimestamps.removeFirst()
            }
            recentStallTimestamps.addLast(now)
            lastStallOrRecoveryAtMs = now
            val computed = MpvPlaybackTuning.weakNetworkStallLevel(
                recentStallCount = recentStallTimestamps.size,
                sourceBitrateBps = sourceBitrate,
                observedSpeedBytesPerSec = observedSpeed
            )
            weakNetworkStallLevel = maxOf(weakNetworkStallLevel, computed)
            weakNetworkStallLevel
        }
        applyCachePolicy(asOptions = false, initialLoad = false)
        listener.onWeakNetworkStall(nextLevel)
    }

    @OptIn(UnstableApi::class)
    private fun maybeDecayWeakNetworkStallLevel(now: Long = SystemClock.elapsedRealtime()) {
        if (released || weakNetworkStallLevel <= 0 || pausedForCache || !ready || !playWhenReady) return
        if (cacheAheadMs < WEAK_NETWORK_RECOVERY_BUFFER_MS) return
        val decayed = synchronized(stallStateLock) {
            if (weakNetworkStallLevel <= 0 || now - lastStallOrRecoveryAtMs < WEAK_NETWORK_RECOVERY_MS) {
                return
            }
            weakNetworkStallLevel = (weakNetworkStallLevel - 1).coerceAtLeast(0)
            lastStallOrRecoveryAtMs = now
            if (weakNetworkStallLevel == 0) {
                recentStallTimestamps.clear()
            }
            weakNetworkStallLevel
        }
        applyCachePolicy(asOptions = false, initialLoad = false)
        listener.onWeakNetworkStall(decayed)
    }

    @OptIn(UnstableApi::class)
    private fun applyCachePolicy(asOptions: Boolean, initialLoad: Boolean = false) {
        val budget = PlayerUtils.playbackCacheBudget(appContext, playerPreferences)
        val cacheTimeSeconds = budget.cacheTimeSeconds.toString()
        val hasDiskCache = playbackDescriptor != null
        val stallLevel = weakNetworkStallLevel
        val pauseWait = MpvPlaybackTuning.cachePauseWaitSeconds(
            bitrate = sourceBitrate,
            cacheTimeSeconds = budget.cacheTimeSeconds,
            hasDiskCache = hasDiskCache,
            stallLevel = stallLevel,
            forwardCacheMb = budget.cacheSizeMb
        )
        activeCachePauseWaitSeconds = pauseWait
        val cacheSize = "${budget.cacheSizeMb}MiB"
        val backCacheMb = MpvPlaybackTuning.demuxerBackCacheMb(
            forwardCacheMb = budget.cacheSizeMb,
            hasDiskCache = hasDiskCache
        )
        val backCacheSize = "${backCacheMb}MiB"
        if (asOptions) {
            MPVLib.setOptionString("cache-secs", cacheTimeSeconds)
            MPVLib.setOptionString("demuxer-readahead-secs", cacheTimeSeconds)
            MPVLib.setOptionString("demuxer-max-bytes", cacheSize)
            MPVLib.setOptionString("demuxer-max-back-bytes", backCacheSize)
            MPVLib.setOptionString("cache-pause-wait", pauseWait.toString())
        } else {
            MPVLib.setPropertyString("cache-secs", cacheTimeSeconds)
            MPVLib.setPropertyString("demuxer-readahead-secs", cacheTimeSeconds)
            MPVLib.setPropertyString("demuxer-max-bytes", cacheSize)
            MPVLib.setPropertyString("demuxer-max-back-bytes", backCacheSize)
            MPVLib.setPropertyString("cache-pause-wait", pauseWait.toString())
            if (initialLoad) {
                MPVLib.setPropertyBoolean(
                    "cache-pause-initial",
                    MpvPlaybackTuning.shouldPrebufferOnStart(sourceBitrate, pauseWait)
                )
            }
        }
        Log.i(
            PERFORMANCE_LOG_TAG,
            "cachePolicy maxMiB=${budget.cacheSizeMb} backMiB=$backCacheMb resumeSeconds=$pauseWait " +
                "stallLevel=$stallLevel bitrate=$sourceBitrate"
        )
    }

    private fun addSubtitleTrack(url: String, flags: String) {
        MPVLib.command(arrayOf("sub-add", url, flags, "ASS"))
    }

    private fun configureSubtitleFonts() {
        val fontsDir = appContext.filesDir.resolve("mpv-fonts").apply { mkdirs() }
        val cacheDir = appContext.cacheDir.resolve("fontconfig").apply { mkdirs() }
        val fallback = installFallbackSubtitleFont(fontsDir)
        val fontsConf = appContext.filesDir.resolve("mpv/fonts.conf")
        val desiredFontsConf = """
            <?xml version="1.0"?>
            <!DOCTYPE fontconfig SYSTEM "fonts.dtd">
            <fontconfig>
              <dir>/system/fonts</dir>
              <dir>/product/fonts</dir>
              <dir>${fontsDir.path}</dir>
              <cachedir>${cacheDir.path}</cachedir>
            </fontconfig>
            """.trimIndent()
        // 内容未变时不覆写，避免更新文件 mtime 触发 fontconfig 每次起播重建字体缓存。
        val existingFontsConf = runCatching { if (fontsConf.exists()) fontsConf.readText() else null }.getOrNull()
        if (existingFontsConf != desiredFontsConf) {
            fontsConf.parentFile?.mkdirs()
            fontsConf.writeText(desiredFontsConf)
        }
        runCatching { Os.setenv("FONTCONFIG_FILE", fontsConf.absolutePath, true) }
        MPVLib.setOptionString("sub-fonts-dir", fontsDir.path)
        MPVLib.setOptionString("osd-fonts-dir", fontsDir.path)
        subtitleFontFamily = fallback?.family ?: "sans-serif"
        MPVLib.setOptionString("sub-font", subtitleFontFamily)
        Log.i(
            SUBTITLE_LOG_TAG,
            "subtitle font family=$subtitleFontFamily file=${fallback?.file?.name ?: "none"}"
        )
    }

    private fun installFallbackSubtitleFont(fontsDir: File): InstalledSubtitleFont? {
        val candidates = listOf(
            "Droid Sans Fallback" to listOf(
                "/system/fonts/DroidSansFallback.ttf",
                "/system/fonts/DroidSansFallbackFull.ttf"
            ),
            "Noto Sans CJK SC" to listOf(
                "/system/fonts/NotoSansSC-Regular.otf",
                "/system/fonts/NotoSansSC-Regular.ttf",
                "/system/fonts/NotoSansCJKsc-Regular.otf",
                "/system/fonts/NotoSansCJK-Regular.ttc",
                "/product/fonts/NotoSansCJK-Regular.ttc"
            ),
            "MiSans" to listOf(
                "/system/fonts/MiSans-Regular.ttf",
                "/system/fonts/MiSansVF.ttf",
                "/system/fonts/MiSans.ttf",
                "/product/fonts/MiSansVF.ttf"
            )
        )
        val match = candidates.firstNotNullOfOrNull { (family, paths) ->
            paths.firstOrNull { path -> File(path).exists() }?.let { family to File(it) }
        } ?: return null
        val (family, source) = match
        val target = File(fontsDir, source.name)
        if (!target.exists()) {
            val linked = runCatching {
                Os.symlink(source.absolutePath, target.absolutePath)
                true
            }.getOrDefault(false)
            if (!linked) {
                return InstalledSubtitleFont(family, source)
            }
        }
        return InstalledSubtitleFont(family, if (target.exists()) target else source)
    }

    private data class InstalledSubtitleFont(
        val family: String,
        val file: File
    )

    private fun logSubtitleTracks(stage: String) {
        val count = MPVLib.getPropertyInt("track-list/count") ?: 0
        val tracks = buildList {
            for (index in 0 until count) {
                val type = MPVLib.getPropertyString("track-list/$index/type") ?: continue
                if (type != "sub") continue
                add(
                    "id=${MPVLib.getPropertyString("track-list/$index/id")} " +
                        "codec=${MPVLib.getPropertyString("track-list/$index/codec")} " +
                        "lang=${MPVLib.getPropertyString("track-list/$index/lang")} " +
                        "title=${MPVPlayer.redactPlaybackSecret(MPVLib.getPropertyString("track-list/$index/title"))} " +
                        "selected=${MPVLib.getPropertyBoolean("track-list/$index/selected")} " +
                        "external=${MPVLib.getPropertyBoolean("track-list/$index/external")}"
                )
            }
        }
        Log.i(
            SUBTITLE_LOG_TAG,
            "$stage sid=${MPVLib.getPropertyString("sid")} " +
                "vis=${MPVLib.getPropertyString("sub-visibility")} " +
                "override=${MPVLib.getPropertyString("sub-ass-override")} " +
                "probe=${MPVLib.getPropertyString("demuxer-lavf-probe-info")} " +
                "font=${MPVLib.getPropertyString("sub-font")} " +
                "text=${MPVPlayer.redactPlaybackSecret(MPVLib.getPropertyString("sub-text")?.take(80))} " +
                "tracks=$tracks"
        )
    }

    /**
     * 写入 mpv 选项/属性：初始化前走 setOptionString，初始化后走单次 setPropertyString，
     * 并通过值缓存跳过幂等重复写入，消除双写造成的冗余 JNI 与核心锁争用及滤镜/字幕重建。
     */
    private fun setMpv(name: String, value: String) {
        if (name != "vo" && name != "glsl-shader-opts") {
            synchronized(propertyCacheLock) {
                if (appliedProperties[name] == value) return
                appliedProperties[name] = value
            }
        }
        if (mpvInitialized) {
            MPVLib.setPropertyString(name, value)
        } else {
            MPVLib.setOptionString(name, value)
        }
    }

    private fun mpvColor(color: String, opacityPercent: Int): String {
        val rgb = when (color) {
            PlayerPreferences.SUBTITLE_TEXT_COLOR_YELLOW -> "FFFF00"
            PlayerPreferences.SUBTITLE_TEXT_COLOR_GREEN -> "00FF00"
            PlayerPreferences.SUBTITLE_TEXT_COLOR_CYAN -> "00FFFF"
            PlayerPreferences.SUBTITLE_TEXT_COLOR_BLACK -> "000000"
            else -> "FFFFFF"
        }
        return "#${alphaHex(opacityPercent)}$rgb"
    }

    private fun mpvBackgroundColor(color: String): String {
        return when (color) {
            PlayerPreferences.SUBTITLE_BACKGROUND_BLACK -> "#CC000000"
            PlayerPreferences.SUBTITLE_BACKGROUND_WHITE -> "#CCFFFFFF"
            else -> "#00000000"
        }
    }

    private fun effectiveVideoAspect(): Float {
        val raw = videoDisplayAspect.takeIf { it.isFinite() && it > 0.1f } ?: PlayerPreferences.DEFAULT_VIDEO_ASPECT
        return if (videoRotationDegrees % 180 != 0) (1f / raw).coerceIn(0.2f, 5f) else raw.coerceIn(0.2f, 5f)
    }

    private fun refreshVideoDisplayAspect(): Boolean {
        if (released) return false
        val propAspect = runCatching { MPVLib.getPropertyDouble("video-params/aspect") }.getOrNull()
        val aspect = when {
            propAspect != null && propAspect.isFinite() && propAspect > 0.1 -> propAspect.toFloat()
            else -> {
                val dw = runCatching { MPVLib.getPropertyInt("dwidth") }.getOrNull()
                    ?: runCatching { MPVLib.getPropertyInt("video-params/w") }.getOrNull()
                    ?: 0
                val dh = runCatching { MPVLib.getPropertyInt("dheight") }.getOrNull()
                    ?: runCatching { MPVLib.getPropertyInt("video-params/h") }.getOrNull()
                    ?: 0
                if (dw > 0 && dh > 0) dw.toFloat() / dh.toFloat() else PlayerPreferences.DEFAULT_VIDEO_ASPECT
            }
        }.coerceIn(0.2f, 5f)
        if (kotlin.math.abs(aspect - videoDisplayAspect) < 0.01f) return false
        videoDisplayAspect = aspect
        return true
    }

    /** 竖屏且画面按比例居中、底部存在足够黑边时，允许 ASS 与 PGS 字幕落入视频下方的黑边区。 */
    private fun shouldUsePortraitLetterboxMargins(): Boolean {
        if (zoomEnabled || vrShaderActive) return false
        if (surfaceWidth <= 0 || surfaceHeight <= surfaceWidth) return false
        val inset = PlayerPreferences.subtitleViewLetterboxInsetPx(
            windowWidth = surfaceWidth,
            windowHeight = surfaceHeight,
            videoAspect = effectiveVideoAspect()
        )
        return inset >= (surfaceHeight * 0.08f).toInt()
    }

    private fun applySubtitleLayout() {
        if (released) return
        val aspect = effectiveVideoAspect()
        val scale = PlayerPreferences.mpvSubScaleForWindow(
            userScale = playerPreferences.getSubtitleScale(),
            windowWidth = surfaceWidth,
            windowHeight = surfaceHeight,
            videoAspect = aspect
        )
        setMpv(
            "sub-scale",
            String.format(Locale.US, "%.3f", scale)
        )
        val usePortraitLetterbox = shouldUsePortraitLetterboxMargins()
        if (playerPreferences.isSubtitleAssCompatible() && !usePortraitLetterbox) {
            // 横屏或无黑边时兼容模式保持视频区域坐标系，不破坏 ASS 特效定位。
            setMpv(
                "sub-pos",
                PlayerPreferences.mpvSubPosFromBottomPercent(playerPreferences.getSubtitlePosition()).toString()
            )
            return
        }
        setMpv(
            "sub-pos",
            PlayerPreferences.mpvSubPosForWindow(
                bottomPercent = playerPreferences.getSubtitlePosition(),
                windowWidth = surfaceWidth,
                windowHeight = surfaceHeight,
                userScale = playerPreferences.getSubtitleScale(),
                videoAspect = aspect
            ).toString()
        )
    }

    private fun applySubtitleWindowMargins() {
        val compatible = playerPreferences.isSubtitleAssCompatible()
        val useMargins = !compatible || shouldUsePortraitLetterboxMargins()
        if (useMargins) {
            // 竖屏要把 ASS 对白与 PGS 图形字幕画到视频下方的黑边；横屏无黑边时与视频底边重合。
            setMpv("sub-use-margins", "yes")
            setMpv("sub-ass-force-margins", "yes")
            setMpv("image-subs-video-resolution", "no")
        } else {
            setMpv("sub-use-margins", "no")
            setMpv("sub-ass-force-margins", "no")
        }
        setMpv("sub-margin-y", "0")
        setMpv("sub-margin-x", "0")
    }

    private fun applySpeedPerformance(speed: Double, asOptions: Boolean = false) {
        // 插帧需要逐帧中间纹理，低端机、高吞吐、超高像素、VR 转平面或运行时已降载时关闭避免继续掉帧。
        val smoothMotion = deviceTier != MpvDeviceTier.LOW &&
            playerPreferences.getMpvSmoothMotion() &&
            !heavySource &&
            !highThroughputSource &&
            !runtimeFastRender &&
            !thermalThrottled &&
            !vrShaderActive
        val interpolation = MpvPlaybackTuning.interpolation(smoothMotion, speed)
        val videoSync = MpvPlaybackTuning.videoSync(smoothMotion, speed)
        val framedrop = MpvPlaybackTuning.FRAMEDROP
        val isSoftware = effectiveHwdec == PlayerPreferences.MPV_HARDWARE_DECODING_NONE
        val isLowEnd = deviceTier == MpvDeviceTier.LOW
        val isHighBitrate = (sourceBitrate ?: 0) >= 40_000_000
        val skipLoopFilter = MpvPlaybackTuning.skipLoopFilter(
            speed = speed,
            isSoftwareDecoding = isSoftware,
            lowEndDevice = isLowEnd,
            highBitrate = isHighBitrate
        )
        val fastSoftwareDecode = MpvPlaybackTuning.useFastSoftwareDecode(
            speed = speed,
            heavySource = heavySource,
            isSoftwareDecoding = isSoftware,
            lowEndDevice = isLowEnd,
            highBitrate = isHighBitrate
        )
        val skipLoopValue = if (skipLoopFilter) "nonkey" else "default"
        val fastDecodeValue = if (fastSoftwareDecode) "yes" else "no"
        if (asOptions) {
            MPVLib.setOptionString("interpolation", interpolation)
            MPVLib.setOptionString("video-sync", videoSync)
            MPVLib.setOptionString("framedrop", framedrop)
            MPVLib.setOptionString("hr-seek-framedrop", "yes")
            MPVLib.setOptionString("video-latency-hacks", "no")
            MPVLib.setOptionString("vd-lavc-skipframe", "default")
            MPVLib.setOptionString("vd-lavc-skiploopfilter", skipLoopValue)
            MPVLib.setOptionString("vd-lavc-fast", fastDecodeValue)
            lastAppliedInterpolation = interpolation
            lastAppliedVideoSync = videoSync
            lastAppliedFramedrop = framedrop
            lastAppliedSkipLoopFilter = skipLoopValue
            lastAppliedFastSoftwareDecode = fastDecodeValue
        } else {
            // 仅在目标值变化时写入 mpv 属性，避免连续点按 +/- 倍速时在主线程重复争抢 mpv 核心锁。
            if (interpolation != lastAppliedInterpolation) {
                lastAppliedInterpolation = interpolation
                setMpv("interpolation", interpolation)
            }
            if (videoSync != lastAppliedVideoSync) {
                lastAppliedVideoSync = videoSync
                setMpv("video-sync", videoSync)
            }
            if (framedrop != lastAppliedFramedrop) {
                lastAppliedFramedrop = framedrop
                setMpv("framedrop", framedrop)
            }
            if (skipLoopValue != lastAppliedSkipLoopFilter) {
                lastAppliedSkipLoopFilter = skipLoopValue
                setMpv("vd-lavc-skiploopfilter", skipLoopValue)
            }
            if (fastDecodeValue != lastAppliedFastSoftwareDecode) {
                lastAppliedFastSoftwareDecode = fastDecodeValue
                setMpv("vd-lavc-fast", fastDecodeValue)
            }
        }
    }

    private fun applySubtitleEdge(edgeType: String) {
        when (edgeType) {
            PlayerPreferences.SUBTITLE_EDGE_TYPE_NONE -> {
                setMpv("sub-border-size", "0")
                setMpv("sub-shadow-offset", "0")
                setMpv("sub-border-color", "#00000000")
                setMpv("sub-shadow-color", "#00000000")
            }
            PlayerPreferences.SUBTITLE_EDGE_TYPE_OUTLINE -> {
                setMpv("sub-border-size", "3")
                setMpv("sub-shadow-offset", "0")
                setMpv("sub-border-color", "#FF000000")
                setMpv("sub-shadow-color", "#CC000000")
            }
            PlayerPreferences.SUBTITLE_EDGE_TYPE_DROP_SHADOW -> {
                setMpv("sub-border-size", "0")
                setMpv("sub-shadow-offset", "2")
                setMpv("sub-border-color", "#00000000")
                setMpv("sub-shadow-color", "#CC000000")
            }
            else -> {
                setMpv("sub-border-size", "2")
                setMpv("sub-shadow-offset", "0")
                setMpv("sub-border-color", "#FF000000")
                setMpv("sub-shadow-color", "#CC000000")
            }
        }
    }

    private fun alphaHex(opacityPercent: Int): String {
        val alpha = ((opacityPercent.coerceIn(0, 100) / 100f) * 255f)
            .toInt()
            .coerceIn(0, 255)
        return alpha.toString(16).uppercase().padStart(2, '0')
    }
}
