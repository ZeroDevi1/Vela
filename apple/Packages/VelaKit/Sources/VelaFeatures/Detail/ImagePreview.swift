import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

public struct ImagePreviewPage: Identifiable, Equatable, Sendable {
    public let id: String
    public let previewURL: URL
    public let thumbnailURL: URL?
    public let suggestedName: String?

    public init(id: String, previewURL: URL, thumbnailURL: URL?, suggestedName: String? = nil) {
        self.id = id
        self.previewURL = previewURL
        self.thumbnailURL = thumbnailURL
        self.suggestedName = suggestedName
    }
}

public struct ImagePreviewSelection: Identifiable, Equatable, Sendable {
    public let id = UUID()
    public let pages: [ImagePreviewPage]
    public let initialIndex: Int

    public init(pages: [ImagePreviewPage], initialIndex: Int = 0) {
        self.pages = pages
        self.initialIndex = initialIndex
    }

    public init(url: URL, thumbnailURL: URL? = nil, suggestedName: String? = nil) {
        self.init(pages: [ImagePreviewPage(id: url.absoluteString, previewURL: url, thumbnailURL: thumbnailURL, suggestedName: suggestedName)])
    }
}

/// macOS 独立原生图片预览窗口，与播放器窗口保持一致的复用模式和原生窗口栏交互。
public struct ImagePreviewWindow: View {
    public static let windowID = "image-preview"
    let selection: ImagePreviewSelection

    public init(selection: ImagePreviewSelection) {
        self.selection = selection
    }

    public var body: some View {
        ImagePreviewView(selection: selection)
            #if os(macOS)
            .frame(minWidth: 480, minHeight: 360)
            #endif
    }
}

extension View {
    func imagePreview(_ selection: Binding<ImagePreviewSelection?>) -> some View {
        #if os(iOS)
        fullScreenCover(item: selection) { ImagePreviewView(selection: $0) }
        #else
        modifier(MacImagePreviewModifier(selection: selection))
        #endif
    }
}

#if os(macOS)
private struct MacImagePreviewModifier: ViewModifier {
    @Binding var selection: ImagePreviewSelection?
    @Environment(AppModel.self) private var app
    @Environment(\.openWindow) private var openWindow

    func body(content: Content) -> some View {
        content.onChange(of: selection) { _, newValue in
            guard let newValue else { return }
            app.openMacImagePreview(newValue)
            openWindow(id: ImagePreviewWindow.windowID)
            selection = nil
        }
    }
}
#endif

/// 详情页头图可点开，标题、标签和播放控件仍由上层布局处理。
struct DetailHeroArtwork: View {
    let item: MediaItem
    let client: MediaServerClient?
    let style: LibraryPreferences.ArtworkStyle
    let posterWidth: Int
    let backdropWidth: Int
    @State private var selection: ImagePreviewSelection?

    var body: some View {
        let backdrop = style == .backdrop ? client?.imageURL(for: item, kind: .backdrop, maxWidth: backdropWidth) : nil
        let url = backdrop ?? client?.imageURL(for: item, kind: .primary, maxWidth: posterWidth)
        let kind: MediaItem.ImageKind = backdrop == nil ? .primary : .backdrop
        let previewURL = url.map { client?.imageURL(for: item, kind: kind, maxWidth: 2560) ?? $0 }
        Group {
            if let url, let previewURL {
                Button {
                    selection = ImagePreviewSelection(url: previewURL, thumbnailURL: url, suggestedName: item.name)
                } label: {
                    Color.clear
                        .overlay { RemoteArtwork(url: url) }
                        .clipped()
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .imageSaveContextMenu(
                    url: previewURL,
                    suggestedName: item.name,
                    openPreviewLabel: kind == .primary ? "查看海报" : "查看背景图",
                    onOpenPreview: {
                        selection = ImagePreviewSelection(url: previewURL, thumbnailURL: url, suggestedName: item.name)
                    }
                )
                .accessibilityLabel(kind == .primary ? "查看海报" : "查看背景图")
            } else {
                RemoteArtwork(url: nil)
            }
        }
        .imagePreview($selection)
    }
}

private struct ImagePreviewView: View {
    private struct PreviewToast: Equatable {
        let id = UUID()
        let message: String
        let symbol: String
        let isError: Bool
    }

    let selection: ImagePreviewSelection
    @Environment(\.dismiss) private var dismiss
    @State private var page: Int?
    @State private var zoomingPage: Int?
    @State private var toast: PreviewToast?
    @State private var showPermissionAlert = false
    @GestureState(resetTransaction: Transaction(animation: .snappy)) private var pullDistance: CGFloat = 0

