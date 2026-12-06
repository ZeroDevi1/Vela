import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

// 宽屏（iPad / Mac，`VelaLayout.isWide`）详情页的分区。参考 Forward：剧照铺满首屏，左下 Logo + 元数据 + 简介，
// 右侧一列为播放按钮、图标操作与评分；剧集在页内直接列出当前季的大尺寸单集卡。iPhone 版式不使用这些视图。

// MARK: - 头图

/// 沉浸式头图：高度按可视高度的比例（`VelaLayout.heroHeightFraction`），右侧操作列由调用方提供。
struct WideDetailHero<Actions: View>: View {
    let item: MediaItem
    let client: MediaServerClient?
    let details: ItemDetails?
    let style: LibraryPreferences.ArtworkStyle
    @ViewBuilder let actions: Actions
    @Environment(\.velaLayout) private var layout
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        #if os(macOS)
        macHero
        #else
        iosWideHero
        #endif
    }

    #if os(macOS)
    /// macOS 沉浸影院头图：双色模式统一在画幅内采用柔和暗幕承托白色片名 Logo 与元数据，
    /// 与首页沉浸头图视觉语境完全一致，避免浅色模式下白雾把白色 Logo 洗灰；高度收敛至 410–540pt，
    /// 首屏下方直接露出剧集或播放资源。
    private var macHero: some View {
        Color.clear
            .containerRelativeFrame(.vertical) { height, _ in
                min(max(height * layout.heroHeightFraction, 410), 540)
            }
            .frame(maxWidth: .infinity)
            .overlay {
                ZStack {
                    DetailHeroArtwork(item: item, client: client, style: style, posterWidth: 1600, backdropWidth: 2560)
                    // 顶部轻压暗确保透明窗口工具栏、红绿灯与返回键在亮色剧照上依然清晰。
                    LinearGradient(
                        stops: [
                            .init(color: .black.opacity(0.36), location: 0),
                            .init(color: .clear, location: 0.24)
                        ],
                        startPoint: .top, endPoint: .bottom
                    )
                    .allowsHitTesting(false)
                    // 左侧 + 底部影院级暗幕，承托白色 Logo、元数据、简介与右侧操作区。
                    LinearGradient(
                        colors: [.black.opacity(0.52), .clear],
                        startPoint: .leading,
                        endPoint: .init(x: 0.62, y: 0.5)
                    )
                    .allowsHitTesting(false)
                    LinearGradient(
                        stops: [
                            .init(color: .clear, location: 0.28),
                            .init(color: .black.opacity(0.42), location: 0.60),
                            .init(color: .black.opacity(0.84), location: 1)
                        ],
                        startPoint: .top, endPoint: .bottom
                    )
                    .allowsHitTesting(false)
                }
                .clipped()
                // 剧照镜像延伸到 Mac 侧边栏玻璃下方，避免边栏背后出现空白断层。
                .backgroundExtensionEffect()
            }
            .overlay(alignment: .bottom) {
                HStack(alignment: .bottom, spacing: 36) {
                    macInfoColumn.frame(maxWidth: .infinity, alignment: .leading)
                    actions.frame(width: layout == .expanded ? 360 : 310)
                }
                .velaPageMargin()
                .padding(.bottom, VelaTheme.Spacing.xl)
                .environment(\.colorScheme, .dark)
            }
            .overlay(alignment: .bottom) {
                Rectangle()
                    .fill(.primary.opacity(0.10))
                    .frame(height: 0.5)
            }
            .foregroundStyle(.white)
    }

    private var macInfoColumn: some View {
        VStack(alignment: .leading, spacing: 10) {
            if let logo = client?.logoURL(for: item, maxWidth: 1000) {
                CachedImage(url: logo, contentMode: .fit) { macTitleText }
                    .frame(maxWidth: 420, maxHeight: 128, alignment: .bottomLeading)
                    .shadow(color: .black.opacity(0.45), radius: 10, y: 2)
                    .accessibilityLabel(item.seriesName ?? item.name)
            } else {
                macTitleText
            }
            if let subtitle = episodeTitle {
                Text(subtitle)
                    .font(.headline.weight(.semibold))
                    .foregroundStyle(.white)
                    .shadow(color: .black.opacity(0.4), radius: 3, y: 1)
            }
            Text(metadataLine)
                .font(.subheadline.weight(.medium))
                .foregroundStyle(.white.opacity(0.86))
                .lineLimit(1)
            if let overview = item.overview, !overview.isEmpty {
                ExpandableText(text: overview, collapsedLines: 2)
                    .font(.callout)
                    .foregroundStyle(.white.opacity(0.82))
                    .frame(maxWidth: 620, alignment: .leading)
            }
        }
    }

    private var macTitleText: some View {
        Text(item.seriesName ?? item.name)
            .font(.system(size: 38, weight: .bold))
            .lineLimit(2)
            .minimumScaleFactor(0.65)
            .shadow(color: .black.opacity(0.45), radius: 6, y: 2)
    }
    #endif

    private var iosWideHero: some View {
        let isLight = colorScheme == .light
        return Color.clear
            .containerRelativeFrame(.vertical) { height, _ in max(height * layout.heroHeightFraction, 420) }
            .frame(maxWidth: .infinity)
            .overlay {
                // 剧照向下丝滑融进页面氛围底色，头图与下方分区之间没有硬边。
                ZStack {
                    DetailHeroArtwork(item: item, client: client, style: style, posterWidth: 1600, backdropWidth: 2560)
                    if isLight {
                        // 顶部柔和雾层确保状态栏、窗口控制按钮与返回键在暗色剧照上依然清晰。
                        LinearGradient(
                            stops: [
                                .init(color: Color.homeBackground.opacity(0.45), location: 0),
                                .init(color: Color.homeBackground.opacity(0.12), location: 0.12),
                                .init(color: .clear, location: 0.22)
                            ],
                            startPoint: .top, endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                        LinearGradient(
                            stops: [
                                .init(color: .clear, location: 0.30),
                                .init(color: Color.homeBackground.opacity(0.50), location: 0.65),
                                .init(color: Color.homeBackground.opacity(0.92), location: 0.90),
                                .init(color: Color.homeBackground, location: 1)
                            ],
                            startPoint: .top, endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                        LinearGradient(colors: [Color.homeBackground.opacity(0.45), .clear], startPoint: .leading, endPoint: .center)
                            .allowsHitTesting(false)
                    } else {
                        // 底部压暗保证文字可读；左侧再加一层横向渐变，Logo 与简介落在亮背景上也清晰。
                        LinearGradient(
                            stops: [.init(color: .clear, location: 0.4), .init(color: .black.opacity(0.7), location: 1)],
                            startPoint: .top, endPoint: .bottom
                        )
                        .allowsHitTesting(false)
                        LinearGradient(colors: [.black.opacity(0.35), .clear], startPoint: .leading, endPoint: .center)
                            .allowsHitTesting(false)
                    }
                }
                .mask {
                    LinearGradient(
                        stops: [.init(color: .black, location: 0.72), .init(color: .clear, location: 1)],
                        startPoint: .top, endPoint: .bottom
                    )
                }
                .clipped()
                // 剧照镜像延伸到安全区外（iPad 停靠的侧边栏、Mac 侧边栏下），玻璃面板下仍是画面而不是空白（HIG Sidebars）。
                .backgroundExtensionEffect()
            }
            .overlay(alignment: .bottom) {
                HStack(alignment: .bottom, spacing: 48) {
                    infoColumn.frame(maxWidth: .infinity, alignment: .leading)
                    actions.frame(width: layout == .expanded ? 460 : 340)
                }
                .velaPageMargin()
                .padding(.bottom, VelaTheme.Spacing.xl)
            }
            .foregroundStyle(isLight ? Color.primary : Color.white)
    }

    private var infoColumn: some View {
        let isLight = colorScheme == .light
        return VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
            if let logo = client?.logoURL(for: item, maxWidth: 1000) {
                CachedImage(url: logo, contentMode: .fit) { titleText }
                    .frame(maxWidth: 520, maxHeight: 180, alignment: .bottomLeading)
                    .shadow(color: .black.opacity(isLight ? 0.36 : 0), radius: 12, y: 2)
                    .shadow(color: .black.opacity(isLight ? 0.24 : 0), radius: 2, y: 1)
                    .accessibilityLabel(item.seriesName ?? item.name)
            } else {
                titleText
            }
            if let subtitle = episodeTitle {
                Text(subtitle).font(.title3.weight(.semibold))
            }
            Text(metadataLine)
                .font(.title3.weight(.medium))
                .foregroundStyle(isLight ? Color.secondary : Color.white.opacity(0.92))
                .lineLimit(1)
            if let overview = item.overview, !overview.isEmpty {
                ExpandableText(text: overview, collapsedLines: 2)
                    .foregroundStyle(isLight ? Color.secondary : Color.white.opacity(0.85))
            }
        }
    }

    private var titleText: some View {
        Text(item.seriesName ?? item.name)
            .font(.system(size: 52, weight: .bold))
            .lineLimit(2)
            .minimumScaleFactor(0.6)
    }

    private var episodeTitle: String? {
        switch item.kind {
        case .episode:
            guard let episode = item.indexNumber else { return item.name }
            return [item.parentIndexNumber.map { "第 \($0) 季" }, "第 \(episode) 集", item.name].compactMap { $0 }.joined(separator: " · ")
        case .season:
            return item.name
        default:
            return nil
        }
    }

    /// 「2026-10-04 · 剧情, 家庭 · 46 分钟 · 连载中」。
    private var metadataLine: String {
        var parts: [String] = []
        if let date = item.premiereDate {
            parts.append(date.formatted(.iso8601.year().month().day()))
        } else if let year = item.productionYear {
            parts.append(String(year))
        }
        if item.kind != .episode, !item.genres.isEmpty {
            parts.append(item.genres.prefix(4).joined(separator: ", "))
        }
        if let runtime = MediaFormat.runtime(item.runTimeTicks) { parts.append(runtime) }
        if item.kind == .series, let status = details?.seriesStatus {
            parts.append(status == "Ended" ? "已完结" : "连载中")
        }
        return parts.joined(separator: " · ")
    }
}

