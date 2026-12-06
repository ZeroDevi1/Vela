import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

/// 详情页类型 / 制片公司胶囊点按后的条目列表（跨媒体库，按条目类型限定）。
struct DetailTagRoute: Hashable {
    var serverID: String
    var facet: MediaServerClient.Facet
    var id: String
    var name: String
    /// 只列出与来源条目同类的条目（电影 → 电影，剧集 / 季 / 单集 → 剧集）；空数组不限制。
    var itemTypes: [String]
}

/// 详情页顶部媒体规格徽章（如 `4K`、`Dolby Vision`、`Dolby TrueHD`、`7.1`），单行紧凑呈现，兼顾信息密度与首屏高度。
struct DetailMediaSpecBadges: View {
    let source: MediaSourceInfo?
    let selectedAudioIndex: Int?
    @Environment(\.colorScheme) private var colorScheme

    private struct SpecBadge: Hashable {
        var text: String
        var symbol: String?
    }

    private var badges: [SpecBadge] {
        guard let source else { return [] }
        var result: [SpecBadge] = []

        if let video = source.videoStream {
            if let resolution = Self.resolutionBadge(for: video) {
                result.append(SpecBadge(text: resolution, symbol: nil))
            }
            if let range = PlayerSession.dynamicRangeLabel(for: video) {
                let symbol = range == "Dolby Vision" ? "sparkles.tv" : "sun.max"
                result.append(SpecBadge(text: range, symbol: symbol))
            }
        }

        let audio = Self.activeAudioStream(in: source, selectedAudioIndex: selectedAudioIndex)
        if let audio {
            if let format = Self.audioFormatBadge(for: audio) {
                result.append(SpecBadge(text: format, symbol: "waveform"))
            }
            if let channels = Self.channelBadge(for: audio) {
                result.append(SpecBadge(text: channels, symbol: nil))
            }
        }
        return result
    }

    var body: some View {
        let badges = badges
        if !badges.isEmpty {
            ScrollView(.horizontal) {
                HStack(spacing: 6) {
                    ForEach(badges, id: \.self) { badge in
                        HStack(spacing: 4) {
                            if let symbol = badge.symbol {
                                Image(systemName: symbol)
                                    .font(.caption2.weight(.semibold))
                                    .opacity(0.8)
                            }
                            Text(badge.text)
                        }
                        .font(.caption.weight(.semibold))
                        .padding(.horizontal, 8)
                        .padding(.vertical, 4)
                        #if os(macOS)
                        .background(Color.primary.opacity(0.06), in: .rect(cornerRadius: 6, style: .continuous))
                        #else
                        .background(.ultraThinMaterial, in: .rect(cornerRadius: 6, style: .continuous))
                        #endif
                        .overlay(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .strokeBorder(colorScheme == .light ? Color.primary.opacity(0.18) : Color.white.opacity(0.24), lineWidth: 0.6)
                        )
                    }
                }
                .padding(.trailing, 16)
            }
            .velaHideHorizontalScrollIndicators()
            .scrollClipDisabled()
            .mask(TrailingEdgeFadeMask())
        }
    }

    private static func resolutionBadge(for video: MediaStreamInfo) -> String? {
        if let width = video.width, width >= 7000 { return "8K" }
        if let height = video.height, height >= 4000 { return "8K" }
        return MediaFormat.resolution(video)
    }

    private static func activeAudioStream(in source: MediaSourceInfo, selectedAudioIndex: Int?) -> MediaStreamInfo? {
        if let selectedAudioIndex, selectedAudioIndex >= 0,
           let matched = source.audioStreams.first(where: { $0.index == selectedAudioIndex }) {
            return matched
        }
        if let defaultIndex = source.defaultAudioStreamIndex,
           let matched = source.audioStreams.first(where: { $0.index == defaultIndex }) {
            return matched
        }
        return source.audioStreams.first
    }

    private static func audioFormatBadge(for audio: MediaStreamInfo) -> String? {
        if audio.isDolbyAtmos { return "Dolby Atmos" }
        let codec = audio.codec?.lowercased() ?? ""
        let profile = (audio.profile ?? "").lowercased()
        let title = (audio.displayTitle ?? audio.title ?? "").lowercased()
        switch codec {
        case "truehd":
            return "Dolby TrueHD"
        case "eac3":
            return "Dolby Digital+"
        case "ac3":
            return "Dolby Digital"
        case "dts", "dca":
            if profile.contains("dts:x") || profile.contains("dts-x") || title.contains("dts:x") {
                return "DTS:X"
            }
            if profile.contains("ma") || title.contains("dts-hd ma") {
                return "DTS-HD MA"
            }
            if profile.contains("hra") || profile.contains("hd") || title.contains("dts-hd") {
                return "DTS-HD"
            }
            return "DTS"
        case "flac":
            return "FLAC"
        case _ where codec.hasPrefix("pcm"):
            return "PCM"
        default:
            return nil
        }
    }