    init(selection: ImagePreviewSelection) {
        self.selection = selection
        _page = State(initialValue: min(max(selection.initialIndex, 0), max(selection.pages.count - 1, 0)))
    }

    private var pages: [ImagePreviewPage] { selection.pages }
    private var currentPage: Int { page ?? 0 }
    private var canPullToDismiss: Bool { zoomingPage != currentPage }

    var body: some View {
        ZStack {
            Color.black.opacity(max(0.35, 1 - Double(pullDistance) / 450)).ignoresSafeArea()
            ScrollView(.horizontal) {
                LazyHStack(spacing: 0) {
                    ForEach(Array(pages.enumerated()), id: \.element.id) { index, image in
                        ZoomablePreviewPage(
                            previewURL: previewURL(for: image, index: index),
                            thumbnailURL: image.thumbnailURL,
                            isCurrent: index == currentPage,
                            onZoomActivity: { active in
                                if active, currentPage == index { zoomingPage = index }
                                if !active, zoomingPage == index { zoomingPage = nil }
                            },
                            onClose: {
                                #if os(iOS)
                                dismiss()
                                #endif
                            },
                            onSave: {
                                save(page: image)
                            }
                        )
                        .containerRelativeFrame([.horizontal, .vertical])
                        .id(index)
                    }
                }
                .scrollTargetLayout()
            }
            .scrollPosition(id: $page)
            .scrollTargetBehavior(.paging)
            .scrollDisabled(!canPullToDismiss)
            .velaHideHorizontalScrollIndicators()
            #if os(iOS)
            .offset(y: pullDistance)
            .simultaneousGesture(pullToDismiss, isEnabled: canPullToDismiss)
            .overlay(alignment: .topTrailing) {
                Button {
                    dismiss()
                } label: {
                    Image(systemName: "xmark")
                        .font(.system(size: 19, weight: .medium))
                        .foregroundStyle(.white)
                        .shadow(color: .black.opacity(0.55), radius: 3, y: 1)
                        .frame(width: 40, height: 40)
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .padding(.top, 10)
                .padding(.trailing, 14)
                .keyboardShortcut(.cancelAction)
                .accessibilityLabel("关闭")
            }
            #else
            .ignoresSafeArea()
            // macOS 使用原生窗口红黄绿关闭按钮，保留 Esc 快捷关闭与 ⌘S 保存当前图片。
            .background {
                Group {
                    Button("") { dismiss() }
                        .keyboardShortcut(.cancelAction)
                    Button("") {
                        if pages.indices.contains(currentPage) {
                            save(page: pages[currentPage])
                        }
                    }
                    .keyboardShortcut("s", modifiers: .command)
                }
                .opacity(0)
                .accessibilityHidden(true)
            }
            #endif
            .overlay(alignment: .top) {
                if let toast {
                    Label {
                        Text(toast.message)
                            .font(.subheadline.weight(.medium))
                    } icon: {
                        Image(systemName: toast.symbol)
                            .foregroundStyle(toast.isError ? .orange : .green)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(.black.opacity(0.72), in: .capsule)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.16), lineWidth: 0.5))
                    .padding(.top, 16)
                    .transition(.move(edge: .top).combined(with: .opacity))
                    .task(id: toast.id) {
                        try? await Task.sleep(for: .milliseconds(2200))
                        if !Task.isCancelled, self.toast?.id == toast.id {
                            withAnimation(.easeOut(duration: 0.2)) { self.toast = nil }
                        }
                    }
                }
            }
            .animation(.snappy, value: toast)
            .overlay(alignment: .bottom) {
                if pages.count > 1 {
                    HStack(spacing: 18) {
                        Button {
                            move(-1)
                        } label: {
                            Image(systemName: "chevron.left")
                                .font(.system(size: 14, weight: .semibold))
                                .frame(width: 28, height: 28)
                                .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        .disabled(currentPage == 0)
                        .opacity(currentPage == 0 ? 0.35 : 1)
                        .keyboardShortcut(.leftArrow, modifiers: [])
                        .accessibilityLabel("上一张")

                        Text("\(currentPage + 1) / \(pages.count)")
                            .font(.footnote.weight(.medium).monospacedDigit())
                            .accessibilityLabel("第 \(currentPage + 1) 张，共 \(pages.count) 张")

                        Button {
                            move(1)
                        } label: {
                            Image(systemName: "chevron.right")
                                .font(.system(size: 14, weight: .semibold))
                                .frame(width: 28, height: 28)
                                .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        .disabled(currentPage == pages.count - 1)
                        .opacity(currentPage == pages.count - 1 ? 0.35 : 1)
                        .keyboardShortcut(.rightArrow, modifiers: [])
                        .accessibilityLabel("下一张")
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 6)
                    .background(.black.opacity(0.56), in: .capsule)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.14), lineWidth: 0.5))
                    .padding(.bottom, 20)
                }
            }
        }
        .foregroundStyle(.white)
        .preferredColorScheme(.dark)
        #if os(iOS)
        .presentationBackground(.clear)
        #endif
        .task(id: currentPage, priority: .utility) {
            await prefetchPreviews(around: currentPage)
        }
        .alert("需要相册权限", isPresented: $showPermissionAlert) {
            Button("好", role: .cancel) {}
        } message: {
            Text("请在系统「设置 → 隐私与安全性 → 照片」中允许 Vela 添加照片。")
        }
    }

    private func save(page image: ImagePreviewPage) {
        Task {
            let outcome = await ImageSaver.save(url: image.previewURL, suggestedName: image.suggestedName)
            switch outcome {
            case .saved(let message):
                toast = PreviewToast(message: message, symbol: "checkmark.circle.fill", isError: false)
            case .cancelled:
                break
            case .permissionDenied:
                showPermissionAlert = true
            case .failed(let message):
                toast = PreviewToast(message: message, symbol: "exclamationmark.triangle.fill", isError: true)
            }
        }
    }

    private func previewURL(for image: ImagePreviewPage, index: Int) -> URL? {
        if index == currentPage { return image.previewURL }
        guard abs(index - currentPage) == 1, ImagePipeline.shared.cachedImage(for: image.previewURL) != nil else { return nil }
        return image.previewURL
    }

    private func prefetchPreviews(around index: Int) async {
        guard pages.indices.contains(index), pages.count > 1 else { return }
        // 当前图优先；图片视图与预取共用正在进行的请求。
        _ = await ImagePipeline.shared.image(for: pages[index].previewURL)
        for neighbor in [index + 1, index - 1] where pages.indices.contains(neighbor) {
            guard !Task.isCancelled else { return }
            _ = await ImagePipeline.shared.image(for: pages[neighbor].previewURL, priority: .utility)
        }
    }

    private var pullToDismiss: some Gesture {
        DragGesture(minimumDistance: 12, coordinateSpace: .global)
            .updating($pullDistance) { value, offset, _ in
                guard canPullToDismiss else { return }
                offset = downwardDistance(value.translation)
            }
            .onEnded { value in
                guard canPullToDismiss else { return }
                let distance = downwardDistance(value.translation)
                if distance >= 100 || (distance >= 30 && downwardDistance(value.predictedEndTranslation) >= 180) {
                    dismiss()
                }
            }
    }

    private func downwardDistance(_ translation: CGSize) -> CGFloat {
        translation.height > abs(translation.width) * 1.35 ? translation.height : 0
    }

    private func move(_ delta: Int) {
        zoomingPage = nil
        withAnimation { page = min(max(currentPage + delta, 0), pages.count - 1) }
    }
}

