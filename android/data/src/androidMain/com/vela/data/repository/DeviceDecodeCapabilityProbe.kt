package com.vela.data.repository

import android.app.ActivityManager
import android.content.Context
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build

/**
 * 本机 CPU 软件解码性能档位，用于决定无 GPU/VPU 硬解的视频编码是按分辨率上限软解直连还是交由服务器转码。
 */
internal enum class CpuDecodeTier {
    /** 32 位、低内存（≤ 4.5GB）或 ≤ 4 核：无硬解的重编码不声明直连，由服务器转码。 */
    WEAK,
    /** 64 位中端 SoC：无硬解的现代编码（AV1 / HEVC / VP9）限 1080p 直连，4K 及以上由服务器转码。 */
    STANDARD,
    /** 64 位旗舰 SoC（≥ 8 核且 > 6.8GB 内存或高媒体性能等级）：支持更高软解余量，4K 无硬解仍交由服务器转码防发热掉帧。 */
    STRONG
}

/**
 * 单个视频编码在本机的解码能力。
 */
internal data class VideoCodecCapability(
    val codec: String,
    val hardwareAccelerated: Boolean,
    val maxWidth: Int? = null,
    val supports10Bit: Boolean = false
)

/**
 * 本机 GPU/VPU 硬件解码器与 CPU 软解能力的综合快照。
 */
internal data class DeviceDecodeCapabilities(
    val videoCodecs: List<VideoCodecCapability>,
    val cpuTier: CpuDecodeTier,
    val hardwareProbed: Boolean
) {
    fun supportsDirectPlay(videoCodec: String?, videoWidth: Int? = null): Boolean {
        val normalized = videoCodec?.trim()?.lowercase()
        if (normalized.isNullOrEmpty()) return false
        val capability = videoCodecs.firstOrNull { it.codec == normalized } ?: return false
        if (videoWidth != null && videoWidth > 0 && capability.maxWidth != null && videoWidth > capability.maxWidth) {
            return false
        }
        return true
    }

    fun supportsHardwareHevc(): Boolean {
        return videoCodecs.any { it.codec == "hevc" && it.hardwareAccelerated }
    }
}

/**
 * 读取当前 Android 设备的 GPU/VPU（MediaCodecList 硬件解码器与 VideoCapabilities 分辨率上限）及 CPU 算力，
 * 动态生成可直连的视频编码表与每编码最大分辨率，取代固定硬编码白名单。
 */
internal object DeviceDecodeCapabilityProbe {
    internal data class HardwareCodecInfo(
        val maxWidth: Int?,
        val supports10Bit: Boolean
    )

    private const val LOW_RAM_BYTES = 4_500_000_000L
    private const val MID_RAM_BYTES = 6_800_000_000L

    private val SOFTWARE_CODEC_NAME_PREFIXES = listOf(
        "omx.google.",
        "c2.android.",
        "omx.ffmpeg."
    )

    private val MIME_TO_SERVER_CODEC = mapOf(
        MediaFormat.MIMETYPE_VIDEO_AVC to "h264",
        MediaFormat.MIMETYPE_VIDEO_HEVC to "hevc",
        MediaFormat.MIMETYPE_VIDEO_VP9 to "vp9",
        "video/av01" to "av1",
        MediaFormat.MIMETYPE_VIDEO_VP8 to "vp8",
        MediaFormat.MIMETYPE_VIDEO_MPEG4 to "mpeg4",
        MediaFormat.MIMETYPE_VIDEO_MPEG2 to "mpeg2video",
        "video/wvc1" to "vc1",
        "video/vc1" to "vc1"
    )

    @Volatile
    private var cachedWithContext: DeviceDecodeCapabilities? = null

    @Volatile
    private var cachedFallback: DeviceDecodeCapabilities? = null

    /** 返回已缓存的能力快照；无 Context 时使用不含内存信息的探测结果（JVM 单测自动回退至兼容基线）。 */
    fun current(): DeviceDecodeCapabilities {
        cachedWithContext?.let { return it }
        cachedFallback?.let { return it }
        val probed = probeInternal(context = null)
        cachedFallback = probed
        return probed
    }

    /** 结合系统内存与 MediaCodecList 完整探测设备能力，结果按进程缓存。 */
    fun probe(context: Context): DeviceDecodeCapabilities {
        cachedWithContext?.let { return it }
        val probed = probeInternal(context.applicationContext)
        cachedWithContext = probed
        cachedFallback = probed
        return probed
    }

