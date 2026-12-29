package com.vela.app.ui.screens.player

import android.graphics.Bitmap
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaDataSource
import android.media.MediaExtractor
import android.media.MediaFormat
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.util.Log
import androidx.media3.common.util.UnstableApi
import java.util.Locale
import java.util.concurrent.FutureTask
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

/**
 * 为进度预览保持一条独立的硬解抽帧管线。
 *
 * 抽帧器打开一次后就留着。每次定位到离目标最近的关键帧：调用方已缓存这张关键帧时不解码，
 * 只报告关键帧时间；落在上一张已解出的关键帧上时复用上一张图；其余情况才解这一帧。解码器按“原 MIME 硬解 → 杜比视界退回 HEVC/AVC 基础层 → 软解”
 * 依次回退，保证没有对应硬解时仍能出图。解码器输出直接渲染到 [ScrubFrameRenderer] 的 Surface，
 * 在 GPU 上缩到预览尺寸，不把整帧映射回 CPU。直链通过播放器的缓存数据源读取，
 * 已缓冲的区间不再走网络。
 */
@UnstableApi
internal class ScrubFrameGrabber {
    private val alive = AtomicBoolean(true)
    private val activeGeneration = AtomicLong(0L)
    @Volatile
    private var currentRequestGeneration: Long = 0L
    private val thread = HandlerThread("vela-scrub-frame").apply { start() }
    private val handler = Handler(thread.looper)

    /** 当前已打开的片源标识。换片时清空。 */
    private var sourceKey: String? = null
    /** 当前片源明确无法提取关键帧（无视频轨、无可用索引等），同片源内不再反复探测。 */
    @Volatile
    private var unsupportedSource = false
    private var extractor: MediaExtractor? = null
    /** MKV / WebM 使用纯 JVM 的 Media3 抽取器，避开系统 libmkvextractor.so 死循环。 */
    private var matroskaReader: MatroskaKeyframeReader? = null
    /** 直链场景下交给解复用器的数据源。本地文件时为 null。 */
    private var dataSource: MediaDataSource? = null
    /** 已选中的视频轨序号。没有选中时为 -1。 */
    private var videoTrack = -1
    private var codec: MediaCodec? = null
    /** 解码器对应的 MIME。换轨时重建解码器。 */
    private var codecMime: String? = null
    /** 解码器输出画面的宽高，单位像素。来自轨道格式。 */
    private var frameWidth = 0
    private var frameHeight = 0
    /** 容器里的画面旋转，单位度。0、90、180、270。Surface 输出时只用来算预览宽高。 */
    private var rotationDegrees = 0
    /** 上一张已经解出的同步样本时间，单位微秒。未解出时为负。 */
    private var lastSyncUs = NO_SYNC
    private var lastBitmap: Bitmap? = null
    /** 所有候选解码器都建不起来时，这一路片源不再重复尝试。 */
    @Volatile
    private var decoderUnavailable = false
    /** 当前解码器是否为软解；软解单帧更慢，需要更长的出图预算。 */
    private var softwareDecoder = false
    /** GPU 缩图器仅在抽帧线程创建和销毁。 */
    private var renderer: ScrubFrameRenderer? = null
    /** EGL 建不起来时不再重试。 */
    @Volatile
    private var rendererUnavailable = false

    /** 当前片源已被证实无法抽帧（用于通知界面收起空占位槽，避免长期灰框）。 */
    val isSourceUnsupported: Boolean
        get() = unsupportedSource || decoderUnavailable || rendererUnavailable
    // 用户停止拖动后保留索引和小图，空闲时归还第二路硬解、输出 Surface 和 EGL 资源。
    private val releaseIdleDecoder = Runnable {
        releaseCodec()
        renderer?.release()
        renderer = null
    }

    /**
     * 取离目标时间最近的关键帧预览。
     *
     * 同一张关键帧会复制一张小图返回，调用方可以自己缓存或回收。
     *
     * @param source 播放地址和请求头
     * @param positionMs 目标位置，单位毫秒
     * @param maxEdgePx 预览长边上限，单位像素
     * @param isKnownKeyframe 在抽帧线程上调用，参数为关键帧时间（毫秒）；返回 true 时不解码，
     *   结果的 [ScrubFrame.bitmap] 为 null
     * @return 关键帧时间与预览位图；片源打不开、定位失败或这一帧解不出来时为 null
     */
    /** 通知正在进行中的旧抽帧请求尽快让位（例如用户继续拖动进度条）。 */
    fun preempt() {
        activeGeneration.incrementAndGet()
    }

