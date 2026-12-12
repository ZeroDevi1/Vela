import Foundation
import PhotosUI
import SwiftUI
import UniformTypeIdentifiers
import VelaCore
import VelaDesignSystem
import VelaNetwork

/// 对齐 Jellyfin Web / Emby Web 的图片类型（编辑页与远程搜索共用）。
private enum ManagedImageType: String, CaseIterable, Identifiable, Sendable {
    case primary = "Primary"
    case backdrop = "Backdrop"
    case screenshot = "Screenshot"
    case logo = "Logo"
    case thumb = "Thumb"
    case banner = "Banner"
    case art = "Art"
    case disc = "Disc"
    case box = "Box"
    case boxRear = "BoxRear"
    case menu = "Menu"

    var id: Self { self }

    var title: String {
        switch self {
        case .primary: "海报"
        case .backdrop: "背景图"
        case .screenshot: "剧照"
        case .logo: "标志"
        case .thumb: "缩略图"
        case .banner: "横幅"
        case .art: "艺术图"
        case .disc: "光盘"
        case .box: "封套"
        case .boxRear: "封底"
        case .menu: "菜单"
        }
    }

    /// 常见主展示类型；其余小众类型在条目已有该图时在编辑页展示，并始终可在「搜索图片」中切换。
    var isCommonSection: Bool {
        switch self {
        case .primary, .backdrop, .screenshot, .logo, .thumb, .banner, .art, .disc: true
        case .box, .boxRear, .menu: false
        }
    }

    var allowsMultiple: Bool { self == .backdrop || self == .screenshot }

    /// 与 jellyfin-web `imageDownloader.js` 一致的卡片纵横比，避免海报、横幅、光盘被统一压成 16:9。
    func aspectRatio(for itemKind: MediaItem.Kind) -> CGFloat {
        switch self {
        case .backdrop, .screenshot, .art, .thumb, .logo:
            16.0 / 9.0
        case .banner:
            3.6
        case .disc:
            1.0
        case .primary:
            if itemKind == .episode { 16.0 / 9.0 }
            else if itemKind == .audio { 1.0 }
            else { 2.0 / 3.0 }
        case .box, .boxRear, .menu:
            2.0 / 3.0
        }
    }

    var minimumGridWidth: CGFloat {
        switch self {
        case .banner: 260
        case .backdrop, .screenshot, .art, .thumb, .logo: 158
        case .disc: 132
        case .primary, .box, .boxRear, .menu: 112
        }
    }
}

struct ImageManagerView: View {
    let item: MediaItem
    let onChange: () -> Void
    @Environment(AppModel.self) private var app
    @State private var images: LoadState<[ItemImageInfo]> = .idle
    @State private var revision = UUID()
    @State private var loadedRevision = UUID()
    @State private var pendingDelete: ItemImageInfo?
    @State private var preview: ImagePreviewSelection?
    @State private var saving = false
    @State private var refreshing = false
    @State private var error: String?

    private static let maxUploadBytes = 20 * 1024 * 1024

    private var isBusy: Bool { saving || refreshing }
    private var client: MediaServerClient? { app.client(forServerID: item.serverID) }

    /// 远程搜索可用的全部图片类型（含 Box / BoxRear / Menu；Emby 另含 Screenshot）。
    private var searchableTypes: [ManagedImageType] {
        ManagedImageType.allCases.filter { $0 != .screenshot || client?.kind == .emby }
    }

    /// 编辑页展示的分区：常用类型 + 当前条目已有的扩展类型。
    private var sectionTypes: [ManagedImageType] {
        let existingTypes = Set((images.value ?? []).map(\.type))
        return searchableTypes.filter { $0.isCommonSection || existingTypes.contains($0.rawValue) }
    }

    /// 是否存在多张可重排图片（用于决定是否展示编辑/排序按钮）。
    private var hasReorderableImages: Bool {
        guard let list = images.value else { return false }
        return sectionTypes.contains { type in
            type.allowsMultiple && list.filter { $0.type == type.rawValue }.count > 1
        }
    }

