import Observation
import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork
#if os(iOS)
import UIKit
#endif

// MARK: - 搜索状态模型

/// 窗口级搜索模型：将高频变化的输入文本（`draftQuery`）与界面展示状态（`isShowingResults` / `resultsState` / `suggestions`）隔离，
/// 确保每次键入（含中文输入法拼音组合）只刷新轻量输入框，不触发推荐轮播、结果列表或导航栈重建；
/// 同时在 macOS 切换标签后保留已加载的推荐与搜索状态。
@MainActor
@Observable
final class SearchModel {
    enum ResultsState: Equatable {
        case idle
        case loading
        case loaded(SearchResultSnapshot)
        case empty(String)
        case failed(String)
    }

    /// 仅由输入框组件观察，外层 `SearchView`、推荐页与结果页均不读取，彻底消除逐字重绘。
    var draftQuery = ""
    /// 仅在关键词「空 ↔ 非空」切换时翻转，驱动结果层显隐而不销毁推荐页。
    private(set) var isShowingResults = false
    private(set) var resultsState: ResultsState = .idle
    private(set) var kinds: Set<SearchKind> = Set(SearchKind.allCases)
    /// 推荐条目（nil 为首次加载中）；同服务器切回搜索页时直接复用。
    private(set) var suggestions: [MediaItem]?
    private(set) var activeServerID: String?
    /// 预计算的补全标题（最多 6 条），仅随搜索结果更新。
    private(set) var completions: [String] = []
    /// 正在请求新结果（用于已显示旧结果时的柔和加载反馈）。
    private(set) var isSearching = false

    @ObservationIgnored let suggestionSelection = SuggestionSelection()
    @ObservationIgnored private var loadedSuggestionsServerID: String?
    @ObservationIgnored private var activeClient: MediaServerClient?
    @ObservationIgnored private var searchTask: Task<Void, Never>?
    @ObservationIgnored private var runningTerm: String?
    @ObservationIgnored private var runningKinds: Set<SearchKind> = []
    @ObservationIgnored private var suggestionsTask: Task<Void, Never>?
    @ObservationIgnored var focusInputHandler: (@MainActor () -> Void)?
    @ObservationIgnored var dismissKeyboardHandler: (@MainActor () -> Void)?

    init() {}

    func syncServer(serverID: String?, client: MediaServerClient?, app: AppModel) {
        let serverChanged = activeServerID != serverID || activeClient?.baseURL != client?.baseURL
        activeServerID = serverID
        activeClient = client

        if serverChanged || (suggestions == nil && suggestionsTask == nil) || loadedSuggestionsServerID != serverID {
            loadSuggestions(serverID: serverID, client: client, app: app)
        }
        if serverChanged {
            let trimmed = draftQuery.trimmingCharacters(in: .whitespaces)
            if trimmed.isEmpty {
                searchTask?.cancel()
                resultsState = .idle
                completions = []
                isSearching = false
            } else {
                resultsState = .loading
                completions = []
                scheduleSearch(term: trimmed, debounceMs: 0, app: app)
            }
        }
    }

    /// 保持原始输入文本原样写回（不截断空格），确保中文 / 日文 IME 组合输入正常。
    func updateQuery(_ newValue: String, app: AppModel) {
        let previous = draftQuery.trimmingCharacters(in: .whitespaces)
        draftQuery = newValue
        let trimmed = newValue.trimmingCharacters(in: .whitespaces)
        if !trimmed.isEmpty, trimmed == previous, isShowingResults { return }
        if trimmed.isEmpty {
            searchTask?.cancel()
            searchTask = nil
            runningTerm = nil
            isSearching = false
            if isShowingResults { isShowingResults = false }
            if resultsState != .idle { resultsState = .idle }
            if !completions.isEmpty { completions = [] }
            return
        }
        if !isShowingResults { isShowingResults = true }
        if case .idle = resultsState {
            resultsState = .loading
        }
        scheduleSearch(term: trimmed, debounceMs: 250, app: app)
    }