    fun frameAt(
        source: ScrubPreviewSource,
        positionMs: Long,
        maxEdgePx: Int,
        isKnownKeyframe: (Long) -> Boolean = { false }
    ): ScrubFrame? {
        if (!alive.get()) return null
        val gen = activeGeneration.incrementAndGet()
        val task = FutureTask {
            if (activeGeneration.get() != gen) return@FutureTask null
            currentRequestGeneration = gen
            handler.removeCallbacks(releaseIdleDecoder)
            try {
                grab(source, positionMs, maxEdgePx, isKnownKeyframe, gen)
            } finally {
                if (alive.get() && renderer != null) {
                    handler.postDelayed(releaseIdleDecoder, DECODER_IDLE_MS)
                }
            }
        }
        if (!handler.post(task)) return null
        val waitMs = if (source.uri.scheme?.lowercase(Locale.ROOT) in REMOTE_SCHEMES) {
            GRAB_WAIT_REMOTE_MS
        } else {
            GRAB_WAIT_LOCAL_MS
        }
        return runCatching { task.get(waitMs, TimeUnit.MILLISECONDS) }.getOrNull()
    }

    /**
     * 关闭抽帧线程。调用后不能再取帧。
     */
    fun release() {
        if (!alive.compareAndSet(true, false)) return
        handler.removeCallbacks(releaseIdleDecoder)
        handler.post {
            closeSource()
            renderer?.release()
            renderer = null
        }
        thread.quitSafely()
    }

    private fun grab(
        source: ScrubPreviewSource,
        positionMs: Long,
        maxEdgePx: Int,
        isKnownKeyframe: (Long) -> Boolean,
        generation: Long
    ): ScrubFrame? {
        if (!alive.get() || activeGeneration.get() != generation) return null
        if (!ensureSource(source, generation)) return null
        if (activeGeneration.get() != generation) return null
        val mkv = matroskaReader
        if (mkv != null) {
            return grabMatroska(mkv, positionMs, maxEdgePx, isKnownKeyframe, generation)
        }
        val extractor = extractor ?: return null
        val timeUs = positionMs.coerceAtLeast(0L) * 1_000L
        // 取前后最近的关键帧而不是前一张：长 GOP 片源上前一张可能落后目标近 10 秒，最近的平均误差减半。
        try {
            extractor.seekTo(timeUs, MediaExtractor.SEEK_TO_CLOSEST_SYNC)
        } catch (_: Exception) {
            return null
        }
        if (activeGeneration.get() != generation) return null
        val syncUs = extractor.sampleTime
        if (syncUs < 0L) return null
        val keyframeMs = syncUs / 1_000L
        if (isKnownKeyframe(keyframeMs)) return ScrubFrame(null, keyframeMs)
        if (shouldReuseScrubSync(lastSyncUs, syncUs)) {
            return lastBitmap?.takeIf { !it.isRecycled }?.safeCopy()?.let { ScrubFrame(it, keyframeMs) }
        }
        if (decoderUnavailable) return null
        val renderer = ensureRenderer() ?: return null
        val codec = ensureCodec(extractor, renderer) ?: return null
        val budgetNs = if (softwareDecoder) SOFTWARE_DECODE_BUDGET_NS else DECODE_BUDGET_NS
        val bitmap = decodeKeyframe(extractor, codec, renderer, maxEdgePx, budgetNs) ?: run {
            releaseCodec()
            return null
        }
        lastSyncUs = syncUs
        lastBitmap?.takeIf { !it.isRecycled }?.recycle()
        lastBitmap = bitmap
        return bitmap.safeCopy()?.let { ScrubFrame(it, keyframeMs) }
    }

