import Foundation

/// 虚拟主片字节流到原始 ISO 镜像物理字节偏移的映射片段。
public struct IsoByteExtent: Sendable, Equatable {
    public let virtualOffset: Int64
    public let isoOffset: Int64
    public let length: Int64

    public init(virtualOffset: Int64, isoOffset: Int64, length: Int64) {
        self.virtualOffset = virtualOffset
        self.isoOffset = isoOffset
        self.length = length
    }
}

/// 从蓝光 / DVD ISO 镜像中解析出的可直接顺序播放与随机定位的主片虚拟流。
public struct IsoResolvedStream: Sendable, Equatable {
    public let extents: [IsoByteExtent]
    public let totalLength: Int64
    public let container: String
    public let mimeType: String
    public let durationSeconds: TimeInterval?

    public init(
        extents: [IsoByteExtent],
        totalLength: Int64,
        container: String,
        mimeType: String,
        durationSeconds: TimeInterval? = nil
    ) {
        self.extents = extents
        self.totalLength = totalLength
        self.container = container
        self.mimeType = mimeType
        self.durationSeconds = durationSeconds
    }
}

/// 支持按字节偏移随机读取的底层 ISO 数据源（通常由 HTTP Range 或本地文件提供）。
public protocol IsoRandomAccessSource: Sendable {
    var totalSize: Int64 { get }
    func readAt(offset: Int64, length: Int) async throws -> Data
}

/// 纯 Swift 只读 ISO 光盘镜像主片解析器：
/// - 蓝光原盘（UDF 1.02 / 2.01 / 2.50 / 2.60，含 Type 2 Metadata Partition）：解析 `BDMV/PLAYLIST/*.mpls`
///   选出主片播放列表，并映射对应 `BDMV/STREAM/*.m2ts` 的物理字节区间；
/// - DVD 原盘（UDF 或 ISO-9660）：解析 `VIDEO_TS/VTS_XX_1..9.VOB` 选出主标题集并串联其物理字节区间；
/// - 仅用于未加密原盘，自动校验 MPEG-TS / MPEG-PS 同步头与加密标志，加密或无法识别时返回 nil 交由上层回退。
public enum IsoDiscParser {
    private static let sectorSize = 2048
    private static let maxVdsBytes = 128 * 1024
    private static let maxDirBytes = 2 * 1024 * 1024
    private static let maxMplsBytes = 512 * 1024
    private static let maxMplsFiles = 128
    private static let maxChainExtents = 64
    private static let minMediaBytes: Int64 = 64 * 1024

    public static func parse(source: any IsoRandomAccessSource) async throws -> IsoResolvedStream? {
        guard source.totalSize >= Int64(sectorSize) * 20 else { return nil }
        if let udf = try await UdfReader.open(source: source) {
            if let bd = try await parseBluRay(source: source, udf: udf) { return bd }
            if let dvd = try await parseDvdFromUdf(source: source, udf: udf) { return dvd }
        }
        if let iso9660 = try await Iso9660Reader.open(source: source) {
            if let dvd = try await parseDvdFromIso9660(source: source, iso: iso9660) { return dvd }
        }
        return nil
    }

    // MARK: - 蓝光 BDMV（UDF）

