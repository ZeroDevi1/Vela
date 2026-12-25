package com.vela.player.core

import com.vela.data.model.MediaStream
import java.util.Locale

data class TrackFingerprint(
    val off: Boolean = false,
    val language: String? = null,
    val title: String? = null,
    val codec: String? = null,
    val channels: Int? = null,
    val forced: Boolean = false
) {
    fun serialize(): String {
        if (off) return OFF_TOKEN
        return listOf(
            language.orEmpty(),
            title.orEmpty(),
            codec.orEmpty(),
            channels?.toString().orEmpty(),
            if (forced) "1" else "0"
        ).joinToString(SEPARATOR)
    }

    companion object {
        const val OFF_TOKEN = "off"
        private const val SEPARATOR = "\u001f"

        fun parse(raw: String?): TrackFingerprint? {
            val value = raw?.trim().orEmpty()
            if (value.isEmpty()) return null
            if (value.equals(OFF_TOKEN, ignoreCase = true)) {
                return TrackFingerprint(off = true)
            }
            val parts = value.split(SEPARATOR)
            if (parts.size < 5) return null
            return TrackFingerprint(
                language = parts[0].ifBlank { null },
                title = parts[1].ifBlank { null },
                codec = parts[2].ifBlank { null },
                channels = parts[3].toIntOrNull(),
                forced = parts[4] == "1"
            )
        }
    }
}

object TrackDetails {
    /** 详情页和播放器共用的静音选项标识，不是展示文案。 */
    const val AUDIO_MUTE_OPTION = "\u0000audio-off"

    /** 详情页共用的字幕关闭选项标识，展示时须本地化。 */
    const val SUBTITLE_OFF_OPTION = "Off"

    /** 播放器音轨 id，表示关闭音频输出。 */
    const val AUDIO_OFF_ID = "off"

    /**
     * 构造静音音轨。
     *
     * 返回的轨道不触发重新开播，streamIndex 为 -1，供选择列表和偏好持久化使用。
     */
    fun mutedAudioTrack(): AudioTrackInfo {
        return AudioTrackInfo(
            id = AUDIO_OFF_ID,
            label = "",
            language = null,
            channelCount = 0,
            codec = null,
            playerTrackId = AUDIO_OFF_ID,
            streamIndex = -1,
            requiresPlaybackRestart = false
        )
    }

    /**
     * 判断音轨是不是静音项。
     *
     * @param track 待判断的音轨
     * @return 该轨表示关闭音频时为 true
     */
    fun isMutedAudio(track: AudioTrackInfo): Boolean {
        return track.id == AUDIO_OFF_ID || track.playerTrackId == AUDIO_OFF_ID
    }

    /** 判断字幕轨是不是关闭项。 */
    fun isSubtitleOff(track: SubtitleTrackInfo): Boolean {
        return track.id == AUDIO_OFF_ID || track.streamIndex == -1
    }

    /** 将带换行的轨道选项拆分为主标题与可选副标题。 */
    fun splitOptionLines(option: String): Pair<String, String?> {
        val lines = option.split('\n').map { it.trim() }.filter { it.isNotEmpty() }
        val primary = lines.firstOrNull().orEmpty()
        val secondary = lines.drop(1).joinToString(" · ").takeIf { it.isNotBlank() }
        return primary to secondary
    }

    /** 单行摘要展示：避免 `maxLines = 1` 在 `\n` 处把轨道名称截断。 */
    fun singleLineOption(option: String): String {
        val (primary, secondary) = splitOptionLines(option)
        return if (secondary.isNullOrBlank()) primary else "$primary · $secondary"
    }

    /** 提取外挂字幕路径的文件名（不含目录和扩展名）；非外挂流返回 null。 */
    fun externalFileName(stream: MediaStream): String? {
        return externalFileName(
            path = stream.path,
            isExternal = stream.isExternal == true ||
                (stream.type.equals("Subtitle", ignoreCase = true) && hasSubtitleExtension(stream.path))
        )
    }

