package com.vela.app.ui.screens.metadata

import android.content.Context
import android.net.Uri
import android.os.SystemClock
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.ArrowForward
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Delete
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Fullscreen
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import coil3.compose.AsyncImage
import com.vela.app.ui.components.common.ImageViewer
import com.vela.app.ui.components.common.navigationBarBottomPadding
import com.vela.data.model.BaseItemDto
import com.vela.data.model.ItemImageInfo
import com.vela.data.model.RemoteImageInfo
import com.vela.data.model.RemoteImageProviderInfo
import com.vela.data.model.RemoteImageResult
import com.vela.data.model.RemoteImageType
import com.vela.data.repository.MediaRepository
import com.vela.shared.R
import com.vela.shared.playback.UserDataRefreshSignals
import com.vela.shared.util.image.rememberImageUrl
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale

/** 单张图片超过该大小（字节）不上传，避免 Base64 后请求体过大。 */
private const val MAX_UPLOAD_BYTES = 20L * 1024 * 1024
private const val REMOTE_IMAGE_PAGE_SIZE = 30
private const val LANGUAGE_FILTER_NONE = "__none__"

/** 常规图片类型，按 Emby/Jellyfin 网页端常用顺序排列。 */
private val CoreImageTypes = listOf(
    RemoteImageType.Primary,
    RemoteImageType.Backdrop,
    RemoteImageType.Thumb,
    RemoteImageType.Logo,
    RemoteImageType.Banner,
    RemoteImageType.Art,
    RemoteImageType.Disc
)

/** “图片”分区默认可选的单图类型；背景图与截图支持多张并独立成区。 */
private val DefaultSingleImageTypes = listOf(
    RemoteImageType.Primary,
    RemoteImageType.Thumb,
    RemoteImageType.Logo,
    RemoteImageType.Banner,
    RemoteImageType.Art,
    RemoteImageType.Disc
)

private val RemoteImageType.isMultiImage: Boolean
    get() = this == RemoteImageType.Backdrop || this == RemoteImageType.Screenshot

/** 面板内的二级页：远程搜索图片，可自由切换所有支持的图片类型并直接进入批量下载模式。 */
private data class RemoteBrowse(val initial: RemoteImageType, val startBatchMode: Boolean = false)

/** 跨图片类型批量下载的待下载项。 */
private data class BatchImageTarget(
    val type: RemoteImageType,
    val image: RemoteImageInfo,
    val url: String
) {
    val key: String get() = "${type.apiValue}|$url"
}

/** 调整多图（背景/截图等）顺序时的对话框状态。 */
private data class PendingReorder(
    val imageType: String,
    val label: String,
    val currentIndex: Int,
    val displayPosition: Int,
    val groupIndexes: List<Int>
)

/**
 * 修改图片，完整对齐 Emby/Jellyfin 网页端的“修改图片”与“搜索图片”能力：
 * - 按“图片”“背景”“截图”分区列出条目当前的图片，支持全屏查看大图、删除、上传本地图片；
 * - 背景图与截图支持左右步进（←/→）、一键置顶及直接选择目标序号调整顺序；
 * - 远程搜索调用 `RemoteImages/Providers` 获取提供方与支持类型，支持全类型切换、提供方与语言筛选、
 *   Emby 代理 / Jellyfin 直连双回退预览、全屏缩放查看、自动分页加载及背景图连续添加。
 */
