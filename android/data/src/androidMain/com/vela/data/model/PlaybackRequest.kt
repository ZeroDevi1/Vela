package com.vela.data.model

import android.content.Context
import android.net.Uri
import com.vela.data.R
import com.vela.data.network.tokenQueryParameter
import com.vela.data.repository.PlaybackDeviceProfileFactory
import com.vela.data.network.ServerType
import com.vela.data.util.buildServerUrl
import com.vela.data.util.getServerUrl
import com.vela.data.util.removeQueryParameter

private val API_KEY_QUERY_PARAMS = listOf("ApiKey", "api_key")

data class PlaybackRequest(
    val url: String,
    val requestHeaders: Map<String, String> = emptyMap()
) {
    fun authorizeRelatedUrl(relatedUrl: String): String {
        if (Uri.parse(relatedUrl).getQueryParameter("Token") != null) return relatedUrl
        val apiKey = relatedUrl.apiKey() ?: url.apiKey() ?: tokenFromHeaders() ?: return relatedUrl
        val authHeader = requestHeaders["Authorization"] ?: requestHeaders["X-Emby-Authorization"]
        val parameter = when {
            authHeader?.startsWith("Emby ", ignoreCase = true) == true -> ServerType.EMBY.tokenQueryParameter
            authHeader?.startsWith("MediaBrowser ", ignoreCase = true) == true -> ServerType.JELLYFIN.tokenQueryParameter
            Uri.parse(url).getQueryParameter("api_key") != null -> "api_key"
            else -> "ApiKey"
        }
        return Uri.parse(relatedUrl.withoutApiKey()).buildUpon()
            .appendQueryParameter(parameter, apiKey)
            .build()
            .toString()
    }

    private fun tokenFromHeaders(): String? {
        val authHeader = requestHeaders["Authorization"]
            ?: requestHeaders["X-Emby-Authorization"]
            ?: return null
        return when {
            authHeader.contains("Token=\"", ignoreCase = true) ->
                authHeader.substringAfter("Token=\"").substringBefore("\"")
            authHeader.contains("Token ", ignoreCase = true) ->
                authHeader.substringAfter("Token ").trim()
            else -> null
        }?.takeIf { it.isNotBlank() }
    }
}

private fun String.apiKey(): String? {
    return API_KEY_QUERY_PARAMS.firstNotNullOfOrNull { name ->
        Uri.parse(this).getQueryParameter(name)?.takeIf { it.isNotBlank() }
    }
}

private fun String.withoutApiKey(): String =
    API_KEY_QUERY_PARAMS.fold(this) { url, name -> removeQueryParameter(url, name) }

internal data class PlaybackAuthContext(
    val serverUrl: String,
    val serverType: ServerType?,
    val accessToken: String?,
    val deviceId: String,
    val clientVersion: String
)

internal data class PlaybackStreamOptions(
    val maxStreamingBitrate: Int? = null,
    val maxStreamingHeight: Int? = null,
    val audioStreamIndex: Int? = null,
    val subtitleStreamIndex: Int? = null,
    val audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
    val includeAccessToken: Boolean = false,
    val preferStrmOriginalPath: Boolean = true,
    val mediaSourceId: String? = null,
    val forceTranscode: Boolean = false
)

internal object PlaybackUrlBuilder {
    fun playbackInfoUrls(
        serverUrl: String,
        playbackInfo: PlaybackInfoResponse
    ): PlaybackInfoResponse {
        return playbackInfo.copy(
            mediaSources = playbackInfo.mediaSources?.map { mediaSource ->
                mediaSource.copy(
                    transcodingUrl = getServerUrl(
                        baseUrl = serverUrl,
                        url = mediaSource.transcodingUrl
                    ) ?: mediaSource.transcodingUrl,
                    mediaStreams = mediaSource.mediaStreams?.map { mediaStream ->
                        mediaStream.copy(
                            deliveryUrl = resolvePlaybackUrl(
                                serverUrl = serverUrl,
                                url = mediaStream.deliveryUrl
                            ),
                            path = finalUrl(
                                baseUrl = serverUrl,
                                url = mediaStream.path
                            )
                        )
                    },
                    mediaAttachments = mediaSource.mediaAttachments?.map { mediaAttachment ->
                        mediaAttachment.copy(
                            deliveryUrl = resolvePlaybackUrl(
                                serverUrl = serverUrl,
                                url = mediaAttachment.deliveryUrl
                            )
                        )
                    }
                )
            }
        )
    }

