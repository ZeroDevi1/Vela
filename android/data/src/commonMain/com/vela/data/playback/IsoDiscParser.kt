package com.vela.data.playback

/**
 * 虚拟主片字节流到原始 ISO 镜像物理字节偏移的映射片段。
 */
data class IsoByteExtent(
    val virtualOffset: Long,
    val isoOffset: Long,
    val length: Long
)

/**
 * 从蓝光 / DVD ISO 镜像中解析出的可直接顺序播放与随机定位的主片虚拟流。
 */
data class IsoResolvedStream(
    val extents: List<IsoByteExtent>,
    val totalLength: Long,
    val container: String,
    val mimeType: String,
    val durationSeconds: Double? = null
)

/**
 * 支持按字节偏移随机读取的底层 ISO 数据源（通常由 HTTP Range 或本地文件提供）。
 */
interface IsoRandomAccessSource {
    val totalSize: Long
    suspend fun readAt(offset: Long, length: Int): ByteArray
}

/**
 * 纯 Kotlin 只读 ISO 光盘镜像主片解析器：
 * - 蓝光原盘（UDF 1.02 / 2.01 / 2.50 / 2.60，含 Type 2 Metadata Partition）：解析 `BDMV/PLAYLIST` 下的 `.mpls`
 *   选出主片播放列表，并映射对应 `BDMV/STREAM` 下的 `.m2ts` 物理字节区间；
 * - DVD 原盘（UDF 或 ISO-9660）：解析 `VIDEO_TS/VTS_XX_1..9.VOB` 选出主标题集并串联其物理字节区间；
 * - 仅用于未加密原盘，自动校验 MPEG-TS / MPEG-PS 同步头与加密标志，加密或无法识别时返回 null 交由上层回退。
 */
object IsoDiscParser {
    private const val SECTOR_SIZE = 2048
    private const val MAX_VDS_BYTES = 128 * 1024
    private const val MAX_DIR_BYTES = 2 * 1024 * 1024
    private const val MAX_MPLS_BYTES = 512 * 1024
    private const val MAX_MPLS_FILES = 128
    private const val MAX_CHAIN_EXTENTS = 64
    private const val MIN_MEDIA_BYTES = 64L * 1024L

    suspend fun parse(source: IsoRandomAccessSource): IsoResolvedStream? {
        if (source.totalSize < SECTOR_SIZE * 20L) return null
        val udf = UdfReader.open(source)
        if (udf != null) {
            parseBluRay(source, udf)?.let { return it }
            parseDvdFromUdf(source, udf)?.let { return it }
        }
        val iso9660 = Iso9660Reader.open(source)
        if (iso9660 != null) {
            parseDvdFromIso9660(source, iso9660)?.let { return it }
        }
        return null
    }

    // ---------------------------------------------------------------------
    // 蓝光 BDMV（UDF）
    // ---------------------------------------------------------------------