@Composable
fun ImageManagerSheet(
    item: BaseItemDto,
    mediaRepository: MediaRepository,
    onDismiss: () -> Unit
) {
    val itemId = item.id?.takeIf { it.isNotBlank() } ?: return
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var browse by remember { mutableStateOf<RemoteBrowse?>(null) }
    var images by remember { mutableStateOf<List<ItemImageInfo>?>(null) }
    var providerInfos by remember(itemId) { mutableStateOf<List<RemoteImageProviderInfo>>(emptyList()) }
    var loadError by remember { mutableStateOf<Throwable?>(null) }
    var reloadKey by remember { mutableIntStateOf(0) }
    var imageRevision by remember { mutableLongStateOf(SystemClock.elapsedRealtime()) }
    var busy by remember { mutableStateOf(false) }
    var batchProgress by remember { mutableStateOf<Pair<Int, Int>?>(null) }
    var pendingDelete by remember { mutableStateOf<ItemImageInfo?>(null) }
    var pendingReorder by remember { mutableStateOf<PendingReorder?>(null) }
    var choosingUploadType by remember { mutableStateOf(false) }
    var uploadType by remember { mutableStateOf(RemoteImageType.Primary) }
    var downloadedUrls by remember(itemId) { mutableStateOf<Set<String>>(emptySet()) }
    val updatedMessage = stringResource(R.string.metadata_images_updated)
    val tooLargeMessage = stringResource(R.string.metadata_images_too_large)
    val failedTemplate = stringResource(R.string.metadata_error_generic, "%s")

    val availableSearchTypes = remember(providerInfos, images) {
        val fromProviders = providerInfos
            .flatMap { it.supportedImages.orEmpty() }
            .mapNotNull(::remoteImageTypeOf)
        val fromExisting = images.orEmpty().mapNotNull { remoteImageTypeOf(it.imageType) }
        (CoreImageTypes + fromProviders + fromExisting).distinct()
    }
    val singleUploadTypes = remember(availableSearchTypes) {
        val extras = availableSearchTypes.filterNot { it.isMultiImage }
        (DefaultSingleImageTypes + extras).distinct()
    }
    val supportsScreenshots = remember(availableSearchTypes, images) {
        RemoteImageType.Screenshot in availableSearchTypes ||
            images.orEmpty().any { it.imageType.equals(RemoteImageType.Screenshot.apiValue, true) }
    }

    suspend fun reloadImages() {
        mediaRepository.getItemImages(itemId)
            .onSuccess {
                images = it
                loadError = null
            }
            .onFailure { loadError = it }
    }

    fun mutate(
        keepBrowseOnSuccess: Boolean = false,
        onSuccessExtra: () -> Unit = {},
        operation: suspend () -> Result<Unit>
    ) {
        if (busy) return
        busy = true
        scope.launch {
            val result = try {
                operation().also { outcome ->
                    if (outcome.isSuccess) {
                        UserDataRefreshSignals.notifyUserDataChanged(itemId)
                        onSuccessExtra()
                        if (!keepBrowseOnSuccess) {
                            browse = null
                        }
                    }
                    reloadImages()
                    imageRevision = SystemClock.elapsedRealtime()
                }
            } finally {
                busy = false
            }
            snackbar.currentSnackbarData?.dismiss()
            snackbar.showSnackbar(result.fold(
                onSuccess = { updatedMessage },
                onFailure = { failedTemplate.replace("%s", it.message.orEmpty()) }
            ))
        }
    }

    fun batchDownload(
        targets: List<BatchImageTarget>,
        onItemSucceeded: (BatchImageTarget) -> Unit
    ) {
        if (busy || targets.isEmpty()) return
        busy = true
        batchProgress = 1 to targets.size
        scope.launch {
            var succeeded = 0
            var failed = 0
            var lastError: Throwable? = null
            try {
                targets.forEachIndexed { index, target ->
                    batchProgress = (index + 1) to targets.size
                    val outcome = mediaRepository.downloadRemoteImage(itemId, target.type, target.image)
                    if (outcome.isSuccess) {
                        succeeded++
                        downloadedUrls = downloadedUrls + target.key
                        onItemSucceeded(target)
                    } else {
                        failed++
                        lastError = outcome.exceptionOrNull()
                    }
                }
                if (succeeded > 0) {
                    UserDataRefreshSignals.notifyUserDataChanged(itemId)
                    reloadImages()
                    imageRevision = SystemClock.elapsedRealtime()
                }
            } finally {
                batchProgress = null
                busy = false
            }
            val message = when {
                succeeded > 0 && failed == 0 -> context.getString(R.string.metadata_images_batch_done, succeeded)
                succeeded > 0 && failed > 0 -> context.getString(R.string.metadata_images_batch_partial, succeeded, failed)
                else -> failedTemplate.replace("%s", lastError?.message.orEmpty())
            }
            snackbar.currentSnackbarData?.dismiss()
            snackbar.showSnackbar(message)
        }
    }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        uri ?: return@rememberLauncherForActivityResult
        val type = uploadType
        mutate {
            val payload = withContext(Dispatchers.IO) { readImage(context, uri) }
            if (payload == null) Result.failure(IllegalArgumentException(tooLargeMessage))
            else {
                mediaRepository.uploadItemImage(itemId, type.apiValue, payload.first, payload.second)
            }
        }
    }

    fun startUpload(type: RemoteImageType) {
        uploadType = type
        picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
    }

    LaunchedEffect(itemId, reloadKey) { reloadImages() }
    LaunchedEffect(itemId) {
        mediaRepository.getRemoteImageProviders(itemId).onSuccess { providers ->
            providerInfos = providers
        }
    }

    fun back() {
        if (busy) return
        if (browse != null) browse = null else onDismiss()
    }
    // 兼容系统将返回手势发给活动的情况，避免外层导航先弹出详情页。
    BackHandler { back() }

    val currentBrowse = browse
    MetadataSheetScaffold(
        title = stringResource(
            if (currentBrowse == null) R.string.item_action_edit_images else R.string.metadata_images_search_title
        ),
        onDismiss = ::back,
        onBack = currentBrowse?.let { ::back },
        onSystemBack = ::back,
        canDismiss = !busy && currentBrowse == null,
        actions = {
            if (busy) {
                CircularProgressIndicator(strokeWidth = 2.dp, modifier = Modifier.size(20.dp))
                Spacer(Modifier.width(12.dp))
            }
        }
    ) {
        Box(modifier = Modifier.weight(1f)) {
            AnimatedContent(
                targetState = currentBrowse,
                transitionSpec = {
                    val forward = targetState != null
                    (slideInHorizontally { if (forward) it / 4 else -it / 4 } + fadeIn())
                        .togetherWith(slideOutHorizontally { if (forward) -it / 4 else it / 4 } + fadeOut())
                },
                label = "imageManagerPage"
            ) { page ->
                if (page == null) {
                    CurrentImagesPage(
                        itemId = itemId,
                        images = images,
                        showScreenshotsSection = supportsScreenshots,
                        loadError = loadError,
                        imageRevision = imageRevision,
                        enabled = !busy && loadError == null,
                        mediaRepository = mediaRepository,
                        onRetry = { reloadKey++ },
                        onSearch = { initial -> browse = RemoteBrowse(initial) },
                        onBatchDownload = { browse = RemoteBrowse(RemoteImageType.Primary, startBatchMode = true) },
                        onUploadSingle = { choosingUploadType = true },
                        onUploadBackdrop = { startUpload(RemoteImageType.Backdrop) },
                        onUploadScreenshot = { startUpload(RemoteImageType.Screenshot) },
                        onDelete = { pendingDelete = it },
                        onMove = { imageType, currentIndex, newIndex ->
                            if (currentIndex != newIndex) {
                                mutate { mediaRepository.updateItemImageIndex(itemId, imageType, currentIndex, newIndex) }
                            }
                        },
                        onRequestReorder = { pendingReorder = it }
                    )
                } else {
                    RemoteImagesPage(
                        itemId = itemId,
                        initialType = page.initial,
                        initialBatchMode = page.startBatchMode,
                        availableTypes = availableSearchTypes,
                        providerInfos = providerInfos,
                        downloadedKeys = downloadedUrls,
                        mediaRepository = mediaRepository,
                        applying = busy,
                        batchProgress = batchProgress,
                        onApply = { type, image ->
                            mutate(
                                keepBrowseOnSuccess = type.isMultiImage,
                                onSuccessExtra = {
                                    image.url?.takeIf { it.isNotBlank() }?.let { url ->
                                        downloadedUrls = downloadedUrls + "${type.apiValue}|$url"
                                    }
                                }
                            ) {
                                mediaRepository.downloadRemoteImage(itemId, type, image)
                            }
                        },
                        onBatchApply = { targets, onItemSucceeded ->
                            batchDownload(targets, onItemSucceeded)
                        }
                    )
                }
            }
            SnackbarHost(
                snackbar,
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .navigationBarsPadding()
            )
        }
    }

    pendingDelete?.let { image ->
        val type = remoteImageTypeOf(image.imageType)
        AlertDialog(
            onDismissRequest = { pendingDelete = null },
            title = { Text(stringResource(R.string.metadata_images_delete_title)) },
            text = { Text(stringResource(R.string.metadata_images_delete_message, type?.label() ?: image.imageType.orEmpty())) },
            confirmButton = {
                TextButton(onClick = {
                    pendingDelete = null
                    mutate {
                        mediaRepository.deleteItemImage(
                            itemId = itemId,
                            imageType = image.imageType.orEmpty(),
                            imageIndex = image.imageIndex
                        )
                    }
                }) {
                    Text(stringResource(R.string.delete), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = {
                TextButton(onClick = { pendingDelete = null }) { Text(stringResource(R.string.cancel)) }
            }
        )
    }

    pendingReorder?.let { reorder ->
        ReorderImageDialog(
            reorder = reorder,
            enabled = !busy,
            onDismiss = { pendingReorder = null },
            onSelectTargetIndex = { targetIndex ->
                pendingReorder = null
                if (targetIndex != reorder.currentIndex) {
                    mutate {
                        mediaRepository.updateItemImageIndex(
                            itemId = itemId,
                            imageType = reorder.imageType,
                            imageIndex = reorder.currentIndex,
                            newIndex = targetIndex
                        )
                    }
                }
            }
        )
    }

    if (choosingUploadType) {
        var selected by remember { mutableStateOf(RemoteImageType.Primary) }
        AlertDialog(
            onDismissRequest = { choosingUploadType = false },
            title = { Text(stringResource(R.string.metadata_images_upload_type)) },
            text = {
                Column(modifier = Modifier.verticalScroll(rememberScrollState())) {
                    singleUploadTypes.forEach { type ->
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(8.dp))
                                .selectable(
                                    selected = selected == type,
                                    role = Role.RadioButton,
                                    onClick = { selected = type }
                                )
                                .padding(vertical = 4.dp)
                        ) {
                            RadioButton(selected = selected == type, onClick = null)
                            Spacer(Modifier.width(12.dp))
                            Text(type.label())
                        }
                    }
                }
            },
            confirmButton = {
                Button(onClick = {
                    choosingUploadType = false
                    startUpload(selected)
                }) { Text(stringResource(R.string.metadata_images_choose_file)) }
            },
            dismissButton = {
                TextButton(onClick = { choosingUploadType = false }) { Text(stringResource(R.string.cancel)) }
            }
        )
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ReorderImageDialog(
    reorder: PendingReorder,
    enabled: Boolean,
    onDismiss: () -> Unit,
    onSelectTargetIndex: (Int) -> Unit
) {
    val firstIndex = reorder.groupIndexes.firstOrNull() ?: 0
    val lastIndex = reorder.groupIndexes.lastOrNull() ?: 0
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.metadata_images_reorder_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(
                    text = stringResource(
                        R.string.metadata_images_reorder_message,
                        reorder.label,
                        reorder.displayPosition + 1
                    ),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilledTonalButton(
                        enabled = enabled && reorder.currentIndex != firstIndex,
                        onClick = { onSelectTargetIndex(firstIndex) },
                        modifier = Modifier.weight(1f)
                    ) {
                        Text(stringResource(R.string.metadata_images_move_first), maxLines = 1)
                    }
                    FilledTonalButton(
                        enabled = enabled && reorder.currentIndex != lastIndex,
                        onClick = { onSelectTargetIndex(lastIndex) },
                        modifier = Modifier.weight(1f)
                    ) {
                        Text(stringResource(R.string.metadata_images_move_last), maxLines = 1)
                    }
                }
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    reorder.groupIndexes.forEachIndexed { pos, serverIndex ->
                        val isCurrent = serverIndex == reorder.currentIndex
                        FilterChip(
                            selected = isCurrent,
                            enabled = enabled && !isCurrent,
                            onClick = { onSelectTargetIndex(serverIndex) },
                            label = { Text(stringResource(R.string.metadata_images_position_label, pos + 1)) }
                        )
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) }
        }
    )
}