    fun externalFileName(path: String?, isExternal: Boolean): String? {
        if (!isExternal) return null
        val cleaned = path?.trim()?.substringBefore('?')?.substringBefore('#').orEmpty()
        if (cleaned.isEmpty()) return null
        val lastName = cleaned.substringAfterLast('/').substringAfterLast('\\').trim()
        if (lastName.isEmpty()) return null
        val dotIndex = lastName.lastIndexOf('.')
        val stem = if (dotIndex > 0) lastName.substring(0, dotIndex).trim() else lastName
        return stem.takeIf { it.isNotEmpty() }
    }

    fun seriesPreferenceId(itemType: String?, seriesId: String?): String? {
        if (!itemType.equals("Episode", ignoreCase = true)) return null
        return seriesId?.takeIf { it.isNotBlank() }
    }

    fun audioPrimaryLine(stream: MediaStream): String {
        val displayTitle = stream.displayTitleOrNull()
        val extras = audioExtras(stream)
        return when {
            !displayTitle.isNullOrBlank() && extras.isNotEmpty() ->
                "$displayTitle  ${extras.joinToString(" ")}"
            !displayTitle.isNullOrBlank() -> displayTitle
            else -> synthesizedAudioLine(stream, extras)
        }
    }

    fun audioSecondaryLine(stream: MediaStream): String {
        val primary = audioPrimaryLine(stream)
        val title = stream.title?.trim().orEmpty()
        if (title.isNotEmpty() && !primary.contains(title, ignoreCase = true)) {
            return title
        }
        val langName = languageDisplayName(
            code = stream.language,
            hints = listOfNotNull(stream.title, stream.displayTitle),
            isAudio = true
        )
        if (!langName.isNullOrBlank() && !containsLanguageMention(primary, stream.language, langName)) {
            return langName
        }
        return ""
    }

    fun subtitlePrimaryLine(stream: MediaStream): String {
        val trackName = stream.title?.trim()?.takeIf { it.isNotEmpty() } ?: externalFileName(stream)
        val langName = languageDisplayName(
            code = stream.language,
            hints = listOfNotNull(stream.title, stream.displayTitle, trackName),
            isAudio = false
        )
        val displayTitle = stream.displayTitleOrNull()
        if (!displayTitle.isNullOrBlank()) {
            val codecOnly = subtitleFormatName(stripCodecWrappers(displayTitle))
            if (codecOnly != null) {
                return when {
                    !trackName.isNullOrBlank() ->
                        if (trackName.contains(codecOnly, ignoreCase = true)) trackName else "$trackName ($codecOnly)"
                    !langName.isNullOrBlank() -> "$langName ($codecOnly)"
                    else -> codecOnly
                }
            }
            return displayTitle
        }
        val codecLabel = subtitleFormatName(stream.codec)
            ?: stream.codec?.takeIf { it.isNotBlank() }?.uppercase(Locale.US)
        return buildList {
            (langName ?: languageLabel(stream.language))?.let(::add)
            if (!trackName.isNullOrBlank() && none { it.contains(trackName, ignoreCase = true) }) {
                add(trackName)
            }
            codecLabel?.let { add("($it)") }
            if (stream.isDefault == true) add("(默认)")
            if (stream.isForced == true) add("Forced")
            if (stream.isExternal == true) add("External")
        }.joinToString(" ").ifBlank { "Subtitle ${stream.index ?: ""}".trim() }
    }

    fun subtitleSecondaryLine(stream: MediaStream): String {
        val primary = subtitlePrimaryLine(stream)
        val trackName = stream.title?.trim()?.takeIf { it.isNotEmpty() } ?: externalFileName(stream)
        if (!trackName.isNullOrBlank() && !primary.contains(trackName, ignoreCase = true)) {
            return trackName
        }
        val langName = languageDisplayName(
            code = stream.language,
            hints = listOfNotNull(stream.title, stream.displayTitle, trackName),
            isAudio = false
        )
        if (!langName.isNullOrBlank() && !containsLanguageMention(primary, stream.language, langName)) {
            return langName
        }
        return ""
    }