/// 宽屏头图右侧的主播放按钮：
/// - macOS：46pt 桌面比例纯白高对比主按钮 + 底边内嵌细进度条，任何续播进度下文字都不被进度线腰斩；
/// - iPad：延续深色白底差值 / 浅色品牌蓝双色裁切风格。
struct WidePlayButtonLabel: View {
    let title: String
    let subtitle: String?
    let progress: Double?
    @Environment(\.colorScheme) private var colorScheme
    #if os(macOS)
    @State private var hovering = false
    #endif

    var body: some View {
        #if os(macOS)
        macBody
        #else
        iosBody
        #endif
    }

    #if os(macOS)
    private var macBody: some View {
        let clampedProgress = progress.map { min(max($0, 0), 1) }
        return ZStack(alignment: .bottom) {
            HStack(spacing: 10) {
                Image(systemName: "play.fill")
                    .font(.system(size: 15, weight: .bold))
                VStack(alignment: .leading, spacing: 1) {
                    Text(title)
                        .font(.system(size: 14, weight: .semibold))
                        .lineLimit(1)
                    if let subtitle {
                        Text(subtitle)
                            .font(.caption.monospacedDigit())
                            .opacity(0.68)
                            .lineLimit(1)
                    }
                }
                Spacer(minLength: 0)
                if let clampedProgress {
                    Text("\(Int((clampedProgress * 100).rounded()))%")
                        .font(.caption2.weight(.semibold).monospacedDigit())
                        .opacity(0.55)
                }
            }
            .foregroundStyle(Color.black.opacity(0.92))
            .padding(.horizontal, 16)
            .frame(maxWidth: .infinity)
            .frame(height: 46)
            .background(Color.white.opacity(hovering ? 1.0 : 0.94))

            if let clampedProgress {
                GeometryReader { proxy in
                    ZStack(alignment: .leading) {
                        Rectangle().fill(Color.black.opacity(0.10))
                        Rectangle()
                            .fill(
                                LinearGradient(
                                    colors: [VelaTheme.accentDeep, Color(red: 0x1E / 255, green: 0x7E / 255, blue: 0xE6 / 255)],
                                    startPoint: .leading,
                                    endPoint: .trailing
                                )
                            )
                            .frame(width: max(8, proxy.size.width * clampedProgress))
                    }
                }
                .frame(height: 3.5)
            }
        }
        .clipShape(.rect(cornerRadius: 12, style: .continuous))
        .shadow(color: .black.opacity(hovering ? 0.34 : 0.24), radius: hovering ? 14 : 10, y: 4)
        .contentShape(.rect(cornerRadius: 12, style: .continuous))
        .onHover { hovering = $0 }
        .animation(.snappy(duration: 0.16), value: hovering)
        .accessibilityElement(children: .combine)
    }
    #endif