/** 读取本地图片；超过 [MAX_UPLOAD_BYTES] 或读取失败时返回 null。返回（字节, MIME）。 */
private fun readImage(context: Context, uri: Uri): Pair<ByteArray, String>? {
    val resolver = context.contentResolver
    val mime = resolver.getType(uri)?.takeIf { it.startsWith("image/") } ?: "image/jpeg"
    return runCatching {
        resolver.openInputStream(uri)?.use { input ->
            val bytes = input.readBytes()
            if (bytes.isEmpty() || bytes.size > MAX_UPLOAD_BYTES) null else bytes to mime
        }
    }.getOrNull()
}

private fun remoteImageTypeOf(apiValue: String?): RemoteImageType? =
    RemoteImageType.entries.firstOrNull { it.apiValue.equals(apiValue, ignoreCase = true) }

@Composable
private fun RemoteImageType.label(): String = stringResource(
    when (this) {
        RemoteImageType.Primary -> R.string.metadata_image_primary
        RemoteImageType.Backdrop -> R.string.metadata_image_backdrop
        RemoteImageType.Logo -> R.string.metadata_image_logo
        RemoteImageType.Thumb -> R.string.metadata_image_thumb
        RemoteImageType.Banner -> R.string.metadata_image_banner
        RemoteImageType.Art -> R.string.metadata_image_art
        RemoteImageType.Disc -> R.string.metadata_image_disc
        RemoteImageType.Box -> R.string.metadata_image_box
        RemoteImageType.BoxRear -> R.string.metadata_image_box_rear
        RemoteImageType.Menu -> R.string.metadata_image_menu
        RemoteImageType.Screenshot -> R.string.metadata_image_screenshot
    }
)

/** 远程图片网格的宽高比。 */
private val RemoteImageType.gridAspect: Float
    get() = when (this) {
        RemoteImageType.Primary, RemoteImageType.Box, RemoteImageType.BoxRear -> 2f / 3f
        RemoteImageType.Backdrop, RemoteImageType.Thumb, RemoteImageType.Art, RemoteImageType.Screenshot -> 16f / 9f
        RemoteImageType.Logo -> 16f / 7f
        RemoteImageType.Banner -> 5.4f
        RemoteImageType.Disc, RemoteImageType.Menu -> 1f
    }

private fun RemoteImageType.minCellWidth(landscape: Boolean): Dp = when (this) {
    RemoteImageType.Primary, RemoteImageType.Disc, RemoteImageType.Box, RemoteImageType.BoxRear, RemoteImageType.Menu ->
        if (landscape) 130.dp else 104.dp
    RemoteImageType.Banner -> 300.dp
    else -> if (landscape) 240.dp else 168.dp
}

private fun dimensionText(width: Int?, height: Int?): String? =
    if ((width ?: 0) > 0 && (height ?: 0) > 0) "$width × $height" else null

private fun RemoteImageProviderInfo.supports(type: RemoteImageType): Boolean {
    val supported = supportedImages ?: return true
    return supported.isEmpty() || supported.any { it.equals(type.apiValue, ignoreCase = true) }
}

private data class CurrentPreviewState(
    val group: List<ItemImageInfo>,
    val initialIndex: Int,
    val label: String
)