    var body: some View {
        Form {
            Section {
                NavigationLink {
                    RemoteImagePicker(item: item, types: searchableTypes, initialType: .primary, onApplied: didChange)
                } label: {
                    Label("搜索图片", systemImage: "magnifyingglass")
                }
                NavigationLink {
                    RemoteImagePicker(item: item, types: searchableTypes, initialType: .primary, initialBatchMode: true, onApplied: didChange)
                } label: {
                    Label("批量下载图片", systemImage: "square.and.arrow.down.on.square")
                }
            } footer: {
                Text("批量下载支持在同一会话中跨类型挑选海报、背景图、标志、缩略图等远程图片并一次性下载到服务器。")
            }
            .disabled(isBusy)

            if let error {
                Section {
                    Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.red)
                }
            }
            switch images {
            case .loaded(let list):
                ForEach(sectionTypes) { type in
                    let current = list.filter { $0.type == type.rawValue }.sorted { ($0.index ?? 0) < ($1.index ?? 0) }
                    imageSection(type, images: current)
                        .disabled(isBusy)
                }
            case .failed(let message):
                LoadFailureView(message: message) { reload() }
            default:
                ProgressView("正在加载图片…")
            }
        }
        .navigationTitle("编辑图片")
        .toolbar {
            #if os(iOS)
            if hasReorderableImages {
                ToolbarItem(placement: .topBarTrailing) {
                    EditButton().disabled(isBusy)
                }
            }
            #endif
            if isBusy {
                ToolbarItem {
                    ProgressView().controlSize(.small).accessibilityLabel("正在更新图片")
                }
            }
        }
        .task(id: revision) { [revision] in await load(revision: revision) }
        .imagePreview($preview)
        .confirmationDialog(
            "删除这张图片？",
            isPresented: Binding(get: { pendingDelete != nil }, set: { if !$0 { pendingDelete = nil } }),
            titleVisibility: .visible
        ) {
            if let image = pendingDelete {
                Button("删除", role: .destructive) { Task { await delete(image) } }
            }
        }
    }

    private func imageSection(_ type: ManagedImageType, images: [ItemImageInfo]) -> some View {
        Section {
            if type.allowsMultiple {
                ForEach(Array(images.enumerated()), id: \.element.id) { position, image in
                    let currentIndex = image.index ?? position
                    let firstIndex = images.first?.index ?? 0
                    let previousIndex = position > 0 ? (images[position - 1].index ?? (position - 1)) : nil
                    let nextIndex = position + 1 < images.count ? (images[position + 1].index ?? (position + 1)) : nil
                    imageRow(
                        image,
                        type: type,
                        position: position,
                        firstIndex: currentIndex != firstIndex ? firstIndex : nil,
                        previousIndex: previousIndex,
                        nextIndex: nextIndex,
                        canReorder: images.count > 1
                    )
                }
                .onMove { source, destination in
                    moveRows(in: images, type: type, from: source, to: destination)
                }
            } else {
                ForEach(Array(images.enumerated()), id: \.element.id) { position, image in
                    imageRow(
                        image,
                        type: type,
                        position: position,
                        firstIndex: nil,
                        previousIndex: nil,
                        nextIndex: nil,
                        canReorder: false
                    )
                }
            }
            NavigationLink {
                RemoteImagePicker(item: item, types: searchableTypes, initialType: type, onApplied: didChange)
            } label: {
                Label(type.allowsMultiple ? "搜索 / 批量添加\(type.title)" : "搜索\(type.title)", systemImage: "magnifyingglass")
            }
            PhotosPicker(selection: Binding(get: { nil }, set: { selection in
                if let selection { Task { await upload(selection, type: type) } }
            }), matching: .images) {
                Label("上传本地图片", systemImage: "square.and.arrow.up")
            }
        } header: {
            Text(type.title)
        } footer: {
            if type.allowsMultiple && images.count > 1 {
                Text(type == .backdrop
                     ? "支持点「编辑」拖拽或用按钮调整顺序（置顶 / 上移 / 下移）；详情页使用第 1 张作为首图。"
                     : "支持点「编辑」拖拽或用按钮调整顺序（置顶 / 上移 / 下移）。")
            }
        }
    }

    private func imageRow(
        _ image: ItemImageInfo,
        type: ManagedImageType,
        position: Int,
        firstIndex: Int?,
        previousIndex: Int?,
        nextIndex: Int?,
        canReorder: Bool
    ) -> some View {
        HStack {
            let thumbnail = imageURL(for: image, maxWidth: 300)
            let fullURL = imageURL(for: image, maxWidth: 2560)
            let imageLabel = "\(item.name)_\(type.title)"
            Button {
                if let fullURL {
                    preview = ImagePreviewSelection(url: fullURL, thumbnailURL: thumbnail, suggestedName: imageLabel)
                }
            } label: {
                CachedImage(url: thumbnail, contentMode: .fit) { Color.secondary.opacity(0.2) }
                    .frame(width: 108, height: 64)
            }
            .buttonStyle(.borderless)
            .imageSaveContextMenu(
                url: fullURL,
                suggestedName: imageLabel,
                openPreviewLabel: "查看\(type.title)",
                onOpenPreview: fullURL.map { url in
                    { preview = ImagePreviewSelection(url: url, thumbnailURL: thumbnail, suggestedName: imageLabel) }
                }
            )
            .accessibilityLabel("查看\(type.title)")

            VStack(alignment: .leading, spacing: 2) {
                if type.allowsMultiple {
                    let displayOrder = (image.index ?? position) + 1
                    Text(position == 0 && type == .backdrop ? "第 \(displayOrder) 张 · 首图" : "第 \(displayOrder) 张")
                        .font(.subheadline)
                }
                if let width = image.width, let height = image.height {
                    Text("\(width)×\(height)").font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 0)
            if type.allowsMultiple && canReorder {
                if let firstIndex, position > 0 {
                    moveButton("设为首图", systemImage: "arrow.up.to.line", image: image, from: image.index ?? position, target: firstIndex)
                }
                moveButton("上移", systemImage: "arrow.up", image: image, from: image.index ?? position, target: previousIndex)
                moveButton("下移", systemImage: "arrow.down", image: image, from: image.index ?? position, target: nextIndex)
            }
            Button("删除", systemImage: "trash", role: .destructive) { pendingDelete = image }
                .labelStyle(.iconOnly)
                .buttonStyle(.borderless)
        }
    }

    private func moveButton(_ label: String, systemImage: String, image: ItemImageInfo, from: Int, target: Int?) -> some View {
        Button(label, systemImage: systemImage) {
            guard let target, from != target else { return }
            Task {
                await save(failureTitle: "调整顺序失败") { client in
                    try await client.moveImage(itemID: item.id, type: image.type, fromIndex: from, toIndex: target)
                }
            }
        }
        .labelStyle(.iconOnly)
        .buttonStyle(.borderless)
        .disabled(target == nil || from == target)
        .help(label)
    }

    /// 处理拖拽重排（`.onMove`）：将单个源位置换算为目标服务器索引，再顺次步进更新以兼容 Jellyfin 与 Emby。
    private func moveRows(in current: [ItemImageInfo], type: ManagedImageType, from source: IndexSet, to destination: Int) {
        guard let fromPosition = source.first, fromPosition < current.count else { return }
        let targetPosition = min(max(destination > fromPosition ? destination - 1 : destination, 0), current.count - 1)
        guard fromPosition != targetPosition else { return }
        let fromIndex = current[fromPosition].index ?? fromPosition
        let toIndex = current[targetPosition].index ?? targetPosition
        guard fromIndex != toIndex else { return }
        Task {
            await save(failureTitle: "调整顺序失败") { client in
                try await client.moveImage(itemID: item.id, type: type.rawValue, fromIndex: fromIndex, toIndex: toIndex)
            }
        }
    }

    private func imageURL(for image: ItemImageInfo, maxWidth: Int) -> URL? {
        guard let url = client?.imageURL(itemID: item.id, image: image, maxWidth: maxWidth) else { return nil }
        // 排序、删除或替换后服务端可能保留相同 tag 或不返回 tag；始终附带刷新版本以绕过内存与磁盘缓存。
        return url.appending(queryItems: [URLQueryItem(name: "v", value: loadedRevision.uuidString)])
    }

    private func load(revision: UUID) async {
        guard !Task.isCancelled, revision == self.revision else { return }
        guard let client else {
            images = .failed("无法连接媒体服务器。")
            refreshing = false
            return
        }
        refreshing = true
        if images.value == nil { images = .loading }
        let itemID = item.id
        let result = await capture { try await client.itemImages(itemID: itemID) }
        guard !Task.isCancelled, revision == self.revision else { return }
        refreshing = false
        loadedRevision = revision
        images = LoadState(result)
    }

    private func reload() {
        refreshing = true
        revision = UUID()
    }

    private func didChange() {
        reload()
        onChange()
    }

    private func save(failureTitle: String, action: @MainActor (MediaServerClient) async throws -> Void) async {
        guard !isBusy, let client else { return }
        saving = true
        error = nil
        defer { saving = false }
        do {
            try await action(client)
            didChange()
        } catch {
            self.error = "\(failureTitle)：\(error.localizedDescription)"
        }
    }

    private func upload(_ selection: PhotosPickerItem, type: ManagedImageType) async {
        await save(failureTitle: "上传失败") { client in
            guard let data = try await selection.loadTransferable(type: Data.self), !data.isEmpty else {
                throw UploadError.unreadable
            }
            guard data.count <= Self.maxUploadBytes else { throw UploadError.tooLarge }
            let mime = selection.supportedContentTypes.lazy.compactMap(\.preferredMIMEType)
                .first { $0.hasPrefix("image/") } ?? "image/jpeg"
            try await client.uploadImage(itemID: item.id, type: type.rawValue, data: data, mimeType: mime)
        }
    }

    private func delete(_ image: ItemImageInfo) async {
        await save(failureTitle: "删除失败") { client in
            try await client.deleteImage(itemID: item.id, type: image.type, index: image.index)
        }
    }

    private enum UploadError: LocalizedError {
        case unreadable, tooLarge

        var errorDescription: String? {
            switch self {
            case .unreadable: "无法读取这张图片。"
            case .tooLarge: "图片超过 20 MB。"
            }
        }
    }
}