    func submitImmediate(app: AppModel) {
        let trimmed = draftQuery.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { return }
        if runningTerm == trimmed, runningKinds == kinds { return }
        if !isShowingResults { isShowingResults = true }
        if case .idle = resultsState { resultsState = .loading }
        scheduleSearch(term: trimmed, debounceMs: 0, app: app)
    }

    func selectCompletion(_ title: String, app: AppModel) {
        draftQuery = title
        let trimmed = title.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { return }
        if !isShowingResults { isShowingResults = true }
        dismissKeyboard()
        scheduleSearch(term: trimmed, debounceMs: 0, app: app)
    }

    func toggleKind(_ kind: SearchKind, app: AppModel) {
        if kinds.contains(kind) {
            guard kinds.count > 1 else { return }
            kinds.remove(kind)
        } else {
            kinds.insert(kind)
        }
        let trimmed = draftQuery.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { return }
        scheduleSearch(term: trimmed, debounceMs: 0, app: app)
    }

    func focusInput() {
        focusInputHandler?()
    }

    func dismissKeyboard() {
        dismissKeyboardHandler?()
    }

    private func loadSuggestions(serverID: String?, client: MediaServerClient?, app: AppModel) {
        suggestionsTask?.cancel()
        loadedSuggestionsServerID = serverID
        guard let client else {
            suggestions = []
            return
        }
        suggestions = nil
        suggestionsTask = Task { [weak self] in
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
            guard !Task.isCancelled, let self, self.activeServerID == serverID else { return }
            self.suggestionSelection.reset()
            self.suggestions = items
            // 后台低优先级预取首屏推荐海报与轻量底图，滑卡时直接命中内存缓存。
            let warmURLs = items.prefix(5).flatMap { item -> [URL] in
                [
                    app.imageURL(for: item, kind: .primary, maxWidth: 600),
                    app.imageURL(for: item, kind: .primary, maxWidth: 320)
                ].compactMap { $0 }
            }
            ImagePipeline.shared.prefetch(warmURLs)
        }
    }

    private func scheduleSearch(term: String, debounceMs: Int, app: AppModel) {
        searchTask?.cancel()
        runningTerm = nil
        let client = activeClient
        let serverID = activeServerID
        let selectedKinds = SearchKind.allCases.filter(kinds.contains)

        searchTask = Task { [weak self] in
            if debounceMs > 0 {
                try? await Task.sleep(for: .milliseconds(debounceMs))
            }
            guard !Task.isCancelled, let self else { return }
            guard let client else {
                self.isSearching = false
                self.resultsState = .empty(term)
                self.completions = []
                return
            }

            self.isSearching = true
            self.runningTerm = term
            self.runningKinds = Set(selectedKinds)
            defer {
                if !Task.isCancelled { self.runningTerm = nil }
                if !Task.isCancelled, self.activeServerID == serverID,
                   self.draftQuery.trimmingCharacters(in: .whitespaces) == term {
                    self.isSearching = false
                }
            }

            do {
                let page = try await client.items(ItemQuery(
                    searchTerm: term,
                    includeItemTypes: selectedKinds.map(\.serverType),
                    recursive: true,
                    limit: 60
                ))
                guard !Task.isCancelled else { return }
                let rawItems = page.items
                // 相关度排序、分组与补全词提取全部放到后台线程，主线程 0ms 交付不可变快照。
                let snapshot = await Task.detached(priority: .userInitiated) {
                    SearchResultSnapshot.build(items: rawItems, query: term, kinds: selectedKinds)
                }.value
                guard !Task.isCancelled,
                      self.activeServerID == serverID,
                      self.draftQuery.trimmingCharacters(in: .whitespaces) == term else { return }

                self.completions = snapshot.completions
                self.resultsState = snapshot.isEmpty ? .empty(term) : .loaded(snapshot)

                let prefetchURLs = (snapshot.movies.prefix(6) + snapshot.series.prefix(6)).compactMap {
                    app.imageURL(for: $0, kind: .primary, maxWidth: 400)
                } + snapshot.episodes.prefix(6).compactMap {
                    app.imageURL(for: $0, kind: .primary, maxWidth: 320)
                }
                ImagePipeline.shared.prefetch(prefetchURLs)
            } catch is CancellationError {
                return
            } catch {
                guard !Task.isCancelled,
                      self.activeServerID == serverID,
                      self.draftQuery.trimmingCharacters(in: .whitespaces) == term else { return }
                self.completions = []
                self.resultsState = .failed(error.localizedDescription)
            }
        }
    }
}

