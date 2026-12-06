import SwiftUI

/// 经 `ImagePipeline` 缓存的远程图片；加载中或失败时显示 `placeholder`。
///
/// 内存命中时首帧直接显示（列表滚动复用不闪烁）；否则先显示占位，加载完成后淡入。
public struct CachedImage<Placeholder: View>: View {
    let url: URL?
    let contentMode: ContentMode
    let placeholder: Placeholder

    @State private var loaded: (url: URL, image: CGImage)?

    public init(url: URL?, contentMode: ContentMode = .fill, @ViewBuilder placeholder: () -> Placeholder) {
        self.url = url
        self.contentMode = contentMode
        self.placeholder = placeholder()
    }

    public var body: some View {
        ZStack {
            if let image = currentImage {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .interpolation(.medium)
                    .aspectRatio(contentMode: contentMode)
                    .transition(.opacity)
            } else {
                placeholder
            }
        }
        .task(id: url) {
            guard let url, currentImage == nil else { return }
            if let image = await ImagePipeline.shared.image(for: url), !Task.isCancelled {
                withAnimation(.easeOut(duration: 0.2)) { loaded = (url, image) }
            }
        }
    }

    /// 只显示与当前 URL 对应的图片：视图被复用到别的条目时不残留旧图。
    private var currentImage: CGImage? {
        guard let url else { return nil }
        if let loaded, loaded.url == url { return loaded.image }
        return ImagePipeline.shared.cachedImage(for: url)
    }
}

/// 海报 / 剧照：缓存图片 + 灰底图标占位。
public struct RemoteArtwork: View {
    let url: URL?
    let placeholderSymbol: String

    /// - Parameter placeholderSymbol: 占位图标；空字符串只显示灰底。
    public init(url: URL?, placeholderSymbol: String = "film") {
        self.url = url
        self.placeholderSymbol = placeholderSymbol
    }

    public var body: some View {
        CachedImage(url: url) {
            ZStack {
                Rectangle()
                    .fill(
                        LinearGradient(
                            colors: [Color.secondary.opacity(0.18), Color.secondary.opacity(0.10)],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                    )
                    .velaShimmer()
                if !placeholderSymbol.isEmpty {
                    Image(systemName: placeholderSymbol)
                        .font(.title2.weight(.light))
                        .foregroundStyle(.tertiary)
                }
            }
        }
    }
}

/// 海报角标：右上角未看集数或已看勾，右下角评分。
public struct PosterBadges: Equatable, Sendable {
    public var unplayedCount: Int?
    public var isPlayed: Bool
    public var rating: Double?
    /// 大于 1 时左上角显示「N 版本」。
    public var versionCount: Int

    public init(unplayedCount: Int? = nil, isPlayed: Bool = false, rating: Double? = nil, versionCount: Int = 1) {
        self.unplayedCount = unplayedCount
        self.isPlayed = isPlayed
        self.rating = rating
        self.versionCount = versionCount
    }
}

/// 海报卡的显示偏好（「媒体库配置 → 海报偏好」），由应用根视图通过环境注入。
public struct PosterDisplayOptions: Equatable, Sendable {
    public var titleAlignment: HorizontalAlignment = .center
    public var showRating = true
    public var showPlayedMark = true
    public var showUnplayedCount = true

    public init(titleAlignment: HorizontalAlignment = .center, showRating: Bool = true, showPlayedMark: Bool = true, showUnplayedCount: Bool = true) {
        self.titleAlignment = titleAlignment
        self.showRating = showRating
        self.showPlayedMark = showPlayedMark
        self.showUnplayedCount = showUnplayedCount
    }
}

extension EnvironmentValues {
    @Entry public var posterDisplay = PosterDisplayOptions()
}

/// 竖版海报卡（2:3），标题对齐方式与角标按 `posterDisplay` 环境值显示。
public struct PosterCard: View {
    @Environment(\.posterDisplay) private var display
    let title: String
    let subtitle: String?
    let imageURL: URL?
    let progress: Double?
    let width: CGFloat
    let badges: PosterBadges

    public init(title: String, subtitle: String?, imageURL: URL?, progress: Double? = nil, width: CGFloat, badges: PosterBadges = .init()) {
        self.title = title
        self.subtitle = subtitle
        self.imageURL = imageURL
        self.progress = progress
        self.width = width
        self.badges = badges
    }

