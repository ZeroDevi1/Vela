package com.vela.app.ui.screens.player

import com.vela.data.peach.PeachIds
import android.app.ActivityManager
import android.content.Context
import android.graphics.Bitmap
import android.net.ConnectivityManager
import android.net.Uri
import android.os.SystemClock
import android.util.Log
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.Tracks
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.SeekParameters
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.exoplayer.source.MediaSource as ExoMediaSource
import androidx.media3.exoplayer.source.MergingMediaSource
import androidx.media3.ui.AspectRatioFrameLayout
import dagger.hilt.android.lifecycle.HiltViewModel
import com.vela.app.playback.ActivePlayback
import com.vela.data.model.MediaVersionPreference
import com.vela.data.model.preferredVersion
import com.vela.shared.preferences.Preferences
import com.vela.app.player.mpv.DolbyVisionMpv
import com.vela.app.player.mpv.MPVPlayer
import com.vela.app.player.mpv.MpvCodecPolicy
import com.vela.app.player.mpv.MpvDeviceTier
import com.vela.app.player.mpv.MpvRenderLoad
import com.vela.app.player.mpv.MpvPlayerController
import com.vela.app.player.mpv.MpvThermalMonitor
import com.vela.app.player.mpv.MpvWarmPool
import com.vela.player.video.HdrCapabilityManager
import com.vela.app.player.vr.VrFlattenFilter
import com.vela.app.player.vr.VrLayout
import com.vela.app.player.vr.VrLayoutParser
import com.vela.data.model.AudioTranscodeMode
import com.vela.data.model.BaseItemDto
import com.vela.data.model.MediaSource
import com.vela.data.model.MediaStream
import com.vela.data.model.PlaybackRequest
import com.vela.data.model.isDiscImage
import com.vela.data.model.isIsoImage
import com.vela.data.model.selectedMediaSource
import com.vela.data.playback.IsoHttpProxy
import com.vela.data.repository.MediaRepository
import com.vela.data.network.NetworkModule
import com.vela.detail.CodecCapabilityManager
import com.vela.player.audio.SpatializerHelper
import com.vela.player.core.PlaybackMarkerUtils
import com.vela.player.core.applyingPlaybackSegments
import com.vela.player.core.PlayerState
import com.vela.player.core.PlayerTrack
import com.vela.player.core.AudioTrackInfo
import com.vela.player.core.PlayerUtils
import com.vela.player.core.RemoteTrailerUrl
import com.vela.player.core.TrackDetails
import com.vela.player.core.DEFAULT_VIDEO_WIDTH_FRACTION
import com.vela.player.core.MAX_VIDEO_WIDTH_FRACTION
import com.vela.player.core.MIN_VIDEO_WIDTH_FRACTION
import com.vela.player.preferences.PlayerBehaviorPreferences
import com.vela.player.preferences.PlayerPreferences
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.delay
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import com.vela.app.download.DownloadRepository
import com.vela.app.download.DownloadRepositoryProvider
import java.io.File
import java.util.LinkedHashMap
import java.util.Locale
import javax.inject.Inject

/**
 * Player ViewModel
 */