    private static func parseBluRay(source: any IsoRandomAccessSource, udf: UdfReader) async throws -> IsoResolvedStream? {
        guard let bdmv = try await udf.findChild(dirICB: udf.rootICB, name: "BDMV"), bdmv.isDirectory,
              let streamDir = try await udf.findChild(dirICB: bdmv.icb, name: "STREAM"), streamDir.isDirectory else {
            return nil
        }
        let streamEntries = try await udf.listDirectory(dirICB: streamDir.icb)
            .filter { !$0.isDirectory && $0.name.lowercased().hasSuffix(".m2ts") }
        guard !streamEntries.isEmpty else { return nil }

        var streamByClipName: [String: UdfEntry] = [:]
        streamByClipName.reserveCapacity(streamEntries.count)
        for entry in streamEntries {
            let stem = entry.name.split(separator: ".").dropLast().joined(separator: ".").uppercased()
            streamByClipName[stem] = entry
        }

        var selectedPlaylist: MplsPlaylist?
        if let playlistDir = try await udf.findChild(dirICB: bdmv.icb, name: "PLAYLIST"), playlistDir.isDirectory {
            let mplsEntries = try await udf.listDirectory(dirICB: playlistDir.icb)
                .filter { !$0.isDirectory && $0.name.lowercased().hasSuffix(".mpls") }
                .sorted { $0.name.uppercased() < $1.name.uppercased() }
                .prefix(maxMplsFiles)
            var candidates: [MplsPlaylist] = []
            for entry in mplsEntries {
                guard let data = try await udf.readFileBytes(icb: entry.icb, maxBytes: maxMplsBytes),
                      let playlist = parseMpls(name: entry.name, data: data),
                      !playlist.playItems.isEmpty, playlist.playItems.count <= 200,
                      playlist.totalDurationSeconds > 0,
                      playlist.playItems.allSatisfy({ streamByClipName[$0.clipName] != nil }) else {
                    continue
                }
                var counts: [String: Int] = [:]
                var maxRepeat = 0
                for item in playlist.playItems {
                    let next = (counts[item.clipName] ?? 0) + 1
                    counts[item.clipName] = next
                    if next > maxRepeat { maxRepeat = next }
                }
                if maxRepeat <= 8 {
                    candidates.append(playlist)
                }
            }
            if let longest = candidates.map(\.totalDurationSeconds).max() {
                selectedPlaylist = candidates
                    .filter { longest - $0.totalDurationSeconds <= 2.0 }
                    .min { lhs, rhs in
                        if lhs.playItems.count != rhs.playItems.count {
                            return lhs.playItems.count < rhs.playItems.count
                        }
                        return lhs.name.uppercased() < rhs.name.uppercased()
                    }
            }
        }

        var clipExtentsCache: [String: [PhysicalExtent]] = [:]
        var orderedPhysical: [PhysicalExtent] = []
        var durationSeconds: TimeInterval?

        if let playlist = selectedPlaylist {
            var allOK = true
            for item in playlist.playItems {
                let extents: [PhysicalExtent]?
                if let cached = clipExtentsCache[item.clipName] {
                    extents = cached
                } else if let entry = streamByClipName[item.clipName],
                          let resolved = try await udf.resolveFileExtents(icb: entry.icb),
                          !resolved.isEmpty {
                    clipExtentsCache[item.clipName] = resolved
                    extents = resolved
                } else {
                    extents = nil
                }
                guard let extents else {
                    allOK = false
                    break
                }
                orderedPhysical.append(contentsOf: extents)
            }
            if allOK, !orderedPhysical.isEmpty {
                durationSeconds = playlist.totalDurationSeconds
            } else {
                orderedPhysical.removeAll()
            }
        }

        if orderedPhysical.isEmpty {
            var bestExtents: [PhysicalExtent]?
            var bestSize: Int64 = 0
            for entry in streamEntries {
                guard let extents = try await udf.resolveFileExtents(icb: entry.icb) else { continue }
                let size = extents.reduce(Int64(0)) { $0 + $1.length }
                if size > bestSize {
                    bestSize = size
                    bestExtents = extents
                }
            }
            if let bestExtents { orderedPhysical.append(contentsOf: bestExtents) }
        }

        guard let (extents, totalLength) = mergeAndMapExtents(orderedPhysical, isoTotalSize: source.totalSize),
              totalLength >= minMediaBytes,
              let first = extents.first,
              try await verifyUnencryptedM2ts(source: source, firstExtent: first) else {
            return nil
        }

        return IsoResolvedStream(
            extents: extents,
            totalLength: totalLength,
            container: "m2ts",
            mimeType: "video/mp2t",
            durationSeconds: durationSeconds.flatMap { $0 > 1 ? $0 : nil }
        )
    }

    private struct MplsPlayItem {
        let clipName: String
        let durationSeconds: TimeInterval
    }

    private struct MplsPlaylist {
        let name: String
        let playItems: [MplsPlayItem]
        let totalDurationSeconds: TimeInterval
    }

    private static func parseMpls(name: String, data: Data) -> MplsPlaylist? {
        let bytes = [UInt8](data)
        guard bytes.count >= 20,
              bytes[0] == 0x4D, bytes[1] == 0x50, bytes[2] == 0x4C, bytes[3] == 0x53 else {
            return nil
        }
        let playListStart = Int(readU32BE(bytes, 8))
        guard playListStart >= 16, playListStart + 10 <= bytes.count else { return nil }
        let numPlayItems = readU16BE(bytes, playListStart + 6)
        guard numPlayItems > 0 else { return nil }

        var pos = playListStart + 10
        var items: [MplsPlayItem] = []
        items.reserveCapacity(numPlayItems)
        var totalDuration: TimeInterval = 0

        for _ in 0..<numPlayItems {
            guard pos + 2 <= bytes.count else { return nil }
            let itemLen = readU16BE(bytes, pos)
            let nextPos = pos + 2 + itemLen
            guard itemLen >= 20, nextPos <= bytes.count else { return nil }

            let clipName = asciiString(bytes, pos + 2, 5).uppercased()
            let codecID = asciiString(bytes, pos + 7, 4).uppercased()
            guard codecID == "M2TS" || codecID == "FMTS" else { return nil }
            let inTime = readU32BE(bytes, pos + 14)
            let outTime = readU32BE(bytes, pos + 18)
            let duration = outTime > inTime ? Double(outTime - inTime) / 45_000.0 : 0
            items.append(MplsPlayItem(clipName: clipName, durationSeconds: duration))
            totalDuration += duration
            pos = nextPos
        }
        return MplsPlaylist(name: name, playItems: items, totalDurationSeconds: totalDuration)
    }

