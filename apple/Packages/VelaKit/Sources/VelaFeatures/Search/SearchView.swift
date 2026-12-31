import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork
#if os(iOS)
import UIKit
#endif

/// 当前服务器内搜索（与 Android 版进入服务器后的搜索页一致）：按选中的类型请求服务器，
/// 结果按标题与关键词的匹配程度排序（`SearchRanking`），分为电影 / 剧集横排海报与单集列表。
/// 未输入关键词时显示推荐大海报。
struct SearchView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.velaLayout) private var layout
    @State private var query = ""
    /// nil：尚未搜索或关键词为空；`.failure` 时整页显示错误。
    @State private var results: Result<[MediaItem], any Error>?
    /// 类型筛选（至少保留一项）。
    @State private var kinds: Set<SearchKind> = Set(SearchKind.allCases)
    /// 推荐放在这里而不是推荐视图内：清空关键词回到推荐时保持同一批条目与翻页位置。nil 为加载中。
    @State private var suggestions: [MediaItem]?
    /// 推荐当前索引的非观察容器：仅在退出/重建推荐页时恢复位置，避免滑卡或聚焦变化触发整页重绘。
    @State private var suggestionScroll = SuggestionScrollState()
    @FocusState private var isSearchFocused: Bool

    private var trimmedQuery: String { query.trimmingCharacters(in: .whitespaces) }

    var body: some View {
        HistoryNavigationStack {
            Group {
                if trimmedQuery.isEmpty {
                    SearchSuggestionsView(items: suggestions, scrollState: suggestionScroll)
                        #if os(iOS)
                        .ignoresSafeArea(.keyboard, edges: .bottom)
                        .contentShape(.rect)
                        .simultaneousGesture(TapGesture().onEnded {
                            if isSearchFocused { isSearchFocused = false }
                        })
                        #endif
                } else {
                    switch results {
                    case .failure(let error):
                        ContentUnavailableView("搜索失败", systemImage: "exclamationmark.triangle", description: Text(error.localizedDescription))
                    case .success(let items) where !items.isEmpty:
                        resultList(items)
                    case .success:
                        ContentUnavailableView.search(text: query)
                    case nil:
                        // 刚输入、防抖等待或首次请求中。
                        ProgressView()
                    }
                }
            }
            #if os(iOS)
            .safeAreaInset(edge: .top, spacing: 0) {
                IOSSearchBar(
                    query: $query,
                    focused: $isSearchFocused,
                    completions: trimmedQuery.isEmpty ? [] : completions
                )
            }
            .toolbar(.hidden, for: .navigationBar)
            .navigationBarTitleDisplayMode(.inline)
            #else
            .navigationTitle(app.servers.activeServer?.displayName ?? "搜索")
            .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    MacSearchField(query: $query, focused: $isSearchFocused)
                }
            }
            .focusedSceneValue(\.focusSearch, { isSearchFocused = true })
            .onAppear {
                // 切入搜索页（或按 ⌘F）时自动聚焦输入框，直接键入即可搜索。
                Task { @MainActor in isSearchFocused = true }
            }
            #endif
            .navigationDestination(for: SearchCategoryRoute.self) { SearchCategoryView(route: $0) }
            .detailDestinations()
        }
        // 输入停顿 300ms 后再搜索（与 Android 一致）；切换类型或服务器时重新搜索。
        .task(id: SearchKey(query: trimmedQuery, kinds: kinds, serverID: app.servers.activeServer?.id)) {
            if trimmedQuery.isEmpty {
                results = nil
                return
            }
            try? await Task.sleep(for: .milliseconds(300))
            guard !Task.isCancelled else { return }
            await search()
        }
        .task(id: app.servers.activeServer?.id) { await loadSuggestions() }
    }

    private func resultList(_ items: [MediaItem]) -> some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: VelaTheme.Spacing.xl) {
                kindFilter
                ForEach(SearchKind.allCases.filter(kinds.contains), id: \.self) { kind in
                    let matched = Array(items.filter { kind.matches($0) }.prefix(kind.limit))
                    if !matched.isEmpty {
                        if kind == .episode {
                            episodeSection(matched)
                        } else {
                            MediaShelf(kind.title, items: matched) { item in
                                NavigationLink(value: item) {
                                    PosterCard(
                                        title: item.name,
                                        subtitle: item.productionYear.map(String.init),
                                        imageURL: app.imageURL(for: item, kind: .primary, maxWidth: 400),
                                        progress: item.playedFraction,
                                        width: layout.posterWidth
                                    )
                                }
                                .buttonStyle(.velaCard)
                                .itemContextMenu(item)
                            } accessory: {
                                viewAllLink(kind)
                            }
                        }
                    }
                }
            }
            .padding(.vertical, VelaTheme.Spacing.l)
        }
        #if os(iOS)
        .scrollDismissesKeyboard(.interactively)
        #endif
    }

    /// 单集为纵向列表：缩略图 + 剧名 + 集号与单集标题（与 Android `EpisodeResultCard` 一致）。
    private func episodeSection(_ episodes: [MediaItem]) -> some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
            HStack(alignment: .firstTextBaseline) {
                Text(SearchKind.episode.title)
                    .font(.title3.weight(.semibold))
                Spacer(minLength: VelaTheme.Spacing.s)
                viewAllLink(.episode)
            }
            ForEach(episodes) { episode in
                NavigationLink(value: episode) {
                    HStack(spacing: VelaTheme.Spacing.m) {
                        RemoteArtwork(url: app.imageURL(for: episode, kind: .primary, maxWidth: 320), placeholderSymbol: "tv")
                            .frame(width: 107, height: 60)
                            .clipShape(.rect(cornerRadius: 8))
                        VStack(alignment: .leading, spacing: 4) {
                            Text(episode.seriesName ?? episode.name)
                                .font(.body.weight(.medium))
                                .lineLimit(1)
                            Text([episode.episodeLabel, episode.seriesName == nil ? nil : episode.name]
                                .compactMap { $0 }
                                .joined(separator: " · "))
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                        Spacer(minLength: 0)
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .itemContextMenu(episode)
            }
        }
        .velaPageMargin()
    }

    /// 分区标题右侧的「查看全部」：进入该类型的完整搜索结果（分页、可排序，与 Android `onNavigateToSearchCategory` 一致）。
    @ViewBuilder
    private func viewAllLink(_ kind: SearchKind) -> some View {
        if let serverID = app.servers.activeServer?.id {
            NavigationLink(value: SearchCategoryRoute(serverID: serverID, query: trimmedQuery, kind: kind)) {
                ShelfViewAllArrow()
            }
            .buttonStyle(.velaPress)
        }
    }

    /// 类型筛选胶囊（与 Android 版的类型切换一致）。
    private var kindFilter: some View {
        HStack(spacing: VelaTheme.Spacing.s) {
            ForEach(SearchKind.allCases, id: \.self) { kind in
                let selected = kinds.contains(kind)
                Button(kind.title) {
                    if selected {
                        if kinds.count > 1 { kinds.remove(kind) }
                    } else {
                        kinds.insert(kind)
                    }
                }
                .buttonStyle(.bordered)
                .tint(selected ? VelaTheme.accent : nil)
                .fontWeight(selected ? .semibold : .regular)
            }
        }
        .velaPageMargin()
    }

    #if os(iOS)
    private var completions: [String] {
        guard case .success(let items) = results else { return [] }
        var seen: [String] = []
        for title in items.map({ $0.seriesName ?? $0.name }) where !seen.contains(title) && title != query {
            seen.append(title)
            if seen.count == 6 { break }
        }
        return seen
    }
    #endif

    /// 服务器推荐（与 Android `getSuggestions(mediaType = "Movie,Series", limit = 15)` 相同）。
    /// 推荐接口报错（旧版服务器未实现）或返回为空（新服务器尚无观看记录）时，改取随机电影 / 剧集，避免整页空白；
    /// 两者都失败时显示「暂无推荐」。
    private func loadSuggestions() async {
        suggestions = nil
        guard let client = app.activeClient else {
            suggestions = []
            return
        }
        var items = (try? await client.suggestions(types: ["Movie", "Series"], limit: 15)) ?? []
        if items.isEmpty, !Task.isCancelled {
            items = (try? await client.items(ItemQuery(
                includeItemTypes: ["Movie", "Series"],
                recursive: true,
                sortBy: .random,
                limit: 15,
                imageTypes: ["Primary"]
            )).items) ?? []
        }
        guard !Task.isCancelled else { return }
        suggestionScroll.index = 0
        suggestions = items
    }

    private func search() async {
        let term = trimmedQuery
        guard !term.isEmpty, let client = app.activeClient else {
            results = nil
            return
        }
        let selected = SearchKind.allCases.filter(kinds.contains)
        let outcome: Result<[MediaItem], any Error>
        do {
            let page = try await client.items(ItemQuery(
                searchTerm: term,
                includeItemTypes: selected.map(\.serverType),
                recursive: true,
                limit: 60
            ))
            outcome = .success(SearchRanking.rank(page.items, query: term) { [$0.name, $0.seriesName] })
        } catch is CancellationError {
            return
        } catch {
            outcome = .failure(error)
        }
        // 期间用户继续输入或切换类型时丢弃过期结果。
        guard !Task.isCancelled, term == trimmedQuery else { return }
        results = outcome
    }
}