    private var iosBody: some View {
        let fraction = min(max(progress ?? 1, 0), 1)
        return Group {
            if colorScheme == .dark {
                labelContent
                    .foregroundStyle(.white)
                    .blendMode(.difference)
                    .frame(maxWidth: .infinity)
                    .frame(height: 64)
                    .background {
                        GeometryReader { proxy in
                            ZStack(alignment: .leading) {
                                Color.white.opacity(0.18)
                                Color.white.frame(width: proxy.size.width * fraction)
                            }
                        }
                    }
                    .compositingGroup()
                    .clipShape(.rect(cornerRadius: 18, style: .continuous))
                    .overlay(
                        RoundedRectangle(cornerRadius: 18, style: .continuous)
                            .strokeBorder(.white.opacity(0.28), lineWidth: 0.75)
                    )
                    .shadow(color: .white.opacity(0.14), radius: 14, y: 4)
                    .contentShape(.rect(cornerRadius: 18, style: .continuous))
                    .accessibilityElement(children: .combine)
            } else {
                ZStack {
                    labelContent
                        .foregroundStyle(VelaTheme.accentDeep)
                        .frame(maxWidth: .infinity)
                        .frame(height: 64)
                        .background(VelaTheme.accentDeep.opacity(0.12))

                    labelContent
                        .foregroundStyle(.white)
                        .frame(maxWidth: .infinity)
                        .frame(height: 64)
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
                .clipShape(.rect(cornerRadius: 18, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 18, style: .continuous)
                        .strokeBorder(VelaTheme.accentDeep.opacity(0.24), lineWidth: 0.75)
                )
                .shadow(color: VelaTheme.accentDeep.opacity(0.24), radius: 14, y: 5)
                .contentShape(.rect(cornerRadius: 18, style: .continuous))
                .accessibilityElement(children: .combine)
            }
        }
    }

    private var labelContent: some View {
        HStack(spacing: VelaTheme.Spacing.m) {
            Image(systemName: "play.fill").font(.title2)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.headline)
                if let subtitle {
                    Text(subtitle).font(.subheadline).opacity(0.8)
                }
            }
        }
    }
}