    private static func verifyUnencryptedM2ts(source: any IsoRandomAccessSource, firstExtent: IsoByteExtent) async throws -> Bool {
        let probeLen = Int(min(firstExtent.length, Int64(192 * 16)))
        guard probeLen >= 192 * 4 else { return false }
        let head = [UInt8](try await source.readAt(offset: firstExtent.isoOffset, length: probeLen))
        guard head.count >= 192 * 4 else { return false }

        let stride: Int
        let tsOffset: Int
        if head[4] == 0x47 && head[4 + 192] == 0x47 && head[4 + 384] == 0x47 {
            stride = 192
            tsOffset = 4
        } else if head[0] == 0x47 && head[188] == 0x47 && head[376] == 0x47 {
            stride = 188
            tsOffset = 0
        } else {
            return false
        }

        var checked = 0
        var scrambled = 0
        var offset = tsOffset
        while offset + 4 <= head.count && checked < 16 {
            if head[offset] == 0x47 {
                let pid = (Int(head[offset + 1] & 0x1F) << 8) | Int(head[offset + 2])
                let tsc = (head[offset + 3] >> 6) & 0x03
                if pid != 0x1FFF {
                    checked += 1
                    if tsc != 0 { scrambled += 1 }
                }
            }
            offset += stride
        }
        return checked > 0 && scrambled * 2 < checked
    }

    // MARK: - DVD VIDEO_TS（UDF / ISO-9660）

    private static func parseVtsVobName(_ name: String) -> (titleSet: String, part: Int)? {
        let upper = name.uppercased()
        guard upper.hasPrefix("VTS_"), upper.hasSuffix(".VOB"), upper.count == 12 else { return nil }
        let chars = Array(upper)
        guard chars[4].isNumber, chars[5].isNumber, chars[6] == "_",
              let part = Int(String(chars[7])), (1...9).contains(part) else {
            return nil
        }
        return (String(chars[4...5]), part)
    }

    private static func parseDvdFromUdf(source: any IsoRandomAccessSource, udf: UdfReader) async throws -> IsoResolvedStream? {
        guard let videoTS = try await udf.findChild(dirICB: udf.rootICB, name: "VIDEO_TS"), videoTS.isDirectory else {
            return nil
        }
        let entries = try await udf.listDirectory(dirICB: videoTS.icb)
        var grouped: [String: [(Int, [PhysicalExtent])]] = [:]
        for entry in entries where !entry.isDirectory {
            guard let parsed = parseVtsVobName(entry.name),
                  let extents = try await udf.resolveFileExtents(icb: entry.icb),
                  !extents.isEmpty else { continue }
            grouped[parsed.titleSet, default: []].append((parsed.part, extents))
        }
        return try await buildDvdStream(source: source, grouped: grouped)
    }

    private static func parseDvdFromIso9660(source: any IsoRandomAccessSource, iso: Iso9660Reader) async throws -> IsoResolvedStream? {
        guard let videoTS = try await iso.findChild(dir: iso.rootDir, name: "VIDEO_TS"), videoTS.isDirectory else {
            return nil
        }
        let entries = try await iso.listDirectory(dir: videoTS)
        var grouped: [String: [(Int, [PhysicalExtent])]] = [:]
        for entry in entries where !entry.isDirectory {
            guard let parsed = parseVtsVobName(entry.name), !entry.extents.isEmpty else { continue }
            grouped[parsed.titleSet, default: []].append((parsed.part, entry.extents))
        }
        return try await buildDvdStream(source: source, grouped: grouped)
    }

    private static func buildDvdStream(
        source: any IsoRandomAccessSource,
        grouped: [String: [(Int, [PhysicalExtent])]]
    ) async throws -> IsoResolvedStream? {
        guard !grouped.isEmpty else { return nil }
        var bestExtents: [PhysicalExtent]?
        var bestSize: Int64 = 0
        for (_, parts) in grouped {
            let ordered = parts.sorted { $0.0 < $1.0 }.flatMap(\.1)
            let size = ordered.reduce(Int64(0)) { $0 + $1.length }
            if size > bestSize {
                bestSize = size
                bestExtents = ordered
            }
        }
        guard let bestExtents,
              let (extents, totalLength) = mergeAndMapExtents(bestExtents, isoTotalSize: source.totalSize),
              totalLength >= minMediaBytes,
              let first = extents.first,
              try await verifyUnencryptedVob(source: source, firstExtent: first) else {
            return nil
        }
        return IsoResolvedStream(
            extents: extents,
            totalLength: totalLength,
            container: "vob",
            mimeType: "video/mpeg",
            durationSeconds: nil
        )
    }

    private static func verifyUnencryptedVob(source: any IsoRandomAccessSource, firstExtent: IsoByteExtent) async throws -> Bool {
        let probeLen = Int(min(firstExtent.length, 4096))
        guard probeLen >= 32 else { return false }
        let head = [UInt8](try await source.readAt(offset: firstExtent.isoOffset, length: probeLen))
        guard head.count >= 32,
              head[0] == 0x00, head[1] == 0x00, head[2] == 0x01, head[3] == 0xBA else {
            return false
        }
        var offset = 0
        while offset + 20 <= head.count {
            if head[offset] == 0x00 && head[offset + 1] == 0x00 && head[offset + 2] == 0x01 {
                let streamID = head[offset + 3]
                if (0xC0...0xEF).contains(streamID) || streamID == 0xBD {
                    let flags = head[offset + 6]
                    if (flags & 0xC0) == 0x80 && (flags & 0x30) != 0 {
                        return false
                    }
                    break
                }
            }
            offset += 1
        }
        return true
    }