    fun audioOptionLabel(stream: MediaStream): String {
        val secondary = audioSecondaryLine(stream)
        val primary = audioPrimaryLine(stream)
        return if (secondary.isBlank()) primary else "$primary\n$secondary"
    }

    fun subtitleOptionLabel(stream: MediaStream): String {
        val secondary = subtitleSecondaryLine(stream)
        val primary = subtitlePrimaryLine(stream)
        return if (secondary.isBlank()) primary else "$primary\n$secondary"
    }

    fun audioFingerprint(stream: MediaStream): TrackFingerprint {
        return TrackFingerprint(
            language = normalizeLanguage(stream.language),
            title = normalizeTitle(stream.title),
            codec = normalizeCodec(stream.codec),
            channels = stream.channels
        )
    }

    fun subtitleFingerprint(stream: MediaStream): TrackFingerprint {
        return TrackFingerprint(
            language = normalizeLanguage(stream.language),
            title = normalizeTitle(stream.title),
            codec = normalizeCodec(stream.codec),
            forced = stream.isForced == true
        )
    }

    fun subtitleOffFingerprint(): TrackFingerprint = TrackFingerprint(off = true)

    /** 静音偏好指纹，跨集匹配时解析为关闭音频。 */
    fun audioOffFingerprint(): TrackFingerprint = TrackFingerprint(off = true)

    fun matchAudioIndex(
        streams: List<MediaStream>,
        fingerprint: TrackFingerprint
    ): Int? {
        if (fingerprint.off) return -1
        val audioStreams = typedStreams(streams, "Audio")
        return matchStream(audioStreams, fingerprint, audio = true)?.index
    }

    fun matchSubtitleIndex(
        streams: List<MediaStream>,
        fingerprint: TrackFingerprint
    ): Int? {
        if (fingerprint.off) return -1
        val subtitleStreams = typedStreams(streams, "Subtitle")
        return matchStream(subtitleStreams, fingerprint, audio = false)?.index
    }

    fun applyStreamDetails(track: AudioTrackInfo, stream: MediaStream?): AudioTrackInfo {
        if (stream == null) return track
        return track.copy(
            label = audioPrimaryLine(stream).ifBlank { track.label },
            language = stream.language ?: track.language,
            channelCount = stream.channels ?: track.channelCount,
            codec = stream.codec ?: track.codec,
            title = stream.title?.trim()?.takeIf { it.isNotEmpty() } ?: track.title,
            bitRate = stream.bitRate ?: track.bitRate,
            sampleRate = stream.sampleRate ?: track.sampleRate,
            bitDepth = stream.bitDepth ?: track.bitDepth,
            channelLayout = stream.channelLayout ?: track.channelLayout,
            isDefault = stream.isDefault == true || track.isDefault,
            streamIndex = stream.index ?: track.streamIndex
        )
    }

    fun applyStreamDetails(track: SubtitleTrackInfo, stream: MediaStream?): SubtitleTrackInfo {
        if (stream == null) return track
        val resolvedTitle = stream.title?.trim()?.takeIf { it.isNotEmpty() }
            ?: externalFileName(stream)
            ?: track.title
        return track.copy(
            label = subtitlePrimaryLine(stream).ifBlank { track.label },
            language = stream.language ?: track.language,
            isForced = stream.isForced == true || track.isForced,
            isDefault = stream.isDefault == true || track.isDefault,
            title = resolvedTitle,
            codec = stream.codec ?: track.codec,
            isExternal = stream.isExternal == true || track.isExternal,
            streamIndex = stream.index ?: track.streamIndex
        )
    }

