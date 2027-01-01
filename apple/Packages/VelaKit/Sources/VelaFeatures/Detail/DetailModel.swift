import Foundation
import Observation
import VelaCore
import VelaNetwork

/// 详情页数据：主信息先到先显示，季 / 集 / 类似作品各自独立加载，单项失败不影响其余分区。
@MainActor
@Observable
final class DetailModel {
    let seed: MediaItem
    private(set) var details: ItemDetails?
    private(set) var loadError: String?
    private(set) var seasons: [MediaItem] = []
    /// 剧集：下一集；单集：所在季的全部单集。
    private(set) var nextUp: MediaItem?
    private(set) var siblingEpisodes: [MediaItem] = []
    private(set) var similar: [MediaItem] = []
    /// 「由 X 执导」：每位导演（最多两位）的其他作品，不含本条目所属的作品。
    private(set) var directorWorks: [DirectorWorks] = []
    /// 本地预告片与花絮（幕后、删减片段等）。
    private(set) var trailers: [MediaItem] = []
    private(set) var specialFeatures: [MediaItem] = []
    /// 多段文件的全部段（第一段为本条目）；单文件为空。
    private(set) var parts: [MediaItem] = []
    /// `parts` 所属的版本（媒体源 id）；与 `selectedSourceID` 不一致时说明分段还没按新版本加载。
    private(set) var partsSourceID: String?
    private(set) var actionError: String?
    /// 操作已提交的提示（如刷新元数据）；与 `actionError` 互斥。
    private(set) var actionNotice: String?
    private(set) var isRefreshingMetadata = false
    @ObservationIgnored private var delayedReloadTask: Task<Void, Never>?
    @ObservationIgnored private var loadGeneration = 0
    @ObservationIgnored private var lastServerDetails: ItemDetails?
    /// 客户端合并进来的同一部电影的其他条目（见 `MediaItemMerger`），其媒体源作为额外版本供选择。
    private(set) var alternates: [ItemDetails] = []
    /// 宽屏剧集页内嵌显示的季（`selectedSeasonID`）及其单集；iPhone 版式走季页面，不加载。
    var selectedSeasonID: String?
    private(set) var seasonEpisodes: LoadState<[MediaItem]> = .idle

    struct DirectorWorks: Identifiable, Sendable {
        var director: ItemDetails.Person
        var items: [MediaItem]
        var id: String { director.id }
    }

    /// 一个可选版本：媒体源及其所属条目。合并条目的版本播放时要用所属条目的 id。
    struct SourceOption: Identifiable {
        var item: MediaItem
        var source: MediaSourceInfo
        var id: String { source.id }
    }

    /// 播放源选择（单集 / 电影）。
    var selectedSourceID: String?
    /// -1 表示静音。
    var selectedAudioIndex: Int?
    /// -1 表示关闭。
    var selectedSubtitleIndex: Int?

    init(item: MediaItem) {
        seed = item
    }

    var item: MediaItem { details?.item ?? seed }

    /// 本条目的媒体源在前，合并条目的媒体源在后。
    var sourceOptions: [SourceOption] {
        guard let details else { return [] }
        let own = details.mediaSources.map { SourceOption(item: details.item, source: $0) }
        let others = alternates.flatMap { alternate in alternate.mediaSources.map { SourceOption(item: alternate.item, source: $0) } }
        return own + others
    }

    private var selectedOption: SourceOption? {
        let options = sourceOptions
        return options.first { $0.id == selectedSourceID } ?? options.first
    }

    var selectedSource: MediaSourceInfo? { selectedOption?.source }

    /// 播放时使用的条目：选中合并条目的版本时为该条目，否则为当前条目。
    var playbackItem: MediaItem { selectedOption?.item ?? item }

