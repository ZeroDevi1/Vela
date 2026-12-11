import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork
#if os(iOS)
import AVKit
import UIKit
#endif

/// 当前服务器首页，布局与 Android 版一致：
/// 顶部栏（分类 / 线路 / 投屏 / 头像）→ 卡片轮播 → 媒体库 → 继续观看 → 接下来 → 各库「最近添加」。
/// 「电影」「剧集」分类下，轮播之后改为按风格分区。
struct HomeView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.isCompactLayout) private var isCompact
    @Environment(\.velaLayout) private var layout
    @Environment(\.playMedia) private var playMedia
    let model: HomeModel
    @State private var heroAmbientTone: Color?
    @State private var resolvingPlayItemID: String?
    #if os(iOS)
    @State private var isAddingServer = false
    #else
    @State private var isManualRefreshing = false
    #endif
    @SceneStorage("home.category") private var category: HomeModel.Category = .home
    /// `MainTabView` 按标签注入；调试启动参数据此推入详情页。
    @Environment(NavigationHistory.self) private var history: NavigationHistory?

    init(model: HomeModel = HomeModel()) {
        self.model = model
    }

    var body: some View {
        if app.network.isOnline {
            onlineBody
        } else {
            // 无网络：首页回退到已下载内容（与 Android 版一致），恢复联网后自动回到服务器首页。
            NavigationStack { DownloadsView(isOffline: true) }
        }
    }

    private var onlineBody: some View {
        let featured = featuredItems
        let showsHero = prefs.showHero && !featured.isEmpty
        #if os(iOS)
        let isPad = UIDevice.current.userInterfaceIdiom == .pad
        #else
        let isPad = false
        #endif
        return HistoryNavigationStack {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: VelaTheme.Spacing.xl) {
                    #if os(iOS)
                    // iPhone 保留页内紧凑 Liquid Glass 顶栏；iPad 走系统原生透明 NavigationBar + .toolbar，
                    // 由 iPadOS 自动避让窗口模式左上角红黄绿控制按钮与顶部菜单栏。
                    if !isPad {
                        HomeTopBar(category: $category)
                    }
                    #endif
                    if showsHero {
                        HomeCarousel(
                            items: featured,
                            isPad: isPad,
                            layout: layout,
                            style: prefs.heroStyle,
                            size: prefs.heroSize,
                            resolvingPlayItemID: resolvingPlayItemID,
                            ambientTone: $heroAmbientTone,
                            onPlay: { item in Task { await playFeatured(item) } },
                            onOpen: { item in history?.push(item) }
                        )
                        .id("\(app.servers.activeServer?.id ?? "")|\(app.servers.activeServer?.baseURL.absoluteString ?? "")")
                        #if os(macOS)
                        .padding(.top, VelaTheme.Spacing.s)
                        #else
                        .padding(.top, isPad ? VelaTheme.Spacing.xs : 0)
                        #endif
                    }
                    if category == .home {
                        homeContent
                    } else {
                        genreContent
                    }
                }
                .padding(.bottom, VelaTheme.Spacing.xl)
            }
            .background(alignment: .top) {
                if showsHero, let tone = heroAmbientTone {
                    // Vela 标志性氛围主色光晕：从当前影片画框背后向透明顶栏与安全区柔和漫射，深浅色下均自然融合。
                    LinearGradient(
                        stops: [
                            .init(color: tone.opacity(0.24), location: 0),
                            .init(color: tone.opacity(0.11), location: 0.48),
                            .init(color: .clear, location: 1)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                    .frame(height: 560)
                    .ignoresSafeArea(edges: .top)
                    .allowsHitTesting(false)
                    .transition(.opacity)
                }
            }
            #if os(macOS)
            .toolbarBackgroundVisibility(showsHero ? .hidden : .automatic, for: .windowToolbar)
            #endif
            .sensoryFeedback(.selection, trigger: category)
            #if os(iOS)
            .toolbar(isPad ? .visible : .hidden, for: .navigationBar)
            .toolbarBackground(.hidden, for: .navigationBar)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                if isPad {
                    HomePadToolbar(category: $category, isCompact: isCompact, isAddingServer: $isAddingServer)
                }
            }
            .sheet(isPresented: $isAddingServer) { AddServerView() }
            .navigationTitle(isPad ? "" : (app.servers.activeServer?.displayName ?? "首页"))
            #else
            // Mac 用精简窗口工具栏承载分类、线路、手动刷新与下载入口（服务器切换已归口到原生侧边栏）。
            .toolbar {
                HomeToolbar(category: $category, isRefreshing: isManualRefreshing) {
                    Task { await manualRefresh() }
                }
            }
            .navigationTitle(app.servers.activeServer?.displayName ?? "首页")
            #endif
            .navigationDestination(for: HomeListRoute.self) { route in
                if route == .downloads { DownloadsView() } else { HomeListView(route: route) }
            }
            .navigationDestination(for: LibraryRoute.self) { LibraryItemsView(library: $0.library, initialSort: $0.initialSort, mixedContentView: app.libraryPreferences.mixedContentView) }
            .navigationDestination(for: GenreRoute.self) { GenreItemsView(route: $0) }
            .detailDestinations()
            .refreshableLoad { await load(manualRefresh: true) }
            .task(id: HomeLoadKey(
                serverID: app.servers.activeServer?.id,
                server: app.servers.activeServer?.baseURL,
                mergeVersions: prefs.mergeVersions
            )) { await load(manualRefresh: false) }
            .task(id: TaskKey(
                category: category,
                serverID: app.servers.activeServer?.id,
                server: app.servers.activeServer?.baseURL,
                mergeVersions: prefs.mergeVersions
            )) {
                guard let client = app.activeClient else { return }
                await model.loadGenres(category, client: client, mergeVersions: prefs.mergeVersions)
            }
            #if DEBUG
            .task(id: app.servers.activeServer?.id) { await openDebugLaunchItem() }
            #endif
        }
    }

    #if DEBUG
    /// 仅 Debug 构建：启动环境变量 `VELA_DEBUG_OPEN_ITEM=<名称>` 时，在当前服务器搜索该名称并直接推入第一个结果的详情页。
    /// 真机无法注入点击，用于命令行启动后截图验收详情页版式（`devicectl device process launch --environment-variables`）。
    private func openDebugLaunchItem() async {
        guard let history, history.path.isEmpty,
              let term = ProcessInfo.processInfo.environment["VELA_DEBUG_OPEN_ITEM"], !term.isEmpty,
              let client = app.activeClient else { return }
        let query = ItemQuery(searchTerm: term, includeItemTypes: ["Movie", "Series", "Episode"], recursive: true, limit: 1)
        if let item = try? await client.items(query).items.first {
            history.push(item)
        }
    }
    #endif

    private struct HomeLoadKey: Hashable {
        var serverID: String?
        var server: URL?
        var mergeVersions: Bool
    }

    private struct TaskKey: Hashable {
        var category: HomeModel.Category
        var serverID: String?
        var server: URL?
        var mergeVersions: Bool
    }

    private var prefs: LibraryPreferences { app.libraryPreferences }

    /// 分类下轮播只显示对应类型；没有对应类型时退回全部，避免轮播消失。
    private var featuredItems: [MediaItem] {
        let kind: MediaItem.Kind? = switch category {
        case .home: nil
        case .movies: .movie
        case .tvShows: .series
        }
        let featured = unwatched(model.featured)
        guard let kind else { return featured }
        let filtered = featured.filter { $0.kind == kind }
        return filtered.isEmpty ? featured : filtered
    }

    /// 「隐藏已观看项目」：首页的轮播与最近添加 / 风格分区去掉已看完的条目（剧集看完全部才算）。
    private func unwatched(_ items: [MediaItem]) -> [MediaItem] {
        prefs.hideWatched ? items.filter { !$0.isPlayed } : items
    }

    // MARK: - 首页分类

    @ViewBuilder
    private var homeContent: some View {
        if !model.hasLoaded {
            ProgressView().frame(maxWidth: .infinity).padding(.top, 40)
        }

        if prefs.showMyMedia, !model.libraries.isEmpty {
            MediaShelf("媒体库", items: model.libraries) { library in
                NavigationLink(value: LibraryRoute(library: library)) {
                    LandscapeCard(
                        title: library.name,
                        subtitle: nil,
                        imageURL: app.imageURL(for: library, kind: .primary, maxWidth: 600),
                        width: Self.landscapeWidth(compact: isCompact)
                    )
                }
                .buttonStyle(.velaCard)
            }
        }

        if prefs.showResume, !model.resume.isEmpty {
            MediaShelf("继续观看", items: model.resume) { item in
                NavigationLink(value: item) { resumeCard(item) }.buttonStyle(.velaCard).itemContextMenu(item)
            } accessory: {
                NavigationLink(value: HomeListRoute.resume) { ShelfCountLabel(count: model.resumeTotal) }
                    .buttonStyle(.velaPress)
            }
        }

        if prefs.showNextUp, !model.nextUp.isEmpty {
            MediaShelf("接下来", items: model.nextUp) { item in
                NavigationLink(value: item) { resumeCard(item) }.buttonStyle(.velaCard).itemContextMenu(item)
            } accessory: {
                NavigationLink(value: HomeListRoute.nextUp) { ShelfCountLabel(count: model.nextUpTotal) }
                    .buttonStyle(.velaPress)
            }
        }

        ForEach(model.shelves) { shelf in
            MediaShelf("最近添加-\(shelf.library.name)", items: unwatched(shelf.items)) { item in
                NavigationLink(value: item) { posterCard(item) }.buttonStyle(.velaCard).itemContextMenu(item)
            } accessory: {
                // 从「最近添加」进入时临时按添加日期倒序，与分区含义一致。
                NavigationLink(value: LibraryRoute(library: shelf.library, initialSort: LibrarySort(field: .dateCreated, descending: true))) {
                    ShelfViewAllArrow()
                }
                .buttonStyle(.velaPress)
            }
        }

        failureLabels

        if model.isEmpty {
            ContentUnavailableView("暂无内容", systemImage: "film.stack", description: Text("服务器上还没有可展示的内容。"))
        }
    }

    @ViewBuilder
    private var failureLabels: some View {
        ForEach(model.failures.sorted(by: { $0.key < $1.key }), id: \.key) { name, message in
            Label("\(name)加载失败：\(message)", systemImage: "exclamationmark.triangle")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .velaPageMargin()
        }
    }

    // MARK: - 电影 / 剧集分类

    @ViewBuilder
    private var genreContent: some View {
        switch model.genreShelves[category] {
        case .loaded(let shelves) where shelves.isEmpty:
            ContentUnavailableView("暂无\(category.title)", systemImage: "film.stack")
        case .loaded(let shelves):
            ForEach(shelves) { shelf in
                MediaShelf(shelf.genre.name, items: unwatched(shelf.items)) { item in
                    NavigationLink(value: item) { posterCard(item) }.buttonStyle(.velaCard).itemContextMenu(item)
                } accessory: {
                    if let type = category.itemType {
                        NavigationLink(value: GenreRoute(genre: shelf.genre, itemType: type)) { ShelfViewAllArrow() }
                            .buttonStyle(.velaPress)
                    }
                }
            }
        case .failed(let message):
            Label("\(category.title)加载失败：\(message)", systemImage: "exclamationmark.triangle")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .velaPageMargin()
        case .idle, .loading, nil:
            ProgressView().frame(maxWidth: .infinity).padding(.top, 40)
        }
    }

    // MARK: - 卡片

    private func posterCard(_ item: MediaItem) -> some View {
        PosterCard(
            title: item.name,
            subtitle: item.productionYear.map(String.init),
            imageURL: app.imageURL(for: item, kind: .primary, maxWidth: 400),
            width: layout.posterWidth,
            badges: PosterBadges(item)
        )
    }

    /// 继续观看 / 接下来卡片；右上角显示剩余时长。
    /// 图片：「使用“集”图片」开启时单集用自己的截图，否则用剧集横版图（Thumb → Backdrop）。
    private func resumeCard(_ item: MediaItem) -> some View {
        let episodeImage = prefs.useEpisodeImages && item.kind == .episode
            ? app.imageURL(for: item, kind: .primary, maxWidth: 640) : nil
        let image = episodeImage
            ?? app.imageURL(for: item, kind: .thumb, maxWidth: 640)
            ?? app.imageURL(for: item, kind: .backdrop, maxWidth: 640)
            ?? app.imageURL(for: item, kind: .primary, maxWidth: 640)
        let width = Self.landscapeWidth(compact: isCompact)
        return LandscapeCard(
            title: item.seriesName ?? item.name,
            subtitle: Self.episodeSubtitle(item),
            imageURL: image,
            progress: item.playedFraction,
            width: width,
            caption: Self.remainingCaption(item)
        )
        // 「显示播放按钮」：点按直接续播，不进入详情页。
        .overlay(alignment: .top) {
            if prefs.showPlayButton {
                Button {
                    playMedia(.item(item))
                } label: {
                    Image(systemName: "play.fill")
                        .font(.title3)
                        .foregroundStyle(.white)
                        .offset(x: 1)
                        .frame(width: 44, height: 44)
                        .background(Color.black.opacity(0.58), in: .circle)
                        .overlay(Circle().strokeBorder(.white.opacity(0.26), lineWidth: 0.7))
                }
                .buttonStyle(.velaPress)
                .frame(height: width * 9 / 16)
                .accessibilityLabel("播放 \(item.seriesName ?? item.name)")
            }
        }
    }

    /// 首页横版卡宽度：iPhone 一屏约两张（与 Android 版 200dp 卡片比例一致）。
    static func landscapeWidth(compact: Bool) -> CGFloat { compact ? 190 : 280 }

    /// 「S01 E05 - 英雄」；非单集为年份。
    static func episodeSubtitle(_ item: MediaItem) -> String? {
        guard item.kind == .episode else { return item.productionYear.map(String.init) }
        let season = item.parentIndexNumber.map { String(format: "S%02d", $0) }
        let episode = item.indexNumber.map { String(format: "E%02d", $0) }
        let number = [season, episode].compactMap { $0 }.joined(separator: " ")
        return number.isEmpty ? item.name : "\(number) - \(item.name)"
    }

    /// 「剩余 15 分钟」「剩余 1 小时 5 分钟」；没有进度或已看完时为 nil。
    static func remainingCaption(_ item: MediaItem) -> String? {
        guard let position = item.playbackPositionTicks, position > 0,
              let total = item.runTimeTicks, total > position else { return nil }
        let minutes = max(1, Int((Ticks.seconds(total - position) / 60).rounded()))
        return minutes >= 60 ? "剩余 \(minutes / 60) 小时 \(minutes % 60) 分钟" : "剩余 \(minutes) 分钟"
    }

    private func load(manualRefresh: Bool) async {
        let currentKey = "\(app.servers.activeServer?.id ?? "")|\(app.servers.activeServer?.baseURL.absoluteString ?? "")"
        let serverChanged = model.loadedServerKey != nil && model.loadedServerKey != currentKey
        if serverChanged {
            model.reset()
            heroAmbientTone = nil
        }
        guard let client = app.activeClient else { return }
        // 仅在首次加载、切换服务器或用户手动下拉/点按刷新时重抽海报大图；从详情页或子页返回时保留当前轮播。
        let shouldRefreshFeatured = manualRefresh || serverChanged || !model.hasLoaded || model.featured.isEmpty
        await model.load(
            client: client,
            serverKey: currentKey,
            mergeVersions: prefs.mergeVersions,
            refreshFeatured: shouldRefreshFeatured
        )
        if manualRefresh, category != .home {
            await model.loadGenres(category, client: client, mergeVersions: prefs.mergeVersions)
        }
        prefetchInitialArtwork()
    }

    #if os(macOS)
    private func manualRefresh() async {
        guard !isManualRefreshing else { return }
        isManualRefreshing = true
        defer { isManualRefreshing = false }
        await load(manualRefresh: true)
    }
    #endif

    /// 展台「立即播放」：电影/单集直接起播；剧集先解析下一集（失败则回退首集），无可用剧集时进入详情页。
    private func playFeatured(_ item: MediaItem) async {
        if item.kind.isPlayable {
            playMedia(.item(item))
            return
        }
        guard item.kind == .series, let client = app.client(forServerID: item.serverID) ?? app.activeClient else {
            history?.push(item)
            return
        }
        guard resolvingPlayItemID == nil else { return }
        resolvingPlayItemID = item.id
        defer { resolvingPlayItemID = nil }

        if let nextUp = try? await client.nextUp(seriesID: item.id) {
            playMedia(.item(nextUp))
            return
        }
        if let firstEpisode = try? await client.episodes(seriesID: item.id).first {
            playMedia(.item(firstEpisode))
            return
        }
        history?.push(item)
    }

    /// 预热首屏与紧邻分区的海报 / 横版图到内存缓存，降低首页上下滑动首次出现时的解码抖动。
    private func prefetchInitialArtwork() {
        var urls: [URL] = []
        for item in model.resume.prefix(8) {
            if let url = app.imageURL(for: item, kind: .thumb, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .backdrop, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .primary, maxWidth: 640) {
                urls.append(url)
            }
        }
        for item in model.nextUp.prefix(6) {
            if let url = app.imageURL(for: item, kind: .thumb, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .backdrop, maxWidth: 640)
                ?? app.imageURL(for: item, kind: .primary, maxWidth: 640) {
                urls.append(url)
            }
        }
        for shelf in model.shelves.prefix(3) {
            for item in shelf.items.prefix(8) {
                if let url = app.imageURL(for: item, kind: .primary, maxWidth: 400) {
                    urls.append(url)
                }
            }
        }
        ImagePipeline.shared.prefetch(urls)
    }
}