    private suspend fun parseBluRay(source: IsoRandomAccessSource, udf: UdfReader): IsoResolvedStream? {
        val bdmvDir = udf.findChild(udf.rootIcb, "BDMV")?.takeIf { it.isDirectory } ?: return null
        val streamDir = udf.findChild(bdmvDir.icb, "STREAM")?.takeIf { it.isDirectory } ?: return null
        val streamEntries = udf.listDirectory(streamDir.icb)
            .filter { !it.isDirectory && it.name.endsWith(".m2ts", ignoreCase = true) }
        if (streamEntries.isEmpty()) return null

        val streamByClipName = LinkedHashMap<String, UdfEntry>(streamEntries.size)
        for (entry in streamEntries) {
            val clipKey = entry.name.substringBeforeLast('.').uppercase()
            streamByClipName[clipKey] = entry
        }

        // 优先解析 PLAYLIST/*.mpls 选主片播放列表，处理多段拼接与剔除花絮/菜单。
        val playlistDir = udf.findChild(bdmvDir.icb, "PLAYLIST")?.takeIf { it.isDirectory }
        var selectedPlaylist: MplsPlaylist? = null
        if (playlistDir != null) {
            val mplsFiles = udf.listDirectory(playlistDir.icb)
                .filter { !it.isDirectory && it.name.endsWith(".mpls", ignoreCase = true) }
                .sortedBy { it.name.uppercase() }
                .take(MAX_MPLS_FILES)
            val candidates = mutableListOf<MplsPlaylist>()
            for (entry in mplsFiles) {
                val bytes = udf.readFileBytes(entry.icb, MAX_MPLS_BYTES) ?: continue
                val playlist = parseMpls(entry.name, bytes) ?: continue
                if (playlist.playItems.isEmpty() || playlist.playItems.size > 200) continue
                if (playlist.totalDurationSeconds <= 0.0) continue
                if (playlist.playItems.any { !streamByClipName.containsKey(it.clipName) }) continue
                // 过滤明显循环/混淆播放列表（同一片段重复超过 8 次）。
                val maxRepeat = playlist.playItems.groupingBy { it.clipName }.eachCount().values.maxOrNull() ?: 0
                if (maxRepeat > 8) continue
                candidates.add(playlist)
            }
            if (candidates.isNotEmpty()) {
                val longest = candidates.maxOf { it.totalDurationSeconds }
                // 优先取最长时长（2 秒内并列时优先片段数更少、编号更靠前）。
                selectedPlaylist = candidates
                    .filter { longest - it.totalDurationSeconds <= 2.0 }
                    .minWithOrNull(compareBy<MplsPlaylist> { it.playItems.size }.thenBy { it.name.uppercase() })
            }
        }

        val clipExtentsCache = HashMap<String, List<PhysicalExtent>>()
        suspend fun resolveClip(clipKey: String): List<PhysicalExtent>? {
            clipExtentsCache[clipKey]?.let { return it }
            val entry = streamByClipName[clipKey] ?: return null
            val extents = udf.resolveFileExtents(entry.icb) ?: return null
            if (extents.isEmpty()) return null
            clipExtentsCache[clipKey] = extents
            return extents
        }

        val orderedPhysical = mutableListOf<PhysicalExtent>()
        var durationSeconds: Double? = null
        if (selectedPlaylist != null) {
            var allOk = true
            for (item in selectedPlaylist.playItems) {
                val clipExtents = resolveClip(item.clipName)
                if (clipExtents == null) {
                    allOk = false
                    break
                }
                orderedPhysical.addAll(clipExtents)
            }
            if (allOk && orderedPhysical.isNotEmpty()) {
                durationSeconds = selectedPlaylist.totalDurationSeconds
            } else {
                orderedPhysical.clear()
            }
        }

        // 无有效 MPLS 时退化为选择最大的单个 .m2ts 文件。
        if (orderedPhysical.isEmpty()) {
            var bestExtents: List<PhysicalExtent>? = null
            var bestSize = 0L
            for (entry in streamEntries) {
                val extents = udf.resolveFileExtents(entry.icb) ?: continue
                val size = extents.sumOf { it.length }
                if (size > bestSize) {
                    bestSize = size
                    bestExtents = extents
                }
            }
            if (bestExtents != null) orderedPhysical.addAll(bestExtents)
        }

        val merged = mergeAndMapExtents(orderedPhysical, source.totalSize) ?: return null
        if (merged.second < MIN_MEDIA_BYTES) return null
        if (!verifyUnencryptedM2ts(source, merged.first.first())) return null

        return IsoResolvedStream(
            extents = merged.first,
            totalLength = merged.second,
            container = "m2ts",
            mimeType = "video/mp2t",
            durationSeconds = durationSeconds?.takeIf { it > 1.0 }
        )
    }

    private data class MplsPlayItem(
        val clipName: String,
        val durationSeconds: Double
    )

    private data class MplsPlaylist(
        val name: String,
        val playItems: List<MplsPlayItem>,
        val totalDurationSeconds: Double
    )

    private fun parseMpls(name: String, data: ByteArray): MplsPlaylist? {
        if (data.size < 20) return null
        if (data[0] != 'M'.code.toByte() || data[1] != 'P'.code.toByte() ||
            data[2] != 'L'.code.toByte() || data[3] != 'S'.code.toByte()
        ) {
            return null
        }
        val playListStart = readU32BE(data, 8).toInt()
        if (playListStart < 16 || playListStart + 10 > data.size) return null
        val numPlayItems = readU16BE(data, playListStart + 6)
        if (numPlayItems <= 0) return null

        var pos = playListStart + 10
        val items = mutableListOf<MplsPlayItem>()
        var totalDuration = 0.0
        for (i in 0 until numPlayItems) {
            if (pos + 2 > data.size) return null
            val itemLen = readU16BE(data, pos)
            val nextPos = pos + 2 + itemLen
            if (itemLen < 20 || nextPos > data.size) return null

            val clipName = asciiString(data, pos + 2, 5).uppercase()
            val codecId = asciiString(data, pos + 7, 4).uppercase()
            if (codecId != "M2TS" && codecId != "FMTS") return null
            val inTime = readU32BE(data, pos + 14)
            val outTime = readU32BE(data, pos + 18)
            val duration = if (outTime > inTime) (outTime - inTime).toDouble() / 45_000.0 else 0.0
            items.add(MplsPlayItem(clipName = clipName, durationSeconds = duration))
            totalDuration += duration
            pos = nextPos
        }
        return MplsPlaylist(name = name, playItems = items, totalDurationSeconds = totalDuration)
    }

    /**
     * 校验前几个 TS 包：确认存在合法 BDAV(192 字节)或标准 TS(188 字节) 0x47 同步字节，
     * 并检查 transport_scrambling_control 位，避免把 AACS 加密原盘当作明文流播放。
     */
    private suspend fun verifyUnencryptedM2ts(source: IsoRandomAccessSource, firstExtent: IsoByteExtent): Boolean {
        val probeLen = minOf(firstExtent.length, 192L * 16L).toInt()
        if (probeLen < 192 * 4) return false
        val head = source.readAt(firstExtent.isoOffset, probeLen)
        if (head.size < 192 * 4) return false

        val stride: Int
        val tsOffset: Int
        when {
            head[4] == 0x47.toByte() && head[4 + 192] == 0x47.toByte() && head[4 + 384] == 0x47.toByte() -> {
                stride = 192
                tsOffset = 4
            }
            head[0] == 0x47.toByte() && head[188] == 0x47.toByte() && head[376] == 0x47.toByte() -> {
                stride = 188
                tsOffset = 0
            }
            else -> return false
        }

        var checked = 0
        var scrambled = 0
        var offset = tsOffset
        while (offset + 4 <= head.size && checked < 16) {
            if (head[offset] == 0x47.toByte()) {
                val pid = ((head[offset + 1].toInt() and 0x1F) shl 8) or (head[offset + 2].toInt() and 0xFF)
                val tsc = (head[offset + 3].toInt() ushr 6) and 0x03
                if (pid != 0x1FFF) {
                    checked++
                    if (tsc != 0) scrambled++
                }
            }
            offset += stride
        }
        return checked > 0 && scrambled * 2 < checked
    }

