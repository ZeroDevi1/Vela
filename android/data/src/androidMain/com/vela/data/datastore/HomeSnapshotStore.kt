package com.vela.data.datastore

import android.util.AtomicFile
import com.vela.data.model.BaseItemDto
import com.vela.data.model.HomeLibrarySectionData
import com.vela.data.model.PersistedHomeSnapshot
import com.vela.data.network.VelaJson
import kotlinx.coroutines.Dispatchers
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.nio.charset.StandardCharsets

class HomeSnapshotStore(
    private val filesDir: File
) {
    private val homeSnapshotMutex = Mutex()
    private val homeSnapshotFileName = "VelaSnapshot.json"

    // 只保留本仓库刚读写的最后一份快照，写入和清空时同步失效。
    @Volatile private var cached: PersistedHomeSnapshot? = null

    fun getPersistedHomeSnapshot(): PersistedHomeSnapshot? {
        return runCatching {
            readSnapshot(getHomeSnapshotFile())
        }.getOrNull()
    }

    suspend fun loadPersistedHomeSnapshot(
        expectedSnapshotKey: String,
        maxAgeMs: Long? = null
    ): PersistedHomeSnapshot? {
        return withContext(Dispatchers.IO) {
            homeSnapshotMutex.withLock {
                runCatching {
                    val parsed = readSnapshot(getHomeSnapshotFile()) ?: return@runCatching null
                    val isExpired = maxAgeMs?.let { ttl ->
                        System.currentTimeMillis() - parsed.updatedAt > ttl
                    } ?: false
                    val keyMismatch = parsed.snapshotKey != expectedSnapshotKey
                    if (isExpired || keyMismatch) null else parsed
                }.getOrNull()
            }
        }
    }

    suspend fun persistHomeSnapshot(
        snapshotKey: String,
        featuredHomeItems: List<BaseItemDto>? = null,
        continueWatchingItems: List<BaseItemDto>? = null,
        nextUpItems: List<BaseItemDto>? = null,
        homeLibrarySections: List<HomeLibrarySectionData>? = null,
        myMediaLibraries: List<BaseItemDto>? = null,
        username: String? = null,
        serverName: String? = null,
        serverUrl: String? = null,
        profileImageUrl: String? = null,
        isAdministrator: Boolean? = null,
        isVideoTranscodingAllowed: Boolean? = null,
        isAudioTranscodingAllowed: Boolean? = null,
        isSyncTranscodingAllowed: Boolean? = null
    ) {
        withContext(Dispatchers.IO) {
            homeSnapshotMutex.withLock {
                runCatching {
                    val file = getHomeSnapshotFile()
                    val existing = readSnapshot(file)
                    val sameSessionSnapshot = existing?.takeIf { it.snapshotKey == snapshotKey }
                    val next = PersistedHomeSnapshot(
                        snapshotKey = snapshotKey,
                        updatedAt = System.currentTimeMillis(),
                        featuredHomeItems = featuredHomeItems ?: sameSessionSnapshot?.featuredHomeItems.orEmpty(),
                        continueWatchingItems = continueWatchingItems ?: sameSessionSnapshot?.continueWatchingItems.orEmpty(),
                        nextUpItems = nextUpItems ?: sameSessionSnapshot?.nextUpItems.orEmpty(),
                        homeLibrarySections = homeLibrarySections ?: sameSessionSnapshot?.homeLibrarySections.orEmpty(),
                        myMediaLibraries = myMediaLibraries ?: sameSessionSnapshot?.myMediaLibraries.orEmpty(),
                        username = username ?: sameSessionSnapshot?.username,
                        serverName = serverName ?: sameSessionSnapshot?.serverName,
                        serverUrl = serverUrl ?: sameSessionSnapshot?.serverUrl,
                        profileImageUrl = profileImageUrl ?: sameSessionSnapshot?.profileImageUrl,
                        isAdministrator = isAdministrator ?: sameSessionSnapshot?.isAdministrator,
                        isVideoTranscodingAllowed = isVideoTranscodingAllowed
                            ?: sameSessionSnapshot?.isVideoTranscodingAllowed,
                        isAudioTranscodingAllowed = isAudioTranscodingAllowed
                            ?: sameSessionSnapshot?.isAudioTranscodingAllowed,
                        isSyncTranscodingAllowed = isSyncTranscodingAllowed
                            ?: sameSessionSnapshot?.isSyncTranscodingAllowed
                    )
                    writeSnapshotAtomically(file, next)
                    cached = next
                }
            }
        }
    }

    suspend fun clearPersistedHomeSnapshot() {
        withContext(Dispatchers.IO) {
            homeSnapshotMutex.withLock {
                runCatching {
                    val file = getHomeSnapshotFile()
                    synchronized(this@HomeSnapshotStore) {
                        cached = null
                        if (file.exists()) file.delete()
                    }
                }
            }
        }
    }

    private fun getHomeSnapshotFile(): File = filesDir.resolve(homeSnapshotFileName)

    @Synchronized
    private fun readSnapshot(file: File): PersistedHomeSnapshot? {
        cached?.let { return it }
        if (!file.exists()) return null
        return runCatching {
            val rawJson = file.readText()
            VelaJson.decodeFromString<PersistedHomeSnapshot>(rawJson).also { cached = it }
        }.getOrElse {
            file.delete()
            null
        }
    }

    private fun writeSnapshotAtomically(
        file: File,
        snapshot: PersistedHomeSnapshot
    ) {
        val atomicFile = AtomicFile(file)
        var stream: java.io.FileOutputStream? = null
        try {
            stream = atomicFile.startWrite()
            stream.write(VelaJson.encodeToString(snapshot).toByteArray(StandardCharsets.UTF_8))
            stream.flush()
            atomicFile.finishWrite(stream)
        } catch (error: Exception) {
            stream?.let { atomicFile.failWrite(it) }
            throw error
        }
    }
}