    fun createLocalPlaybackRequest(
        context: Context,
        authContext: PlaybackAuthContext,
        itemId: String,
        playbackInfo: PlaybackInfoResponse,
        options: PlaybackStreamOptions
    ): Result<PlaybackRequest> {
        strmOriginalPlaybackRequest(playbackInfo, options)?.let { return Result.success(it) }
        val selectedMediaSource = playbackInfo.selectedMediaSource(options.mediaSourceId)
        return buildStreamingUrl(
            context = context,
            authContext = authContext,
            itemId = itemId,
            playbackInfo = playbackInfo,
            options = options
        ).mapCatching { streamingUrl ->
            PlaybackRequest(
                url = streamingUrl,
                requestHeaders = buildDirectPlaybackRequestHeaders(
                    authContext = authContext,
                    mediaSource = selectedMediaSource,
                    includeAccessToken = options.includeAccessToken
                )
            )
        }
    }

    fun createCastStreamingUrl(
        context: Context,
        authContext: PlaybackAuthContext,
        itemId: String,
        playbackInfo: PlaybackInfoResponse,
        options: PlaybackStreamOptions
    ): Result<String> {
        strmOriginalPlaybackRequest(playbackInfo, options)?.let { request ->
            return Result.success(request.url)
        }
        return buildStreamingUrl(
            context = context,
            authContext = authContext,
            itemId = itemId,
            playbackInfo = playbackInfo,
            options = options.copy(includeAccessToken = true)
        )
    }


    private fun strmOriginalPlaybackRequest(
        playbackInfo: PlaybackInfoResponse,
        options: PlaybackStreamOptions
    ): PlaybackRequest? {
        if (!options.preferStrmOriginalPath || options.forceTranscode) return null
        val mediaSource = playbackInfo.selectedMediaSource(options.mediaSourceId) ?: return null
        // BDMV / VIDEO_TS 目录类原盘不能直连原始路径，仅单文件 ISO 放行给上层本地 Range 代理拆包。
        if (mediaSource.isDiscImage() && !mediaSource.isIsoImage()) return null
        val originalUrl = mediaSource.strmOriginalPlaybackUrl() ?: return null
        return PlaybackRequest(
            url = originalUrl,
            requestHeaders = strmPlaybackHeaders(mediaSource)
        )
    }

    private fun strmPlaybackHeaders(mediaSource: MediaSource): Map<String, String> {
        val headers = mediaSource.requiredHttpHeaders.orEmpty().toMutableMap()
        if (headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
            headers["User-Agent"] = STRM_PLAYBACK_USER_AGENT
        }
        return headers
    }

    private fun buildDirectPlaybackRequestHeaders(
        authContext: PlaybackAuthContext,
        mediaSource: MediaSource?,
        includeAccessToken: Boolean
    ): Map<String, String> {
        val headers = linkedMapOf<String, String>()
        mediaSource?.requiredHttpHeaders.orEmpty().forEach { (key, value) ->
            headers[key] = value
        }
        if (!includeAccessToken) {
            headers.putAll(buildPlaybackRequestHeaders(authContext))
        }
        // 为所有直放流统一 User-Agent，确保 ExoPlayer、MPV、磁盘缓存探测与下一集预取共用同一服务端 302 缓存。
        if (headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
            headers["User-Agent"] = STRM_PLAYBACK_USER_AGENT
        }
        return headers
    }

    private fun buildPlaybackRequestHeaders(authContext: PlaybackAuthContext): Map<String, String> {
        if (authContext.accessToken.isNullOrBlank()) {
            return emptyMap()
        }

        val authHeader = AuthHeaderDto.fromServerType(
            serverType = authContext.serverType,
            deviceId = authContext.deviceId,
            version = authContext.clientVersion,
            accessToken = authContext.accessToken
        ).asHeaderValue()

        return mapOf(
            "Authorization" to authHeader,
            "X-Emby-Authorization" to authHeader
        )
    }