private struct SearchKey: Hashable {
    var query: String
    var kinds: Set<SearchKind>
    var serverID: String?
}

/// 搜索结果分类（与 Android `SearchMediaType` 对应）。
private enum SearchKind: CaseIterable, Hashable {
    case movie, series, episode

    var title: String {
        switch self {
        case .movie: "电影"
        case .series: "剧集"
        case .episode: "单集"
        }
    }

    /// 请求服务器时的 `IncludeItemTypes`。
    var serverType: String {
        switch self {
        case .movie: "Movie"
        case .series: "Series"
        case .episode: "Episode"
        }
    }

    /// 每类最多显示的条数（与 Android `resultsFor` 一致）。
    var limit: Int { self == .episode ? 40 : 20 }

    func matches(_ item: MediaItem) -> Bool {
        switch self {
        case .movie: item.kind == .movie
        case .series: item.kind == .series
        case .episode: item.kind == .episode
        }
    }
}

// MARK: - 查看全部

private struct SearchCategoryRoute: Hashable {
    var serverID: String
    var query: String
    var kind: SearchKind
}

/// 某一类型的完整搜索结果：服务器分页、可排序（与 Android 搜索分类进入的「查看全部」一致）。
/// 不再按标题相关度过滤，列出服务器认为匹配的全部条目（包括只命中原标题、简介的）。
private struct SearchCategoryView: View {
    let route: SearchCategoryRoute
    @State private var sort = LibrarySort(field: .name, descending: false)