@Composable
private fun CurrentImagesPage(
    itemId: String,
    images: List<ItemImageInfo>?,
    showScreenshotsSection: Boolean,
    loadError: Throwable?,
    imageRevision: Long,
    enabled: Boolean,
    mediaRepository: MediaRepository,
    onRetry: () -> Unit,
    onSearch: (RemoteImageType) -> Unit,
    onBatchDownload: () -> Unit,
    onUploadSingle: () -> Unit,
    onUploadBackdrop: () -> Unit,
    onUploadScreenshot: () -> Unit,
    onDelete: (ItemImageInfo) -> Unit,
    onMove: (imageType: String, currentIndex: Int, newIndex: Int) -> Unit,
    onRequestReorder: (PendingReorder) -> Unit
) {
    when {
        loadError != null -> {
            CenteredBox {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    StatusText(errorText(loadError))
                    TextButton(onClick = onRetry) { Text(stringResource(R.string.image_action_retry)) }
                }
            }
            return
        }
        images == null -> {
            CenteredBox { CircularProgressIndicator() }
            return
        }
    }
    val all = images.orEmpty().filter { !it.imageType.isNullOrBlank() }
    val backdrops = all.filter { it.imageType.equals(RemoteImageType.Backdrop.apiValue, true) }
        .sortedBy { it.imageIndex ?: Int.MAX_VALUE }
    val screenshots = all.filter { it.imageType.equals(RemoteImageType.Screenshot.apiValue, true) }
        .sortedBy { it.imageIndex ?: Int.MAX_VALUE }
    val singles = all.filterNot {
        it.imageType.equals(RemoteImageType.Backdrop.apiValue, true) ||
            it.imageType.equals(RemoteImageType.Screenshot.apiValue, true) ||
            it.imageType.equals("Chapter", true)
    }.sortedBy { item ->
        val idx = RemoteImageType.entries.indexOfFirst { it.apiValue.equals(item.imageType, true) }
        if (idx < 0) 99 else idx
    }
    val singleGroups = singles.groupBy { it.imageType?.lowercase(Locale.ROOT) }
        .mapValues { (_, group) -> group.sortedBy { it.imageIndex ?: Int.MAX_VALUE } }
    val backdropLabel = stringResource(R.string.metadata_image_backdrop)
    val screenshotLabel = stringResource(R.string.metadata_image_screenshot)
    var preview by remember { mutableStateOf<CurrentPreviewState?>(null) }
    val landscape = LocalConfiguration.current.screenWidthDp > LocalConfiguration.current.screenHeightDp

    LazyVerticalGrid(
        columns = GridCells.Adaptive(if (landscape) 180.dp else 150.dp),
        contentPadding = PaddingValues(
            start = 16.dp,
            end = 16.dp,
            bottom = navigationBarBottomPadding(88.dp)
        ),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
        modifier = Modifier.fillMaxSize()
    ) {
        item(key = "banner:batch_download", span = { GridItemSpan(maxLineSpan) }) {
            FilledTonalButton(
                onClick = onBatchDownload,
                enabled = enabled,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 8.dp)
            ) {
                Icon(Icons.Rounded.Download, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.metadata_images_batch_entry))
            }
        }
        item(key = "header:images", span = { GridItemSpan(maxLineSpan) }) {
            SectionHeader(
                title = stringResource(R.string.metadata_images_section_images),
                onSearch = { onSearch(RemoteImageType.Primary) },
                onUpload = onUploadSingle,
                enabled = enabled
            )
        }
        if (singles.isEmpty()) {
            item(key = "empty:images", span = { GridItemSpan(maxLineSpan) }) {
                StatusText(stringResource(R.string.metadata_images_none))
            }
        }
        items(singles, key = { "img:${it.imageType}:${it.imageIndex}:${it.path}" }) { image ->
            val group = singleGroups[image.imageType?.lowercase(Locale.ROOT)].orEmpty()
            val position = group.indexOf(image).coerceAtLeast(0)
            val groupIndexes = group.mapIndexed { idx, info -> info.imageIndex ?: idx }
            val currentIndex = groupIndexes.getOrNull(position) ?: position
            val type = remoteImageTypeOf(image.imageType)
            val label = type?.label() ?: image.imageType.orEmpty()
            val canReorder = group.size > 1 && image.imageIndex != null
            CurrentImageCard(
                itemId = itemId,
                image = image,
                label = label,
                mediaRepository = mediaRepository,
                imageRevision = imageRevision,
                enabled = enabled,
                displayOrder = if (canReorder) position + 1 else null,
                onPreview = { preview = CurrentPreviewState(singles, singles.indexOf(image).coerceAtLeast(0), label) },
                onSearch = type?.let { { onSearch(it) } },
                onDelete = { onDelete(image) },
                onMoveEarlier = if (canReorder && position > 0) {
                    { onMove(image.imageType.orEmpty(), currentIndex, groupIndexes[position - 1]) }
                } else null,
                onMoveLater = if (canReorder && position < group.lastIndex) {
                    { onMove(image.imageType.orEmpty(), currentIndex, groupIndexes[position + 1]) }
                } else null,
                onOpenReorder = if (canReorder) {
                    {
                        onRequestReorder(
                            PendingReorder(
                                imageType = image.imageType.orEmpty(),
                                label = label,
                                currentIndex = currentIndex,
                                displayPosition = position,
                                groupIndexes = groupIndexes
                            )
                        )
                    }
                } else null
            )
        }

        item(key = "header:backdrops", span = { GridItemSpan(maxLineSpan) }) {
            SectionHeader(
                title = backdropLabel,
                onSearch = { onSearch(RemoteImageType.Backdrop) },
                onUpload = onUploadBackdrop,
                enabled = enabled,
                modifier = Modifier.padding(top = 12.dp)
            )
        }
        if (backdrops.isEmpty()) {
            item(key = "empty:backdrops", span = { GridItemSpan(maxLineSpan) }) {
                StatusText(stringResource(R.string.metadata_images_none))
            }
        }
        val backdropIndexes = backdrops.mapIndexed { idx, info -> info.imageIndex ?: idx }
        itemsIndexed(
            backdrops,
            key = { index, image -> "bd:$index:${image.imageIndex}:${image.imageTag.orEmpty()}:${image.path.orEmpty()}" }
        ) { position, image ->
            val currentIndex = backdropIndexes[position]
            val canReorder = backdrops.size > 1
            CurrentImageCard(
                itemId = itemId,
                image = image,
                label = backdropLabel,
                mediaRepository = mediaRepository,
                imageRevision = imageRevision,
                enabled = enabled,
                displayOrder = position + 1,
                onPreview = { preview = CurrentPreviewState(backdrops, position, backdropLabel) },
                onSearch = { onSearch(RemoteImageType.Backdrop) },
                onDelete = { onDelete(image) },
                onMoveEarlier = if (canReorder && position > 0) {
                    { onMove(RemoteImageType.Backdrop.apiValue, currentIndex, backdropIndexes[position - 1]) }
                } else null,
                onMoveLater = if (canReorder && position < backdrops.lastIndex) {
                    { onMove(RemoteImageType.Backdrop.apiValue, currentIndex, backdropIndexes[position + 1]) }
                } else null,
                onOpenReorder = if (canReorder) {
                    {
                        onRequestReorder(
                            PendingReorder(
                                imageType = RemoteImageType.Backdrop.apiValue,
                                label = backdropLabel,
                                currentIndex = currentIndex,
                                displayPosition = position,
                                groupIndexes = backdropIndexes
                            )
                        )
                    }
                } else null
            )
        }

        if (showScreenshotsSection) {
            item(key = "header:screenshots", span = { GridItemSpan(maxLineSpan) }) {
                SectionHeader(
                    title = screenshotLabel,
                    onSearch = { onSearch(RemoteImageType.Screenshot) },
                    onUpload = onUploadScreenshot,
                    enabled = enabled,
                    modifier = Modifier.padding(top = 12.dp)
                )
            }
            if (screenshots.isEmpty()) {
                item(key = "empty:screenshots", span = { GridItemSpan(maxLineSpan) }) {
                    StatusText(stringResource(R.string.metadata_images_none))
                }
            }
            val screenshotIndexes = screenshots.mapIndexed { idx, info -> info.imageIndex ?: idx }
            itemsIndexed(
                screenshots,
                key = { index, image -> "ss:$index:${image.imageIndex}:${image.imageTag.orEmpty()}:${image.path.orEmpty()}" }
            ) { position, image ->
                val currentIndex = screenshotIndexes[position]
                val canReorder = screenshots.size > 1
                CurrentImageCard(
                    itemId = itemId,
                    image = image,
                    label = screenshotLabel,
                    mediaRepository = mediaRepository,
                    imageRevision = imageRevision,
                    enabled = enabled,
                    displayOrder = position + 1,
                    onPreview = { preview = CurrentPreviewState(screenshots, position, screenshotLabel) },
                    onSearch = { onSearch(RemoteImageType.Screenshot) },
                    onDelete = { onDelete(image) },
                    onMoveEarlier = if (canReorder && position > 0) {
                        { onMove(RemoteImageType.Screenshot.apiValue, currentIndex, screenshotIndexes[position - 1]) }
                    } else null,
                    onMoveLater = if (canReorder && position < screenshots.lastIndex) {
                        { onMove(RemoteImageType.Screenshot.apiValue, currentIndex, screenshotIndexes[position + 1]) }
                    } else null,
                    onOpenReorder = if (canReorder) {
                        {
                            onRequestReorder(
                                PendingReorder(
                                    imageType = RemoteImageType.Screenshot.apiValue,
                                    label = screenshotLabel,
                                    currentIndex = currentIndex,
                                    displayPosition = position,
                                    groupIndexes = screenshotIndexes
                                )
                            )
                        }
                    } else null
                )
            }
        }
    }

    preview?.let { state ->
        ImageViewer(
            pageCount = state.group.size,
            initialPage = state.initialIndex,
            description = state.label,
            onDismiss = { preview = null }
        ) { page ->
            val target = state.group.getOrNull(page) ?: return@ImageViewer null
            rememberManagedImageUrl(itemId, target, 2560, imageRevision, mediaRepository)
        }
    }
}

