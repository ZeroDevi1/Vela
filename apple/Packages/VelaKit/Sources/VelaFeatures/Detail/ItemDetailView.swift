import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork
#if os(iOS)
import AVKit
#endif

/// 条目详情（电影 / 剧集 / 单集 / 季）。版式与 Android 版一致：模糊剧照铺底，Logo 与元数据左对齐，
/// 已看 / 收藏 / 更多放在导航栏（iOS 原生位置），下方按内容类型展示分区。
struct ItemDetailView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.playMedia) private var playMedia
    @Environment(\.isCompactLayout) private var isCompact
    /// 按本页实际宽度分档（侧边栏展开、分屏时比整窗窄）；写入环境供子视图使用。
    @State private var layout: VelaLayout = .compact
    @Environment(\.openURL) private var openURL
    @Environment(\.dismiss) private var dismiss
    @State private var model: DetailModel
    /// 当前账号是否为服务器管理员（决定是否显示「管理元数据」）。
    @State private var isAdmin = false
    @State private var showsMoreSheet = false
    @State private var pendingOverflowAction: OverflowAction?
    @State private var metadataDestination: MetadataDestination?
    @State private var showsDownloadOptions = false
    @State private var confirmDeleteItem = false
    @State private var deleteError: String?

    private enum OverflowAction {
        case download
        case metadata(MetadataDestination)
        case delete
    }

    init(item: MediaItem) {
        _model = State(initialValue: DetailModel(item: item))
    }

    private var client: MediaServerClient? { app.client(forServerID: model.seed.serverID) }
    private var item: MediaItem { model.item }
    /// 「媒体库配置 → 详情页」的显示开关。
    private var prefs: LibraryPreferences { app.libraryPreferences }

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                if layout.isWide { wideContent } else { compactContent }
            }
            #if DEBUG
            .task { await scrollToDebugAnchor(proxy) }
            #endif
        }
        .background {
            DetailBackdrop(posterURL: app.imageURL(for: item, kind: .primary, maxWidth: 200))
        }
        .ignoresSafeArea(edges: .top)
        #if os(iOS)
        .toolbarBackground(.hidden, for: .navigationBar)
        .navigationBarTitleDisplayMode(.inline)
        #else
        .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        #endif
        .toolbar(removing: .title)
        #if os(iOS)
        // 宽屏详情页铺满整屏（与 Forward 一致），iPad 顶部的浮动标签栏会压在头图上，进入时隐藏。
        .toolbar(layout.isWide ? .hidden : .automatic, for: .tabBar)
        #endif
        // 宽屏的已看 / 收藏 / 更多放在头图右侧操作列，导航栏只留返回按钮（与 Forward 一致）。
        .toolbar { if !layout.isWide { toolbarActions } }
        .navigationTitle(item.name)
        .sheet(isPresented: $showsMoreSheet, onDismiss: performPendingOverflowAction) {
            DetailOverflowSheet(
                item: item,
                posterURL: app.imageURL(for: item, kind: .primary, maxWidth: 320),
                canPlayFromBeginning: playTarget != nil,
                canDownload: item.kind == .movie || item.kind == .episode,
                hasTrailer: hasAvailableTrailer,
                isAdmin: isAdmin,
                canIdentify: MediaServerClient.remoteSearchType(for: item.kind) != nil,
                canEditSubtitles: item.kind.isPlayable,
                canRefreshMetadata: item.kind != .episode,
                isRefreshingMetadata: model.isRefreshingMetadata,
                onPlayFromBeginning: {
                    showsMoreSheet = false
                    if let target = playTarget { playFromBeginning(target) }
                },
                onPlayTrailer: {
                    showsMoreSheet = false
                    playFirstTrailer()
                },
                onDownload: {
                    pendingOverflowAction = .download
                    showsMoreSheet = false
                },
                onOpenMetadata: { destination in
                    pendingOverflowAction = .metadata(destination)
                    showsMoreSheet = false
                },
                onRefreshMetadata: {
                    showsMoreSheet = false
                    guard let client else { return }
                    Task { await model.refreshMetadata(client: client) }
                },
                onDelete: {
                    pendingOverflowAction = .delete
                    showsMoreSheet = false
                }
            )
            .presentationDetents([.medium, .large])
            .presentationDragIndicator(.visible)
        }
        .sheet(item: $metadataDestination) { destination in
            MetadataManagerView(
                item: item,
                mediaSource: model.selectedSource,
                initialDestination: destination
            ) {
                guard let client else { return }
                model.reloadAfterMetadataChange(client: client)
            }
        }
        .sheet(isPresented: $showsDownloadOptions) {
            DownloadOptionsSheet(item: model.playbackItem, source: model.selectedSource)
        }
        .alert("删除「\(item.name)」？", isPresented: $confirmDeleteItem) {
            Button("删除", role: .destructive) { Task { await deleteCurrentItem() } }
            Button("取消", role: .cancel) {}
        } message: {
            Text("该操作会从服务器永久删除此条目及其关联文件，无法撤销。")
        }
        .alert("删除失败", isPresented: Binding(get: { deleteError != nil }, set: { if !$0 { deleteError = nil } })) {
            Button("好") {}
        } message: {
            Text(deleteError ?? "")
        }
        .task(id: item.serverID) { isAdmin = (try? await client?.isAdministrator()) ?? false }
        .environment(\.velaLayout, layout)
        .onGeometryChange(for: VelaLayout.self) { VelaLayout(size: $0.size) } action: { layout = $0 }
        .task {
            guard let client else { return }
            await model.load(client: client)
        }
        // 分段属于具体版本：详情加载完选定默认版本、以及用户切换版本后各取一次。
        .task(id: model.selectedSourceID) {
            guard let client else { return }
            await model.loadParts(client: client)
        }
    }

    /// iPhone / 窄分屏：头图下竖排播放源、播放按钮、简介。使用 `LazyVStack` 按滚动按需构建下方分区，降低进页与滑动掉帧。
    private var compactContent: some View {
        LazyVStack(alignment: .leading, spacing: VelaTheme.Spacing.xl) {
            DetailHero(
                item: item,
                client: client,
                isCompact: isCompact,
                details: model.details,
                selectedSource: model.selectedSource,
                selectedAudioIndex: model.selectedAudioIndex,
                style: prefs.detailHeaderStyle
            )

            VStack(alignment: .leading, spacing: VelaTheme.Spacing.l) {
                // 与 Android 相同的顺序：播放源选择 → 播放按钮 → 简介 → 导演 / 制片公司。
                if item.kind.isPlayable, !model.sourceOptions.isEmpty {
                    SourceSelectionCard(model: model)
                }
                actions
                overview
                directorsLine
                studiosLine
                statusLine
            }
            .velaPageMargin()
            .frame(maxWidth: 900)
            .frame(maxWidth: .infinity)

            sections
        }
        .padding(.bottom, VelaTheme.Spacing.xxl)
    }

    /// iPad / Mac：沉浸式头图（左信息、右操作列），剧集在页内列出当前季单集，其余分区铺满宽度。
    /// 使用 `LazyVStack` 按滚动按需构建下方分区（演职人员、剧照、相似推荐），避免进页与滚动首帧卡顿。
    private var wideContent: some View {
        #if os(macOS)
        let sectionSpacing: CGFloat = VelaTheme.Spacing.xl
        #else
        let sectionSpacing: CGFloat = VelaTheme.Spacing.xxl
        #endif
        return LazyVStack(alignment: .leading, spacing: sectionSpacing) {
            WideDetailHero(item: item, client: client, details: model.details, style: prefs.detailHeaderStyle) {
                wideActionColumn
            }

            if item.kind == .series, !model.seasons.isEmpty {
                SeasonEpisodesSection(model: model, client: client).id("episodes")
            }

            if item.kind.isPlayable, !model.sourceOptions.isEmpty {
                WideSourceSection(model: model).id("source")
            }
            statusLine.velaPageMargin()
            DetailTagChips(item: item, details: model.details).velaPageMargin()

            sections
        }
        .padding(.bottom, VelaTheme.Spacing.xxl)
    }

    /// 头图右侧：播放按钮、图标操作（下载、已看、收藏、更多）、评分。
    private var wideActionColumn: some View {
        #if os(macOS)
        let columnSpacing: CGFloat = VelaTheme.Spacing.m
        let iconSpacing: CGFloat = VelaTheme.Spacing.s
        let moreSize: CGFloat = 36
        #else
        let columnSpacing: CGFloat = VelaTheme.Spacing.l
        let iconSpacing: CGFloat = VelaTheme.Spacing.m
        let moreSize: CGFloat = 42
        #endif
        return VStack(alignment: .leading, spacing: columnSpacing) {
            if let target = playTarget {
                Button { play(target) } label: {
                    WidePlayButtonLabel(
                        title: resumeFraction(target) != nil ? "继续播放" : "播放",
                        subtitle: playSubtitle(for: target),
                        progress: resumeFraction(target)
                    )
                }
                .buttonStyle(.velaPress)
            }
            HStack(spacing: iconSpacing) {
                if let target = playTarget, resumeFraction(target) != nil {
                    iconButton("从头播放", systemImage: "arrow.counterclockwise") { playFromBeginning(target) }
                }
                if item.kind == .movie || item.kind == .episode {
                    #if os(macOS)
                    DownloadButton(item: model.playbackItem, source: model.selectedSource, heroCircleStyle: true)
                    #else
                    DownloadButton(item: model.playbackItem, source: model.selectedSource)
                    #endif
                }
                iconButton(
                    item.isPlayed ? "标记为未看" : "标记为已看",
                    systemImage: item.isPlayed ? "checkmark.circle.fill" : "checkmark.circle",
                    tint: item.isPlayed ? VelaTheme.accentLight : Color.primary,
                    bounceTrigger: item.isPlayed
                ) {
                    guard let client else { return }
                    Task { await model.togglePlayed(client: client) }
                }
                iconButton(
                    item.isFavorite ? "取消收藏" : "收藏",
                    systemImage: item.isFavorite ? "heart.fill" : "heart",
                    tint: item.isFavorite ? Color.pink : Color.primary,
                    bounceTrigger: item.isFavorite
                ) {
                    guard let client else { return }
                    Task { await model.toggleFavorite(client: client) }
                }
                #if os(macOS)
                Menu { moreMenuItems } label: {
                    Image(systemName: "ellipsis")
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(.white)
                        .frame(width: moreSize, height: moreSize)
                        .background(Color.white.opacity(0.14), in: .circle)
                        .overlay(Circle().strokeBorder(.white.opacity(0.22), lineWidth: 0.6))
                }
                .menuIndicator(.hidden)
                .buttonStyle(.velaPress)
                .help("更多")
                .accessibilityLabel("更多")
                #else
                Button { showsMoreSheet = true } label: {
                    Image(systemName: "ellipsis")
                        .font(.title3)
                        .foregroundStyle(.primary)
                        .frame(width: moreSize, height: moreSize)
                        .glassEffect(.regular.interactive(), in: .circle)
                }
                .buttonStyle(.velaPress)
                .accessibilityLabel("更多")
                #endif
                Spacer(minLength: 0)
                WideRatingRow(item: item)
            }
            .sensoryFeedback(.impact(weight: .light), trigger: item.isFavorite)
            .sensoryFeedback(.impact(weight: .light), trigger: item.isPlayed)
        }
    }


    private func iconButton(
        _ title: String,
        systemImage: String,
        tint: Color = .primary,
        bounceTrigger: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        #if os(macOS)
        let size: CGFloat = 36
        #else
        let size: CGFloat = 42
        #endif
        return Button(action: action) {
            Image(systemName: systemImage)
                #if os(macOS)
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(tint)
                .contentTransition(.symbolEffect(.replace))
                .symbolEffect(.bounce, value: bounceTrigger)
                .frame(width: size, height: size)
                .background(Color.white.opacity(0.14), in: .circle)
                .overlay(Circle().strokeBorder(.white.opacity(0.22), lineWidth: 0.6))
                #else
                .font(.title3)
                .foregroundStyle(tint)
                .contentTransition(.symbolEffect(.replace))
                .symbolEffect(.bounce, value: bounceTrigger)
                .frame(width: size, height: size)
                .glassEffect(.regular.interactive(), in: .circle)
                #endif
        }
        .buttonStyle(.velaPress)
        #if os(macOS)
        .help(title)
        #endif
        .accessibilityLabel(title)
    }

    /// 「第 1 季 · 42 集  15:56」：剧集页附带下一集的季 / 集号，续播时附带位置。
    private func playSubtitle(for target: MediaItem) -> String? {
        var parts: [String] = []
        if target.kind == .episode, let episode = target.indexNumber {
            parts.append([target.parentIndexNumber.map { "第 \($0) 季" }, "\(episode) 集"].compactMap { $0 }.joined(separator: " · "))
        }
        if resumeFraction(target) != nil, let ticks = target.playbackPositionTicks {
            parts.append(PlayerTime.format(Ticks.seconds(ticks)))
        }
        return parts.isEmpty ? nil : parts.joined(separator: "  ")
    }

    @ViewBuilder
    private var statusLine: some View {
        if let error = model.actionError ?? model.loadError {
            Label(error, systemImage: "exclamationmark.triangle").font(.footnote).foregroundStyle(.secondary)
        } else if let notice = model.actionNotice {
            Label(notice, systemImage: "checkmark.circle").font(.footnote).foregroundStyle(.secondary)
        }
    }

    #if DEBUG
    /// 仅 Debug 构建：启动环境变量 `VELA_DEBUG_DETAIL_ANCHOR`（episodes / source / chapters / cast / media / similar）
    /// （另有 source / stills）时，等分区加载后滚到该处，便于真机命令行截图验收下方分区。
    private func scrollToDebugAnchor(_ proxy: ScrollViewProxy) async {
        guard let anchor = ProcessInfo.processInfo.environment["VELA_DEBUG_DETAIL_ANCHOR"], !anchor.isEmpty else { return }
        try? await Task.sleep(for: .seconds(4))
        proxy.scrollTo(anchor, anchor: .top)
    }
    #endif

    // MARK: - 操作区

    /// 剧集的播放按钮播放「下一集」；单集 / 电影播放自身。
    private var playTarget: MediaItem? {
        item.kind == .series ? model.nextUp : (item.kind.isPlayable ? item : nil)
    }

    /// 播放按钮（续播时按进度填充，与 Android 一致）；电影 / 单集右侧附下载按钮。
    private var actions: some View {
        HStack(spacing: VelaTheme.Spacing.m) {
            if let target = playTarget {
                Button { play(target) } label: {
                    ProgressPlayLabel(title: playTitle(for: target), progress: resumeFraction(target))
                }
                .buttonStyle(.velaPress)
                .frame(maxWidth: isCompact ? .infinity : 420)
                // 有续播进度时，在播放按钮旁直接提供「从头播放」，不必进「更多」菜单。
                if resumeFraction(target) != nil {
                    Button { playFromBeginning(target) } label: {
                        Image(systemName: "arrow.counterclockwise")
                            .font(.title3.weight(.semibold))
                            .frame(width: 50, height: 50)
                            .glassEffect(.regular.interactive(), in: .circle)
                    }
                    .buttonStyle(.velaPress)
                    .accessibilityLabel("从头播放")
                }
            }
            if item.kind == .movie || item.kind == .episode {
                DownloadButton(item: model.playbackItem, source: model.selectedSource)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// 本条目带上播放源选择；剧集页的下一集直接播放。
    private func play(_ target: MediaItem) {
        if target.id == item.id {
            playMedia(.item(model.playbackItem, options: model.playbackOptions))
        } else {
            playMedia(.item(target))
        }
    }

    /// 忽略续播进度从头播放；本条目沿用已选的播放源 / 音轨 / 字幕，剧集页的下一集用默认选择。
    private func playFromBeginning(_ target: MediaItem) {
        var options = target.id == item.id ? model.playbackOptions : PlaybackRequest.Options()
        options.startFromBeginning = true
        playMedia(.item(target.id == item.id ? model.playbackItem : target, options: options))
    }

    /// 只有看到一半的条目显示进度；未开始或已看完（≥ 95%）按「播放」处理。
    private func resumeFraction(_ target: MediaItem) -> Double? {
        guard let fraction = target.playedFraction, fraction > 0, fraction < 0.95 else { return nil }
        return fraction
    }

    /// 「继续播放 15:18」：续播时附带位置；剧集页的目标是下一集时附带集号。
    private func playTitle(for target: MediaItem) -> String {
        guard resumeFraction(target) != nil else {
            if target.id != item.id, let label = target.episodeLabel { return "播放 \(label)" }
            return "播放"
        }
        let position = target.playbackPositionTicks.map { PlayerTime.format(Ticks.seconds($0)) }
        let label = target.id != item.id ? target.episodeLabel : nil
        return (["继续播放", label, position].compactMap { $0 }).joined(separator: " ")
    }

    /// 导航栏：已看、收藏、更多（从头播放、刷新元数据）。
    @ToolbarContentBuilder
    private var toolbarActions: some ToolbarContent {
        ToolbarItemGroup(placement: .primaryAction) {
            Button {
                guard let client else { return }
                Task { await model.togglePlayed(client: client) }
            } label: {
                Label(item.isPlayed ? "标记为未看" : "标记为已看", systemImage: item.isPlayed ? "checkmark.circle.fill" : "checkmark.circle")
                    .symbolEffect(.bounce, value: item.isPlayed)
            }
            .sensoryFeedback(.impact(weight: .light), trigger: item.isPlayed)

            Button {
                guard let client else { return }
                Task { await model.toggleFavorite(client: client) }
            } label: {
                Label(item.isFavorite ? "取消收藏" : "收藏", systemImage: item.isFavorite ? "heart.fill" : "heart")
                    .foregroundStyle(item.isFavorite ? Color.pink : Color.primary)
                    .symbolEffect(.bounce, value: item.isFavorite)
            }
            .sensoryFeedback(.impact(weight: .light), trigger: item.isFavorite)

            #if os(iOS)
            Button("更多", systemImage: "ellipsis") { showsMoreSheet = true }
            #else
            Menu("更多", systemImage: "ellipsis") { moreMenuItems }
            #endif
        }
    }

    private var hasAvailableTrailer: Bool {
        !model.trailers.isEmpty || !(model.details?.remoteTrailers.isEmpty ?? true)
    }

    private func playFirstTrailer() {
        if let local = model.trailers.first {
            playMedia(.item(local))
        } else if let remote = model.details?.remoteTrailers.first {
            openURL(remote.url)
        }
    }

    private func performPendingOverflowAction() {
        guard let action = pendingOverflowAction else { return }
        pendingOverflowAction = nil
        switch action {
        case .download:
            showsDownloadOptions = true
        case .metadata(let destination):
            metadataDestination = destination
        case .delete:
            confirmDeleteItem = true
        }
    }

    private func deleteCurrentItem() async {
        guard let client else { return }
        do {
            try await client.deleteItem(id: item.id)
            dismiss()
        } catch {
            deleteError = error.localizedDescription
        }
    }

    /// macOS「更多」菜单：与 iOS 底部操作面板对齐，直出常用与元数据管理动作。
    @ViewBuilder
    private var moreMenuItems: some View {
        if let target = playTarget {
            Button("从头开始播放", systemImage: "arrow.counterclockwise") { playFromBeginning(target) }
        }
        if hasAvailableTrailer {
            Button("播放预告片", systemImage: "film") { playFirstTrailer() }
        }
        if item.kind == .movie || item.kind == .episode {
            Button("下载", systemImage: "arrow.down.to.line") { showsDownloadOptions = true }
        }
        if isAdmin || item.kind != .episode {
            Divider()
        }
        if isAdmin {
            Button("编辑元数据", systemImage: "pencil") { metadataDestination = .edit }
            Button("编辑图片", systemImage: "photo.on.rectangle") { metadataDestination = .images }
            if item.kind.isPlayable {
                Button("修改字幕", systemImage: "captions.bubble") { metadataDestination = .subtitles }
            }
            if MediaServerClient.remoteSearchType(for: item.kind) != nil {
                Button("识别", systemImage: "magnifyingglass") { metadataDestination = .identify }
            }
        }
        // 单集的元数据随剧集刷新：在剧集入口操作可一次更新全部季与单集。
        if item.kind != .episode {
            Button(item.kind == .series ? "刷新元数据（全部剧集）" : "刷新元数据", systemImage: "arrow.clockwise") {
                guard let client else { return }
                Task { await model.refreshMetadata(client: client) }
            }
            .disabled(model.isRefreshingMetadata)
        }
        if isAdmin {
            Divider()
            Button("删除", systemImage: "trash", role: .destructive) { confirmDeleteItem = true }
        }
    }

    /// 「导演：A, B」，点按进入人物页。
    @ViewBuilder
    private var directorsLine: some View {
        let directors = (model.details?.people ?? []).filter { $0.type == "Director" }
        if !directors.isEmpty {
            // 横向 ScrollView 不向外提供文字基线，按基线对齐会把它压到行尾下方并撑高整行；两侧同字号，居中对齐即可。
            HStack(alignment: .center, spacing: 6) {
                Text("导演：").font(.subheadline.weight(.semibold))
                ScrollView(.horizontal) {
                    HStack(spacing: 8) {
                        ForEach(directors) { person in
                            NavigationLink(value: PersonRoute(serverID: item.serverID, person: person)) {
                                Text(person.name).font(.subheadline).foregroundStyle(VelaTheme.accent)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                .velaHideHorizontalScrollIndicators()
            }
        }
    }

    /// 「制片：」单行横滑胶囊（仅电影/剧集，下移至简介与导演之后，保持首屏精炼）。
    @ViewBuilder
    private var studiosLine: some View {
        if item.kind != .episode, let studios = model.details?.studioItems, !studios.isEmpty {
            HStack(alignment: .center, spacing: 6) {
                Text("制片：").font(.subheadline.weight(.semibold))
                DetailTagChips(item: item, details: model.details, scope: .studiosOnly)
            }
        }
    }

    @ViewBuilder
    private var overview: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
            if let tagline = model.details?.taglines.first, !tagline.isEmpty {
                Text(tagline).font(.headline)
            }
            if let overview = item.overview, !overview.isEmpty {
                ExpandableText(text: overview)
            }
        }
    }

    // MARK: - 分区

    /// 分区顺序与 Android 一致：季 / 同季单集 → 章节 → 演职人员 → 外部链接 → 媒体信息 → 预告片 → 由 X 执导 → 推荐。
    @ViewBuilder
    private var sections: some View {
        // 宽屏的季与单集已在页内（`SeasonEpisodesSection`）展示。
        if prefs.showEpisodeIndicator, !layout.isWide, item.kind == .series, !model.seasons.isEmpty {
            MediaShelf("季", items: model.seasons) { season in
                NavigationLink(value: SeasonRoute(series: item, season: season)) {
                    PosterCard(
                        title: season.name,
                        subtitle: nil,
                        imageURL: app.imageURL(for: season, kind: .primary, maxWidth: 400)
                            ?? app.imageURL(for: item, kind: .primary, maxWidth: 400),
                        width: layout.posterWidth
                    )
                    .overlay(alignment: .top) { EpisodeCountBadge(count: season.childCount) }
                }
                .buttonStyle(.velaCard)
            }
        }

        if model.parts.count > 1 {
            PartsShelf(parts: model.parts, sourceID: model.partsSourceID)
        }

        if prefs.showEpisodeIndicator, item.kind == .episode, model.siblingEpisodes.count > 1 {
            EpisodeShelf(title: "更多来自 \(item.parentIndexNumber.map { "第 \($0) 季" } ?? "本季")",
                         episodes: model.siblingEpisodes, currentID: item.id)
        }

        if let details = model.details {
            ChapterShelf(item: item, client: client) { position in
                var options = model.playbackOptions
                options.startPosition = position
                playMedia(.item(model.playbackItem, options: options))
            }
            .id("chapters")
            if prefs.showCast {
                if layout.isWide {
                    WideCastShelf(people: details.people, client: client, serverID: item.serverID).id("cast")
                } else {
                    CastShelf(people: details.people, client: client, serverID: item.serverID)
                }
            }
        }

        let links = ExternalLink.links(for: item).filter { prefs.showDoubanLink || $0.name != "豆瓣" }
        if !links.isEmpty {
            VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
                Text("外部链接").font(.title3.weight(.semibold)).velaPageMargin()
                ScrollView(.horizontal) {
                    #if os(macOS)
                    HStack(spacing: VelaTheme.Spacing.s) {
                        ForEach(links) { link in
                            Button { openURL(link.url) } label: {
                                HStack(spacing: 5) {
                                    Text(link.name)
                                    Image(systemName: "arrow.up.right")
                                        .font(.caption2.weight(.bold))
                                        .opacity(0.7)
                                }
                                .font(.subheadline.weight(.medium))
                                .padding(.horizontal, 14)
                                .padding(.vertical, 7)
                                .background(Color.primary.opacity(0.06), in: .capsule)
                                .overlay(Capsule().strokeBorder(.primary.opacity(0.12), lineWidth: 0.6))
                            }
                            .buttonStyle(.velaPress)
                        }
                    }
                    .velaPageMargin()
                    #else
                    GlassEffectContainer(spacing: 8) {
                        HStack(spacing: VelaTheme.Spacing.s) {
                            ForEach(links) { link in
                                Button { openURL(link.url) } label: {
                                    HStack(spacing: 5) {
                                        Text(link.name)
                                        Image(systemName: "arrow.up.right")
                                            .font(.caption2.weight(.bold))
                                            .opacity(0.7)
                                    }
                                    .font(.subheadline.weight(.semibold))
                                    .padding(.horizontal, 16)
                                    .padding(.vertical, 10)
                                    .glassEffect(.regular.interactive(), in: .capsule)
                                }
                                .buttonStyle(.velaPress)
                            }
                        }
                    }
                    .velaPageMargin()
                    #endif
                }
                .scrollClipDisabled()
                .velaHideHorizontalScrollIndicators()
            }
        }

        if prefs.showMediaInfo, let details = model.details, let source = model.selectedSource {
            if layout.isWide {
                WideMediaInfoSection(details: details, source: source).id("media")
            } else {
                MediaInfoSection(details: details, source: source)
            }
        }

        // 静态剧照与视频花絮独立展示；iPhone 也保留单张 fanart。
        if let client {
            StillsShelf(images: client.stillImages(for: item, screenshotTags: model.details?.screenshotImageTags ?? []))
        }

        ExtrasShelf(trailers: model.trailers, remoteTrailers: model.details?.remoteTrailers ?? [], features: model.specialFeatures)

        ForEach(model.directorWorks) { works in
            posterShelf("由 \(works.director.name) 执导", items: works.items)
        }

        if prefs.showSimilar, !model.similar.isEmpty {
            posterShelf("推荐", items: model.similar).id("similar")
        }
    }

    private func posterShelf(_ title: String, items: [MediaItem]) -> some View {
        MediaShelf(title, items: items) { other in
            NavigationLink(value: other) {
                PosterCard(
                    title: other.name,
                    subtitle: other.productionYear.map(String.init),
                    imageURL: app.imageURL(for: other, kind: .primary, maxWidth: 400),
                    width: layout.posterWidth,
                    badges: PosterBadges(other)
                )
            }
            .buttonStyle(.velaCard)
            .itemContextMenu(other)
        }
    }
}

/// 播放按钮：深色模式延续白底差值进度条；浅色模式使用品牌蓝渐变与双色精准裁切进度，保证任何进度下文字都锐利通透。
private struct ProgressPlayLabel: View {
    let title: String
    let progress: Double?
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let fraction = min(max(progress ?? 1, 0), 1)
        if colorScheme == .dark {
            Label(title, systemImage: "play.fill")
                .font(.headline)
                .foregroundStyle(.white)
                .blendMode(.difference)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 15)
                .background {
                    GeometryReader { proxy in
                        ZStack(alignment: .leading) {
                            Color.white.opacity(0.14)
                            Color.white.frame(width: proxy.size.width * fraction)
                        }
                    }
                }
                .compositingGroup()
                .clipShape(.capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.28), lineWidth: 0.75))
                .shadow(color: .white.opacity(0.16), radius: 14, y: 4)
                .contentShape(.capsule)
                .accessibilityElement(children: .combine)
        } else {
            ZStack {
                Label(title, systemImage: "play.fill")
                    .font(.headline)
                    .foregroundStyle(VelaTheme.accentDeep)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 15)
                    .background(VelaTheme.accentDeep.opacity(0.12))

                Label(title, systemImage: "play.fill")
                    .font(.headline)
                    .foregroundStyle(.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 15)
                    .background(
                        LinearGradient(
                            colors: [VelaTheme.accentDeep, Color(red: 0x1E / 255, green: 0x7E / 255, blue: 0xE6 / 255)],
                            startPoint: .leading,
                            endPoint: .trailing
                        )
                    )
                    .mask {
                        GeometryReader { proxy in
                            Rectangle()
                                .frame(width: proxy.size.width * fraction)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
            }
            .clipShape(.capsule)
            .overlay(Capsule().strokeBorder(VelaTheme.accentDeep.opacity(0.24), lineWidth: 0.75))
            .shadow(color: VelaTheme.accentDeep.opacity(0.24), radius: 12, y: 4)
            .contentShape(.capsule)
            .accessibilityElement(children: .combine)
        }
    }
}