/// 不可变搜索结果快照：已在后台线程完成 `SearchRanking` 排序与按类型分组，视图层零过滤、零排序开销。
struct SearchResultSnapshot: Sendable, Equatable {
    let query: String
    let movies: [MediaItem]
    let series: [MediaItem]
    let episodes: [MediaItem]
    let completions: [String]

    var isEmpty: Bool { movies.isEmpty && series.isEmpty && episodes.isEmpty }

    static func build(items: [MediaItem], query: String, kinds: [SearchKind]) -> SearchResultSnapshot {
        let ranked = SearchRanking.rank(items, query: query) { [$0.name, $0.seriesName] }
        let allowed = Set(kinds)
        var movies: [MediaItem] = []
        var series: [MediaItem] = []
        var episodes: [MediaItem] = []
        var completions: [String] = []
        var seenTitles = Set<String>()

        for item in ranked {
            let title = item.seriesName ?? item.name
            if completions.count < 6, title != query, seenTitles.insert(title).inserted {
                completions.append(title)
            }
            switch item.kind {
            case .movie where allowed.contains(.movie) && movies.count < SearchKind.movie.limit:
                movies.append(item)
            case .series where allowed.contains(.series) && series.count < SearchKind.series.limit:
                series.append(item)
            case .episode where allowed.contains(.episode) && episodes.count < SearchKind.episode.limit:
                episodes.append(item)
            default:
                break
            }
        }

        return SearchResultSnapshot(
            query: query,
            movies: movies,
            series: series,
            episodes: episodes,
            completions: completions
        )
    }
}

/// 推荐页当前选中索引的独立观察对象：
/// 仅由背景图与标题信息子视图观察，轮播 `ScrollView` 只写入不读取，确保 120Hz 横滑期间零卡片重绘。
@MainActor
@Observable
final class SuggestionSelection {
    var index = 0

    func reset() {
        if index != 0 { index = 0 }
    }
}

// MARK: - 搜索主页

/// 当前服务器内搜索（与 Android 版进入服务器后的搜索页一致）：按选中的类型请求服务器，
/// 结果按标题与关键词的匹配程度排序（`SearchRanking`），分为电影 / 剧集横排海报与单集列表。
/// 未输入关键词时显示推荐大海报。
struct SearchView: View {
    @Environment(AppModel.self) private var app
    let model: SearchModel

    init(model: SearchModel = SearchModel()) {
        self.model = model
    }

    var body: some View {
        let showingResults = model.isShowingResults
        HistoryNavigationStack {
            ZStack {
                // 常驻推荐页，避免首字输入与清空时整棵视图树销毁再重建导致卡顿。
                SearchSuggestionsHost(model: model)
                    .opacity(showingResults ? 0 : 1)
                    .allowsHitTesting(!showingResults)
                    .accessibilityHidden(showingResults)
                    #if os(iOS)
                    .ignoresSafeArea(.keyboard, edges: .bottom)
                    #endif

                if showingResults {
                    SearchResultsView(model: model)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .background(Color.homeBackground)
                }
            }
            #if os(iOS)
            .safeAreaInset(edge: .top, spacing: 0) {
                IOSSearchBar(model: model)
            }
            .toolbar(.hidden, for: .navigationBar)
            .navigationBarTitleDisplayMode(.inline)
            #else
            .navigationTitle(app.servers.activeServer?.displayName ?? "搜索")
            .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    MacSearchField(model: model)
                }
            }
            .focusedSceneValue(\.focusSearch, { model.focusInput() })
            #endif
            .navigationDestination(for: SearchCategoryRoute.self) { SearchCategoryView(route: $0) }
            .detailDestinations()
        }
        .task(id: "\(app.servers.activeServer?.id ?? "")|\(app.servers.activeServer?.baseURL.absoluteString ?? "")") {
            model.syncServer(serverID: app.servers.activeServer?.id, client: app.activeClient, app: app)
        }
    }
}

