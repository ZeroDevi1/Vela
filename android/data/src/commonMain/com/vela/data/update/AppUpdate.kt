package com.vela.data.update

import com.vela.data.network.VelaJson
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer

const val GITHUB_OWNER = "ZeroDevi1"
const val GITHUB_REPO = "Vela"
const val ANDROID_RELEASE_TAG_PREFIX = "android-v"
const val GITHUB_RELEASES_URL =
    "https://api.github.com/repos/$GITHUB_OWNER/$GITHUB_REPO/releases?per_page=100"

enum class AppFlavor(val fileToken: String) {
    Phone("phone"),
    Tv("tv");

    companion object {
        fun fromPackageName(packageName: String): AppFlavor {
            return if (packageName == "com.vela.tv") Tv else Phone
        }

        fun fromFileToken(token: String): AppFlavor? {
            return entries.firstOrNull { it.fileToken.equals(token, ignoreCase = true) }
        }
    }
}

/**
 * GitHub 下载镜像。[prefix] 为空表示直连；[supportsApi] 为 false 的代理会对 api.github.com 返回 403，
 * 只能用于 Release 资产下载。
 */
data class DownloadMirror(
    val id: String,
    val label: String,
    val prefix: String,
    val supportsApi: Boolean = true
)

data class AppUpdateAsset(
    val name: String,
    val flavor: AppFlavor,
    val abi: String?,
    val sizeBytes: Long,
    val downloadUrl: String
)

data class AppUpdateRelease(
    val tagName: String,
    val versionName: String,
    val title: String,
    val notes: String,
    val htmlUrl: String,
    val assets: List<AppUpdateAsset>
)

@Serializable
internal data class GithubReleaseDto(
    @SerialName("tag_name") val tagName: String,
    val name: String? = null,
    val body: String? = null,
    @SerialName("html_url") val htmlUrl: String,
    val draft: Boolean = false,
    val prerelease: Boolean = false,
    val assets: List<GithubAssetDto> = emptyList()
)

@Serializable
internal data class GithubAssetDto(
    val name: String,
    val size: Long = 0,
    @SerialName("browser_download_url") val browserDownloadUrl: String
)

const val AUTO_DOWNLOAD_MIRROR_ID = "auto"
const val DIRECT_DOWNLOAD_MIRROR_ID = "direct"
const val DEFAULT_DOWNLOAD_MIRROR_ID = AUTO_DOWNLOAD_MIRROR_ID
const val CUSTOM_DOWNLOAD_MIRROR_ID = "custom"

/**
 * 内置镜像。公共代理的可用性和国内速度随时间变化（mirror.ghproxy.com 已失效、gh-proxy.com 子域迁到 .org），
 * 所以默认用 [AUTO_DOWNLOAD_MIRROR_ID] 在设备上测速择优，而不是固定一个代理。
 */
val BuiltinDownloadMirrors: List<DownloadMirror> = listOf(
    DownloadMirror(id = AUTO_DOWNLOAD_MIRROR_ID, label = "Auto", prefix = ""),
    DownloadMirror(id = DIRECT_DOWNLOAD_MIRROR_ID, label = "GitHub", prefix = ""),
    DownloadMirror(id = "gh-proxy", label = "gh-proxy.com", prefix = "https://gh-proxy.com/"),
    DownloadMirror(id = "gh-proxy-edgeone", label = "edgeone.gh-proxy.org", prefix = "https://edgeone.gh-proxy.org/"),
    DownloadMirror(id = "gh-proxy-cdn", label = "cdn.gh-proxy.org", prefix = "https://cdn.gh-proxy.org/"),
    DownloadMirror(id = "gh-proxy-hk", label = "hk.gh-proxy.org", prefix = "https://hk.gh-proxy.org/"),
    DownloadMirror(id = "ghfast", label = "ghfast.top", prefix = "https://ghfast.top/", supportsApi = false),
    DownloadMirror(id = "gh-llkk", label = "gh.llkk.cc", prefix = "https://gh.llkk.cc/", supportsApi = false)
)

private val AssetWithAbi = Regex(
    """^vela-(phone|tv)-release-(.+?)-(armeabi-v7a|arm64-v8a|x86_64|x86)\.apk$""",
    RegexOption.IGNORE_CASE
)
private val AssetWithoutAbi = Regex(
    """^vela-(phone|tv)-release-(.+)\.apk$""",
    RegexOption.IGNORE_CASE
)

fun accelerateGithubUrl(url: String, prefix: String): String {
    val trimmedPrefix = prefix.trim().trimEnd('/')
    if (trimmedPrefix.isEmpty()) return url
    if (url.startsWith(trimmedPrefix)) return url
    return "$trimmedPrefix/$url"
}

fun sanitizeMirrorPrefix(raw: String): String? {
    val trimmed = raw.trim()
    if (trimmed.isEmpty()) return ""
    if (!trimmed.startsWith("https://", ignoreCase = true)) return null
    return trimmed.trimEnd('/') + "/"
}

fun isAndroidReleaseTag(tagName: String): Boolean {
    return tagName.trim().startsWith(ANDROID_RELEASE_TAG_PREFIX, ignoreCase = true)
}

fun versionNameFromTag(tagName: String): String {
    val trimmed = tagName.trim()
    val withoutPlatform = if (trimmed.startsWith("android-", ignoreCase = true)) {
        trimmed.substring("android-".length)
    } else {
        trimmed
    }
    return withoutPlatform.removePrefix("v").removePrefix("V")
}