    private fun grabMatroska(
        mkv: MatroskaKeyframeReader,
        positionMs: Long,
        maxEdgePx: Int,
        isKnownKeyframe: (Long) -> Boolean,
        generation: Long
    ): ScrubFrame? {
        val timeUs = positionMs.coerceAtLeast(0L) * 1_000L
        val sample = mkv.readClosestKeyframe(
            positionUs = timeUs,
            shouldCancel = { !alive.get() || activeGeneration.get() != generation },
            isKnownKeyframe = isKnownKeyframe
        ) ?: return null
        if (activeGeneration.get() != generation) return null
        val syncUs = sample.timeUs
        if (syncUs < 0L) return null
        val keyframeMs = syncUs / 1_000L
        if (sample.data.isEmpty() || isKnownKeyframe(keyframeMs)) {
            return ScrubFrame(null, keyframeMs)
        }
        if (shouldReuseScrubSync(lastSyncUs, syncUs)) {
            return lastBitmap?.takeIf { !it.isRecycled }?.safeCopy()?.let { ScrubFrame(it, keyframeMs) }
        }
        if (decoderUnavailable) return null
        val format = mkv.mediaFormat ?: return null
        val renderer = ensureRenderer() ?: return null
        val codec = ensureCodecForFormat(format, renderer) { mkv.mediaFormat ?: format } ?: return null
        val budgetNs = if (softwareDecoder) SOFTWARE_DECODE_BUDGET_NS else DECODE_BUDGET_NS
        val bitmap = decodeRawKeyframe(sample.data, syncUs, codec, renderer, maxEdgePx, budgetNs) ?: run {
            releaseCodec()
            return null
        }
        lastSyncUs = syncUs
        lastBitmap?.takeIf { !it.isRecycled }?.recycle()
        lastBitmap = bitmap
        return bitmap.safeCopy()?.let { ScrubFrame(it, keyframeMs) }
    }

    /**
     * 打开片源并选中第一条视频轨。已经打开同一地址时什么都不做。
     *
     * 直链优先走播放器缓存数据源；MKV/WebM 走纯 JVM 的 Media3 [MatroskaKeyframeReader]，
     * 其余容器走系统 [MediaExtractor]。
     */
    private fun ensureSource(source: ScrubPreviewSource, generation: Long): Boolean {
        val key = source.uri.toString()
        if (key == sourceKey) {
            if (unsupportedSource) return false
            if (extractor != null || matroskaReader != null) return true
        }
        closeSource()
        val shouldCancel = { !alive.get() || activeGeneration.get() != generation }
        val cached = source.dataSourceFactory
            ?.takeIf { source.uri.scheme?.lowercase(Locale.ROOT) in REMOTE_SCHEMES }
            ?.let {
                ScrubMediaDataSource(
                    factory = it,
                    uri = source.uri,
                    cacheKey = source.cacheKey,
                    shouldCancel = { !alive.get() || activeGeneration.get() != currentRequestGeneration }
                )
            }
        val knownMatroska = isMatroskaSource(source.uri, source.container, source.mimeType)
        val detectedMatroska = knownMatroska || if (cached != null) {
            runCatching { cached.isMatroskaHeader() }.getOrDefault(false)
        } else {
            isLocalMatroskaHeader(source.context, source.uri)
        }

        if (detectedMatroska) {
            val randomAccess = if (cached != null) {
                MatroskaKeyframeReader.fromMediaDataSource(cached)
            } else {
                MatroskaKeyframeReader.fromLocalUri(source.context, source.uri)
            }
            if (randomAccess == null) {
                cached?.runCatching { close() }
                sourceKey = key
                unsupportedSource = true
                return false
            }
            val reader = MatroskaKeyframeReader(randomAccess)
            val ready = reader.initialize(shouldCancel)
            if (shouldCancel()) {
                reader.close()
                return false
            }
            if (!ready) {
                reader.close()
                sourceKey = key
                unsupportedSource = true
                Log.i(TAG, "scrub matroska reader unsupported or missing Cues index")
                return false
            }
            matroskaReader = reader
            dataSource = cached
            sourceKey = key
            decoderUnavailable = false
            return true
        }

        var opened: MediaExtractor? = null
        try {
            if (cached != null) {
                val created = MediaExtractor()
                opened = created
                created.setDataSource(cached)
            } else {
                val created = MediaExtractor()
                opened = created
                val headers = source.requestHeaders.takeIf { it.isNotEmpty() }
                created.setDataSource(source.context, source.uri, headers)
            }
        } catch (error: Exception) {
            Log.w(TAG, "scrub extractor open failed: ${error.javaClass.simpleName}")
            opened?.release()
            cached?.runCatching { close() }
            return false
        }
        val ready = opened ?: return false
        val track = selectVideoTrack(ready)
        if (track < 0) {
            ready.release()
            cached?.runCatching { close() }
            sourceKey = key
            unsupportedSource = true
            return false
        }
        ready.selectTrack(track)
        extractor = ready
        dataSource = cached
        videoTrack = track
        sourceKey = key
        decoderUnavailable = false
        return true
    }