    var body: some View {
        PagedItemGrid(
            serverID: route.serverID,
            template: ItemQuery(searchTerm: route.query, includeItemTypes: [route.kind.serverType], recursive: true),
            sort: sort,
            played: nil,
            style: route.kind == .episode ? .landscape : .poster,
            counts: nil
        ) {
            EmptyView()
        }
        .navigationTitle("\(route.kind.title)：\(route.query)")
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                LibrarySortMenu(options: LibrarySort.fields(for: route.kind == .series ? "tvshows" : nil), sort: $sort)
            }
        }
    }
}

// MARK: - 推荐（未输入时）

/// 记录推荐轮播当前条目索引，不触发 `SearchView` 状态刷新。
@MainActor
private final class SuggestionScrollState {
    var index = 0
}

/// 未输入关键词时的沉浸式推荐（与 Android `SuggestionsStoriesView` 一致）：当前服务器推荐电影 / 剧集的大海报横向翻页，
/// 首尾相接可无限循环；两侧海报缩小、半透明并带 3D 倾斜；背景为当前海报铺满加暗角，下方显示标志与「★ 评分 • 年份 • 类型」。
private struct SearchSuggestionsView: View, Equatable {
    /// nil 为加载中。
    let items: [MediaItem]?
    let scrollState: SuggestionScrollState
    @Environment(AppModel.self) private var app
    @Environment(\.isCompactLayout) private var isCompact

    /// 第几份副本中的第几个条目（与 `HomeView` 轮播一致，避免上万虚拟槽位在聚焦与首字输入时卡顿）。
    private struct Slot: Hashable {
        var copy: Int
        var index: Int
    }

    @State private var visibleSlot: Slot?

    init(items: [MediaItem]?, scrollState: SuggestionScrollState) {
        self.items = items
        self.scrollState = scrollState
        let count = items?.count ?? 0
        _visibleSlot = State(initialValue: Self.defaultSlot(for: count, preferredIndex: scrollState.index))
    }