/// 评分行：社区评分 + 分级。
struct WideRatingRow: View {
    let item: MediaItem
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        HStack(spacing: VelaTheme.Spacing.m) {
            if let score = item.communityRating {
                Label(score.formatted(.number.precision(.fractionLength(1))), systemImage: "star.fill")
                    .labelStyle(.titleAndIcon)
                    .symbolRenderingMode(.multicolor)
            }
            if let rating = item.officialRating {
                Text(rating)
                    .font(.caption.weight(.semibold))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .overlay(RoundedRectangle(cornerRadius: 4).stroke(colorScheme == .light ? Color.primary.opacity(0.35) : Color.white.opacity(0.7)))
            }
        }
        .font(.headline)
    }
}

// MARK: - 季与单集

/// 页内的季与单集：季标题即下拉菜单；单集为 16:9 大卡横滑，超过 30 集按区间分段，右侧「→|」跳到最新一集。
struct SeasonEpisodesSection: View {
    @Bindable var model: DetailModel
    let client: MediaServerClient?
    @Environment(AppModel.self) private var app
    @Environment(\.playMedia) private var playMedia
    @Environment(\.velaLayout) private var layout
    @State private var rangeIndex = 0
    @State private var scrollTarget: String?
    @State private var showsSeasonDownload = false

    private static var pageSize: Int { EpisodePaging.pageSize }
    private static let cardSpacing: CGFloat = 20

    var body: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
            HStack {
                seasonMenu
                Spacer()
                if model.selectedSeasonID != nil {
                    Button("下载本季", systemImage: "arrow.down.circle") { showsSeasonDownload = true }
                        .labelStyle(.iconOnly)
                        .buttonStyle(.bordered)
                        .buttonBorderShape(.circle)
                }
            }
            .velaPageMargin()
            .sheet(isPresented: $showsSeasonDownload) {
                SeasonDownloadSheet(
                    seriesID: model.item.id, seasonID: model.selectedSeasonID,
                    title: "下载 \(selectedSeason?.name ?? model.item.name)", serverID: model.item.serverID
                )
            }
            switch model.seasonEpisodes {
            case .loaded(let episodes):
                if episodes.isEmpty {
                    Text("本季暂无单集").foregroundStyle(.secondary).velaPageMargin()
                } else {
                    // 区间胶囊放在单集上方：长篇剧集先选区间再横滑，比在卡片下方更容易发现。
                    if episodes.count > Self.pageSize {
                        rangeBar(episodes)
                    }
                    episodeRow(episodes)
                }
            case .failed(let message):
                Label(message, systemImage: "exclamationmark.triangle").font(.footnote).foregroundStyle(.secondary).velaPageMargin()
            default:
                ProgressView().frame(maxWidth: .infinity, minHeight: 200)
            }
        }
        .task(id: model.selectedSeasonID) {
            guard let client, model.selectedSeasonID != nil else { return }
            await model.loadSeasonEpisodes(client: client)
            if let episodes = model.seasonEpisodes.value { focus(initialEpisode(in: episodes), in: episodes) }
        }
    }

    private var selectedSeason: MediaItem? {
        model.seasons.first { $0.id == model.selectedSeasonID }
    }

    @ViewBuilder
    private var seasonMenu: some View {
        if model.seasons.count > 1 {
            Menu {
                ForEach(model.seasons) { season in
                    Toggle(isOn: Binding(
                        get: { model.selectedSeasonID == season.id },
                        set: { if $0 { model.selectedSeasonID = season.id } }
                    )) { Text(season.name) }
                }
            } label: {
                HStack(spacing: 6) {
                    Text(selectedSeason?.name ?? "选择季")
                    Image(systemName: "chevron.down").font(.subheadline.weight(.bold))
                }
                .font(.title2.weight(.bold))
                .contentShape(.rect)
            }
            .menuIndicator(.hidden)
            .buttonStyle(.plain)
            .accessibilityLabel("选择季")
        } else {
            Text(selectedSeason?.name ?? "剧集").font(.title2.weight(.bold))
        }
    }

    private func episodeRow(_ episodes: [MediaItem]) -> some View {
        let page = episodes[pageRange(rangeIndex, total: episodes.count)]
        return ScrollView(.horizontal) {
            LazyHStack(alignment: .top, spacing: Self.cardSpacing) {
                ForEach(page) { episode in
                    NavigationLink(value: episode) {
                        WideEpisodeCard(
                            episode: episode,
                            imageURL: app.imageURL(for: episode, kind: .primary, maxWidth: 720),
                            isCurrent: episode.id == model.nextUp?.id
                        )
                    }
                    .buttonStyle(.plain)
                    .itemContextMenu(episode)
                    .containerRelativeFrame(.horizontal, count: layout.visibleEpisodeCards, spacing: Self.cardSpacing)
                    .id(episode.id)
                }
            }
            .scrollTargetLayout()
        }
        .contentMargins(.horizontal, layout.pageMargin, for: .scrollContent)
        .velaHideHorizontalScrollIndicators()
        .scrollTargetBehavior(.viewAligned)
        .scrollPosition(id: $scrollTarget, anchor: .leading)
        // 不用 `ScrollPosition` 版的翻页：`scrollTo(id:)` 在卡片布局前调用会被丢弃，进入页面时定位不到下一集。
        .velaHorizontalPaging(ids: page.map(\.id), position: $scrollTarget, pageSize: layout.visibleEpisodeCards)
    }

    private func rangeBar(_ episodes: [MediaItem]) -> some View {
        EpisodeRangeBar(episodes: episodes, selected: rangeIndex) { index in
            rangeIndex = index
            scrollTarget = episodes[pageRange(index, total: episodes.count)].first?.id
        } trailing: {
            Button("跳到最新一集", systemImage: "arrow.right.to.line") {
                focus(latestEpisode(in: episodes), in: episodes)
            }
            .labelStyle(.iconOnly)
            .font(.title3)
            .buttonStyle(.plain)
        }
    }

    /// 初始定位：下一集在本季时定位到它，否则第一个未看完的单集。
    private func initialEpisode(in episodes: [MediaItem]) -> MediaItem? {
        if let next = model.nextUp, let match = episodes.first(where: { $0.id == next.id }) { return match }
        return episodes.first { !$0.isPlayed } ?? episodes.first
    }

    /// 最新一集：已播出（首播日期不晚于今天）的最后一集；没有日期信息时取最后一集。
    private func latestEpisode(in episodes: [MediaItem]) -> MediaItem? {
        let now = Date()
        return episodes.last { ($0.premiereDate ?? .distantPast) <= now } ?? episodes.last
    }

    private func focus(_ episode: MediaItem?, in episodes: [MediaItem]) {
        guard let episode, let index = episodes.firstIndex(where: { $0.id == episode.id }) else { return }
        rangeIndex = index / Self.pageSize
        // 等新区间的卡片布局完成后再滚动，否则目标 id 尚不存在。
        Task { @MainActor in scrollTarget = episode.id }
    }

    private func pageRange(_ index: Int, total: Int) -> Range<Int> {
        EpisodePaging.range(index, total: total)
    }
}

