package com.vela.app.playback

import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive

@Composable
fun SystemMediaSessionEffect(
    enabled: Boolean = true,
    mediaId: String?,
    title: String,
    subtitle: String?,
    durationMs: Long,
    playing: Boolean,
    playbackSpeed: Float = 1f,
    artworkUrl: String?,
    canSkip: Boolean,
    positionProvider: () -> Long,
    onPlay: () -> Unit,
    onPause: () -> Unit,
    onSeek: (Long) -> Unit,
    onSkipNext: () -> Unit,
    onSkipPrevious: () -> Unit,
    onStop: () -> Unit
) {
    val context = LocalContext.current
    val playHandler = rememberUpdatedState(onPlay)
    val pauseHandler = rememberUpdatedState(onPause)
    val seekHandler = rememberUpdatedState(onSeek)
    val nextHandler = rememberUpdatedState(onSkipNext)
    val previousHandler = rememberUpdatedState(onSkipPrevious)
    val stopHandler = rememberUpdatedState(onStop)
    val positionHandler = rememberUpdatedState(positionProvider)
    val controller = remember {
        object : PlaybackMediaSession.Controller {
            override fun play() = playHandler.value()
            override fun pause() = pauseHandler.value()
            override fun seekTo(positionMs: Long) = seekHandler.value(positionMs)
            override fun skipToNext() = nextHandler.value()
            override fun skipToPrevious() = previousHandler.value()
            override fun stop() = stopHandler.value()
        }
    }

    DisposableEffect(enabled) {
        if (enabled) {
            PlaybackMediaSession.attach(context, controller)
            onDispose {
                PlaybackMediaSession.detach(context, controller)
            }
        } else {
            PlaybackMediaSession.stop(context)
            onDispose {
                PlaybackMediaSession.stop(context)
            }
        }
    }

    fun publish() {
        if (!enabled || title.isBlank()) return
        PlaybackMediaSession.update(
            context = context,
            mediaId = mediaId,
            title = title,
            subtitle = subtitle,
            durationMs = durationMs,
            positionMs = positionHandler.value(),
            playing = playing,
            artworkUrl = artworkUrl,
            canSkip = canSkip,
            playbackSpeed = playbackSpeed
        )
    }

    LaunchedEffect(enabled, mediaId, title, subtitle, durationMs, playing, playbackSpeed, artworkUrl, canSkip) {
        if (!enabled) {
            PlaybackMediaSession.stop(context)
        } else {
            publish()
        }
    }

    // 系统 MediaSession 已根据 playbackSpeed 自动推算进度，低频校准即可，避免每秒跨 Binder 刷通知与封面图。
    LaunchedEffect(enabled, playing, mediaId, title, playbackSpeed) {
        if (!enabled || !playing || title.isBlank()) return@LaunchedEffect
        while (isActive) {
            delay(15_000)
            PlaybackMediaSession.syncPosition(
                durationMs = durationMs,
                positionMs = positionHandler.value(),
                playing = playing,
                canSkip = canSkip,
                playbackSpeed = playbackSpeed
            )
        }
    }
}