    nonisolated static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.items == rhs.items && lhs.scrollState === rhs.scrollState
    }

    /// 单条目不循环；条目极少时使用 5 份副本确保宽屏两侧铺满，常规（>= 5）仅用 3 份副本（15 条对应 45 个槽位）。
    private static func copyCount(for count: Int) -> Int {
        if count <= 1 { return count }
        return count < 5 ? 5 : 3
    }

    private static func defaultSlot(for count: Int, preferredIndex: Int) -> Slot? {
        guard count > 0 else { return nil }
        let safeIndex = min(max(0, preferredIndex), count - 1)
        return Slot(copy: copyCount(for: count) / 2, index: safeIndex)
    }

    private static func slots(for count: Int) -> [Slot] {
        let copies = copyCount(for: count)
        return (0..<copies).flatMap { copy in
            (0..<count).map { Slot(copy: copy, index: $0) }
        }
    }

    private static let posterAspect: CGFloat = 2.0 / 3.0

    var body: some View {
        let items = items ?? []
        let currentSlot = visibleSlot ?? Self.defaultSlot(for: items.count, preferredIndex: scrollState.index)
        let currentItem: MediaItem? = if let currentSlot, items.indices.contains(currentSlot.index) {
            items[currentSlot.index]
        } else {
            items.first
        }
        GeometryReader { proxy in
            // 严格按 2:3 竖版海报比例等比缩放，避免高度受限时只压扁高度导致海报主体被裁切。
            let reservedHeight: CGFloat = 196
            let maxCardHeight = max(160, min(proxy.size.height - reservedHeight, proxy.size.height * 0.68))
            let maxCardWidth: CGFloat = isCompact ? min(280, proxy.size.width - 96) : 320
            let cardWidth = max(120, min(maxCardWidth, maxCardHeight * Self.posterAspect))
            let cardHeight = cardWidth / Self.posterAspect
            ZStack {
                if items.isEmpty {
                    if self.items != nil {
                        ContentUnavailableView(
                            "暂无推荐",
                            systemImage: "magnifyingglass",
                            description: Text("在当前服务器中搜索电影、剧集与单集。")
                        )
                    } else {
                        ProgressView()
                    }
                } else {
                    VStack(spacing: VelaTheme.Spacing.l) {
                        // 选中态胶囊：与页面背景反色（深色模式白底黑字，浅色模式黑底白字）。
                        Text("推荐")
                            .font(.footnote.weight(.semibold))
                            .foregroundStyle(Color.homeBackground)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 8)
                            .background(.primary, in: .capsule)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .velaPageMargin()
                        Spacer(minLength: 0)
                        carousel(items, currentSlot: currentSlot, cardWidth: cardWidth, height: cardHeight)
                        if let currentItem {
                            info(currentItem)
                        }
                        pageDots(count: items.count)
                        Spacer(minLength: 0)
                    }
                    .padding(.vertical, VelaTheme.Spacing.s)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .background {
            ZStack {
                Color.homeBackground
                if let currentItem {
                    background(currentItem)
                }
            }
            .ignoresSafeArea()
        }
        .onChange(of: items.map(\.id)) { _, _ in
            syncSlot(for: items, force: true)
        }
        .onChange(of: visibleSlot) { _, slot in
            if let slot, items.indices.contains(slot.index) {
                scrollState.index = slot.index
            }
        }
    }

    /// 当前海报铺满背景，再叠向页面背景色过渡的暗角与自上而下的渐变（与 Android 相同的透明度，颜色跟随浅色 / 深色模式）。
    /// 海报放在 `Color.clear` 的 overlay 里并裁切：直接以填充模式铺开时，竖版海报在横屏宽屏上会按宽度放大，
    /// 把 ZStack 撑得远高于屏幕，内容随之被挤出可视区。
    private func background(_ item: MediaItem) -> some View {
        let base = Color.homeBackground
        return Color.clear
            .overlay {
                CachedImage(url: app.imageURL(for: item, kind: .primary, maxWidth: 800)) { Color.clear }
            }
            .clipped()
            .overlay(
                RadialGradient(
                    colors: [base.opacity(0.3), base.opacity(0.6), base.opacity(0.9)],
                    center: .center, startRadius: 0, endRadius: 600
                )
            )
            .overlay(LinearGradient(colors: [.clear, base.opacity(0.2), base.opacity(0.8)], startPoint: .top, endPoint: .bottom))
            .animation(.easeInOut(duration: 0.4), value: item.id)
            .accessibilityHidden(true)
    }

    private func carousel(_ items: [MediaItem], currentSlot: Slot?, cardWidth: CGFloat, height: CGFloat) -> some View {
        let slots = Self.slots(for: items.count)
        return GeometryReader { proxy in
            ScrollView(.horizontal) {
                LazyHStack(spacing: 16) {
                    ForEach(slots, id: \.self) { slot in
                        let item = items[slot.index]
                        NavigationLink(value: item) {
                            RemoteArtwork(url: app.imageURL(for: item, kind: .primary, maxWidth: 600))
                                .frame(width: cardWidth, height: height)
                                .overlay(Color.black.opacity(0.16))
                                .velaArtworkFrame(cornerRadius: 22, shadowOpacity: slot == currentSlot ? 0.48 : 0.25)
                        }
                        .buttonStyle(.velaCard)
                        .accessibilityLabel(item.name)
                        // 偏离中心的卡片缩小到 0.85、透明度 0.6，并绕 Y 轴倾斜（Android `graphicsLayer` 的 rotationY = 偏移 × 25°）。
                        .scrollTransition(.interactive, axis: .horizontal) { content, phase in
                            content
                                .scaleEffect(1 - 0.15 * min(abs(phase.value), 1))
                                .opacity(1 - 0.4 * min(abs(phase.value), 1))
                                .rotation3DEffect(.degrees(phase.value * 25), axis: (x: 0, y: 1, z: 0), perspective: 0.5)
                        }
                    }
                }
                .scrollTargetLayout()
            }
            .contentMargins(.horizontal, max((proxy.size.width - cardWidth) / 2, 0), for: .scrollContent)
            .scrollTargetBehavior(.viewAligned)
            .velaHideHorizontalScrollIndicators()
            .scrollPosition(id: $visibleSlot, anchor: .center)
            .onAppear { syncSlot(for: items, force: false) }
            .onScrollPhaseChange { _, phase in
                if phase == .idle { recenter(items: items) }
            }
        }
        .frame(height: height)
    }

    private func syncSlot(for items: [MediaItem], force: Bool) {
        guard force || visibleSlot == nil else { return }
        let target = Self.defaultSlot(for: items.count, preferredIndex: scrollState.index)
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) {
            visibleSlot = target
        }
    }

    /// 滚动静止在非中间副本时无动画跳回中间副本的同一条目，维持循环翻页且槽位数量保持极小。
    private func recenter(items: [MediaItem]) {
        let count = items.count
        guard count > 1, let current = visibleSlot, items.indices.contains(current.index) else { return }
        let middle = Self.copyCount(for: count) / 2
        guard current.copy != middle else { return }
        let target = Slot(copy: middle, index: current.index)
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) {
            visibleSlot = target
        }
    }

    private func info(_ item: MediaItem) -> some View {
        VStack(spacing: 12) {
            Group {
                if let logo = app.client(forServerID: item.serverID)?.logoURL(for: item, maxWidth: 400) {
                    CachedImage(url: logo, contentMode: .fit) { Text(item.name).font(.title3.weight(.bold)) }
                        .frame(maxWidth: 180, maxHeight: 40)
                } else {
                    Text(item.name).font(.title3.weight(.bold)).lineLimit(1)
                }
            }
            .frame(height: 40)
            Text(metaLine(item))
                .font(.footnote.weight(.medium).monospacedDigit())
                .foregroundStyle(.primary.opacity(0.85))
                .lineLimit(1)
        }
        .foregroundStyle(.primary)
        .padding(.horizontal, 32)
    }

    /// 「★ 评分 • 年份 • 类型」，星号为红色（Android `0xFFFF4D4F`）。
    private func metaLine(_ item: MediaItem) -> AttributedString {
        var parts: [AttributedString] = []
        if let rating = item.communityRating, rating > 0 {
            var star = AttributedString("★ ")
            star.foregroundColor = .yellow
            parts.append(star + AttributedString(rating.formatted(.number.precision(.fractionLength(1)))))
        }
        if let year = item.productionYear {
            parts.append(AttributedString(String(year)))
        }
        parts.append(AttributedString(item.kind == .series ? "剧集" : "电影"))
        return parts.dropFirst().reduce(parts[0]) { $0 + AttributedString("  •  ") + $1 }
    }

    /// 循环翻页没有首尾，指示器与全端品牌规范一致：最多 7 个圆点，品牌蓝长条固定在正中，越靠两侧越小越淡。
    private func pageDots(count: Int) -> some View {
        let visible = min(count, 7)
        let center = visible / 2
        return HStack(spacing: 7) {
            ForEach(0..<visible, id: \.self) { slot in
                let distance = abs(slot - center)
                Capsule()
                    .fill(distance == 0 ? VelaTheme.accent : Color.primary.opacity(distance == 1 ? 0.32 : 0.24))
                    .frame(width: distance == 0 ? 16 : (distance == 1 ? 8 : 6), height: 6)
            }
        }
        .opacity(count > 1 ? 1 : 0)
        .accessibilityHidden(true)
    }
}