    private fun buildStreamingUrl(
        context: Context,
        authContext: PlaybackAuthContext,
        itemId: String,
        playbackInfo: PlaybackInfoResponse,
        options: PlaybackStreamOptions
    ): Result<String> {
        return try {
            val mediaSource = playbackInfo.selectedMediaSource(options.mediaSourceId)
                ?: return Result.failure(Exception(context.getString(R.string.data_error_no_media_source_available)))
            val normalizedAudioStreamIndex = options.audioStreamIndex?.takeIf { it >= 0 }
            val normalizedSubtitleStreamIndex = normalizeSubtitleStreamIndex(options.subtitleStreamIndex)
            val selectedAudioStream = getSelectedAudioStream(
                mediaSource = mediaSource,
                requestedAudioStreamIndex = normalizedAudioStreamIndex
            )
            val hasQualityCap = (options.maxStreamingBitrate ?: 0) > 0 || (options.maxStreamingHeight ?: 0) > 0
            val needsAudioTranscoding = needsAudioTranscode(
                audioTranscodeMode = options.audioTranscodeMode,
                selectedAudioStream = selectedAudioStream
            )

            val mustUseServerTranscode = options.forceTranscode ||
                (mediaSource.isDiscImage() && !mediaSource.isIsoImage())
            val primaryVideoStream = mediaSource.mediaStreams
                ?.firstOrNull { it.type.equals("Video", ignoreCase = true) }
            // 原画且无需音频转码时，若只是码率上限挡住了本可直放的源，且实测本机 CPU/GPU 能解码该编码与分辨率，改为直放原始流；
            // 用户选了画质上限则尊重服务端转码。
            val bypassBitrateOnlyTranscode = !mustUseServerTranscode &&
                !hasQualityCap &&
                !needsAudioTranscoding &&
                mediaSource.hasBitrateTranscodeReason() &&
                PlaybackDeviceProfileFactory.supportsVideoDirectPlay(
                    container = mediaSource.container,
                    videoCodec = primaryVideoStream?.codec,
                    audioCodec = selectedAudioStream?.codec,
                    videoWidth = primaryVideoStream?.width,
                    capabilities = com.vela.data.repository.DeviceDecodeCapabilityProbe.probe(context)
                )
            val serverTranscodingUrl = !mediaSource.transcodingUrl.isNullOrBlank() &&
                !bypassBitrateOnlyTranscode &&
                (
                    mustUseServerTranscode ||
                        needsAudioTranscoding ||
                        (mediaSource.supportsDirectPlay != true &&
                            mediaSource.supportsDirectStream != true)
                )
            if (serverTranscodingUrl) {
                val resolvedTranscodingUrl = getServerUrl(
                    baseUrl = authContext.serverUrl,
                    url = mediaSource.transcodingUrl
                )
                if (!resolvedTranscodingUrl.isNullOrBlank()) {
                    val selectedTranscodingUrl = if (authContext.serverType == ServerType.JELLYFIN) {
                        resolvedTranscodingUrl
                    } else {
                        applyTranscodingSelectionOverrides(
                            streamingUrl = resolvedTranscodingUrl,
                            audioStreamIndex = normalizedAudioStreamIndex,
                            audioTranscodeMode = options.audioTranscodeMode,
                            sourceVideoBitrate = mediaSource.bitrate,
                            preserveOriginalVideo = !hasQualityCap && needsAudioTranscoding
                        )
                    }
                    return Result.success(
                        appendToken(
                            url = selectedTranscodingUrl,
                            authContext = authContext,
                            options = options
                        )
                    )
                }
            }

            val useStaticStream = mediaSource.supportsDirectPlay == true ||
                mediaSource.isStrmSource() ||
                bypassBitrateOnlyTranscode
            val streamQueryParams = mutableListOf<Pair<String, String?>>()
            streamQueryParams.add("mediaSourceId" to mediaSource.id)
            if (!useStaticStream) {
                // static=true 必须返回原容器，由本地播放器选轨；服务端选轨参数可能剥离内嵌 ASS。
                normalizedAudioStreamIndex?.let { streamQueryParams.add("audioStreamIndex" to it.toString()) }
                normalizeSubtitleStreamIndex(options.subtitleStreamIndex)?.let {
                    streamQueryParams.add("subtitleStreamIndex" to it.toString())
                }
            }
            streamQueryParams.add("PlaySessionId" to playbackInfo.playSessionId)
            streamQueryParams.add("DeviceId" to authContext.deviceId)
            if (options.includeAccessToken) {
                authContext.accessToken?.takeIf { it.isNotBlank() }?.let { accessToken ->
                    streamQueryParams.add(authContext.serverType.tokenQueryParameter to accessToken)
                }
            }

            if (mediaSource.shouldUseOriginalContainerDownload()) {
                // 原文件端点保留所有内嵌轨、字体附件和 PTS；Videos/stream 可能按服务端字幕策略剥离 ASS。
                // 115/FUSE 等挂载盘 Download 会失败，仍走 stream。
                val originalContainerUrl = buildServerUrl(
                    baseUrl = authContext.serverUrl,
                    encodedPath = "Items/$itemId/Download"
                )
                return Result.success(appendToken(originalContainerUrl, authContext, options))
            }

            val streamingUrl = buildStreamUrl(
                serverUrl = authContext.serverUrl,
                itemId = itemId,
                queryParams = streamQueryParams,
                useStaticStream = useStaticStream
            )

            Result.success(streamingUrl)
        } catch (error: Exception) {
            Result.failure(error)
        }
    }

    private fun normalizeSubtitleStreamIndex(subtitleStreamIndex: Int?): Int? {
        return subtitleStreamIndex?.takeIf { it >= 0 }
    }