    fun audioDialogLines(track: AudioTrackInfo): Triple<String, String, String> {
        if (track.id == "off") {
            return Triple(track.label.ifBlank { "Off" }, "", "")
        }
        val rawTitle = track.label.ifBlank {
            listOfNotNull(
                languageLabel(track.language),
                displayCodec(track.codec),
                channelLabel(track.channelCount, track.channelLayout)
            ).joinToString(" ")
        }
        val specTokens = listOfNotNull(
            sampleRateLabel(track.sampleRate),
            bitDepthLabel(track.bitDepth),
            bitRateLabel(track.bitRate)
        )
        // `audioPrimaryLine` 会以双空格拼接采样率/位深/码率；弹窗已拆分为两行，这里还原主标题以避免上下重复。
        val title = stripAppendedAudioExtras(rawTitle, specTokens)
        val subtitle = track.title.orEmpty().let { name ->
            if (name.isBlank() || title.contains(name, ignoreCase = true)) {
                val langName = languageDisplayName(
                    code = track.language,
                    hints = listOfNotNull(track.title, title),
                    isAudio = true
                )
                if (!langName.isNullOrBlank() && !containsLanguageMention(title, track.language, langName)) {
                    langName
                } else {
                    ""
                }
            } else {
                name
            }
        }
        val description = buildList {
            specTokens.filterNot { title.contains(it, ignoreCase = true) }.forEach(::add)
            if (track.isDefault && !title.contains("默认") && !title.contains("default", ignoreCase = true)) {
                add("默认")
            }
        }.joinToString(" · ")
        return Triple(title, subtitle, description)
    }

    private fun stripAppendedAudioExtras(rawTitle: String, specTokens: List<String>): String {
        val separatorIdx = rawTitle.lastIndexOf("  ")
        if (separatorIdx <= 0 || specTokens.isEmpty()) return rawTitle
        val head = rawTitle.substring(0, separatorIdx).trim()
        val tail = rawTitle.substring(separatorIdx + 2).trim()
        if (head.isEmpty() || tail.isEmpty()) return rawTitle
        var remaining = tail
        for (token in specTokens) {
            if (remaining.startsWith(token, ignoreCase = true)) {
                remaining = remaining.substring(token.length).trimStart()
            }
        }
        return if (remaining.isEmpty()) head else rawTitle
    }

    fun subtitleDialogLines(track: SubtitleTrackInfo): Triple<String, String, String> {
        if (track.id == "off" || track.streamIndex == -1) {
            return Triple(track.label.ifBlank { "Off" }, "", "")
        }
        val title = track.label.ifBlank {
            listOfNotNull(
                languageLabel(track.language),
                track.codec?.takeIf { it.isNotBlank() }?.let { "(${it.uppercase(Locale.US)})" }
            ).joinToString(" ")
        }
        val subtitle = track.title.orEmpty().let { name ->
            if (name.isBlank() || title.contains(name, ignoreCase = true)) {
                val langName = languageDisplayName(
                    code = track.language,
                    hints = listOfNotNull(track.title, title),
                    isAudio = false
                )
                if (!langName.isNullOrBlank() && !containsLanguageMention(title, track.language, langName)) {
                    langName
                } else {
                    ""
                }
            } else {
                name
            }
        }
        val description = buildList {
            if (track.isDefault && !title.contains("默认") && !title.contains("default", ignoreCase = true)) {
                add("默认")
            }
            if (track.isForced && !title.contains("forced", ignoreCase = true) && !title.contains("强制")) {
                add("Forced")
            }
            if (track.isExternal && !title.contains("external", ignoreCase = true) && !title.contains("外挂")) {
                add("External")
            }
            track.codec?.takeIf { it.isNotBlank() && !title.contains(it, ignoreCase = true) }?.let {
                add(it.uppercase(Locale.US))
            }
        }.joinToString(" · ")
        return Triple(title, subtitle, description)
    }