@UnstableApi
@HiltViewModel
class PlayerViewModel @Inject constructor(
    private val mediaRepository: MediaRepository
) : ViewModel() {
    companion object {
        private const val TAG = "PlayerViewModel"
        private const val MPV_FALLBACK_FIRST_FRAME_TIMEOUT_MS = 2_500L
        /** 「服务器转码为 4K」的宽度上限。VR 片源多为 2:1，3840 宽即 3840×1920。 */
        const val SERVER_DOWNSCALE_WIDTH = 3840
    }

    private data class ScrubPreviewRequest(
        /** 用来抽关键帧的片源。 */
        val source: ScrubPreviewSource,
        /** 预览位置，单位毫秒。 */
        val positionMs: Long,
        /** 发起预览时的版本。松手或换片后旧请求不再写回画面。 */
        val version: Long
    )

    private val _playerState = MutableStateFlow(PlayerState())
    val playerState: StateFlow<PlayerState> = _playerState.asStateFlow()
    private val _preferredStreamIndexes = MutableStateFlow(PreferredStreamIndexes())
    val preferredStreamIndexes: StateFlow<PreferredStreamIndexes> = _preferredStreamIndexes.asStateFlow()
    private val _playbackCompletedEvents = MutableSharedFlow<String>(extraBufferCapacity = 1)
    val playbackCompletedEvents: SharedFlow<String> = _playbackCompletedEvents.asSharedFlow()

    var exoPlayer: ExoPlayer? by mutableStateOf(null)
        private set
    var mpvPlayer: MpvPlayerController? by mutableStateOf(null)
        private set
    var subtitleAppearanceEpoch by mutableIntStateOf(0)
        private set
    var scrubPreviewFrame: Bitmap? by mutableStateOf(null)
        private set
    var scrubPreviewSupported: Boolean by mutableStateOf(false)
        private set
    var scrubPreviewLoading: Boolean by mutableStateOf(false)
        private set
    /** 正在后台预缓冲等待跳转的目标位置（毫秒）；null 表示无挂起跳转。 */
    var pendingSeekTargetMs: Long? by mutableStateOf(null)
        private set
    /** 自适应跳转过渡视觉状态（快速跳转零遮挡，慢跳以目标关键帧柔焦溶入或轻度柔暗衔接，摒弃纯黑遮罩）。 */
    var seekTransitionUiState: SeekTransitionUiState by mutableStateOf(SeekTransitionUiState())
        private set
    /** 是否处于跳转过渡期间（期间抑制短暂加载圈闪烁）。 */
    var isSeekTransitionActive: Boolean by mutableStateOf(false)
        private set
    /** 当前弱网欠载升级档位（0..3）；连续卡顿时升高，流畅后自动回落。 */
    var weakNetworkStallLevel: Int by mutableIntStateOf(0)
        private set
    private var pendingSeekJob: Job? = null
    @Volatile
    private var pendingSeekReadySignal: CompletableDeferred<Unit>? = null
    private var currentAudioGainFactor: Float = 1f
    private var transitionAudioAttenuated: Boolean = false
    private var activePlayerEngine: String = PlayerPreferences.DEFAULT_PLAYER_ENGINE
    private var initializationJob: Job? = null

    private val trackSelectionCoordinator = PlayerTrackSelection()
    private var playbackSession = PlaybackSessionContext()
    private val playbackReporter = PlayerPlaybackReporter(
        mediaRepository = mediaRepository,
        scope = viewModelScope,
        positionProvider = { getCurrentPosition() },
        isPausedProvider = { !isPlayingNow() },
        onScrobble = { action ->
            val context = playerContext
            val item = currentItemDetails
            if (context != null && item != null) {
                try {
                    com.vela.data.repository.TraktRepository.getInstance(context)
                        .scrobble(action, item, getCurrentPosition(), getDuration())
                } catch (error: Exception) {
                    // 可选跟踪失败不能打断播放或媒体服务器自身的进度上报。
                    Log.w(TAG, "Trakt reporting unavailable: ${error.javaClass.simpleName}")
                }
            }
        }
    )
    private var spatializerHelper: SpatializerHelper? = null
    private var playerContext: Context? = null
    private var apiMediaStreams: List<MediaStream>? = null

    /**
     * 解码/色彩策略依据的流信息。服务端转码时实际收到的是转码器输出（H.264、已标色），
     * 源文件的 HEVC/分辨率元数据不再适用，此时为 null。
     */
    private var decodePolicyStreams: List<MediaStream>? = null
    private var defaultAudioStreamIndex: Int? = null
    private var defaultSubtitleStreamIndex: Int? = null
    private var hasHandledPlaybackCompletion = false
    private var prematureEofRetries = 0
    private var lastPrematureEofPositionMs = -1L
    private var videoTranscodingAllowed: Boolean? = null
    private var audioTranscodingAllowed: Boolean? = null
    private var audioDiagnosticsSignature: String? = null
    private var downloadRepository: DownloadRepository? = null
    private var communityPlaybackSegmentsJob: Job? = null
    private var spatialAudioAnalysisJob: Job? = null
    private var currentItemDetails: BaseItemDto? = null
    val playbackItem: BaseItemDto?
        get() = currentItemDetails
    var posterUrl: String? = null
        private set
    private var nextEpisodePrefetchJob: Job? = null
    private var nextEpisodePrefetchSignature: String? = null
    private var mpvWatchdogJob: Job? = null
    /** 用户选择「服务器转码为 4K」的条目；只对该条目生效，换集后恢复正常选流。 */
    private var serverDownscaleMediaId: String? = null
    private var cachePolicyJob: Job? = null
    private var segmentPrefetcher: PlaybackSegmentPrefetcher? = null
    private var activeIsoProxy: IsoHttpProxy? = null
    private var isoResolvedDurationMs: Long = 0L
    private var thermalMonitor: MpvThermalMonitor? = null
    var isThermallyThrottled by mutableStateOf(false)
        private set
    @Volatile
    private var mpvReadFrontierBytes: Long = 0L
    @Volatile
    private var latestPlaybackPositionMs: Long = 0L
    @Volatile
    private var latestPlaybackDurationMs: Long = 0L
    @Volatile
    private var latestExoBufferAheadMs: Long = 0L
    @Volatile
    private var scrubInteractionActive: Boolean = false
    @Volatile
    private var isHostInBackground: Boolean = false
    @Volatile
    private var cachedDiskBufferedRanges: List<LongRange> = emptyList()
    @Volatile
    private var cachedDiskBufferedMs: Long = 0L
    @Volatile
    private var lastDiskCacheQueryAtMs: Long = 0L
    private var diskCacheQueryJob: Job? = null
    private var hasRenderedFirstFrame = false
    private var mpvExternalSubtitleUrls: Map<Int, String> = emptyMap()
    private var remotePlaybackRequestKey: String? = null
    /** 当前倍速；主线程写入，预览预生成协程在 IO 线程读取。 */
    @Volatile
    private var playbackSpeed = 1f
    private var speedBeforeHold = 1f
    private var lastHardwareDecoding = PlayerPreferences.DEFAULT_MPV_HARDWARE_DECODING
    private var detectedVrLayout: VrLayout? = null
    /** 未识别出 VR 时手动开启所用的默认排布（按宽高比猜测）。 */
    private var manualVrLayout: VrLayout? = null
    /** 当前条目的视频尺寸，分段播放列表晚到时据此校验能否沿用其它分段的 VR 排布。 */
    private var vrVideoWidth: Int? = null
    private var vrVideoHeight: Int? = null
    /** 当前条目已完成 VR 识别；之前到达的分段列表只记录，由起播时的识别一并处理。 */
    private var vrDetectionDone = false
    /** 多 CD / 分段影片的全部分段（含主条目）；用于各分段共享 VR 识别结果。 */
    private var vrPartsPlaylist: List<BaseItemDto> = emptyList()
    /** 同一组分段里识别出或手动选定的 VR 排布，切到其它分段时沿用。 */
    private var vrPartsLayout: VrLayout? = null
    private var vrYaw = 0f
    private var vrPitch = 0f
    private var vrOutputFov = VrFlattenFilter.DEFAULT_OUTPUT_FOV
    private val scrubPreviewRequests = Channel<ScrubPreviewRequest>(Channel.CONFLATED)
    private val scrubGrabberLock = Any()
    @Volatile
    private var scrubPreviewSource: ScrubPreviewSource? = null
    /** 独立硬解抽帧器。换片和退出播放时释放。 */
    @Volatile
    private var scrubGrabber: ScrubFrameGrabber? = null
    /** 缩略图本地持久化磁盘 LRU 缓存，跨回拖与重进复用已拉取的 STRM 节点。 */
    @Volatile
    private var scrubDiskCache: ScrubThumbnailDiskCache? = null
    private var scrubPreviewVersion = 0L
    /** 还有尚未处理的拖动请求时，预热和相邻预取都让路。 */
    @Volatile
    private var scrubPreviewQueued = false
    /** 正在预缓冲跳转或处于切帧过渡期时，后台整片缩图扫帧必须让位，不与跳转抢带宽和硬解器。 */
    @Volatile
    private var seekTransitionYieldingSweep = false
    private var scrubWarmJob: Job? = null
    /** 后台由粗到细预生成整片缩略图网格的任务；换片或释放时取消。 */
    private var scrubSweepJob: Job? = null
    /** 保护关键帧缓存。拖动线程和抽帧线程都会读写。 */
    private val scrubFrameLock = Any()
    /**
     * 已抽出的关键帧，按关键帧去重，网格帧固定保留（见 [ScrubFrameCache]）。容量在换片时按内存档位调整。
     * 淘汰的位图正在显示时不回收，等下一次替换后由 GC 收走。
     */
    private val scrubFrames = ScrubFrameCache<Bitmap>(SCRUB_FRAME_CACHE_CAPACITY) { bitmap ->
        if (bitmap !== scrubPreviewFrame && !bitmap.isRecycled) bitmap.recycle()
    }

    init {
        viewModelScope.launch(Dispatchers.IO) {
            for (request in scrubPreviewRequests) {
                scrubPreviewQueued = false
                val cached = cachedScrubFrame(request.positionMs, exact = true)
                if (cached != null) {
                    publishScrubFrame(request.version, cached)
                    continue
                }
                if (request.version != scrubPreviewVersion) continue
                val diskFrame = loadDiskCachedScrubFrame(request.source, request.positionMs)
                if (diskFrame != null) {
                    val stored = rememberScrubFrame(request.source, request.positionMs, diskFrame, grid = false)
                    if (stored != null) {
                        publishScrubFrame(request.version, stored)
                        continue
                    }
                }
                if (request.version != scrubPreviewVersion) continue
                val frame = runCatching {
                    loadKeyframeFrame(request.source, request.positionMs)
                }.getOrNull()
                if (frame?.bitmap != null) {
                    saveDiskCachedScrubFrame(request.source, frame.keyframeMs, frame.bitmap)
                }
                val stored = frame?.let { rememberScrubFrame(request.source, request.positionMs, it, grid = false) }
                if (stored != null) {
                    publishScrubFrame(request.version, stored)
                } else {
                    syncScrubUnsupportedIfNeeded(request.source)
                    clearScrubLoadingIfCurrent(request.version)
                }
            }
        }
    }

    /**
     * 记录服务端直放/转码决策；转码 URL 里的 TranscodeReasons 是排查"该直放却被转码"的唯一依据。
     * 只输出查询参数中的原因和码率，不含 api_key 等凭证。
     */
    private fun logPlaybackDecision(mediaSource: MediaSource?, maxStreamingBitrate: Int?) {
        val transcodeUri = mediaSource?.transcodingUrl?.let(Uri::parse)
        val video = mediaSource?.mediaStreams?.firstOrNull { it.type.equals("Video", ignoreCase = true) }
        Log.i(
            TAG,
            "playback decision direct=${mediaSource?.supportsDirectPlay}/${mediaSource?.supportsDirectStream} " +
                "container=${mediaSource?.container} bitrate=${mediaSource?.bitrate} " +
                "video=${video?.codec}/${video?.codecTag} ${video?.width}x${video?.height} " +
                "maxBitrate=$maxStreamingBitrate " +
                "reasons=${transcodeUri?.getQueryParameter("TranscodeReasons")} " +
                "transcodeMaxBitrate=${transcodeUri?.getQueryParameter("VideoBitrate")}"
        )
    }

    private fun isMpvPlayback(): Boolean {
        return activePlayerEngine == PlayerPreferences.PLAYER_ENGINE_MPV
    }

    private fun closeIsoProxy() {
        activeIsoProxy?.close()
        activeIsoProxy = null
        isoResolvedDurationMs = 0L
    }

    private fun isOpticalDiscPlayback(
        itemDetails: BaseItemDto?,
        mediaSource: MediaSource?,
        mediaUri: Uri?
    ): Boolean {
        val videoType = mediaSource?.videoType.orEmpty()
        val container = mediaSource?.container.orEmpty()
        val cleanSourcePath = mediaSource?.path.orEmpty().substringBefore('?').substringBefore('#')
        return !itemDetails?.isoType.isNullOrBlank() ||
            mediaSource?.isDiscImage() == true ||
            videoType.equals("Iso", ignoreCase = true) ||
            videoType.equals("BluRay", ignoreCase = true) ||
            videoType.equals("Dvd", ignoreCase = true) ||
            container.equals("iso", ignoreCase = true) ||
            container.equals("bluray", ignoreCase = true) ||
            container.equals("dvd", ignoreCase = true) ||
            cleanSourcePath.endsWith(".iso", ignoreCase = true) ||
            mediaUri?.path?.endsWith(".iso", ignoreCase = true) == true
    }

    private fun resolveMpvHdrFormatLabel(): String {
        return CodecCapabilityManager.detectBestSourceHDRFormat(apiMediaStreams)
            .ifBlank { if (MPVPlayer.isHdr(apiMediaStreams)) "HDR" else "" }
    }

    private fun resolveExoHdrFormatLabel(): String {
        val runtimeFormat = PlayerMetadata.currentPlaybackHdrFormat(exoPlayer)
        val sourceFormat = CodecCapabilityManager.detectBestSourceHDRFormat(apiMediaStreams)

        return when {
            runtimeFormat.isNotBlank() -> runtimeFormat
            sourceFormat.equals("Dolby Vision", ignoreCase = true) -> ""
            sourceFormat.isNotBlank() && PlayerMetadata.hasSelectedVideoTrack(exoPlayer) -> sourceFormat
            else -> ""
        }
    }

    private fun downloadLocationUri(location: String): Uri {
        val parsed = Uri.parse(location)
        return if (parsed.scheme.isNullOrBlank()) {
            Uri.fromFile(File(location))
        } else {
            parsed
        }
    }

    private var requestedMediaSourceId: String? = null

    fun initializePlayer(
        context: Context,
        mediaId: String,
        initialItemDetails: BaseItemDto? = null,
        preferredAudioStreamIndex: Int? = null,
        preferredSubtitleStreamIndex: Int? = null,
        initialSeekPositionMs: Long? = null,
        startPlayback: Boolean = true,
        startFromBeginning: Boolean = false,
        forcedPlayerEngine: String? = null,
        mediaSourceId: String? = null
    ) {
        initializationJob?.cancel()
        initializationJob = viewModelScope.launch {
            try {
                ActivePlayback.setActive(true)
                _playerState.value = _playerState.value.copy(
                    isLoading = true,
                    isPlaying = false,
                    playWhenReady = startPlayback,
                    hasStartedPlayback = false,
                    error = null,
                    videoWidthFraction = DEFAULT_VIDEO_WIDTH_FRACTION
                )
                _playerState.value = _playerState.value.copy(
                    recapStartMs = null,
                    recapEndMs = null,
                    introStartMs = null,
                    introEndMs = null,
                    creditsStartMs = null,
                    creditsEndMs = null,
                    previewStartMs = null,
                    previewEndMs = null,
                    chapterMarkers = emptyList()
                )

                playerContext = context
                ensureThermalMonitor(context)
                hasHandledPlaybackCompletion = false
                if (playbackSession.mediaId != mediaId) {
                    prematureEofRetries = 0
                    lastPrematureEofPositionMs = -1L
                }
                remotePlaybackRequestKey = null
                requestedMediaSourceId = mediaSourceId?.takeIf { it.isNotBlank() }
                resetVrPlayback()
                val playerPreferences = PlayerPreferences(context)
                activePlayerEngine = forcedPlayerEngine ?: playerPreferences.getPlayerEngine()
                var resolvedPreferredAudioStreamIndex = preferredAudioStreamIndex
                var activePreferredSubtitleStreamIndex = preferredSubtitleStreamIndex
                val isVideoTranscodingAllowed = isVideoTranscodingAllowedForUser()
                val isAudioTranscodingAllowed = isAudioTranscodingAllowedForUser()
                ensureActive()
                val audioTranscodeMode = if (isAudioTranscodingAllowed) {
                    playerPreferences.getAudioTranscodeMode()
                } else {
                    AudioTranscodeMode.AUTO
                }
                val maxStreamingBitrate = if (isVideoTranscodingAllowed) {
                    playerPreferences.getMaxStreamingBitrate()
                } else {
                    null
                }
                val maxStreamingHeight = if (isVideoTranscodingAllowed) {
                    playerPreferences.getStreamingQualityMaxHeight()
                } else {
                    null
                }
                trackSelectionCoordinator.resetPendingSelections(
                    preferredAudioStreamIndex = resolvedPreferredAudioStreamIndex,
                    preferredSubtitleStreamIndex = activePreferredSubtitleStreamIndex
                )
                _preferredStreamIndexes.value = PreferredStreamIndexes(
                    audioStreamIndex = resolvedPreferredAudioStreamIndex,
                    subtitleStreamIndex = activePreferredSubtitleStreamIndex
                )

                audioDiagnosticsSignature = null
                currentItemDetails = null
                cancelNextEpisodePrefetch()
                stopSegmentPrefetcher()
                closeIsoProxy()
                mpvReadFrontierBytes = 0L
                latestPlaybackPositionMs = 0L
                latestPlaybackDurationMs = 0L
                latestExoBufferAheadMs = 0L
                weakNetworkStallLevel = 0
                playbackReporter.reset()
                communityPlaybackSegmentsJob?.cancel()
                communityPlaybackSegmentsJob = null
                spatialAudioAnalysisJob?.cancel()
                spatialAudioAnalysisJob = null
                cancelMpvWatchdog()
                hasRenderedFirstFrame = false
                spatializerHelper = SpatializerHelper(context)
                downloadRepository = DownloadRepositoryProvider.getInstance(context)
                val offlinePath = downloadRepository?.getOfflineFilePath(mediaId)
                val hasOfflineFile = !offlinePath.isNullOrBlank()
                val offlineItemDetails = if (hasOfflineFile) {
                    downloadRepository?.offlineItemMetadata(mediaId)
                } else {
                    null
                }

                // Get item details to check for resume position
                val itemDetails = if (initialItemDetails?.id == mediaId) {
                    initialItemDetails
                } else if (hasOfflineFile) {
                    offlineItemDetails ?: mediaRepository.getItemById(mediaId).getOrNull()
                } else {
                    mediaRepository.getItemById(mediaId).getOrNull()
                }
                ensureActive()
                currentItemDetails = itemDetails
                val seriesPreferenceId = TrackDetails.seriesPreferenceId(
                    itemType = itemDetails?.type,
                    seriesId = itemDetails?.seriesId
                )
                val preferenceStreams = itemDetails?.mediaStreams.orEmpty().ifEmpty {
                    itemDetails?.mediaSources?.firstOrNull()?.mediaStreams.orEmpty()
                }
                // 「记住音轨 / 字幕」关闭时不读取记忆，只用调用方明确传入的选择（换引擎、换画质时的当前轨道）或服务器默认。
                val behaviorPreferences = PlayerBehaviorPreferences(context)
                if (behaviorPreferences.rememberAudioTrack) {
                    resolvedPreferredAudioStreamIndex =
                        playerPreferences.matchSeriesAudioStreamIndex(seriesPreferenceId, preferenceStreams)
                            ?: resolvedPreferredAudioStreamIndex
                            ?: playerPreferences.getPreferredAudioStreamIndex(mediaId)
                }
                if (behaviorPreferences.rememberSubtitleTrack) {
                    activePreferredSubtitleStreamIndex =
                        playerPreferences.matchSeriesSubtitleStreamIndex(seriesPreferenceId, preferenceStreams)
                            ?: activePreferredSubtitleStreamIndex
                            ?: playerPreferences.getPreferredSubtitleStreamIndex(mediaId)
                }
                trackSelectionCoordinator.resetPendingSelections(
                    preferredAudioStreamIndex = resolvedPreferredAudioStreamIndex,
                    preferredSubtitleStreamIndex = activePreferredSubtitleStreamIndex
                )
                _preferredStreamIndexes.value = PreferredStreamIndexes(
                    audioStreamIndex = resolvedPreferredAudioStreamIndex,
                    subtitleStreamIndex = activePreferredSubtitleStreamIndex
                )
                val resumePositionTicks = itemDetails?.userData?.playbackPositionTicks
                // 「从上次进度播放」关闭时总是从头开始（与 iOS 设置一致）。
                val storedResumePositionMs = if (startFromBeginning || !PlayerBehaviorPreferences(context).resumePlayback) {
                    null
                } else if (resumePositionTicks != null && resumePositionTicks > 0) {
                    resumePositionTicks / 10000L
                } else {
                    null
                }
                val mediaTitle = itemDetails?.name ?: "Unknown Title"
                val logoSourceId = when {
                    itemDetails?.imageTags?.containsKey("Logo") == true && !itemDetails.id.isNullOrBlank() -> itemDetails.id
                    !itemDetails?.parentLogoItemId.isNullOrBlank() && !itemDetails?.parentLogoImageTag.isNullOrBlank() -> itemDetails?.parentLogoItemId
                    else -> null
                }
                val mediaLogoUrl = logoSourceId?.let { sourceId ->
                    mediaRepository.getImageUrlString(
                        itemId = sourceId,
                        imageType = "Logo",
                        width = 320,
                        quality = 90,
                        enableImageEnhancers = false
                    )
                }
                // TMDB 远端 Logo 探测不阻塞起播主链路，异步回填到播放器标题区。
                if (mediaLogoUrl.isNullOrBlank() && itemDetails != null) {
                    val targetMediaId = mediaId
                    val targetDetails = itemDetails
                    viewModelScope.launch(Dispatchers.IO) {
                        val tmdbLogo = runCatching { mediaRepository.getTmdbLogoUrl(targetDetails) }.getOrNull()
                        if (!tmdbLogo.isNullOrBlank() && playbackSession.mediaId == targetMediaId) {
                            _playerState.value = _playerState.value.copy(mediaLogoUrl = tmdbLogo)
                        }
                    }
                }
                val posterItemId = if (itemDetails?.type.equals("Episode", ignoreCase = true)) {
                    itemDetails?.seriesId ?: itemDetails?.id
                } else {
                    itemDetails?.id
                }
                posterUrl = posterItemId?.let { id ->
                    mediaRepository.getImageUrlString(
                        itemId = id,
                        imageType = "Primary",
                        width = 300,
                        quality = 80
                    )
                }
                val seasonEpisodeLabel = itemDetails?.let { item ->
                    val isEpisodeItem = item.type.equals("Episode", ignoreCase = true)
                    val season = item.parentIndexNumber
                    val episode = item.indexNumber
                    if (isEpisodeItem && season != null && episode != null) {
                        val episodeName = item.episodeTitle
                            ?.takeIf { it.isNotBlank() }
                            ?: item.name?.takeIf { it.isNotBlank() }
                        buildString {
                            append("S")
                            append(season)
                            append(":E")
                            append(episode)
                            episodeName?.let {
                                append(" - ")
                                append(it)
                            }
                        }
                    } else {
                        null
                    }
                }
                val chapterMarkers = PlaybackMarkerUtils.buildChapterMarkers(itemDetails?.chapters)
                val markerSegments = PlaybackMarkerUtils.extractMarkerSegments(itemDetails?.chapters)
                val playerStartPositionMs = if (startFromBeginning) {
                    0L
                } else {
                    initialSeekPositionMs ?: storedResumePositionMs
                }
                var primaryMediaSource: MediaSource? = null
                var sessionPlaySessionId: String? = null
                var sessionMediaSourceId: String? = null
                var sessionMediaSourceContainer: String? = null
                var sessionMediaSourceBitrateKbps: Int? = null
                var sessionPlayMethod = PlayMethod.DIRECT_PLAY
                var sessionIsOfflinePlayback = false
                var streamingMediaSource: ExoMediaSource? = null
                var playbackRequest: PlaybackRequest? = null
                defaultAudioStreamIndex = null
                defaultSubtitleStreamIndex = null

                val mediaItem = if (hasOfflineFile) {
                    val localFilePath = requireNotNull(offlinePath)
                    sessionIsOfflinePlayback = true
                    sessionPlayMethod = PlayMethod.OFFLINE
                    if (downloadRepository?.isTranscodedDownload(mediaId) == true) {
                        activePlayerEngine = PlayerPreferences.PLAYER_ENGINE_MPV
                    }
                    MediaItem.fromUri(downloadLocationUri(localFilePath))
                } else {
                    sessionIsOfflinePlayback = false

                    // Get playback info first to obtain session details
                    val playbackInfoResult = mediaRepository.getPlaybackInfo(
                        itemId = mediaId,
                        maxStreamingBitrate = maxStreamingBitrate,
                        audioStreamIndex = resolvedPreferredAudioStreamIndex,
                        // MPV 在原容器内按 sid 选轨；向服务端提交 ASS index 会触发 External/Encode 并改变时间基准。
                        subtitleStreamIndex = if (isMpvPlayback()) null else activePreferredSubtitleStreamIndex,
                        audioTranscodeMode = audioTranscodeMode,
                        mediaSourceId = requestedMediaSourceId,
                        maxVideoWidth = SERVER_DOWNSCALE_WIDTH.takeIf { serverDownscaleMediaId == mediaId }
                    )
                    ensureActive()
                    if (playbackInfoResult.isFailure) {
                        val error = playbackInfoResult.exceptionOrNull()?.message ?: "Failed to get playback info"
                        _playerState.value = _playerState.value.copy(isLoading = false, error = error)
                        return@launch
                    }

                    val playbackInfo = playbackInfoResult.getOrNull()
                    if (playbackInfo == null) {
                        _playerState.value = _playerState.value.copy(isLoading = false, error = "Playback info is null")
                        return@launch
                    }

                    // 多版本条目未指定版本时按「视频首选版本」挑选（与 iOS 版规则一致）；之后切换引擎 / 重试沿用同一版本。
                    if (requestedMediaSourceId == null) {
                        val preference = MediaVersionPreference.fromId(Preferences(context).getPreferredVersion())
                        requestedMediaSourceId = playbackInfo.mediaSources.orEmpty().preferredVersion(preference)?.id
                            ?.takeIf { (playbackInfo.mediaSources?.size ?: 0) > 1 }
                    }
                    primaryMediaSource = playbackInfo.selectedMediaSource(requestedMediaSourceId)
                    logPlaybackDecision(primaryMediaSource, maxStreamingBitrate)

                    apiMediaStreams = PlayerTrack.resolveApiMediaStreams(
                        itemDetails = itemDetails,
                        playbackMediaSource = primaryMediaSource
                    )
                    
                    defaultAudioStreamIndex = primaryMediaSource?.defaultAudioStreamIndex
                    defaultSubtitleStreamIndex = primaryMediaSource?.defaultSubtitleStreamIndex
                    sessionPlaySessionId = playbackInfo.playSessionId
                    sessionMediaSourceId = primaryMediaSource?.id
                    sessionMediaSourceContainer = primaryMediaSource?.container
                    sessionMediaSourceBitrateKbps = primaryMediaSource?.bitrate?.div(1000)
                    sessionPlayMethod = when {
                        primaryMediaSource?.supportsDirectPlay == true -> PlayMethod.DIRECT_PLAY
                        primaryMediaSource?.supportsDirectStream == true -> PlayMethod.DIRECT_STREAM
                        else -> PlayMethod.TRANSCODE
                    }
                    // 方案 B：设备具备原生杜比视界屏幕与硬件解码器，且无需 MPV 专属能力时，自动路由 ExoPlayer 零拷贝硬解；
                    // 若用户主动切回 MPV 或 ExoPlayer 触发回退（forcedPlayerEngine != null），仍由方案 A 在 MPV 内兜底。
                    if (
                        forcedPlayerEngine == null &&
                        activePlayerEngine == PlayerPreferences.PLAYER_ENGINE_MPV &&
                        sessionPlayMethod != PlayMethod.TRANSCODE &&
                        DolbyVisionMpv.isDolbyVisionStream(apiMediaStreams)
                    ) {
                        val candidateAudioIndex = resolvedPreferredAudioStreamIndex ?: defaultAudioStreamIndex
                        val candidateAudioStream = apiMediaStreams?.firstOrNull { stream ->
                            stream.type.equals("Audio", ignoreCase = true) && stream.index == candidateAudioIndex
                        } ?: apiMediaStreams?.firstOrNull { it.type.equals("Audio", ignoreCase = true) }
                        val candidateSubtitleIndex = MPVPlayer.resolvedSubtitleStreamIndex(
                            preferredIndex = activePreferredSubtitleStreamIndex,
                            mediaSourceDefaultIndex = defaultSubtitleStreamIndex,
                            mediaStreams = apiMediaStreams
                        )?.takeIf { it >= 0 }
                        val candidateSubtitleStream = candidateSubtitleIndex?.let { subIdx ->
                            apiMediaStreams?.firstOrNull { stream ->
                                stream.type.equals("Subtitle", ignoreCase = true) && stream.index == subIdx
                            }
                        }
                        val candidateVideoStream = apiMediaStreams?.firstOrNull {
                            it.type.equals("Video", ignoreCase = true)
                        }
                        val candidateVrLayout = VrLayoutParser.parse(
                            mediaSourcePath = primaryMediaSource?.path,
                            itemPath = itemDetails?.path,
                            itemName = itemDetails?.name,
                            mediaSourceName = primaryMediaSource?.name,
                            tags = itemDetails?.tags,
                            video3DFormat = itemDetails?.video3DFormat,
                            videoWidth = candidateVideoStream?.width,
                            videoHeight = candidateVideoStream?.height
                        ) ?: vrLayoutFromParts(mediaId)
                        val candidateOpticalDisc = isOpticalDiscPlayback(itemDetails, primaryMediaSource, null)
                        if (
                            DolbyVisionMpv.shouldAutoPreferExoPlayer(
                                forcedPlayerEngine = forcedPlayerEngine,
                                currentEngine = activePlayerEngine,
                                deviceSupportsDolbyVision = HdrCapabilityManager.getDeviceHdrSupport(context) ==
                                    HdrCapabilityManager.HdrSupport.DOLBY_VISION,
                                hasHardwareDolbyVisionDecoder = MpvCodecPolicy.hasHardwareDolbyVisionDecoder(),
                                mediaStreams = apiMediaStreams,
                                container = primaryMediaSource?.container,
                                selectedAudioStream = candidateAudioStream,
                                selectedSubtitleStream = candidateSubtitleStream,
                                isTranscode = false,
                                isOpticalDisc = candidateOpticalDisc,
                                isVr = candidateVrLayout != null
                            )
                        ) {
                            activePlayerEngine = PlayerPreferences.PLAYER_ENGINE_EXO
                            Log.i(
                                TAG,
                                "Auto-routing Dolby Vision playback to ExoPlayer (device supports DV hardware decoding)"
                            )
                        }
                    }
                    val playbackRequestResult = mediaRepository.getPlaybackRequest(
                        itemId = mediaId,
                        maxStreamingBitrate = maxStreamingBitrate,
                        maxStreamingHeight = maxStreamingHeight,
                        audioStreamIndex = resolvedPreferredAudioStreamIndex,
                        subtitleStreamIndex = activePreferredSubtitleStreamIndex,
                        audioTranscodeMode = audioTranscodeMode,
                        playbackInfo = playbackInfo,
                        includeAccessToken = isMpvPlayback(),
                        mediaSourceId = requestedMediaSourceId
                    )
                    ensureActive()
                    if (playbackRequestResult.isFailure) {
                        val error = playbackRequestResult.exceptionOrNull()?.message ?: "Failed to get playback request"
                        _playerState.value = _playerState.value.copy(isLoading = false, error = error)
                        return@launch
                    }

                    playbackRequest = playbackRequestResult.getOrNull()
                    val initialStreamingUrl = playbackRequest?.url
                    if (initialStreamingUrl.isNullOrEmpty()) {
                        _playerState.value = _playerState.value.copy(isLoading = false, error = "Failed to get playback URL")
                        return@launch
                    }
                    var streamingUrl: String = initialStreamingUrl
                    var effectiveStreamHeaders = playbackRequest?.requestHeaders.orEmpty()
                    var streamUri = Uri.parse(streamingUrl)
                    val lowerStreamPath = streamUri.encodedPath.orEmpty().lowercase()
                    val isTranscodingStreamUrl =
                        lowerStreamPath.endsWith(".m3u8") ||
                            lowerStreamPath.contains("master.m3u8") ||
                            lowerStreamPath.contains("transcode") ||
                            lowerStreamPath.contains("transcoding")
                    val isDirectIsoUrl = !isTranscodingStreamUrl && (
                        primaryMediaSource?.isIsoImage() == true ||
                            !itemDetails?.isoType.isNullOrBlank() ||
                            streamUri.path?.endsWith(".iso", ignoreCase = true) == true
                        )
                    if (isDirectIsoUrl) {
                        val proxy = IsoHttpProxy.tryOpen(
                            isoUrl = streamingUrl,
                            requestHeaders = effectiveStreamHeaders
                        )
                        try {
                            ensureActive()
                        } catch (cancelled: CancellationException) {
                            proxy?.close()
                            throw cancelled
                        }
                        if (proxy != null) {
                            closeIsoProxy()
                            activeIsoProxy = proxy
                            isoResolvedDurationMs = proxy.durationSeconds?.let { (it * 1000.0).toLong() } ?: 0L
                            streamingUrl = proxy.playbackUrl
                            effectiveStreamHeaders = emptyMap()
                            streamUri = Uri.parse(streamingUrl)
                            sessionMediaSourceContainer = proxy.container
                            sessionPlayMethod = PlayMethod.DIRECT_PLAY
                        } else if (!primaryMediaSource?.transcodingUrl.isNullOrBlank()) {
                            val fallbackResult = mediaRepository.getPlaybackRequest(
                                itemId = mediaId,
                                maxStreamingBitrate = maxStreamingBitrate,
                                maxStreamingHeight = maxStreamingHeight,
                                audioStreamIndex = resolvedPreferredAudioStreamIndex,
                                subtitleStreamIndex = activePreferredSubtitleStreamIndex,
                                audioTranscodeMode = audioTranscodeMode,
                                playbackInfo = playbackInfo,
                                includeAccessToken = isMpvPlayback(),
                                mediaSourceId = requestedMediaSourceId,
                                forceTranscode = true
                            )
                            ensureActive()
                            val fallbackReq = fallbackResult.getOrNull()?.takeIf { it.url.isNotBlank() }
                            if (fallbackReq != null) {
                                playbackRequest = fallbackReq
                                streamingUrl = fallbackReq.url
                                effectiveStreamHeaders = fallbackReq.requestHeaders
                                streamUri = Uri.parse(streamingUrl)
                            }
                        }
                    }

                    val streamPlaySessionId = streamUri.getQueryParameter("PlaySessionId")
                        ?: streamUri.getQueryParameter("playSessionId")
                    if (!streamPlaySessionId.isNullOrBlank()) {
                        sessionPlaySessionId = streamPlaySessionId
                    }
                    sessionPlayMethod = if (activeIsoProxy != null) {
                        PlayMethod.DIRECT_PLAY
                    } else {
                        getPlayMethod(
                            streamingUrl = streamingUrl,
                            fallback = sessionPlayMethod
                        )
                    }
                    decodePolicyStreams = apiMediaStreams.takeUnless {
                        sessionPlayMethod == PlayMethod.TRANSCODE
                    }

                    val activeSubtitleStreamIndex = MPVPlayer.resolvedSubtitleStreamIndex(
                        preferredIndex = activePreferredSubtitleStreamIndex,
                        mediaSourceDefaultIndex = primaryMediaSource?.defaultSubtitleStreamIndex,
                        mediaStreams = apiMediaStreams
                    )?.takeIf { it >= 0 }
                    
                    val activeSubtitleStream = apiMediaStreams
                        ?.firstOrNull { stream ->
                            stream.type.equals("Subtitle", ignoreCase = true) &&
                                stream.index == activeSubtitleStreamIndex
                        }

                    val streamingMediaItem = streamingMediaItem(
                        streamingUrl = streamingUrl,
                        itemId = mediaId,
                        mediaSourceId = sessionMediaSourceId,
                        selectedSubtitleStream = activeSubtitleStream,
                        requestHeaders = playbackRequest?.requestHeaders.orEmpty(),
                        subtitleBaseUrl = playbackRequest?.url ?: streamingUrl
                    )
                    if (!isMpvPlayback()) {
                        streamingMediaSource = PlayerUtils.createStreamingMediaSource(
                            context = context,
                            mediaItem = streamingMediaItem,
                            requestHeaders = effectiveStreamHeaders
                        )
                    }
                    streamingMediaItem
                }
                val activeStreamHeaders = if (activeIsoProxy != null) {
                    emptyMap()
                } else {
                    playbackRequest?.requestHeaders.orEmpty()
                }
                configureScrubPreviewSource(
                    context = context,
                    uri = mediaItem.localConfiguration?.uri,
                    requestHeaders = activeStreamHeaders,
                    warmPositionMs = playerStartPositionMs ?: 0L,
                    cacheKey = mediaItem.localConfiguration?.customCacheKey,
                    container = activeIsoProxy?.container ?: primaryMediaSource?.container,
                    mimeType = activeIsoProxy?.mimeType ?: mediaItem.localConfiguration?.mimeType
                )

                playbackSession = PlaybackSessionContext(
                    mediaId = mediaId,
                    playSessionId = sessionPlaySessionId,
                    mediaSourceId = sessionMediaSourceId,
                    mediaSourceContainer = sessionMediaSourceContainer,
                    mediaSourceBitrateKbps = sessionMediaSourceBitrateKbps,
                    playMethod = sessionPlayMethod,
                    isOfflinePlayback = sessionIsOfflinePlayback
                )
                playbackReporter.updateSession(playbackSession)
                
                mpvExternalSubtitleUrls = MPVPlayer.externalSubtitleUrls(
                    playbackRequest = playbackRequest,
                    mediaStreams = apiMediaStreams.orEmpty(),
                    itemId = mediaId,
                    mediaSourceId = sessionMediaSourceId
                )
                val sourceVideoStream = apiMediaStreams.orEmpty()
                    .firstOrNull { it.type.equals("Video", ignoreCase = true) }
                vrVideoWidth = sourceVideoStream?.width
                vrVideoHeight = sourceVideoStream?.height
                val vrLayout = VrLayoutParser.parse(
                    mediaSourcePath = primaryMediaSource?.path,
                    itemPath = itemDetails?.path,
                    itemName = itemDetails?.name,
                    mediaSourceName = primaryMediaSource?.name,
                    tags = itemDetails?.tags,
                    video3DFormat = itemDetails?.video3DFormat,
                    videoWidth = vrVideoWidth,
                    videoHeight = vrVideoHeight
                ) ?: vrLayoutFromParts(mediaId)

                if (isMpvPlayback()) {
                    val isUnwrappedIso = activeIsoProxy != null
                    val opticalDisc = !isUnwrappedIso && isOpticalDiscPlayback(
                        itemDetails, primaryMediaSource, mediaItem.localConfiguration?.uri
                    )
                    val source = scrubPreviewSource?.takeIf {
                        !isUnwrappedIso && !opticalDisc && sessionPlayMethod != PlayMethod.TRANSCODE &&
                            it.dataSourceFactory != null && supportsKeyframeScrub(it.uri)
                    }
                    // 外挂字幕落地与 Range 长度探测并行执行，显著缩短 MPV 起播等待时间。
                    val (materializedSubs, sourceSize) = coroutineScope {
                        val subsDeferred = async(Dispatchers.IO) {
                            MPVPlayer.materializeSubtitleFiles(
                                cacheDir = context.cacheDir,
                                urls = mpvExternalSubtitleUrls
                            )
                        }
                        val sizeDeferred = async(Dispatchers.IO) {
                            if (source == null) {
                                null
                            } else {
                                try {
                                    MpvPlaybackCache.probeSize(source, knownSize = primaryMediaSource?.size)
                                } catch (cancelled: CancellationException) {
                                    throw cancelled
                                } catch (error: Exception) {
                                    Log.w(TAG, "MPV playback cache probe failed: ${error.javaClass.simpleName}")
                                    null
                                }
                            }
                        }
                        subsDeferred.await() to sizeDeferred.await()
                    }
                    mpvExternalSubtitleUrls = materializedSubs
                    val selectedAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex
                        ?: defaultAudioStreamIndex
                    val selectedSubtitleStreamIndex = MPVPlayer.resolvedSubtitleStreamIndex(
                        preferredIndex = _preferredStreamIndexes.value.subtitleStreamIndex,
                        mediaSourceDefaultIndex = defaultSubtitleStreamIndex,
                        mediaStreams = apiMediaStreams
                    )
                    mpvPlayer = createMpvPlayer(context).also { player ->
                        ActivePlayback.setActive(true)
                        // 先注入片源流元数据再设置 hwdec，避免首次 applyColorHwdec 误判 streams=0 并及时生效 gpu-next。
                        player.applyStreamColorPolicy(decodePolicyStreams)
                        val strmHardwareDecoding = MPVPlayer.hardwareDecodingFor(
                            mediaSource = primaryMediaSource,
                            userPreference = playerPreferences.getMpvHardwareDecoding(),
                            mediaStreams = decodePolicyStreams
                        )
                        player.setHardwareDecoding(strmHardwareDecoding)
                        Log.i(
                            "JellyCine-Sub",
                            "mpv subtitle plan index=$selectedSubtitleStreamIndex " +
                                "sid=${MPVPlayer.subtitleTrackId(apiMediaStreams, selectedSubtitleStreamIndex)} " +
                                "url=${
                                    MPVPlayer.redactPlaybackSecret(
                                        selectedSubtitleStreamIndex?.let(mpvExternalSubtitleUrls::get)
                                    )
                                } " +
                                "streams=${
                                    apiMediaStreams.orEmpty()
                                        .filter { it.type.equals("Subtitle", ignoreCase = true) }
                                        .joinToString { stream ->
                                            "#${stream.index} codec=${stream.codec} " +
                                                "ext=${stream.isExternal} method=${stream.deliveryMethod} " +
                                                "text=${stream.isTextSubtitleStream} " +
                                                "supportExt=${stream.supportsExternalStream}"
                                        }
                                } source=${primaryMediaSource?.container} " +
                                "direct=${primaryMediaSource?.supportsDirectPlay}/" +
                                "${primaryMediaSource?.supportsDirectStream} " +
                                "requestPath=${mediaItem.localConfiguration?.uri?.path}"
                        )
                        val descriptor = if (source != null && sourceSize != null) {
                            try {
                                MpvPlaybackCache.open(source, sourceSize) { readEndOffset ->
                                    mpvReadFrontierBytes = readEndOffset
                                }
                            } catch (error: Exception) {
                                Log.w(TAG, "MPV playback cache unavailable: ${error.javaClass.simpleName}")
                                null
                            }
                        } else {
                            null
                        }
                        val effectiveSize = sourceSize ?: activeIsoProxy?.totalLength?.takeIf { it > 0L }
                        val estimatedBitrateFromSize = if (effectiveSize != null && effectiveSize > 0L) {
                            val durationSec = activeIsoProxy?.durationSeconds?.takeIf { it > 1.0 }
                                ?: itemDetails?.runTimeTicks?.takeIf { it > 0L }?.div(10_000_000.0)
                            if (durationSec != null && durationSec > 0.0) {
                                ((effectiveSize * 8.0) / durationSec).toLong().coerceAtMost(Int.MAX_VALUE.toLong()).toInt()
                            } else {
                                null
                            }
                        } else {
                            null
                        }
                        val resolvedBitrateBps = primaryMediaSource?.bitrate?.takeIf { it > 0 }
                            ?: sourceVideoStream?.bitRate?.takeIf { it > 0 }
                            ?: estimatedBitrateFromSize
                        player.load(
                            url = mediaItem.localConfiguration?.uri?.toString().orEmpty(),
                            requestHeaders = activeStreamHeaders,
                            subtitleUrls = mpvExternalSubtitleUrls.values.toList(),
                            audioTrackId = MPVPlayer.audioTrackId(
                                apiMediaStreams,
                                selectedAudioStreamIndex
                            ),
                            subtitleTrackId = MPVPlayer.subtitleTrackId(
                                apiMediaStreams,
                                selectedSubtitleStreamIndex
                            ),
                            selectedSubtitleUrl = selectedSubtitleStreamIndex?.let(
                                mpvExternalSubtitleUrls::get
                            ),
                            startPositionMs = playerStartPositionMs,
                            opticalDiscPlayback = opticalDisc,
                            startPlayback = startPlayback,
                            remoteHttpPlayback = isUnwrappedIso || MPVPlayer.isRemoteHttpPlayback(primaryMediaSource),
                            bitrate = resolvedBitrateBps,
                            descriptor = descriptor,
                            keepVrGpuNext = vrLayout != null
                        )
                        if (source != null && descriptor != null && sourceSize != null) {
                            startSegmentPrefetcher(
                                context = context,
                                source = source,
                                initialSize = sourceSize,
                                bitrateBps = resolvedBitrateBps
                            )
                        }
                    }
                    observePlaybackCachePolicy(context)
                } else {
                    exoPlayer = PlayerUtils.createPlayer(
                        context = context,
                        sourceBitrateBps = primaryMediaSource?.bitrate
                    )
                    ActivePlayback.setActive(true)
                    exoPlayer?.apply {
                        addListener(playerListener)
                        addAnalyticsListener(videoDropListener)
                        if (streamingMediaSource != null) {
                            setMediaSource(streamingMediaSource!!)
                        } else {
                            setMediaItem(mediaItem)
                        }
                        prepare()

                        if (playerStartPositionMs != null && playerStartPositionMs > 0) {
                            seekTo(playerStartPositionMs)
                        }

                        playWhenReady = startPlayback
                    }
                    val isUnwrappedIso = activeIsoProxy != null
                    val exoOpticalDisc = !isUnwrappedIso && isOpticalDiscPlayback(
                        itemDetails, primaryMediaSource, mediaItem.localConfiguration?.uri
                    )
                    val exoSource = scrubPreviewSource?.takeIf {
                        !isUnwrappedIso && !exoOpticalDisc && sessionPlayMethod != PlayMethod.TRANSCODE &&
                            it.dataSourceFactory != null && supportsKeyframeScrub(it.uri)
                    }
                    if (exoSource != null) {
                        startSegmentPrefetcher(
                            context = context,
                            source = exoSource,
                            initialSize = null,
                            bitrateBps = primaryMediaSource?.bitrate
                        )
                    }
                }

                // Spatial audio analysis and device capabilities
                val usesMpv = isMpvPlayback()
                if (!usesMpv) {
                    updateTrackInformation()
                }
                val hdrFormat = if (usesMpv) {
                    resolveMpvHdrFormatLabel()
                } else {
                    resolveExoHdrFormatLabel()
                }
                val isHdrPlayback = hdrFormat.isNotBlank()
                
                // Apply start maximized setting if enabled
                applyStartMaximizedSetting(context)

                playbackSpeed = 1f
                speedBeforeHold = 1f
                val userHardwareDecoding = playerPreferences.getMpvHardwareDecoding()
                if (userHardwareDecoding != PlayerPreferences.MPV_HARDWARE_DECODING_NONE) {
                    lastHardwareDecoding = userHardwareDecoding
                }
                val hardwareDecoding = MPVPlayer.hardwareDecodingFor(
                    mediaSource = primaryMediaSource,
                    userPreference = userHardwareDecoding,
                    mediaStreams = decodePolicyStreams
                )
                detectedVrLayout = vrLayout
                manualVrLayout = if (vrLayout == null) {
                    VrLayoutParser.guessFromAspect(vrVideoWidth, vrVideoHeight)
                } else {
                    null
                }
                if (vrLayout != null && isVrPart(mediaId)) vrPartsLayout = vrLayout
                vrDetectionDone = true
                _playerState.value = _playerState.value.copy(
                    isLoading = true,
                    isPlaying = false,
                    playWhenReady = startPlayback,
                    hasStartedPlayback = false,
                    mediaTitle = mediaTitle,
                    mediaLogoUrl = mediaLogoUrl,
                    seasonEpisodeLabel = seasonEpisodeLabel,
                    seriesName = itemDetails?.seriesName
                        ?.takeIf { seasonEpisodeLabel != null && it.isNotBlank() },
                    chapterMarkers = chapterMarkers,
                    recapStartMs = markerSegments.recap?.startMs,
                    recapEndMs = markerSegments.recap?.endMs,
                    introStartMs = markerSegments.intro?.startMs,
                    introEndMs = markerSegments.intro?.endMs,
                    creditsStartMs = markerSegments.credits?.startMs,
                    creditsEndMs = markerSegments.credits?.endMs,
                    previewStartMs = markerSegments.preview?.startMs,
                    previewEndMs = markerSegments.preview?.endMs,
                    isVideoTranscodingAllowed = isVideoTranscodingAllowed,
                    isAudioTranscodingAllowed = isAudioTranscodingAllowed,
                    currentAudioTranscodeMode = audioTranscodeMode,
                    spatializationResult = null,
                    isSpatialAudioEnabled = false,
                    spatialAudioFormat = "",
                    isHdrEnabled = isHdrPlayback,
                    hdrFormat = hdrFormat,
                    playbackSpeed = 1f,
                    hardwareDecoding = hardwareDecoding,
                    vrDetected = vrLayout != null,
                    vrManualAvailable = manualVrLayout != null,
                    vrFlatEnabled = false,
                    vrProjectionId = vrLayout?.id,
                    // 换引擎、重试、换画质会重新初始化同一条目，保留旋转；换到其它条目时复位。
                    videoRotationDegrees = if (mediaId == videoRotationMediaId) {
                        _playerState.value.videoRotationDegrees
                    } else {
                        0
                    }
                )
                if (usesMpv) {
                    updateApiTrackInformation()
                    // 识别为 VR 时默认转平面；load() 已清掉上一条的着色器，这里重新装载。用户可在控制层关闭。
                    vrLayout?.let(::enableVrFlatPlayback)
                }
                if (itemDetails != null) {
                    applyCommunityPlaybackSegments(mediaId = mediaId, itemDetails = itemDetails)
                }
                analyzeSpatialAudioAsync(
                    context = context,
                    mediaId = mediaId,
                    mediaStreams = apiMediaStreams,
                    helper = spatializerHelper
                )
                restorePeachPlaybackRate(mediaId)

            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (e: Exception) {
                Log.e(TAG, "Player initialization failed", e)
                if (exoPlayer == null && mpvPlayer == null) {
                    ActivePlayback.setActive(false)
                }
                _playerState.value = _playerState.value.copy(
                    isLoading = false,
                    error = e.message ?: "Unknown error occurred"
                )
            }
        }
    }

    fun initializeRemotePlayer(
        context: Context,
        mediaId: String,
        remoteUrl: String,
        title: String? = null,
        startPlayback: Boolean = true
    ) {
        releasePlayer()
        initializationJob = viewModelScope.launch {
            try {
                val mediaTitle = title?.takeIf { it.isNotBlank() } ?: "Trailer"
                ActivePlayback.setActive(true)
                remotePlaybackRequestKey = mediaId
                _playerState.value = PlayerState(
                    isLoading = true,
                    playWhenReady = startPlayback,
                    mediaTitle = mediaTitle
                )

                playerContext = context
                ensureThermalMonitor(context)
                activePlayerEngine = PlayerPreferences.PLAYER_ENGINE_EXO
                hasHandledPlaybackCompletion = false
                if (playbackSession.mediaId != mediaId) {
                    prematureEofRetries = 0
                    lastPrematureEofPositionMs = -1L
                }
                hasRenderedFirstFrame = false
                currentItemDetails = null
                apiMediaStreams = null
                decodePolicyStreams = null
                defaultAudioStreamIndex = null
                defaultSubtitleStreamIndex = null
                playbackSession = PlaybackSessionContext()
                playbackReporter.updateSession(playbackSession)

                val playbackStream = RemoteTrailerUrl.resolve(remoteUrl)
                ensureActive()
                if (remotePlaybackRequestKey != mediaId) return@launch
                configureScrubPreviewSource(
                    context = context,
                    uri = Uri.parse(playbackStream.url),
                    requestHeaders = emptyMap(),
                    warmPositionMs = 0L
                )
                fun mediaItem(url: String, mimeType: String?) =
                    MediaItem.Builder().setUri(Uri.parse(url)).setMimeType(mimeType).build()

                fun createSource(videoItem: MediaItem): ExoMediaSource {
                    val video = PlayerUtils.createStreamingMediaSource(context, videoItem)
                    val audioUrl = playbackStream.audioUrl?.takeIf { it.isNotBlank() } ?: return video
                    val audio = PlayerUtils.createStreamingMediaSource(
                        context,
                        mediaItem(audioUrl, playbackStream.audioMimeType)
                    )
                    return MergingMediaSource(video, audio)
                }

                val videoItem = mediaItem(playbackStream.url, playbackStream.mimeType)
                val playbackMediaSource = createSource(videoItem)
                exoPlayer = PlayerUtils.createPlayer(
                    context = context,
                    bufferOverride = if (PlayerUtils.isUnmeteredNetwork(context)) {
                        null
                    } else {
                        PlayerUtils.PlaybackBufferOverride(
                            minBufferMs = 30_000,
                            maxBufferMs = 180_000,
                            bufferForPlaybackMs = 2_500,
                            bufferForPlaybackAfterRebufferMs = 5_000
                        )
                    }
                )
                ActivePlayback.setActive(true)
                exoPlayer?.apply {
                    addListener(playerListener)
                    trackSelectionParameters = trackSelectionParameters
                        .buildUpon()
                        .setForceHighestSupportedBitrate(true)
                        .build()
                    setMediaSource(playbackMediaSource)
                    prepare()
                    playWhenReady = startPlayback
                }

                applyStartMaximizedSetting(context)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (e: Exception) {
                Log.e(TAG, "Remote trailer initialization failed", e)
                if (exoPlayer == null && mpvPlayer == null) {
                    ActivePlayback.setActive(false)
                }
                _playerState.value = _playerState.value.copy(
                    isLoading = false,
                    error = e.message ?: "Unable to play remote trailer",
                    playWhenReady = false,
                    isPlaying = false
                )
            }
        }
    }

    private fun analyzeSpatialAudioAsync(
        context: Context,
        mediaId: String,
        mediaStreams: List<MediaStream>?,
        helper: SpatializerHelper?
    ) {
        spatialAudioAnalysisJob?.cancel()
        val primaryAudioStream = mediaStreams
            ?.firstOrNull { it.type == "Audio" }
            ?: return

        spatialAudioAnalysisJob = viewModelScope.launch {
            val spatializationResult = withContext(Dispatchers.Default) {
                CodecCapabilityManager.canSpatializeAudioStream(
                    context = context,
                    audioStream = primaryAudioStream,
                    spatializerHelper = helper
                )
            }
            if (playbackSession.mediaId != mediaId) return@launch

            _playerState.value = _playerState.value.copy(
                spatializationResult = spatializationResult,
                isSpatialAudioEnabled = spatializationResult.canSpatialize,
                spatialAudioFormat = spatializationResult.spatialFormat
            )
        }
    }

    private fun updateMpvWatchdog() {
        val player = exoPlayer
        val mediaId = playbackSession.mediaId
        val shouldWatch = player != null &&
            mediaId != null &&
            !isMpvPlayback() &&
            !hasRenderedFirstFrame &&
            currentMediaHasVideo() &&
            player.playWhenReady &&
            player.playbackState == Player.STATE_READY

        if (!shouldWatch) {
            cancelMpvWatchdog()
            return
        }
        if (mpvWatchdogJob?.isActive == true) return

        cancelMpvWatchdog()
        mpvWatchdogJob = viewModelScope.launch {
            delay(MPV_FALLBACK_FIRST_FRAME_TIMEOUT_MS)
            val currentPlayer = exoPlayer ?: return@launch
            if (
                playbackSession.mediaId == mediaId &&
                !isMpvPlayback() &&
                !hasRenderedFirstFrame &&
                currentMediaHasVideo() &&
                currentPlayer.playWhenReady &&
                currentPlayer.playbackState == Player.STATE_READY
            ) {
                triggerMpvFallback()
            }
        }
    }

    private fun triggerMpvFallback(): Boolean {
        if (isMpvPlayback()) return false
        val context = playerContext ?: return false
        val mediaId = playbackSession.mediaId ?: return false

        cancelMpvWatchdog()

        val itemDetails = currentItemDetails
        val resumePositionMs = getCurrentPosition()
        val shouldResumePlaying = _playerState.value.playWhenReady || isPlayingNow()
        val preferredAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex
        val preferredSubtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex

        releasePlayer()
        initializePlayer(
            context = context,
            mediaId = mediaId,
            initialItemDetails = itemDetails,
            preferredAudioStreamIndex = preferredAudioStreamIndex,
            preferredSubtitleStreamIndex = preferredSubtitleStreamIndex,
            initialSeekPositionMs = resumePositionMs,
            startPlayback = shouldResumePlaying,
            forcedPlayerEngine = PlayerPreferences.PLAYER_ENGINE_MPV,
            mediaSourceId = requestedMediaSourceId
        )
        return true
    }

    /** 远程直链播放没有可重建的媒体会话，不支持中途换引擎。 */
    fun canSwitchPlayerEngine(): Boolean =
        remotePlaybackRequestKey == null && playbackSession.mediaId != null && playerContext != null

    /**
     * 在 MPV 与 ExoPlayer 之间切换当前播放的引擎，保留进度、播放状态和已选音轨/字幕。
     * 只影响本次播放，不改写设置里的默认引擎；条件不满足时不做任何事。
     */
    fun switchPlayerEngine() {
        if (!canSwitchPlayerEngine()) return
        val context = playerContext ?: return
        val mediaId = playbackSession.mediaId ?: return
        cancelMpvWatchdog()
        val targetEngine = if (isMpvPlayback()) {
            PlayerPreferences.PLAYER_ENGINE_EXO
        } else {
            PlayerPreferences.PLAYER_ENGINE_MPV
        }
        val itemDetails = currentItemDetails
        val resumePositionMs = getCurrentPosition()
        val shouldResumePlaying = _playerState.value.playWhenReady || isPlayingNow()
        val preferredAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex
        val preferredSubtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex

        releasePlayer()
        initializePlayer(
            context = context,
            mediaId = mediaId,
            initialItemDetails = itemDetails,
            preferredAudioStreamIndex = preferredAudioStreamIndex,
            preferredSubtitleStreamIndex = preferredSubtitleStreamIndex,
            initialSeekPositionMs = resumePositionMs,
            startPlayback = shouldResumePlaying,
            forcedPlayerEngine = targetEngine,
            mediaSourceId = requestedMediaSourceId
        )
    }

    /** 源视频宽度（像素）；未知时为 null。 */
    fun getSourceVideoWidth(): Int? =
        apiMediaStreams.orEmpty().firstOrNull { it.type.equals("Video", ignoreCase = true) }?.width

    /**
     * 是否提供「服务器转码为 4K」：片源宽于 4K（常见于 8K VR，超出多数设备的硬解上限）、
     * 账号允许视频转码、当前条目尚未降分辨率。
     */
    fun canRetryWithServerDownscale(): Boolean =
        canSwitchPlayerEngine() &&
            playbackSession.mediaId != serverDownscaleMediaId &&
            (getSourceVideoWidth() ?: 0) > SERVER_DOWNSCALE_WIDTH &&
            _playerState.value.isVideoTranscodingAllowed

    /**
     * 让服务器缩小到 4K 重新编码，从当前位置重试。DeviceProfile 声明 `Width ≤ 3840`，服务器据此不直放并缩放转码；
     * 需要服务器开启视频转码，8K 实时转码对服务器性能要求较高。
     */
    fun retryWithServerDownscale() {
        if (!canRetryWithServerDownscale()) return
        serverDownscaleMediaId = playbackSession.mediaId
        restartCurrentPlayback(forcedPlayerEngine = currentPlayerEngine())
    }

    /** 播放出错后从当前位置用同一引擎重试（服务器转码进程可能已被回收）。 */
    fun retryPlayback() {
        if (!canSwitchPlayerEngine()) return
        prematureEofRetries = 0
        lastPrematureEofPositionMs = -1L
        restartCurrentPlayback(forcedPlayerEngine = currentPlayerEngine())
    }

    private fun currentPlayerEngine(): String =
        if (isMpvPlayback()) PlayerPreferences.PLAYER_ENGINE_MPV else PlayerPreferences.PLAYER_ENGINE_EXO

    private fun restartCurrentPlayback(forcedPlayerEngine: String) {
        val context = playerContext ?: return
        val mediaId = playbackSession.mediaId ?: return
        cancelMpvWatchdog()
        val itemDetails = currentItemDetails
        val resumePositionMs = getCurrentPosition()
        val preferredAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex
        val preferredSubtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex
        releasePlayer()
        initializePlayer(
            context = context,
            mediaId = mediaId,
            initialItemDetails = itemDetails,
            preferredAudioStreamIndex = preferredAudioStreamIndex,
            preferredSubtitleStreamIndex = preferredSubtitleStreamIndex,
            initialSeekPositionMs = resumePositionMs,
            startPlayback = true,
            forcedPlayerEngine = forcedPlayerEngine,
            mediaSourceId = requestedMediaSourceId
        )
    }

    private fun cancelMpvWatchdog() {
        mpvWatchdogJob?.cancel()
        mpvWatchdogJob = null
    }

    private fun observePlaybackCachePolicy(context: Context) {
        cachePolicyJob?.cancel()
        cachePolicyJob = viewModelScope.launch {
            NetworkModule.observeNetworkAccess(context)
                .distinctUntilChanged()
                .collect {
                    mpvPlayer?.refreshCachePolicy()
                }
        }
    }

    private fun currentMediaHasVideo(): Boolean =
        apiMediaStreams.isNullOrEmpty() || apiMediaStreams.orEmpty().any { stream ->
            stream.type.equals("Video", ignoreCase = true)
        }

    private fun applyCommunityPlaybackSegments(mediaId: String, itemDetails: BaseItemDto) {
        communityPlaybackSegmentsJob?.cancel()
        communityPlaybackSegmentsJob = viewModelScope.launch {
            val serverSegments = mediaRepository.getServerPlaybackSegments(mediaId)
            if (playbackSession.mediaId == mediaId && serverSegments != null && serverSegments.hasAnySegments()) {
                _playerState.value = _playerState.value.applyingPlaybackSegments(
                    segments = serverSegments,
                    overrideExisting = true
                )
            }
            if (!itemDetails.type.equals("Episode", ignoreCase = true)) return@launch
            val playbackSegments = mediaRepository.getCommunityPlaybackSegments(itemDetails).getOrNull()
                ?: return@launch
            if (playbackSession.mediaId != mediaId) return@launch
            _playerState.value = _playerState.value.applyingPlaybackSegments(
                segments = playbackSegments,
                overrideExisting = false
            )
        }
    }

    fun seekTo(position: Long, exact: Boolean = true) {
        val duration = getDuration()
        val target = if (duration > 0L) position.coerceIn(0L, duration) else position.coerceAtLeast(0L)
        val alreadyBridged = seekTransitionUiState.bridgeVisible
        val alreadyTransitioning = isSeekTransitionActive || alreadyBridged
        cancelPendingSeek(restoreTransition = false)

        val prefetcher = segmentPrefetcher
        val currentPos = getCurrentPosition()
        val jumpDistanceMs = kotlin.math.abs(target - currentPos)
        val playingOrTransitioning = isPlayingNow() || alreadyTransitioning
        val shouldPrebufferBeforeJump = isPrebufferSeekEnabled() &&
            prefetcher != null &&
            playingOrTransitioning &&
            duration > 0L &&
            jumpDistanceMs > SEEK_PREBUFFER_MIN_JUMP_MS &&
            !isPositionAlreadyBuffered(target, currentPos, duration)
        val shouldUseNaturalTransition = playingOrTransitioning &&
            duration > 0L &&
            (shouldPrebufferBeforeJump || jumpDistanceMs >= SEEK_AUDIO_SOFTEN_MIN_JUMP_MS || alreadyTransitioning)

        if (!shouldUseNaturalTransition) {
            if (alreadyTransitioning || transitionAudioAttenuated) {
                resetSeekTransitionVisualsAndAudio()
            }
            performImmediateSeek(target, exact)
            return
        }

        pendingSeekJob = viewModelScope.launch {
            var bridgeDelayJob: Job? = null
            var prebufferHintJob: Job? = null
            seekTransitionYieldingSweep = true
            scrubGrabber?.preempt()
            try {
                // 1. 目标未在播放器内存缓冲就绪时：保持当前画面与声音自然续播，在后台按真实容器索引
                //    拉满至少 5 秒连续播放段落盘后再触发跳转；超过宽限时长后浮现带进度的轻量目标时间胶囊。
                if (shouldPrebufferBeforeJump && prefetcher != null) {
                    pendingSeekTargetMs = target
                    var hintShown = false
                    val latestProgressRef = java.util.concurrent.atomic.AtomicReference<Float?>(null)
                    val lastDispatchedPercent = java.util.concurrent.atomic.AtomicInteger(-1)
                    prebufferHintJob = launch {
                        delay(SEEK_PREBUFFER_HINT_DELAY_MS)
                        hintShown = true
                        seekTransitionUiState = seekTransitionUiState.copy(
                            prebufferingTargetMs = target,
                            prebufferingProgress = latestProgressRef.get()
                        )
                    }
                    try {
                        prefetcher.awaitPrioritySeekPrefetch(
                            targetMs = target,
                            totalDurationMs = duration,
                            onProgress = { progress ->
                                val clamped = progress.coerceIn(0f, 1f)
                                latestProgressRef.set(clamped)
                                val percent = (clamped * 100f).toInt()
                                val prev = lastDispatchedPercent.get()
                                if (prev < 0 || kotlin.math.abs(percent - prev) >= 2 || percent >= 99) {
                                    if (lastDispatchedPercent.compareAndSet(prev, percent)) {
                                        viewModelScope.launch {
                                            if (hintShown && pendingSeekTargetMs == target) {
                                                seekTransitionUiState = seekTransitionUiState.copy(
                                                    prebufferingTargetMs = target,
                                                    prebufferingProgress = latestProgressRef.get()
                                                )
                                            }
                                        }
                                    }
                                }
                            }
                        )
                    } finally {
                        prebufferHintJob?.cancel()
                        prebufferHintJob = null
                        if (pendingSeekTargetMs == target) {
                            pendingSeekTargetMs = null
                        }
                        if (seekTransitionUiState.prebufferingTargetMs == target) {
                            seekTransitionUiState = seekTransitionUiState.copy(
                                prebufferingTargetMs = null,
                                prebufferingProgress = null
                            )
                        }
                    }
                }

                // 2. 余弦微衰减音频（消除切点爆音与人声硬截断），同时按场景自适应选择视觉衔接：
                //    - 有目标邻近关键帧且经过预缓冲/连续跳转：柔焦溶入目标帧，零黑屏；
                //    - 普通已缓冲快跳：保持原画面零遮挡，仅在解码耗时超过宽限期时轻柔浮现桥接层。
                isSeekTransitionActive = true
                val proactiveBridgeFrame = if (shouldPrebufferBeforeJump || alreadyBridged) {
                    snapshotSeekBridgeFrame(target)
                } else {
                    null
                }
                if (proactiveBridgeFrame != null || alreadyBridged) {
                    seekTransitionUiState = SeekTransitionUiState(
                        bridgeVisible = true,
                        previewFrame = proactiveBridgeFrame ?: seekTransitionUiState.previewFrame,
                        prebufferingTargetMs = null,
                        prebufferingProgress = null
                    )
                }

                fadePlayerAudioVolume(
                    toFactor = SEEK_AUDIO_DUCK_FLOOR,
                    durationMs = if (shouldPrebufferBeforeJump) {
                        SEEK_AUDIO_DUCK_OUT_LONG_MS
                    } else {
                        SEEK_AUDIO_DUCK_OUT_FAST_MS
                    }
                )

                // 3. 执行解码器跳转并等待目标首帧与音画时钟对齐；若超时宽限仍未就绪，再轻柔启用视觉桥接。
                if (!seekTransitionUiState.bridgeVisible) {
                    bridgeDelayJob = launch {
                        delay(SEEK_VISUAL_BRIDGE_DELAY_MS)
                        val delayedFrame = snapshotSeekBridgeFrame(target)
                        seekTransitionUiState = SeekTransitionUiState(
                            bridgeVisible = true,
                            previewFrame = delayedFrame,
                            prebufferingTargetMs = null,
                            prebufferingProgress = null
                        )
                    }
                }

                val seekStartedAtMs = SystemClock.elapsedRealtime()
                val readySignal = CompletableDeferred<Unit>()
                pendingSeekReadySignal = readySignal
                performImmediateSeek(target, exact)
                withTimeoutOrNull(SEEK_READY_WAIT_TIMEOUT_MS) {
                    readySignal.await()
                }
                if (pendingSeekReadySignal === readySignal) {
                    pendingSeekReadySignal = null
                }
                bridgeDelayJob?.cancel()
                bridgeDelayJob = null

                val waitElapsedMs = SystemClock.elapsedRealtime() - seekStartedAtMs
                val bridgeWasShown = seekTransitionUiState.bridgeVisible
                if (bridgeWasShown || waitElapsedMs >= SEEK_SETTLE_MIN_WAIT_MS) {
                    // 为 SurfaceView 提交目标首帧留出约 1~2 帧余量，避免桥接层提前撤离。
                    delay(SEEK_POST_READY_SETTLE_MS)
                }

                // 4. 桥接层平滑溶出 + 音频余弦回升；保留 previewFrame 直到淡出结束再释放。
                if (bridgeWasShown) {
                    seekTransitionUiState = seekTransitionUiState.copy(
                        bridgeVisible = false,
                        prebufferingTargetMs = null,
                        prebufferingProgress = null
                    )
                }
                fadePlayerAudioVolume(
                    toFactor = 1f,
                    durationMs = if (bridgeWasShown) {
                        SEEK_AUDIO_SWELL_IN_LONG_MS
                    } else {
                        SEEK_AUDIO_SWELL_IN_FAST_MS
                    }
                )
                isSeekTransitionActive = false

                if (bridgeWasShown && seekTransitionUiState.previewFrame != null) {
                    delay(SEEK_BRIDGE_FADE_OUT_CLEANUP_MS)
                    if (!seekTransitionUiState.bridgeVisible) {
                        seekTransitionUiState = seekTransitionUiState.copy(previewFrame = null)
                    }
                }
            } catch (cancelled: CancellationException) {
                prebufferHintJob?.cancel()
                bridgeDelayJob?.cancel()
                throw cancelled
            } catch (_: Exception) {
                prebufferHintJob?.cancel()
                bridgeDelayJob?.cancel()
                resetSeekTransitionVisualsAndAudio()
            } finally {
                if (pendingSeekJob === coroutineContext[Job]) {
                    seekTransitionYieldingSweep = false
                }
            }
        }
    }

    /**
     * 为视觉桥接层截取目标位置的邻近关键帧只读副本。
     * 仅在画面未缩放、未平移、未旋转且非 VR 平面投影时启用，保证桥接帧与真实视频构图严格一致。
     */
    private fun snapshotSeekBridgeFrame(targetMs: Long): Bitmap? {
        val state = _playerState.value
        if (
            state.vrFlatEnabled ||
            state.videoRotationDegrees != 0 ||
            state.videoWidthFraction != DEFAULT_VIDEO_WIDTH_FRACTION ||
            state.videoScale != 1f ||
            state.videoOffsetX != 0f ||
            state.videoOffsetY != 0f
        ) {
            return null
        }
        val sourceBitmap = synchronized(scrubFrameLock) {
            val candidate = scrubFrames.exact(targetMs)
                ?: scrubFrames.nearest(targetMs, SEEK_BRIDGE_FRAME_MAX_DELTA_MS)
            candidate?.takeIf { !it.isRecycled }?.let { bitmap ->
                runCatching {
                    bitmap.copy(bitmap.config ?: Bitmap.Config.ARGB_8888, false)
                }.getOrNull()
            }
        }
        return sourceBitmap
    }

    private fun isPositionAlreadyBuffered(
        targetMs: Long,
        currentPosMs: Long,
        durationMs: Long
    ): Boolean {
        val playerBuffered = exoPlayer?.bufferedPosition
            ?: mpvPlayer?.bufferedPosition
            ?: currentPosMs
        val requiredAheadMs = minOf(
            SEEK_MEMORY_BUFFER_READY_MS,
            (durationMs - targetMs).coerceAtLeast(0L)
        )
        // 仅当播放器自身解复用内存缓冲已明确覆盖目标及后续足够余量时直接放行；
        // 磁盘缓存命中判定交由预缓冲器按真实容器索引校验，避免高 VBR 片源线性估算误判。
        return targetMs in currentPosMs..playerBuffered &&
            playerBuffered - targetMs >= requiredAheadMs
    }

    private fun performImmediateSeek(target: Long, exact: Boolean) {
        latestPlaybackPositionMs = target
        segmentPrefetcher?.notifySeek()
        exoPlayer?.let { player ->
            player.setSeekParameters(if (exact) SeekParameters.EXACT else SeekParameters.CLOSEST_SYNC)
            player.seekTo(target)
            return
        }
        val player = mpvPlayer ?: return
        player.seekTo(target, exact)
        _playerState.value = _playerState.value.copy(currentPosition = target)
        playbackReporter.onPlaybackPositionDiscontinuity()
    }

    /**
     * 从当前真实增益 [currentAudioGainFactor] 平滑渐变到 [toFactor]：
     * 采用起止斜率为零的余弦 S 曲线，连续打断跳转时也不会产生音量跳变或爆音。
     */
    private suspend fun fadePlayerAudioVolume(
        toFactor: Float,
        durationMs: Long
    ) {
        val targetFactor = toFactor.coerceIn(0f, 1f)
        val startFactor = currentAudioGainFactor.coerceIn(0f, 1f)
        val delta = kotlin.math.abs(targetFactor - startFactor)
        val baseVolume = _playerState.value.volume.coerceIn(0f, 1f)
        if (delta < 0.005f) {
            currentAudioGainFactor = targetFactor
            transitionAudioAttenuated = targetFactor < 0.995f
            applyPlayerAudioGain(baseVolume * targetFactor)
            return
        }
        val scaledDurationMs = (durationMs * delta).toLong().coerceAtLeast(SEEK_AUDIO_FADE_STEP_MS)
        val steps = (scaledDurationMs / SEEK_AUDIO_FADE_STEP_MS).toInt().coerceAtLeast(1)
        transitionAudioAttenuated = targetFactor < 0.995f || startFactor < 0.995f
        for (step in 1..steps) {
            val linear = step.toDouble() / steps.toDouble()
            val eased = (0.5 * (1.0 - kotlin.math.cos(Math.PI * linear))).toFloat()
            val factor = (startFactor + (targetFactor - startFactor) * eased).coerceIn(0f, 1f)
            currentAudioGainFactor = factor
            applyPlayerAudioGain(_playerState.value.volume.coerceIn(0f, 1f) * factor)
            if (step < steps) {
                delay(SEEK_AUDIO_FADE_STEP_MS)
            }
        }
        currentAudioGainFactor = targetFactor
        transitionAudioAttenuated = targetFactor < 0.995f
        applyPlayerAudioGain(_playerState.value.volume.coerceIn(0f, 1f) * currentAudioGainFactor)
    }

    private fun applyPlayerAudioGain(gain: Float) {
        val clamped = gain.coerceIn(0f, 1f)
        exoPlayer?.volume = clamped
        mpvPlayer?.setVolume(clamped)
    }

    private fun notifySeekFrameReady() {
        pendingSeekReadySignal?.complete(Unit)
    }

    private fun resetSeekTransitionVisualsAndAudio() {
        seekTransitionYieldingSweep = false
        pendingSeekReadySignal?.complete(Unit)
        pendingSeekReadySignal = null
        seekTransitionUiState = SeekTransitionUiState()
        isSeekTransitionActive = false
        currentAudioGainFactor = 1f
        if (transitionAudioAttenuated) {
            transitionAudioAttenuated = false
            applyPlayerAudioGain(_playerState.value.volume)
        }
    }

    private fun cancelPendingSeek(restoreTransition: Boolean = true) {
        pendingSeekJob?.cancel()
        pendingSeekJob = null
        pendingSeekTargetMs = null
        pendingSeekReadySignal?.complete(Unit)
        pendingSeekReadySignal = null
        segmentPrefetcher?.cancelPrioritySeek()
        if (restoreTransition) {
            resetSeekTransitionVisualsAndAudio()
        } else if (seekTransitionUiState.prebufferingTargetMs != null) {
            seekTransitionUiState = seekTransitionUiState.copy(
                prebufferingTargetMs = null,
                prebufferingProgress = null
            )
        }
    }

    fun play() {
        exoPlayer?.play()
        mpvPlayer?.play()
        if (isMpvPlayback()) {
            _playerState.value = _playerState.value.copy(isPlaying = true, playWhenReady = true)
        }
        segmentPrefetcher?.notifyStateChanged()
    }

    fun pause() {
        cancelPendingSeek()
        exoPlayer?.pause()
        mpvPlayer?.pause()
        if (isMpvPlayback()) {
            _playerState.value = _playerState.value.copy(isPlaying = false, playWhenReady = false)
        }
        segmentPrefetcher?.notifyStateChanged()
        persistPosition()
    }

    /** 播放页非画中画退至后台：暂停播放并挂起后台预取与抽帧，避免后台持续消耗网络/CPU/闪存。 */
    fun onHostBackgrounded() {
        isHostInBackground = true
        pause()
        scrubGrabber?.preempt()
        segmentPrefetcher?.notifyStateChanged()
    }

    /** 播放页回到前台：允许预取与抽帧按播放状态恢复。 */
    fun onHostForegrounded() {
        isHostInBackground = false
        segmentPrefetcher?.notifyStateChanged()
    }

    fun seekToProgress(progress: Float, exact: Boolean = true) {
        val duration = getDuration()
        if (duration > 0L) {
            seekTo((duration * progress).toLong(), exact && isPreciseSeekEnabled())
        }
    }

    /** 「精准定位」设置：用户拖动 / 快进快退的跳转是否对准帧（起播与恢复位置始终精确）。 */
    private fun isPreciseSeekEnabled(): Boolean =
        playerContext?.let { PlayerBehaviorPreferences(it).preciseSeek } ?: true

    private fun isPrebufferSeekEnabled(): Boolean =
        playerContext?.let { PlayerBehaviorPreferences(it).prebufferSeek } ?: false

    fun seekBy(deltaMs: Long) {
        val currentPosition = getCurrentPosition()
        val duration = getDuration()
        val targetPosition = if (duration > 0L) {
            (currentPosition + deltaMs).coerceIn(0L, duration)
        } else {
            (currentPosition + deltaMs).coerceAtLeast(0L)
        }
        seekTo(targetPosition, isPreciseSeekEnabled())
    }

    /**
     * @param remember 用户主动选的倍速写回 Peach 播放记忆；长按与快捷切换的临时倍速不写。
     */
    fun setPlaybackSpeed(speed: Float, retunePerformance: Boolean = true, remember: Boolean = true) {
        playbackSpeed = speed.coerceIn(0.25f, 4f)
        if (remember) rememberPeachPlaybackRate(playbackSpeed)
        exoPlayer?.setPlaybackSpeed(playbackSpeed)
        mpvPlayer?.setSpeed(playbackSpeed.toDouble(), retunePerformance = retunePerformance)
        segmentPrefetcher?.notifyStateChanged()
        _playerState.value = _playerState.value.copy(playbackSpeed = playbackSpeed)
    }

    fun nudgePlaybackSpeed(delta: Float) {
        val stepped = ((playbackSpeed + delta) * 20f).toInt() / 20f
        setPlaybackSpeed(stepped)
    }

    fun toggleHardwareDecoding() {
        val context = playerContext ?: return
        val preferences = PlayerPreferences(context)
        val current = preferences.getMpvHardwareDecoding()
        val next = if (current == PlayerPreferences.MPV_HARDWARE_DECODING_NONE) {
            lastHardwareDecoding.takeIf {
                it != PlayerPreferences.MPV_HARDWARE_DECODING_NONE
            } ?: PlayerPreferences.DEFAULT_MPV_HARDWARE_DECODING
        } else {
            lastHardwareDecoding = current
            PlayerPreferences.MPV_HARDWARE_DECODING_NONE
        }
        preferences.setMpvHardwareDecoding(next)
        val applied = MPVPlayer.hardwareDecodingFor(
            mediaSource = null,
            userPreference = next,
            mediaStreams = decodePolicyStreams
        )
        mpvPlayer?.setHardwareDecoding(applied)
        mpvPlayer?.applyStreamColorPolicy(decodePolicyStreams)
        _playerState.value = _playerState.value.copy(hardwareDecoding = applied)
    }

    fun toggleVrFlatPlayback() {
        val layout = detectedVrLayout ?: manualVrLayout ?: return
        if (_playerState.value.vrFlatEnabled) {
            disableVrFlatPlayback()
        } else {
            enableVrFlatPlayback(layout)
        }
    }

    fun selectVrProjection(id: String) {
        val layout = VrLayoutParser.layoutForId(id) ?: return
        detectedVrLayout = layout
        if (isVrPart(currentItemDetails?.id)) vrPartsLayout = layout
        _playerState.value = _playerState.value.copy(
            vrDetected = true,
            vrProjectionId = layout.id
        )
        if (_playerState.value.vrFlatEnabled) {
            enableVrFlatPlayback(layout)
        }
    }

    /**
     * 拖动视角：[fingerDx]/[fingerDy] 是手指位移占视图高度的比例（右/下为正）。
     * 按画面中心的角分辨率 2·tan(竖直半视场)/高度 换算，让画面内容"粘"在手指下；FOV 缩放后同样跟手。
     * FOV 沿画面长边定义，宽画面的竖直半视场正切要除以宽高比（与 vr_flatten.glsl 一致）。
     */
    fun applyVrLookDrag(fingerDx: Float, fingerDy: Float) {
        if (!_playerState.value.vrFlatEnabled) return
        val layout = detectedVrLayout ?: return
        val aspect = (getSourceVideoAspectRatio() ?: (16f / 9f)).coerceAtLeast(1f)
        val degreesPerHeight = Math.toDegrees(
            2.0 * kotlin.math.tan(Math.toRadians(vrOutputFov / 2.0)) / aspect
        ).toFloat()
        // 右拖：内容右移 = 视角左转（yaw 减小）；下拖：内容下移 = 视角上抬（pitch 增大）。
        vrYaw = (vrYaw - fingerDx * degreesPerHeight).coerceIn(-layout.yawLimit, layout.yawLimit)
        vrPitch = (vrPitch + fingerDy * degreesPerHeight).coerceIn(-85f, 85f)
        mpvPlayer?.setVrLook(layout, vrYaw, vrPitch, vrOutputFov)
    }

    /** 陀螺仪：按设备转动的角度增量（度，右 / 上为正）转动视角，与拖动叠加。 */
    fun applyVrLookRotation(deltaYaw: Float, deltaPitch: Float) {
        if (!_playerState.value.vrFlatEnabled) return
        val layout = detectedVrLayout ?: return
        vrYaw = (vrYaw + deltaYaw).coerceIn(-layout.yawLimit, layout.yawLimit)
        vrPitch = (vrPitch + deltaPitch).coerceIn(-85f, 85f)
        mpvPlayer?.setVrLook(layout, vrYaw, vrPitch, vrOutputFov)
    }

    fun applyVrFovScale(scaleFactor: Float) {
        if (!_playerState.value.vrFlatEnabled) return
        val layout = detectedVrLayout ?: return
        if (scaleFactor <= 0f) return
        vrOutputFov = (vrOutputFov / scaleFactor).coerceIn(
            VrFlattenFilter.MIN_OUTPUT_FOV,
            VrFlattenFilter.MAX_OUTPUT_FOV
        )
        mpvPlayer?.setVrLook(layout, vrYaw, vrPitch, vrOutputFov)
    }

    /**
     * 多 CD / 分段影片的播放列表（含主条目）。各分段文件名写法常不一致，只要有一段能识别出 VR，
     * 其余分段就沿用同一排布；列表晚于起播到达时，当前分段若还没识别出来就补上并按识别结果自动转平面。
     */
    fun setVrPartsPlaylist(parts: List<BaseItemDto>) {
        val sameGroup = parts.map { it.id } == vrPartsPlaylist.map { it.id }
        vrPartsPlaylist = parts
        if (!sameGroup) {
            vrPartsLayout = null
            val currentId = currentItemDetails?.id
            if (isVrPart(currentId)) vrPartsLayout = detectedVrLayout
        }
        if (!vrDetectionDone) return
        val currentId = currentItemDetails?.id ?: return
        if (detectedVrLayout != null || !isVrPart(currentId)) return
        val layout = vrLayoutFromParts(currentId) ?: return
        detectedVrLayout = layout
        manualVrLayout = null
        _playerState.value = _playerState.value.copy(
            vrDetected = true,
            vrManualAvailable = false,
            vrProjectionId = layout.id
        )
        if (isMpvPlayback()) enableVrFlatPlayback(layout)
    }

    private fun isVrPart(mediaId: String?): Boolean {
        return mediaId != null && vrPartsPlaylist.size > 1 && vrPartsPlaylist.any { it.id == mediaId }
    }

    /** 当前分段识别不出时，按同组其它分段（已识别 / 手动选定的结果优先，其次是其文件名）推断排布。 */
    private fun vrLayoutFromParts(mediaId: String): VrLayout? {
        if (!isVrPart(mediaId)) return null
        vrPartsLayout?.takeIf { VrLayoutParser.fitsVideoSize(it, vrVideoWidth, vrVideoHeight) }?.let { return it }
        return vrPartsPlaylist.asSequence()
            .filter { it.id != mediaId }
            .mapNotNull { part ->
                VrLayoutParser.parse(
                    mediaSourcePath = part.mediaSources?.firstOrNull()?.path,
                    itemPath = part.path,
                    itemName = part.name,
                    tags = part.tags,
                    videoWidth = vrVideoWidth,
                    videoHeight = vrVideoHeight
                )
            }
            .firstOrNull()
    }

    private fun enableVrFlatPlayback(layout: VrLayout) {
        detectedVrLayout = layout
        if (isVrPart(currentItemDetails?.id)) vrPartsLayout = layout
        resetVrLook()
        mpvPlayer?.setVrFlattenShader(layout, vrYaw, vrPitch, vrOutputFov)
        _playerState.value = _playerState.value.copy(
            vrDetected = true,
            vrFlatEnabled = true,
            vrProjectionId = layout.id
        )
    }

    private fun disableVrFlatPlayback() {
        mpvPlayer?.setVrFlattenShader(null)
        resetVrLook()
        _playerState.value = _playerState.value.copy(vrFlatEnabled = false)
    }

    private fun resetVrPlayback() {
        detectedVrLayout = null
        manualVrLayout = null
        vrDetectionDone = false
        vrVideoWidth = null
        vrVideoHeight = null
        resetVrLook()
        _playerState.value = _playerState.value.copy(
            vrDetected = false,
            vrManualAvailable = false,
            vrFlatEnabled = false,
            vrProjectionId = null
        )
    }

    private fun resetVrLook() {
        vrYaw = 0f
        vrPitch = 0f
        vrOutputFov = VrFlattenFilter.DEFAULT_OUTPUT_FOV
    }

    fun beginHoldSpeed(speed: Float) {
        speedBeforeHold = playbackSpeed
        setPlaybackSpeed(speed, retunePerformance = false, remember = false)
    }

    fun endHoldSpeed() {
        setPlaybackSpeed(speedBeforeHold, retunePerformance = false, remember = false)
    }

    /** 点击动作「倍速播放」：切到 [speed]，已是该速度时恢复之前的速度（之前也是它时回到 1x）。返回切换后的速度。 */
    fun toggleSpeedBoost(speed: Float): Float {
        if (playbackSpeed == speed) {
            setPlaybackSpeed(if (speedBeforeHold == speed) 1f else speedBeforeHold, remember = false)
        } else {
            speedBeforeHold = playbackSpeed
            setPlaybackSpeed(speed, remember = false)
        }
        return playbackSpeed
    }

    private var lastRenderedFrames = -1
    private var lastRenderedAt = 0L

    /**
     * OSD「实时帧率」：MPV 用其估算值；ExoPlayer 按两次调用间解码器输出到屏幕的帧数计算（每秒调用一次），
     * 首次调用或计数重置时返回 null。
     */
    fun sampleRenderedFrameRate(): Double? {
        mpvPlayer?.let { return it.estimatedFrameRate() }
        val counters = exoPlayer?.videoDecoderCounters ?: return null
        counters.ensureUpdated()
        val frames = counters.renderedOutputBufferCount
        val now = android.os.SystemClock.elapsedRealtime()
        val previous = lastRenderedFrames
        val elapsed = now - lastRenderedAt
        lastRenderedFrames = frames
        lastRenderedAt = now
        if (previous < 0 || frames < previous || elapsed <= 0) return null
        return (frames - previous) * 1000.0 / elapsed
    }

    fun getCurrentPosition(): Long {
        val position = exoPlayer?.currentPosition ?: mpvPlayer?.currentPosition ?: 0L
        latestPlaybackPositionMs = position
        return position
    }

    fun getBufferedPosition(includeDisk: Boolean = true): Long {
        val duration = getDuration()
        val position = getCurrentPosition()
        val exo = exoPlayer
        val playerBuffered = if (exo != null) {
            val buffered = exo.bufferedPosition.coerceAtLeast(position)
            latestExoBufferAheadMs = (buffered - position).coerceAtLeast(0L)
            buffered
        } else {
            val mpv = mpvPlayer ?: return 0L
            mpv.bufferedPosition.coerceAtLeast(position)
        }
        // 控件隐藏时只为弱网策略更新内存缓冲，不枚举磁盘分片。
        if (!includeDisk) return playerBuffered
        scheduleDiskCacheSnapshotRefresh(position = position, duration = duration, playerBuffered = playerBuffered)
        val diskBuffered = cachedDiskBufferedMs.takeIf { it >= position } ?: position
        val raw = maxOf(playerBuffered, diskBuffered)
        return if (duration > 0L) raw.coerceAtMost(duration) else raw
    }

    /** 返回进度条上所有已缓冲的时间区间（毫秒，含内存与多段磁盘缓存）；磁盘区间在 IO 线程低频刷新，避免阻塞主线程。 */
    fun getBufferedRanges(): List<LongRange> {
        val duration = getDuration()
        if (duration <= 0L) return emptyList()
        val position = getCurrentPosition().coerceIn(0L, duration)
        val playerBuffered = (exoPlayer?.bufferedPosition ?: mpvPlayer?.bufferedPosition ?: position)
            .coerceIn(position, duration)
        val prefetcher = segmentPrefetcher
        if (prefetcher != null) {
            scheduleDiskCacheSnapshotRefresh(position = position, duration = duration, playerBuffered = playerBuffered)
            val cached = cachedDiskBufferedRanges
            if (cached.isNotEmpty()) return cached
        }
        return if (playerBuffered > position) listOf(position..playerBuffered) else emptyList()
    }

    private fun scheduleDiskCacheSnapshotRefresh(position: Long, duration: Long, playerBuffered: Long) {
        val prefetcher = segmentPrefetcher ?: return
        if (duration <= 0L || isHostInBackground) return
        val now = SystemClock.elapsedRealtime()
        if (now - lastDiskCacheQueryAtMs < 1_200L || diskCacheQueryJob?.isActive == true) return
        lastDiskCacheQueryAtMs = now
        diskCacheQueryJob = viewModelScope.launch(Dispatchers.IO) {
            val diskBuffered = prefetcher.estimateContiguousCachedPositionMs(position, duration)
            val ranges = prefetcher.getBufferedTimeRanges(
                totalDurationMs = duration,
                currentPositionMs = position,
                playerBufferedMs = playerBuffered
            )
            withContext(Dispatchers.Main.immediate) {
                if (segmentPrefetcher === prefetcher) {
                    cachedDiskBufferedMs = diskBuffered
                    cachedDiskBufferedRanges = ranges
                }
            }
        }
    }

    fun isPlayingNow(): Boolean = exoPlayer?.isPlaying == true || mpvPlayer?.isPlaying == true

    /** 返回当前视频真实显示宽高比，供竖屏预览卡片与字幕黑边定位使用。 */
    fun currentVideoAspectRatio(): Float {
        mpvPlayer?.videoAspectRatio?.takeIf { it.isFinite() && it > 0.1f }?.let { return it }
        exoPlayer?.videoSize?.let { size ->
            if (size.width > 0 && size.height > 0) {
                val ratio = (size.width.toFloat() * size.pixelWidthHeightRatio) / size.height.toFloat()
                if (ratio.isFinite() && ratio > 0.1f) return ratio.coerceIn(0.2f, 5f)
            }
        }
        return PlayerPreferences.DEFAULT_VIDEO_ASPECT
    }

    fun getDuration(): Long {
        val playerDuration = exoPlayer?.duration?.coerceAtLeast(0L) ?: mpvPlayer?.duration ?: 0L
        val resolved = when {
            playerDuration > 0L -> playerDuration
            isoResolvedDurationMs > 0L -> isoResolvedDurationMs
            else -> currentItemDetails?.runTimeTicks?.takeIf { it > 0L }?.div(10_000L) ?: 0L
        }
        if (resolved > 0L) latestPlaybackDurationMs = resolved
        return resolved
    }

    private fun startSegmentPrefetcher(
        context: Context,
        source: ScrubPreviewSource,
        initialSize: Long?,
        bitrateBps: Int?
    ) {
        stopSegmentPrefetcher()
        segmentPrefetcher = PlaybackSegmentPrefetcher(
            context = context.applicationContext,
            scope = viewModelScope,
            source = source,
            initialSize = initialSize,
            bitrateBps = bitrateBps,
            playerBufferBytes = if (mpvPlayer != null) {
                PlayerUtils.playbackCacheBudget(context).cacheSizeMb * 1024 * 1024
            } else {
                PlayerUtils.exoBufferBudgetBytes(context)
            },
            hasStartedPlayback = { _playerState.value.hasStartedPlayback },
            isPlayerLoading = { _playerState.value.isLoading },
            isScrubbingActive = { scrubPreviewQueued || scrubInteractionActive },
            currentPositionMs = { mpvPlayer?.currentPosition ?: latestPlaybackPositionMs },
            durationMs = {
                mpvPlayer?.duration?.takeIf { it > 0L }
                    ?: latestPlaybackDurationMs.takeIf { it > 0L }
                    ?: _playerState.value.duration
            },
            readFrontierBytes = { mpvReadFrontierBytes },
            playerBufferAheadMs = {
                mpvPlayer?.bufferAheadMs ?: latestExoBufferAheadMs
            },
            isPlayerPaused = { !_playerState.value.playWhenReady },
            isAppInBackground = { isHostInBackground },
            isThermallyThrottled = { isThermallyThrottled || mpvPlayer?.isThermallyThrottled == true },
            playbackSpeed = { playbackSpeed }
        ).also { it.start() }
    }

    private fun ensureThermalMonitor(context: Context) {
        if (thermalMonitor != null) return
        val monitor = MpvThermalMonitor(context.applicationContext) { level ->
            val throttled = level != MpvThermalMonitor.ThermalLevel.NORMAL
            viewModelScope.launch(Dispatchers.Main.immediate) {
                isThermallyThrottled = throttled
            }
            segmentPrefetcher?.notifyStateChanged()
        }
        monitor.start()
        thermalMonitor = monitor
        isThermallyThrottled = monitor.isThrottled
    }

    private fun stopSegmentPrefetcher() {
        segmentPrefetcher?.stop()
        segmentPrefetcher = null
        diskCacheQueryJob?.cancel()
        diskCacheQueryJob = null
        cachedDiskBufferedRanges = emptyList()
        cachedDiskBufferedMs = 0L
        lastDiskCacheQueryAtMs = 0L
    }

    fun updateNextEpisodeCache(
        context: Context,
        nextEpisodeId: String?,
        preferredAudioStreamIndex: Int?,
        preferredSubtitleStreamIndex: Int?
    ) {
        val playerPreferences = PlayerPreferences(context)
        val targetEpisodeId = nextEpisodeId?.takeIf { it.isNotBlank() }
        if (
            targetEpisodeId == null ||
            targetEpisodeId == playbackSession.mediaId ||
            !playerPreferences.isCacheNextEpisodeEnabled()
        ) {
            cancelNextEpisodePrefetch()
            return
        }
        val prefetchSignature = buildString {
            append(targetEpisodeId)
            append('|')
            append(preferredAudioStreamIndex ?: "auto")
            append('|')
            append(preferredSubtitleStreamIndex ?: "auto")
            append('|')
            append(playerPreferences.getStreamingQuality())
            append('|')
            append(playerPreferences.getAudioTranscodeMode().name)
        }

        if (
            nextEpisodePrefetchSignature == prefetchSignature &&
            nextEpisodePrefetchJob?.isActive == true
        ) {
            return
        }

        cancelNextEpisodePrefetch()
        nextEpisodePrefetchSignature = prefetchSignature
        nextEpisodePrefetchJob = viewModelScope.launch(Dispatchers.IO) {
            runCatching {
                prefetchNextEpisode(
                    context = context.applicationContext,
                    nextEpisodeId = targetEpisodeId,
                    preferredAudioStreamIndex = preferredAudioStreamIndex,
                    preferredSubtitleStreamIndex = preferredSubtitleStreamIndex,
                    playerPreferences = playerPreferences
                )
            }.onFailure { error ->
                Log.d(TAG, "Skipping next-episode cache prefetch for $targetEpisodeId", error)
            }
        }
    }

    private suspend fun prefetchNextEpisode(
        context: Context,
        nextEpisodeId: String,
        preferredAudioStreamIndex: Int?,
        preferredSubtitleStreamIndex: Int?,
        playerPreferences: PlayerPreferences
    ) {
        val nextDownloadRepository = downloadRepository ?: DownloadRepositoryProvider.getInstance(context)
        val offlinePath = nextDownloadRepository.getOfflineFilePath(nextEpisodeId)
        if (!offlinePath.isNullOrBlank()) {
            return
        }

        val isVideoTranscodingAllowed = isVideoTranscodingAllowedForUser()
        val isAudioTranscodingAllowed = isAudioTranscodingAllowedForUser()
        val audioTranscodeMode = if (isAudioTranscodingAllowed) {
            playerPreferences.getAudioTranscodeMode()
        } else {
            AudioTranscodeMode.AUTO
        }
        val maxStreamingBitrate = if (isVideoTranscodingAllowed) {
            playerPreferences.getMaxStreamingBitrate()
        } else {
            null
        }
        val maxStreamingHeight = if (isVideoTranscodingAllowed) {
            playerPreferences.getStreamingQualityMaxHeight()
        } else {
            null
        }

        val playbackInfo = mediaRepository.getPlaybackInfo(
            itemId = nextEpisodeId,
            maxStreamingBitrate = maxStreamingBitrate,
            audioStreamIndex = preferredAudioStreamIndex,
            subtitleStreamIndex = preferredSubtitleStreamIndex,
            audioTranscodeMode = audioTranscodeMode
        ).getOrNull() ?: return

        val playbackRequest = mediaRepository.getPlaybackRequest(
            itemId = nextEpisodeId,
            maxStreamingBitrate = maxStreamingBitrate,
            maxStreamingHeight = maxStreamingHeight,
            audioStreamIndex = preferredAudioStreamIndex,
            subtitleStreamIndex = preferredSubtitleStreamIndex,
            audioTranscodeMode = audioTranscodeMode,
            includeAccessToken = isMpvPlayback(),
            playbackInfo = playbackInfo
        ).getOrNull() ?: return

        val streamingUrl = playbackRequest.url?.takeIf { it.isNotBlank() } ?: return
        val nextMediaItem = streamingMediaItem(streamingUrl = streamingUrl)
        val localConfiguration = nextMediaItem.localConfiguration ?: return
        val prefetchBytes = nextEpisodePrefetchBytes(
            playerPreferences = playerPreferences,
            sourceBitrate = playbackInfo.mediaSources?.firstOrNull()?.bitrate,
            maxStreamingBitrate = maxStreamingBitrate
        )

        PlayerUtils.prefetchStreamingMedia(
            context = context,
            streamUri = localConfiguration.uri,
            cacheKey = localConfiguration.customCacheKey,
            maxBytes = prefetchBytes,
            requestHeaders = playbackRequest.requestHeaders
        )
    }

    private fun nextEpisodePrefetchBytes(
        playerPreferences: PlayerPreferences,
        sourceBitrate: Int?,
        maxStreamingBitrate: Int?
    ): Long {
        val bitrateBitsPerSecond = when {
            maxStreamingBitrate != null && maxStreamingBitrate > 0 -> maxStreamingBitrate.toLong()
            sourceBitrate != null && sourceBitrate > 0 -> sourceBitrate.toLong()
            else -> 8_000_000L
        }.coerceAtLeast(2_000_000L)
        val prefetchWindowSeconds = minOf(playerPreferences.getPlayerCacheTimeSeconds(), 45)
        val desiredBytes = bitrateBitsPerSecond
            .times(prefetchWindowSeconds.toLong())
            .div(8L)
        val cacheBudgetBytes = playerPreferences.getPlayerCacheSizeMb()
            .toLong()
            .times(1024L * 1024L)
            .div(3L)

        return minOf(desiredBytes, cacheBudgetBytes).coerceAtLeast(8L * 1024L * 1024L)
    }

    private fun cancelNextEpisodePrefetch() {
        nextEpisodePrefetchJob?.cancel()
        nextEpisodePrefetchJob = null
        nextEpisodePrefetchSignature = null
    }

    private fun getPlayMethod(
        streamingUrl: String,
        fallback: PlayMethod
    ): PlayMethod {
        val streamUri = Uri.parse(streamingUrl)
        val path = streamUri.encodedPath.orEmpty().lowercase()
        val isTranscodingUrl =
            path.contains("master.m3u8") ||
                path.contains("transcode") ||
                path.contains("transcoding")

        if (isTranscodingUrl) {
            return PlayMethod.TRANSCODE
        }

        return when (streamUri.getQueryParameter("static")?.lowercase()) {
            "true" -> PlayMethod.DIRECT_PLAY
            "false" -> PlayMethod.DIRECT_STREAM
            else -> fallback
        }
    }

    private suspend fun isVideoTranscodingAllowedForUser(): Boolean {
        videoTranscodingAllowed?.let { return it }
        mediaRepository.loadPersistedHomeSnapshot()?.isVideoTranscodingAllowed?.let {
            videoTranscodingAllowed = it
            return it
        }

        val user = mediaRepository.getCurrentUser().getOrNull()
        val allowed = user?.policy?.enableVideoPlaybackTranscoding
            ?: user?.let { true }
            ?: false

        videoTranscodingAllowed = allowed
        mediaRepository.persistHomeSnapshot(isVideoTranscodingAllowed = allowed)
        return allowed
    }

    private suspend fun isAudioTranscodingAllowedForUser(): Boolean {
        audioTranscodingAllowed?.let { return it }
        mediaRepository.loadPersistedHomeSnapshot()?.isAudioTranscodingAllowed?.let {
            audioTranscodingAllowed = it
            return it
        }

        val user = mediaRepository.getCurrentUser().getOrNull()
        val allowed = user?.policy?.enableAudioPlaybackTranscoding
            ?: user?.let { true }
            ?: false

        audioTranscodingAllowed = allowed
        mediaRepository.persistHomeSnapshot(isAudioTranscodingAllowed = allowed)
        return allowed
    }

    fun togglePlayPause() {
        if (exoPlayer != null || mpvPlayer != null) {
            if (isPlayingNow()) pause() else play()
            playbackReporter.onPlaybackPauseStateChanged()
        }
    }

    fun setVolume(volume: Float) {
        _playerState.value = _playerState.value.copy(volume = volume)
        applyPlayerAudioGain(volume * currentAudioGainFactor)
    }

    fun setBrightness(brightness: Float) {
        _playerState.value = _playerState.value.copy(brightness = brightness)
    }

    fun toggleControls() {
        _playerState.value = _playerState.value.copy(showControls = !_playerState.value.showControls)
    }

    /**
     * 登记进度预览的片源，并在后台预热抽帧器。
     *
     * 换片时丢掉上一份抽帧器和关键帧缓存。拖动期间不 seek 主播放器。
     *
     * @param context 用于打开本地地址和播放器缓存
     * @param uri 当前播放地址；没有可独立打开的地址时为空
     * @param requestHeaders 打开直链时附带的请求头
     * @param warmPositionMs 预热时抽取的位置，单位毫秒，一般是起播点
     * @param cacheKey 主播放器对这条直链使用的缓存键，抽帧读取沿用它命中同一份缓存
     */
    private fun configureScrubPreviewSource(
        context: Context,
        uri: Uri?,
        requestHeaders: Map<String, String>,
        warmPositionMs: Long,
        cacheKey: String? = null,
        container: String? = null,
        mimeType: String? = null
    ) {
        scrubWarmJob?.cancel()
        scrubSweepJob?.cancel()
        clearScrubPreview()
        val lowRam = context.getSystemService(ActivityManager::class.java)?.isLowRamDevice == true
        val lowTierDevice = MpvDeviceTier.detect(context) == MpvDeviceTier.LOW
        synchronized(scrubFrameLock) {
            scrubFrames.capacity = if (lowRam || lowTierDevice) SCRUB_FRAME_CACHE_CAPACITY_LOW_RAM else SCRUB_FRAME_CACHE_CAPACITY
        }
        val source = uri?.let {
            val remote = it.scheme?.lowercase(Locale.ROOT) in setOf("http", "https")
            ScrubPreviewSource(
                context = context.applicationContext,
                uri = it,
                requestHeaders = requestHeaders,
                cacheKey = cacheKey,
                dataSourceFactory = if (remote) {
                    PlayerUtils.createCachedDataSourceFactory(context.applicationContext, requestHeaders)
                } else {
                    null
                },
                container = container,
                mimeType = mimeType
            )
        }
        synchronized(scrubGrabberLock) {
            // 旧片源可能仍在等待网络 Range，释放工作交给其抽帧线程，切集不等待。
            scrubGrabber?.release()
            scrubGrabber = null
            scrubPreviewSource = source
            clearScrubFrames()
        }
        val keyframeSupported = source != null && supportsSystemScrubExtractor(source)
        scrubPreviewSupported = keyframeSupported
        if (source != null && !lowTierDevice && keyframeSupported && allowsSpeculativeScrub()) {
            warmScrubFrames(source, warmPositionMs)
            if (!lowRam) sweepScrubFrames(source)
        }
    }

    /**
     * 请求进度条拖动预览帧。
     *
     * 同一秒内的关键帧直接复用。没有精确缓存时先显示邻近帧（含后台预生成的网格帧），再在后台抽新的关键帧。
     * 不移动主播放器。
     *
     * @param positionMs 预览位置，单位毫秒
     */
    fun requestScrubPreview(positionMs: Long) {
        val source = scrubPreviewSource
        if (source == null || !supportsSystemScrubExtractor(source)) {
            scrubPreviewVersion++
            scrubPreviewFrame = null
            scrubPreviewLoading = false
            return
        }
        scrubInteractionActive = true
        val version = ++scrubPreviewVersion
        cachedScrubFrame(positionMs, exact = false)?.let { scrubPreviewFrame = it }
        if (cachedScrubFrame(positionMs, exact = true) != null) {
            scrubPreviewLoading = false
            return
        }
        scrubPreviewLoading = true
        scrubPreviewQueued = true
        // 打断正在读取的旧位置网络抽帧，优先响应当前手指位置。
        scrubGrabber?.preempt()
        scrubPreviewRequests.trySend(
            ScrubPreviewRequest(
                source = source,
                positionMs = positionMs,
                version = version
            )
        )
    }

    /**
     * 开播后延迟打开抽帧器，并先抽出起播位置的一帧。
     *
     * 拖动已经开始时不再预热，避免和用户请求抢同一路解码器。
     *
     * @param source 当前片源
     * @param positionMs 预热位置，单位毫秒
     */
    private fun warmScrubFrames(source: ScrubPreviewSource, positionMs: Long) {
        scrubWarmJob = viewModelScope.launch(Dispatchers.IO) {
            // 150ms 不是起播已稳定的保证：等待主播放和 VR 识别完成，再决定是否打开第二路解码。
            while (!_playerState.value.hasStartedPlayback || _playerState.value.isLoading) {
                delay(SCRUB_SWEEP_POLL_MS)
            }
            delay(SCRUB_FRAME_WARM_DELAY_MS)
            if (scrubPreviewSource !== source || scrubPreviewQueued || scrubInteractionActive ||
                isHostInBackground || seekTransitionYieldingSweep || _playerState.value.isLoading ||
                isMainBufferLowForSweep(source.dataSourceFactory != null) ||
                isThermallyThrottled || mpvPlayer?.isRenderDegraded == true ||
                !allowsSpeculativeScrub()
            ) return@launch
            if (cachedScrubFrame(positionMs, exact = true) != null) return@launch
            val cachedOnDisk = loadDiskCachedScrubFrame(source, positionMs)
            if (cachedOnDisk != null) {
                rememberScrubFrame(source, positionMs, cachedOnDisk, grid = false)
                return@launch
            }
            val frame = loadKeyframeFrame(source, positionMs) ?: run {
                syncScrubUnsupportedIfNeeded(source)
                return@launch
            }
            if (frame.bitmap != null) {
                saveDiskCachedScrubFrame(source, frame.keyframeMs, frame.bitmap)
            }
            try {
                ensureActive()
            } catch (cancelled: CancellationException) {
                frame.bitmap?.takeIf { !it.isRecycled }?.recycle()
                throw cancelled
            }
            if (scrubPreviewSource !== source) {
                frame.bitmap?.takeIf { !it.isRecycled }?.recycle()
                return@launch
            }
            rememberScrubFrame(source, positionMs, frame, grid = false)
        }
    }

    /**
     * 起播稳定后在后台由粗到细预生成整片缩略图网格（见 [scrubSweepPositions]），
     * 让拖到任意位置都能立即显示一张邻近帧，而不必等现场解码。
     *
     * 让位规则：用户拖动请求排队时、主播放器缓冲时、倍速播放时都暂停（倍速下主播放的解码和下载
     * 都已成倍增加，4K 高帧率片源的硬解更是没有余量）；直链在主播放前向缓冲不足时也暂停
     * （见 [isMainBufferLowForSweep]）。直链只在非计费网络下进行，
     * 避免在流量网络上为预览额外下载关键帧。连续失败多次（片源不支持解复用或解码）即停止。
     *
     * 预生成要额外开一路硬解并下载关键帧，会和主播放抢解码器与带宽：
     * 4K 级及以上与 VR 片源不预热、不预生成，拖动时仍可现场抽帧。
     *
     * @param source 当前片源
     */
    private fun sweepScrubFrames(source: ScrubPreviewSource) {
        scrubSweepJob = viewModelScope.launch(Dispatchers.IO) {
            while (true) {
                val state = _playerState.value
                if (state.hasStartedPlayback && !state.isLoading && state.duration > 0L) break
                delay(SCRUB_SWEEP_POLL_MS)
            }
            delay(SCRUB_SWEEP_START_DELAY_MS)
            val remote = source.uri.scheme?.lowercase(Locale.ROOT) in setOf("http", "https")
            val connectivity = source.context.getSystemService(ConnectivityManager::class.java)
            if (remote && connectivity?.isActiveNetworkMetered != false) return@launch
            if (!allowsSpeculativeScrub()) return@launch
            var consecutiveFailures = 0
            val priorityPositions = scrubPrioritySweepPositions(
                durationMs = _playerState.value.duration,
                currentPositionMs = mpvPlayer?.currentPosition ?: latestPlaybackPositionMs,
                bufferedRanges = cachedDiskBufferedRanges,
                chapterPositionsMs = _playerState.value.chapterMarkers.map { it.positionMs }
            )
            for (positionMs in priorityPositions) {
                while (
                    isHostInBackground || !_playerState.value.playWhenReady ||
                    scrubPreviewQueued || scrubInteractionActive || seekTransitionYieldingSweep ||
                    _playerState.value.isLoading || playbackSpeed > 1f ||
                    isThermallyThrottled || mpvPlayer?.isRenderDegraded == true ||
                    isMainBufferLowForSweep(remote)
                ) {
                    delay(SCRUB_SWEEP_POLL_MS)
                }
                if (scrubPreviewSource !== source) return@launch
                if (cachedScrubFrame(positionMs, exact = true) != null) continue
                val cachedOnDisk = loadDiskCachedScrubFrame(source, positionMs)
                if (cachedOnDisk != null) {
                    rememberScrubFrame(source, positionMs, cachedOnDisk, grid = true)
                    continue
                }
                val frame = loadKeyframeFrame(source, positionMs)
                if (frame == null) {
                    syncScrubUnsupportedIfNeeded(source)
                    if (++consecutiveFailures >= SCRUB_SWEEP_MAX_FAILURES) return@launch
                    continue
                }
                consecutiveFailures = 0
                if (frame.bitmap != null) {
                    saveDiskCachedScrubFrame(source, frame.keyframeMs, frame.bitmap)
                }
                try {
                    ensureActive()
                } catch (cancelled: CancellationException) {
                    frame.bitmap?.takeIf { !it.isRecycled }?.recycle()
                    throw cancelled
                }
                rememberScrubFrame(source, positionMs, frame, grid = true)
                // 关键帧已缓存、没有解码时不占解码器和网络，不必等待。
                if (frame.bitmap != null) delay(SCRUB_SWEEP_GAP_MS)
            }
        }
    }

    /**
     * 直链播放时主播放器的前向缓冲是否还不够，预生成需要先让出带宽。
     *
     * 预生成每张图都要另发几次 Range 请求，带宽紧张时会和主播放抢：实测 15Mbps 的 4K 片源
     * 在 1x 下缓冲被它从 9s 拖到 4s。接近片尾时剩余时长本身不足阈值，按剩余时长判断。
     * ExoPlayer 复用主线程最近采样的缓冲，不从后台线程直接读取播放器。
     *
     * @param remote 片源是否为 http(s) 直链；本地文件不占带宽，恒为 false
     */
    private fun isMainBufferLowForSweep(remote: Boolean): Boolean {
        if (!remote) return false
        val mpv = mpvPlayer
        val duration = mpv?.duration ?: latestPlaybackDurationMs
        if (duration <= 0L) return true
        return scrubSweepShouldYieldToBuffer(
            bufferAheadMs = mpv?.bufferAheadMs ?: latestExoBufferAheadMs,
            remainingMs = duration - (mpv?.currentPosition ?: latestPlaybackPositionMs)
        )
    }

    /**
     * 读取缓存帧。
     *
     * @param positionMs 目标位置，单位毫秒
     * @param exact 为 true 时只返回已确定对应这一秒的帧；为 false 时允许 [scrubNearDistanceMs] 内最近的关键帧
     * @return 可显示的位图；没有缓存时为 null
     */
    private fun cachedScrubFrame(positionMs: Long, exact: Boolean): Bitmap? {
        synchronized(scrubFrameLock) {
            val frame = if (exact) {
                scrubFrames.exact(positionMs)
            } else {
                scrubFrames.nearest(positionMs, scrubNearDistanceMs(_playerState.value.duration))
            }
            return frame?.takeIf { !it.isRecycled }
        }
    }

    /**
     * 把抽帧结果放进缓存：同一张关键帧只存一份，请求位置所在秒格记为它的别名。
     *
     * @param source 发起抽帧的片源，换片后丢弃迟到的结果
     * @param positionMs 该帧对应的请求位置，单位毫秒
     * @param frame 抽帧结果。其中的位图调用后由缓存负责回收
     * @param grid 是否为后台预生成的网格帧；网格帧不会被现场抽帧挤出缓存
     * @return 该关键帧当前缓存的位图；没有可用位图时为 null
     */
    private fun rememberScrubFrame(source: ScrubPreviewSource, positionMs: Long, frame: ScrubFrame, grid: Boolean): Bitmap? {
        synchronized(scrubFrameLock) {
            if (source !== scrubPreviewSource) {
                frame.bitmap?.takeIf { !it.isRecycled }?.recycle()
                return null
            }
            return scrubFrames.put(positionMs, frame.keyframeMs, frame.bitmap, grid)?.takeIf { !it.isRecycled }
        }
    }

    /** 这张关键帧是否已缓存；抽帧线程据此跳过重复解码。 */
    private fun isScrubKeyframeCached(keyframeMs: Long): Boolean {
        synchronized(scrubFrameLock) {
            return scrubFrames.containsKeyframe(keyframeMs)
        }
    }

    /** 清空关键帧缓存并回收位图。 */
    private fun clearScrubFrames() {
        synchronized(scrubFrameLock) {
            scrubFrames.clear()
        }
    }

    /**
     * 只有仍是最新拖动请求时才替换预览图。失败时保留已经显示的邻近帧。
     *
     * @param version 发起请求时的版本
     * @param frame 要显示的位图
     */
    private suspend fun publishScrubFrame(version: Long, frame: Bitmap) {
        withContext(Dispatchers.Main.immediate) {
            if (version == scrubPreviewVersion && !frame.isRecycled) {
                scrubPreviewFrame = frame
                scrubPreviewLoading = false
            }
        }
    }

    private suspend fun clearScrubLoadingIfCurrent(version: Long) {
        withContext(Dispatchers.Main.immediate) {
            if (version == scrubPreviewVersion) {
                scrubPreviewLoading = false
            }
        }
    }

    /**
     * 判断地址能否用系统抽帧器做关键帧预览。
     *
     * HLS 播放列表没有稳定的随机关键帧，打开它还会卡住抽帧器，因此跳过。
     *
     * @param uri 播放地址
     * @return 本地文件或渐进式 HTTP(S) 时为 true
     */
    private fun supportsKeyframeScrub(uri: Uri): Boolean {
        val name = uri.lastPathSegment?.lowercase(Locale.ROOT).orEmpty()
        if (name.endsWith(".m3u8")) return false
        return when (uri.scheme?.lowercase(Locale.ROOT)) {
            "file", "content", "http", "https" -> true
            else -> false
        }
    }

    /** 支持 MP4/MOV（系统 MediaExtractor）与 MKV/WebM（纯 JVM Media3 MatroskaExtractor）关键帧抽帧。 */
    private fun supportsSystemScrubExtractor(source: ScrubPreviewSource): Boolean =
        supportsKeyframeScrub(source.uri)

    private fun ensureScrubDiskCache(context: Context): ScrubThumbnailDiskCache {
        return scrubDiskCache ?: synchronized(scrubGrabberLock) {
            scrubDiskCache ?: ScrubThumbnailDiskCache(context.applicationContext).also { scrubDiskCache = it }
        }
    }

    private fun scrubDiskCacheKey(source: ScrubPreviewSource): String =
        source.cacheKey?.takeIf { it.isNotBlank() } ?: source.uri.toString()

    private fun loadDiskCachedScrubFrame(source: ScrubPreviewSource, positionMs: Long): ScrubFrame? {
        return ensureScrubDiskCache(source.context).get(scrubDiskCacheKey(source), positionMs)
    }

    private fun saveDiskCachedScrubFrame(source: ScrubPreviewSource, keyframeMs: Long, bitmap: Bitmap) {
        ensureScrubDiskCache(source.context).put(scrubDiskCacheKey(source), keyframeMs, bitmap)
    }

    private suspend fun syncScrubUnsupportedIfNeeded(source: ScrubPreviewSource) {
        val unsupported = synchronized(scrubGrabberLock) {
            source === scrubPreviewSource && scrubGrabber?.isSourceUnsupported == true
        }
        if (unsupported) {
            withContext(Dispatchers.Main.immediate) {
                if (source === scrubPreviewSource) {
                    scrubPreviewSupported = false
                }
            }
        }
    }

    /**
     * 从片源抽取离目标最近的关键帧。
     *
     * 抽帧器保持打开。已缓存的关键帧不会再次硬解，结果只带关键帧时间。
     *
     * @param source 播放地址和请求头
     * @param positionMs 目标位置，单位毫秒
     * @return 抽帧结果；地址已更换或这一帧解不出来时为 null
     */
    private fun loadKeyframeFrame(source: ScrubPreviewSource, positionMs: Long): ScrubFrame? {
        val grabber = synchronized(scrubGrabberLock) {
            if (source !== scrubPreviewSource) return null
            scrubGrabber ?: ScrubFrameGrabber().also { scrubGrabber = it }
        }
        return grabber.frameAt(source, positionMs, SCRUB_PREVIEW_WIDTH_PX, ::isScrubKeyframeCached)
    }

    fun clearScrubPreview() {
        scrubInteractionActive = false
        scrubPreviewVersion++
        scrubPreviewFrame = null
        scrubPreviewLoading = false
    }

    private fun releaseScrubPreview() {
        scrubWarmJob?.cancel()
        scrubWarmJob = null
        scrubSweepJob?.cancel()
        scrubSweepJob = null
        scrubPreviewQueued = false
        scrubPreviewSupported = false
        clearScrubPreview()
        synchronized(scrubGrabberLock) {
            scrubPreviewSource = null
            clearScrubFrames()
            scrubGrabber?.release()
            scrubGrabber = null
        }
    }

    /**
     * 退出播放页的第一步：立即暂停、保存进度并上报停止，然后调用方即可 finish。
     *
     * 真正释放解码器（ExoPlayer.release 可能阻塞主线程数百毫秒）留给 [onCleared]，
     * 它在播放页销毁时执行，此时返回转场已经结束，不会卡住下层页面的首帧。
     */
    fun prepareExit() {
        isHostInBackground = true
        initializationJob?.cancel()
        stopSegmentPrefetcher()
        thermalMonitor?.stop()
        thermalMonitor = null
        isThermallyThrottled = false
        cancelNextEpisodePrefetch()
        scrubWarmJob?.cancel()
        scrubWarmJob = null
        scrubSweepJob?.cancel()
        scrubSweepJob = null
        scrubGrabber?.preempt()
        exoPlayer?.pause()
        mpvPlayer?.pause()
        persistPosition()
        playbackReporter.reportPlaybackStopped(refreshDelayMs = EXIT_TRANSITION_SETTLE_MS)
    }

    fun releasePlayer() {
        cancelPendingSeek()
        initializationJob?.cancel()
        initializationJob = null
        ActivePlayback.setActive(false)
        stopSegmentPrefetcher()
        closeIsoProxy()
        thermalMonitor?.stop()
        thermalMonitor = null
        isThermallyThrottled = false
        mpvReadFrontierBytes = 0L
        latestExoBufferAheadMs = 0L
        weakNetworkStallLevel = 0
        releaseScrubPreview()
        persistPosition()
        playbackReporter.reportPlaybackStopped()
        cancelNextEpisodePrefetch()
        communityPlaybackSegmentsJob?.cancel()
        communityPlaybackSegmentsJob = null
        spatialAudioAnalysisJob?.cancel()
        spatialAudioAnalysisJob = null
        cachePolicyJob?.cancel()
        cachePolicyJob = null
        cancelMpvWatchdog()
        exoPlayer?.apply {
            removeListener(playerListener)
            removeAnalyticsListener(videoDropListener)
            release()
        }
        exoPlayer = null
        mpvPlayer?.release()
        mpvPlayer = null
        spatializerHelper?.cleanup()
        spatializerHelper = null
        playbackSession = PlaybackSessionContext()
        playbackReporter.reset()
        trackSelectionCoordinator.clear()
        apiMediaStreams = null
        decodePolicyStreams = null
        defaultAudioStreamIndex = null
        defaultSubtitleStreamIndex = null
        mpvExternalSubtitleUrls = emptyMap()
        playerContext = null
        downloadRepository = null
        hasHandledPlaybackCompletion = false
        hasRenderedFirstFrame = false
        audioDiagnosticsSignature = null
        remotePlaybackRequestKey = null
        _preferredStreamIndexes.value = PreferredStreamIndexes()
        _playerState.value = PlayerState()
    }

    private fun handlePlaybackCompleted() {
        if (hasHandledPlaybackCompletion) return
        hasHandledPlaybackCompletion = true
        persistPosition(markCompleted = true)
        playbackReporter.reportPlaybackStopped()
        playbackSession.mediaId?.let { completedMediaId ->
            _playbackCompletedEvents.tryEmit(completedMediaId)
        }
    }

    private fun persistPosition(markCompleted: Boolean = false) {
        val session = playbackSession
        if (!session.isOfflinePlayback) return
        val mediaId = session.mediaId ?: return
        downloadRepository?.updatePlaybackPosition(
            itemId = mediaId,
            positionMs = getCurrentPosition(),
            markCompleted = markCompleted
        )
    }

    fun clearError() {
        _playerState.value = _playerState.value.copy(error = null)
    }

    /**
     * Toggle lock state - when locked, disable all gestures and hide controls
     */
    fun toggleLock() {
        val currentState = _playerState.value
        _playerState.value = currentState.copy(
            isLocked = !currentState.isLocked,
            showControls = if (!currentState.isLocked) false else currentState.showControls
        )
    }

    /**
     * Update track information from ExoPlayer
     */
    private fun updateTrackInformation() {
        exoPlayer?.let { player ->
            try {
                val hdrFormat = resolveExoHdrFormatLabel()
                val isHdrPlayback = hdrFormat.isNotBlank()
                val selectedAudioSignature = buildSelectedAudioSignature(player)
                if (selectedAudioSignature != null && selectedAudioSignature != audioDiagnosticsSignature) {
                    PlayerUtils.logAudioPlaybackDiagnostics(player, reason = "track_changed")
                    audioDiagnosticsSignature = selectedAudioSignature
                }
                val resolvedTracks = PlayerTrack.currentTrackState(
                    exoPlayer = player,
                    mediaStreams = apiMediaStreams,
                    isTranscoding = playbackSession.playMethod == PlayMethod.TRANSCODE,
                    selectedAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex,
                    selectedSubtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex,
                    defaultAudioStreamIndex = defaultAudioStreamIndex,
                    defaultSubtitleStreamIndex = defaultSubtitleStreamIndex
                )
                val syncedPreferredIndexes = trackSelectionCoordinator.syncPreferredIndexesFromCurrentTracks(
                    context = playerContext,
                    mediaId = playbackSession.mediaId,
                    currentAudioTrack = resolvedTracks.currentAudioTrack
                        ?.takeUnless { it.requiresPlaybackRestart },
                    currentSubtitleTrack = resolvedTracks.currentSubtitleTrack
                        ?.takeUnless { it.requiresPlaybackRestart },
                    currentPublished = _preferredStreamIndexes.value
                )
                if (syncedPreferredIndexes != _preferredStreamIndexes.value) {
                    _preferredStreamIndexes.value = syncedPreferredIndexes
                }

                _playerState.value = _playerState.value.copy(
                    availableAudioTracks = resolvedTracks.availableAudioTracks,
                    currentAudioTrack = resolvedTracks.currentAudioTrack,
                    availableSubtitleTracks = resolvedTracks.availableSubtitleTracks,
                    currentSubtitleTrack = resolvedTracks.currentSubtitleTrack,
                    availableVideoTracks = resolvedTracks.availableVideoTracks,
                    isHdrEnabled = isHdrPlayback,
                    hdrFormat = hdrFormat
                )
            } catch (e: Exception) {
                Log.e("PlayerViewModel", "Failed to update track information", e)
            }
        }
    }

    @UnstableApi
    private fun buildSelectedAudioSignature(player: ExoPlayer): String? {
        player.currentTracks.groups.forEachIndexed { groupIndex, group ->
            if (group.type != C.TRACK_TYPE_AUDIO) return@forEachIndexed
            val trackIndex = (0 until group.mediaTrackGroup.length)
                .firstOrNull(group::isTrackSelected)
                ?: return@forEachIndexed
            val format = group.mediaTrackGroup.getFormat(trackIndex)
            return "$groupIndex:$trackIndex|${format.channelCount}|${format.bitrate}|${format.sampleRate}|${format.codecs ?: format.sampleMimeType.orEmpty()}"
        }
        return null
    }

    private fun applyPendingTrackSelectionsIfNeeded() {
        val player = exoPlayer ?: return
        val appliedAnySelection = trackSelectionCoordinator.applyInitialSelections(
            player = player,
            mediaStreams = apiMediaStreams,
            isTranscoding = playbackSession.playMethod == PlayMethod.TRANSCODE
        )
        if (appliedAnySelection) {
            viewModelScope.launch {
                delay(250)
                updateTrackInformation()
            }
        }
    }

    private fun updateApiTrackInformation() {
        val trackState = MPVPlayer.trackState(
            mediaStreams = apiMediaStreams,
            selectedAudioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex,
            selectedSubtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex,
            defaultAudioStreamIndex = defaultAudioStreamIndex,
            defaultSubtitleStreamIndex = defaultSubtitleStreamIndex
        )
        val hdrFormat = resolveMpvHdrFormatLabel()

        _playerState.value = _playerState.value.copy(
            availableAudioTracks = trackState.availableAudioTracks,
            currentAudioTrack = trackState.currentAudioTrack,
            availableSubtitleTracks = trackState.availableSubtitleTracks,
            currentSubtitleTrack = trackState.currentSubtitleTrack,
            availableVideoTracks = trackState.availableVideoTracks,
            isHdrEnabled = hdrFormat.isNotBlank(),
            hdrFormat = hdrFormat
        )
    }

    private suspend fun createMpvPlayer(context: Context): MpvPlayerController {
        return MpvWarmPool.obtain(
            context = context,
            listener = createMpvListener()
        )
    }

    private fun createMpvListener(): MpvPlayerController.Listener {
        return object : MpvPlayerController.Listener {
            override fun onBuffering() {
                _playerState.value = _playerState.value.copy(isLoading = true)
            }

            override fun onReady() {
                notifySeekFrameReady()
                val wasPlaying = _playerState.value.isPlaying
                hasHandledPlaybackCompletion = false
                if (prematureEofRetries > 0 && getCurrentPosition() - lastPrematureEofPositionMs >= 60_000L) {
                    prematureEofRetries = 0
                    lastPrematureEofPositionMs = -1L
                }
                _playerState.value = _playerState.value.copy(
                    isLoading = false,
                    isPlaying = isPlayingNow(),
                    playWhenReady = isPlayingNow(),
                    hasStartedPlayback = true,
                    duration = getDuration()
                )
                if (!playbackReporter.hasReportedStart() && isPlayingNow()) {
                    playbackReporter.reportPlaybackStatus()
                }
                if (wasPlaying != isPlayingNow()) {
                    playbackReporter.onPlaybackPauseStateChanged()
                }
            }

            override fun onEnded() {
                _playerState.value = _playerState.value.copy(
                    isPlaying = false,
                    playWhenReady = false,
                    isLoading = false
                )
                handlePlaybackCompleted()
            }

            override fun onPrematureEof(positionMs: Long) {
                viewModelScope.launch {
                    val stuckAtSameSpot = prematureEofRetries > 0 &&
                        kotlin.math.abs(positionMs - lastPrematureEofPositionMs) < 3_000L
                    if (prematureEofRetries >= 3 || stuckAtSameSpot || !canSwitchPlayerEngine()) {
                        _playerState.value = _playerState.value.copy(
                            isPlaying = false,
                            playWhenReady = false,
                            isLoading = false,
                            error = "媒体流提前中断，请点击重试或检查服务器与网络"
                        )
                        return@launch
                    }
                    prematureEofRetries += 1
                    lastPrematureEofPositionMs = positionMs
                    _playerState.value = _playerState.value.copy(isLoading = true)
                    restartCurrentPlayback(forcedPlayerEngine = currentPlayerEngine())
                }
            }

            override fun onWeakNetworkStall(stallLevel: Int) {
                viewModelScope.launch {
                    weakNetworkStallLevel = stallLevel
                }
            }
        }
    }

    /** MPV 弱网蓄水重缓冲进度（0..1）；常规加载或 ExoPlayer 下返回 null。 */
    fun getBufferingCushionProgress(): Float? = mpvPlayer?.bufferingCushionProgress()

    /** 播放器当前码流读取速率（字节/秒）；不可用时返回 null。 */
    fun getPlayerNetworkSpeedBytesPerSec(): Double? = mpvPlayer?.currentCacheSpeedBytesPerSec()

    /** 当前片源是否属于高码率或超高像素流（蓝光 / VR 等），用于决定是否提示降画质。 */
    fun isHighBitrateSource(): Boolean =
        (playbackSession.mediaSourceBitrateKbps ?: 0) >= 25_000 || isHeavySource()

    /**
     * Select audio track by ID
     */
    /**
     * 按音轨 id 切换音频；id 为静音项时关闭音频输出并记住选择。
     *
     * @param trackId 音轨 id，静音项为 [TrackDetails.AUDIO_OFF_ID]
     */
    fun selectAudioTrack(trackId: String) {
        if (trackId == _playerState.value.currentAudioTrack?.id) return
        val selectedTrack = _playerState.value.availableAudioTracks.firstOrNull { it.id == trackId } ?: return
        if (TrackDetails.isMutedAudio(selectedTrack)) {
            applyMutedAudio(selectedTrack)
            return
        }
        if (isMpvPlayback()) {
            val streamIndex = MPVPlayer.selectAudioTrack(mpvPlayer, selectedTrack) ?: return
            persistAudioPreference(streamIndex)
            _playerState.value = _playerState.value.copy(currentAudioTrack = selectedTrack)
            return
        }
        if (selectedTrack.requiresPlaybackRestart) {
            playbackTrackSelection(
                audioStreamIndex = selectedTrack.streamIndex,
                subtitleStreamIndex = _preferredStreamIndexes.value.subtitleStreamIndex
            )
            return
        }
        exoPlayer?.let { player ->
            val playerTrackId = selectedTrack.playerTrackId ?: return
            trackSelectionCoordinator.markManualTrackSelection()
            PlayerUtils.selectAudioTrack(player, playerTrackId)
            persistAudioPreference(selectedTrack.streamIndex)
            viewModelScope.launch {
                delay(500)
                updateTrackInformation()
            }
        }
    }

    /**
     * 关闭当前音频输出并记住静音选择。
     *
     * @param selectedTrack 静音音轨项，用于刷新当前选中状态
     */
    private fun applyMutedAudio(selectedTrack: AudioTrackInfo) {
        if (isMpvPlayback()) {
            mpvPlayer?.selectAudioTrack("no")
            persistAudioPreference(-1)
            _playerState.value = _playerState.value.copy(currentAudioTrack = selectedTrack)
            return
        }
        exoPlayer?.let { player ->
            trackSelectionCoordinator.markManualTrackSelection()
            PlayerUtils.selectAudioTrack(player, TrackDetails.AUDIO_OFF_ID)
            persistAudioPreference(-1)
            _playerState.value = _playerState.value.copy(currentAudioTrack = selectedTrack)
        }
    }

    /**
     * Select subtitle track by ID
     */
    fun selectSubtitleTrack(trackId: String) {
        Log.d(TAG, "Selecting subtitle track: $trackId")
        if (trackId == _playerState.value.currentSubtitleTrack?.id) {
            Log.d(TAG, "Subtitle track $trackId already selected")
            return
        }
        val selectedTrack = _playerState.value.availableSubtitleTracks.firstOrNull { it.id == trackId } ?: run {
            Log.w(TAG, "Could not find subtitle track with id $trackId in available tracks")
            return
        }
        
        Log.d(TAG, "Selected track info: label=${selectedTrack.label} streamIndex=${selectedTrack.streamIndex} requiresRestart=${selectedTrack.requiresPlaybackRestart}")

        if (isMpvPlayback()) {
            val streamIndex = MPVPlayer.selectSubtitleTrack(
                controller = mpvPlayer,
                track = selectedTrack,
                externalSubtitleUrls = mpvExternalSubtitleUrls
            ) ?: return
            persistSubtitlePreference(streamIndex.takeUnless { it < 0 } ?: -1)
            _playerState.value = _playerState.value.copy(currentSubtitleTrack = selectedTrack)
            return
        }
        if (selectedTrack.requiresPlaybackRestart) {
            Log.d(TAG, "Subtitle selection requires playback restart for stream index: ${selectedTrack.streamIndex}")
            playbackTrackSelection(
                audioStreamIndex = _preferredStreamIndexes.value.audioStreamIndex,
                subtitleStreamIndex = selectedTrack.streamIndex
            )
            return
        }
        exoPlayer?.let { player ->
            val playerTrackId = selectedTrack.playerTrackId ?: return
            Log.d(TAG, "Applying subtitle selection to ExoPlayer: $playerTrackId")
            trackSelectionCoordinator.markManualTrackSelection()
            PlayerUtils.selectSubtitleTrack(player, playerTrackId)
            persistSubtitlePreference(selectedTrack.streamIndex ?: -1)
            viewModelScope.launch {
                delay(500)
                updateTrackInformation()
            }
        }
    }

    private fun persistAudioPreference(streamIndex: Int?) {
        val (preferences, mediaId) = currentMediaPreferences() ?: return
        // 「记住音轨」关闭时只更新本次播放的选择，不写入记忆。
        if (rememberTrackSelection(audio = true)) {
            preferences.persistAudioSelection(
                itemId = mediaId,
                seriesId = seriesPreferenceId(),
                streams = apiMediaStreams.orEmpty(),
                streamIndex = streamIndex
            )
        }
        _preferredStreamIndexes.value = _preferredStreamIndexes.value.copy(audioStreamIndex = streamIndex)
    }

    private fun persistSubtitlePreference(streamIndex: Int?) {
        rememberPeachSubtitle(streamIndex)
        val (preferences, mediaId) = currentMediaPreferences() ?: return
        if (rememberTrackSelection(audio = false)) {
            preferences.persistSubtitleSelection(
                itemId = mediaId,
                seriesId = seriesPreferenceId(),
                streams = apiMediaStreams.orEmpty(),
                streamIndex = streamIndex
            )
        }
        _preferredStreamIndexes.value = _preferredStreamIndexes.value.copy(subtitleStreamIndex = streamIndex)
    }

    // region Peach 播放记忆：倍速与字幕选择与 Peach 网页共享

    private var peachRateJob: Job? = null

    private fun peachAssetId(): Long? = PeachIds.assetId(playbackSession.mediaId)

    private fun restorePeachPlaybackRate(mediaId: String) {
        val assetId = PeachIds.assetId(mediaId) ?: return
        viewModelScope.launch {
            val api = mediaRepository.peachApi() ?: return@launch
            val rate = api.playerRate(assetId)?.toFloat() ?: return@launch
            if (playbackSession.mediaId == mediaId && kotlin.math.abs(rate - playbackSpeed) > 0.01f) {
                setPlaybackSpeed(rate, remember = false)
            }
        }
    }

    private fun rememberPeachPlaybackRate(rate: Float) {
        val assetId = peachAssetId() ?: return
        peachRateJob?.cancel()
        peachRateJob = viewModelScope.launch {
            delay(1_000)
            val api = mediaRepository.peachApi() ?: return@launch
            runCatching { api.savePlayerRate(assetId, rate.toDouble()) }
        }
    }

    private fun rememberPeachSubtitle(streamIndex: Int?) {
        val assetId = peachAssetId() ?: return
        val key = if (streamIndex == null || streamIndex < 0) {
            null
        } else {
            apiMediaStreams?.firstOrNull { it.type.equals("Subtitle", ignoreCase = true) && it.index == streamIndex }
                ?.comment
                ?: return
        }
        viewModelScope.launch {
            val api = mediaRepository.peachApi() ?: return@launch
            runCatching { api.saveSubtitleSelection(assetId, key) }
        }
    }

    // endregion

    private fun seriesPreferenceId(): String? {
        return TrackDetails.seriesPreferenceId(
            itemType = currentItemDetails?.type,
            seriesId = currentItemDetails?.seriesId
        )
    }

    /** 「记住音轨 / 字幕」开关；没有上下文时按默认开启处理。 */
    private fun rememberTrackSelection(audio: Boolean): Boolean {
        val preferences = PlayerBehaviorPreferences(playerContext ?: return true)
        return if (audio) preferences.rememberAudioTrack else preferences.rememberSubtitleTrack
    }

    private fun currentMediaPreferences(): Pair<PlayerPreferences, String>? {
        val context = playerContext ?: return null
        val mediaId = playbackSession.mediaId ?: return null
        return PlayerPreferences(context) to mediaId
    }

    private fun playbackTrackSelection(
        audioStreamIndex: Int?,
        subtitleStreamIndex: Int?
    ) {
        val context = playerContext ?: return
        val mediaId = playbackSession.mediaId ?: return
        val resumePositionMs = getCurrentPosition()
        val shouldResumePlaying = isPlayingNow()

        // 重新起播时选择经参数传入，记忆关闭时无需写入。
        PlayerPreferences(context).apply {
            if (rememberTrackSelection(audio = true)) {
                persistAudioSelection(
                    itemId = mediaId,
                    seriesId = seriesPreferenceId(),
                    streams = apiMediaStreams.orEmpty(),
                    streamIndex = audioStreamIndex
                )
            }
            if (rememberTrackSelection(audio = false)) {
                persistSubtitleSelection(
                    itemId = mediaId,
                    seriesId = seriesPreferenceId(),
                    streams = apiMediaStreams.orEmpty(),
                    streamIndex = subtitleStreamIndex
                )
            }
        }

        releasePlayer()
        initializePlayer(
            context = context,
            mediaId = mediaId,
            initialItemDetails = currentItemDetails,
            preferredAudioStreamIndex = audioStreamIndex,
            preferredSubtitleStreamIndex = subtitleStreamIndex,
            initialSeekPositionMs = resumePositionMs,
            startPlayback = shouldResumePlaying,
            mediaSourceId = requestedMediaSourceId
        )
    }

    /** 旋转角度所属的条目；与当前条目不同时初始化把角度复位为 0。 */
    private var videoRotationMediaId: String? = null

    /** 画面顺时针旋转 90°（0 → 90 → 180 → 270 → 0），同时复位双指缩放 / 平移，避免旋转后偏移方向错乱。 */
    fun rotateVideoClockwise() {
        videoRotationMediaId = playbackSession.mediaId
        _playerState.value = _playerState.value.copy(
            videoRotationDegrees = (_playerState.value.videoRotationDegrees + 90) % 360,
            videoScale = 1f,
            videoOffsetX = 0f,
            videoOffsetY = 0f
        )
    }

    private var currentAspectRatio by mutableIntStateOf(0)
    private val aspectRatioModes = listOf("Fit", "Zoom")

    private var currentResizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT

    fun setVideoWidthFraction(fraction: Float) {
        val widthFraction = fraction.coerceIn(MIN_VIDEO_WIDTH_FRACTION, MAX_VIDEO_WIDTH_FRACTION)
        _playerState.value = _playerState.value.copy(videoWidthFraction = widthFraction)
    }

    /**
     * Toggle between fit and zoom modes
     * Uses ExoPlayer's native AspectRatioFrameLayout resize modes for proper aspect ratio handling
     */
    fun cycleAspectRatio() {
        setAspectRatioMode((currentAspectRatio + 1) % aspectRatioModes.size)
    }
    
    /**
     * Get current resize mode for VideoSurface
     */
    fun getCurrentResizeMode(): Int = currentResizeMode
    
    /**
     * Handle pinch-to-zoom gesture to set appropriate resize mode
     */
    fun handlePinchZoom(isZooming: Boolean) {
        if (isZooming && currentAspectRatio == 0) {
            setAspectRatioMode(1)
        } else if (!isZooming && currentAspectRatio == 1) {
            setAspectRatioMode(0)
        }
    }

    /**
     * Apply start maximized setting based on user preference
     * Uses ExoPlayer's native resize modes for proper aspect ratio handling
     */
    private fun applyStartMaximizedSetting(context: Context) {
        val playerPreferences = PlayerPreferences(context)
        val startMaximized = playerPreferences.isStartMaximizedEnabled()
        
        setAspectRatioMode(if (startMaximized) 1 else 0)
    }

    private fun setAspectRatioMode(modeIndex: Int) {
        currentAspectRatio = modeIndex.coerceIn(0, aspectRatioModes.lastIndex)
        currentResizeMode = when (currentAspectRatio) {
            1 -> AspectRatioFrameLayout.RESIZE_MODE_ZOOM
            else -> AspectRatioFrameLayout.RESIZE_MODE_FIT
        }
        _playerState.value = _playerState.value.copy(
            aspectRatioMode = aspectRatioModes[currentAspectRatio],
            videoScale = 1f,
            videoOffsetX = 0f,
            videoOffsetY = 0f
        )
    }

    /**
     * Seek backward by the configured interval
     */
    fun seekBackward() {
        val seconds = PlayerPreferences(playerContext ?: return)
            .getSeekBackwardIntervalSeconds()
        seekBy(deltaMs = -(seconds * 1000L))
    }

    /**
     * Seek forward by the configured interval
     */
    fun seekForward() {
        val seconds = PlayerPreferences(playerContext ?: return)
            .getSeekForwardIntervalSeconds()
        seekBy(deltaMs = seconds * 1000L)
    }

    fun captureScreenshot() {
        val context = playerContext ?: return
        val controller = mpvPlayer ?: return
        val pictures = context.getExternalFilesDir(android.os.Environment.DIRECTORY_PICTURES) ?: return
        val dir = java.io.File(pictures, "Vela")
        if (!dir.exists() && !dir.mkdirs()) return
        val file = java.io.File(dir, "Vela_${System.currentTimeMillis()}.jpg")
        controller.screenshotToFile(file.absolutePath)
        android.widget.Toast.makeText(
            context,
            context.getString(com.vela.shared.R.string.player_screenshot_saved),
            android.widget.Toast.LENGTH_SHORT
        ).show()
    }

    fun refreshSubtitleAppearance() {
        mpvPlayer?.applySubtitlePreferences()
        subtitleAppearanceEpoch += 1
    }

    fun addLocalSubtitle(uri: android.net.Uri) {
        val context = playerContext ?: return
        val controller = mpvPlayer
        if (controller == null) {
            android.widget.Toast.makeText(
                context,
                context.getString(com.vela.shared.R.string.player_subtitle_local_mpv_only),
                android.widget.Toast.LENGTH_SHORT
            ).show()
            return
        }
        viewModelScope.launch(Dispatchers.IO) {
            val copied = runCatching {
                val extension = uri.lastPathSegment
                    ?.substringAfterLast('.', missingDelimiterValue = "ass")
                    ?.lowercase()
                    ?.takeIf { it in setOf("ass", "ssa", "srt", "vtt", "sub") }
                    ?: "ass"
                val dir = java.io.File(context.cacheDir, "subtitles").apply { mkdirs() }
                val dest = java.io.File(dir, "local-${System.currentTimeMillis()}.$extension")
                context.contentResolver.openInputStream(uri)?.use { input ->
                    dest.outputStream().use { output -> input.copyTo(output) }
                } ?: error("open")
                dest
            }.getOrNull()
            withContext(Dispatchers.Main) {
                if (copied == null) {
                    android.widget.Toast.makeText(
                        context,
                        context.getString(com.vela.shared.R.string.player_subtitle_local_failed),
                        android.widget.Toast.LENGTH_SHORT
                    ).show()
                    return@withContext
                }
                controller.selectSubtitleTrack(
                    trackId = "local",
                    externalUrl = copied.absolutePath
                )
            }
        }
    }


    private val videoDropListener = object : AnalyticsListener {
        override fun onDroppedVideoFrames(eventTime: AnalyticsListener.EventTime, droppedFrames: Int, elapsedMs: Long) {
            val player = exoPlayer ?: return
            // 转码、拖动预热和网络供流不足有各自的恢复路径。这里仅处理原流已有数据却持续掉帧。
            if (!canSwitchPlayerEngine() || !hasRenderedFirstFrame || !player.isPlaying ||
                playbackSession.playMethod == PlayMethod.TRANSCODE || elapsedMs < 1_000 ||
                eventTime.timeline != player.currentTimeline || eventTime.mediaPeriodId != eventTime.currentMediaPeriodId ||
                player.totalBufferedDuration < 2_000) return
            // 倍速超出解码预算也会掉帧，避免因此重建播放器并丢掉用户设置的倍速。
            if (player.playbackParameters.speed != 1f) return
            val fps = player.videoFormat?.frameRate?.takeIf { it in 1f..240f } ?: return
            val expectedFrames = fps * (elapsedMs / 1_000.0)
            if (droppedFrames >= 30 && droppedFrames >= expectedFrames * 0.25) {
                Log.w(TAG, "ExoPlayer dropped $droppedFrames video frames in ${elapsedMs}ms with data buffered; switching to mpv")
                triggerMpvFallback()
            }
        }
    }

    private val playerListener = object : Player.Listener {
        override fun onTracksChanged(tracks: Tracks) {
            applyPendingTrackSelectionsIfNeeded()
            updateTrackInformation()
        }

        override fun onPlaybackStateChanged(playbackState: Int) {
            val currentState = _playerState.value
            val wasPlaying = currentState.isPlaying
            val playWhenReady = exoPlayer?.playWhenReady == true
            val isNowPlaying = playbackState == Player.STATE_READY && playWhenReady
            val hasReportedStart = playbackReporter.hasReportedStart()
            val shouldShowLoading = when (playbackState) {
                Player.STATE_IDLE -> !hasReportedStart
                Player.STATE_BUFFERING -> playWhenReady || !hasReportedStart
                Player.STATE_READY -> playWhenReady && !hasRenderedFirstFrame
                else -> false
            }
            
            _playerState.value = currentState.copy(
                isLoading = shouldShowLoading,
                isPlaying = isNowPlaying,
                playWhenReady = playWhenReady,
                hasStartedPlayback = currentState.hasStartedPlayback || hasRenderedFirstFrame,
                duration = getDuration().takeIf { it > 0L } ?: currentState.duration
            )

            if (
                playbackState == Player.STATE_READY && isNowPlaying && !hasReportedStart &&
                (hasRenderedFirstFrame || !currentMediaHasVideo())
            ) {
                playbackReporter.reportPlaybackStatus()
            }

            if (wasPlaying != isNowPlaying) {
                playbackReporter.onPlaybackPauseStateChanged()
            }

            if (playbackState == Player.STATE_READY) {
                notifySeekFrameReady()
                hasHandledPlaybackCompletion = false
                applyPendingTrackSelectionsIfNeeded()
                updateTrackInformation()
            }
            updateMpvWatchdog()

            if (playbackState == Player.STATE_ENDED) {
                handlePlaybackCompleted()
            }
        }

        override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
            val currentState = _playerState.value
            val playbackState = exoPlayer?.playbackState ?: Player.STATE_IDLE
            val hasReportedStart = playbackReporter.hasReportedStart()
            val shouldShowLoading = when (playbackState) {
                Player.STATE_IDLE -> !hasReportedStart
                Player.STATE_BUFFERING -> playWhenReady || !hasReportedStart
                Player.STATE_READY -> playWhenReady && !hasRenderedFirstFrame
                else -> false
            }
            _playerState.value = currentState.copy(
                playWhenReady = playWhenReady,
                isPlaying = playWhenReady && playbackState == Player.STATE_READY,
                isLoading = shouldShowLoading
            )
            updateMpvWatchdog()
        }

        override fun onRenderedFirstFrame() {
            cancelMpvWatchdog()
            hasRenderedFirstFrame = true
            _playerState.value = _playerState.value.copy(
                isLoading = false,
                hasStartedPlayback = true,
                duration = getDuration().takeIf { it > 0L } ?: _playerState.value.duration
            )
            if (
                exoPlayer?.playWhenReady == true &&
                exoPlayer?.playbackState == Player.STATE_READY &&
                !playbackReporter.hasReportedStart()
            ) {
                playbackReporter.reportPlaybackStatus()
            }
        }

        override fun onPlayerError(error: androidx.media3.common.PlaybackException) {
            hasRenderedFirstFrame = false
            if (triggerMpvFallback()) {
                return
            }
            _playerState.value = _playerState.value.copy(
                error = error.message ?: "Playback error occurred",
                isLoading = false,
                playWhenReady = false,
                isPlaying = false
            )

            if (playbackReporter.hasReportedStart()) {
                playbackReporter.reportPlaybackStopped(failed = true)
            }
        }

        override fun onPositionDiscontinuity(
            oldPosition: Player.PositionInfo,
            newPosition: Player.PositionInfo,
            reason: Int
        ) {
            _playerState.value = _playerState.value.copy(
                currentPosition = newPosition.positionMs,
                duration = getDuration()
            )

            if (reason == Player.DISCONTINUITY_REASON_SEEK) {
                if (exoPlayer?.playbackState == Player.STATE_READY) {
                    notifySeekFrameReady()
                }
                playbackReporter.onPlaybackPositionDiscontinuity()
            }
        }
    }

    override fun onCleared() {
        super.onCleared()
        releasePlayer()
        scrubPreviewRequests.close()
    }

    fun getHdrFormatInfo(): String {
        return PlayerMetadata.buildHdrFormatInfo(
            context = playerContext,
            exoPlayer = exoPlayer
        )
    }

    /**
     * Get unified media metadata information for the modern bubble dialog
     */
    fun getMediaMetadataInfo(): MediaMetadataInfo {
        val info = PlayerMetadata.buildMediaMetadataInfo(
            context = playerContext,
            exoPlayer = exoPlayer,
            mediaStreams = apiMediaStreams,
            mediaSourceContainer = playbackSession.mediaSourceContainer,
            mediaSourceBitrateKbps = playbackSession.mediaSourceBitrateKbps,
            playMethodDisplayName = playbackSession.playMethod.displayName
        )
        if (!isMpvPlayback()) return info
        val hwdec = _playerState.value.hardwareDecoding
        val usingHardware = hwdec != PlayerPreferences.MPV_HARDWARE_DECODING_NONE
        return info.copy(
            hardwareAcceleration = info.hardwareAcceleration?.copy(
                isHardwareDecoding = usingHardware,
                decoderType = if (usingHardware) hwdec else "Software"
            ) ?: HardwareAccelerationInfo(
                isHardwareDecoding = usingHardware,
                activeVideoCodec = info.videoFormat?.codec,
                activeAudioCodec = info.audioFormat?.codec,
                decoderType = if (usingHardware) hwdec else "Software",
                asyncModeEnabled = false
            )
        )
    }

    fun getSourceVideoHeight(): Int? {
        return PlayerMetadata.getSourceVideoHeight(apiMediaStreams)
    }

    /** 超高像素片源（5.7K / 8K 等），与 mpv 轻量渲染使用同一阈值。 */
    fun isHeavySource(): Boolean = MpvRenderLoad.isHeavySource(apiMediaStreams)

    /** 只让较轻的片源预热/预生成；用户主动拖动不受这个策略限制。 */
    private fun allowsSpeculativeScrub(): Boolean {
        val state = _playerState.value
        if (state.vrDetected || state.vrFlatEnabled) return false
        val video = apiMediaStreams.orEmpty().firstOrNull { it.type.equals("Video", ignoreCase = true) }
        return shouldPrecomputeScrubFrames(video?.width, video?.height, state.vrDetected)
    }

    fun getSourceVideoAspectRatio(): Float? {
        return PlayerMetadata.getSourceVideoAspectRatio(apiMediaStreams)
    }

}