/// 季海报顶部的「41 集」标记（与 Android 一致）。
private struct EpisodeCountBadge: View {
    let count: Int?

    var body: some View {
        if let count, count > 0 {
            Text("\(count) 集")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.white)
                .padding(.horizontal, 10)
                .padding(.vertical, 4)
                .background(.black.opacity(0.55), in: .capsule)
                .padding(.top, 8)
        }
    }
}

/// 季页面路由。
struct SeasonRoute: Hashable {
    var series: MediaItem
    var season: MediaItem
}

// MARK: - 背景与头图

/// 整页背景：随外观模式自适应——
/// 全平台统一采用海报主色推出的柔和多段渐变，彻底避免在滚动内容背后常驻全屏 60–75pt 实时高斯模糊拖慢 120Hz 滚动帧率。
private struct DetailBackdrop: View {
    let posterURL: URL?
    @Environment(\.colorScheme) private var colorScheme
    @State private var darkTone: Color?
    @State private var lightTone: Color?

    var body: some View {
        ZStack {
            if colorScheme == .dark {
                Color.black
                if let darkTone {
                    LinearGradient(
                        stops: [
                            .init(color: darkTone, location: 0),
                            .init(color: darkTone.opacity(0.45), location: 0.42),
                            .init(color: .black, location: 1)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                    .transition(.opacity)
                }
            } else {
                Color.homeBackground
                if let lightTone {
                    LinearGradient(
                        stops: [
                            .init(color: lightTone.opacity(0.55), location: 0),
                            .init(color: lightTone.opacity(0.24), location: 0.40),
                            .init(color: Color.homeBackground, location: 0.85)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                    .transition(.opacity)
                }
            }
        }
        .ignoresSafeArea()
        .task(id: posterURL) {
            guard let posterURL, let image = await ImagePipeline.shared.image(for: posterURL) else { return }
            let dark = BackdropTone.darkTone(for: image).map { Color(hue: $0.hue, saturation: $0.saturation, brightness: $0.brightness) }
            let light = BackdropTone.lightTone(for: image).map { Color(hue: $0.hue, saturation: $0.saturation, brightness: $0.brightness) }
            withAnimation(.easeInOut(duration: 0.35)) {
                darkTone = dark
                lightTone = light
            }
        }
    }
}

private struct DetailHero: View {
    let item: MediaItem
    let client: MediaServerClient?
    let isCompact: Bool
    let details: ItemDetails?
    let selectedSource: MediaSourceInfo?
    let selectedAudioIndex: Int?
    /// 「详情页展示」：背景图（横版）或海报（竖版）。
    let style: LibraryPreferences.ArtworkStyle
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let isLight = colorScheme == .light
        // 固定尺寸占位决定布局，图片作为 overlay 填充，避免 scaledToFill 撑宽页面。
        Color.clear
            .frame(height: isCompact ? 480 : 560)
            .frame(maxWidth: .infinity)
            .overlay {
                ZStack {
                    DetailHeroArtwork(item: item, client: client, style: style, posterWidth: 1200, backdropWidth: 1920)
                        // iOS 下拉头图微缩放 + 上滚柔和视差，打破静态海报的僵硬感。
                        .visualEffect { content, proxy in
                            let minY = proxy.frame(in: .scrollView).minY
                            let stretch = max(0, minY)
                            let parallax = minY < 0 ? -minY * 0.16 : -stretch * 0.38
                            return content
                                .scaleEffect(1 + stretch / 380, anchor: .center)
                                .offset(y: parallax)
                        }
                    if isLight {
                        // 顶部轻雾确保深色剧照下浅色状态栏与导航栏按钮清晰可读。
                        LinearGradient(
                            stops: [
                                .init(color: Color.homeBackground.opacity(0.62), location: 0),
                                .init(color: Color.homeBackground.opacity(0.20), location: 0.14),
                                .init(color: .clear, location: 0.28)
                            ],
                            startPoint: .top,
                            endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                        // 底部柔光承托标题与标签，配合外层渐隐遮罩无缝融入海报氛围底色。
                        LinearGradient(
                            stops: [
                                .init(color: .clear, location: 0.30),
                                .init(color: Color.homeBackground.opacity(0.55), location: 0.62),
                                .init(color: Color.homeBackground.opacity(0.92), location: 0.86),
                                .init(color: Color.homeBackground, location: 1)
                            ],
                            startPoint: .top,
                            endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                    } else {
                        LinearGradient(
                            stops: [.init(color: .clear, location: 0.35), .init(color: .black.opacity(0.85), location: 1)],
                            startPoint: .top, endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                    }
                }
            }
            .clipped()
            .overlay(alignment: .bottom) { titleBlock.velaPageMargin().padding(.bottom, VelaTheme.Spacing.l) }
            .foregroundStyle(isLight ? Color.primary : Color.white)
    }

    private var titleBlock: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
            if let logo = client?.logoURL(for: item, maxWidth: 800) {
                CachedImage(url: logo, contentMode: .fit) { titleText }
                    .frame(maxWidth: isCompact ? 280 : 420, maxHeight: isCompact ? 110 : 150, alignment: .leading)
                    // 浅色模式下为片名 Logo（多为白色 PNG）补一层轻柔投影，深色模式零阴影开销。
                    .shadow(color: colorScheme == .light ? .black.opacity(0.32) : .clear, radius: colorScheme == .light ? 8 : 0, y: 2)
                    .accessibilityLabel(item.seriesName ?? item.name)
            } else {
                titleText
            }

            if let subtitle = episodeTitle {
                Text(subtitle).font(.headline)
            }

            metadata
            DetailMediaSpecBadges(source: selectedSource, selectedAudioIndex: selectedAudioIndex)
            DetailTagChips(item: item, details: details, scope: .genresOnly)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// 单集「S1:E1 - 标题」、季「第 1 季」（与 Android 一致）。
    private var episodeTitle: String? {
        switch item.kind {
        case .episode:
            guard let episode = item.indexNumber else { return item.name }
            let season = item.parentIndexNumber.map { "S\($0):" } ?? ""
            return "\(season)E\(episode) - \(item.name)"
        case .season:
            return item.name
        default:
            return nil
        }
    }

    private var titleText: some View {
        Text(item.seriesName ?? item.name)
            .font(.largeTitle.bold())
            .lineLimit(3)
    }

    private var metadata: some View {
        HStack(spacing: VelaTheme.Spacing.m) {
            if let score = item.communityRating {
                Label(score.formatted(.number.precision(.fractionLength(1))), systemImage: "star.fill")
                    .labelStyle(RatingLabelStyle())
            }
            if let date = item.premiereDate {
                Text(date.formatted(.dateTime.year().month().day()))
            } else if let year = item.productionYear {
                Text(String(year))
            }
            if let runtime = MediaFormat.runtime(item.runTimeTicks) { Text(runtime) }
            if let rating = item.officialRating {
                Text(rating)
                    .font(.caption.weight(.semibold))
                    .padding(.horizontal, 5)
                    .padding(.vertical, 1)
                    .overlay(RoundedRectangle(cornerRadius: 4).stroke(colorScheme == .light ? Color.primary.opacity(0.35) : Color.white.opacity(0.7)))
            }
            if item.kind == .series, let status = details?.seriesStatus {
                Text(status == "Ended" ? "已完结" : "连载中")
            }
        }
        .font(.subheadline)
        .foregroundStyle(colorScheme == .light ? Color.secondary : Color.white.opacity(0.9))
    }
}

private struct RatingLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 3) {
            configuration.icon.foregroundStyle(.orange)
            configuration.title
        }
    }
}

/// 默认显示 `collapsedLines` 行（4 行），点击弹簧展开 / 收起全部。
struct ExpandableText: View {
    let text: String
    var collapsedLines = 4
    @State private var expanded = false

    var body: some View {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        VStack(alignment: .leading, spacing: 4) {
            Text(trimmed)
                .font(.body)
                .foregroundStyle(.secondary)
                .lineLimit(expanded ? nil : collapsedLines)
            if trimmed.count > 90 {
                Text(expanded ? "收起" : "展开全文")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(VelaTheme.accent)
            }
        }
        .contentShape(.rect)
        .onTapGesture { withAnimation(VelaTheme.Motion.snappy) { expanded.toggle() } }
        .accessibilityHint(expanded ? "轻点收起" : "轻点展开全文")
    }
}

/// 详情页「更多」底部操作面板（对齐 Android `DetailOverflowSheet`）：
/// 顶部展示海报、片名与年份/集号，下方分组直出播放/投屏/预告片/下载与管理员元数据/删除动作。
private struct DetailOverflowSheet: View {
    let item: MediaItem
    let posterURL: URL?
    let canPlayFromBeginning: Bool
    let canDownload: Bool
    let hasTrailer: Bool
    let isAdmin: Bool
    let canIdentify: Bool
    let canEditSubtitles: Bool
    let canRefreshMetadata: Bool
    let isRefreshingMetadata: Bool
    let onPlayFromBeginning: () -> Void
    let onPlayTrailer: () -> Void
    let onDownload: () -> Void
    let onOpenMetadata: (MetadataDestination) -> Void
    let onRefreshMetadata: () -> Void
    let onDelete: () -> Void

    private var subtitle: String? {
        if item.kind == .episode {
            return item.episodeLabel
        }
        return item.productionYear.map(String.init)
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 14) {
                    RemoteArtwork(url: posterURL, placeholderSymbol: "film")
                        .frame(width: 54, height: 80)
                        .clipShape(.rect(cornerRadius: 10, style: .continuous))
                    VStack(alignment: .leading, spacing: 4) {
                        Text(item.kind == .episode ? (item.seriesName ?? item.name) : item.name)
                            .font(.headline)
                            .lineLimit(2)
                        if let subtitle {
                            Text(subtitle)
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                        }
                    }
                    Spacer(minLength: 0)
                }
                .padding(.bottom, 12)

                if canPlayFromBeginning {
                    actionRow(
                        title: "从头开始播放",
                        systemImage: "play.fill",
                        emphasized: true,
                        action: onPlayFromBeginning
                    )
                }

                #if os(iOS)
                DetailAirPlayActionRow()
                #endif

                if hasTrailer {
                    actionRow(title: "播放预告片", systemImage: "film", action: onPlayTrailer)
                }

                if canDownload {
                    actionRow(title: "下载", systemImage: "arrow.down.to.line", action: onDownload)
                }

                if isAdmin || canRefreshMetadata {
                    Divider()
                        .padding(.vertical, 6)
                }

                if isAdmin {
                    actionRow(title: "编辑元数据", systemImage: "pencil") { onOpenMetadata(.edit) }
                    actionRow(title: "编辑图片", systemImage: "photo.on.rectangle") { onOpenMetadata(.images) }
                    if canEditSubtitles {
                        actionRow(title: "修改字幕", systemImage: "captions.bubble") { onOpenMetadata(.subtitles) }
                    }
                    if canIdentify {
                        actionRow(title: "识别", systemImage: "magnifyingglass") { onOpenMetadata(.identify) }
                    }
                }

                if canRefreshMetadata {
                    actionRow(
                        title: item.kind == .series ? "刷新元数据（全部剧集）" : "刷新元数据",
                        systemImage: "arrow.clockwise",
                        disabled: isRefreshingMetadata,
                        action: onRefreshMetadata
                    )
                }

                if isAdmin {
                    actionRow(title: "删除", systemImage: "trash", destructive: true, action: onDelete)
                }
            }
            .padding(.horizontal, 20)
            .padding(.top, 22)
            .padding(.bottom, 28)
        }
    }