    func load(client: MediaServerClient, polling: Bool = false) async {
        guard !Task.isCancelled else { return }
        loadGeneration += 1
        let generation = loadGeneration
        do {
            let details = try await client.itemDetails(id: seed.id)
            guard !Task.isCancelled, generation == loadGeneration else { return }
            // 比较服务端原始详情，不让本地 STRM 探测补齐的音轨造成误判。
            if polling, lastServerDetails == details { return }
            self.details = details
            loadError = nil
            resetSelections()
        } catch {
            guard !Task.isCancelled, generation == loadGeneration, !polling else { return }
            loadError = error.localizedDescription
        }

        // 各分区相互独立：并发请求，哪个先返回先显示；单个失败只缺对应分区。
        let item = item
        let details = details
        // 页面重新出现时 `.task` 会再次加载：按追加方式填充的分区先清空，避免重复。
        directorWorks = []
        await withTaskGroup(of: Section.self) { group in
            // 合并版本不阻塞默认播放源或其他分区；慢服务器上的一个版本不会拖住全部内容。
            if !seed.mergedItemIDs.isEmpty {
                group.addTask { .alternates(await self.loadAlternates(client: client)) }
            }
            // STRM 首次入库尚未探测流信息时，后台静默触发一次 PlaybackInfo 补齐详情页音轨/字幕选择。
            if item.kind.isPlayable, let currentDetails = details,
               Self.needsStrmStreamProbe(currentDetails) {
                let targetID = item.id
                group.addTask {
                    let probeCaps = PlaybackCapabilities(supportsAV1: false, supportsDolbyVision: false, supportsHDR10: false)
                    let probed = (try? await client.playbackInfo(itemID: targetID, capabilities: probeCaps).mediaSources) ?? []
                    return .probedMediaSources(probed)
                }
            }
            switch item.kind {
            case .series:
                group.addTask { .seasons((try? await client.seasons(seriesID: item.id)) ?? []) }
                group.addTask { .nextUp(try? await client.nextUp(seriesID: item.id)) }
            case .episode:
                if let seriesID = item.seriesID {
                    group.addTask { .siblings((try? await client.episodes(seriesID: seriesID, seasonID: item.seasonID)) ?? []) }
                }
            default:
                break
            }
            if item.kind == .movie || item.kind == .series {
                if (details?.localTrailerCount ?? 0) > 0 {
                    group.addTask { .trailers((try? await client.localTrailers(itemID: item.id)) ?? []) }
                }
                group.addTask { .features((try? await client.specialFeatures(itemID: item.id)) ?? []) }
            }
            // 单集本身没有推荐数据，使用所属剧集的推荐（与 Android 一致）。
            if let similarID = item.kind == .episode ? item.seriesID : item.id {
                group.addTask { .similar((try? await client.similarItems(itemID: similarID)) ?? []) }
            }
            let ownWorkID = item.kind == .episode ? item.seriesID : item.id
            for director in (details?.people ?? []).filter({ $0.type == "Director" }).prefix(2) {
                group.addTask {
                    let query = ItemQuery(includeItemTypes: ["Movie", "Series"], recursive: true, limit: 20, personIDs: [director.id])
                    let works = ((try? await client.items(query).items) ?? []).filter { $0.id != ownWorkID }
                    return .directorWorks(DirectorWorks(director: director, items: works))
                }
            }
            for await section in group {
                guard !Task.isCancelled, generation == loadGeneration else {
                    group.cancelAll()
                    return
                }
                apply(section)
            }
        }
        guard !Task.isCancelled, generation == loadGeneration else { return }
        if loadError == nil { lastServerDetails = details }
        // 季与下一集都返回后再定默认季，避免季先到时选错（用户已手动切换过则保留）。
        if item.kind == .series, selectedSeasonID == nil {
            selectedSeasonID = defaultSeasonID
        }
    }

    private enum Section: Sendable {
        case seasons([MediaItem]), nextUp(MediaItem?), siblings([MediaItem])
        case trailers([MediaItem]), features([MediaItem]), similar([MediaItem])
        case directorWorks(DirectorWorks)
        case alternates([ItemDetails])
        case probedMediaSources([MediaSourceInfo])
    }