@Composable
private fun SectionHeader(
    title: String,
    onSearch: () -> Unit,
    onUpload: () -> Unit,
    enabled: Boolean,
    modifier: Modifier = Modifier
) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        modifier = modifier.padding(top = 8.dp)
    ) {
        Text(text = title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
        FilledTonalButton(onClick = onSearch, enabled = enabled) {
            Icon(Icons.Rounded.Search, contentDescription = null, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
            Text(stringResource(R.string.metadata_images_search_title))
        }
        FilledTonalIconButton(onClick = onUpload, enabled = enabled) {
            Icon(Icons.Rounded.Add, contentDescription = stringResource(R.string.metadata_images_upload_type))
        }
    }
}

private val ItemImageInfo.apiPath: String
    get() = imageType.orEmpty() + (imageIndex?.let { "/$it" } ?: "")

@Composable
private fun rememberManagedImageUrl(
    itemId: String,
    image: ItemImageInfo,
    width: Int,
    imageRevision: Long,
    mediaRepository: MediaRepository
): String? {
    val url = rememberImageUrl(
        itemId, image.apiPath, width = width, quality = if (width > 480) 95 else 85,
        imageTag = image.imageTag, mediaRepository = mediaRepository
    ) ?: return null
    // 排序、删除或替换后服务端可能保留相同 tag 或不返回 tag；始终附带本地版本号以绕过 Coil 内存与磁盘缓存。
    return remember(url, imageRevision) {
        Uri.parse(url).buildUpon().appendQueryParameter("velaImageRevision", imageRevision.toString()).build().toString()
    }
}

/**
 * 当前图片卡片。统一 4:3 画框内按比例完整显示，竖封面和横向背景图在网格里对齐。
 * 多张背景图/截图支持 ←/→ 单步移动及点击序号胶囊直接置顶或指定位置。
 */
@Composable
private fun CurrentImageCard(
    itemId: String,
    image: ItemImageInfo,
    label: String,
    mediaRepository: MediaRepository,
    imageRevision: Long,
    enabled: Boolean,
    displayOrder: Int? = null,
    onPreview: () -> Unit,
    onSearch: (() -> Unit)? = null,
    onDelete: () -> Unit,
    onMoveEarlier: (() -> Unit)? = null,
    onMoveLater: (() -> Unit)? = null,
    onOpenReorder: (() -> Unit)? = null
) {
    val url = rememberManagedImageUrl(itemId, image, 480, imageRevision, mediaRepository)
    Surface(
        shape = RoundedCornerShape(16.dp),
        color = MaterialTheme.colorScheme.surfaceContainerHigh
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .aspectRatio(4f / 3f)
                    .background(MaterialTheme.colorScheme.surfaceContainerHighest)
                    .clickable(
                        enabled = url != null && enabled,
                        onClickLabel = stringResource(R.string.image_viewer_open),
                        onClick = onPreview
                    )
            ) {
                url?.let {
                    AsyncImage(
                        model = it,
                        contentDescription = label,
                        contentScale = ContentScale.Fit,
                        modifier = Modifier
                            .fillMaxSize()
                            .padding(6.dp)
                    )
                }
                if (displayOrder != null) {
                    val isFirst = displayOrder == 1
                    Surface(
                        color = if (isFirst) {
                            MaterialTheme.colorScheme.primaryContainer
                        } else {
                            MaterialTheme.colorScheme.surfaceContainerHighest.copy(alpha = 0.9f)
                        },
                        shape = RoundedCornerShape(8.dp),
                        modifier = Modifier
                            .align(Alignment.TopStart)
                            .padding(6.dp)
                    ) {
                        Text(
                            text = "#$displayOrder",
                            style = MaterialTheme.typography.labelSmall,
                            fontWeight = FontWeight.SemiBold,
                            color = if (isFirst) {
                                MaterialTheme.colorScheme.onPrimaryContainer
                            } else {
                                MaterialTheme.colorScheme.onSurface
                            },
                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                        )
                    }
                }
            }
            Text(
                text = label,
                style = MaterialTheme.typography.titleSmall,
                modifier = Modifier.padding(top = 8.dp)
            )
            dimensionText(image.width, image.height)?.let {
                Text(
                    text = it,
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
            Row {
                if (onSearch != null) {
                    IconButton(onClick = onSearch, enabled = enabled) {
                        Icon(Icons.Rounded.Search, contentDescription = stringResource(R.string.metadata_images_search_title))
                    }
                }
                IconButton(onClick = onDelete, enabled = enabled) {
                    Icon(Icons.Rounded.Delete, contentDescription = stringResource(R.string.delete))
                }
            }
            if (onMoveEarlier != null || onMoveLater != null || onOpenReorder != null) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(bottom = 4.dp)
                ) {
                    IconButton(onClick = { onMoveEarlier?.invoke() }, enabled = enabled && onMoveEarlier != null) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowBack, stringResource(R.string.metadata_images_move_earlier))
                    }
                    Surface(
                        onClick = { onOpenReorder?.invoke() },
                        enabled = enabled && onOpenReorder != null,
                        shape = RoundedCornerShape(10.dp),
                        color = MaterialTheme.colorScheme.secondaryContainer
                    ) {
                        Text(
                            text = "#${displayOrder ?: ((image.imageIndex ?: 0) + 1)}",
                            style = MaterialTheme.typography.labelMedium,
                            fontWeight = FontWeight.SemiBold,
                            color = MaterialTheme.colorScheme.onSecondaryContainer,
                            modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp)
                        )
                    }
                    IconButton(onClick = { onMoveLater?.invoke() }, enabled = enabled && onMoveLater != null) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowForward, stringResource(R.string.metadata_images_move_later))
                    }
                }
            }
        }
    }
}