private struct RemoteImagePicker: View {
    private struct BatchSelection: Identifiable {
        var type: ManagedImageType
        var image: RemoteImageInfo
        var id: String { "\(type.rawValue)|\(image.id)" }
    }

    let item: MediaItem
    let types: [ManagedImageType]
    let onApplied: () -> Void
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var request: Request
    @State private var images: LoadState<[RemoteImageInfo]> = .idle
    @State private var totalCount: Int?
    /// 来自 `/Items/{id}/RemoteImages/Providers` 的提供方及支持类型，供切换类型时即时筛选。
    @State private var providerInfos: [RemoteImageProviderInfo] = []
    @State private var providers: [String] = []
    @State private var nextIndex: Int?
    @State private var loadingMore = false
    @State private var applying: String?
    @State private var batchMode: Bool
    /// 跨图片类型保留的待下载队列：多图类型可多选，单图类型每种保留 1 张（切换类型时不清空）。
    @State private var selectedItems: [BatchSelection] = []
    @State private var batchProgress: (current: Int, total: Int)?
    @State private var addedKeys: Set<String> = []
    @State private var notice: String?
    @State private var error: String?
    @State private var preview: ImagePreviewSelection?
    @State private var showsURLPrompt = false
    @State private var customURL = ""

    private var isMutating: Bool { applying != nil || batchProgress != nil }

