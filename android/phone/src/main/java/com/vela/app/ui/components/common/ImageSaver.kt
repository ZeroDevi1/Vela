package com.vela.app.ui.components.common

import android.Manifest
import android.content.ContentValues
import android.content.Context
import android.content.pm.PackageManager
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.isSecondaryPressed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import coil3.SingletonImageLoader
import com.vela.shared.R
import com.vela.shared.util.image.ImageLoaderConfig
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.Request
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

internal sealed interface ImageSaveResult {
    data object Saved : ImageSaveResult
    data object PermissionRequired : ImageSaveResult
    data class Failed(val reason: String? = null) : ImageSaveResult
}

internal object ImageSaver {
    private data class ImageFormat(val mimeType: String, val extension: String)

    /**
     * 读取图片原始字节（优先命中 Coil 磁盘缓存，未命中则复用已认证 OkHttpClient 下载）并保存到系统相册 `Pictures/Vela`。
     */
    suspend fun saveToDevice(
        context: Context,
        url: String,
        suggestedName: String? = null
    ): ImageSaveResult = withContext(Dispatchers.IO) {
        val appContext = context.applicationContext
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q &&
            ContextCompat.checkSelfPermission(
                appContext,
                Manifest.permission.WRITE_EXTERNAL_STORAGE
            ) != PackageManager.PERMISSION_GRANTED
        ) {
            return@withContext ImageSaveResult.PermissionRequired
        }

        val bytes = readImageBytes(appContext, url)
            ?.takeIf { it.isNotEmpty() }
            ?: return@withContext ImageSaveResult.Failed()