/**
 * 远程图片搜索页：对齐 Emby/Jellyfin 网页端的图片搜索器，支持全类型切换、提供方筛选、
 * 服务端所有语言开关、本地语言快筛、代理/直连双回退缩略图、全屏缩放预览及自动分页。
 */
@Composable
private fun RemoteImagesPage(
    itemId: String,
    initialType: RemoteImageType,
    initialBatchMode: Boolean = false,
    availableTypes: List<RemoteImageType>,
    providerInfos: List<RemoteImageProviderInfo>,
    downloadedKeys: Set<String>,
    mediaRepository: MediaRepository,
    applying: Boolean,
    batchProgress: Pair<Int, Int>?,
    onApply: (RemoteImageType, RemoteImageInfo) -> Unit,
    onBatchApply: (List<BatchImageTarget>, (BatchImageTarget) -> Unit) -> Unit
) {
    val landscape = LocalConfiguration.current.screenWidthDp > LocalConfiguration.current.screenHeightDp
    var imageType by remember(initialType) { mutableStateOf(initialType) }
    var provider by remember(initialType) { mutableStateOf<String?>(null) }
    var allLanguages by remember { mutableStateOf(false) }
    var languageFilter by remember(imageType, provider, allLanguages) { mutableStateOf<String?>(null) }
    var resultProviders by remember(imageType) { mutableStateOf<List<String>>(emptyList()) }
    var result by remember(imageType, provider, allLanguages) { mutableStateOf<RemoteImageResult?>(null) }
    var error by remember(imageType, provider, allLanguages) { mutableStateOf<Throwable?>(null) }
    var loading by remember(imageType, provider, allLanguages) { mutableStateOf(true) }
    var nextIndex by remember(imageType, provider, allLanguages) { mutableIntStateOf(0) }
    var loadIndex by remember(imageType, provider, allLanguages) { mutableIntStateOf(0) }
    var retry by remember { mutableIntStateOf(0) }
    var pending by remember { mutableStateOf<RemoteImageInfo?>(null) }
    var fullscreenIndex by remember { mutableStateOf<Int?>(null) }
    var batchMode by remember(itemId, initialBatchMode) { mutableStateOf(initialBatchMode) }
    // 跨图片类型保留的批量下载队列：多图类型可多选，单图类型每种保留 1 张。
    val selectedTargets = remember(itemId) { mutableStateListOf<BatchImageTarget>() }
    val gridState = rememberLazyGridState()

    val providers = remember(providerInfos, resultProviders, imageType) {
        val fromInfo = providerInfos
            .filter { it.supports(imageType) }
            .mapNotNull { it.name?.takeIf(String::isNotBlank) }
        (fromInfo + resultProviders).distinct()
    }

    LaunchedEffect(itemId, imageType, provider, allLanguages, loadIndex, retry) {
        loading = true
        error = null
        mediaRepository.getRemoteImages(itemId, imageType, provider, allLanguages, loadIndex, REMOTE_IMAGE_PAGE_SIZE)
            .onSuccess { page ->
                val received = page.images.orEmpty()
                resultProviders = (resultProviders + page.providers.orEmpty()).distinct()
                nextIndex = loadIndex + received.size
                result = page.copy(
                    images = (result?.images.orEmpty() + received)
                        .filter { !it.url.isNullOrBlank() }
                        .distinctBy { it.providerName to it.url },
                    totalRecordCount = when {
                        received.isEmpty() -> nextIndex
                        page.totalRecordCount != null -> page.totalRecordCount
                        received.size == REMOTE_IMAGE_PAGE_SIZE -> nextIndex + 1
                        else -> nextIndex
                    }
                )
            }
            .onFailure { error = it }
        loading = false
    }

    val allImages = result?.images.orEmpty()
    val availableLanguages = remember(allImages) {
        allImages.map { image ->
            image.language?.trim()?.takeIf { it.isNotEmpty() }?.uppercase(Locale.ROOT) ?: LANGUAGE_FILTER_NONE
        }.distinct()
    }
    val filteredImages = remember(allImages, languageFilter) {
        val filter = languageFilter ?: return@remember allImages
        allImages.filter { image ->
            val lang = image.language?.trim()?.takeIf { it.isNotEmpty() }?.uppercase(Locale.ROOT) ?: LANGUAGE_FILTER_NONE
            lang == filter
        }
    }
    val hasMore = nextIndex < (result?.totalRecordCount ?: 0)
    val shouldAutoLoadMore by remember(hasMore, loading, error, filteredImages.size) {
        derivedStateOf {
            if (!hasMore || loading || error != null || filteredImages.isEmpty()) {
                false
            } else {
                val lastVisible = gridState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
                lastVisible >= (filteredImages.size - 4).coerceAtLeast(0)
            }
        }
    }
    LaunchedEffect(shouldAutoLoadMore, nextIndex) {
        if (shouldAutoLoadMore && loadIndex != nextIndex) {
            loadIndex = nextIndex
        }
    }

    Column(modifier = Modifier.fillMaxSize()) {
        if (availableTypes.size > 1) {
            ChipRow {
                availableTypes.forEach { type ->
                    FilterChip(
                        selected = imageType == type,
                        enabled = !applying,
                        onClick = {
                            if (imageType != type) {
                                imageType = type
                                provider = null
                            }
                        },
                        label = { Text(type.label()) }
                    )
                }
            }
        }
        ChipRow(modifier = Modifier.padding(top = 4.dp)) {
            FilterChip(
                selected = allLanguages,
                enabled = !applying,
                onClick = { allLanguages = !allLanguages },
                label = { Text(stringResource(R.string.metadata_images_all_languages)) }
            )
            FilterChip(
                selected = provider == null,
                enabled = !applying,
                onClick = { provider = null },
                label = { Text(stringResource(R.string.metadata_images_all_providers)) }
            )
            providers.forEach { name ->
                FilterChip(
                    selected = provider == name,
                    enabled = !applying,
                    onClick = { provider = name },
                    label = { Text(name) }
                )
            }
        }
        if (availableLanguages.size > 1) {
            ChipRow(modifier = Modifier.padding(top = 4.dp)) {
                FilterChip(
                    selected = languageFilter == null,
                    enabled = !applying,
                    onClick = { languageFilter = null },
                    label = { Text(stringResource(R.string.metadata_images_all_providers)) }
                )
                availableLanguages.forEach { code ->
                    FilterChip(
                        selected = languageFilter == code,
                        enabled = !applying,
                        onClick = { languageFilter = if (languageFilter == code) null else code },
                        label = {
                            Text(
                                if (code == LANGUAGE_FILTER_NONE) {
                                    stringResource(R.string.metadata_images_language_none)
                                } else {
                                    code
                                }
                            )
                        }
                    )
                }
            }
        }

        val totalCount = result?.totalRecordCount?.takeIf { it > 0 }
        val showBatchControls = filteredImages.isNotEmpty() || batchMode || selectedTargets.isNotEmpty()
        if ((totalCount != null && allImages.isNotEmpty()) || showBatchControls) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 4.dp)
            ) {
                if (totalCount != null && allImages.isNotEmpty()) {
                    Text(
                        text = stringResource(R.string.metadata_images_total_count, totalCount),
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.weight(1f)
                    )
                } else {
                    Spacer(Modifier.weight(1f))
                }
                if (showBatchControls) {
                    if (batchMode) {
                        if (imageType.isMultiImage && filteredImages.isNotEmpty()) {
                            TextButton(
                                enabled = !applying,
                                onClick = {
                                    val candidates = filteredImages.mapNotNull { img ->
                                        img.url?.takeIf(String::isNotBlank)?.let { url -> BatchImageTarget(imageType, img, url) }
                                    }
                                    val unadded = candidates.filter { it.key !in downloadedKeys }
                                    val pool = unadded.ifEmpty { candidates }
                                    pool.forEach { target ->
                                        if (selectedTargets.none { it.key == target.key }) selectedTargets.add(target)
                                    }
                                }
                            ) {
                                Text(stringResource(R.string.metadata_images_select_all))
                            }
                        }
                        if (selectedTargets.isNotEmpty()) {
                            TextButton(
                                enabled = !applying,
                                onClick = { selectedTargets.clear() }
                            ) {
                                Text(stringResource(R.string.metadata_images_clear_selection))
                            }
                        }
                    }
                    FilterChip(
                        selected = batchMode,
                        enabled = !applying,
                        onClick = {
                            batchMode = !batchMode
                            if (!batchMode) selectedTargets.clear()
                        },
                        label = {
                            Text(
                                stringResource(
                                    if (batchMode) R.string.metadata_images_batch_cancel else R.string.metadata_images_batch_select
                                )
                            )
                        }
                    )
                }
            }
        }
        if (batchMode && !imageType.isMultiImage) {
            Text(
                text = stringResource(R.string.metadata_images_batch_single_hint),
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 2.dp)
            )
        }

        Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
            when {
                loading && result == null -> CenteredBox { CircularProgressIndicator() }
                error != null && result == null -> CenteredBox {
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        StatusText(errorText(requireNotNull(error)))
                        TextButton(onClick = { retry++ }) { Text(stringResource(R.string.image_action_retry)) }
                    }
                }
                filteredImages.isEmpty() && !hasMore -> CenteredBox { StatusText(stringResource(R.string.metadata_images_empty)) }
                else -> LazyVerticalGrid(
                    state = gridState,
                    columns = GridCells.Adaptive(imageType.minCellWidth(landscape)),
                    contentPadding = PaddingValues(
                        start = 16.dp,
                        end = 16.dp,
                        top = 8.dp,
                        bottom = navigationBarBottomPadding(if (batchMode) 128.dp else 88.dp)
                    ),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                    modifier = Modifier.fillMaxSize()
                ) {
                    itemsIndexed(
                        items = filteredImages,
                        key = { index, image -> "${image.providerName}:${image.url}#$index" },
                        contentType = { _, _ -> imageType }
                    ) { index, image ->
                        val imageUrl = image.url?.takeIf { it.isNotBlank() }
                        val itemKey = imageUrl?.let { "${imageType.apiValue}|$it" }
                        val sameTypeSelected = selectedTargets.filter { it.type == imageType }
                        val selectionOrder = if (batchMode && itemKey != null) {
                            sameTypeSelected.indexOfFirst { it.key == itemKey }.takeIf { it >= 0 }?.plus(1)
                        } else {
                            null
                        }
                        RemoteImageCell(
                            image = image,
                            mediaRepository = mediaRepository,
                            aspect = imageType.gridAspect,
                            fitContent = imageType == RemoteImageType.Logo,
                            downloaded = itemKey != null && itemKey in downloadedKeys,
                            batchMode = batchMode,
                            showOrderNumber = imageType.isMultiImage,
                            selectionOrder = selectionOrder,
                            enabled = !applying,
                            onClick = {
                                if (batchMode) {
                                    if (imageUrl != null && itemKey != null) {
                                        val existingIndex = selectedTargets.indexOfFirst { it.key == itemKey }
                                        if (existingIndex >= 0) {
                                            selectedTargets.removeAt(existingIndex)
                                        } else {
                                            if (!imageType.isMultiImage) {
                                                selectedTargets.removeAll { it.type == imageType }
                                            }
                                            selectedTargets.add(BatchImageTarget(imageType, image, imageUrl))
                                        }
                                    }
                                } else {
                                    pending = image
                                }
                            },
                            onQuickDownload = { onApply(imageType, image) },
                            onFullscreen = { fullscreenIndex = index }
                        )
                    }
                    if (hasMore) {
                        item(key = "loadMore", span = { GridItemSpan(maxLineSpan) }) {
                            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                error?.let { StatusText(errorText(it)) }
                                if (loading) {
                                    CircularProgressIndicator(modifier = Modifier.size(24.dp))
                                } else {
                                    TextButton(
                                        enabled = !applying,
                                        onClick = {
                                            loading = true
                                            if (error != null) retry++ else loadIndex = nextIndex
                                        }
                                    ) {
                                        Text(stringResource(
                                            if (error != null) R.string.image_action_retry else R.string.metadata_images_load_more
                                        ))
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (batchMode || selectedTargets.isNotEmpty()) {
                val queuedTargets = selectedTargets.toList()
                Surface(
                    tonalElevation = 6.dp,
                    shadowElevation = 6.dp,
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .navigationBarsPadding()
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 12.dp)
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(12.dp),
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 10.dp)
                    ) {
                        if (batchProgress != null) {
                            CircularProgressIndicator(strokeWidth = 2.dp, modifier = Modifier.size(18.dp))
                            Text(
                                text = stringResource(
                                    R.string.metadata_images_batch_downloading,
                                    batchProgress.first,
                                    batchProgress.second
                                ),
                                style = MaterialTheme.typography.bodyMedium,
                                modifier = Modifier.weight(1f)
                            )
                        } else {
                            Text(
                                text = stringResource(R.string.metadata_images_selected_count, queuedTargets.size),
                                style = MaterialTheme.typography.bodyMedium,
                                modifier = Modifier.weight(1f)
                            )
                        }
                        Button(
                            enabled = !applying && queuedTargets.isNotEmpty(),
                            onClick = {
                                onBatchApply(queuedTargets) { succeeded ->
                                    selectedTargets.removeAll { it.key == succeeded.key }
                                }
                            }
                        ) {
                            Icon(Icons.Rounded.Download, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.metadata_images_batch_download, queuedTargets.size))
                        }
                    }
                }
            }
        }
    }

    pending?.let { image ->
        val previewIndex = filteredImages.indexOf(image).takeIf { it >= 0 }
        AlertDialog(
            onDismissRequest = { if (!applying) pending = null },
            title = { Text(stringResource(R.string.metadata_images_set_title, imageType.label())) },
            text = {
                Column {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .aspectRatio(imageType.gridAspect.coerceIn(0.6f, 2.4f))
                            .clip(RoundedCornerShape(12.dp))
                            .background(MaterialTheme.colorScheme.surfaceContainerHighest)
                            .clickable(enabled = previewIndex != null) {
                                previewIndex?.let { idx ->
                                    pending = null
                                    fullscreenIndex = idx
                                }
                            }
                    ) {
                        RemotePreviewImage(
                            rawUrl = image.url ?: image.thumbnailUrl,
                            mediaRepository = mediaRepository,
                            contentDescription = null,
                            contentScale = ContentScale.Fit,
                            modifier = Modifier.fillMaxSize()
                        )
                        if (previewIndex != null) {
                            Surface(
                                shape = CircleShape,
                                color = MaterialTheme.colorScheme.surface.copy(alpha = 0.78f),
                                modifier = Modifier
                                    .align(Alignment.BottomEnd)
                                    .padding(8.dp)
                            ) {
                                Icon(
                                    imageVector = Icons.Rounded.Fullscreen,
                                    contentDescription = stringResource(R.string.image_viewer_open),
                                    modifier = Modifier
                                        .padding(6.dp)
                                        .size(18.dp)
                                )
                            }
                        }
                    }
                    Text(
                        text = imageMetaLine(image, stringResource(R.string.metadata_images_language_none)),
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(top = 8.dp)
                    )
                }
            },
            confirmButton = {
                Button(
                    enabled = !applying,
                    onClick = {
                        pending = null
                        onApply(imageType, image)
                    }
                ) {
                    Text(stringResource(R.string.metadata_apply))
                }
            },
            dismissButton = {
                TextButton(enabled = !applying, onClick = { pending = null }) {
                    Text(stringResource(R.string.cancel))
                }
            }
        )
    }

    fullscreenIndex?.let { initialPage ->
        ImageViewer(
            pageCount = filteredImages.size,
            initialPage = initialPage,
            description = imageType.label(),
            onDismiss = { fullscreenIndex = null }
        ) { page ->
            val target = filteredImages.getOrNull(page) ?: return@ImageViewer null
            val urls = rememberRemoteImagePreviewUrls(target.url ?: target.thumbnailUrl, mediaRepository)
            urls?.first
        }
    }
}