    // ---------------------------------------------------------------------
    // DVD VIDEO_TS（UDF / ISO-9660）
    // ---------------------------------------------------------------------

    private val VTS_VOB_REGEX = Regex("^VTS_(\\d{2})_([1-9])\\.VOB$", RegexOption.IGNORE_CASE)

    private suspend fun parseDvdFromUdf(source: IsoRandomAccessSource, udf: UdfReader): IsoResolvedStream? {
        val videoTs = udf.findChild(udf.rootIcb, "VIDEO_TS")?.takeIf { it.isDirectory } ?: return null
        val entries = udf.listDirectory(videoTs.icb)
        val grouped = LinkedHashMap<String, MutableList<Pair<Int, List<PhysicalExtent>>>>()
        for (entry in entries) {
            if (entry.isDirectory) continue
            val match = VTS_VOB_REGEX.matchEntire(entry.name) ?: continue
            val titleSet = match.groupValues[1]
            val partNum = match.groupValues[2].toIntOrNull() ?: continue
            val extents = udf.resolveFileExtents(entry.icb) ?: continue
            if (extents.isEmpty()) continue
            grouped.getOrPut(titleSet) { mutableListOf() }.add(partNum to extents)
        }
        return buildDvdStream(source, grouped)
    }

    private suspend fun parseDvdFromIso9660(source: IsoRandomAccessSource, iso: Iso9660Reader): IsoResolvedStream? {
        val videoTs = iso.findChild(iso.rootDir, "VIDEO_TS")?.takeIf { it.isDirectory } ?: return null
        val entries = iso.listDirectory(videoTs)
        val grouped = LinkedHashMap<String, MutableList<Pair<Int, List<PhysicalExtent>>>>()
        for (entry in entries) {
            if (entry.isDirectory) continue
            val match = VTS_VOB_REGEX.matchEntire(entry.name) ?: continue
            val titleSet = match.groupValues[1]
            val partNum = match.groupValues[2].toIntOrNull() ?: continue
            if (entry.extents.isEmpty()) continue
            grouped.getOrPut(titleSet) { mutableListOf() }.add(partNum to entry.extents)
        }
        return buildDvdStream(source, grouped)
    }

    private suspend fun buildDvdStream(
        source: IsoRandomAccessSource,
        grouped: Map<String, List<Pair<Int, List<PhysicalExtent>>>>
    ): IsoResolvedStream? {
        if (grouped.isEmpty()) return null
        var bestExtents: List<PhysicalExtent>? = null
        var bestSize = 0L
        for ((_, parts) in grouped) {
            val ordered = parts.sortedBy { it.first }.flatMap { it.second }
            val size = ordered.sumOf { it.length }
            if (size > bestSize) {
                bestSize = size
                bestExtents = ordered
            }
        }
        val merged = mergeAndMapExtents(bestExtents ?: return null, source.totalSize) ?: return null
        if (merged.second < MIN_MEDIA_BYTES) return null
        if (!verifyUnencryptedVob(source, merged.first.first())) return null
        return IsoResolvedStream(
            extents = merged.first,
            totalLength = merged.second,
            container = "vob",
            mimeType = "video/mpeg",
            durationSeconds = null
        )
    }

    private suspend fun verifyUnencryptedVob(source: IsoRandomAccessSource, firstExtent: IsoByteExtent): Boolean {
        val probeLen = minOf(firstExtent.length, 4096L).toInt()
        if (probeLen < 32) return false
        val head = source.readAt(firstExtent.isoOffset, probeLen)
        if (head.size < 32) return false
        // MPEG-PS pack_start_code: 00 00 01 BA
        if (head[0] != 0x00.toByte() || head[1] != 0x00.toByte() ||
            head[2] != 0x01.toByte() || head[3] != 0xBA.toByte()
        ) {
            return false
        }
        // 扫描前两个 2048B pack 的视频/音频 PES 头，若 PES_scrambling_control != 0 则说明受 CSS 加密。
        var offset = 0
        while (offset + 20 <= head.size) {
            if (head[offset] == 0x00.toByte() && head[offset + 1] == 0x00.toByte() &&
                head[offset + 2] == 0x01.toByte()
            ) {
                val streamId = head[offset + 3].toInt() and 0xFF
                if (streamId in 0xC0..0xEF || streamId == 0xBD) {
                    val flags = head[offset + 6].toInt() and 0xFF
                    if ((flags and 0xC0) == 0x80 && (flags and 0x30) != 0) {
                        return false
                    }
                    break
                }
            }
            offset++
        }
        return true
    }