// MARK: - 搜索结果页（与输入状态隔离）

private struct SearchResultsView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.velaLayout) private var layout
    let model: SearchModel

    var body: some View {
        switch model.resultsState {
        case .failed(let message):
            ContentUnavailableView("搜索失败", systemImage: "exclamationmark.triangle", description: Text(message))
        case .loaded(let snapshot):
            resultList(snapshot)
        case .empty(let query):
            VStack(spacing: 0) {
                SearchKindFilterBar(model: model)
                    .padding(.top, VelaTheme.Spacing.l)
                Spacer(minLength: 0)
                ContentUnavailableView.search(text: query)
                Spacer(minLength: 0)
            }
        case .idle, .loading:
            ProgressView()
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func resultList(_ snapshot: SearchResultSnapshot) -> some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: VelaTheme.Spacing.xl) {
                SearchKindFilterBar(model: model)

                if !snapshot.movies.isEmpty {
                    shelf(for: .movie, items: snapshot.movies, query: snapshot.query)
                }
                if !snapshot.series.isEmpty {
                    shelf(for: .series, items: snapshot.series, query: snapshot.query)
                }
                if !snapshot.episodes.isEmpty {
                    // 单集直接展平进外层 LazyVStack，仅实例化屏幕可见行，消除一次构建 40 行导致的掉帧。
                    HStack(alignment: .firstTextBaseline) {
                        Text(SearchKind.episode.title)
                            .font(.title3.weight(.semibold))
                        Spacer(minLength: VelaTheme.Spacing.s)
                        viewAllLink(.episode, query: snapshot.query)
                    }
                    .velaPageMargin()

                    ForEach(snapshot.episodes) { episode in
                        SearchEpisodeRow(
                            episode: episode,
                            imageURL: app.imageURL(for: episode, kind: .primary, maxWidth: 320)
                        )
                        .velaPageMargin()
                    }
                }
            }
            .padding(.vertical, VelaTheme.Spacing.l)
        }
        #if os(iOS)
        .scrollDismissesKeyboard(.interactively)
        #endif
    }

    private func shelf(for kind: SearchKind, items: [MediaItem], query: String) -> some View {
        MediaShelf(kind.title, items: items) { item in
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
            viewAllLink(kind, query: query)
        }
    }

    @ViewBuilder
    private func viewAllLink(_ kind: SearchKind, query: String) -> some View {
        if let serverID = model.activeServerID {
            NavigationLink(value: SearchCategoryRoute(serverID: serverID, query: query, kind: kind)) {
                ShelfViewAllArrow()
            }
            .buttonStyle(.velaPress)
        }
    }
}

private struct SearchEpisodeRow: View {
    let episode: MediaItem
    let imageURL: URL?

