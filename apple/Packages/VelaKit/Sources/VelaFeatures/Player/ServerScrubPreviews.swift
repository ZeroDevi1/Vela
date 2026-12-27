import CoreGraphics
import Foundation
import ImageIO
import VelaCore
import VelaNetwork
import VelaPlayer

/// 索引和图片只供当前媒体版本使用。Jellyfin 同一张图板上的多帧共用一次下载，支持多图板 LRU 缓存与邻近预取。
actor ServerScrubPreviews {
    private enum Index: Sendable {
        case jellyfin(JellyfinTrickplayLayout)
        case emby(itemID: String, thumbnails: [EmbySeekThumbnail])
    }

    private let client: MediaServerClient
    private let itemID: String
    private let source: MediaSourceInfo
    private var indexTask: Task<Index?, Never>?
    private var allowsPrefetch = true

    private var decodedTiles: [Int: CGImage] = [:]
    private var decodedTileOrder: [Int] = []
    private var rawTiles: [Int: Data] = [:]
    private var rawTileOrder: [Int] = []
    private var tileTransfers: [Int: Task<CGImage?, Never>] = [:]
    private var embyTransfers: [Int64: Task<CGImage?, Never>] = [:]

    private static let maxDecodedTiles = 6
    private static let maxRawTiles = 24
    private let decodedByteLimit = (DevicePerformanceProfile.current.isLowMemoryDevice ? 32 : 64) * 1_048_576
    private static let rawByteLimit = 16 * 1_048_576

    init(client: MediaServerClient, itemID: String, source: MediaSourceInfo) {
        self.client = client
        self.itemID = itemID
        self.source = source
    }

    deinit {
        indexTask?.cancel()
        tileTransfers.values.forEach { $0.cancel() }
        embyTransfers.values.forEach { $0.cancel() }
    }

    /// 起播后预加载缩略图索引，非计费网络下同时预热当前时间附近的 Trickplay 图板。
    func preload(around time: TimeInterval, isMetered: Bool) async -> Bool {
        allowsPrefetch = !isMetered
        let task = ensureIndexTask()
        guard let index = await task.value, !Task.isCancelled else { return false }
        if case .jellyfin(let layout) = index, !isMetered, layout.interval > 0, layout.columns > 0, layout.rows > 0 {
            let interval = Double(layout.interval) / 1000
            let sample = max(0, Int(min((time / interval).rounded(), Double(layout.thumbnailCount - 1))))
            let tileNumber = sample / (layout.columns * layout.rows)
            _ = await loadTile(number: tileNumber, layout: layout, prefetchAdjacent: true)
        }
        return true
    }

    func frame(at time: TimeInterval) async -> ScrubPreviewFrameSample? {
        let task = ensureIndexTask()
        guard let index = await task.value, !Task.isCancelled else { return nil }
        switch index {
        case .jellyfin(let layout):
            let interval = Double(layout.interval) / 1000
            let sample = max(0, Int(min((time / interval).rounded(), Double(layout.thumbnailCount - 1))))
            let frameTime = Double(sample) * interval
            guard abs(frameTime - time) <= max(5, interval) else { return nil }
            let (number, cell) = sample.quotientAndRemainder(dividingBy: layout.columns * layout.rows)
            guard let tile = await loadTile(number: number, layout: layout, prefetchAdjacent: allowsPrefetch), !Task.isCancelled else { return nil }
            let rect = CGRect(x: (cell % layout.columns) * layout.width, y: (cell / layout.columns) * layout.height,
                              width: layout.width, height: layout.height)
            guard rect.maxX <= CGFloat(tile.width), rect.maxY <= CGFloat(tile.height),
                  let cellImage = tile.cropping(to: rect),
                  let bitmap = CGContext(data: nil, width: layout.width, height: layout.height, bitsPerComponent: 8,
                                         bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                         bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
            // 拷出小图，避免缓存一格时仍持有整张图板的解码内存。
            bitmap.draw(cellImage, in: CGRect(origin: .zero, size: rect.size))
            return bitmap.makeImage().map { ScrubPreviewFrameSample(image: $0, time: frameTime) }
        case .emby(let itemID, let thumbnails):
            guard let entry = Self.nearestThumbnail(to: time, in: thumbnails) else { return nil }
            let frameTime = Ticks.seconds(entry.positionTicks)
            guard abs(frameTime - time) <= 10,
                  let image = await loadEmbyImage(itemID: itemID, entry: entry), !Task.isCancelled else { return nil }
            return ScrubPreviewFrameSample(image: image, time: frameTime)
        }
    }

    private func ensureIndexTask() -> Task<Index?, Never> {
        if let indexTask { return indexTask }
        let task = Task { [client, itemID, source] in
            try? await Self.loadIndex(client: client, itemID: itemID, source: source)
        }
        indexTask = task
        return task
    }

    private static func nearestThumbnail(to time: TimeInterval, in thumbnails: [EmbySeekThumbnail]) -> EmbySeekThumbnail? {
        guard !thumbnails.isEmpty else { return nil }
        let targetTicks = Ticks.ticks(time)
        var low = 0
        var high = thumbnails.count
        while low < high {
            let mid = low + (high - low) / 2
            if thumbnails[mid].positionTicks < targetTicks {
                low = mid + 1
            } else {
                high = mid
            }
        }
        if low == 0 { return thumbnails[0] }
        if low == thumbnails.count { return thumbnails[thumbnails.count - 1] }
        let prev = thumbnails[low - 1]
        let next = thumbnails[low]
        return abs(prev.positionTicks - targetTicks) <= abs(next.positionTicks - targetTicks) ? prev : next
    }

    private static func loadIndex(client: MediaServerClient, itemID: String, source: MediaSourceInfo) async throws -> Index? {
        switch client.kind {
        case .jellyfin:
            let layouts = try await client.trickplayLayouts(itemID: itemID, mediaSourceID: source.id)
            return layouts.filter { layout in
                (1...480).contains(layout.width) && (1...480).contains(layout.height)
                    && (1...20).contains(layout.columns) && (1...20).contains(layout.rows)
                    && (1...1_000_000).contains(layout.thumbnailCount) && layout.interval > 0
                    && layout.width * layout.height * layout.columns * layout.rows <= 8_000_000
            }.max(by: { $0.width < $1.width }).map(Index.jellyfin)
        case .emby:
            let thumbnailItemID: String
            if let sourceItemID = source.itemID, !sourceItemID.isEmpty, sourceItemID != "0" {
                thumbnailItemID = sourceItemID
            } else if source.id.hasPrefix("mediasource_"), let version = Int64(source.id.dropFirst("mediasource_".count)), version > 0 {
                thumbnailItemID = String(version)
            } else {
                // 旧版的媒体源 ID 未必等于条目 ID。只在确认主版本时使用该条目的 BIF 索引。
                let details = try await client.itemDetails(id: itemID)
                guard details.mediaSources.first?.id == source.id else { return nil }
                thumbnailItemID = itemID
            }
            let thumbnails = try await client.embySeekThumbnails(itemID: thumbnailItemID)
                .sorted { $0.positionTicks < $1.positionTicks }
            return thumbnails.isEmpty ? nil : .emby(itemID: thumbnailItemID, thumbnails: thumbnails)
        case .navidrome:
            return nil
        }
    }

    private func loadTile(number: Int, layout: JellyfinTrickplayLayout, prefetchAdjacent: Bool) async -> CGImage? {
        if let cached = decodedTiles[number] {
            touch(&decodedTileOrder, key: number)
            if prefetchAdjacent { scheduleAdjacentTilePrefetch(after: number, layout: layout) }
            return cached
        }

        if let data = rawTiles[number], let decoded = Self.decode(data, maxPixels: 8_000_000) {
            touch(&rawTileOrder, key: number)
            cacheDecodedTile(decoded, number: number)
            if prefetchAdjacent { scheduleAdjacentTilePrefetch(after: number, layout: layout) }
            return decoded
        }

        for (transferNumber, task) in tileTransfers where abs(transferNumber - number) > 2 {
            task.cancel()
            tileTransfers[transferNumber] = nil
        }

        let transferTask: Task<CGImage?, Never>
        if let existing = tileTransfers[number] {
            transferTask = existing
        } else {
            let task = Task { [client, itemID, source] in
                guard let data = try? await client.trickplayTile(itemID: itemID, mediaSourceID: source.id,
                                                                 width: layout.width, index: number),
                      !Task.isCancelled else { return nil as CGImage? }
                self.storeRawTile(data, number: number)
                return Self.decode(data, maxPixels: 8_000_000)
            }
            tileTransfers[number] = task
            transferTask = task
        }

        let image = await transferTask.value
        if tileTransfers[number] == transferTask {
            tileTransfers[number] = nil
        }
        if let image {
            cacheDecodedTile(image, number: number)
            if prefetchAdjacent { scheduleAdjacentTilePrefetch(after: number, layout: layout) }
        }
        return image
    }

    private func loadEmbyImage(itemID: String, entry: EmbySeekThumbnail) async -> CGImage? {
        for (ticks, task) in embyTransfers where ticks != entry.positionTicks {
            task.cancel()
            embyTransfers[ticks] = nil
        }
        let task: Task<CGImage?, Never>
        if let existing = embyTransfers[entry.positionTicks] {
            task = existing
        } else {
            let created = Task { [client, source] in
                guard let data = try? await client.embySeekThumbnail(itemID: itemID, mediaSourceID: source.id, thumbnail: entry),
                      !Task.isCancelled else { return nil as CGImage? }
                return Self.decode(data, maxPixels: 1_000_000)
            }
            embyTransfers[entry.positionTicks] = created
            task = created
        }
        let image = await task.value
        if embyTransfers[entry.positionTicks] == task { embyTransfers[entry.positionTicks] = nil }
        return image
    }

    private func scheduleAdjacentTilePrefetch(after number: Int, layout: JellyfinTrickplayLayout) {
        let cellsPerTile = max(1, layout.columns * layout.rows)
        let maxTileNumber = max(0, (layout.thumbnailCount - 1) / cellsPerTile)
        let next = number + 1
        guard next <= maxTileNumber, decodedTiles[next] == nil, rawTiles[next] == nil,
              tileTransfers.isEmpty, !DevicePerformanceProfile.current.isPowerOrThermalConstrained else { return }
        // 预热下一张图板不应把用户正在拖动的当前图板挤出缓存。
        if let current = decodedTiles[number], current.bytesPerRow * current.height > decodedByteLimit / 2 { return }
        tileTransfers[next] = Task(priority: .utility) { [client, itemID, source] in
            defer { if !Task.isCancelled { self.tileTransfers[next] = nil } }
            guard let data = try? await client.trickplayTile(itemID: itemID, mediaSourceID: source.id,
                                                             width: layout.width, index: next),
                  !Task.isCancelled else { return nil as CGImage? }
            self.storeRawTile(data, number: next)
            guard let image = Self.decode(data, maxPixels: 8_000_000) else { return nil }
            self.cacheDecodedTile(image, number: next)
            return image
        }
    }

    private func storeRawTile(_ data: Data, number: Int) {
        rawTiles[number] = data
        touch(&rawTileOrder, key: number)
        while rawTileOrder.count > Self.maxRawTiles || rawTiles.values.reduce(0, { $0 + $1.count }) > Self.rawByteLimit {
            let victim = rawTileOrder.removeFirst()
            rawTiles.removeValue(forKey: victim)
        }
    }

    private func cacheDecodedTile(_ image: CGImage, number: Int) {
        decodedTiles[number] = image
        touch(&decodedTileOrder, key: number)
        // 图板尺寸由服务器决定，仅限制张数会让几张大图常驻上百 MiB。
        while decodedTileOrder.count > Self.maxDecodedTiles ||
            decodedTiles.values.reduce(0, { $0 + $1.bytesPerRow * $1.height }) > decodedByteLimit {
            let victim = decodedTileOrder.removeFirst()
            decodedTiles.removeValue(forKey: victim)
        }
    }

    private func touch(_ order: inout [Int], key: Int) {
        if let index = order.firstIndex(of: key) {
            order.remove(at: index)
        }
        order.append(key)
    }

    private static func decode(_ data: Data, maxPixels: Int) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int, width > 0,
              let height = properties[kCGImagePropertyPixelHeight] as? Int, height > 0,
              height <= maxPixels / width else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary)
    }
}