    // ---------------------------------------------------------------------
    // 区间合并与校验
    // ---------------------------------------------------------------------

    private data class PhysicalExtent(val isoOffset: Long, val length: Long)

    private fun mergeAndMapExtents(
        raw: List<PhysicalExtent>,
        isoTotalSize: Long
    ): Pair<List<IsoByteExtent>, Long>? {
        if (raw.isEmpty()) return null
        val merged = mutableListOf<IsoByteExtent>()
        var virtualPos = 0L
        for (ext in raw) {
            if (ext.length <= 0L) continue
            if (ext.isoOffset < 0L || ext.isoOffset > isoTotalSize || ext.length > isoTotalSize - ext.isoOffset) {
                return null
            }
            val last = merged.lastOrNull()
            if (last != null && last.isoOffset + last.length == ext.isoOffset) {
                merged[merged.lastIndex] = last.copy(length = last.length + ext.length)
            } else {
                merged.add(IsoByteExtent(virtualOffset = virtualPos, isoOffset = ext.isoOffset, length = ext.length))
            }
            virtualPos += ext.length
        }
        if (merged.isEmpty() || virtualPos <= 0L) return null
        return merged to virtualPos
    }

    // ---------------------------------------------------------------------
    // ECMA-167 / OSTA UDF (1.02 / 2.01 / 2.50 / 2.60) 只读实现
    // ---------------------------------------------------------------------

    private data class UdfLocation(val block: Long, val partRef: Int)
    private data class UdfEntry(val name: String, val isDirectory: Boolean, val icb: UdfLocation)

    private sealed class PartitionMapping {
        data class Physical(val startSector: Long, val lengthSectors: Long) : PartitionMapping()
        data class Metadata(val extents: List<PhysicalExtent>, val blockSize: Int) : PartitionMapping()
    }