    var body: some View {
        NavigationLink(value: episode) {
            HStack(spacing: VelaTheme.Spacing.m) {
                RemoteArtwork(url: imageURL, placeholderSymbol: "tv")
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

/// 类型筛选胶囊（独立子视图，切换筛选时仅刷新筛选条）。
private struct SearchKindFilterBar: View {
    @Environment(AppModel.self) private var app
    let model: SearchModel

    var body: some View {
        HStack(spacing: VelaTheme.Spacing.s) {
            ForEach(SearchKind.allCases, id: \.self) { kind in
                let selected = model.kinds.contains(kind)
                Button(kind.title) {
                    model.toggleKind(kind, app: app)
                }
                .buttonStyle(.bordered)
                .tint(selected ? VelaTheme.accent : nil)
                .fontWeight(selected ? .semibold : .regular)
            }
            if model.isSearching {
                ProgressView()
                    .controlSize(.small)
                    .padding(.leading, VelaTheme.Spacing.xs)
            }
            Spacer(minLength: 0)
        }
        .velaPageMargin()
    }
}

/// 搜索结果分类（与 Android `SearchMediaType` 对应）。
enum SearchKind: CaseIterable, Hashable, Sendable {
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

// MARK: - 推荐（未输入时，高性能分层架构）

private struct SearchSuggestionsHost: View {
    let model: SearchModel

    var body: some View {
        SearchSuggestionsView(
            items: model.suggestions,
            selection: model.suggestionSelection,
            onDismissKeyboard: { model.dismissKeyboard() }
        )
    }
}

/// 第几份副本中的第几个条目（与 `HomeView` 轮播一致，避免上万虚拟槽位卡顿）。
private struct SuggestionSlot: Hashable {
    var copy: Int
    var index: Int
}

/// 未输入关键词时的沉浸式推荐：
/// - 仅使用单层 `GeometryReader`，消除嵌套几何测算；
/// - 轮播（`SuggestionCarouselView`）与背景图（`SuggestionBackdropView`）、标题信息（`SuggestionInfoView`）解耦，
///   横滑时只更新 `SuggestionSelection.index`，轮播卡片零重绘；
/// - 卡片使用纯 GPU 2D 缩放与透明度过渡，消除 3D 透视矩阵与 Liquid Glass 叠加时的掉帧；
/// - 背景图改用 320px 暗角轻图，大幅降低显存与合成带宽占用。
private struct SearchSuggestionsView: View {
    let items: [MediaItem]?
    let selection: SuggestionSelection
    let onDismissKeyboard: () -> Void
    @Environment(\.isCompactLayout) private var isCompact

    private static let posterAspect: CGFloat = 2.0 / 3.0

    var body: some View {
        let items = items ?? []
        GeometryReader { proxy in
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
                        Text("推荐")
                            .font(.footnote.weight(.semibold))
                            .foregroundStyle(Color.homeBackground)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 8)
                            .background(.primary, in: .capsule)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .velaPageMargin()
                        Spacer(minLength: 0)
                        SuggestionCarouselView(
                            items: items,
                            selection: selection,
                            containerWidth: proxy.size.width,
                            cardWidth: cardWidth,
                            cardHeight: cardHeight
                        )
                        SuggestionInfoView(items: items, selection: selection)
                        SuggestionPageDots(count: items.count)
                        Spacer(minLength: 0)
                    }
                    .padding(.vertical, VelaTheme.Spacing.s)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            #if os(iOS)
            .contentShape(.rect)
            .simultaneousGesture(TapGesture().onEnded { onDismissKeyboard() })
            #endif
        }
        .background {
            ZStack {
                Color.homeBackground
                if !items.isEmpty {
                    SuggestionBackdropView(items: items, selection: selection)
                }
            }
            .ignoresSafeArea()
        }
    }
}

/// 推荐页全幅暗角背景：仅观察 `selection.index`，采用 320px 轻量底图（被高遮罩渐变覆盖，肉眼无差异但显著降低 GPU 带宽）。
private struct SuggestionBackdropView: View {
    @Environment(AppModel.self) private var app
    let items: [MediaItem]
    let selection: SuggestionSelection

    var body: some View {
        let index = items.indices.contains(selection.index) ? selection.index : 0
        let item = items[index]
        let base = Color.homeBackground
        Color.clear
            .overlay {
                CachedImage(url: app.imageURL(for: item, kind: .primary, maxWidth: 320)) { Color.clear }
            }
            .clipped()
            .overlay(
                RadialGradient(
                    colors: [base.opacity(0.32), base.opacity(0.62), base.opacity(0.92)],
                    center: .center, startRadius: 0, endRadius: 560
                )
            )
            .overlay(LinearGradient(colors: [.clear, base.opacity(0.22), base.opacity(0.84)], startPoint: .top, endPoint: .bottom))
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }
}

/// 推荐大海报横向轮播：仅写入 `selection.index`、从不读取，确保 120Hz 横滑零卡片重绘。
private struct SuggestionCarouselView: View {
    @Environment(AppModel.self) private var app
    let items: [MediaItem]
    let selection: SuggestionSelection
    let containerWidth: CGFloat
    let cardWidth: CGFloat
    let cardHeight: CGFloat

    @State private var position = ScrollPosition(idType: SuggestionSlot.self)
    @State private var lastVisibleSlot: SuggestionSlot?
    @State private var didInitialSync = false

    private var copyCount: Int {
        if items.count <= 1 { return items.count }
        return items.count < 5 ? 5 : 3
    }

    private var middleCopy: Int { copyCount / 2 }

    private var slots: [SuggestionSlot] {
        (0..<copyCount).flatMap { copy in
            (0..<items.count).map { SuggestionSlot(copy: copy, index: $0) }
        }
    }

    var body: some View {
        ScrollView(.horizontal) {
            LazyHStack(spacing: 16) {
                ForEach(slots, id: \.self) { slot in
                    let item = items[slot.index]
                    NavigationLink(value: item) {
                        RemoteArtwork(url: app.imageURL(for: item, kind: .primary, maxWidth: 600))
                            .frame(width: cardWidth, height: cardHeight)
                            .overlay(Color.black.opacity(0.14))
                            .velaArtworkFrame(cornerRadius: 22)
                    }
                    .buttonStyle(.velaCard)
                    .accessibilityLabel(item.name)
                    // 纯 GPU 2D 缩放与透明度过渡，避免实时 3D 透视矩阵叠加 Liquid Glass 导致掉帧。
                    .scrollTransition(.interactive, axis: .horizontal) { content, phase in
                        let distance = min(abs(phase.value), 1)
                        return content
                            .scaleEffect(1 - 0.12 * distance)
                            .opacity(1 - 0.36 * distance)
                    }
                }
            }
            .scrollTargetLayout()
        }
        .contentMargins(.horizontal, max((containerWidth - cardWidth) / 2, 0), for: .scrollContent)
        .scrollTargetBehavior(.viewAligned)
        .velaHideHorizontalScrollIndicators()
        .scrollPosition($position, anchor: .center)
        .onScrollTargetVisibilityChange(idType: SuggestionSlot.self, threshold: 0.6) { ids in
            guard let id = ids.first, items.indices.contains(id.index) else { return }
            lastVisibleSlot = id
            if selection.index != id.index {
                selection.index = id.index
            }
        }
        .onScrollPhaseChange { _, phase in
            if phase == .idle { recenter() }
        }
        .onAppear {
            if !didInitialSync {
                didInitialSync = true
                jumpToMiddle(index: selection.index)
            }
        }
        .onChange(of: items.map(\.id)) { _, _ in
            didInitialSync = true
            jumpToMiddle(index: 0)
        }
        .frame(height: cardHeight)
    }

    private func jumpToMiddle(index: Int) {
        guard !items.isEmpty else { return }
        let safeIndex = min(max(0, index), items.count - 1)
        let target = SuggestionSlot(copy: middleCopy, index: safeIndex)
        lastVisibleSlot = target
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) {
            position.scrollTo(id: target, anchor: .center)
        }
    }

    /// 滚动静止在非中间副本时无动画跳回中间副本的同一条目，维持循环翻页且槽位数量保持极小。
    private func recenter() {
        guard items.count > 1, let current = lastVisibleSlot, current.copy != middleCopy else { return }
        jumpToMiddle(index: current.index)
    }
}

/// 推荐海报下方的标志与评分 / 年份 / 类型信息：仅在 `selection.index` 变化时更新。
private struct SuggestionInfoView: View {
    @Environment(AppModel.self) private var app
    let items: [MediaItem]
    let selection: SuggestionSelection

    var body: some View {
        let index = items.indices.contains(selection.index) ? selection.index : 0
        let item = items[index]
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
}

/// 循环翻页没有首尾，指示器与全端品牌规范一致：最多 7 个圆点，品牌蓝长条固定在正中，越靠两侧越小越淡。
private struct SuggestionPageDots: View {
    let count: Int

    var body: some View {
        let visible = min(count, 7)
        let center = visible / 2
        HStack(spacing: 7) {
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

// MARK: - 顶部搜索输入栏（仅此子视图观察 `draftQuery` 与焦点状态）

#if os(iOS)
/// iOS / iPadOS 页内顶部 Liquid Glass 搜索栏：
/// 独立持有 `@FocusState` 与 `draftQuery` 读写，聚焦、键入和取消动画完全隔离在本组件内，不触发推荐页与结果页重绘。
private struct IOSSearchBar: View {
    @Environment(AppModel.self) private var app
    let model: SearchModel
    @FocusState private var isFocused: Bool

    private var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }

    private var queryBinding: Binding<String> {
        Binding(
            get: { model.draftQuery },
            set: { model.updateQuery($0, app: app) }
        )
    }

    var body: some View {
        let hasText = !model.draftQuery.isEmpty
        let showsCancel = isFocused || hasText
        VStack(spacing: 8) {
            GlassEffectContainer(spacing: 10) {
                HStack(spacing: 10) {
                    HStack(spacing: 8) {
                        Image(systemName: "magnifyingglass")
                            .font(.body.weight(.medium))
                            .foregroundStyle(.secondary)
                        TextField("电影、剧集、单集", text: queryBinding)
                            .textFieldStyle(.plain)
                            .submitLabel(.search)
                            .autocorrectionDisabled()
                            .focused($isFocused)
                            .onSubmit { model.submitImmediate(app: app) }
                        if hasText {
                            Button {
                                model.updateQuery("", app: app)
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

                    if showsCancel {
                        Button("取消") {
                            model.updateQuery("", app: app)
                            isFocused = false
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
            .animation(VelaTheme.Motion.snappy, value: showsCancel)
            .velaPageMargin()

            if isFocused && model.isShowingResults && !model.completions.isEmpty {
                IOSSearchCompletionsBar(model: model) { title in
                    isFocused = false
                    model.selectCompletion(title, app: app)
                }
            }
        }
        .padding(.top, isPad ? 10 : 6)
        .padding(.bottom, 6)
        .onAppear {
            model.focusInputHandler = { isFocused = true }
            model.dismissKeyboardHandler = { if isFocused { isFocused = false } }
        }
        .onDisappear {
            model.focusInputHandler = nil
            model.dismissKeyboardHandler = nil
        }
    }
}

private struct IOSSearchCompletionsBar: View {
    let model: SearchModel
    let onSelect: (String) -> Void

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                ForEach(model.completions, id: \.self) { title in
                    Button {
                        onSelect(title)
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
#endif

#if os(macOS)
/// macOS 搜索页顶部工具栏输入条：独立持有焦点与输入绑定，避免键入触发主内容重绘。
private struct MacSearchField: View {
    @Environment(AppModel.self) private var app
    let model: SearchModel
    @FocusState private var isFocused: Bool

    private var queryBinding: Binding<String> {
        Binding(
            get: { model.draftQuery },
            set: { model.updateQuery($0, app: app) }
        )
    }

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.subheadline)
                .foregroundStyle(.secondary)
            TextField("搜索电影、剧集、单集", text: queryBinding)
                .textFieldStyle(.plain)
                .focused($isFocused)
                .onSubmit { model.submitImmediate(app: app) }
            if !model.draftQuery.isEmpty {
                Button {
                    model.updateQuery("", app: app)
                    isFocused = true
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
        .onAppear {
            model.focusInputHandler = { isFocused = true }
            model.dismissKeyboardHandler = { isFocused = false }
            // 仅在首次切入且当前无结果时温和聚焦输入框。
            if !model.isShowingResults {
                Task { @MainActor in isFocused = true }
            }
        }
        .onDisappear {
            model.focusInputHandler = nil
            model.dismissKeyboardHandler = nil
        }
    }
}
#endif