/** 退出转场（缩小淡出 220ms，见 res/anim/player_fade_out.xml）加余量，单位毫秒；在此之后再让详情页刷新条目。 */
private const val EXIT_TRANSITION_SETTLE_MS = 400L

/** 关键帧预览长边上限，单位像素（对齐 iOS 端 480px 清晰度）。 */
private const val SCRUB_PREVIEW_WIDTH_PX = 480
/** 等待起播稳定、拖动让位时的轮询间隔，单位毫秒。 */
private const val SCRUB_SWEEP_POLL_MS = 400L
/** 起播稳定后再等一会儿开始预生成，让首段缓冲先占满带宽。单位毫秒。 */
private const val SCRUB_SWEEP_START_DELAY_MS = 1_500L
/** 预生成相邻两帧之间的让出间隔，单位毫秒；适当放宽间隔以降低持续解码发热与带宽抢占。 */
private const val SCRUB_SWEEP_GAP_MS = 180L
/** 连续失败这么多次就放弃预生成，避免对不支持的片源反复尝试。 */
private const val SCRUB_SWEEP_MAX_FAILURES = 4
/** 跳转距离超过该值且目标未缓存时，启用后台预缓冲后再跳转。 */
private const val SEEK_PREBUFFER_MIN_JUMP_MS = 1_500L
/** 播放器解复用内存缓冲直接放行跳转所需的最小前瞻余量（5 秒）。 */
private const val SEEK_MEMORY_BUFFER_READY_MS = 5_000L
/** 播放中跳转距离超过该值时，启用余弦音频微衰减与自适应视觉衔接，消除切点爆音。 */
private const val SEEK_AUDIO_SOFTEN_MIN_JUMP_MS = 600L
/** 后台预缓冲超过该宽限时再展示轻量目标时间浮层，快网/磁盘直命中场景保持零打扰。 */
private const val SEEK_PREBUFFER_HINT_DELAY_MS = 220L
/** 跳转解码耗时超过该宽限时才浮现柔焦/柔暗桥接层，已缓冲快跳全程零遮挡。 */
private const val SEEK_VISUAL_BRIDGE_DELAY_MS = 160L
/** 视觉桥接层允许复用的目标邻近关键帧最大时间差（毫秒）。 */
private const val SEEK_BRIDGE_FRAME_MAX_DELTA_MS = 6_000L
/** 跳转音频微衰减谷底增益（约 -28dB，既消爆音又无突兀真空感）。 */
private const val SEEK_AUDIO_DUCK_FLOOR = 0.04f
/** 普通快跳音频微衰减时长（毫秒），低于人类响应感知阈值。 */
private const val SEEK_AUDIO_DUCK_OUT_FAST_MS = 45L
/** 长距离预缓冲后切帧的音频微衰减时长（毫秒）。 */
private const val SEEK_AUDIO_DUCK_OUT_LONG_MS = 60L
/** 快跳后音频平滑回升时长（毫秒）。 */
private const val SEEK_AUDIO_SWELL_IN_FAST_MS = 120L
/** 桥接层溶出时音频平滑回升时长（毫秒）。 */
private const val SEEK_AUDIO_SWELL_IN_LONG_MS = 170L
/** 音频余弦包络步长（毫秒）。 */
private const val SEEK_AUDIO_FADE_STEP_MS = 10L
/** 等待目标首帧解码完成的最长兜底时间（毫秒）。 */
private const val SEEK_READY_WAIT_TIMEOUT_MS = 1_500L
/** 解码等待超过该值时，在撤离桥接层前留出 SurfaceView 提交余量。 */
private const val SEEK_SETTLE_MIN_WAIT_MS = 40L
/** 首帧就绪后等待 SurfaceView 提交呈现的微短余量（毫秒）。 */
private const val SEEK_POST_READY_SETTLE_MS = 24L
/** 桥接层淡出完成后回收临时预览帧引用的延时（毫秒）。 */
private const val SEEK_BRIDGE_FADE_OUT_CLEANUP_MS = 260L