    private class UdfReader private constructor(
        private val source: IsoRandomAccessSource,
        private val blockSize: Int,
        private val partitions: List<PartitionMapping>,
        val rootIcb: UdfLocation
    ) {
        companion object {
            suspend fun open(source: IsoRandomAccessSource): UdfReader? {
                val totalSectors = source.totalSize / SECTOR_SIZE
                val avdpCandidates = buildList {
                    if (totalSectors > 256L) add(256L)
                    if (totalSectors > 1L) add(totalSectors - 1L)
                    if (totalSectors > 256L) add(totalSectors - 256L)
                }
                var mainVdsLoc = -1L
                var mainVdsLen = 0
                var reserveVdsLoc = -1L
                var reserveVdsLen = 0
                for (sector in avdpCandidates) {
                    val buf = source.readAt(sector * SECTOR_SIZE, SECTOR_SIZE)
                    if (buf.size < 32) continue
                    if (readU16LE(buf, 0) == 2 && verifyTagChecksum(buf)) {
                        mainVdsLen = readU32LE(buf, 16).toInt()
                        mainVdsLoc = readU32LE(buf, 20)
                        reserveVdsLen = readU32LE(buf, 24).toInt()
                        reserveVdsLoc = readU32LE(buf, 28)
                        break
                    }
                }
                if (mainVdsLoc < 0L || mainVdsLen <= 0) return null

                return parseVds(source, mainVdsLoc, mainVdsLen)
                    ?: if (reserveVdsLoc >= 0L && reserveVdsLen > 0) parseVds(source, reserveVdsLoc, reserveVdsLen) else null
            }

            private suspend fun parseVds(
                source: IsoRandomAccessSource,
                vdsStartSector: Long,
                vdsByteLen: Int
            ): UdfReader? {
                val readLen = minOf(vdsByteLen, MAX_VDS_BYTES)
                val vdsBytes = source.readAt(vdsStartSector * SECTOR_SIZE, readLen)
                if (vdsBytes.size < SECTOR_SIZE) return null

                val physicalByNumber = HashMap<Int, Pair<Long, Long>>()
                var logicalBlockSize = SECTOR_SIZE
                var fsdLocation: UdfLocation? = null
                var partitionMapsBytes: ByteArray? = null
                var numPartitionMaps = 0

                var off = 0
                while (off + SECTOR_SIZE <= vdsBytes.size) {
                    val tagId = readU16LE(vdsBytes, off)
                    if (tagId == 8) break // Terminating Descriptor
                    if (verifyTagChecksum(vdsBytes, off)) {
                        when (tagId) {
                            5 -> { // Partition Descriptor
                                val partNum = readU16LE(vdsBytes, off + 22)
                                val partStart = readU32LE(vdsBytes, off + 188)
                                val partLen = readU32LE(vdsBytes, off + 192)
                                physicalByNumber[partNum] = partStart to partLen
                            }
                            6 -> { // Logical Volume Descriptor
                                val lbs = readU32LE(vdsBytes, off + 212).toInt()
                                if (lbs in 512..65536 && (lbs and (lbs - 1)) == 0) {
                                    logicalBlockSize = lbs
                                }
                                // LogicalVolumeContentsUse (offset 248): LongAD 指向 File Set Descriptor
                                val fsdBlock = readU32LE(vdsBytes, off + 248 + 4)
                                val fsdPartRef = readU16LE(vdsBytes, off + 248 + 8)
                                fsdLocation = UdfLocation(fsdBlock, fsdPartRef)
                                val mapTableLen = readU32LE(vdsBytes, off + 264).toInt()
                                numPartitionMaps = readU32LE(vdsBytes, off + 268).toInt()
                                if (mapTableLen > 0 && off + 440 + mapTableLen <= vdsBytes.size) {
                                    partitionMapsBytes = vdsBytes.copyOfRange(off + 440, off + 440 + mapTableLen)
                                }
                            }
                        }
                    }
                    off += SECTOR_SIZE
                }

                val fsdLoc = fsdLocation ?: return null
                val mapsBytes = partitionMapsBytes ?: return null
                val resolvedMaps = mutableListOf<PartitionMapping>()
                var mapOff = 0
                for (i in 0 until numPartitionMaps) {
                    if (mapOff + 2 > mapsBytes.size) break
                    val mapType = mapsBytes[mapOff].toInt() and 0xFF
                    val mapLen = mapsBytes[mapOff + 1].toInt() and 0xFF
                    if (mapLen < 2 || mapOff + mapLen > mapsBytes.size) break

                    when (mapType) {
                        1 -> {
                            val partNum = readU16LE(mapsBytes, mapOff + 4)
                            val phys = physicalByNumber[partNum] ?: return null
                            resolvedMaps.add(PartitionMapping.Physical(phys.first, phys.second))
                        }
                        2 -> {
                            val ident = asciiString(mapsBytes, mapOff + 5, 23).trimEnd('\u0000')
                            val partNum = readU16LE(mapsBytes, mapOff + 38)
                            val phys = physicalByNumber[partNum] ?: return null
                            if (ident.startsWith("*UDF Metadata Partition")) {
                                val metaLoc = readU32LE(mapsBytes, mapOff + 40)
                                val mirrorLoc = readU32LE(mapsBytes, mapOff + 44)
                                val tempReader = UdfReader(
                                    source = source,
                                    blockSize = logicalBlockSize,
                                    partitions = listOf(PartitionMapping.Physical(phys.first, phys.second)),
                                    rootIcb = UdfLocation(0, 0)
                                )
                                val metaExtents = tempReader.resolveFileExtents(UdfLocation(metaLoc, 0))
                                    ?.takeIf { it.isNotEmpty() }
                                    ?: tempReader.resolveFileExtents(UdfLocation(mirrorLoc, 0))
                                        ?.takeIf { it.isNotEmpty() }
                                    ?: return null
                                resolvedMaps.add(PartitionMapping.Metadata(metaExtents, logicalBlockSize))
                            } else {
                                // Sparable / 其他类型 2 映射退化为对应物理分区。
                                resolvedMaps.add(PartitionMapping.Physical(phys.first, phys.second))
                            }
                        }
                        else -> return null
                    }
                    mapOff += mapLen
                }

                if (resolvedMaps.isEmpty()) return null
                val bootstrap = UdfReader(source, logicalBlockSize, resolvedMaps, UdfLocation(0, 0))
                val fsdSector = bootstrap.readBlock(fsdLoc) ?: return null
                if (readU16LE(fsdSector, 0) != 256 || !verifyTagChecksum(fsdSector)) return null
                // File Set Descriptor offset 400: Root Directory ICB (LongAD)
                val rootBlock = readU32LE(fsdSector, 400 + 4)
                val rootPartRef = readU16LE(fsdSector, 400 + 8)
                return UdfReader(source, logicalBlockSize, resolvedMaps, UdfLocation(rootBlock, rootPartRef))
            }
        }

        private fun resolveBlockOffset(loc: UdfLocation): Long? {
            val mapping = partitions.getOrNull(loc.partRef) ?: return null
            return when (mapping) {
                is PartitionMapping.Physical -> {
                    if (loc.block < 0L || loc.block >= mapping.lengthSectors) null
                    else (mapping.startSector + loc.block) * blockSize.toLong()
                }
                is PartitionMapping.Metadata -> {
                    var remaining = loc.block * mapping.blockSize.toLong()
                    for (ext in mapping.extents) {
                        if (remaining < ext.length) {
                            return ext.isoOffset + remaining
                        }
                        remaining -= ext.length
                    }
                    null
                }
            }
        }

        private fun mapRangeToPhysical(loc: UdfLocation, byteLength: Long): List<PhysicalExtent>? {
            if (byteLength <= 0L) return emptyList()
            val mapping = partitions.getOrNull(loc.partRef) ?: return null
            return when (mapping) {
                is PartitionMapping.Physical -> {
                    val start = (mapping.startSector + loc.block) * blockSize.toLong()
                    listOf(PhysicalExtent(start, byteLength))
                }
                is PartitionMapping.Metadata -> {
                    val result = mutableListOf<PhysicalExtent>()
                    var skip = loc.block * mapping.blockSize.toLong()
                    var left = byteLength
                    for (ext in mapping.extents) {
                        if (skip >= ext.length) {
                            skip -= ext.length
                            continue
                        }
                        val take = minOf(left, ext.length - skip)
                        result.add(PhysicalExtent(ext.isoOffset + skip, take))
                        skip = 0L
                        left -= take
                        if (left <= 0L) break
                    }
                    if (left > 0L) null else result
                }
            }
        }

        private suspend fun readBlock(loc: UdfLocation): ByteArray? {
            val offset = resolveBlockOffset(loc) ?: return null
            val bytes = source.readAt(offset, blockSize)
            return if (bytes.size >= blockSize) bytes else null
        }

        private data class ParsedFileEntry(
            val infoLength: Long,
            val adType: Int,
            val inlineData: ByteArray?,
            val extents: List<PhysicalExtent>
        )

        private suspend fun parseFileEntry(icb: UdfLocation): ParsedFileEntry? {
            val sector = readBlock(icb) ?: return null
            if (!verifyTagChecksum(sector)) return null
            val tagId = readU16LE(sector, 0)
            val fixedSize: Int
            val lEaOffset: Int
            val lAdOffset: Int
            when (tagId) {
                261 -> { // File Entry
                    fixedSize = 176
                    lEaOffset = 168
                    lAdOffset = 172
                }
                266 -> { // Extended File Entry
                    fixedSize = 216
                    lEaOffset = 208
                    lAdOffset = 212
                }
                else -> return null
            }
            val icbFlags = readU16LE(sector, 16 + 18)
            val adType = icbFlags and 0x07
            val infoLength = readU64LE(sector, 56)
            val lEa = readU32LE(sector, lEaOffset).toInt()
            val lAd = readU32LE(sector, lAdOffset).toInt()
            val adStart = fixedSize + lEa
            if (lEa < 0 || lAd < 0 || adStart + lAd > sector.size) return null

            if (adType == 3) {
                val len = minOf(infoLength, lAd.toLong()).toInt().coerceAtLeast(0)
                return ParsedFileEntry(
                    infoLength = infoLength,
                    adType = adType,
                    inlineData = sector.copyOfRange(adStart, adStart + len),
                    extents = emptyList()
                )
            }

            val collected = mutableListOf<PhysicalExtent>()
            var remainingInfo = infoLength
            var currentBuf = sector
            var curOff = adStart
            var curEnd = adStart + lAd
            var curPartRef = icb.partRef
            var chainCount = 0

            while (remainingInfo > 0L && chainCount < MAX_CHAIN_EXTENTS) {
                var chainedNext: UdfLocation? = null
                when (adType) {
                    0 -> { // ShortAD (8 bytes)
                        while (curOff + 8 <= curEnd && remainingInfo > 0L) {
                            val rawLen = readU32LE(currentBuf, curOff)
                            val extType = ((rawLen ushr 30) and 0x03L).toInt()
                            val extLen = rawLen and 0x3FFFFFFFL
                            val extPos = readU32LE(currentBuf, curOff + 4)
                            curOff += 8
                            if (extLen == 0L) break
                            if (extType == 3) {
                                chainedNext = UdfLocation(extPos, curPartRef)
                                break
                            }
                            if (extType == 0) {
                                val take = minOf(extLen, remainingInfo)
                                val mapped = mapRangeToPhysical(UdfLocation(extPos, curPartRef), take) ?: return null
                                collected.addAll(mapped)
                                remainingInfo -= take
                            }
                        }
                    }
                    1 -> { // LongAD (16 bytes)
                        while (curOff + 16 <= curEnd && remainingInfo > 0L) {
                            val rawLen = readU32LE(currentBuf, curOff)
                            val extType = ((rawLen ushr 30) and 0x03L).toInt()
                            val extLen = rawLen and 0x3FFFFFFFL
                            val extBlock = readU32LE(currentBuf, curOff + 4)
                            val extPartRef = readU16LE(currentBuf, curOff + 8)
                            curOff += 16
                            if (extLen == 0L) break
                            if (extType == 3) {
                                chainedNext = UdfLocation(extBlock, extPartRef)
                                break
                            }
                            if (extType == 0) {
                                val take = minOf(extLen, remainingInfo)
                                val mapped = mapRangeToPhysical(UdfLocation(extBlock, extPartRef), take) ?: return null
                                collected.addAll(mapped)
                                remainingInfo -= take
                            }
                        }
                    }
                    2 -> { // ExtendedAD (20 bytes)
                        while (curOff + 20 <= curEnd && remainingInfo > 0L) {
                            val rawLen = readU32LE(currentBuf, curOff)
                            val extType = ((rawLen ushr 30) and 0x03L).toInt()
                            val extLen = rawLen and 0x3FFFFFFFL
                            val extBlock = readU32LE(currentBuf, curOff + 12)
                            val extPartRef = readU16LE(currentBuf, curOff + 16)
                            curOff += 20
                            if (extLen == 0L) break
                            if (extType == 3) {
                                chainedNext = UdfLocation(extBlock, extPartRef)
                                break
                            }
                            if (extType == 0) {
                                val take = minOf(extLen, remainingInfo)
                                val mapped = mapRangeToPhysical(UdfLocation(extBlock, extPartRef), take) ?: return null
                                collected.addAll(mapped)
                                remainingInfo -= take
                            }
                        }
                    }
                    else -> return null
                }

                if (chainedNext != null) {
                    chainCount++
                    val nextSector = readBlock(chainedNext) ?: break
                    if (readU16LE(nextSector, 0) != 258 || !verifyTagChecksum(nextSector)) break
                    val nextLen = readU32LE(nextSector, 20).toInt()
                    if (nextLen <= 0 || 24 + nextLen > nextSector.size) break
                    currentBuf = nextSector
                    curOff = 24
                    curEnd = 24 + nextLen
                    curPartRef = chainedNext.partRef
                } else {
                    break
                }
            }

            return ParsedFileEntry(
                infoLength = infoLength,
                adType = adType,
                inlineData = null,
                extents = collected
            )
        }

        suspend fun resolveFileExtents(icb: UdfLocation): List<PhysicalExtent>? {
            val fe = parseFileEntry(icb) ?: return null
            if (fe.adType == 3) return null // 流媒体文件不可能内联在单个 2KB 扇区内
            return fe.extents
        }

        suspend fun readFileBytes(icb: UdfLocation, maxBytes: Int): ByteArray? {
            val fe = parseFileEntry(icb) ?: return null
            if (fe.infoLength <= 0L || fe.infoLength > maxBytes.toLong()) return null
            fe.inlineData?.let { return it }
            val out = ByteArray(fe.infoLength.toInt())
            var written = 0
            for (ext in fe.extents) {
                val toRead = minOf(ext.length, (out.size - written).toLong()).toInt()
                if (toRead <= 0) break
                val chunk = source.readAt(ext.isoOffset, toRead)
                if (chunk.size < toRead) return null
                chunk.copyInto(out, destinationOffset = written, startIndex = 0, endIndex = toRead)
                written += toRead
            }
            return if (written == out.size) out else null
        }

        suspend fun listDirectory(dirIcb: UdfLocation): List<UdfEntry> {
            val bytes = readFileBytes(dirIcb, MAX_DIR_BYTES) ?: return emptyList()
            val entries = mutableListOf<UdfEntry>()
            var pos = 0
            while (pos + 38 <= bytes.size) {
                val tagId = readU16LE(bytes, pos)
                if (tagId != 257 || !verifyTagChecksum(bytes, pos)) break
                val characteristics = bytes[pos + 18].toInt() and 0xFF
                val lFi = bytes[pos + 19].toInt() and 0xFF
                val icbBlock = readU32LE(bytes, pos + 20 + 4)
                val icbPartRef = readU16LE(bytes, pos + 20 + 8)
                val lIu = readU16LE(bytes, pos + 36)
                val nameStart = pos + 38 + lIu
                val nameEnd = nameStart + lFi
                if (nameEnd > bytes.size) break
                val totalLen = ((38 + lIu + lFi + 3) / 4) * 4
                val isDeleted = (characteristics and 0x04) != 0
                val isParent = (characteristics and 0x08) != 0
                val isDir = (characteristics and 0x02) != 0
                if (!isDeleted && !isParent && lFi > 0) {
                    val name = decodeOstaCompressedUnicode(bytes, nameStart, lFi)
                    if (name.isNotEmpty()) {
                        entries.add(UdfEntry(name = name, isDirectory = isDir, icb = UdfLocation(icbBlock, icbPartRef)))
                    }
                }
                pos += totalLen
            }
            return entries
        }

        suspend fun findChild(dirIcb: UdfLocation, targetName: String): UdfEntry? {
            return listDirectory(dirIcb).firstOrNull { it.name.equals(targetName, ignoreCase = true) }
        }
    }