    private fun resolvePlaybackUrl(
        serverUrl: String,
        url: String?
    ): String? {
        return finalUrl(serverUrl, url)?.let { parsedUrl ->
            parsedUrl.withoutApiKey()
        }
    }

    private fun finalUrl(baseUrl: String, url: String?): String? {
        return getServerUrl(baseUrl = baseUrl, url = url) ?: url
    }

    private fun appendToken(
        url: String,
        authContext: PlaybackAuthContext,
        options: PlaybackStreamOptions
    ): String {
        val cleanUrl = url.withoutApiKey()
        if (!options.includeAccessToken) return cleanUrl
        val apiKey = authContext.accessToken?.takeIf { it.isNotBlank() } ?: return cleanUrl
        return Uri.parse(cleanUrl).buildUpon()
            .appendQueryParameter(authContext.serverType.tokenQueryParameter, apiKey)
            .build()
            .toString()
    }

    private fun buildStreamUrl(
        serverUrl: String,
        itemId: String,
        queryParams: List<Pair<String, String?>>,
        useStaticStream: Boolean
    ): String {
        val finalQueryParams = if (useStaticStream) {
            buildList {
                add("static" to "true")
                addAll(queryParams)
            }
        } else {
            queryParams
        }
        return buildServerUrl(
            baseUrl = serverUrl,
            encodedPath = "Videos/$itemId/stream",
            queryParams = finalQueryParams
        )
    }

    private fun getSelectedAudioStream(
        mediaSource: MediaSource,
        requestedAudioStreamIndex: Int?
    ): MediaStream? {
        val audioStreams = mediaSource.mediaStreams
            ?.filter { stream -> stream.type.equals("Audio", ignoreCase = true) }
            .orEmpty()
        if (audioStreams.isEmpty()) {
            return null
        }

        val targetIndex = requestedAudioStreamIndex
            ?: mediaSource.defaultAudioStreamIndex
            ?: audioStreams.firstOrNull { it.isDefault == true }?.index

        return audioStreams.firstOrNull { stream -> stream.index == targetIndex }
            ?: audioStreams.first()
    }

    private fun needsAudioTranscode(
        audioTranscodeMode: AudioTranscodeMode,
        selectedAudioStream: MediaStream?
    ): Boolean {
        val codec = selectedAudioStream?.codec?.lowercase()
        return when (audioTranscodeMode) {
            AudioTranscodeMode.STEREO -> {
                val channels = selectedAudioStream?.channels ?: 2
                channels > 2 || codec !in setOf("aac", "mp3", "opus", "vorbis", "pcm")
            }
            AudioTranscodeMode.SURROUND_5_1 -> codec != "eac3"
            else -> false
        }
    }

    private fun applyTranscodingSelectionOverrides(
        streamingUrl: String,
        audioStreamIndex: Int?,
        audioTranscodeMode: AudioTranscodeMode = AudioTranscodeMode.AUTO,
        sourceVideoBitrate: Int? = null,
        preserveOriginalVideo: Boolean = false
    ): String {
        val sourceUri = Uri.parse(streamingUrl)
        val builder = sourceUri.buildUpon().clearQuery()
        val overrideParams = linkedMapOf<String, String>()

        audioStreamIndex?.let {
            overrideParams["AudioStreamIndex"] = it.toString()
        }

        if (preserveOriginalVideo) {
            overrideParams["allowVideoStreamCopy"] = "true"
            overrideParams["allowAudioStreamCopy"] = "false"
            sourceVideoBitrate?.takeIf { it > 0 }?.let { bitrate ->
                overrideParams["VideoBitrate"] = bitrate.toString()
            }
            when (audioTranscodeMode) {
                AudioTranscodeMode.STEREO -> {
                    overrideParams["AudioCodec"] = "aac"
                    overrideParams["TranscodingMaxAudioChannels"] = "2"
                }
                AudioTranscodeMode.SURROUND_5_1 -> {
                    overrideParams["AudioCodec"] = "eac3"
                    overrideParams["TranscodingMaxAudioChannels"] = "6"
                }
                else -> Unit
            }
        } else if (audioTranscodeMode == AudioTranscodeMode.PASSTHROUGH) {
            overrideParams["allowAudioStreamCopy"] = "true"
        }

        sourceUri.queryParameterNames
            .filterNot { queryName ->
                overrideParams.keys.any { key ->
                    queryName.equals(key, ignoreCase = true)
                }
            }
            .forEach { queryName ->
                sourceUri.getQueryParameters(queryName).forEach { queryValue ->
                    builder.appendQueryParameter(queryName, queryValue)
                }
            }

        overrideParams.forEach { (key, value) ->
            builder.appendQueryParameter(key, value)
        }

        return builder.build().toString()
    }
}