/**
 * 跳转过渡的视觉状态。
 *
 * @param bridgeVisible 桥接层是否可见；普通已缓冲快跳全程为 false，实现零遮挡自然切帧
 * @param previewFrame 目标位置邻近关键帧只读副本；非空时以轻度柔焦溶入衔接，无帧时退化为轻度柔暗呼吸而非黑屏
 * @param prebufferingTargetMs 后台预缓冲等待跳转的目标时间戳（毫秒）；超时宽限后向用户提供轻量浮层反馈
 * @param prebufferingProgress 后台预缓冲进度（0..1）；null 表示仍在解析目标索引
 */
@Immutable
data class SeekTransitionUiState(
    val bridgeVisible: Boolean = false,
    val previewFrame: Bitmap? = null,
    val prebufferingTargetMs: Long? = null,
    val prebufferingProgress: Float? = null
)

/**
 * 进度预览要打开的片源。
 *
 * @param context 用于打开本地地址，只使用 applicationContext
 * @param uri 当前播放地址
 * @param requestHeaders 打开直链时附带的请求头
 * @param cacheKey 主播放器对这条直链使用的缓存键；没有时为 null
 * @param dataSourceFactory 读穿播放器磁盘缓存的数据源工厂；本地文件时为 null
 */
@UnstableApi
internal data class ScrubPreviewSource(
    val context: Context,
    val uri: Uri,
    val requestHeaders: Map<String, String>,
    val cacheKey: String? = null,
    val dataSourceFactory: DataSource.Factory? = null,
    val container: String? = null,
    val mimeType: String? = null
)