    private static let pageSize = 24

    private struct Query: Hashable, Sendable {
        var type: ManagedImageType
        var provider: String?
        var allLanguages = false
        /// 季 / 单集时查询所属剧集的候选图片（Jellyfin 查父级 ID、Emby 传 `EnableSeriesImages=true`），下载仍落到当前条目。
        var includeSeriesImages = false
    }

    private struct Request: Hashable, Sendable {
        let id = UUID()
        let query: Query
        var offset = 0
    }

    init(
        item: MediaItem,
        types: [ManagedImageType],
        initialType: ManagedImageType,
        initialBatchMode: Bool = false,
        onApplied: @escaping () -> Void
    ) {
        self.item = item
        self.types = types
        self.onApplied = onApplied
        _request = State(initialValue: Request(query: Query(type: initialType)))
        _batchMode = State(initialValue: initialBatchMode)
    }

    private var client: MediaServerClient? { app.client(forServerID: item.serverID) }

    /// 季 / 单集且已知所属剧集时，允许显示父级剧集图片（与 Jellyfin Web `ShowParentImages` / Emby `EnableSeriesImages` 一致）。
    private var parentSeriesID: String? {
        guard item.kind == .season || item.kind == .episode else { return nil }
        return item.seriesID
    }

    /// 实际用于查询远程图片与提供方的条目 ID：Jellyfin 勾选「显示所属剧集图片」时查询父级剧集 ID。
    private func queryTargetItemID(for query: Query, client: MediaServerClient) -> String {
        if query.includeSeriesImages, client.kind == .jellyfin, let parentSeriesID {
            return parentSeriesID
        }
        return item.id
    }

    /// 结合提供方列表接口与当前查询结果，计算当前图片类型可用的提供方选项。
    private var availableProviders: [String] {
        let typeName = request.query.type.rawValue
        let fromInfos = providerInfos
            .filter { $0.supportedImages.isEmpty || $0.supportedImages.contains(typeName) }
            .map(\.name)
        var merged = Set(providers)
        merged.formUnion(fromInfos)
        if let selected = request.query.provider { merged.insert(selected) }
        return merged.sorted()
    }