    // MARK: - 区间合并

    private struct PhysicalExtent {
        let isoOffset: Int64
        let length: Int64
    }

    private static func mergeAndMapExtents(_ raw: [PhysicalExtent], isoTotalSize: Int64) -> ([IsoByteExtent], Int64)? {
        guard !raw.isEmpty else { return nil }
        var merged: [IsoByteExtent] = []
        var virtualPos: Int64 = 0
        for ext in raw {
            guard ext.length > 0 else { continue }
            guard ext.isoOffset >= 0, ext.isoOffset <= isoTotalSize, ext.length <= isoTotalSize - ext.isoOffset else {
                return nil
            }
            if let last = merged.last, last.isoOffset + last.length == ext.isoOffset {
                merged[merged.count - 1] = IsoByteExtent(
                    virtualOffset: last.virtualOffset,
                    isoOffset: last.isoOffset,
                    length: last.length + ext.length
                )
            } else {
                merged.append(IsoByteExtent(virtualOffset: virtualPos, isoOffset: ext.isoOffset, length: ext.length))
            }
            virtualPos += ext.length
        }
        guard !merged.isEmpty, virtualPos > 0 else { return nil }
        return (merged, virtualPos)
    }

    // MARK: - ECMA-167 / OSTA UDF (1.02 / 2.01 / 2.50 / 2.60)

    private struct UdfLocation {
        let block: Int64
        let partRef: Int
    }

    private struct UdfEntry {
        let name: String
        let isDirectory: Bool
        let icb: UdfLocation
    }

    private enum PartitionMapping {
        case physical(startSector: Int64, lengthSectors: Int64)
        case metadata(extents: [PhysicalExtent], blockSize: Int)
    }

    private struct UdfReader {
        let source: any IsoRandomAccessSource
        let blockSize: Int
        let partitions: [PartitionMapping]
        let rootICB: UdfLocation

        static func open(source: any IsoRandomAccessSource) async throws -> UdfReader? {
            let totalSectors = source.totalSize / Int64(sectorSize)
            var candidates: [Int64] = []
            if totalSectors > 256 { candidates.append(256) }
            if totalSectors > 1 { candidates.append(totalSectors - 1) }
            if totalSectors > 256 { candidates.append(totalSectors - 256) }

            var mainLoc: Int64 = -1
            var mainLen = 0
            var reserveLoc: Int64 = -1
            var reserveLen = 0

            for sector in candidates {
                let buf = [UInt8](try await source.readAt(offset: sector * Int64(sectorSize), length: sectorSize))
                guard buf.count >= 32 else { continue }
                if readU16LE(buf, 0) == 2 && verifyTagChecksum(buf, 0) {
                    mainLen = Int(readU32LE(buf, 16))
                    mainLoc = Int64(readU32LE(buf, 20))
                    reserveLen = Int(readU32LE(buf, 24))
                    reserveLoc = Int64(readU32LE(buf, 28))
                    break
                }
            }
            guard mainLoc >= 0, mainLen > 0 else { return nil }
            if let reader = try await parseVds(source: source, vdsStartSector: mainLoc, vdsByteLen: mainLen) {
                return reader
            }
            if reserveLoc >= 0, reserveLen > 0 {
                return try await parseVds(source: source, vdsStartSector: reserveLoc, vdsByteLen: reserveLen)
            }
            return nil
        }

