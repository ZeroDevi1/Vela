import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

/// 首页分区的「查看全部」。
enum HomeListRoute: Hashable {
    case resume, nextUp, favorites, downloads

    var title: String {
        switch self {
        case .resume: "继续观看"
        case .nextUp: "接下来播放"
        case .favorites: "我的收藏"
        case .downloads: "下载"
        }
    }
}

/// 分页网格：继续观看 / 接下来播放用横版卡，收藏用海报。滚动到末尾时加载下一页。
struct HomeListView: View {
    let route: HomeListRoute
    @Environment(AppModel.self) private var app
    @Environment(\.isCompactLayout) private var isCompact
    @Environment(\.velaLayout) private var layout
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.playMedia) private var playMedia
    @State private var availableWidth: CGFloat = 393
    @State private var items: [MediaItem] = []
    @State private var total = 0
    @State private var isLoading = false
    @State private var error: String?
    @State private var loadedOnce = false

    private static let pageSize = 40

    private var usesLandscape: Bool { route != .favorites }

    var body: some View {
        ScrollView {
            LazyVGrid(columns: columns, spacing: VelaTheme.Spacing.l) {
                ForEach(items) { item in
                    NavigationLink(value: item) { card(item) }
                        .buttonStyle(.velaCard)
                        .itemContextMenu(item)
                        .onAppear {
                            if item.id == items.last?.id { Task { await loadMore() } }
                        }
                }
            }
            .padding(.horizontal, gridMargin)
            .padding(.vertical, VelaTheme.Spacing.l)

            if isLoading { ProgressView().padding() }
            if let error {
                Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.secondary).padding()
            }
            if loadedOnce, items.isEmpty, error == nil {
                ContentUnavailableView(
                    route == .favorites ? "还没有收藏" : "暂无内容",
                    systemImage: route == .favorites ? "heart" : "film.stack"
                )
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { availableWidth = $0 }
        .navigationTitle(route.title)
        .refreshableLoad { await reload() }
        .task(id: app.servers.activeServer?.baseURL) { await reload() }
    }

    // 竖版海报（我的收藏）在 iPhone 保持紧凑 3 列；横版继续观看 / 接下来播放改为双列大横卡，避免单集缩略图与剩余时长角标拥挤。
    private var threeColumns: Bool { !usesLandscape && isCompact && !dynamicTypeSize.isAccessibilitySize && (320..<700).contains(availableWidth) }
    private var twoColumns: Bool { usesLandscape && isCompact && !dynamicTypeSize.isAccessibilitySize && (320..<700).contains(availableWidth) }
    private var gridMargin: CGFloat { isCompact ? VelaTheme.Spacing.m : layout.pageMargin }
    private var gridSpacing: CGFloat { usesLandscape ? (isCompact ? VelaTheme.Spacing.s : VelaTheme.Spacing.m) : (isCompact ? 10 : VelaTheme.Spacing.m) }
    private var posterColumnWidth: CGFloat {
        threeColumns ? max(96, (availableWidth - 2 * gridMargin - 2 * gridSpacing) / 3) : layout.posterWidth
    }
    private var landscapeWidth: CGFloat {
        if twoColumns {
            return max(140, (availableWidth - 2 * gridMargin - gridSpacing) / 2)
        }
        if isCompact {
            return max(200, availableWidth - 2 * gridMargin)
        }
        return 260
    }

    private var columns: [GridItem] {
        if threeColumns {
            return Array(repeating: GridItem(.flexible(), spacing: gridSpacing, alignment: .top), count: 3)
        }
        if twoColumns {
            return Array(repeating: GridItem(.flexible(), spacing: gridSpacing, alignment: .top), count: 2)
        }
        if usesLandscape && isCompact {
            return [GridItem(.flexible(), spacing: gridSpacing, alignment: .top)]
        }
        let minimum = usesLandscape ? landscapeWidth : layout.posterWidth
        return [GridItem(.adaptive(minimum: minimum), spacing: gridSpacing, alignment: .top)]
    }

    @ViewBuilder
    private func card(_ item: MediaItem) -> some View {
        if usesLandscape {
            let prefs = app.libraryPreferences
            let episodeImage = prefs.useEpisodeImages && item.kind == .episode
                ? app.imageURL(for: item, kind: .primary, maxWidth: 640) : nil
            let image = episodeImage
                ?? app.imageURL(for: item, kind: .thumb, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .backdrop, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .primary, maxWidth: 640)
            let width = landscapeWidth
            LandscapeCard(
                title: item.seriesName ?? item.name,
                subtitle: HomeView.episodeSubtitle(item),
                imageURL: image,
                progress: item.playedFraction,
                width: width,
                caption: HomeView.remainingCaption(item)
            )
            .overlay(alignment: .top) {
                if prefs.showPlayButton {
                    Button {
                        playMedia(.item(item))
                    } label: {
                        Image(systemName: "play.fill")
                            .font(.callout)
                            .foregroundStyle(.white)
                            .offset(x: 1)
                            .frame(width: 40, height: 40)
                            .background(Color.black.opacity(0.58), in: .circle)
                            .overlay(Circle().strokeBorder(.white.opacity(0.26), lineWidth: 0.7))
                    }
                    .buttonStyle(.velaPress)
                    .frame(height: width * 9 / 16)
                    .accessibilityLabel("播放 \(item.seriesName ?? item.name)")
                }
            }
        } else {
            PosterCard(
                title: item.kind == .episode ? (item.seriesName ?? item.name) : item.name,
                subtitle: item.kind == .episode ? HomeView.episodeSubtitle(item) : item.productionYear.map(String.init),
                imageURL: app.imageURL(for: item, kind: .primary, maxWidth: 400),
                width: posterColumnWidth,
                badges: PosterBadges(item)
            )
        }
    }

    private func reload() async {
        items = []
        total = 0
        error = nil
        await loadMore()
        loadedOnce = true
    }

    private func loadMore() async {
        guard !isLoading, items.isEmpty || items.count < total, let client = app.activeClient else { return }
        isLoading = true
        defer { isLoading = false }
        do {
            let page = try await fetch(client: client, startIndex: items.count)
            items.append(contentsOf: page.items)
            total = page.total
            error = nil
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func fetch(client: MediaServerClient, startIndex: Int) async throws -> (items: [MediaItem], total: Int) {
        switch route {
        case .resume:
            try await client.resume(limit: Self.pageSize, startIndex: startIndex)
        case .nextUp:
            try await client.nextUpPage(limit: Self.pageSize, startIndex: startIndex)
        case .downloads:
            ([], 0)
        case .favorites:
            try await client.items(ItemQuery(
                includeItemTypes: ["Movie", "Series", "Episode", "BoxSet"],
                recursive: true,
                sortBy: .name,
                startIndex: startIndex,
                limit: Self.pageSize,
                isFavorite: true
            ))
        }
    }
}