private struct ZoomablePreviewPage: View {
    let previewURL: URL?
    let thumbnailURL: URL?
    let isCurrent: Bool
    let onZoomActivity: (Bool) -> Void
    let onClose: () -> Void
    let onSave: () -> Void

    @State private var preview: CGImage?
    @State private var thumbnail: CGImage?
    @State private var previewFailed = false
    @State private var transform = Transform()
    @GestureState private var pinch: MagnifyGesture.Value? = nil
    @GestureState private var drag: CGSize = .zero

    private var image: CGImage? {
        preview ?? previewURL.flatMap { ImagePipeline.shared.cachedImage(for: $0) }
            ?? thumbnail ?? thumbnailURL.flatMap { ImagePipeline.shared.cachedImage(for: $0) }
    }

    private var isZooming: Bool { isCurrent && (pinch != nil || transform.scale > 1) }

    var body: some View {
        GeometryReader { proxy in
            let size = proxy.size
            let image = image
            let fitted = image.map { fittedSize(for: $0, in: size) } ?? .zero
            let current = displayedTransform(in: size, fitted: fitted)
            Color.clear
                .overlay {
                    if let image {
                        Image(decorative: image, scale: 1)
                            .resizable()
                            .frame(width: fitted.width, height: fitted.height)
                            #if os(iOS)
                            // iOS / iPadOS：长按图片（或 iPad 外接鼠标右键）弹出原生保存菜单，仅抬起图片本身。
                            .contextMenu {
                                Button(ImageSaver.menuTitle, systemImage: "square.and.arrow.down") {
                                    onSave()
                                }
                            }
                            #endif
                            .scaleEffect(current.scale)
                            .offset(current.offset)
                    } else if previewFailed {
                        Label("无法加载图片", systemImage: "photo")
                    } else {
                        ProgressView().tint(.white)
                    }
                }
                .clipped()
                .contentShape(.rect)
                #if os(macOS)
                // macOS（PC 设备）：右键点击预览区域任意位置即可保存当前图片。
                .contextMenu {
                    if image != nil {
                        Button(ImageSaver.menuTitle, systemImage: "square.and.arrow.down") {
                            onSave()
                        }
                    }
                }
                #endif
                .gesture(
                    SpatialTapGesture(count: 2).onEnded { tap in
                        guard image != nil else { return }
                        withAnimation(.snappy) {
                            transform = transform.scale > 1
                                ? Transform()
                                : transform.scaled(to: 2.5, around: tap.location, in: size).clamped(to: size, fitted: fitted)
                        }
                    }
                    .exclusively(before: TapGesture().onEnded { onClose() }),
                    isEnabled: isCurrent
                )
                .simultaneousGesture(magnify(in: size, fitted: fitted), isEnabled: isCurrent && image != nil)
                .simultaneousGesture(pan(in: size, fitted: fitted), isEnabled: isCurrent && transform.scale > 1 && pinch == nil)
                .onChange(of: fitted) { transform = transform.clamped(to: size, fitted: fitted) }
                .onChange(of: size) { transform = transform.clamped(to: size, fitted: fitted) }
        }
        .onChange(of: isCurrent) { if !isCurrent { transform = Transform() } }
        .onChange(of: isZooming) { onZoomActivity(isZooming) }
        .task(id: previewURL) {
            preview = nil
            previewFailed = false
            guard let previewURL else { return }
            let result = await ImagePipeline.shared.image(for: previewURL)
            guard !Task.isCancelled else { return }
            preview = result
            previewFailed = result == nil
        }
        .task(id: thumbnailURL) {
            guard let thumbnailURL, thumbnailURL != previewURL else { return }
            let result = await ImagePipeline.shared.image(for: thumbnailURL)
            if !Task.isCancelled { thumbnail = result }
        }
    }

