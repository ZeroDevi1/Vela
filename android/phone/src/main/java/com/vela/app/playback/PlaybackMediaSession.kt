package com.vela.app.playback

import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.AudioManager
import android.os.Build
import android.support.v4.media.MediaMetadataCompat
import android.support.v4.media.session.MediaSessionCompat
import android.support.v4.media.session.PlaybackStateCompat
import android.view.KeyEvent
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.HttpURLConnection
import java.net.URL

object PlaybackMediaSession {

    interface Controller {
        fun play()
        fun pause()
        fun seekTo(positionMs: Long)
        fun skipToNext()
        fun skipToPrevious()
        fun stop()
    }

    @Volatile
    private var session: MediaSessionCompat? = null
    @Volatile
    private var controller: Controller? = null
    @Volatile
    private var lastNotification: android.app.Notification? = null
    @Volatile
    private var lastArtworkUrl: String? = null
    @Volatile
    private var lastArtwork: Bitmap? = null
    @Volatile
    private var lastMediaId: String? = null
    @Volatile
    private var lastPlaying: Boolean = false
    @Volatile
    private var lastPlaybackSpeed: Float = 1f
    @Volatile
    private var lastMetadataKey: String? = null
    @Volatile
    private var lastNotificationKey: String? = null
    @Volatile
    private var lastIsPrivate: Boolean = false
    @Volatile
    private var foregroundServiceRunning: Boolean = false

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var artworkJob: Job? = null

    fun attach(context: Context, controller: Controller) {
        this.controller = controller
        ensureSession(context.applicationContext)
    }

    private fun ensureSession(app: Context): MediaSessionCompat {
        session?.let { return it }
        return MediaSessionCompat(app, "VelaPlayback").apply {
            setCallback(sessionCallback)
            setFlags(
                MediaSessionCompat.FLAG_HANDLES_MEDIA_BUTTONS or
                    MediaSessionCompat.FLAG_HANDLES_TRANSPORT_CONTROLS
            )
            setPlaybackToLocal(AudioManager.STREAM_MUSIC)
            setSessionActivity(
                PlaybackMediaService.contentPendingIntent(app, lastMediaId)
            )
            isActive = true
        }.also { session = it }
    }

    fun isSessionActive(): Boolean = session != null && foregroundServiceRunning

    fun detach(context: Context, controller: Controller) {
        if (this.controller !== controller) return
        this.controller = null
        stop(context)
    }

    fun dispatchPlay() {
        controller?.play()
    }

    fun dispatchPause() {
        controller?.pause()
    }

    fun dispatchNext() {
        controller?.skipToNext()
    }

    fun dispatchPrevious() {
        controller?.skipToPrevious()
    }

    fun currentNotification(context: Context): android.app.Notification? {
        return lastNotification ?: session?.let { active ->
            buildMediaNotification(
                context = context,
                session = active,
                title = context.getString(com.vela.shared.R.string.playback_notification_title),
                subtitle = null,
                playing = false,
                artwork = lastArtwork,
                isPrivate = lastIsPrivate
            )
        }
    }