extension PosterBadges {
    /// 剧集显示未看集数，电影显示已看勾，右下角社区评分；各角标可在「媒体库配置 → 海报偏好」中关闭。
    init(_ item: MediaItem) {
        self.init(
            unplayedCount: item.kind == .series ? item.unplayedItemCount : nil,
            isPlayed: item.kind != .series && item.isPlayed,
            rating: item.communityRating,
            versionCount: item.versionCount
        )
    }
}

// MARK: - 风格条目

/// 首页「电影」「剧集」分类中某个风格的全部条目。
struct GenreRoute: Hashable {
    var genre: MediaItem
    var itemType: String
}

private struct GenreItemsView: View {
    let route: GenreRoute
    @State private var sort = LibrarySort(field: .dateCreated, descending: true)

    var body: some View {
        var template = ItemQuery(includeItemTypes: [route.itemType], recursive: true)
        template.genreIDs = [route.genre.id]
        return PagedItemGrid(serverID: route.genre.serverID, template: template, sort: sort, played: nil)
            .navigationTitle(route.genre.name)
    }
}

// MARK: - 轮播

/// Vela 影院展台（Framed Cinema Stage）：
/// 以对齐页边距的连续大圆角画框呈现推荐影片，配合背景氛围主色光晕、左下非对称编辑排版、
/// 「立即播放 / 查看详情」玻璃操作坞与右下交互式切页胶囊，全端（iPhone / iPad / macOS）保持统一辨识度。
private struct HomeCarousel: View {
    let items: [MediaItem]
    let isPad: Bool
    let layout: VelaLayout
    /// 紧凑宽度下的画幅偏好：海报（竖版）或背景图（横版）；宽屏统一展示影院横幅画框。
    let style: LibraryPreferences.ArtworkStyle
    let size: LibraryPreferences.HeroSize
    let resolvingPlayItemID: String?
    @Binding var ambientTone: Color?
    let onPlay: (MediaItem) -> Void
    let onOpen: (MediaItem) -> Void