    private func apply(_ section: Section) {
        switch section {
        case .probedMediaSources(let probed):
            guard !probed.isEmpty, var current = details else { return }
            let merged = Self.mergeProbedSources(existing: current.mediaSources, probed: probed)
            guard merged.contains(where: { !$0.mediaStreams.isEmpty }) else { return }
            current.mediaSources = merged
            if let ticks = merged.first(where: { ($0.runTimeTicks ?? 0) > 0 })?.runTimeTicks,
               (current.item.runTimeTicks ?? 0) <= 0 {
                current.item.runTimeTicks = ticks
            }
            details = current
            resetSelections()
        case .alternates(let value):
            alternates = value
            // 保留仍有效的用户选择；刷新后版本消失/加载失败时，回退到当前可用源。
            if !sourceOptions.contains(where: { $0.id == selectedSourceID }) {
                selectedSourceID = nil
                resetSelections()
            }
        case .seasons(let value): seasons = value
        case .nextUp(let value): nextUp = value
        case .siblings(let value): siblingEpisodes = value
        case .trailers(let value): trailers = value
        case .features(let value): specialFeatures = value
        case .similar(let value): similar = value
        case .directorWorks(let value):
            guard !value.items.isEmpty else { return }
            directorWorks.append(value)
        }
    }

    private static func needsStrmStreamProbe(_ details: ItemDetails) -> Bool {
        let sources = details.mediaSources
        guard !sources.isEmpty, sources.allSatisfy({ $0.mediaStreams.isEmpty }) else { return false }
        return sources.contains(where: \.isStrmSource)
            || (details.path ?? "").split(separator: "?").first.map(String.init)?.lowercased().hasSuffix(".strm") == true
    }

    private static func mergeProbedSources(existing: [MediaSourceInfo], probed: [MediaSourceInfo]) -> [MediaSourceInfo] {
        let byID = Dictionary(uniqueKeysWithValues: probed.map { ($0.id.lowercased(), $0) })
        return existing.enumerated().map { index, source in
            guard let matched = byID[source.id.lowercased()] ?? (index < probed.count ? probed[index] : nil),
                  !matched.mediaStreams.isEmpty else { return source }
            var updated = source
            if let container = matched.container, !container.isEmpty { updated.container = container }
            if let ticks = matched.runTimeTicks, ticks > 0 { updated.runTimeTicks = ticks }
            if let bitrate = matched.bitrate, bitrate > 0 { updated.bitrate = bitrate }
            updated.mediaStreams = matched.mediaStreams
            if let audio = matched.defaultAudioStreamIndex { updated.defaultAudioStreamIndex = audio }
            if let sub = matched.defaultSubtitleStreamIndex { updated.defaultSubtitleStreamIndex = sub }
            return updated
        }
    }

    /// 宽屏剧集页默认显示的季：下一集所在季，否则第一个正片季（跳过「特别季」，季号 0）。
    var defaultSeasonID: String? {
        if let id = nextUp?.seasonID, seasons.contains(where: { $0.id == id }) { return id }
        return (seasons.first { ($0.indexNumber ?? 0) > 0 } ?? seasons.first)?.id
    }

    /// 加载 `selectedSeasonID` 的单集。切换季时调用；返回前季已被再次切换则丢弃结果。
    func loadSeasonEpisodes(client: MediaServerClient) async {
        guard item.kind == .series, let seasonID = selectedSeasonID else { return }
        seasonEpisodes = .loading
        let seriesID = item.id
        let result = await capture { try await client.episodes(seriesID: seriesID, seasonID: seasonID) }
        guard !Task.isCancelled, selectedSeasonID == seasonID else { return }
        seasonEpisodes = LoadState(result)
    }

    /// 合并条目逐个取详情；单个失败只是少一个版本，不影响页面。
    private func loadAlternates(client: MediaServerClient) async -> [ItemDetails] {
        let ids = seed.mergedItemIDs
        let results = await withTaskGroup(of: (Int, ItemDetails?).self) { group in
            for (index, id) in ids.enumerated() {
                group.addTask { (index, try? await client.itemDetails(id: id)) }
            }
            var collected: [(Int, ItemDetails?)] = []
            for await result in group { collected.append(result) }
            return collected
        }
        return results.sorted { $0.0 < $1.0 }.compactMap(\.1)
    }