    private static func channelBadge(for audio: MediaStreamInfo) -> String? {
        if let layout = audio.channelLayout?.trimmingCharacters(in: .whitespacesAndNewlines), !layout.isEmpty {
            let lower = layout.lowercased()
            if lower.contains("7.1") { return "7.1" }
            if lower.contains("5.1") { return "5.1" }
            if lower.contains("6.1") { return "6.1" }
            if lower.contains("2.1") { return "2.1" }
        }
        switch audio.channels {
        case 8: return "7.1"
        case 7: return "6.1"
        case 6: return "5.1"
        default: return nil
        }
    }
}

/// 类型与制片公司胶囊（单集不显示，与 Android 一致）。
/// 首屏可仅展示简短的类型胶囊（`.genresOnly`），将较长的制片公司下移至简介下方（`.studiosOnly`），
/// 兼顾单行紧凑节奏与完整信息露出；宽屏默认展示全部（`.all`）。
struct DetailTagChips: View {
    enum Scope {
        case genresOnly
        case studiosOnly
        case all
    }

    let item: MediaItem
    let details: ItemDetails?
    var scope: Scope = .all

    private struct Chip: Hashable {
        var facet: MediaServerClient.Facet
        var id: String?
        var name: String
    }

    private var chips: [Chip] {
        guard item.kind != .episode else { return [] }
        // 详情未加载完时先用列表接口带来的类型名称，加载后换成带 id 的版本。
        let genres: [Chip] = if let details, !details.genreItems.isEmpty {
            details.genreItems.prefix(4).map { Chip(facet: .genres, id: $0.id, name: $0.name) }
        } else {
            item.genres.prefix(4).map { Chip(facet: .genres, id: nil, name: $0) }
        }
        let studios = (details?.studioItems ?? []).prefix(5).map { Chip(facet: .studios, id: $0.id, name: $0.name) }
        switch scope {
        case .genresOnly: return genres
        case .studiosOnly: return studios
        case .all: return genres + Array(studios.prefix(3))
        }
    }

    private var itemTypes: [String] {
        switch item.kind {
        case .movie: ["Movie"]
        case .series, .season, .episode: ["Series"]
        default: []
        }
    }

    var body: some View {
        let chips = chips
        if !chips.isEmpty {
            ScrollView(.horizontal) {
                HStack(spacing: 8) {
                    ForEach(chips, id: \.self) { chip in
                        if let id = chip.id {
                            NavigationLink(value: DetailTagRoute(serverID: item.serverID, facet: chip.facet, id: id, name: chip.name, itemTypes: itemTypes)) {
                                label(chip.name, tappable: true)
                            }
                            .buttonStyle(.velaPress)
                        } else {
                            label(chip.name, tappable: false)
                        }
                    }
                }
                .padding(.trailing, 18)
            }
            .velaHideHorizontalScrollIndicators()
            .scrollClipDisabled()
            .mask(TrailingEdgeFadeMask())
        }
    }

    private func label(_ name: String, tappable: Bool) -> some View {
        HStack(spacing: 4) {
            Text(name)
            if tappable {
                Image(systemName: "chevron.right").font(.caption2.weight(.bold)).opacity(0.7)
            }
        }
        .font(.footnote.weight(.semibold))
        .padding(.horizontal, 12)
        .padding(.vertical, 6)
        #if os(macOS)
        .background(Color.primary.opacity(0.06), in: .capsule)
        #else
        .background(.ultraThinMaterial, in: .capsule)
        #endif
        .overlay(Capsule().strokeBorder(.primary.opacity(0.14), lineWidth: 0.6))
        .contentShape(.capsule)
        #if os(macOS)
        .pointerStyle(tappable ? .link : nil)
        #endif
    }
}

/// 横向滚动条右侧轻柔渐隐遮罩，避免长胶囊贴边硬裁切。
private struct TrailingEdgeFadeMask: View {
    var body: some View {
        LinearGradient(
            stops: [
                .init(color: .black, location: 0),
                .init(color: .black, location: 0.92),
                .init(color: .clear, location: 1)
            ],
            startPoint: .leading,
            endPoint: .trailing
        )
    }
}

/// 某个类型 / 制片公司下的条目（全部媒体库）。
struct DetailTagItemsView: View {
    let route: DetailTagRoute
    @State private var sort = LibrarySort(field: .premiereDate, descending: true)

    var body: some View {
        var template = ItemQuery(includeItemTypes: route.itemTypes, recursive: true)
        if route.facet == .genres { template.genreIDs = [route.id] } else { template.studioIDs = [route.id] }
        return PagedItemGrid(serverID: route.serverID, template: template, sort: sort, played: nil)
            .navigationTitle(route.name)
    }
}