@Composable
private fun ChipRow(modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        content()
    }
}

private fun imageMetaLine(image: RemoteImageInfo, noLanguageLabel: String? = null): String {
    val ratingText = image.communityRating?.takeIf { it > 0.0 }?.let { rating ->
        val base = String.format(Locale.US, "★ %.1f", rating)
        val votes = image.voteCount?.takeIf { it > 0 }
        if (votes != null) "$base ($votes)" else base
    }
    val languageText = image.language?.trim()?.takeIf { it.isNotEmpty() }?.uppercase(Locale.ROOT)
        ?: noLanguageLabel
    return listOfNotNull(
        image.providerName?.takeIf { it.isNotBlank() },
        dimensionText(image.width, image.height),
        languageText,
        ratingText
    ).joinToString(" · ")
}

/**
 * 单张远程图片卡片：优先通过代理/直连回退加载缩略图，提供点击预览、全屏放大及快捷下载按钮。
 */
@Composable
private fun RemoteImageCell(
    image: RemoteImageInfo,
    mediaRepository: MediaRepository,
    aspect: Float,
    fitContent: Boolean,
    downloaded: Boolean,
    batchMode: Boolean,
    showOrderNumber: Boolean = true,
    selectionOrder: Int?,
    enabled: Boolean,
    onClick: () -> Unit,
    onQuickDownload: () -> Unit,
    onFullscreen: () -> Unit
) {
    val isSelected = selectionOrder != null
    Column {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(aspect)
                .clip(RoundedCornerShape(12.dp))
                .background(MaterialTheme.colorScheme.surfaceContainerHighest)
                .border(
                    width = if (isSelected || downloaded) 2.dp else 1.dp,
                    color = when {
                        isSelected -> MaterialTheme.colorScheme.primary
                        downloaded -> MaterialTheme.colorScheme.secondary
                        else -> MaterialTheme.colorScheme.outlineVariant
                    },
                    shape = RoundedCornerShape(12.dp)
                )
                .clickable(enabled = enabled, onClick = onClick)
        ) {
            RemotePreviewImage(
                rawUrl = image.thumbnailUrl?.takeIf { it.isNotBlank() } ?: image.url,
                mediaRepository = mediaRepository,
                contentDescription = null,
                contentScale = if (fitContent) ContentScale.Fit else ContentScale.Crop,
                modifier = Modifier
                    .fillMaxSize()
                    .padding(if (fitContent) 8.dp else 0.dp)
            )
            if (batchMode) {
                Surface(
                    shape = CircleShape,
                    color = if (isSelected) {
                        MaterialTheme.colorScheme.primary
                    } else {
                        MaterialTheme.colorScheme.surface.copy(alpha = 0.72f)
                    },
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(6.dp)
                        .size(24.dp)
                        .border(
                            width = 1.5.dp,
                            color = if (isSelected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outline,
                            shape = CircleShape
                        )
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        if (selectionOrder != null) {
                            if (showOrderNumber) {
                                Text(
                                    text = selectionOrder.toString(),
                                    style = MaterialTheme.typography.labelSmall,
                                    fontWeight = FontWeight.Bold,
                                    color = MaterialTheme.colorScheme.onPrimary
                                )
                            } else {
                                Icon(
                                    imageVector = Icons.Rounded.Check,
                                    contentDescription = null,
                                    tint = MaterialTheme.colorScheme.onPrimary,
                                    modifier = Modifier.size(14.dp)
                                )
                            }
                        }
                    }
                }
            }
            if (downloaded) {
                Surface(
                    shape = CircleShape,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(6.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Check,
                        contentDescription = stringResource(R.string.metadata_images_downloaded),
                        tint = MaterialTheme.colorScheme.onPrimary,
                        modifier = Modifier
                            .padding(4.dp)
                            .size(14.dp)
                    )
                }
            }
            Row(
                horizontalArrangement = Arrangement.spacedBy(4.dp),
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(6.dp)
            ) {
                Surface(
                    onClick = onFullscreen,
                    enabled = enabled,
                    shape = CircleShape,
                    color = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.86f)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Fullscreen,
                        contentDescription = stringResource(R.string.image_viewer_open),
                        tint = MaterialTheme.colorScheme.onSurface,
                        modifier = Modifier
                            .padding(6.dp)
                            .size(16.dp)
                    )
                }
                if (!batchMode) {
                    Surface(
                        onClick = onQuickDownload,
                        enabled = enabled,
                        shape = CircleShape,
                        color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.92f)
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.Download,
                            contentDescription = stringResource(R.string.metadata_images_download),
                            tint = MaterialTheme.colorScheme.onPrimaryContainer,
                            modifier = Modifier
                                .padding(6.dp)
                                .size(16.dp)
                        )
                    }
                }
            }
        }
        Spacer(Modifier.height(4.dp))
        Text(
            text = imageMetaLine(image),
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 2.dp)
        )
    }
}