    public var body: some View {
        // 标题、副标题显示在海报下方，默认居中（与 Android 版一致），可设置为左对齐。
        VStack(alignment: display.titleAlignment, spacing: 3) {
            RemoteArtwork(url: imageURL)
                .frame(width: width, height: width * 1.5)
                .overlay(alignment: .bottom) { ProgressStrip(progress: progress) }
                .overlay(alignment: .topTrailing) { topBadge }
                .overlay(alignment: .bottomTrailing) { ratingBadge }
                .overlay(alignment: .topLeading) { versionBadge }
                .velaArtworkFrame(cornerRadius: VelaTheme.Radius.card)
                .velaCardHover()
                .padding(.bottom, VelaTheme.Spacing.xs)
            Text(title)
                .font(.subheadline.weight(.semibold))
                .lineLimit(1)
            if let subtitle {
                Text(subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
        }
        .multilineTextAlignment(display.titleAlignment == .leading ? .leading : .center)
        .frame(width: width, alignment: display.titleAlignment == .leading ? .leading : .center)
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder
    private var topBadge: some View {
        if display.showUnplayedCount, let count = badges.unplayedCount, count > 0 {
            // 未看集数：超过 99 显示「99+」。macOS 避免在滚动卡片内叠加几十个实时背景模糊层，改用高对比半透明暗底。
            Text(count > 99 ? "99+" : "\(count)")
                .font(.caption2.weight(.bold).monospacedDigit())
                .foregroundStyle(.white)
                .padding(.horizontal, 6)
                .frame(minWidth: 22, minHeight: 22)
                #if os(macOS)
                .background(Color.black.opacity(0.68), in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.5))
                #else
                .background(.ultraThinMaterial, in: .capsule)
                .background(.black.opacity(0.35), in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.22), lineWidth: 0.5))
                .environment(\.colorScheme, .dark)
                #endif
                .padding(6)
                .accessibilityLabel("\(count) 集未看")
        } else if display.showPlayedMark, badges.isPlayed {
            Image(systemName: "checkmark.circle.fill")
                .font(.title3)
                .symbolRenderingMode(.palette)
                .foregroundStyle(.white, VelaTheme.accent)
                #if !os(macOS)
                .shadow(color: .black.opacity(0.35), radius: 3, y: 1)
                #endif
                .padding(6)
                .accessibilityLabel("已看")
        }
    }

    @ViewBuilder
    private var versionBadge: some View {
        if badges.versionCount > 1 {
            Text("\(badges.versionCount) 版本")
                .font(.caption2.weight(.semibold))
                .foregroundStyle(.white)
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                #if os(macOS)
                .background(Color.black.opacity(0.68), in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.5))
                #else
                .background(.ultraThinMaterial, in: .capsule)
                .background(.black.opacity(0.35), in: .capsule)
                .overlay(Capsule().strokeBorder(.white.opacity(0.22), lineWidth: 0.5))
                .environment(\.colorScheme, .dark)
                #endif
                .padding(6)
        }
    }

    @ViewBuilder
    private var ratingBadge: some View {
        if display.showRating, let rating = badges.rating, rating > 0 {
            HStack(spacing: 2.5) {
                Image(systemName: "star.fill")
                    .font(.system(size: 8.5, weight: .bold))
                    .foregroundStyle(.yellow)
                Text(rating.formatted(.number.precision(.fractionLength(1))))
                    .font(.caption2.weight(.semibold).monospacedDigit())
                    .foregroundStyle(.white)
            }
            .padding(.horizontal, 6.5)
            .padding(.vertical, 3)
            #if os(macOS)
            .background(Color.black.opacity(0.68), in: .capsule)
            .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.5))
            #else
            .background(.ultraThinMaterial, in: .capsule)
            .background(.black.opacity(0.38), in: .capsule)
            .overlay(Capsule().strokeBorder(.white.opacity(0.2), lineWidth: 0.5))
            .environment(\.colorScheme, .dark)
            #endif
            .padding(6)
            .accessibilityLabel("评分 \(rating.formatted(.number.precision(.fractionLength(1))))")
        }
    }
}

/// 横版卡（16:9），用于媒体库入口与继续观看；标题居中（与 Android 版一致）。
public struct LandscapeCard: View {
    let title: String
    let subtitle: String?
    let imageURL: URL?
    let progress: Double?
    let width: CGFloat
    /// 画面右上角的角标，例如「剩余 15 分钟」。
    let caption: String?

    public init(title: String, subtitle: String?, imageURL: URL?, progress: Double? = nil, width: CGFloat, caption: String? = nil) {
        self.title = title
        self.subtitle = subtitle
        self.imageURL = imageURL
        self.progress = progress
        self.width = width
        self.caption = caption
    }