    private func actionRow(
        title: String,
        systemImage: String,
        emphasized: Bool = false,
        destructive: Bool = false,
        disabled: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            HStack(spacing: 14) {
                Image(systemName: systemImage)
                    .font(.body.weight(.medium))
                    .frame(width: 24)
                Text(title)
                    .font(.body.weight(emphasized ? .semibold : .regular))
                Spacer(minLength: 0)
            }
            .foregroundStyle(destructive ? Color.red : Color.primary)
            .padding(.horizontal, 14)
            .padding(.vertical, 13)
            .background(
                emphasized ? Color.primary.opacity(0.08) : Color.clear,
                in: .rect(cornerRadius: 14, style: .continuous)
            )
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .disabled(disabled)
        .opacity(disabled ? 0.45 : 1)
    }
}

#if os(iOS)
/// 详情「更多」弹窗内的 AirPlay 投屏行：复用系统 `AVRoutePickerView`，与普通操作行视觉对齐。
private struct DetailAirPlayActionRow: View {
    var body: some View {
        ZStack(alignment: .leading) {
            HStack(spacing: 14) {
                Image(systemName: "airplayvideo")
                    .font(.body.weight(.medium))
                    .frame(width: 24)
                Text("投屏")
                    .font(.body)
                Spacer(minLength: 0)
            }
            .foregroundStyle(.primary)
            .padding(.horizontal, 14)
            .padding(.vertical, 13)
            .allowsHitTesting(false)

            TransparentAirPlayTrigger()
                .frame(maxWidth: .infinity, minHeight: 46)
        }
    }
}

private struct TransparentAirPlayTrigger: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.prioritizesVideoDevices = true
        view.tintColor = .clear
        view.activeTintColor = .clear
        return view
    }

    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}
#endif

struct UnplayedBadge: View {
    let count: Int?

    var body: some View {
        if let count, count > 0 {
            Text("\(count)")
                .font(.caption.bold())
                .foregroundStyle(.white)
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                .background(VelaTheme.accentDeep, in: .capsule)
                .padding(6)
                .accessibilityLabel("\(count) 集未看")
        }
    }
}