    internal fun buildCapabilities(
        hardwareDecoders: Map<String, HardwareCodecInfo>,
        cpuTier: CpuDecodeTier,
        hardwareProbed: Boolean
    ): DeviceDecodeCapabilities {
        if (!hardwareProbed) {
            // 运行在无法访问 MediaCodecList 的环境（如 JVM 单元测试）时，回退到按 CPU 档位的保守基线。
            val codecs = listOf(
                "h264", "hevc", "vp9", "av1", "vc1", "wmv3",
                "mpeg4", "mpeg2video", "mpeg1video", "vp8", "mjpeg", "theora", "flv1", "prores"
            ).map { codec -> VideoCodecCapability(codec = codec, hardwareAccelerated = codec == "h264" || codec == "hevc") }
            return DeviceDecodeCapabilities(videoCodecs = codecs, cpuTier = cpuTier, hardwareProbed = false)
        }

        val list = mutableListOf<VideoCodecCapability>()

        fun addModernCodec(codec: String, standardSwMaxWidth: Int, strongSwMaxWidth: Int) {
            val hw = hardwareDecoders[codec]
            if (hw != null) {
                list.add(
                    VideoCodecCapability(
                        codec = codec,
                        hardwareAccelerated = true,
                        maxWidth = hw.maxWidth,
                        supports10Bit = hw.supports10Bit
                    )
                )
                return
            }
            val swMaxWidth = when (cpuTier) {
                CpuDecodeTier.WEAK -> null
                CpuDecodeTier.STANDARD -> standardSwMaxWidth
                CpuDecodeTier.STRONG -> strongSwMaxWidth
            }
            if (swMaxWidth != null) {
                list.add(
                    VideoCodecCapability(
                        codec = codec,
                        hardwareAccelerated = false,
                        maxWidth = swMaxWidth
                    )
                )
            }
        }

        val h264Hw = hardwareDecoders["h264"]
        list.add(
            VideoCodecCapability(
                codec = "h264",
                hardwareAccelerated = h264Hw != null,
                maxWidth = h264Hw?.maxWidth ?: if (cpuTier == CpuDecodeTier.WEAK) 1920 else 4096
            )
        )

        // 现代高复杂度编码：优先走 GPU/VPU 硬解实测分辨率上限；无硬解时按 CPU 档位限流或交由服务端转码。
        addModernCodec(codec = "hevc", standardSwMaxWidth = 1920, strongSwMaxWidth = 2560)
        addModernCodec(codec = "vp9", standardSwMaxWidth = 1920, strongSwMaxWidth = 2560)
        addModernCodec(codec = "av1", standardSwMaxWidth = 1920, strongSwMaxWidth = 1920)

        // 传统编码：有硬解优先声明硬解上限，否则按 CPU 软解能力决定直连上限。
        val legacySwCap = if (cpuTier == CpuDecodeTier.WEAK) 1920 else 3840
        for (codec in listOf("mpeg4", "mpeg2video", "vp8", "vc1")) {
            val hw = hardwareDecoders[codec]
            if (hw != null) {
                list.add(VideoCodecCapability(codec = codec, hardwareAccelerated = true, maxWidth = hw.maxWidth))
            } else if (cpuTier != CpuDecodeTier.WEAK || codec != "vc1") {
                list.add(VideoCodecCapability(codec = codec, hardwareAccelerated = false, maxWidth = legacySwCap))
            }
        }

        for (codec in listOf("mpeg1video", "mjpeg", "flv1", "msmpeg4v3", "msmpeg4v2", "wmv2", "wmv1", "rv40", "rv30", "h263", "dvvideo")) {
            list.add(VideoCodecCapability(codec = codec, hardwareAccelerated = false, maxWidth = legacySwCap))
        }

        if (cpuTier != CpuDecodeTier.WEAK) {
            val midCap = if (cpuTier == CpuDecodeTier.STRONG) 3840 else 1920
            list.add(VideoCodecCapability(codec = "wmv3", hardwareAccelerated = false, maxWidth = midCap))
            list.add(VideoCodecCapability(codec = "theora", hardwareAccelerated = false, maxWidth = midCap))
            list.add(
                VideoCodecCapability(
                    codec = "prores",
                    hardwareAccelerated = false,
                    maxWidth = midCap
                )
            )
        }

        return DeviceDecodeCapabilities(videoCodecs = list, cpuTier = cpuTier, hardwareProbed = true)
    }

    private fun probeInternal(context: Context?): DeviceDecodeCapabilities {
        val cpuTier = detectCpuTier(context)
        val hardwareDecoders = queryHardwareVideoDecoders()
        return buildCapabilities(
            hardwareDecoders = hardwareDecoders,
            cpuTier = cpuTier,
            hardwareProbed = hardwareDecoders.isNotEmpty()
        )
    }