    public var body: some View {
        VStack(spacing: 3) {
            RemoteArtwork(url: imageURL, placeholderSymbol: "play.rectangle")
                .frame(width: width, height: width * 9 / 16)
                .overlay(alignment: .topTrailing) {
                    if let caption {
                        Text(caption)
                            .font(.caption2.weight(.semibold).monospacedDigit())
                            .foregroundStyle(.white)
                            .padding(.horizontal, 8)
                            .padding(.vertical, 3.5)
                            #if os(macOS)
                            .background(Color.black.opacity(0.68), in: .capsule)
                            .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.5))
                            #else
                            .background(.ultraThinMaterial, in: .capsule)
                            .background(.black.opacity(0.38), in: .capsule)
                            .overlay(Capsule().strokeBorder(.white.opacity(0.22), lineWidth: 0.5))
                            .environment(\.colorScheme, .dark)
                            #endif
                            .padding(8)
                    }
                }
                .overlay(alignment: .bottom) { ProgressStrip(progress: progress) }
                .velaArtworkFrame(cornerRadius: VelaTheme.Radius.card)
                .velaCardHover()
                .padding(.bottom, VelaTheme.Spacing.xs)
            Text(title)
                .font(.subheadline.weight(.semibold))
                .lineLimit(1)
            if let subtitle {
                Text(subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
        }
        .multilineTextAlignment(.center)
        .frame(width: width)
        .accessibilityElement(children: .combine)
    }
}

/// 卡片底部的观看进度条。内嵌圆角胶囊 + 柔和底衬渐变，在明暗画面上都清晰且具 iOS 精致感。
struct ProgressStrip: View {
    let progress: Double?

    var body: some View {
        if let progress, progress > 0 {
            let clamped = min(1, max(0, progress))
            ZStack(alignment: .bottom) {
                LinearGradient(
                    colors: [.clear, .black.opacity(0.45)],
                    startPoint: .top,
                    endPoint: .bottom
                )
                .frame(height: 22)
                GeometryReader { proxy in
                    ZStack(alignment: .leading) {
                        Capsule().fill(.white.opacity(0.28))
                        Capsule()
                            .fill(
                                LinearGradient(
                                    colors: [VelaTheme.accentDeep, VelaTheme.accentLight],
                                    startPoint: .leading,
                                    endPoint: .trailing
                                )
                            )
                            .frame(width: max(6, proxy.size.width * clamped))
                    }
                }
                .frame(height: 4)
                .padding(.horizontal, 8)
                .padding(.bottom, 7)
            }
            .allowsHitTesting(false)
            .accessibilityLabel(Text("已观看 \(Int(clamped * 100))%"))
        }
    }
}

/// 横向滚动的分区。标题右侧可放附件（例如「75 ›」查看全部）。
public struct MediaShelf<Item: Identifiable, Card: View, Accessory: View>: View {
    let title: String
    let items: [Item]
    let card: (Item) -> Card
    let accessory: Accessory
    @Environment(\.velaLayout) private var layout

    public init(
        _ title: String,
        items: [Item],
        @ViewBuilder card: @escaping (Item) -> Card,
        @ViewBuilder accessory: () -> Accessory
    ) {
        self.title = title
        self.items = items
        self.card = card
        self.accessory = accessory()
    }

    public var body: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.m) {
            HStack(alignment: .center) {
                Text(title)
                    .font(.title3.weight(.bold))
                Spacer(minLength: VelaTheme.Spacing.s)
                accessory
            }
            .padding(.horizontal, layout.pageMargin)
            ScrollView(.horizontal) {
                LazyHStack(alignment: .top, spacing: VelaTheme.Spacing.m) {
                    ForEach(items) { item in card(item) }
                }
                .scrollTargetLayout()
                .padding(.horizontal, layout.pageMargin)
            }
            .scrollClipDisabled()
            .velaHideHorizontalScrollIndicators()
            .scrollTargetBehavior(.viewAligned)
            .velaHorizontalPaging()
        }
    }
}

extension MediaShelf where Accessory == EmptyView {
    public init(_ title: String, items: [Item], @ViewBuilder card: @escaping (Item) -> Card) {
        self.init(title, items: items, card: card) { EmptyView() }
    }
}

/// 分区标题右侧的「数量 ›」，用作查看全部的入口标签。
public struct ShelfCountLabel: View {
    let count: Int

    public init(count: Int) {
        self.count = count
    }

    public var body: some View {
        HStack(spacing: 3) {
            Text(count.formatted())
                .font(.footnote.weight(.semibold).monospacedDigit())
            Image(systemName: "chevron.right")
                .font(.caption2.weight(.bold))
        }
        .foregroundStyle(.secondary)
        .padding(.horizontal, 10)
        .padding(.vertical, 5)
        .background(.fill.tertiary, in: .capsule)
        .accessibilityLabel("查看全部 \(count) 项")
    }
}

/// 分区标题右侧的「›」，查看全部入口，采用 iOS 轻量胶囊图标按钮。
public struct ShelfViewAllArrow: View {
    public init() {}

    public var body: some View {
        Image(systemName: "chevron.right")
            .font(.caption.weight(.bold))
            .foregroundStyle(.secondary)
            .frame(width: 28, height: 28)
            .background(.fill.tertiary, in: .circle)
            .contentShape(.circle)
            .accessibilityLabel("查看全部")
    }
}