    private fun matchStream(
        streams: List<MediaStream>,
        fingerprint: TrackFingerprint,
        audio: Boolean
    ): MediaStream? {
        if (streams.isEmpty()) return null
        val title = fingerprint.title
        val language = fingerprint.language
        val codec = fingerprint.codec

        title?.let { expected ->
            streams.firstOrNull { normalizeTitle(it.title) == expected }?.let { return it }
        }

        val languageMatches = streams.filter { languageEquals(it.language, language) }
        val languageCodecMatches = languageMatches.filter { normalizeCodec(it.codec) == codec }
        if (audio && fingerprint.channels != null) {
            languageCodecMatches.firstOrNull { it.channels == fingerprint.channels }?.let { return it }
            languageMatches.firstOrNull { it.channels == fingerprint.channels }?.let { return it }
        }
        languageCodecMatches.singleOrNull()?.let { return it }
        if (!audio) {
            languageMatches.firstOrNull { (it.isForced == true) == fingerprint.forced }?.let { return it }
        }
        languageMatches.singleOrNull()?.let { return it }
        return languageMatches.firstOrNull()
    }

    private fun typedStreams(streams: List<MediaStream>, type: String): List<MediaStream> {
        return streams
            .filter { it.type.equals(type, ignoreCase = true) }
            .sortedBy { it.index ?: Int.MAX_VALUE }
    }

    private fun synthesizedAudioLine(stream: MediaStream, extras: List<String>): String {
        return buildList {
            languageLabel(stream.language)?.let(::add)
            displayCodec(stream.codec)?.let(::add)
            channelLabel(stream.channels ?: 0, stream.channelLayout)?.let(::add)
            addAll(extras)
            if (stream.isDefault == true) add("(默认)")
        }.joinToString(" ").ifBlank { "Audio ${stream.index ?: ""}".trim() }
    }

    private fun audioExtras(stream: MediaStream): List<String> {
        val haystack = listOfNotNull(
            stream.displayTitle,
            stream.title,
            stream.channelLayout,
            stream.codec
        ).joinToString(" ").lowercase(Locale.US)
        return buildList {
            sampleRateLabel(stream.sampleRate)
                ?.takeUnless { label ->
                    haystack.contains(label.lowercase(Locale.US)) ||
                        stream.sampleRate?.let { rate -> haystack.contains("$rate hz") } == true
                }
                ?.let(::add)
            bitDepthLabel(stream.bitDepth)
                ?.takeUnless { haystack.contains("${stream.bitDepth}bit") || haystack.contains("${stream.bitDepth}-bit") }
                ?.let(::add)
            bitRateLabel(stream.bitRate)
                ?.takeUnless { haystack.contains("kbps") || haystack.contains("kb/s") }
                ?.let(::add)
        }
    }

    private fun languageLabel(language: String?): String? {
        val raw = language?.trim().orEmpty()
        if (raw.isEmpty() || raw.equals("und", ignoreCase = true)) return null
        return raw.replaceFirstChar { char ->
            if (char.isLowerCase()) char.titlecase(Locale.US) else char.toString()
        }
    }

    private fun subtitleFormatName(codec: String?): String? {
        return when (codec?.trim()?.lowercase(Locale.US)) {
            "subrip", "srt" -> "SRT"
            "ass" -> "ASS"
            "ssa" -> "SSA"
            "webvtt", "vtt" -> "WebVTT"
            "pgssub", "hdmv_pgs_subtitle", "pgs" -> "PGS"
            "dvdsub", "dvd_subtitle", "vobsub" -> "VobSub"
            "mov_text", "tx3g" -> "MP4"
            "ttml" -> "TTML"
            else -> null
        }
    }

    private fun stripCodecWrappers(text: String): String {
        val stripped = text.trim().trim('(', ')', '[', ']', ' ')
        val words = stripped.split(Regex("\\s+")).filter { word ->
            word.lowercase(Locale.US) !in FLAG_WORDS
        }
        return words.joinToString(" ")
    }

    private fun hasSubtitleExtension(path: String?): Boolean {
        val cleaned = path?.trim()?.substringBefore('?')?.substringBefore('#').orEmpty()
        val ext = cleaned.substringAfterLast('.', missingDelimiterValue = "").lowercase(Locale.US)
        return ext in SUBTITLE_EXTENSIONS
    }