    /**
     * 建立 GPU 缩图器。失败一次后不再尝试。
     *
     * @return 可用的缩图器；EGL 不可用时为 null
     */
    private fun ensureRenderer(): ScrubFrameRenderer? {
        renderer?.let { return it }
        if (rendererUnavailable) return null
        return try {
            ScrubFrameRenderer().also { renderer = it }
        } catch (error: Exception) {
            Log.w(TAG, "scrub renderer init failed: ${error.message}")
            rendererUnavailable = true
            null
        }
    }

    /**
     * 按当前视频轨建立硬解码器，输出到缩图器的 Surface。
     *
     * 直接沿用轨道格式 configure，保留色彩标准、范围和 HDR 元数据，
     * 让 Surface 上的画面按正确的色彩空间采样。
     *
     * @param extractor 已经选中视频轨的解复用器
     * @param renderer 提供输出 Surface 的缩图器
     * @return 可复用的解码器；这一轨没有硬解时为 null
     */
    private fun ensureCodec(extractor: MediaExtractor, renderer: ScrubFrameRenderer): MediaCodec? {
        val trackIndex = videoTrack.takeIf { it >= 0 } ?: return null
        return ensureCodecForFormat(extractor.getTrackFormat(trackIndex), renderer) {
            extractor.getTrackFormat(trackIndex)
        }
    }