/// 16:9 单集卡：缩略图（进度条、已看标记，当前集描边）+ 日期、「第 N 集 · 时长」、标题、两行简介。
private struct WideEpisodeCard: View {
    let episode: MediaItem
    let imageURL: URL?
    let isCurrent: Bool
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            RemoteArtwork(url: imageURL, placeholderSymbol: "play.rectangle")
                .aspectRatio(16 / 9, contentMode: .fit)
                .overlay(alignment: .bottom) {
                    if let fraction = episode.playedFraction {
                        GeometryReader { proxy in
                            Rectangle().fill(VelaTheme.accent).frame(width: proxy.size.width * fraction, height: 4)
                                .frame(maxHeight: .infinity, alignment: .bottom)
                        }
                    }
                }
                .clipShape(.rect(cornerRadius: VelaTheme.Radius.card))
                .overlay {
                    if isCurrent {
                        RoundedRectangle(cornerRadius: VelaTheme.Radius.card)
                            .stroke(colorScheme == .light ? VelaTheme.accent : Color.white, lineWidth: 3)
                    }
                }
                .overlay(alignment: .topTrailing) { PlayedMark(played: episode.isPlayed) }
                .velaCardHover()
                .padding(.bottom, 6)
            if let date = episode.premiereDate {
                Text(date.formatted(.iso8601.year().month().day()))
                    .font(.subheadline).foregroundStyle(.secondary)
            }
            Text([episode.indexNumber.map { "第 \($0) 集" }, MediaFormat.runtime(episode.runTimeTicks)].compactMap { $0 }.joined(separator: " · "))
                .font(.subheadline).foregroundStyle(.secondary)
            Text(episode.name).font(.title3.weight(.semibold)).lineLimit(1)
            if let overview = episode.overview, !overview.isEmpty {
                Text(overview).font(.subheadline).foregroundStyle(.secondary).lineLimit(2, reservesSpace: true)
            }
        }
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }
}

// MARK: - 团队

/// 圆形头像的演职人员（导演、编剧排在演员前，与 Forward 一致）；无头像时显示姓名首字。
struct WideCastShelf: View {
    let people: [ItemDetails.Person]
    let client: MediaServerClient?
    let serverID: String

    private var ordered: [ItemDetails.Person] {
        let rank: (ItemDetails.Person) -> Int = { person in
            switch person.type {
            case "Director": 0
            case "Writer": 1
            default: 2
            }
        }
        return Array(people.enumerated().sorted { (rank($0.element), $0.offset) < (rank($1.element), $1.offset) }.map(\.element).prefix(40))
    }