    // ---------------------------------------------------------------------
    // ISO-9660 只读实现（用于纯 ISO-9660 DVD 镜像回退）
    // ---------------------------------------------------------------------

    private data class Iso9660Entry(
        val name: String,
        val isDirectory: Boolean,
        val extents: List<PhysicalExtent>
    )

    private class Iso9660Reader private constructor(
        private val source: IsoRandomAccessSource,
        private val blockSize: Int,
        val rootDir: Iso9660Entry
    ) {
        companion object {
            suspend fun open(source: IsoRandomAccessSource): Iso9660Reader? {
                val pvd = source.readAt(16L * SECTOR_SIZE, SECTOR_SIZE)
                if (pvd.size < 190) return null
                if (pvd[0] != 0x01.toByte() || asciiString(pvd, 1, 5) != "CD001") return null
                val blockSize = readU16LE(pvd, 128).takeIf { it in 512..65536 } ?: SECTOR_SIZE
                val rootRecLen = pvd[156].toInt() and 0xFF
                if (rootRecLen < 34 || 156 + rootRecLen > pvd.size) return null
                val rootLba = readU32LE(pvd, 156 + 2)
                val rootLen = readU32LE(pvd, 156 + 10)
                val root = Iso9660Entry(
                    name = "",
                    isDirectory = true,
                    extents = listOf(PhysicalExtent(rootLba * blockSize.toLong(), rootLen))
                )
                return Iso9660Reader(source, blockSize, root)
            }
        }

        suspend fun listDirectory(dir: Iso9660Entry): List<Iso9660Entry> {
            val ext = dir.extents.firstOrNull() ?: return emptyList()
            val dirLen = minOf(ext.length, MAX_DIR_BYTES.toLong()).toInt()
            if (dirLen <= 0) return emptyList()
            val bytes = source.readAt(ext.isoOffset, dirLen)
            if (bytes.isEmpty()) return emptyList()

            val ordered = LinkedHashMap<String, Pair<Boolean, MutableList<PhysicalExtent>>>()
            var pos = 0
            while (pos < bytes.size) {
                val recLen = bytes[pos].toInt() and 0xFF
                if (recLen == 0) {
                    // 目录记录不跨扇区边界，跳到下一扇区起点。
                    val nextSector = ((pos / blockSize) + 1) * blockSize
                    if (nextSector <= pos) break
                    pos = nextSector
                    continue
                }
                if (recLen < 34 || pos + recLen > bytes.size) break
                val lba = readU32LE(bytes, pos + 2)
                val dataLen = readU32LE(bytes, pos + 10)
                val flags = bytes[pos + 25].toInt() and 0xFF
                val idLen = bytes[pos + 32].toInt() and 0xFF
                if (idLen > 0 && pos + 33 + idLen <= pos + recLen) {
                    val isSpecial = idLen == 1 && (bytes[pos + 33] == 0x00.toByte() || bytes[pos + 33] == 0x01.toByte())
                    if (!isSpecial) {
                        val rawName = asciiString(bytes, pos + 33, idLen).substringBefore(';')
                        val isDir = (flags and 0x02) != 0
                        if (rawName.isNotEmpty()) {
                            val key = rawName.uppercase()
                            val bucket = ordered.getOrPut(key) { isDir to mutableListOf() }
                            bucket.second.add(PhysicalExtent(lba * blockSize.toLong(), dataLen))
                        }
                    }
                }
                pos += recLen
            }
            return ordered.map { (name, pair) ->
                Iso9660Entry(name = name, isDirectory = pair.first, extents = pair.second)
            }
        }

        suspend fun findChild(dir: Iso9660Entry, targetName: String): Iso9660Entry? {
            return listDirectory(dir).firstOrNull { it.name.equals(targetName, ignoreCase = true) }
        }
    }