#if os(iOS)
/// iOS / iPadOS 页内顶部 Liquid Glass 搜索栏：固定在安全区下方，聚焦时不再因导航栏折叠而上下跳动，
/// 配合推荐页忽略键盘安全区，让系统键盘自然覆盖海报而非挤压画幅。
private struct IOSSearchBar: View {
    @Binding var query: String
    var focused: FocusState<Bool>.Binding
    let completions: [String]

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }

    var body: some View {
        VStack(spacing: 8) {
            GlassEffectContainer(spacing: 10) {
                HStack(spacing: 10) {
                    HStack(spacing: 8) {
                        Image(systemName: "magnifyingglass")
                            .font(.body.weight(.medium))
                            .foregroundStyle(.secondary)
                        TextField("电影、剧集、单集", text: $query)
                            .textFieldStyle(.plain)
                            .submitLabel(.search)
                            .autocorrectionDisabled()
                            .focused(focused)
                        if !query.isEmpty {
                            Button {
                                query = ""
                            } label: {
                                Image(systemName: "xmark.circle.fill")
                                    .font(.body)
                                    .foregroundStyle(.secondary)
                            }
                            .buttonStyle(.plain)
                            .accessibilityLabel("清除搜索内容")
                        }
                    }
                    .padding(.horizontal, 14)
                    .frame(height: 44)
                    .glassEffect(.regular.interactive(), in: .capsule)

                    if focused.wrappedValue || !query.isEmpty {
                        Button("取消") {
                            query = ""
                            focused.wrappedValue = false
                        }
                        .font(.subheadline.weight(.medium))
                        .padding(.horizontal, 14)
                        .frame(height: 44)
                        .glassEffect(.regular.interactive(), in: .capsule)
                        .buttonStyle(.plain)
                        .transition(.move(edge: .trailing).combined(with: .opacity))
                    }
                }
            }
            .animation(VelaTheme.Motion.snappy, value: focused.wrappedValue || !query.isEmpty)
            .velaPageMargin()

            if focused.wrappedValue && !completions.isEmpty {
                ScrollView(.horizontal) {
                    HStack(spacing: 8) {
                        ForEach(completions, id: \.self) { title in
                            Button {
                                query = title
                                focused.wrappedValue = false
                            } label: {
                                Label(title, systemImage: "magnifyingglass")
                                    .font(.footnote)
                                    .lineLimit(1)
                                    .padding(.horizontal, 12)
                                    .padding(.vertical, 6)
                                    .glassEffect(.regular.interactive(), in: .capsule)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .velaPageMargin()
                }
                .velaHideHorizontalScrollIndicators()
            }
        }
        .padding(.top, isPad ? 10 : 6)
        .padding(.bottom, 6)
    }
}
#endif

#if os(macOS)
/// macOS 搜索页顶部工具栏输入条：承载在 `.principal` 槽位（系统以 Liquid Glass 胶囊呈现），
/// 避免 `.searchable` 挂在 `NavigationSplitView` detail 嵌套 `NavigationStack` 外层时在 macOS 上完全不显示的问题。
private struct MacSearchField: View {
    @Binding var query: String
    var focused: FocusState<Bool>.Binding

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.subheadline)
                .foregroundStyle(.secondary)
            TextField("搜索电影、剧集、单集", text: $query)
                .textFieldStyle(.plain)
                .focused(focused)
            if !query.isEmpty {
                Button {
                    query = ""
                    focused.wrappedValue = true
                } label: {
                    Image(systemName: "xmark.circle.fill")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("清除搜索内容")
            }
        }
        .padding(.horizontal, 10)
        .frame(width: 340, height: 28)
    }
}
#endif