    var body: some View {
        if !people.isEmpty {
            VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
                Text("演职人员").font(.title2.weight(.bold)).velaPageMargin()
                ScrollView(.horizontal) {
                    LazyHStack(alignment: .top, spacing: VelaTheme.Spacing.l) {
                        ForEach(ordered) { person in
                            NavigationLink(value: PersonRoute(serverID: serverID, person: person)) {
                                PersonAvatar(person: person, url: client?.personImageURL(person, maxWidth: 300))
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .velaPageMargin()
                }
                .velaHideHorizontalScrollIndicators()
                .velaHorizontalPaging()
            }
        }
    }
}

private struct PersonAvatar: View {
    let person: ItemDetails.Person
    let url: URL?

    private let diameter: CGFloat = 120

    var body: some View {
        VStack(spacing: 4) {
            CachedImage(url: url) {
                ZStack {
                    Circle().fill(.primary.opacity(0.06))
                    Text(person.name.prefix(1)).font(.largeTitle).foregroundStyle(.secondary)
                }
            }
            .frame(width: diameter, height: diameter)
            .clipShape(.circle)
            .overlay(Circle().stroke(.primary.opacity(0.12)))
            Text(person.name).font(.subheadline.weight(.medium)).lineLimit(1)
            Text(person.role.flatMap { $0.isEmpty ? nil : $0 } ?? CastShelf.typeName(person.type))
                .font(.caption).foregroundStyle(.secondary).lineLimit(1)
        }
        .frame(width: diameter + 16)
        .accessibilityElement(children: .combine)
        .contentShape(.rect)
    }
}

// MARK: - 媒体信息

/// 可折叠的媒体信息：视频 / 音频 / 字幕三列卡片，键值两列对齐；底部为入库时间。
struct WideMediaInfoSection: View {
    let details: ItemDetails
    let source: MediaSourceInfo
    @State private var expanded = Self.initiallyExpanded

    /// 默认折叠；Debug 构建以 `VELA_DEBUG_DETAIL_ANCHOR=media` 启动时展开，便于截图验收。
    private static var initiallyExpanded: Bool {
        #if DEBUG
        ProcessInfo.processInfo.environment["VELA_DEBUG_DETAIL_ANCHOR"] == "media"
        #else
        false
        #endif
    }

    var body: some View {
        VStack(spacing: VelaTheme.Spacing.l) {
            Button {
                withAnimation(.snappy) { expanded.toggle() }
            } label: {
                Label(expanded ? "收起媒体信息" : "展开媒体信息", systemImage: expanded ? "chevron.up.circle" : "chevron.down.circle")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .contentShape(.rect)
            }
            .buttonStyle(.plain)

            if expanded {
                VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
                    Text(summary).font(.subheadline).foregroundStyle(.secondary).textSelection(.enabled)
                    HStack(alignment: .top, spacing: VelaTheme.Spacing.l) {
                        ForEach(["Video", "Audio", "Subtitle"], id: \.self) { type in
                            let streams = source.mediaStreams.filter { $0.type == type }
                            if !streams.isEmpty {
                                column(streams)
                            }
                        }
                    }
                    if let added = details.dateCreated {
                        Text("入库时间  " + added.formatted(date: .long, time: .shortened))
                            .font(.subheadline).foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity)
                    }
                }
                .transition(.opacity)
            }
        }
        .velaPageMargin()
    }

    /// 文件路径、容器、大小、码率。
    private var summary: String {
        [
            source.path ?? details.path,
            [source.container?.uppercased(), MediaFormat.size(source.size), MediaFormat.bitrate(source.bitrate)]
                .compactMap { $0 }.joined(separator: "  ")
        ].compactMap { $0 }.joined(separator: "\n")
    }

    private func column(_ streams: [MediaStreamInfo]) -> some View {
        let header = StreamCard(stream: streams[0])
        return VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
            Label(header.title, systemImage: header.symbol).font(.title3.weight(.semibold))
            ForEach(Array(streams.enumerated()), id: \.element.index) { offset, stream in
                if offset > 0 { Divider() }
                Grid(alignment: .leading, horizontalSpacing: VelaTheme.Spacing.l, verticalSpacing: 6) {
                    ForEach(StreamCard(stream: stream).rows, id: \.0) { key, value in
                        GridRow {
                            Text(key).foregroundStyle(.secondary)
                            Text(value).lineLimit(2)
                        }
                    }
                }
                .font(.subheadline)
            }
        }
        .padding(VelaTheme.Spacing.l)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .background(.regularMaterial, in: .rect(cornerRadius: VelaTheme.Radius.panel, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: VelaTheme.Radius.panel, style: .continuous)
                .strokeBorder(.primary.opacity(0.10), lineWidth: 0.6)
        )
    }
}

// MARK: - 播放资源

/// 宽屏的播放资源区（参考 Forward）：版本按清晰度分组为胶囊，每个版本一张资源卡（动态范围、大小、码率、来源服务器），
/// 右侧「线路」切换服务器线路（多条线路时显示），下方选择音轨与字幕。选择结果随播放请求传给播放器，与 iPhone 版一致。
struct WideSourceSection: View {
    @Bindable var model: DetailModel
    @Environment(AppModel.self) private var app
    @Environment(\.colorScheme) private var colorScheme
    @State private var selectedGroup: String?

    /// 清晰度分组：4K / 1080p / 720p …，无法识别分辨率的归入「其他」；保持版本原有顺序。
    private var groups: [(name: String, options: [DetailModel.SourceOption])] {
        var result: [(name: String, options: [DetailModel.SourceOption])] = []
        for option in model.sourceOptions {
            let name = MediaFormat.resolution(option.source.videoStream) ?? "其他"
            if let index = result.firstIndex(where: { $0.name == name }) {
                result[index].options.append(option)
            } else {
                result.append((name, [option]))
            }
        }
        return result
    }