        private static func parseVds(
            source: any IsoRandomAccessSource,
            vdsStartSector: Int64,
            vdsByteLen: Int
        ) async throws -> UdfReader? {
            let readLen = min(vdsByteLen, maxVdsBytes)
            let vds = [UInt8](try await source.readAt(offset: vdsStartSector * Int64(sectorSize), length: readLen))
            guard vds.count >= sectorSize else { return nil }

            var physicalByNumber: [Int: (Int64, Int64)] = [:]
            var logicalBlockSize = sectorSize
            var fsdLocation: UdfLocation?
            var partitionMapsBytes: [UInt8]?
            var numPartitionMaps = 0

            var off = 0
            while off + sectorSize <= vds.count {
                let tagID = readU16LE(vds, off)
                if tagID == 8 { break }
                if verifyTagChecksum(vds, off) {
                    switch tagID {
                    case 5:
                        let partNum = readU16LE(vds, off + 22)
                        let partStart = Int64(readU32LE(vds, off + 188))
                        let partLen = Int64(readU32LE(vds, off + 192))
                        physicalByNumber[partNum] = (partStart, partLen)
                    case 6:
                        let lbs = Int(readU32LE(vds, off + 212))
                        if lbs >= 512 && lbs <= 65536 && (lbs & (lbs - 1)) == 0 {
                            logicalBlockSize = lbs
                        }
                        let fsdBlock = Int64(readU32LE(vds, off + 248 + 4))
                        let fsdPartRef = readU16LE(vds, off + 248 + 8)
                        fsdLocation = UdfLocation(block: fsdBlock, partRef: fsdPartRef)
                        let mapTableLen = Int(readU32LE(vds, off + 264))
                        numPartitionMaps = Int(readU32LE(vds, off + 268))
                        if mapTableLen > 0, off + 440 + mapTableLen <= vds.count {
                            partitionMapsBytes = Array(vds[(off + 440)..<(off + 440 + mapTableLen)])
                        }
                    default:
                        break
                    }
                }
                off += sectorSize
            }

            guard let fsdLoc = fsdLocation, let mapsBytes = partitionMapsBytes else { return nil }
            var resolvedMaps: [PartitionMapping] = []
            var mapOff = 0
            for _ in 0..<numPartitionMaps {
                guard mapOff + 2 <= mapsBytes.count else { break }
                let mapType = Int(mapsBytes[mapOff])
                let mapLen = Int(mapsBytes[mapOff + 1])
                guard mapLen >= 2, mapOff + mapLen <= mapsBytes.count else { break }

                switch mapType {
                case 1:
                    let partNum = readU16LE(mapsBytes, mapOff + 4)
                    guard let phys = physicalByNumber[partNum] else { return nil }
                    resolvedMaps.append(.physical(startSector: phys.0, lengthSectors: phys.1))
                case 2:
                    let ident = asciiString(mapsBytes, mapOff + 5, 23).trimmingCharacters(in: CharacterSet(charactersIn: "\0"))
                    let partNum = readU16LE(mapsBytes, mapOff + 38)
                    guard let phys = physicalByNumber[partNum] else { return nil }
                    if ident.hasPrefix("*UDF Metadata Partition") {
                        let metaLoc = Int64(readU32LE(mapsBytes, mapOff + 40))
                        let mirrorLoc = Int64(readU32LE(mapsBytes, mapOff + 44))
                        let temp = UdfReader(
                            source: source,
                            blockSize: logicalBlockSize,
                            partitions: [.physical(startSector: phys.0, lengthSectors: phys.1)],
                            rootICB: UdfLocation(block: 0, partRef: 0)
                        )
                        let metaExtents: [PhysicalExtent]?
                        if let primary = try await temp.resolveFileExtents(icb: UdfLocation(block: metaLoc, partRef: 0)),
                           !primary.isEmpty {
                            metaExtents = primary
                        } else if let mirror = try await temp.resolveFileExtents(icb: UdfLocation(block: mirrorLoc, partRef: 0)),
                                  !mirror.isEmpty {
                            metaExtents = mirror
                        } else {
                            metaExtents = nil
                        }
                        guard let metaExtents else { return nil }
                        resolvedMaps.append(.metadata(extents: metaExtents, blockSize: logicalBlockSize))
                    } else {
                        resolvedMaps.append(.physical(startSector: phys.0, lengthSectors: phys.1))
                    }
                default:
                    return nil
                }
                mapOff += mapLen
            }

            guard !resolvedMaps.isEmpty else { return nil }
            let bootstrap = UdfReader(source: source, blockSize: logicalBlockSize, partitions: resolvedMaps, rootICB: UdfLocation(block: 0, partRef: 0))
            guard let fsdSector = try await bootstrap.readBlock(loc: fsdLoc),
                  readU16LE(fsdSector, 0) == 256,
                  verifyTagChecksum(fsdSector, 0) else {
                return nil
            }
            let rootBlock = Int64(readU32LE(fsdSector, 400 + 4))
            let rootPartRef = readU16LE(fsdSector, 400 + 8)
            return UdfReader(source: source, blockSize: logicalBlockSize, partitions: resolvedMaps, rootICB: UdfLocation(block: rootBlock, partRef: rootPartRef))
        }

        private func resolveBlockOffset(_ loc: UdfLocation) -> Int64? {
            guard partitions.indices.contains(loc.partRef) else { return nil }
            switch partitions[loc.partRef] {
            case .physical(let startSector, let lengthSectors):
                guard loc.block >= 0, loc.block < lengthSectors else { return nil }
                return (startSector + loc.block) * Int64(blockSize)
            case .metadata(let extents, let metaBlockSize):
                var remaining = loc.block * Int64(metaBlockSize)
                for ext in extents {
                    if remaining < ext.length {
                        return ext.isoOffset + remaining
                    }
                    remaining -= ext.length
                }
                return nil
            }
        }

        private func mapRangeToPhysical(_ loc: UdfLocation, byteLength: Int64) -> [PhysicalExtent]? {
            guard byteLength > 0 else { return [] }
            guard partitions.indices.contains(loc.partRef) else { return nil }
            switch partitions[loc.partRef] {
            case .physical(let startSector, _):
                return [PhysicalExtent(isoOffset: (startSector + loc.block) * Int64(blockSize), length: byteLength)]
            case .metadata(let extents, let metaBlockSize):
                var result: [PhysicalExtent] = []
                var skip = loc.block * Int64(metaBlockSize)
                var left = byteLength
                for ext in extents {
                    if skip >= ext.length {
                        skip -= ext.length
                        continue
                    }
                    let take = min(left, ext.length - skip)
                    result.append(PhysicalExtent(isoOffset: ext.isoOffset + skip, length: take))
                    skip = 0
                    left -= take
                    if left <= 0 { break }
                }
                return left > 0 ? nil : result
            }
        }