    private fun ensureCodecForFormat(
        baseFormat: MediaFormat,
        renderer: ScrubFrameRenderer,
        cloneFormat: () -> MediaFormat
    ): MediaCodec? {
        val mime = baseFormat.getString(MediaFormat.KEY_MIME) ?: return null
        codec?.takeIf { codecMime == mime }?.let { return it }
        releaseCodec()
        for (candidateMime in decodeMimeCandidates(mime)) {
            // 每次重新取轨道格式：configure 失败后格式里可能被写入解码器私有键。
            val format = cloneFormat().apply {
                setString(MediaFormat.KEY_MIME, candidateMime)
                // 预览是 best-effort，不要按原始 4K 帧率向系统申请实时解码资源。
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) setInteger(MediaFormat.KEY_PRIORITY, 1)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }
            for (info in decoderCandidates(candidateMime)) {
                val created = runCatching { MediaCodec.createByCodecName(info.name) }.getOrNull() ?: continue
                try {
                    created.configure(format, renderer.surface, null, 0)
                    created.start()
                } catch (error: Exception) {
                    Log.w(TAG, "scrub decoder ${info.name} configure failed: ${error.javaClass.simpleName}")
                    created.release()
                    continue
                }
                frameWidth = format.getInteger(MediaFormat.KEY_WIDTH)
                frameHeight = format.getInteger(MediaFormat.KEY_HEIGHT)
                rotationDegrees = format.rotationDegrees()
                softwareDecoder = !info.isHardwareDecoder()
                codec = created
                codecMime = mime
                return created
            }
        }
        Log.w(TAG, "scrub decoder unavailable for $mime")
        decoderUnavailable = true
        return null
    }

    private fun decodeRawKeyframe(
        sampleData: ByteArray,
        sampleTimeUs: Long,
        codec: MediaCodec,
        renderer: ScrubFrameRenderer,
        maxEdgePx: Int,
        budgetNs: Long
    ): Bitmap? {
        val (dstW, dstH) = scrubPreviewSize(frameWidth, frameHeight, rotationDegrees, maxEdgePx) ?: return null
        codec.flush()
        val inputIndex = codec.dequeueInputBuffer(INPUT_WAIT_US)
        if (inputIndex < 0) return null
        val inputBuffer = codec.getInputBuffer(inputIndex) ?: return null
        if (sampleData.size > inputBuffer.capacity()) return null
        inputBuffer.clear()
        inputBuffer.put(sampleData)
        codec.queueInputBuffer(
            inputIndex,
            0,
            sampleData.size,
            sampleTimeUs,
            MediaCodec.BUFFER_FLAG_KEY_FRAME
        )
        val eosIndex = codec.dequeueInputBuffer(INPUT_WAIT_US)
        if (eosIndex >= 0) {
            codec.queueInputBuffer(eosIndex, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
        }
        return drainDecodedBitmap(codec, renderer, dstW, dstH, budgetNs)
    }

    /**
     * 把当前同步样本送进解码器，渲染到 Surface 后缩成预览图。
     *
     * 只送这一张关键帧，再送一个结束标记迫使解码器立刻出图。
     *
     * @param extractor 已经 seek 到同步样本
     * @param codec 已启动的解码器
     * @param renderer 接收解码输出的缩图器
     * @param maxEdgePx 预览长边上限，单位像素
     * @param budgetNs 等待出图的上限，单位纳秒
     * @return 预览位图；超时时为 null
     */
    private fun decodeKeyframe(
        extractor: MediaExtractor,
        codec: MediaCodec,
        renderer: ScrubFrameRenderer,
        maxEdgePx: Int,
        budgetNs: Long
    ): Bitmap? {
        val (dstW, dstH) = scrubPreviewSize(frameWidth, frameHeight, rotationDegrees, maxEdgePx) ?: return null
        codec.flush()
        if (!queueSample(extractor, codec, endOfStream = false)) return null
        if (!queueSample(extractor, codec, endOfStream = true)) return null
        return drainDecodedBitmap(codec, renderer, dstW, dstH, budgetNs)
    }

    private fun drainDecodedBitmap(
        codec: MediaCodec,
        renderer: ScrubFrameRenderer,
        dstW: Int,
        dstH: Int,
        budgetNs: Long
    ): Bitmap? {
        val deadline = System.nanoTime() + budgetNs
        val info = MediaCodec.BufferInfo()
        while (System.nanoTime() < deadline) {
            val output = codec.dequeueOutputBuffer(info, OUTPUT_WAIT_US)
            if (output < 0) continue
            if (info.size <= 0) {
                // 结束标记单独占一个空缓冲，直接归还。
                codec.releaseOutputBuffer(output, false)
                if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) break
                continue
            }
            renderer.beginFrame()
            codec.releaseOutputBuffer(output, true)
            return renderer.render(info.presentationTimeUs, deadline, dstW, dstH)
        }
        return null
    }

    /**
     * 把当前样本或结束标记送进解码器。
     *
     * @param extractor 样本来源。结束标记不读取它
     * @param codec 解码器
     * @param endOfStream 为 true 时送空的结束标记
     * @return 成功排队时为 true
     */
    private fun queueSample(
        extractor: MediaExtractor,
        codec: MediaCodec,
        endOfStream: Boolean
    ): Boolean {
        val index = codec.dequeueInputBuffer(INPUT_WAIT_US)
        if (index < 0) return false
        if (endOfStream) {
            codec.queueInputBuffer(index, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
            return true
        }
        val buffer = codec.getInputBuffer(index) ?: return false
        buffer.clear()
        val size = extractor.readSampleData(buffer, 0)
        if (size < 0) return false
        codec.queueInputBuffer(
            index,
            0,
            size,
            extractor.sampleTime,
            MediaCodec.BUFFER_FLAG_KEY_FRAME
        )
        return true
    }

    /** 释放当前片源占用的解复用器、数据源、解码器和上一张关键帧。 */
    private fun closeSource() {
        releaseCodec()
        extractor?.release()
        extractor = null
        matroskaReader?.close()
        matroskaReader = null
        dataSource?.runCatching { close() }
        dataSource = null
        videoTrack = -1
        sourceKey = null
        unsupportedSource = false
        lastSyncUs = NO_SYNC
        lastBitmap?.takeIf { !it.isRecycled }?.recycle()
        lastBitmap = null
        decoderUnavailable = false
        softwareDecoder = false
        rotationDegrees = 0
        frameWidth = 0
        frameHeight = 0
    }

    /** 停止并释放解码器。 */
    private fun releaseCodec() {
        codec?.let {
            runCatching { it.stop() }
            runCatching { it.release() }
        }
        codec = null
        codecMime = null
    }

    private companion object {
        private const val DECODER_IDLE_MS = 30_000L
        private const val TAG = "ScrubFrameGrabber"
        /** 尚未解出过同步样本。 */
        private const val NO_SYNC = -1L
        /** 等本地抽帧线程返回的上限，避免解码器卡死时拖死预览。单位毫秒。 */
        private const val GRAB_WAIT_LOCAL_MS = 2_500L
        /** 远程 STRM / 直链首次建立 Range 或读 Cues 索引略慢，放宽至 6 秒（仍支持新拖动即时打断）。 */
        private const val GRAB_WAIT_REMOTE_MS = 6_000L
        /** 单次硬解出图的时间预算，包含等 Surface 收到帧。单位纳秒。 */
        private const val DECODE_BUDGET_NS = 400_000_000L
        /** 软解单帧的出图预算，4K HEVC 关键帧软解通常需要数百毫秒。单位纳秒。 */
        private const val SOFTWARE_DECODE_BUDGET_NS = 1_500_000_000L
        /** 等输入缓冲区的时间。单位微秒。 */
        private const val INPUT_WAIT_US = 8_000L
        /** 等一帧输出的时间。单位微秒。 */
        private const val OUTPUT_WAIT_US = 8_000L
        /** 走播放器缓存数据源的地址协议。 */
        private val REMOTE_SCHEMES = setOf("http", "https")

        /**
         * 选择第一条视频轨。
         *
         * @param extractor 已打开的解复用器
         * @return 轨序号；没有视频轨时为 -1
         */
        private fun selectVideoTrack(extractor: MediaExtractor): Int {
            for (index in 0 until extractor.trackCount) {
                val mime = extractor.getTrackFormat(index).getString(MediaFormat.KEY_MIME).orEmpty()
                if (mime.startsWith("video/")) return index
            }
            return -1
        }

        /**
         * 解码时依次尝试的 MIME。
         *
         * 杜比视界轨的基础层是 HEVC（profile 5/7/8）或 AVC（profile 9）；设备没有可用的
         * 非安全杜比视界解码器时，退回基础层解码。profile 5 的基础层颜色不正确，但预览图只
         * 用于定位，仍比没有图好。
         */
        private fun decodeMimeCandidates(mime: String): List<String> = when (mime) {
            MediaFormat.MIMETYPE_VIDEO_DOLBY_VISION -> listOf(
                mime,
                MediaFormat.MIMETYPE_VIDEO_HEVC,
                MediaFormat.MIMETYPE_VIDEO_AVC
            )
            else -> listOf(mime)
        }

        /**
         * 支持该 MIME 的非安全解码器，硬解在前、软解在后。
         *
         * @param mime 视频 MIME
         * @return 候选解码器；没有任何解码器时为空
         */
        private fun decoderCandidates(mime: String): List<MediaCodecInfo> {
            return MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
                .filter { !it.isEncoder && !it.isSecureDecoder() && it.supports(mime) }
                .sortedBy { if (it.isHardwareDecoder()) 0 else 1 }
        }

        /** 这个解码器是不是硬解。API 29 以下用名字排除系统软解。 */
        private fun MediaCodecInfo.isHardwareDecoder(): Boolean {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) return isHardwareAccelerated
            val normalized = name.lowercase()
            return !normalized.startsWith("omx.google.") && !normalized.startsWith("c2.android.")
        }

        /** 安全解码器只服务 DRM 内容，明文片源用它会失败。 */
        private fun MediaCodecInfo.isSecureDecoder(): Boolean {
            return name.lowercase().endsWith(".secure")
        }

        /** 解码器是否支持这种 MIME。 */
        private fun MediaCodecInfo.supports(mime: String): Boolean {
            return supportedTypes.any { it.equals(mime, ignoreCase = true) }
        }

        /** 读取画面旋转。缺失时为 0 度。 */
        private fun MediaFormat.rotationDegrees(): Int {
            if (!containsKey(MediaFormat.KEY_ROTATION)) return 0
            return getInteger(MediaFormat.KEY_ROTATION)
        }
    }
}

/**
 * 一次抽帧的结果。
 *
 * @property bitmap 预览位图；调用方已缓存这张关键帧、抽帧器跳过解码时为 null
 * @property keyframeMs 实际定位到的关键帧时间，单位毫秒
 */
internal class ScrubFrame(val bitmap: Bitmap?, val keyframeMs: Long)

/**
 * 复制一张互不影响回收的预览图。原图已回收时为 null。
 *
 * 预览图不透明，用 RGB_565 让缓存占用减半，便于后台预生成整片的缩略图网格。
 */
private fun Bitmap.safeCopy(): Bitmap? {
    if (isRecycled) return null
    return copy(Bitmap.Config.RGB_565, false)
}