        val format = detectFormat(bytes)
        val baseName = sanitizeBaseName(suggestedName)
        val fileName = "$baseName.${format.extension}"

        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                saveWithMediaStore(appContext, bytes, fileName, format.mimeType)
            } else {
                saveLegacyPictures(appContext, bytes, fileName, format.mimeType)
            }
        }.fold(
            onSuccess = { saved -> if (saved) ImageSaveResult.Saved else ImageSaveResult.Failed() },
            onFailure = { error -> ImageSaveResult.Failed(error.message) }
        )
    }

    private fun readImageBytes(context: Context, url: String): ByteArray? {
        if (url.startsWith("file://", ignoreCase = true) || url.startsWith("content://", ignoreCase = true)) {
            return runCatching {
                context.contentResolver.openInputStream(Uri.parse(url))?.use { it.readBytes() }
            }.getOrNull()
        }

        // 优先从 Coil 磁盘缓存读取原始字节，避免重复网络请求。
        val diskCache = SingletonImageLoader.get(context).diskCache
        if (diskCache != null) {
            val cached = runCatching {
                diskCache.openSnapshot(url)?.use { snapshot ->
                    snapshot.data.toFile().readBytes()
                }
            }.getOrNull()
            if (cached != null && cached.isNotEmpty()) return cached
        }

        val client = ImageLoaderConfig.getImageHttpClient(context)
        return runCatching {
            val request = Request.Builder().url(url).build()
            client.newCall(request).execute().use { response ->
                if (!response.isSuccessful) return@use null
                response.body.bytes()
            }
        }.getOrNull()
    }

    private fun saveWithMediaStore(
        context: Context,
        bytes: ByteArray,
        fileName: String,
        mimeType: String
    ): Boolean {
        val resolver = context.contentResolver
        val values = ContentValues().apply {
            put(MediaStore.Images.Media.DISPLAY_NAME, fileName)
            put(MediaStore.Images.Media.MIME_TYPE, mimeType)
            put(MediaStore.Images.Media.RELATIVE_PATH, "${Environment.DIRECTORY_PICTURES}/Vela")
            put(MediaStore.Images.Media.IS_PENDING, 1)
        }
        val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: return false
        return try {
            resolver.openOutputStream(uri)?.use { out ->
                out.write(bytes)
                out.flush()
            } ?: run {
                resolver.delete(uri, null, null)
                return false
            }
            val complete = ContentValues().apply {
                put(MediaStore.Images.Media.IS_PENDING, 0)
            }
            resolver.update(uri, complete, null, null)
            true
        } catch (t: Throwable) {
            resolver.delete(uri, null, null)
            throw t
        }
    }

    @Suppress("DEPRECATION")
    private fun saveLegacyPictures(
        context: Context,
        bytes: ByteArray,
        fileName: String,
        mimeType: String
    ): Boolean {
        val picturesDir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES)
        val velaDir = File(picturesDir, "Vela")
        if (!velaDir.exists() && !velaDir.mkdirs()) return false
        var target = File(velaDir, fileName)
        if (target.exists()) {
            val stem = fileName.substringBeforeLast('.')
            val ext = fileName.substringAfterLast('.', "jpg")
            target = File(velaDir, "${stem}_${System.currentTimeMillis()}.$ext")
        }
        target.writeBytes(bytes)
        MediaScannerConnection.scanFile(context, arrayOf(target.absolutePath), arrayOf(mimeType), null)
        return true
    }

    private fun detectFormat(bytes: ByteArray): ImageFormat {
        if (bytes.size >= 8 &&
            bytes[0] == 0x89.toByte() && bytes[1] == 0x50.toByte() &&
            bytes[2] == 0x4E.toByte() && bytes[3] == 0x47.toByte()
        ) {
            return ImageFormat("image/png", "png")
        }
        if (bytes.size >= 3 &&
            bytes[0] == 0xFF.toByte() && bytes[1] == 0xD8.toByte() && bytes[2] == 0xFF.toByte()
        ) {
            return ImageFormat("image/jpeg", "jpg")
        }
        if (bytes.size >= 12 &&
            bytes[0] == 'R'.code.toByte() && bytes[1] == 'I'.code.toByte() &&
            bytes[2] == 'F'.code.toByte() && bytes[3] == 'F'.code.toByte() &&
            bytes[8] == 'W'.code.toByte() && bytes[9] == 'E'.code.toByte() &&
            bytes[10] == 'B'.code.toByte() && bytes[11] == 'P'.code.toByte()
        ) {
            return ImageFormat("image/webp", "webp")
        }
        if (bytes.size >= 6 &&
            bytes[0] == 'G'.code.toByte() && bytes[1] == 'I'.code.toByte() && bytes[2] == 'F'.code.toByte()
        ) {
            return ImageFormat("image/gif", "gif")
        }
        if (bytes.size >= 12 &&
            bytes[4] == 'f'.code.toByte() && bytes[5] == 't'.code.toByte() &&
            bytes[6] == 'y'.code.toByte() && bytes[7] == 'p'.code.toByte()
        ) {
            val brand = String(bytes, 8, 4, Charsets.US_ASCII)
            if (brand.startsWith("heic") || brand.startsWith("heix") || brand.startsWith("mif1")) {
                return ImageFormat("image/heic", "heic")
            }
            if (brand.startsWith("avif")) {
                return ImageFormat("image/avif", "avif")
            }
        }
        return ImageFormat("image/jpeg", "jpg")
    }

    private fun sanitizeBaseName(suggestedName: String?): String {
        val timestamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(Date())
        val cleaned = suggestedName
            ?.trim()
            ?.replace(Regex("[\\\\/:*?\"<>|\\r\\n]+"), "_")
            ?.trim('.', ' ', '_')
            ?.take(64)
        return if (!cleaned.isNullOrBlank()) "${cleaned}_$timestamp" else "Vela_$timestamp"
    }
}

/**
 * 记住一个可直接调用的「保存图片到设备」动作：自动处理旧版 Android 存储权限请求与保存结果 Toast 反馈。
 */
