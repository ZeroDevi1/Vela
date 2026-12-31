package com.vela.app.player.mpv

import com.vela.data.model.MediaStream
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class MpvCodecPolicyTest {

    @Test
    fun runtimePixelFormatDoesNotMisclassifyNv12AsTwelveBit() {
        assertFalse(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "nv12",
                codec = "hevc",
                width = 3840,
                height = 1616
            )
        )
        assertFalse(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "nv21",
                codec = "hevc",
                width = 3840,
                height = 2160
            )
        )
        assertFalse(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "p010",
                codec = "hevc",
                width = 3840,
                height = 1616
            )
        )
        assertFalse(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv420p10le",
                codec = "hevc",
                width = 3840,
                height = 2160
            )
        )
        assertFalse(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv410p",
                codec = "h264",
                width = 1920,
                height = 1080
            )
        )
    }

    @Test
    fun runtimePixelFormatDetectsGenuineTwelveBitAndUnsupportedFormats() {
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv420p12le",
                codec = "hevc",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "p012",
                codec = "hevc",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv422p10le",
                codec = "hevc",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv444p",
                codec = "h264",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "yuv420p10le",
                codec = "h264",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(
            MpvCodecPolicy.requiresNativeSoftwareDecodeRuntime(
                pixelFormat = "nv12",
                codec = "hevc",
                width = 1919,
                height = 1080
            )
        )
    }

    @Test
    fun preflightMediaStreamDoesNotMisclassifyNv12AsTwelveBit() {
        val nv12Hevc = listOf(
            MediaStream(
                type = "Video",
                codec = "hevc",
                pixelFormat = "nv12",
                bitDepth = 8,
                width = 3840,
                height = 1616
            )
        )
        assertFalse(MpvCodecPolicy.requiresNativeSoftwareDecode(nv12Hevc))

        val yuv420p12Hevc = listOf(
            MediaStream(
                type = "Video",
                codec = "hevc",
                pixelFormat = "yuv420p12le",
                width = 1920,
                height = 1080
            )
        )
        assertTrue(MpvCodecPolicy.requiresNativeSoftwareDecode(yuv420p12Hevc))
    }
}