    private fun languageDisplayName(
        code: String?,
        hints: List<String>,
        isAudio: Boolean
    ): String? {
        val normalizedCode = code?.trim()?.lowercase(Locale.US).orEmpty()
        val hintText = hints.joinToString(" ").lowercase(Locale.US)
        val isChineseLocale = Locale.getDefault().language.equals("zh", ignoreCase = true)

        if (isChineseLanguage(normalizedCode, hintText)) {
            return if (isChineseLocale) {
                chineseDisplayName(normalizedCode, hintText, isAudio)
            } else {
                englishChineseDisplayName(normalizedCode, hintText, isAudio)
            }
        }
        if (normalizedCode.isEmpty() || normalizedCode == "und" || normalizedCode == "unknown") return null
        val base = normalizedCode.substringBefore('-').substringBefore('_')
        if (isChineseLocale) {
            ZH_LANGUAGE_NAMES[base]?.let { return it }
        }
        val locale = Locale.forLanguageTag(base)
        val localized = locale.getDisplayLanguage(Locale.getDefault()).trim()
        return localized.takeIf { it.isNotEmpty() && !it.equals(base, ignoreCase = true) }
    }

    private fun isChineseLanguage(code: String, hints: String): Boolean {
        val base = code.substringBefore('-').substringBefore('_')
        if (base in CHINESE_CODES) return true
        if (code.isNotEmpty() && code != "und") return false
        return CHINESE_HINTS.any { hints.contains(it) }
    }

    private fun chineseDisplayName(code: String, hints: String, isAudio: Boolean): String {
        if (isAudio) {
            return if (code.startsWith("yue") || CANTONESE_HINTS.any { hints.contains(it) }) "粤语" else "国语"
        }
        val traditional = code.startsWith("cht") ||
            TRADITIONAL_CODE_HINTS.any { code.contains(it) } ||
            TRADITIONAL_TEXT_HINTS.any { hints.contains(it) }
        val simplified = code.startsWith("chs") ||
            SIMPLIFIED_CODE_HINTS.any { code.contains(it) } ||
            SIMPLIFIED_TEXT_HINTS.any { hints.contains(it) }
        return when {
            simplified && !traditional -> "简体中文"
            traditional && !simplified -> "繁体中文"
            simplified && traditional -> when {
                code.startsWith("chs") || code.contains("hans") -> "简体中文"
                code.startsWith("cht") || code.contains("hant") -> "繁体中文"
                else -> "简繁中文"
            }
            else -> "中文"
        }
    }

    private fun englishChineseDisplayName(code: String, hints: String, isAudio: Boolean): String {
        if (isAudio) {
            return if (code.startsWith("yue") || CANTONESE_HINTS.any { hints.contains(it) }) "Cantonese" else "Chinese"
        }
        val traditional = code.startsWith("cht") ||
            TRADITIONAL_CODE_HINTS.any { code.contains(it) } ||
            TRADITIONAL_TEXT_HINTS.any { hints.contains(it) }
        val simplified = code.startsWith("chs") ||
            SIMPLIFIED_CODE_HINTS.any { code.contains(it) } ||
            SIMPLIFIED_TEXT_HINTS.any { hints.contains(it) }
        return when {
            simplified && !traditional -> "Chinese Simplified"
            traditional && !simplified -> "Chinese Traditional"
            else -> "Chinese"
        }
    }

    private fun containsLanguageMention(text: String, code: String?, displayName: String): Boolean {
        if (text.contains(displayName, ignoreCase = true)) return true
        val base = code?.trim()?.lowercase(Locale.US)?.substringBefore('-')?.substringBefore('_').orEmpty()
        if (base in CHINESE_CODES && (text.contains("chinese", ignoreCase = true) || text.contains("中文") || text.contains("国语") || text.contains("粤语"))) {
            return true
        }
        val englishName = EN_LANGUAGE_NAMES[base]
        return englishName != null && text.contains(englishName, ignoreCase = true)
    }