    private func fittedSize(for image: CGImage, in size: CGSize) -> CGSize {
        let width = CGFloat(image.width)
        let height = CGFloat(image.height)
        let ratio = min(size.width / width, size.height / height)
        return CGSize(width: width * ratio, height: height * ratio)
    }

    private func displayedTransform(in size: CGSize, fitted: CGSize) -> Transform {
        let next = if let pinch {
            transform.scaled(to: transform.scale * pinch.magnification, around: pinch.startLocation, in: size)
        } else {
            transform.translated(by: drag)
        }
        return next.clamped(to: size, fitted: fitted)
    }

    private func magnify(in size: CGSize, fitted: CGSize) -> some Gesture {
        MagnifyGesture()
            .updating($pinch) { value, state, _ in state = value }
            .onEnded { value in
                transform = transform.scaled(to: transform.scale * value.magnification, around: value.startLocation, in: size)
                    .clamped(to: size, fitted: fitted)
            }
    }

    private func pan(in size: CGSize, fitted: CGSize) -> some Gesture {
        DragGesture(minimumDistance: 4)
            .updating($drag) { value, state, _ in state = value.translation }
            .onEnded { value in
                guard pinch == nil else { return }
                transform = transform.translated(by: value.translation).clamped(to: size, fitted: fitted)
            }
    }

    private struct Transform {
        var scale: CGFloat = 1
        var offset: CGSize = .zero

        func scaled(to proposedScale: CGFloat, around point: CGPoint, in size: CGSize) -> Self {
            let nextScale = min(max(proposedScale, 1), 5)
            let ratio = nextScale / scale
            // 以捏合或双击的位置为支点，直到图片边缘触及视口。
            return Self(scale: nextScale, offset: CGSize(
                width: ratio * offset.width + (1 - ratio) * (point.x - size.width / 2),
                height: ratio * offset.height + (1 - ratio) * (point.y - size.height / 2)
            ))
        }

        func translated(by translation: CGSize) -> Self {
            Self(scale: scale, offset: CGSize(width: offset.width + translation.width, height: offset.height + translation.height))
        }

        func clamped(to size: CGSize, fitted: CGSize) -> Self {
            let maxX = max((fitted.width * scale - size.width) / 2, 0)
            let maxY = max((fitted.height * scale - size.height) / 2, 0)
            return Self(scale: scale, offset: CGSize(
                width: min(max(offset.width, -maxX), maxX),
                height: min(max(offset.height, -maxY), maxY)
            ))
        }
    }
}