        private func readBlock(loc: UdfLocation) async throws -> [UInt8]? {
            guard let offset = resolveBlockOffset(loc) else { return nil }
            let data = try await source.readAt(offset: offset, length: blockSize)
            guard data.count >= blockSize else { return nil }
            return [UInt8](data)
        }

        private struct ParsedFileEntry {
            let infoLength: Int64
            let adType: Int
            let inlineData: Data?
            let extents: [PhysicalExtent]
        }

        private func parseFileEntry(icb: UdfLocation) async throws -> ParsedFileEntry? {
            guard let sector = try await readBlock(loc: icb), verifyTagChecksum(sector, 0) else { return nil }
            let tagID = readU16LE(sector, 0)
            let fixedSize: Int
            let lEaOffset: Int
            let lAdOffset: Int
            switch tagID {
            case 261:
                fixedSize = 176; lEaOffset = 168; lAdOffset = 172
            case 266:
                fixedSize = 216; lEaOffset = 208; lAdOffset = 212
            default:
                return nil
            }
            let icbFlags = readU16LE(sector, 16 + 18)
            let adType = icbFlags & 0x07
            let infoLengthU64 = readU64LE(sector, 56)
            guard infoLengthU64 <= UInt64(Int64.max) else { return nil }
            let infoLength = Int64(infoLengthU64)
            let lEa = Int(readU32LE(sector, lEaOffset))
            let lAd = Int(readU32LE(sector, lAdOffset))
            let adStart = fixedSize + lEa
            guard lEa >= 0, lAd >= 0, adStart + lAd <= sector.count else { return nil }

            if adType == 3 {
                let len = Int(min(infoLength, Int64(lAd)))
                return ParsedFileEntry(
                    infoLength: infoLength,
                    adType: adType,
                    inlineData: Data(sector[adStart..<(adStart + max(0, len))]),
                    extents: []
                )
            }

            var collected: [PhysicalExtent] = []
            var remainingInfo = infoLength
            var currentBuf = sector
            var curOff = adStart
            var curEnd = adStart + lAd
            var curPartRef = icb.partRef
            var chainCount = 0

            while remainingInfo > 0 && chainCount < maxChainExtents {
                var chainedNext: UdfLocation?
                switch adType {
                case 0: // ShortAD (8 bytes)
                    while curOff + 8 <= curEnd && remainingInfo > 0 {
                        let rawLen = readU32LE(currentBuf, curOff)
                        let extType = Int((rawLen >> 30) & 0x03)
                        let extLen = Int64(rawLen & 0x3FFFFFFF)
                        let extPos = Int64(readU32LE(currentBuf, curOff + 4))
                        curOff += 8
                        if extLen == 0 { break }
                        if extType == 3 {
                            chainedNext = UdfLocation(block: extPos, partRef: curPartRef)
                            break
                        }
                        if extType == 0 {
                            let take = min(extLen, remainingInfo)
                            guard let mapped = mapRangeToPhysical(UdfLocation(block: extPos, partRef: curPartRef), byteLength: take) else {
                                return nil
                            }
                            collected.append(contentsOf: mapped)
                            remainingInfo -= take
                        }
                    }
                case 1: // LongAD (16 bytes)
                    while curOff + 16 <= curEnd && remainingInfo > 0 {
                        let rawLen = readU32LE(currentBuf, curOff)
                        let extType = Int((rawLen >> 30) & 0x03)
                        let extLen = Int64(rawLen & 0x3FFFFFFF)
                        let extBlock = Int64(readU32LE(currentBuf, curOff + 4))
                        let extPartRef = readU16LE(currentBuf, curOff + 8)
                        curOff += 16
                        if extLen == 0 { break }
                        if extType == 3 {
                            chainedNext = UdfLocation(block: extBlock, partRef: extPartRef)
                            break
                        }
                        if extType == 0 {
                            let take = min(extLen, remainingInfo)
                            guard let mapped = mapRangeToPhysical(UdfLocation(block: extBlock, partRef: extPartRef), byteLength: take) else {
                                return nil
                            }
                            collected.append(contentsOf: mapped)
                            remainingInfo -= take
                        }
                    }
                case 2: // ExtendedAD (20 bytes)
                    while curOff + 20 <= curEnd && remainingInfo > 0 {
                        let rawLen = readU32LE(currentBuf, curOff)
                        let extType = Int((rawLen >> 30) & 0x03)
                        let extLen = Int64(rawLen & 0x3FFFFFFF)
                        let extBlock = Int64(readU32LE(currentBuf, curOff + 12))
                        let extPartRef = readU16LE(currentBuf, curOff + 16)
                        curOff += 20
                        if extLen == 0 { break }
                        if extType == 3 {
                            chainedNext = UdfLocation(block: extBlock, partRef: extPartRef)
                            break
                        }
                        if extType == 0 {
                            let take = min(extLen, remainingInfo)
                            guard let mapped = mapRangeToPhysical(UdfLocation(block: extBlock, partRef: extPartRef), byteLength: take) else {
                                return nil
                            }
                            collected.append(contentsOf: mapped)
                            remainingInfo -= take
                        }
                    }
                default:
                    return nil
                }

                if let nextLoc = chainedNext {
                    chainCount += 1
                    guard let nextSector = try await readBlock(loc: nextLoc),
                          readU16LE(nextSector, 0) == 258,
                          verifyTagChecksum(nextSector, 0) else {
                        break
                    }
                    let nextLen = Int(readU32LE(nextSector, 20))
                    guard nextLen > 0, 24 + nextLen <= nextSector.count else { break }
                    currentBuf = nextSector
                    curOff = 24
                    curEnd = 24 + nextLen
                    curPartRef = nextLoc.partRef
                } else {
                    break
                }
            }

            return ParsedFileEntry(infoLength: infoLength, adType: adType, inlineData: nil, extents: collected)
        }