    /// 第几份副本中的第几个条目。
    private struct Slot: Hashable {
        var copy: Int
        var index: Int
    }

    private struct AdvanceKey: Hashable {
        var visible: Slot?
        var isScrolling: Bool
        var itemIDs: [String]
        var trailerPlaying: Bool
    }

    @State private var position: ScrollPosition
    @State private var visible: Slot?
    @State private var isScrolling = false
    /// 居中卡片正在播放预告片：暂停自动翻页，播完后立即翻到下一页。
    @State private var trailerPlaying = false
    @Environment(AppModel.self) private var app

    private static let interval: Duration = .seconds(8)

    init(
        items: [MediaItem],
        isPad: Bool,
        layout: VelaLayout,
        style: LibraryPreferences.ArtworkStyle,
        size: LibraryPreferences.HeroSize,
        resolvingPlayItemID: String?,
        ambientTone: Binding<Color?>,
        onPlay: @escaping (MediaItem) -> Void,
        onOpen: @escaping (MediaItem) -> Void
    ) {
        self.items = items
        self.isPad = isPad
        self.layout = layout
        self.style = style
        self.size = size
        self.resolvingPlayItemID = resolvingPlayItemID
        self._ambientTone = ambientTone
        self.onPlay = onPlay
        self.onOpen = onOpen
        _position = State(initialValue: ScrollPosition(id: Slot(copy: items.count > 1 ? 1 : 0, index: 0), anchor: .center))
    }