    internal fun classifyCpuTier(
        is64Bit: Boolean,
        isLowRam: Boolean,
        totalRamBytes: Long,
        cpuCores: Int,
        mediaPerformanceClass: Int
    ): CpuDecodeTier {
        if (!is64Bit || isLowRam || cpuCores <= 4 || (totalRamBytes in 1L..LOW_RAM_BYTES)) {
            return CpuDecodeTier.WEAK
        }
        if (cpuCores >= 8 && (totalRamBytes > MID_RAM_BYTES || mediaPerformanceClass >= Build.VERSION_CODES.TIRAMISU)) {
            return CpuDecodeTier.STRONG
        }
        return CpuDecodeTier.STANDARD
    }

    private fun detectCpuTier(context: Context?): CpuDecodeTier {
        val cpuCores = Runtime.getRuntime().availableProcessors()
        val is64Bit = runCatching { Build.SUPPORTED_64_BIT_ABIS?.isNotEmpty() == true }.getOrDefault(true)
        var isLowRam = false
        var totalRamBytes = 0L
        if (context != null) {
            runCatching {
                val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
                if (am != null) {
                    isLowRam = am.isLowRamDevice
                    val memInfo = ActivityManager.MemoryInfo()
                    am.getMemoryInfo(memInfo)
                    totalRamBytes = memInfo.totalMem
                }
            }
        }
        val mediaPerfClass = runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) Build.VERSION.MEDIA_PERFORMANCE_CLASS else 0
        }.getOrDefault(0)
        return classifyCpuTier(
            is64Bit = is64Bit,
            isLowRam = isLowRam,
            totalRamBytes = totalRamBytes,
            cpuCores = cpuCores,
            mediaPerformanceClass = mediaPerfClass
        )
    }

    private fun queryHardwareVideoDecoders(): Map<String, HardwareCodecInfo> {
        return runCatching {
            val result = mutableMapOf<String, HardwareCodecInfo>()
            val codecInfos = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos ?: return emptyMap()
            for (info in codecInfos) {
                if (info.isEncoder || !isHardwareVideoCodec(info)) continue
                for (type in info.supportedTypes) {
                    val mime = type.lowercase()
                    val serverCodec = MIME_TO_SERVER_CODEC[mime] ?: continue
                    val capabilities = runCatching { info.getCapabilitiesForType(type) }.getOrNull()
                    val videoCaps = capabilities?.videoCapabilities
                    val maxWidth = videoCaps?.let { caps ->
                        val w = caps.supportedWidths?.upper ?: 0
                        val h = caps.supportedHeights?.upper ?: 0
                        maxOf(w, h).takeIf { it >= 1280 }
                    }
                    val supports10Bit = hasTenBitProfile(serverCodec, capabilities)
                    val existing = result[serverCodec]
                    if (existing == null) {
                        result[serverCodec] = HardwareCodecInfo(maxWidth = maxWidth, supports10Bit = supports10Bit)
                    } else {
                        val mergedMax = when {
                            existing.maxWidth == null -> maxWidth
                            maxWidth == null -> existing.maxWidth
                            else -> maxOf(existing.maxWidth, maxWidth)
                        }
                        result[serverCodec] = HardwareCodecInfo(
                            maxWidth = mergedMax,
                            supports10Bit = existing.supports10Bit || supports10Bit
                        )
                    }
                }
            }
            result
        }.getOrDefault(emptyMap())
    }

    private fun hasTenBitProfile(serverCodec: String, capabilities: MediaCodecInfo.CodecCapabilities?): Boolean {
        val levels = capabilities?.profileLevels ?: return false
        val api29 = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
        return when (serverCodec) {
            "hevc" -> levels.any {
                it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10 ||
                    it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10HDR10 ||
                    (api29 && it.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10HDR10Plus)
            }
            "vp9" -> levels.any {
                it.profile == MediaCodecInfo.CodecProfileLevel.VP9Profile2 ||
                    it.profile == MediaCodecInfo.CodecProfileLevel.VP9Profile2HDR ||
                    (api29 && it.profile == MediaCodecInfo.CodecProfileLevel.VP9Profile2HDR10Plus)
            }
            "av1" -> api29 && levels.any {
                it.profile == MediaCodecInfo.CodecProfileLevel.AV1ProfileMain10 ||
                    it.profile == MediaCodecInfo.CodecProfileLevel.AV1ProfileMain10HDR10 ||
                    it.profile == MediaCodecInfo.CodecProfileLevel.AV1ProfileMain10HDR10Plus
            }
            else -> false
        }
    }

    private fun isHardwareVideoCodec(info: MediaCodecInfo): Boolean {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            return info.isHardwareAccelerated && !info.isSoftwareOnly
        }
        val name = info.name.lowercase()
        if (SOFTWARE_CODEC_NAME_PREFIXES.any { name.startsWith(it) }) return false
        return !name.contains(".sw.")
    }
}