        func resolveFileExtents(icb: UdfLocation) async throws -> [PhysicalExtent]? {
            guard let fe = try await parseFileEntry(icb: icb), fe.adType != 3 else { return nil }
            return fe.extents
        }

        func readFileBytes(icb: UdfLocation, maxBytes: Int) async throws -> Data? {
            guard let fe = try await parseFileEntry(icb: icb),
                  fe.infoLength > 0, fe.infoLength <= Int64(maxBytes) else {
                return nil
            }
            if let inline = fe.inlineData { return inline }
            var out = Data()
            out.reserveCapacity(Int(fe.infoLength))
            var remaining = Int(fe.infoLength)
            for ext in fe.extents {
                let toRead = Int(min(ext.length, Int64(remaining)))
                if toRead <= 0 { break }
                let chunk = try await source.readAt(offset: ext.isoOffset, length: toRead)
                guard chunk.count >= toRead else { return nil }
                out.append(chunk.prefix(toRead))
                remaining -= toRead
            }
            return remaining == 0 ? out : nil
        }

        func listDirectory(dirICB: UdfLocation) async throws -> [UdfEntry] {
            guard let data = try await readFileBytes(icb: dirICB, maxBytes: maxDirBytes) else { return [] }
            let bytes = [UInt8](data)
            var entries: [UdfEntry] = []
            var pos = 0
            while pos + 38 <= bytes.count {
                let tagID = readU16LE(bytes, pos)
                guard tagID == 257, verifyTagChecksum(bytes, pos) else { break }
                let characteristics = bytes[pos + 18]
                let lFi = Int(bytes[pos + 19])
                let icbBlock = Int64(readU32LE(bytes, pos + 20 + 4))
                let icbPartRef = readU16LE(bytes, pos + 20 + 8)
                let lIu = readU16LE(bytes, pos + 36)
                let nameStart = pos + 38 + lIu
                let nameEnd = nameStart + lFi
                guard nameEnd <= bytes.count else { break }
                let totalLen = ((38 + lIu + lFi + 3) / 4) * 4
                let isDeleted = (characteristics & 0x04) != 0
                let isParent = (characteristics & 0x08) != 0
                let isDir = (characteristics & 0x02) != 0
                if !isDeleted, !isParent, lFi > 0 {
                    let name = decodeOstaCompressedUnicode(bytes, nameStart, lFi)
                    if !name.isEmpty {
                        entries.append(UdfEntry(name: name, isDirectory: isDir, icb: UdfLocation(block: icbBlock, partRef: icbPartRef)))
                    }
                }
                pos += totalLen
            }
            return entries
        }

        func findChild(dirICB: UdfLocation, name targetName: String) async throws -> UdfEntry? {
            let entries = try await listDirectory(dirICB: dirICB)
            return entries.first { $0.name.caseInsensitiveCompare(targetName) == .orderedSame }
        }
    }

    // MARK: - ISO-9660

    private struct Iso9660Entry {
        let name: String
        let isDirectory: Bool
        let extents: [PhysicalExtent]
    }

    private struct Iso9660Reader {
        let source: any IsoRandomAccessSource
        let blockSize: Int
        let rootDir: Iso9660Entry

        static func open(source: any IsoRandomAccessSource) async throws -> Iso9660Reader? {
            let pvd = [UInt8](try await source.readAt(offset: Int64(16 * sectorSize), length: sectorSize))
            guard pvd.count >= 190, pvd[0] == 0x01, asciiString(pvd, 1, 5) == "CD001" else { return nil }
            let rawBlockSize = readU16LE(pvd, 128)
            let blockSize = (512...65536).contains(rawBlockSize) ? rawBlockSize : sectorSize
            let rootRecLen = Int(pvd[156])
            guard rootRecLen >= 34, 156 + rootRecLen <= pvd.count else { return nil }
            let rootLba = Int64(readU32LE(pvd, 156 + 2))
            let rootLen = Int64(readU32LE(pvd, 156 + 10))
            let root = Iso9660Entry(
                name: "",
                isDirectory: true,
                extents: [PhysicalExtent(isoOffset: rootLba * Int64(blockSize), length: rootLen)]
            )
            return Iso9660Reader(source: source, blockSize: blockSize, rootDir: root)
        }