    fun update(
        context: Context,
        mediaId: String?,
        title: String,
        subtitle: String?,
        durationMs: Long,
        positionMs: Long,
        playing: Boolean,
        artworkUrl: String?,
        canSkip: Boolean,
        playbackSpeed: Float = 1f,
        isPrivate: Boolean = false
    ) {
        val app = context.applicationContext
        if (controller == null) return
        val active = ensureSession(app)
        val mediaChanged = mediaId != lastMediaId
        lastMediaId = mediaId
        lastPlaying = playing
        lastPlaybackSpeed = playbackSpeed
        lastIsPrivate = isPrivate
        if (mediaChanged) {
            active.setSessionActivity(PlaybackMediaService.contentPendingIntent(app, mediaId))
        }

        val artworkIdentity = lastArtwork?.let(System::identityHashCode) ?: 0
        val metadataKey = "$mediaId|$title|$subtitle|$durationMs|$artworkIdentity"
        if (metadataKey != lastMetadataKey) {
            lastMetadataKey = metadataKey
            active.setMetadata(
                MediaMetadataCompat.Builder()
                    .putString(MediaMetadataCompat.METADATA_KEY_MEDIA_ID, mediaId.orEmpty())
                    .putString(MediaMetadataCompat.METADATA_KEY_TITLE, title)
                    .putString(MediaMetadataCompat.METADATA_KEY_DISPLAY_TITLE, title)
                    .putString(MediaMetadataCompat.METADATA_KEY_ARTIST, subtitle.orEmpty())
                    .putString(MediaMetadataCompat.METADATA_KEY_DISPLAY_SUBTITLE, subtitle.orEmpty())
                    .putLong(MediaMetadataCompat.METADATA_KEY_DURATION, durationMs.coerceAtLeast(0L))
                    .apply {
                        lastArtwork?.let { bitmap ->
                            putBitmap(MediaMetadataCompat.METADATA_KEY_ALBUM_ART, bitmap)
                            putBitmap(MediaMetadataCompat.METADATA_KEY_ART, bitmap)
                        }
                    }
                    .build()
            )
        }

        active.setPlaybackState(
            playbackState(
                playing = playing,
                positionMs = positionMs,
                durationMs = durationMs,
                canSkip = canSkip,
                playbackSpeed = playbackSpeed
            )
        )
        active.isActive = true

        val notificationKey = "$mediaId|$title|$subtitle|$playing|$artworkIdentity|$isPrivate"
        if (notificationKey != lastNotificationKey || lastNotification == null) {
            lastNotificationKey = notificationKey
            lastNotification = buildMediaNotification(
                context = app,
                session = active,
                title = title,
                subtitle = subtitle,
                playing = playing,
                artwork = lastArtwork,
                isPrivate = isPrivate
            )
            if (foregroundServiceRunning) {
                lastNotification?.let { notification ->
                    val manager = app.getSystemService(android.app.NotificationManager::class.java)
                    manager.notify(PlaybackMediaService.NOTIFICATION_ID, notification)
                }
            }
        }
        if (playing && !foregroundServiceRunning) {
            foregroundServiceRunning = true
            PlaybackMediaService.start(app)
        }
        if (artworkUrl != lastArtworkUrl) {
            lastArtworkUrl = artworkUrl
            loadArtwork(app, artworkUrl, mediaId, title, subtitle, durationMs, positionMs, playing, canSkip, playbackSpeed, isPrivate)
        }
    }

    /** 仅校准播放位置与状态，不重发封面 Bitmap、不刷通知、不重复启动前台服务。 */
    fun syncPosition(
        durationMs: Long,
        positionMs: Long,
        playing: Boolean,
        canSkip: Boolean,
        playbackSpeed: Float = 1f
    ) {
        val active = session ?: return
        lastPlaying = playing
        lastPlaybackSpeed = playbackSpeed
        active.setPlaybackState(
            playbackState(
                playing = playing,
                positionMs = positionMs,
                durationMs = durationMs,
                canSkip = canSkip,
                playbackSpeed = playbackSpeed
            )
        )
    }

    /** 播放器非画中画退后台暂停时释放前台服务与系统媒体会话，避免通知栏/控制中心残留媒体卡片或阻止休眠。 */
    fun suspendForeground(context: Context) {
        artworkJob?.cancel()
        artworkJob = null
        lastNotification = null
        lastMetadataKey = null
        lastNotificationKey = null
        lastPlaying = false
        foregroundServiceRunning = false
        clearAndReleaseSession()
        val app = context.applicationContext
        app.getSystemService(android.app.NotificationManager::class.java)
            .cancel(PlaybackMediaService.NOTIFICATION_ID)
        runCatching { app.stopService(Intent(app, PlaybackMediaService::class.java)) }
    }

    fun stop(context: Context) {
        artworkJob?.cancel()
        artworkJob = null
        lastArtworkUrl = null
        lastArtwork = null
        lastNotification = null
        lastMediaId = null
        lastPlaying = false
        lastPlaybackSpeed = 1f
        lastMetadataKey = null
        lastNotificationKey = null
        lastIsPrivate = false
        foregroundServiceRunning = false
        clearAndReleaseSession()
        val app = context.applicationContext
        app.getSystemService(android.app.NotificationManager::class.java)
            .cancel(PlaybackMediaService.NOTIFICATION_ID)
        runCatching { app.stopService(Intent(app, PlaybackMediaService::class.java)) }
    }