    // ---------------------------------------------------------------------
    // 字节序与编码工具
    // ---------------------------------------------------------------------

    private fun verifyTagChecksum(buf: ByteArray, offset: Int = 0): Boolean {
        if (offset + 16 > buf.size) return false
        var sum = 0
        for (i in 0 until 16) {
            if (i != 4) sum += buf[offset + i].toInt() and 0xFF
        }
        return (sum and 0xFF) == (buf[offset + 4].toInt() and 0xFF)
    }

    private fun decodeOstaCompressedUnicode(buf: ByteArray, offset: Int, length: Int): String {
        if (length <= 1 || offset + length > buf.size) return ""
        return when (buf[offset].toInt() and 0xFF) {
            8 -> {
                val sb = StringBuilder(length - 1)
                for (i in 1 until length) {
                    sb.append((buf[offset + i].toInt() and 0xFF).toChar())
                }
                sb.toString()
            }
            16 -> {
                val charCount = (length - 1) / 2
                val sb = StringBuilder(charCount)
                var i = 1
                while (i + 1 < length) {
                    val code = ((buf[offset + i].toInt() and 0xFF) shl 8) or (buf[offset + i + 1].toInt() and 0xFF)
                    sb.append(code.toChar())
                    i += 2
                }
                sb.toString()
            }
            else -> ""
        }
    }