@Composable
internal fun rememberImageSaveAction(): (url: String, suggestedName: String?) -> Unit {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var pendingSave by remember { mutableStateOf<Pair<String, String?>?>(null) }

    fun performSave(url: String, suggestedName: String?) {
        scope.launch {
            when (ImageSaver.saveToDevice(context, url, suggestedName)) {
                ImageSaveResult.Saved -> {
                    Toast.makeText(
                        context,
                        context.getString(R.string.image_save_success),
                        Toast.LENGTH_SHORT
                    ).show()
                }
                ImageSaveResult.PermissionRequired -> {
                    Toast.makeText(
                        context,
                        context.getString(R.string.image_save_permission_denied),
                        Toast.LENGTH_SHORT
                    ).show()
                }
                is ImageSaveResult.Failed -> {
                    Toast.makeText(
                        context,
                        context.getString(R.string.image_save_failed),
                        Toast.LENGTH_SHORT
                    ).show()
                }
            }
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) { granted ->
        val pending = pendingSave
        pendingSave = null
        if (granted && pending != null) {
            performSave(pending.first, pending.second)
        } else {
            Toast.makeText(
                context,
                context.getString(R.string.image_save_permission_denied),
                Toast.LENGTH_SHORT
            ).show()
        }
    }

    return remember(context, scope, permissionLauncher) {
        { url: String, suggestedName: String? ->
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q &&
                ContextCompat.checkSelfPermission(
                    context,
                    Manifest.permission.WRITE_EXTERNAL_STORAGE
                ) != PackageManager.PERMISSION_GRANTED
            ) {
                pendingSave = url to suggestedName
                permissionLauncher.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
            } else {
                performSave(url, suggestedName)
            }
        }
    }
}

/** 兼容平板/桌面模式外接鼠标右键触发图片保存菜单。 */
internal fun Modifier.onSecondaryClick(
    enabled: Boolean = true,
    onSecondaryClick: () -> Unit
): Modifier = if (!enabled) {
    this
} else {
    pointerInput(onSecondaryClick) {
        awaitPointerEventScope {
            while (true) {
                val event = awaitPointerEvent()
                if (event.type == PointerEventType.Press && event.buttons.isSecondaryPressed) {
                    event.changes.forEach { it.consume() }
                    onSecondaryClick()
                }
            }
        }
    }
}

/**
 * 嵌入全屏 `ImageViewer` 内的深色底部操作栏，避免在 Dialog 内嵌套第二个系统窗口导致边缘异常。
 */
@Composable
internal fun ImageSaveOverlaySheet(
    onSave: () -> Unit,
    onDismiss: () -> Unit
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.45f))
            .clickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = null,
                onClick = onDismiss
            ),
        contentAlignment = Alignment.BottomCenter
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 16.dp, vertical = 14.dp)
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = {}
                ),
            shape = RoundedCornerShape(20.dp),
            color = Color(0xFF1C1E26),
            tonalElevation = 6.dp
        ) {
            Column(modifier = Modifier.fillMaxWidth()) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable {
                            onDismiss()
                            onSave()
                        }
                        .padding(horizontal = 20.dp, vertical = 16.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Download,
                        contentDescription = null,
                        tint = Color.White,
                        modifier = Modifier.size(22.dp)
                    )
                    Spacer(modifier = Modifier.width(14.dp))
                    Text(
                        text = stringResource(R.string.image_save_action),
                        color = Color.White,
                        fontSize = 16.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
                HorizontalDivider(color = Color.White.copy(alpha = 0.10f))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(onClick = onDismiss)
                        .padding(vertical = 15.dp),
                    contentAlignment = Alignment.Center
                ) {
                    Text(
                        text = stringResource(R.string.image_save_cancel),
                        color = Color.White.copy(alpha = 0.72f),
                        fontSize = 15.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
            }
        }
    }
}

/**
 * 常规页面长按/右键图片时弹出的轻量保存底部面板。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ImageSaveBottomSheet(
    onSave: () -> Unit,
    onDismiss: () -> Unit
) {
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    val scheme = MaterialTheme.colorScheme
    VelaModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = scheme.surfaceContainerLow,
        scrimColor = Color.Black.copy(alpha = 0.48f),
        shape = RoundedCornerShape(topStart = 24.dp, topEnd = 24.dp)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp, vertical = 8.dp)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .clickable {
                        onDismiss()
                        onSave()
                    }
                    .padding(horizontal = 14.dp, vertical = 15.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Icon(
                    imageVector = Icons.Rounded.Download,
                    contentDescription = null,
                    tint = scheme.onSurface,
                    modifier = Modifier.size(22.dp)
                )
                Spacer(modifier = Modifier.width(14.dp))
                Text(
                    text = stringResource(R.string.image_save_action),
                    color = scheme.onSurface,
                    fontSize = 16.sp,
                    fontWeight = FontWeight.Medium
                )
            }
            Spacer(modifier = Modifier.height(12.dp))
        }
    }
}
