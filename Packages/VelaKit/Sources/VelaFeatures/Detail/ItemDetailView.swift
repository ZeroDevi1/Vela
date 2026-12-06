import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

/// 条目详情（电影 / 剧集 / 单集 / 季）。版式与 Android 版一致：模糊剧照铺底，Logo 与元数据左对齐，
/// 已看 / 收藏 / 更多放在导航栏（iOS 原生位置），下方按内容类型展示分区。
struct ItemDetailView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.playMedia) private var playMedia
    @Environment(\.isCompactLayout) private var isCompact
    /// 按本页实际宽度分档（侧边栏展开、分屏时比整窗窄）；写入环境供子视图使用。
    @State private var layout: VelaLayout = .compact
    @Environment(\.openURL) private var openURL
    @State private var model: DetailModel
    /// 当前账号是否为服务器管理员（决定是否显示「管理元数据」）。
    @State private var isAdmin = false
    @State private var showsMetadataManager = false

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
            DetailBackdrop(
                url: app.imageURL(for: item, kind: .backdrop, maxWidth: 800),
                posterURL: app.imageURL(for: item, kind: .primary, maxWidth: 200)
            )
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
        .sheet(isPresented: $showsMetadataManager) {
            MetadataManagerView(item: item, mediaSource: model.selectedSource) {
                guard let client else { return }
                model.reloadAfterMetadataChange(client: client)
            }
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

    /// iPhone / 窄分屏：头图下竖排播放源、播放按钮、简介。
    private var compactContent: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.xl) {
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
                Menu { moreMenuItems } label: {
                    Image(systemName: "ellipsis")
                        #if os(macOS)
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(.white)
                        .frame(width: moreSize, height: moreSize)
                        .background(Color.white.opacity(0.14), in: .circle)
                        .overlay(Circle().strokeBorder(.white.opacity(0.22), lineWidth: 0.6))
                        #else
                        .font(.title3)
                        .foregroundStyle(.primary)
                        .frame(width: moreSize, height: moreSize)
                        .glassEffect(.regular.interactive(), in: .circle)
                        #endif
                }
                .menuIndicator(.hidden)
                .buttonStyle(.velaPress)
                #if os(macOS)
                .help("更多")
                #endif
                .accessibilityLabel("更多")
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

            Menu("更多", systemImage: "ellipsis") { moreMenuItems }
        }
    }

    /// 「更多」菜单：从头播放、刷新元数据。
    @ViewBuilder
    private var moreMenuItems: some View {
        // 剧集页的目标是下一集：同样可以从头播放该集。
        if let target = playTarget, target.playedFraction != nil {
            Button("从头开始播放", systemImage: "arrow.counterclockwise") { playFromBeginning(target) }
        }
        if isAdmin {
            Button("管理元数据", systemImage: "slider.horizontal.3") { showsMetadataManager = true }
        }
        // 单集的元数据随剧集刷新：在剧集入口操作可一次更新全部季与单集。
        if item.kind != .episode {
            Button(item.kind == .series ? "刷新元数据（全部剧集）" : "刷新元数据", systemImage: "arrow.clockwise") {
                guard let client else { return }
                Task { await model.refreshMetadata(client: client) }
            }
            .disabled(model.isRefreshingMetadata)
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
/// - 深色模式：海报主色推出的深色调渐变 + 模糊剧照 + 暗化压层，营造影院沉浸感；
/// - 浅色模式：海报主色衍生的低饱和陶瓷浅色渐变 + 柔和漫射剧照光晕 + 清透白纱，既与整应用浅色统一，又保留每部作品独有的氛围色。
private struct DetailBackdrop: View {
    let url: URL?
    let posterURL: URL?
    @Environment(\.colorScheme) private var colorScheme
    @State private var darkTone: Color?
    @State private var lightTone: Color?

    var body: some View {
        ZStack {
            if colorScheme == .dark {
                Color.black
                #if os(macOS)
                // macOS 避免在滚动内容背后常驻全屏 60pt 实时高斯模糊，改用零开销海报主色深色渐变。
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
                #else
                if let darkTone {
                    LinearGradient(colors: [darkTone, .black], startPoint: .top, endPoint: .bottom)
                        .transition(.opacity)
                }
                RemoteArtwork(url: url, placeholderSymbol: "")
                    .blur(radius: 60)
                    .opacity(0.45)
                LinearGradient(colors: [.clear, .black.opacity(0.6)], startPoint: .top, endPoint: .bottom)
                #endif
            } else {
                Color.homeBackground
                #if os(macOS)
                // macOS 浅色模式保持桌面画布清透克制，仅在顶部保留一缕海报氛围色调，避免大面积灰雾显脏。
                if let lightTone {
                    LinearGradient(
                        stops: [
                            .init(color: lightTone.opacity(0.45), location: 0),
                            .init(color: Color.homeBackground, location: 0.42)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                    .transition(.opacity)
                }
                #else
                if let lightTone {
                    LinearGradient(
                        stops: [
                            .init(color: lightTone, location: 0),
                            .init(color: lightTone.opacity(0.55), location: 0.45),
                            .init(color: Color.homeBackground, location: 1)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                    .transition(.opacity)
                }
                RemoteArtwork(url: url, placeholderSymbol: "")
                    .blur(radius: 75)
                    .saturation(0.85)
                    .opacity(0.18)
                LinearGradient(
                    stops: [
                        .init(color: Color.homeBackground.opacity(0.25), location: 0),
                        .init(color: Color.homeBackground.opacity(0.76), location: 0.48),
                        .init(color: Color.homeBackground.opacity(0.95), location: 1)
                    ],
                    startPoint: .top,
                    endPoint: .bottom
                )
                #endif
            }
        }
        .ignoresSafeArea()
        .task(id: posterURL) {
            guard let posterURL, let image = await ImagePipeline.shared.image(for: posterURL) else { return }
            let dark = BackdropTone.darkTone(for: image).map { Color(hue: $0.hue, saturation: $0.saturation, brightness: $0.brightness) }
            let light = BackdropTone.lightTone(for: image).map { Color(hue: $0.hue, saturation: $0.saturation, brightness: $0.brightness) }
            withAnimation(.easeInOut(duration: 0.4)) {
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
                .mask {
                    LinearGradient(
                        stops: [
                            .init(color: .black, location: isLight ? 0.78 : 1),
                            .init(color: isLight ? .clear : .black, location: 1)
                        ],
                        startPoint: .top,
                        endPoint: .bottom
                    )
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
                    // 浅色模式下为片名 Logo（多为白色 PNG）补一层克制的双层柔影，保持清晰立体。
                    .shadow(color: .black.opacity(colorScheme == .light ? 0.36 : 0), radius: 10, y: 2)
                    .shadow(color: .black.opacity(colorScheme == .light ? 0.24 : 0), radius: 2, y: 1)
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