    private val FLAG_WORDS = setOf("default", "forced", "external", "默认", "强制", "外部", "外挂")
    private val SUBTITLE_EXTENSIONS = setOf("srt", "ass", "ssa", "vtt", "sup", "sub", "idx", "smi", "lrc", "ttml")
    private val CHINESE_CODES = setOf("zh", "chi", "zho", "chs", "cht", "cmn", "yue", "cn", "hk", "tw")
    private val CHINESE_HINTS = listOf("chinese", "中文", "简", "繁", "国语", "粤语", "chs", "cht")
    private val CANTONESE_HINTS = listOf("cantonese", "粤语", "粵語", "粤配")
    private val TRADITIONAL_CODE_HINTS = listOf("hant", "-tw", "-hk", "-mo")
    private val TRADITIONAL_TEXT_HINTS = listOf("traditional", "繁", "cht", "big5", "zh-hant", "zh-tw", "zh-hk")
    private val SIMPLIFIED_CODE_HINTS = listOf("hans", "-cn", "-sg")
    private val SIMPLIFIED_TEXT_HINTS = listOf("simplified", "简", "chs", "zh-hans", "zh-cn")
    private val ZH_LANGUAGE_NAMES = mapOf(
        "ja" to "日语", "jpn" to "日语",
        "en" to "英语", "eng" to "英语",
        "ko" to "韩语", "kor" to "韩语",
        "fr" to "法语", "fre" to "法语", "fra" to "法语",
        "de" to "德语", "ger" to "德语", "deu" to "德语",
        "es" to "西班牙语", "spa" to "西班牙语",
        "it" to "意大利语", "ita" to "意大利语",
        "pt" to "葡萄牙语", "por" to "葡萄牙语",
        "ru" to "俄语", "rus" to "俄语",
        "th" to "泰语", "tha" to "泰语",
        "vi" to "越南语", "vie" to "越南语",
        "id" to "印尼语", "ind" to "印尼语",
        "ms" to "马来语", "may" to "马来语", "msa" to "马来语",
        "ar" to "阿拉伯语", "ara" to "阿拉伯语",
        "hi" to "印地语", "hin" to "印地语",
        "nl" to "荷兰语", "dut" to "荷兰语", "nld" to "荷兰语",
        "pl" to "波兰语", "pol" to "波兰语",
        "tr" to "土耳其语", "tur" to "土耳其语",
        "sv" to "瑞典语", "swe" to "瑞典语",
        "da" to "丹麦语", "dan" to "丹麦语",
        "no" to "挪威语", "nor" to "挪威语", "nob" to "挪威语",
        "fi" to "芬兰语", "fin" to "芬兰语",
        "uk" to "乌克兰语", "ukr" to "乌克兰语",
        "he" to "希伯来语", "heb" to "希伯来语",
        "el" to "希腊语", "gre" to "希腊语", "ell" to "希腊语",
        "cs" to "捷克语", "cze" to "捷克语", "ces" to "捷克语",
        "hu" to "匈牙利语", "hun" to "匈牙利语"
    )
    private val EN_LANGUAGE_NAMES = mapOf(
        "ja" to "japanese", "jpn" to "japanese",
        "en" to "english", "eng" to "english",
        "ko" to "korean", "kor" to "korean",
        "fr" to "french", "fre" to "french", "fra" to "french",
        "de" to "german", "ger" to "german", "deu" to "german",
        "es" to "spanish", "spa" to "spanish",
        "it" to "italian", "ita" to "italian",
        "pt" to "portuguese", "por" to "portuguese",
        "ru" to "russian", "rus" to "russian",
        "th" to "thai", "tha" to "thai",
        "vi" to "vietnamese", "vie" to "vietnamese",
        "id" to "indonesian", "ind" to "indonesian",
        "ms" to "malay", "may" to "malay", "msa" to "malay",
        "ar" to "arabic", "ara" to "arabic",
        "hi" to "hindi", "hin" to "hindi",
        "nl" to "dutch", "dut" to "dutch", "nld" to "dutch",
        "pl" to "polish", "pol" to "polish",
        "tr" to "turkish", "tur" to "turkish",
        "sv" to "swedish", "swe" to "swedish",
        "da" to "danish", "dan" to "danish",
        "no" to "norwegian", "nor" to "norwegian", "nob" to "norwegian",
        "fi" to "finnish", "fin" to "finnish",
        "uk" to "ukrainian", "ukr" to "ukrainian",
        "he" to "hebrew", "heb" to "hebrew",
        "el" to "greek", "gre" to "greek", "ell" to "greek",
        "cs" to "czech", "cze" to "czech", "ces" to "czech",
        "hu" to "hungarian", "hun" to "hungarian"
    )

