package com.vela.app.ui.screens.player

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import kotlin.math.abs

/**
 * 进度拖动缩略图的本地持久化磁盘 LRU 缓存。
 *
 * STRM / 网盘直链没有服务器 Trickplay/BIF 时，拉取并解码视频流关键帧节点需要网络 Range 与硬解开销；
 * 将 320px 预览 JPEG 按 `(sourceKey, keyframeMs)` 落盘保存，回拖或重新打开同一影片时可零网络秒出图。
 */
internal class ScrubThumbnailDiskCache(context: Context) {
    private val rootDir = File(context.applicationContext.cacheDir, CACHE_DIR_NAME)
    private val lock = Any()

    /**
     * 查找该片源在 [toleranceMs] 内最接近 [positionMs] 的已落盘缩略图。
     */
    fun get(sourceKey: String, positionMs: Long, toleranceMs: Long = EXACT_TOLERANCE_MS): ScrubFrame? {
        if (sourceKey.isBlank()) return null
        val match = synchronized(lock) {
            val dir = sourceDir(sourceKey)
            if (!dir.isDirectory) return null
            val files = dir.listFiles() ?: return null
            var bestFile: File? = null
            var bestMs = -1L
            var bestDelta = Long.MAX_VALUE
            for (file in files) {
                val name = file.name
                if (!name.endsWith(EXT)) continue
                val keyMs = name.removeSuffix(EXT).toLongOrNull() ?: continue
                val delta = abs(keyMs - positionMs)
                if (delta <= toleranceMs && delta < bestDelta) {
                    bestDelta = delta
                    bestMs = keyMs
                    bestFile = file
                }
            }
            if (bestFile == null) return null
            bestFile.setLastModified(System.currentTimeMillis())
            dir.setLastModified(System.currentTimeMillis())
            bestFile to bestMs
        }
        val (file, keyMs) = match
        val opts = BitmapFactory.Options().apply { inPreferredConfig = Bitmap.Config.RGB_565 }
        val bitmap = runCatching { BitmapFactory.decodeFile(file.absolutePath, opts) }.getOrNull() ?: return null
        return ScrubFrame(bitmap, keyMs)
    }

    /**
     * 原子写入一张缩略图 JPEG，并在超出容量预算时按最久未用淘汰旧片源/旧帧。
     */
    fun put(sourceKey: String, keyframeMs: Long, bitmap: Bitmap) {
        if (sourceKey.isBlank() || bitmap.isRecycled) return
        val target = synchronized(lock) {
            val dir = sourceDir(sourceKey)
            if (!dir.exists() && !dir.mkdirs()) return
            dir.setLastModified(System.currentTimeMillis())
            File(dir, "${keyframeMs.coerceAtLeast(0L)}$EXT")
        }
        if (target.exists() && target.length() > 0L) return
        val temp = File(target.parentFile, "${target.name}.tmp")
        val ok = runCatching {
            FileOutputStream(temp).use { out ->
                bitmap.compress(Bitmap.CompressFormat.JPEG, JPEG_QUALITY, out)
            }
            temp.renameTo(target)
        }.getOrDefault(false)
        if (!ok) {
            temp.delete()
            return
        }
        synchronized(lock) {
            pruneLocked()
        }
    }

    private fun sourceDir(sourceKey: String): File = File(rootDir, hashKey(sourceKey))

    private fun pruneLocked() {
        val dirs = rootDir.listFiles()?.filter { it.isDirectory } ?: return
        var totalBytes = 0L
        val allFiles = ArrayList<File>(256)
        for (dir in dirs) {
            val children = dir.listFiles() ?: continue
            for (child in children) {
                if (child.isFile) {
                    totalBytes += child.length()
                    allFiles += child
                }
            }
        }
        if (totalBytes <= MAX_CACHE_BYTES && dirs.size <= MAX_SOURCE_DIRS) return

        // 先按片源目录最久未用清理超出上限的目录。
        if (dirs.size > MAX_SOURCE_DIRS) {
            dirs.sortedBy { it.lastModified() }
                .take(dirs.size - MAX_SOURCE_DIRS)
                .forEach { oldDir ->
                    oldDir.listFiles()?.forEach { child ->
                        totalBytes -= child.length()
                        child.delete()
                    }
                    oldDir.delete()
                }
        }
        if (totalBytes <= MAX_CACHE_BYTES) return

        // 再按单帧文件最久未用裁剪至预算内。
        allFiles.filter { it.exists() }
            .sortedBy { it.lastModified() }
            .forEach { file ->
                if (totalBytes <= TARGET_CACHE_BYTES) return
                val len = file.length()
                if (file.delete()) totalBytes -= len
            }
    }

    private companion object {
        private const val CACHE_DIR_NAME = "scrub_thumbs"
        private const val EXT = ".jpg"
        private const val JPEG_QUALITY = 78
        private const val EXACT_TOLERANCE_MS = 2_000L
        private const val MAX_CACHE_BYTES = 32L * 1024L * 1024L
        private const val TARGET_CACHE_BYTES = 24L * 1024L * 1024L
        private const val MAX_SOURCE_DIRS = 48

        private fun hashKey(raw: String): String {
            val digest = MessageDigest.getInstance("SHA-256").digest(raw.toByteArray(Charsets.UTF_8))
            val sb = StringBuilder(32)
            for (i in 0 until 16) {
                val v = digest[i].toInt() and 0xFF
                sb.append(HEX[v ushr 4]).append(HEX[v and 0x0F])
            }
            return sb.toString()
        }

        private const val HEX = "0123456789abcdef"
    }
}