        func listDirectory(dir: Iso9660Entry) async throws -> [Iso9660Entry] {
            guard let ext = dir.extents.first else { return [] }
            let dirLen = Int(min(ext.length, Int64(maxDirBytes)))
            guard dirLen > 0 else { return [] }
            let bytes = [UInt8](try await source.readAt(offset: ext.isoOffset, length: dirLen))
            guard !bytes.isEmpty else { return [] }

            var order: [String] = []
            var buckets: [String: (Bool, [PhysicalExtent])] = [:]
            var pos = 0
            while pos < bytes.count {
                let recLen = Int(bytes[pos])
                if recLen == 0 {
                    let nextSector = ((pos / blockSize) + 1) * blockSize
                    if nextSector <= pos { break }
                    pos = nextSector
                    continue
                }
                guard recLen >= 34, pos + recLen <= bytes.count else { break }
                let lba = Int64(readU32LE(bytes, pos + 2))
                let dataLen = Int64(readU32LE(bytes, pos + 10))
                let flags = bytes[pos + 25]
                let idLen = Int(bytes[pos + 32])
                if idLen > 0, pos + 33 + idLen <= pos + recLen {
                    let isSpecial = idLen == 1 && (bytes[pos + 33] == 0x00 || bytes[pos + 33] == 0x01)
                    if !isSpecial {
                        let rawName = asciiString(bytes, pos + 33, idLen).split(separator: ";", maxSplits: 1).first.map(String.init) ?? ""
                        let isDir = (flags & 0x02) != 0
                        if !rawName.isEmpty {
                            let key = rawName.uppercased()
                            if buckets[key] == nil { order.append(key) }
                            var entry = buckets[key] ?? (isDir, [])
                            entry.1.append(PhysicalExtent(isoOffset: lba * Int64(blockSize), length: dataLen))
                            buckets[key] = entry
                        }
                    }
                }
                pos += recLen
            }
            return order.compactMap { key in
                guard let bucket = buckets[key] else { return nil }
                return Iso9660Entry(name: key, isDirectory: bucket.0, extents: bucket.1)
            }
        }

        func findChild(dir: Iso9660Entry, name targetName: String) async throws -> Iso9660Entry? {
            let entries = try await listDirectory(dir: dir)
            return entries.first { $0.name.caseInsensitiveCompare(targetName) == .orderedSame }
        }
    }

    // MARK: - 字节序与编码工具

    private static func verifyTagChecksum(_ buf: [UInt8], _ offset: Int) -> Bool {
        guard offset + 16 <= buf.count else { return false }
        var sum = 0
        for i in 0..<16 where i != 4 {
            sum += Int(buf[offset + i])
        }
        return (sum & 0xFF) == Int(buf[offset + 4])
    }

    private static func decodeOstaCompressedUnicode(_ buf: [UInt8], _ offset: Int, _ length: Int) -> String {
        guard length > 1, offset + length <= buf.count else { return "" }
        switch buf[offset] {
        case 8:
            var scalars = String.UnicodeScalarView()
            scalars.reserveCapacity(length - 1)
            for i in 1..<length {
                scalars.append(UnicodeScalar(buf[offset + i]))
            }
            return String(scalars)
        case 16:
            var units: [UInt16] = []
            units.reserveCapacity((length - 1) / 2)
            var i = 1
            while i + 1 < length {
                units.append((UInt16(buf[offset + i]) << 8) | UInt16(buf[offset + i + 1]))
                i += 2
            }
            return String(decoding: units, as: UTF16.self)
        default:
            return ""
        }
    }

    private static func asciiString(_ buf: [UInt8], _ offset: Int, _ length: Int) -> String {
        guard offset >= 0, length > 0, offset + length <= buf.count else { return "" }
        return String(decoding: buf[offset..<(offset + length)], as: UTF8.self)
    }

    private static func readU16LE(_ buf: [UInt8], _ offset: Int) -> Int {
        Int(buf[offset]) | (Int(buf[offset + 1]) << 8)
    }

    private static func readU32LE(_ buf: [UInt8], _ offset: Int) -> UInt32 {
        UInt32(buf[offset])
            | (UInt32(buf[offset + 1]) << 8)
            | (UInt32(buf[offset + 2]) << 16)
            | (UInt32(buf[offset + 3]) << 24)
    }

    private static func readU64LE(_ buf: [UInt8], _ offset: Int) -> UInt64 {
        UInt64(readU32LE(buf, offset)) | (UInt64(readU32LE(buf, offset + 4)) << 32)
    }

    private static func readU16BE(_ buf: [UInt8], _ offset: Int) -> Int {
        (Int(buf[offset]) << 8) | Int(buf[offset + 1])
    }

    private static func readU32BE(_ buf: [UInt8], _ offset: Int) -> UInt32 {
        (UInt32(buf[offset]) << 24)
            | (UInt32(buf[offset + 1]) << 16)
            | (UInt32(buf[offset + 2]) << 8)
            | UInt32(buf[offset + 3])
    }
}
