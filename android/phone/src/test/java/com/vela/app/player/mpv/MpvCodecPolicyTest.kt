package com.vela.app.player.mpv

import com.vela.data.model.MediaStream
import com.vela.player.preferences.PlayerPreferences
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

class MpvCodecPolicyTest {

    @Test
    fun preflightAndRuntimeNeverForceSoftwareDecodeForAnyVideoFormat() {
        val candidates = listOf(
            MediaStream(type = "Video", codec = "hevc", pixelFormat = "nv12", bitDepth = 8, width = 3840, height = 1616),
            MediaStream(type = "Video", codec = "hevc", pixelFormat = "yuv420p10le", bitDepth = 10, width = 3840, height = 2160),
            MediaStream(type = "Video", codec = "hevc", pixelFormat = "yuv422p10le", bitDepth = 10, width = 3840, height = 2160),
            MediaStream(type = "Video", codec = "hevc", pixelFormat = "yuv420p12le", bitDepth = 12, width = 1920, height = 1080),
            MediaStream(type = "Video", codec = "h264", pixelFormat = "yuv420p", refFrames = 16, width = 1920, height = 1080),
            MediaStream(type = "Video", codec = "h264", pixelFormat = "yuv420p10le", bitDepth = 10, width = 1920, height = 1080),
            MediaStream(type = "Video", codec = "h264", isInterlaced = true, width = 1920, height = 1080),
            MediaStream(type = "Video", codec = "mpeg4", codecTag = "xvid", width = 1280, height = 720),
            MediaStream(type = "Video", codec = "vc1", width = 1920, height = 1080),
            MediaStream(type = "Video", codec = "av1", bitDepth = 10, width = 3840, height = 2160)
        )
        candidates.forEach { stream ->
            assertFalse(MpvCodecPolicy.requiresNativeSoftwareDecode(listOf(stream)))
            assertFalse(
                MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                    pixelFormat = stream.pixelFormat,
                    codec = stream.codec,
                    width = stream.width,
                    height = stream.height
                )
            )
        }
    }

    @Test
    fun healthGuardOptimizesWithinHardwareWithoutForcingSoftwareDecode() {
        val guard = MpvPlaybackHealthGuard(warmupDurationMs = 0L, sampleIntervalMs = 1_000L)
        guard.onReadyOrSeek(0L)

        // 基线采样
        assertEquals(
            MpvPlaybackHealthGuard.Action.None,
            guard.onSample(
                MpvPlaybackHealthGuard.Sample(
                    nowMs = 1_000L,
                    voDrops = 0L,
                    decoderDrops = 0L,
                    avSyncAbsSec = 0.0,
                    cacheAheadMs = 5_000L,
                    hwdecCurrent = PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY,
                    fastRenderActive = false
                )
            )
        )

        // 第 1 步：渲染降载
        assertEquals(
            MpvPlaybackHealthGuard.Action.DegradeRender,
            guard.onSample(
                MpvPlaybackHealthGuard.Sample(
                    nowMs = 2_500L,
                    voDrops = 8L,
                    decoderDrops = 0L,
                    avSyncAbsSec = 0.1,
                    cacheAheadMs = 5_000L,
                    hwdecCurrent = PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY,
                    fastRenderActive = false
                )
            )
        )

        // 第 2 步：退出 mediacodec-copy 改走零拷贝硬解
        assertEquals(
            MpvPlaybackHealthGuard.Action.SwitchCopyToZeroCopy,
            guard.onSample(
                MpvPlaybackHealthGuard.Sample(
                    nowMs = 4_000L,
                    voDrops = 20L,
                    decoderDrops = 6L,
                    avSyncAbsSec = 0.5,
                    cacheAheadMs = 5_000L,
                    hwdecCurrent = PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC_COPY,
                    fastRenderActive = true
                )
            )
        )

        // 零拷贝硬解下持续波动不再强切 CPU 软解
        assertEquals(
            MpvPlaybackHealthGuard.Action.None,
            guard.onSample(
                MpvPlaybackHealthGuard.Sample(
                    nowMs = 5_500L,
                    voDrops = 40L,
                    decoderDrops = 16L,
                    avSyncAbsSec = 0.6,
                    cacheAheadMs = 5_000L,
                    hwdecCurrent = PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC,
                    fastRenderActive = true
                )
            )
        )

        // 连续 MediaCodec 日志与音画脱节告警也不会触发强切 CPU 软解
        repeat(6) { idx ->
            assertEquals(
                MpvPlaybackHealthGuard.Action.None,
                guard.onLog(
                    prefix = "ffmpeg",
                    text = "hevc_mediacodec: Both surface and native_window are NULL",
                    nowMs = 6_000L + idx * 100L,
                    hwdecCurrent = PlayerPreferences.MPV_HARDWARE_DECODING_MEDIACODEC,
                    cacheAheadMs = 5_000L
                )
            )
        }
    }
}