    /// 当前显示的分组：用户点选的分组，否则为已选版本所在的分组。
    private var currentGroup: String? {
        selectedGroup ?? groups.first { group in group.options.contains { $0.id == model.selectedSource?.id } }?.name
    }

    var body: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
            HStack(spacing: VelaTheme.Spacing.m) {
                #if os(macOS)
                Text("播放资源").font(.title3.weight(.bold))
                #else
                Text("播放资源").font(.title2.weight(.bold))
                #endif
                if groups.count > 1 {
                    ForEach(groups, id: \.name) { group in
                        let isSelected = group.name == currentGroup
                        Button { selectedGroup = group.name } label: {
                            Text(group.name)
                                #if os(macOS)
                                .font(.subheadline.weight(.semibold))
                                .padding(.horizontal, 14)
                                .padding(.vertical, 5)
                                #else
                                .font(.headline)
                                .padding(.horizontal, 20)
                                .padding(.vertical, 8)
                                #endif
                                .background(
                                    isSelected
                                        ? (colorScheme == .light ? VelaTheme.accent : Color.white.opacity(0.2))
                                        : Color.primary.opacity(0.06),
                                    in: .capsule
                                )
                                .foregroundStyle(
                                    isSelected
                                        ? (colorScheme == .light ? Color.white : Color.primary)
                                        : Color.secondary
                                )
                                .contentShape(.capsule)
                        }
                        .buttonStyle(.plain)
                    }
                }
                Spacer(minLength: 0)
                #if os(macOS)
                if let source = model.selectedSource {
                    HStack(spacing: VelaTheme.Spacing.s) {
                        if !source.audioStreams.isEmpty {
                            trackMenu(icon: "music.note") {
                                TrackSelectionMenu(title: "音轨", streams: source.audioStreams, selection: $model.selectedAudioIndex)
                            }
                        }
                        if !source.subtitleStreams.isEmpty {
                            trackMenu(icon: "captions.bubble") {
                                TrackSelectionMenu(title: "字幕", streams: source.subtitleStreams, selection: $model.selectedSubtitleIndex, offValue: -1)
                            }
                        }
                    }
                }
                #endif
                lineMenu
            }
            .velaPageMargin()

            ScrollView(.horizontal) {
                HStack(spacing: VelaTheme.Spacing.m) {
                    ForEach(groups.first { $0.name == currentGroup }?.options ?? []) { option in
                        Button { select(option.id) } label: {
                            SourceCard(option: option, serverName: serverName(option.item.serverID), isSelected: option.id == model.selectedSource?.id)
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.vertical, 2)
                .velaPageMargin()
            }
            .velaHideHorizontalScrollIndicators()

            #if !os(macOS)
            if let source = model.selectedSource {
                HStack(spacing: VelaTheme.Spacing.xl) {
                    if !source.audioStreams.isEmpty {
                        trackMenu(icon: "music.note") {
                            TrackSelectionMenu(title: "音轨", streams: source.audioStreams, selection: $model.selectedAudioIndex)
                        }
                    }
                    if !source.subtitleStreams.isEmpty {
                        trackMenu(icon: "captions.bubble") {
                            TrackSelectionMenu(title: "字幕", streams: source.subtitleStreams, selection: $model.selectedSubtitleIndex, offValue: -1)
                        }
                    }
                }
                .velaPageMargin()
            }
            #endif
        }
    }

    private func trackMenu<Content: View>(icon: String, @ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 6) {
            Image(systemName: icon)
                .font(.caption.weight(.medium))
                .foregroundStyle(.secondary)
            content()
                #if os(macOS)
                .font(.subheadline)
                #endif
        }
        #if os(macOS)
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        .background(Color.primary.opacity(0.05), in: .capsule)
        .overlay(Capsule().strokeBorder(.primary.opacity(0.10), lineWidth: 0.6))
        #else
        .padding(.horizontal, VelaTheme.Spacing.m)
        .padding(.vertical, 8)
        .background(.regularMaterial, in: .rect(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(.primary.opacity(0.10), lineWidth: 0.6)
        )
        #endif
    }