    var body: some View {
        let request = request
        VStack(spacing: 0) {
            filters
                .padding()
                .disabled(isMutating)
            if let notice {
                Label(notice, systemImage: "checkmark.circle")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding([.horizontal, .bottom])
            }
            if let error {
                Label(error, systemImage: "exclamationmark.triangle")
                    .font(.footnote)
                    .foregroundStyle(.red)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding([.horizontal, .bottom])
            }
            Divider()
            ScrollView {
                VStack(spacing: VelaTheme.Spacing.m) {
                    results
                }
                .padding()
            }
            .id(request.query)
            if batchMode || !selectedItems.isEmpty {
                batchDownloadBar
            }
        }
        .navigationTitle(batchMode ? "批量下载图片" : "搜索图片")
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button(batchMode ? "取消批量" : "批量下载", systemImage: batchMode ? "checkmark.circle.fill" : "square.and.arrow.down.on.square") {
                    batchMode.toggle()
                    if !batchMode { selectedItems.removeAll() }
                }
                .disabled(isMutating)
                .help(batchMode ? "退出批量下载模式" : "进入批量选择并下载远程图片")

                Button("链接", systemImage: "link.badge.plus") {
                    customURL = ""
                    showsURLPrompt = true
                }
                .disabled(isMutating)
                .help("通过图片链接添加到当前类型")
            }
        }
        .task(id: request.query.includeSeriesImages) { await loadProviders(for: request.query) }
        .task(id: request) { await load(request) }
        .imagePreview($preview)
        .alert("通过链接添加\(request.query.type.title)", isPresented: $showsURLPrompt) {
            TextField("https://example.com/poster.jpg", text: $customURL)
                .autocorrectionDisabled()
                #if os(iOS)
                .keyboardType(.URL)
                .textInputAutocapitalization(.never)
                #endif
            Button("取消", role: .cancel) {}
            Button("下载并应用") {
                let raw = customURL.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !raw.isEmpty else { return }
                Task { await applyCustomURL(raw, type: request.query.type) }
            }
        } message: {
            Text("服务器会直接下载该链接并设为当前条目的\(request.query.type.title)。")
        }
    }

    private var filters: some View {
        VStack(alignment: .leading, spacing: VelaTheme.Spacing.s) {
            HStack {
                Picker("图片类型", selection: Binding(get: { request.query.type }, set: { type in
                    guard type != request.query.type else { return }
                    providers = []
                    search(Query(
                        type: type,
                        allLanguages: request.query.allLanguages,
                        includeSeriesImages: request.query.includeSeriesImages
                    ))
                })) {
                    ForEach(types) { Text($0.title).tag($0) }
                }
                .pickerStyle(.menu)

                if !availableProviders.isEmpty {
                    Spacer(minLength: 8)
                    Picker("提供方", selection: Binding(get: { request.query.provider }, set: { provider in
                        var query = request.query
                        query.provider = provider
                        search(query)
                    })) {
                        Text("全部提供方").tag(String?.none)
                        ForEach(availableProviders, id: \.self) { Text($0).tag(String?.some($0)) }
                    }
                    .pickerStyle(.menu)
                }
            }
            Toggle("显示全部语言", isOn: Binding(get: { request.query.allLanguages }, set: { allLanguages in
                var query = request.query
                query.allLanguages = allLanguages
                search(query)
            }))
            if parentSeriesID != nil {
                Toggle("显示所属剧集图片", isOn: Binding(get: { request.query.includeSeriesImages }, set: { include in
                    var query = request.query
                    query.includeSeriesImages = include
                    query.provider = nil
                    providers = []
                    search(query)
                }))
            }
        }
    }

    @ViewBuilder
    private var results: some View {
        switch images {
        case .loaded(let list) where list.isEmpty:
            ContentUnavailableView {
                Label("没有可用的\(request.query.type.title)", systemImage: "photo")
            } description: {
                if !request.query.allLanguages {
                    Text("当前语言下未找到候选图片，部分图源的图片未标注中文语言。")
                } else {
                    Text("可尝试切换图片类型、提供方，或点击右上角通过图片链接添加。")
                }
            } actions: {
                if !request.query.allLanguages {
                    Button("显示全部语言并重试") {
                        var query = request.query
                        query.allLanguages = true
                        search(query)
                    }
                    .buttonStyle(.borderedProminent)
                }
            }
        case .loaded(let list):
            let type = request.query.type
            let currentTypeSelectedCount = selectedItems.filter { $0.type == type }.count
            HStack(spacing: 8) {
                Text(summaryText(loaded: list.count, total: totalCount))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                if batchMode {
                    if type.allowsMultiple {
                        Button("全选") {
                            let candidates = list.filter { !addedKeys.contains(selectionKey(type: type, imageID: $0.id)) }
                            let pool = candidates.isEmpty ? list : candidates
                            for image in pool {
                                let key = selectionKey(type: type, imageID: image.id)
                                if !selectedItems.contains(where: { $0.id == key }) {
                                    selectedItems.append(BatchSelection(type: type, image: image))
                                }
                            }
                        }
                        .font(.caption)
                        .buttonStyle(.borderless)
                        .disabled(isMutating)
                    }
                    if currentTypeSelectedCount > 0 {
                        Button("清空本类") {
                            selectedItems.removeAll { $0.type == type }
                        }
                        .font(.caption)
                        .buttonStyle(.borderless)
                        .disabled(isMutating)
                    }
                }
                Button(batchMode ? "取消选择" : "批量选择") {
                    batchMode.toggle()
                    if !batchMode { selectedItems.removeAll() }
                }
                .font(.caption.weight(.medium))
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(isMutating)
            }
            if batchMode && !type.allowsMultiple {
                Text("单图类型（\(type.title)）每种最多选 1 张；可切换其他类型继续勾选后统一批量下载。")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: type.minimumGridWidth), spacing: 12)], spacing: 14) {
                ForEach(list) { image in candidate(image, type: type) }
            }
            if let nextIndex {
                Button {
                    loadingMore = true
                    error = nil
                    request = Request(query: request.query, offset: nextIndex)
                } label: {
                    if loadingMore { ProgressView() } else { Text("加载更多") }
                }
                .buttonStyle(.bordered)
                .disabled(loadingMore || isMutating)
            }
        case .failed(let message):
            LoadFailureView(message: message) { search(request.query) }
        default:
            ProgressView("正在搜索\(request.query.type.title)…").frame(maxWidth: .infinity, minHeight: 180)
        }
    }

    private func summaryText(loaded: Int, total: Int?) -> String {
        if let total, total >= loaded {
            return "已显示 \(loaded) / 共 \(total) 张"
        }
        return "已显示 \(loaded) 张"
    }

    private func candidate(_ image: RemoteImageInfo, type: ManagedImageType) -> some View {
        let fullURL = client?.remoteImageDisplayURL(image.url) ?? URL(string: image.url)
        let thumbnail = image.thumbnailURL.flatMap { client?.remoteImageDisplayURL($0) ?? URL(string: $0) } ?? fullURL
        let key = selectionKey(type: type, imageID: image.id)
        let isAdded = addedKeys.contains(key)
        let sameTypeSelections = selectedItems.filter { $0.type == type }
        let selectionOrder = batchMode ? sameTypeSelections.firstIndex(where: { $0.id == key }).map { $0 + 1 } : nil
        let isSelected = selectionOrder != nil
        let imageLabel = "\(item.name)_\(type.title)"
        return VStack(spacing: 6) {
            Button {
                if batchMode {
                    toggleSelection(image, type: type)
                } else if let fullURL {
                    preview = ImagePreviewSelection(url: fullURL, thumbnailURL: thumbnail, suggestedName: imageLabel)
                }
            } label: {
                Color.secondary.opacity(0.12)
                    .aspectRatio(type.aspectRatio(for: item.kind), contentMode: .fit)
                    .overlay { CachedImage(url: thumbnail, contentMode: .fit) { Image(systemName: "photo").foregroundStyle(.tertiary) } }
                    .overlay(alignment: .topLeading) {
                        if batchMode {
                            ZStack {
                                Circle()
                                    .fill(isSelected ? Color.accentColor : Color.black.opacity(0.45))
                                Circle()
                                    .strokeBorder(.white.opacity(isSelected ? 0 : 0.85), lineWidth: 1.5)
                                if let selectionOrder {
                                    if type.allowsMultiple {
                                        Text("\(selectionOrder)")
                                            .font(.caption2.bold())
                                            .foregroundStyle(.white)
                                    } else {
                                        Image(systemName: "checkmark")
                                            .font(.caption2.bold())
                                            .foregroundStyle(.white)
                                    }
                                }
                            }
                            .frame(width: 24, height: 24)
                            .padding(6)
                        }
                    }
                    .overlay(alignment: .topTrailing) {
                        if isAdded {
                            Image(systemName: "checkmark.circle.fill")
                                .font(.callout)
                                .foregroundStyle(.white, Color.accentColor)
                                .padding(6)
                        }
                    }
                    .clipShape(.rect(cornerRadius: 8))
                    .overlay {
                        if isSelected {
                            RoundedRectangle(cornerRadius: 8)
                                .strokeBorder(Color.accentColor, lineWidth: 2)
                        }
                    }
            }
            .buttonStyle(.plain)
            .disabled(fullURL == nil)
            .imageSaveContextMenu(
                url: fullURL,
                suggestedName: imageLabel,
                openPreviewLabel: "预览\(type.title)",
                onOpenPreview: fullURL.map { url in
                    { preview = ImagePreviewSelection(url: url, thumbnailURL: thumbnail, suggestedName: imageLabel) }
                }
            )
            .accessibilityLabel(batchMode ? "选择\(type.title)" : "预览\(type.title)")

            VStack(spacing: 2) {
                if let provider = image.providerName, !provider.isEmpty {
                    Text(provider)
                        .font(.caption2.weight(.medium))
                        .lineLimit(1)
                }
                let detail = Self.metadataLine(for: image)
                if !detail.isEmpty {
                    Text(detail)
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                if let rating = Self.ratingLine(for: image) {
                    Text(rating)
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }

            if batchMode {
                Button {
                    toggleSelection(image, type: type)
                } label: {
                    if isSelected {
                        Label(type.allowsMultiple ? "已选 #\(selectionOrder ?? 0)" : "已选", systemImage: "checkmark")
                    } else {
                        Label("选择", systemImage: "plus")
                    }
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(fullURL == nil)
            } else {
                Button {
                    Task { await apply(image, type: type) }
                } label: {
                    if applying == image.id {
                        ProgressView().controlSize(.small)
                    } else if isAdded {
                        Label("已下载", systemImage: "checkmark")
                    } else {
                        Label(type.allowsMultiple ? "添加图片" : "使用此图", systemImage: "arrow.down")
                    }
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(fullURL == nil)
            }
        }
        .disabled(isMutating)
    }

    private var batchSelectionSummary: String {
        guard !selectedItems.isEmpty else { return "已选 0 张" }
        var counts: [(ManagedImageType, Int)] = []
        for type in types {
            let count = selectedItems.filter { $0.type == type }.count
            if count > 0 { counts.append((type, count)) }
        }
        if counts.count <= 1 {
            return "已选 \(selectedItems.count) 张"
        }
        let breakdown = counts.map { "\($0.0.title) \($0.1)" }.joined(separator: " · ")
        return "已选 \(selectedItems.count) 张（\(breakdown)）"
    }

    private var batchDownloadBar: some View {
        let targets = selectedItems
        return VStack(spacing: 0) {
            Divider()
            HStack(spacing: 12) {
                if let progress = batchProgress {
                    ProgressView().controlSize(.small)
                    Text("正在下载 \(progress.current) / \(progress.total)…")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                } else {
                    Text(batchSelectionSummary)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 4)
                if !targets.isEmpty && !isMutating {
                    Button("清空") {
                        selectedItems.removeAll()
                    }
                    .font(.subheadline)
                    .buttonStyle(.borderless)
                }
                Button {
                    Task { await batchApply(targets) }
                } label: {
                    Label("批量下载 (\(targets.count))", systemImage: "arrow.down.circle.fill")
                }
                .buttonStyle(.borderedProminent)
                .disabled(targets.isEmpty || isMutating)
            }
            .padding(.horizontal)
            .padding(.vertical, 10)
            .background(.bar)
        }
    }

    private func selectionKey(type: ManagedImageType, imageID: String) -> String {
        "\(type.rawValue)|\(imageID)"
    }

    private func toggleSelection(_ image: RemoteImageInfo, type: ManagedImageType) {
        let key = selectionKey(type: type, imageID: image.id)
        if let index = selectedItems.firstIndex(where: { $0.id == key }) {
            selectedItems.remove(at: index)
            return
        }
        if !type.allowsMultiple {
            // 单图类型（海报、标志、缩略图等）同一类型只保留最后选中项，避免重复覆盖同一槽位。
            selectedItems.removeAll { $0.type == type }
        }
        selectedItems.append(BatchSelection(type: type, image: image))
    }

    private static func metadataLine(for image: RemoteImageInfo) -> String {
        let dimensions = if let width = image.width, let height = image.height, width > 0, height > 0 { "\(width)×\(height)" } else { "" }
        let language = image.displayLanguage ?? image.language
        return [dimensions, language].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
    }

    private static func ratingLine(for image: RemoteImageInfo) -> String? {
        guard let rating = image.communityRating, rating > 0 else { return nil }
        if image.ratingType?.lowercased() == "likes" {
            return "\(Int(rating.rounded())) 赞"
        }
        let score = "★ " + rating.formatted(.number.precision(.fractionLength(1)))
        if let votes = image.voteCount, votes > 0 {
            return "\(score) · \(votes) 票"
        }
        return score
    }

    private func search(_ query: Query) {
        images = .loading
        totalCount = nil
        nextIndex = nil
        loadingMore = false
        notice = nil
        error = nil
        request = Request(query: query)
    }

    private func loadProviders(for query: Query) async {
        guard let client else { return }
        let targetID = queryTargetItemID(for: query, client: client)
        if let fetched = try? await client.remoteImageProviders(itemID: targetID), !Task.isCancelled {
            providerInfos = fetched
        }
    }

    private func load(_ request: Request) async {
        guard !Task.isCancelled, request == self.request else { return }
        guard let client else {
            if request.offset == 0 { images = .failed("无法连接媒体服务器。") }
            else { error = "无法连接媒体服务器。" }
            loadingMore = false
            return
        }
        let query = request.query
        let targetID = queryTargetItemID(for: query, client: client)
        let limit = Self.pageSize
        let result = await capture {
            try await client.remoteImages(
                itemID: targetID,
                type: query.type.rawValue,
                providerName: query.provider,
                allLanguages: query.allLanguages,
                enableSeriesImages: query.includeSeriesImages,
                startIndex: request.offset,
                limit: limit
            )
        }
        guard !Task.isCancelled, request == self.request else { return }
        loadingMore = false
        switch result {
        case .success(let value):
            if query.provider == nil { providers = value.providers.sorted() }
            if let total = value.totalRecordCount { totalCount = total }
            var current = request.offset == 0 ? [] : images.value ?? []
            var seen = Set(current.map(\.id))
            let unique = value.images.filter { seen.insert($0.id).inserted }
            current.append(contentsOf: unique)
            images = .loaded(current)

            // 分页偏移按服务器返回的条数计算，不能用去重后的网格数量。
            let end = request.offset + value.images.count
            let hasMore = value.totalRecordCount.map { end < $0 } ?? (value.images.count == limit && !unique.isEmpty)
            nextIndex = hasMore && !value.images.isEmpty ? end : nil
        case .failure(let failure):
            if request.offset == 0 { images = .failed(failure.localizedDescription) }
            else { error = "加载更多失败：\(failure.localizedDescription)" }
        }
    }

    private func apply(_ image: RemoteImageInfo, type: ManagedImageType) async {
        guard !isMutating, type == request.query.type else { return }
        guard let client else {
            error = "无法连接媒体服务器。"
            return
        }
        applying = image.id
        error = nil
        notice = nil
        defer { applying = nil }
        do {
            try await client.downloadRemoteImage(itemID: item.id, type: type.rawValue, image: image)
            onApplied()
            addedKeys.insert(selectionKey(type: type, imageID: image.id))
            if type.allowsMultiple {
                notice = "已添加一张\(type.title)，可继续选择或返回调整顺序。"
            } else {
                dismiss()
            }
        } catch {
            self.error = "设置失败：\(error.localizedDescription)"
        }
    }

    private func batchApply(_ targets: [BatchSelection]) async {
        guard !isMutating, !targets.isEmpty else { return }
        guard let client else {
            error = "无法连接媒体服务器。"
            return
        }
        error = nil
        notice = nil
        batchProgress = (1, targets.count)
        defer { batchProgress = nil }
        var succeeded = 0
        var failed = 0
        var lastError: String?
        for (index, target) in targets.enumerated() {
            batchProgress = (index + 1, targets.count)
            do {
                try await client.downloadRemoteImage(itemID: item.id, type: target.type.rawValue, image: target.image)
                succeeded += 1
                addedKeys.insert(target.id)
                selectedItems.removeAll { $0.id == target.id }
            } catch {
                failed += 1
                lastError = error.localizedDescription
            }
        }
        if succeeded > 0 {
            onApplied()
        }
        if succeeded > 0 && failed == 0 {
            notice = "已批量下载 \(succeeded) 张图片，可继续选择或返回查看效果。"
        } else if succeeded > 0 && failed > 0 {
            notice = "已下载 \(succeeded) 张图片，\(failed) 张失败（仍保留选中以便重试）。"
            if let lastError { error = "部分下载失败：\(lastError)" }
        } else if let lastError {
            error = "批量下载失败：\(lastError)"
        }
    }

    private func applyCustomURL(_ rawURL: String, type: ManagedImageType) async {
        guard !isMutating, let client else { return }
        guard let parsed = URL(string: rawURL), parsed.scheme == "http" || parsed.scheme == "https" else {
            error = "请输入有效的 http 或 https 图片链接。"
            return
        }
        applying = rawURL
        error = nil
        notice = nil
        defer { applying = nil }
        do {
            try await client.downloadRemoteImage(itemID: item.id, type: type.rawValue, imageURL: rawURL)
            onApplied()
            if type.allowsMultiple {
                notice = "已通过链接添加\(type.title)。"
            } else {
                dismiss()
            }
        } catch {
            self.error = "下载链接失败：\(error.localizedDescription)"
        }
    }
}