    /// 只有一个条目时不循环。
    private var copies: Int { items.count > 1 ? 3 : 1 }
    private var middle: Int { copies / 2 }

    private var stageCornerRadius: CGFloat { layout.isWide ? VelaTheme.Radius.hero : 22 }

    /// 展台高度（pt）：按 `HeroSize.scale` 缩放，收敛高度确保首屏下方「媒体库 / 继续观看」自然露出。
    private var height: CGFloat {
        let base: CGFloat = if layout.isWide {
            #if os(macOS)
            layout == .expanded ? 430 : 390
            #else
            layout == .expanded ? 440 : 400
            #endif
        } else if isPad {
            410
        } else if style == .poster {
            410
        } else {
            280
        }
        return base * size.scale
    }

    private var slots: [Slot] {
        (0..<copies).flatMap { copy in items.indices.map { Slot(copy: copy, index: $0) } }
    }

    private var currentItem: MediaItem? {
        let index = visible?.index ?? 0
        return items.indices.contains(index) ? items[index] : items.first
    }

    var body: some View {
        VStack(spacing: 12) {
            GeometryReader { proxy in
                let cardWidth = max(240, proxy.size.width - layout.pageMargin * 2)
                let spacing: CGFloat = layout.isWide ? VelaTheme.Spacing.l : VelaTheme.Spacing.m
                let radius = stageCornerRadius
                ScrollView(.horizontal) {
                    LazyHStack(spacing: spacing) {
                        ForEach(slots, id: \.self) { slot in
                            let item = items[slot.index]
                            VelaCinemaStageCard(
                                item: item,
                                layout: layout,
                                isPad: isPad,
                                style: style,
                                cornerRadius: radius,
                                isResolvingPlay: resolvingPlayItemID == item.id,
                                onPlay: { onPlay(item) },
                                onOpen: { onOpen(item) }
                            )
                            .frame(width: cardWidth, height: proxy.size.height)
                            .overlay {
                                if slot == visible, !isScrolling, app.libraryPreferences.autoplayTrailers {
                                    InlineTrailerOverlay(item: item) {
                                        trailerPlaying = true
                                    } onFinish: {
                                        guard trailerPlaying else { return }
                                        trailerPlaying = false
                                        advance()
                                    }
                                    .clipShape(.rect(cornerRadius: radius, style: .continuous))
                                    .allowsHitTesting(false)
                                }
                            }
                        }
                    }
                    .scrollTargetLayout()
                }
                .scrollClipDisabled(false)
                .contentMargins(.horizontal, layout.pageMargin, for: .scrollContent)
                .scrollTargetBehavior(.viewAligned)
                .velaHideHorizontalScrollIndicators()
                .scrollPosition($position, anchor: .center)
                .onScrollTargetVisibilityChange(idType: Slot.self, threshold: 0.9) { ids in
                    if let id = ids.first { visible = id }
                }
                .onScrollPhaseChange { _, phase in
                    isScrolling = phase != .idle
                    if phase == .idle { recenter() }
                }
            }
            .frame(height: height)
            .overlay(alignment: .bottomTrailing) {
                if layout.isWide, items.count > 1 {
                    stagePagerCapsule
                        .padding(.trailing, layout.pageMargin + 20)
                        .padding(.bottom, 20)
                }
            }

            if !layout.isWide, items.count > 1 {
                PageDots(count: items.count, current: visible?.index ?? 0, adaptiveTint: true)
            }
        }
        .task(id: "\(currentItem?.serverID ?? "")|\(currentItem?.id ?? "")") {
            guard let item = currentItem else { return }
            let usePoster = !layout.isWide && (isPad || style == .poster)
            let url = app.imageURL(for: item, kind: usePoster ? .primary : .backdrop, maxWidth: 200)
                ?? app.imageURL(for: item, kind: usePoster ? .backdrop : .primary, maxWidth: 200)
            guard let url,
                  let image = await ImagePipeline.shared.image(for: url),
                  let hsb = BackdropTone.darkTone(for: image) else { return }
            withAnimation(VelaTheme.Motion.smooth) {
                ambientTone = Color(hue: hsb.hue, saturation: min(1, hsb.saturation * 1.25), brightness: min(0.75, hsb.brightness * 1.5))
            }
        }
        .task(id: AdvanceKey(visible: visible, isScrolling: isScrolling, itemIDs: items.map(\.id), trailerPlaying: trailerPlaying)) {
            try? await Task.sleep(for: Self.interval)
            guard !Task.isCancelled, !isScrolling, !trailerPlaying else { return }
            advance()
        }
        .onChange(of: visible) { trailerPlaying = false }
        .onChange(of: items.map(\.id)) {
            visible = nil
            position.scrollTo(id: Slot(copy: middle, index: 0), anchor: .center)
        }
    }