    /// 「线路」：当前条目所在服务器有多条线路时可手动切换（与首页顶栏的线路菜单相同）。
    @ViewBuilder
    private var lineMenu: some View {
        if let server = app.servers.servers.first(where: { $0.id == model.item.serverID }), server.lines.count > 1 {
            Menu {
                Picker("线路", selection: Binding(
                    get: { server.activeLine.id },
                    set: { app.lineRouter.switchManually(serverID: server.id, lineID: $0) }
                )) {
                    ForEach(server.lines) { Text(LineRouting.displayName(of: $0)).tag($0.id) }
                }
            } label: {
                #if os(macOS)
                HStack(spacing: 4) {
                    Image(systemName: "bolt.fill")
                        .font(.caption2.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Text("线路")
                        .font(.subheadline.weight(.medium))
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 5)
                .background(Color.primary.opacity(0.05), in: .capsule)
                .overlay(Capsule().strokeBorder(.primary.opacity(0.10), lineWidth: 0.6))
                .contentShape(.capsule)
                #else
                Text("线路")
                    .font(.headline)
                    .padding(.horizontal, 22)
                    .padding(.vertical, 8)
                    .background(.regularMaterial, in: .capsule)
                    .overlay(Capsule().strokeBorder(.primary.opacity(0.14), lineWidth: 0.6))
                    .contentShape(.capsule)
                #endif
            }
            .menuIndicator(.hidden)
            .buttonStyle(.plain)
        }
    }

    private func serverName(_ serverID: String) -> String? {
        app.servers.servers.first { $0.id == serverID }?.displayName
    }

    private func select(_ id: String) {
        guard id != model.selectedSourceID else { return }
        model.selectedSourceID = id
        model.resetSelections()
    }
}

/// 资源卡：标题为动态范围（无标记时为分辨率 + 编码），下面是大小、码率、来源服务器；
/// macOS 采用紧凑桌面卡片比例与细腻材质边框，避免厚重描边在浅色画布上显得突兀。
private struct SourceCard: View {
    let option: DetailModel.SourceOption
    let serverName: String?
    let isSelected: Bool
    @Environment(\.colorScheme) private var colorScheme
    #if os(macOS)
    @State private var hovering = false
    #endif

    private var title: String {
        let video = option.source.videoStream
        if let video, let range = PlayerSession.dynamicRangeLabel(for: video), range != "SDR" { return range }
        return [MediaFormat.resolution(video), video?.codec?.uppercased()].compactMap { $0 }.joined(separator: " ")
            .nonEmpty ?? (option.source.name ?? "默认版本")
    }

    var body: some View {
        #if os(macOS)
        macCard
        #else
        iosCard
        #endif
    }

    #if os(macOS)
    private var macCard: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .center, spacing: 8) {
                Text(title)
                    .font(.headline.weight(.semibold))
                    .lineLimit(1)
                Spacer(minLength: 4)
                Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                    .font(.callout)
                    .foregroundStyle(isSelected ? VelaTheme.accent : Color.secondary.opacity(0.6))
            }

            HStack(spacing: 12) {
                if let size = MediaFormat.size(option.source.size) {
                    Label(size, systemImage: "internaldrive")
                }
                if let bitrate = MediaFormat.bitrate(option.source.bitrate) {
                    Label(bitrate, systemImage: "speedometer")
                }
            }
            .font(.caption.weight(.medium).monospacedDigit())
            .foregroundStyle(.secondary)

            if let serverName {
                Label(serverName, systemImage: "server.rack")
                    .font(.caption)
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .frame(width: 244, alignment: .leading)
        .background {
            let baseFill = colorScheme == .light
                ? Color(nsColor: .controlBackgroundColor)
                : Color.white.opacity(0.06)
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(baseFill)
                .overlay {
                    if isSelected {
                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                            .fill(VelaTheme.accent.opacity(colorScheme == .light ? 0.07 : 0.14))
                    } else if hovering {
                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                            .fill(Color.primary.opacity(0.03))
                    }
                }
        }
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(
                    isSelected
                        ? VelaTheme.accent.opacity(colorScheme == .light ? 0.85 : 0.9)
                        : Color.primary.opacity(hovering ? 0.18 : 0.09),
                    lineWidth: isSelected ? 1.4 : 0.75
                )
        )
        .shadow(color: .black.opacity(colorScheme == .light ? (hovering ? 0.08 : 0.04) : 0), radius: hovering ? 8 : 4, y: 2)
        .contentShape(.rect(cornerRadius: 12, style: .continuous))
        .onHover { hovering = $0 }
        .animation(.snappy(duration: 0.16), value: hovering)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
    #endif

    private var iosCard: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
            Text(title).font(.title3.weight(.bold)).lineLimit(1)
            HStack(spacing: VelaTheme.Spacing.m) {
                if let size = MediaFormat.size(option.source.size) {
                    Label(size, systemImage: "internaldrive")
                }
                if let bitrate = MediaFormat.bitrate(option.source.bitrate) {
                    Label(bitrate, systemImage: "speedometer")
                }
            }
            .font(.subheadline.weight(.medium))
            HStack {
                if let serverName {
                    Label(serverName, systemImage: "server.rack").font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: VelaTheme.Spacing.s)
                Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                    .font(.title3)
                    .foregroundStyle(isSelected ? VelaTheme.accent : Color.secondary)
            }
        }
        .padding(VelaTheme.Spacing.l)
        .frame(width: 300, alignment: .leading)
        .background(.regularMaterial, in: .rect(cornerRadius: VelaTheme.Radius.panel, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: VelaTheme.Radius.panel, style: .continuous)
                .strokeBorder(
                    isSelected
                        ? (colorScheme == .light ? VelaTheme.accent : Color.white.opacity(0.6))
                        : Color.primary.opacity(0.10),
                    lineWidth: isSelected ? 1.5 : 0.75
                )
        )
        .shadow(color: .black.opacity(colorScheme == .light ? 0.06 : 0), radius: 10, y: 4)
        .contentShape(.rect(cornerRadius: VelaTheme.Radius.panel, style: .continuous))
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

private extension String {
    var nonEmpty: String? { isEmpty ? nil : self }
}