    /// 加载选中版本的分段（`parts`，主条目在前；不是分段影片时为空）。版本选定或切换后调用。
    /// 多版本条目的分段挂在具体版本上（如平面版 + 分 CD 的 VR 版），按条目 id 查询只能得到主版本的分段。
    /// 返回前版本已被再次切换则丢弃结果。
    func loadParts(client: MediaServerClient) async {
        guard let option = selectedOption, option.item.kind.isPlayable else { return }
        let owner = option.item
        let sourceID = option.source.id
        if partsSourceID != sourceID {
            parts = []
            partsSourceID = sourceID
        }
        // Jellyfin 的版本媒体源 id 就是该版本的条目 id（32 位十六进制）；Emby 的（mediasource_N）不是条目 id，按条目本身查询。
        let isVersionItem = sourceID != owner.id && sourceID.count == 32 && sourceID.allSatisfy(\.isHexDigit)
        // 主版本的段数在条目的 PartCount 上，没有分段时省一次请求；其它版本的段数只能查询得到。
        guard isVersionItem || (owner.partCount ?? 0) > 1 else { return }
        let additional = (try? await client.additionalParts(itemID: isVersionItem ? sourceID : owner.id)) ?? []
        guard !Task.isCancelled, partsSourceID == sourceID else { return }
        parts = additional.isEmpty ? [] : [owner] + additional
    }

    /// 选择变化时重置为该版本的服务器默认音轨 / 字幕。
    func resetSelections() {
        guard let source = selectedSource else { return }
        selectedSourceID = source.id
        selectedAudioIndex = source.defaultAudioStreamIndex ?? source.audioStreams.first?.index
        if let index = source.defaultSubtitleStreamIndex, index >= 0 {
            selectedSubtitleIndex = index
        } else {
            selectedSubtitleIndex = -1
        }
    }

    var playbackOptions: PlaybackRequest.Options {
        let isMuted = selectedAudioIndex == -1
        return PlaybackRequest.Options(
            mediaSourceID: selectedSourceID,
            audioStreamIndex: isMuted ? nil : selectedAudioIndex,
            subtitleStreamIndex: selectedSubtitleIndex,
            startMuted: isMuted,
            partIDs: parts.isEmpty ? nil : parts.map(\.id),
            partsSourceID: parts.isEmpty ? nil : partsSourceID
        )
    }

    // MARK: - 已看 / 收藏

    func togglePlayed(client: MediaServerClient) async {
        let target = !item.isPlayed
        await mutate { try await client.setPlayed(itemID: self.item.id, target) } apply: { $0.isPlayed = target; if target { $0.playbackPositionTicks = 0 } }
    }

    func toggleFavorite(client: MediaServerClient) async {
        let target = !item.isFavorite
        await mutate { try await client.setFavorite(itemID: self.item.id, target) } apply: { $0.isFavorite = target }
    }

    /// 让服务器刷新元数据。剧集会递归刷新全部季与单集，因此「刷新」与「识别」类操作放在剧集入口而不是单集上。
    /// 服务器在后台队列执行：立即提示已提交，并在几秒后自动复拉详情以同步最新内容。
    func refreshMetadata(client: MediaServerClient) async {
        guard !isRefreshingMetadata else { return }
        isRefreshingMetadata = true
        defer { isRefreshingMetadata = false }
        do {
            try await client.refreshMetadata(itemID: item.id)
            actionError = nil
            actionNotice = "已提交刷新，服务器后台更新后将自动刷新本页"
            scheduleDelayedReload(client: client)
        } catch {
            actionNotice = nil
            actionError = "刷新失败：\(error.localizedDescription)"
        }
    }

    /// 元数据编辑、识别或刷新后：先立即重拉一次，并在后台队列可能完成的时间点再复拉，避免界面停留在旧数据。
    func reloadAfterMetadataChange(client: MediaServerClient) {
        delayedReloadTask?.cancel()
        delayedReloadTask = Task { [weak self] in
            if let self { await self.load(client: client) }
            for delay in [Duration.seconds(3), Duration.seconds(6)] {
                try? await Task.sleep(for: delay)
                guard !Task.isCancelled, let self else { return }
                await self.load(client: client, polling: true)
            }
        }
    }