    private fun asciiString(buf: ByteArray, offset: Int, length: Int): String {
        if (offset < 0 || length <= 0 || offset + length > buf.size) return ""
        val sb = StringBuilder(length)
        for (i in 0 until length) {
            sb.append((buf[offset + i].toInt() and 0xFF).toChar())
        }
        return sb.toString()
    }

    private fun readU16LE(buf: ByteArray, offset: Int): Int {
        return (buf[offset].toInt() and 0xFF) or
            ((buf[offset + 1].toInt() and 0xFF) shl 8)
    }

    private fun readU32LE(buf: ByteArray, offset: Int): Long {
        return (buf[offset].toLong() and 0xFFL) or
            ((buf[offset + 1].toLong() and 0xFFL) shl 8) or
            ((buf[offset + 2].toLong() and 0xFFL) shl 16) or
            ((buf[offset + 3].toLong() and 0xFFL) shl 24)
    }

    private fun readU64LE(buf: ByteArray, offset: Int): Long {
        return readU32LE(buf, offset) or (readU32LE(buf, offset + 4) shl 32)
    }

    private fun readU16BE(buf: ByteArray, offset: Int): Int {
        return ((buf[offset].toInt() and 0xFF) shl 8) or
            (buf[offset + 1].toInt() and 0xFF)
    }

    private fun readU32BE(buf: ByteArray, offset: Int): Long {
        return ((buf[offset].toLong() and 0xFFL) shl 24) or
            ((buf[offset + 1].toLong() and 0xFFL) shl 16) or
            ((buf[offset + 2].toLong() and 0xFFL) shl 8) or
            (buf[offset + 3].toLong() and 0xFFL)
    }
}