    /// 宽屏展台右下角交互式切页胶囊：支持触控 / 触控板 / 鼠标直接切换上一部与下一部。
    private var stagePagerCapsule: some View {
        HStack(spacing: 10) {
            stageStepButton("上一项", symbol: "chevron.left") { step(by: -1) }
            PageDots(count: items.count, current: visible?.index ?? 0)
            stageStepButton("下一项", symbol: "chevron.right") { step(by: 1) }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        #if os(macOS)
        .background(Color.black.opacity(0.54), in: .capsule)
        .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.6))
        #else
        .glassEffect(.regular.tint(.black.opacity(0.36)), in: .capsule)
        #endif
    }

    private func stageStepButton(_ label: String, symbol: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .bold))
                .foregroundStyle(.white.opacity(0.92))
                .frame(width: 24, height: 24)
                .contentShape(.circle)
        }
        .buttonStyle(.velaPress)
        .accessibilityLabel(label)
    }

    private func advance() {
        step(by: 1)
    }

    private func step(by delta: Int) {
        guard items.count > 1 else { return }
        let current = visible ?? Slot(copy: middle, index: 0)
        let targetIndex = current.index + delta
        let next: Slot
        if targetIndex >= items.count {
            next = Slot(copy: min(current.copy + 1, copies - 1), index: 0)
        } else if targetIndex < 0 {
            next = Slot(copy: max(current.copy - 1, 0), index: items.count - 1)
        } else {
            next = Slot(copy: current.copy, index: targetIndex)
        }
        withAnimation(.easeInOut(duration: 0.50)) { position.scrollTo(id: next, anchor: .center) }
    }

    /// 停在首尾两份副本时跳回中间一份的同一条目（无动画，画面不变）。
    private func recenter() {
        guard let visible, visible.copy != middle, items.indices.contains(visible.index) else { return }
        let target = Slot(copy: middle, index: visible.index)
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) { position.scrollTo(id: target, anchor: .center) }
        self.visible = target
    }
}