    private func scheduleDelayedReload(client: MediaServerClient) {
        delayedReloadTask?.cancel()
        delayedReloadTask = Task { [weak self] in
            for delay in [Duration.seconds(3), Duration.seconds(6)] {
                try? await Task.sleep(for: delay)
                guard !Task.isCancelled, let self else { return }
                await self.load(client: client, polling: true)
            }
        }
    }

    /// 先请求服务器，成功后再更新界面，不做乐观更新以免失败时状态错乱。
    private func mutate(_ request: @escaping () async throws -> Void, apply: (inout MediaItem) -> Void) async {
        do {
            try await request()
            actionError = nil
            if var details {
                apply(&details.item)
                self.details = details
            }
        } catch {
            actionError = error.localizedDescription
        }
    }
}

/// 外部链接：只根据 provider id 生成，没有对应 id 时不显示。
struct ExternalLink: Identifiable, Hashable {
    var id: String { name }
    var name: String
    var url: URL

    static func links(for item: MediaItem) -> [ExternalLink] {
        let ids = item.providerIDs
        var links: [ExternalLink] = []
        func add(_ name: String, _ raw: String?) {
            if let raw, let url = URL(string: raw) { links.append(.init(name: name, url: url)) }
        }
        if let douban = ids["douban"] { add("豆瓣", "https://movie.douban.com/subject/\(douban)/") }
        if let imdb = ids["imdb"] { add("IMDb", "https://www.imdb.com/title/\(imdb)/") }
        if let tmdb = ids["tmdb"] {
            switch item.kind {
            case .movie: add("TMDB", "https://www.themoviedb.org/movie/\(tmdb)")
            case .series: add("TMDB", "https://www.themoviedb.org/tv/\(tmdb)")
            default: break // 单集的 TMDB id 不是剧集 id，无法直接构造页面地址。
            }
        }
        if let tvdb = ids["tvdb"] {
            switch item.kind {
            case .series: add("TheTVDB", "https://thetvdb.com/dereferrer/series/\(tvdb)")
            case .episode: add("TheTVDB", "https://thetvdb.com/dereferrer/episode/\(tvdb)")
            case .movie: add("TheTVDB", "https://thetvdb.com/dereferrer/movie/\(tvdb)")
            default: break
            }
        }
        if let bangumi = ids["bangumi"] { add("Bangumi", "https://bgm.tv/subject/\(bangumi)") }
        return links
    }
}

/// 详情页数值格式。
enum MediaFormat {
    static func bitrate(_ bitsPerSecond: Int?) -> String? {
        guard let bitsPerSecond, bitsPerSecond > 0 else { return nil }
        let mbps = Double(bitsPerSecond) / 1_000_000
        return mbps >= 1 ? String(format: "%.1f Mbps", mbps) : "\(bitsPerSecond / 1000) kbps"
    }

    static func size(_ bytes: Int64?) -> String? {
        guard let bytes, bytes > 0 else { return nil }
        return ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }

    static func runtime(_ ticks: Int64?) -> String? {
        guard let ticks, ticks > 0 else { return nil }
        return Duration.seconds(Ticks.seconds(ticks)).formatted(.units(allowed: [.hours, .minutes], width: .abbreviated))
    }

    static func resolution(_ stream: MediaStreamInfo?) -> String? {
        guard let height = stream?.height, height > 0 else { return nil }
        let label = switch height {
        case 2000...: "4K"
        case 1000..<2000: "1080p"
        case 700..<1000: "720p"
        default: "\(height)p"
        }
        return label
    }

    /// 媒体源摘要，例如「1080p H264 · 2.3 GB · 8.0 Mbps」。
    static func sourceSummary(_ source: MediaSourceInfo) -> String {
        let video = source.videoStream
        let codec = video?.codec?.uppercased()
        let range = video?.videoRangeType.flatMap { $0 == "SDR" ? nil : $0 }
        let head = [resolution(video), codec, range].compactMap { $0 }.joined(separator: " ")
        return [head.isEmpty ? nil : head, size(source.size), bitrate(source.bitrate)].compactMap { $0 }.joined(separator: " · ")
    }
}