    private fun displayCodec(codec: String?): String? {
        val raw = codec?.trim().orEmpty()
        if (raw.isEmpty()) return null
        return when (raw.lowercase(Locale.US)) {
            "aac" -> "AAC"
            "mp3" -> "MP3"
            "ac3" -> "AC3"
            "eac3" -> "EAC3"
            "truehd" -> "TrueHD"
            "dts" -> "DTS"
            "dtshd", "dts-hd", "dtsma" -> "DTS-HD"
            "flac" -> "FLAC"
            "opus" -> "Opus"
            "vorbis" -> "Vorbis"
            "pcm_s16le" -> "PCM_S16LE"
            "pcm_s24le" -> "PCM_S24LE"
            "pcm_s32le" -> "PCM_S32LE"
            "subrip", "srt" -> "SUBRIP"
            "ass", "ssa" -> "ASS"
            "pgssub", "pgs", "hdmv_pgs_subtitle" -> "PGSSUB"
            "dvdsub", "dvd_subtitle" -> "DVDSUB"
            "vtt", "webvtt" -> "WEBVTT"
            else -> raw.uppercase(Locale.US)
        }
    }

    private fun channelLabel(channelCount: Int, layout: String?): String? {
        val named = layout?.trim()?.takeIf { it.isNotEmpty() }
        if (!named.isNullOrBlank()) return named
        return when (channelCount) {
            0 -> null
            1 -> "Mono"
            2 -> "stereo"
            6 -> "5.1"
            8 -> "7.1"
            else -> "$channelCount ch"
        }
    }

    private fun sampleRateLabel(sampleRate: Int?): String? {
        val rate = sampleRate?.takeIf { it > 0 } ?: return null
        if (rate < 1000) return "$rate Hz"
        return if (rate % 1000 == 0) {
            "${rate / 1000} kHz"
        } else {
            String.format(Locale.US, "%.1f kHz", rate / 1000.0)
        }
    }

    private fun bitDepthLabel(bitDepth: Int?): String? {
        val depth = bitDepth?.takeIf { it > 0 } ?: return null
        return "${depth}bit"
    }

    private fun bitRateLabel(bitRate: Int?): String? {
        val rate = bitRate?.takeIf { it > 0 } ?: return null
        return if (rate >= 1000) "${rate / 1000} kbps" else "$rate bps"
    }

    private fun normalizeLanguage(language: String?): String? {
        val raw = language?.trim()?.lowercase(Locale.US).orEmpty()
        if (raw.isEmpty() || raw == "und" || raw == "unknown") return null
        return raw
    }

    private fun normalizeTitle(title: String?): String? {
        val raw = title?.trim()?.lowercase(Locale.US)?.replace("\\s+".toRegex(), " ").orEmpty()
        return raw.ifBlank { null }
    }

    private fun normalizeCodec(codec: String?): String? {
        val raw = codec?.trim()?.lowercase(Locale.US).orEmpty()
        if (raw.isEmpty()) return null
        return raw.replace("_", "").replace("-", "")
    }

    private fun languageEquals(left: String?, right: String?): Boolean {
        val a = normalizeLanguage(left) ?: return false
        val b = normalizeLanguage(right) ?: return false
        if (a == b) return true
        val shortA = a.take(2)
        val shortB = b.take(2)
        return shortA.length >= 2 && shortA == shortB
    }
}