/// Vela 原创大圆角影院展台卡片：
/// 保留画面主体通透感，仅在左下信息区压出局部暗角，承载 Logo / 标题、元数据、两行简介与
/// 「立即播放 / 查看详情」玻璃操作坞；点击画框空白处进入详情，按钮独立响应弹簧按压，横滑时画框不抽搐露边。
private struct VelaCinemaStageCard: View {
    let item: MediaItem
    let layout: VelaLayout
    let isPad: Bool
    let style: LibraryPreferences.ArtworkStyle
    let cornerRadius: CGFloat
    let isResolvingPlay: Bool
    let onPlay: () -> Void
    let onOpen: () -> Void
    @Environment(AppModel.self) private var app

    private var artworkURL: URL? {
        if layout.isWide {
            return app.imageURL(for: item, kind: .backdrop, maxWidth: 1920)
                ?? app.imageURL(for: item, kind: .primary, maxWidth: 1200)
        }
        if isPad || style == .poster {
            return app.imageURL(for: item, kind: .primary, maxWidth: 1000)
                ?? app.imageURL(for: item, kind: .backdrop, maxWidth: 1280)
        }
        return app.imageURL(for: item, kind: .backdrop, maxWidth: 1280)
            ?? app.imageURL(for: item, kind: .primary, maxWidth: 1000)
    }

    var body: some View {
        Color.clear
            .overlay {
                RemoteArtwork(url: artworkURL, placeholderSymbol: "film")
            }
            .overlay {
                // 局部左下与底沿暗角：保证右上与画面主体通透，同时让左下文字与玻璃按钮在深浅色模式下都达到高对比度。
                ZStack {
                    LinearGradient(
                        colors: [.black.opacity(layout.isWide ? 0.64 : 0.30), .clear],
                        startPoint: .leading,
                        endPoint: .init(x: layout.isWide ? 0.64 : 0.72, y: 0.45)
                    )
                    LinearGradient(
                        stops: [
                            .init(color: .clear, location: 0.28),
                            .init(color: .black.opacity(0.38), location: 0.60),
                            .init(color: .black.opacity(0.86), location: 1.0)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                }
                .allowsHitTesting(false)
            }
            .overlay(alignment: .bottomLeading) {
                VStack(alignment: .leading, spacing: layout.isWide ? 10 : 8) {
                    if let logo = app.client(forServerID: item.serverID)?.logoURL(for: item, maxWidth: 800) {
                        CachedImage(url: logo, contentMode: .fit) { title }
                            .frame(maxWidth: layout.isWide ? 320 : 220, maxHeight: layout.isWide ? 82 : 54, alignment: .leading)
                            .shadow(color: .black.opacity(0.35), radius: 6, y: 2)
                            .accessibilityLabel(item.name)
                    } else {
                        title
                    }

                    CarouselMetadataRow(item: item)

                    if let overview = item.overview?.trimmingCharacters(in: .whitespacesAndNewlines),
                       !overview.isEmpty,
                       layout.isWide || isPad || style == .poster {
                        Text(overview)
                            .font(layout.isWide ? .subheadline : .caption)
                            .foregroundStyle(.white.opacity(0.84))
                            .lineLimit(2)
                            .frame(maxWidth: layout.isWide ? 500 : .infinity, alignment: .leading)
                    }

                    actionDock
                        .padding(.top, layout.isWide ? 4 : 2)
                }
                .foregroundStyle(.white)
                .padding(.leading, layout.isWide ? 28 : 18)
                .padding(.trailing, layout.isWide ? 190 : 18)
                .padding(.bottom, layout.isWide ? 24 : 18)
            }
            .velaArtworkFrame(cornerRadius: cornerRadius, shadowOpacity: 0.30)
            .contentShape(.rect(cornerRadius: cornerRadius, style: .continuous))
            .onTapGesture { onOpen() }
    }

    private var actionDock: some View {
        HStack(spacing: 10) {
            Button(action: onPlay) {
                HStack(spacing: 6) {
                    if isResolvingPlay {
                        ProgressView()
                            .controlSize(.small)
                            .tint(.white)
                    } else {
                        Image(systemName: "play.fill")
                            .font(.caption.weight(.bold))
                    }
                    Text(layout.isWide ? "立即播放" : "播放")
                        .font(.subheadline.weight(.semibold))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, layout.isWide ? 18 : 15)
                .frame(height: layout.isWide ? 38 : 34)
                .background(VelaTheme.accent, in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.24), lineWidth: 0.6))
            }
            .buttonStyle(.velaPress)
            .disabled(isResolvingPlay)

            NavigationLink(value: item) {
                HStack(spacing: 5) {
                    Image(systemName: "info.circle")
                        .font(.caption.weight(.semibold))
                    Text(layout.isWide ? "查看详情" : "详情")
                        .font(.subheadline.weight(.medium))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, layout.isWide ? 16 : 14)
                .frame(height: layout.isWide ? 38 : 34)
                #if os(macOS)
                .background(Color.white.opacity(0.16), in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.26), lineWidth: 0.6))
                #else
                .glassEffect(.regular.tint(.black.opacity(0.28)).interactive(), in: .capsule)
                #endif
            }
            .buttonStyle(.velaPress)
        }
    }

    private var title: some View {
        Text(item.name)
            .font(layout.isWide ? .title.weight(.bold) : .title2.weight(.bold))
            .lineLimit(2)
    }
}