    /**
     * 先清空元数据再以 STATE_NONE + 空动作停用并释放会话：
     * MIUI / HyperOS 与 Android 11+ 系统媒体控制中心会把 STATE_STOPPED 保留为“可恢复媒体卡片”，
     * 清空 metadata 并上报 STATE_NONE 才能让下拉栏媒体卡片立即消失。
     */
    private fun clearAndReleaseSession() {
        session?.let { active ->
            runCatching { active.setMetadata(null) }
            runCatching {
                active.setPlaybackState(
                    PlaybackStateCompat.Builder()
                        .setActions(0L)
                        .setState(PlaybackStateCompat.STATE_NONE, 0L, 0f)
                        .build()
                )
            }
            runCatching { active.isActive = false }
            runCatching { active.release() }
        }
        session = null
    }

    private fun loadArtwork(
        context: Context,
        url: String?,
        mediaId: String?,
        title: String,
        subtitle: String?,
        durationMs: Long,
        positionMs: Long,
        playing: Boolean,
        canSkip: Boolean,
        playbackSpeed: Float,
        isPrivate: Boolean
    ) {
        artworkJob?.cancel()
        if (url.isNullOrBlank()) {
            lastArtwork = null
            return
        }
        artworkJob = scope.launch {
            val bitmap = withContext(Dispatchers.IO) { decodeBitmap(url) }
            if (url != lastArtworkUrl) return@launch
            lastArtwork = bitmap
            if (bitmap != null) {
                update(
                    context = context,
                    mediaId = mediaId,
                    title = title,
                    subtitle = subtitle,
                    durationMs = durationMs,
                    positionMs = positionMs,
                    playing = playing,
                    artworkUrl = url,
                    canSkip = canSkip,
                    playbackSpeed = playbackSpeed,
                    isPrivate = isPrivate
                )
            }
        }
    }

    private fun decodeBitmap(url: String): Bitmap? {
        return runCatching {
            val connection = URL(url).openConnection() as HttpURLConnection
            connection.connectTimeout = 5_000
            connection.readTimeout = 5_000
            connection.instanceFollowRedirects = true
            connection.inputStream.use { stream ->
                BitmapFactory.decodeStream(stream)
            }
        }.getOrNull()
    }

    private val sessionCallback = object : MediaSessionCompat.Callback() {
        override fun onPlay() {
            controller?.play()
        }

        override fun onPause() {
            controller?.pause()
        }

        override fun onStop() {
            controller?.stop()
        }

        override fun onSeekTo(pos: Long) {
            controller?.seekTo(pos)
        }

        override fun onSkipToNext() {
            controller?.skipToNext()
        }

        override fun onSkipToPrevious() {
            controller?.skipToPrevious()
        }

        override fun onMediaButtonEvent(mediaButtonEvent: Intent): Boolean {
            val event = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                mediaButtonEvent.getParcelableExtra(Intent.EXTRA_KEY_EVENT, KeyEvent::class.java)
            } else {
                @Suppress("DEPRECATION")
                mediaButtonEvent.getParcelableExtra(Intent.EXTRA_KEY_EVENT)
            } ?: return super.onMediaButtonEvent(mediaButtonEvent)
            if (event.action != KeyEvent.ACTION_DOWN) return true
            when (event.keyCode) {
                KeyEvent.KEYCODE_MEDIA_PLAY -> controller?.play()
                KeyEvent.KEYCODE_MEDIA_PAUSE -> controller?.pause()
                KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_HEADSETHOOK -> {
                    if (lastPlaying) controller?.pause() else controller?.play()
                }
                KeyEvent.KEYCODE_MEDIA_NEXT -> controller?.skipToNext()
                KeyEvent.KEYCODE_MEDIA_PREVIOUS -> controller?.skipToPrevious()
                KeyEvent.KEYCODE_MEDIA_STOP -> controller?.stop()
                else -> return super.onMediaButtonEvent(mediaButtonEvent)
            }
            return true
        }
    }
}