fun compareVersions(left: String, right: String): Int {
    val a = versionParts(left)
    val b = versionParts(right)
    val size = maxOf(a.size, b.size)
    for (index in 0 until size) {
        val delta = a.getOrElse(index) { 0 } - b.getOrElse(index) { 0 }
        if (delta != 0) return delta
    }
    return 0
}

fun isNewerVersion(latest: String, current: String): Boolean {
    return compareVersions(latest, current) > 0
}

fun parseGithubReleaseJson(json: String): AppUpdateRelease {
    val dto = VelaJson.decodeFromString(GithubReleaseDto.serializer(), json)
    return dto.toAppUpdateRelease()
}

/**
 * 从单仓多端共享的 Releases 列表中筛选最新的 Android 正式版（`android-v*` 且包含有效 Android APK 产物），
 * 按语义版本号取最大值，彻底隔离 Windows / Apple 等其他平台的发布。
 */
fun parseLatestAndroidReleaseJson(json: String): AppUpdateRelease? {
    val dtos = VelaJson.decodeFromString(ListSerializer(GithubReleaseDto.serializer()), json)
    return dtos
        .asSequence()
        .filter { !it.draft && !it.prerelease && isAndroidReleaseTag(it.tagName) }
        .map { it.toAppUpdateRelease() }
        .filter { it.assets.isNotEmpty() }
        .reduceOrNull { best, candidate ->
            if (compareVersions(candidate.versionName, best.versionName) > 0) candidate else best
        }
}

private fun GithubReleaseDto.toAppUpdateRelease(): AppUpdateRelease {
    val versionName = versionNameFromTag(tagName)
    return AppUpdateRelease(
        tagName = tagName,
        versionName = versionName,
        title = name?.takeIf { it.isNotBlank() } ?: tagName,
        notes = body.orEmpty().trim(),
        htmlUrl = htmlUrl,
        assets = assets.mapNotNull(::parseGithubAsset)
    )
}

fun parseUpdateAssetName(name: String, sizeBytes: Long, downloadUrl: String): AppUpdateAsset? {
    val withAbi = AssetWithAbi.matchEntire(name)
    if (withAbi != null) {
        val flavor = AppFlavor.fromFileToken(withAbi.groupValues[1]) ?: return null
        return AppUpdateAsset(
            name = name,
            flavor = flavor,
            abi = withAbi.groupValues[3].lowercase(),
            sizeBytes = sizeBytes,
            downloadUrl = downloadUrl
        )
    }
    val withoutAbi = AssetWithoutAbi.matchEntire(name) ?: return null
    val flavor = AppFlavor.fromFileToken(withoutAbi.groupValues[1]) ?: return null
    return AppUpdateAsset(
        name = name,
        flavor = flavor,
        abi = null,
        sizeBytes = sizeBytes,
        downloadUrl = downloadUrl
    )
}

fun assetsForFlavor(assets: List<AppUpdateAsset>, flavor: AppFlavor): List<AppUpdateAsset> {
    return assets.filter { it.flavor == flavor }
}

fun pickRecommendedAsset(
    assets: List<AppUpdateAsset>,
    flavor: AppFlavor,
    supportedAbis: List<String>
): AppUpdateAsset? {
    val matchingFlavor = assetsForFlavor(assets, flavor)
    if (matchingFlavor.isEmpty()) return null
    for (abi in supportedAbis) {
        matchingFlavor.firstOrNull { it.abi.equals(abi, ignoreCase = true) }?.let { return it }
    }
    matchingFlavor.firstOrNull { it.abi == null }?.let { return it }
    return matchingFlavor.firstOrNull()
}

fun resolveDownloadMirror(
    id: String,
    customPrefix: String,
    builtins: List<DownloadMirror> = BuiltinDownloadMirrors
): DownloadMirror {
    if (id == CUSTOM_DOWNLOAD_MIRROR_ID) {
        val prefix = sanitizeMirrorPrefix(customPrefix).orEmpty()
        return DownloadMirror(
            id = CUSTOM_DOWNLOAD_MIRROR_ID,
            label = "Custom",
            prefix = prefix
        )
    }
    return builtins.firstOrNull { it.id == id } ?: builtins.first { it.id == DEFAULT_DOWNLOAD_MIRROR_ID }
}

/**
 * 按尝试顺序返回 URL 前缀，空串表示直连且总在最后作为兜底。
 * 自动模式返回全部内置代理（下载前再按测速重排）；固定镜像失败时回退直连。
 * [forApi] 为 true 时跳过不支持 API 的代理。
 */
fun mirrorCandidatePrefixes(
    mirror: DownloadMirror,
    forApi: Boolean,
    builtins: List<DownloadMirror> = BuiltinDownloadMirrors
): List<String> {
    val proxies = if (mirror.id == AUTO_DOWNLOAD_MIRROR_ID) {
        builtins.filter { it.prefix.isNotBlank() && (!forApi || it.supportsApi) }
    } else {
        listOf(mirror).filter { it.prefix.isNotBlank() && (!forApi || it.supportsApi) }
    }
    return (proxies.map { it.prefix } + "").distinct()
}

private fun parseGithubAsset(dto: GithubAssetDto): AppUpdateAsset? {
    return parseUpdateAssetName(dto.name, dto.size, dto.browserDownloadUrl)
}

private fun versionParts(raw: String): List<Int> {
    val core = versionNameFromTag(raw).substringBefore('-').substringBefore('+')
    return core.split('.').map { part ->
        part.takeWhile { it.isDigit() }.toIntOrNull() ?: 0
    }
}