/// 轮播页码点：当前页弹性拉伸为胶囊。
private struct PageDots: View {
    let count: Int
    let current: Int
    var adaptiveTint = false

    var body: some View {
        let visibleCount = min(count, 10)
        let activeIndex = count > visibleCount ? Int((Double(current) / Double(max(1, count - 1)) * Double(visibleCount - 1)).rounded()) : current
        HStack(spacing: 6) {
            ForEach(0..<visibleCount, id: \.self) { index in
                Capsule()
                    .fill(dotColor(active: index == activeIndex))
                    .frame(width: index == activeIndex ? 20 : 6.5, height: 6.5)
            }
        }
        .animation(VelaTheme.Motion.bouncy, value: activeIndex)
        .accessibilityHidden(true)
    }

    private func dotColor(active: Bool) -> Color {
        if adaptiveTint {
            return active ? VelaTheme.accent : Color.primary.opacity(0.22)
        }
        return active ? .white : .white.opacity(0.42)
    }
}

/// 「★ 7.2  2014  家庭/动画/喜剧  [TV-PG]」。
struct CarouselMetadataRow: View {
    let item: MediaItem

    var body: some View {
        HStack(spacing: 10) {
            if let rating = item.communityRating, rating > 0 {
                HStack(spacing: 3) {
                    Image(systemName: "star.fill").foregroundStyle(.yellow)
                    Text(rating.formatted(.number.precision(.fractionLength(1))))
                }
                .fixedSize()
            }
            if let year = item.productionYear {
                Text(String(year)).fixedSize()
            }
            // 卡片较窄（轮播「小」号的竖版海报）时只截断类型，评分、年份与分级保持完整。
            if !item.genres.isEmpty {
                Text(item.genres.prefix(3).joined(separator: "/")).lineLimit(1).layoutPriority(-1)
            }
            if let official = item.officialRating, !official.isEmpty {
                Text(official)
                    .font(.caption2.weight(.semibold))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(.white.opacity(0.16), in: .capsule)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.45), lineWidth: 0.6))
                    .fixedSize()
            }
        }
        .font(.footnote.weight(.medium).monospacedDigit())
        .foregroundStyle(.white.opacity(0.9))
    }
}

// MARK: - 顶部悬浮栏

#if os(iOS)
/// iPhone 顶部悬浮栏：左分类胶囊（首页 / 电影 / 剧集），右线路切换（多条线路时）、投屏与服务器头像。
private struct HomeTopBar: View {
    @Binding var category: HomeModel.Category
    @Environment(AppModel.self) private var app
    @State private var isAddingServer = false

    var body: some View {
        // 顶栏的玻璃控件放进同一容器：相邻玻璃一起渲染、互相融合，而不是各自取样叠加（HIG Materials）。
        GlassEffectContainer(spacing: 10) {
            HStack(spacing: 10) {
                Menu {
                    Picker("分类", selection: $category) {
                        ForEach(HomeModel.Category.allCases) { Text($0.title).tag($0) }
                    }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "play.tv.fill")
                            .foregroundStyle(VelaTheme.accent)
                        Text(category.title).font(.headline)
                        Image(systemName: "chevron.down").font(.caption.weight(.bold))
                    }
                    .padding(.horizontal, 16)
                    .frame(height: 44)
                    .glassEffect(.regular.interactive(), in: .capsule)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("分类：\(category.title)")

                Spacer(minLength: 8)

                if let server = app.servers.activeServer, server.lines.count > 1 {
                    Menu { LineMenuContent(server: server) } label: { circleIcon("bolt.fill") }
                        .buttonStyle(.plain)
                        .accessibilityLabel("切换线路")
                }

                #if os(iOS)
                AirPlayButton()
                    .frame(width: 44, height: 44)
                    .glassEffect(.regular.interactive(), in: .circle)
                #endif

                Menu {
                    ServerMenuContent { isAddingServer = true }
                } label: {
                    CachedImage(url: app.activeClient?.userImageURL) {
                        Image(systemName: "person.crop.circle.fill").resizable().foregroundStyle(.secondary)
                    }
                    .frame(width: 40, height: 40)
                    .clipShape(.circle)
                    .padding(2)
                    .glassEffect(.regular.interactive(), in: .circle)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("服务器：\(app.servers.activeServer?.displayName ?? "")")
            }
        }
        .velaPageMargin()
        .padding(.top, 4)
        .sheet(isPresented: $isAddingServer) { AddServerView() }
    }

    private func circleIcon(_ name: String) -> some View {
        Image(systemName: name)
            .font(.body.weight(.semibold))
            .frame(width: 44, height: 44)
            .glassEffect(.regular.interactive(), in: .circle)
    }
}

/// iPad 原生透明导航栏工具栏：
/// 宽屏在 `.principal` 呈现与 macOS 呼应的分段分类胶囊；窄窗（台前调度 / 分屏）在 `.topBarLeading` 退化为精简下拉，
/// 由 iPadOS 原生导航栏自动避让左上角红黄绿窗口控制与顶部菜单栏，并自带滚动边缘 Liquid Glass 柔化。
private struct HomePadToolbar: ToolbarContent {
    @Binding var category: HomeModel.Category
    let isCompact: Bool
    @Binding var isAddingServer: Bool
    @Environment(AppModel.self) private var app

    var body: some ToolbarContent {
        if isCompact {
            ToolbarItem(placement: .topBarLeading) {
                Menu {
                    Picker("分类", selection: $category) {
                        ForEach(HomeModel.Category.allCases) { Text($0.title).tag($0) }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(category.title).font(.subheadline.weight(.semibold))
                        Image(systemName: "chevron.down").font(.caption2.weight(.bold))
                    }
                }
                .accessibilityLabel("分类：\(category.title)")
            }
        } else {
            // 隐藏工具栏默认共享玻璃底托，避免与分段控件自带胶囊叠层撑厚；给足水平宽度，防止 `.fixedSize()` 把两字选项压成近圆形。
            ToolbarItem(placement: .principal) {
                Picker("分类", selection: $category) {
                    ForEach(HomeModel.Category.allCases) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                .frame(width: 220)
            }
            .sharedBackgroundVisibility(.hidden)
        }

        ToolbarItemGroup(placement: .primaryAction) {
            if let server = app.servers.activeServer, server.lines.count > 1 {
                Menu { LineMenuContent(server: server) } label: { Label("线路", systemImage: "bolt.fill") }
                    .accessibilityLabel("切换线路")
            }

            AirPlayButton()
                .frame(width: 32, height: 32)

            Menu {
                ServerMenuContent { isAddingServer = true }
            } label: {
                CachedImage(url: app.activeClient?.userImageURL) {
                    Image(systemName: "person.crop.circle.fill").resizable().foregroundStyle(.secondary)
                }
                .frame(width: 28, height: 28)
                .clipShape(.circle)
            }
            .accessibilityLabel("服务器：\(app.servers.activeServer?.displayName ?? "")")
        }
    }
}
#endif

/// 线路切换菜单的内容（iOS 顶部栏与 Mac 工具栏共用）。
private struct LineMenuContent: View {
    let server: SavedServer
    @Environment(AppModel.self) private var app

    var body: some View {
        Picker("线路", selection: Binding(
            get: { server.activeLine.id },
            set: { app.lineRouter.switchManually(serverID: server.id, lineID: $0) }
        )) {
            ForEach(server.lines) { Text(LineRouting.displayName(of: $0)).tag($0.id) }
        }
    }
}

/// 服务器菜单的内容：切换服务器、下载、添加服务器（iOS 顶部栏与 Mac 工具栏共用）。
private struct ServerMenuContent: View {
    let addServer: () -> Void
    @Environment(AppModel.self) private var app

    var body: some View {
        Picker("当前服务器", selection: Binding(
            get: { app.servers.activeServer?.id },
            set: { if let id = $0 { app.servers.activate(id) } }
        )) {
            ForEach(app.servers.servers) { server in
                Label(server.displayName, systemImage: server.isPrivate ? "lock" : "server.rack")
                    .tag(Optional(server.id))
            }
        }
        Divider()
        NavigationLink(value: HomeListRoute.downloads) { Label("下载", systemImage: "arrow.down.circle") }
        Button("添加服务器…", systemImage: "plus", action: addServer)
    }
}

#if os(macOS)
/// Mac 首页工具栏：精简为分类分段控件、线路切换、手动刷新与下载入口（服务器管理已收口至原生侧边栏）。
private struct HomeToolbar: ToolbarContent {
    @Binding var category: HomeModel.Category
    let isRefreshing: Bool
    let onRefresh: () -> Void
    @Environment(AppModel.self) private var app

    var body: some ToolbarContent {
        ToolbarItem(placement: .principal) {
            Picker("分类", selection: $category) {
                ForEach(HomeModel.Category.allCases) { Text($0.title).tag($0) }
            }
            .pickerStyle(.segmented)
            .fixedSize()
        }
        ToolbarItemGroup(placement: .primaryAction) {
            if let server = app.servers.activeServer, server.lines.count > 1 {
                Menu { LineMenuContent(server: server) } label: { Label("线路", systemImage: "bolt.fill") }
                    .help("切换线路")
            }
            Button(action: onRefresh) {
                Label("刷新", systemImage: "arrow.clockwise")
            }
            .keyboardShortcut("r", modifiers: .command)
            .disabled(isRefreshing)
            .help("刷新首页内容与海报轮播")
            NavigationLink(value: HomeListRoute.downloads) {
                Label("下载", systemImage: "arrow.down.circle")
            }
            .help("离线下载")
        }
    }
}
#endif

#if os(iOS)
/// 系统 AirPlay 投屏选择器。
private struct AirPlayButton: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.prioritizesVideoDevices = true
        view.tintColor = .label
        return view
    }

    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}
#endif

extension Color {
    /// 页面背景色。
    static var homeBackground: Color {
        #if os(iOS)
        Color(uiColor: .systemBackground)
        #else
        Color(nsColor: .windowBackgroundColor)
        #endif
    }
}

extension LoadState {
    init(_ result: Result<Value, any Error>) {
        switch result {
        case .success(let value): self = .loaded(value)
        case .failure(let error): self = .failed(error.localizedDescription)
        }
    }
}

/// 把抛错的异步调用转为 `Result`，便于多个分区并发加载、各自处理失败。
func capture<T: Sendable>(_ body: @Sendable () async throws -> T) async -> Result<T, any Error> {
    do { return .success(try await body()) } catch { return .failure(error) }
}
