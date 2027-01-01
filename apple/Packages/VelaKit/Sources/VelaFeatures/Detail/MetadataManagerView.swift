import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

/// 元数据管理的直达目标，供详情页「更多」弹窗一键进入对应子页。
enum MetadataDestination: String, Identifiable {
    case edit, identify, images, subtitles
    var id: String { rawValue }
}

/// 管理员的元数据管理（与 Android 版元数据页一致）：编辑基本信息、识别、图片管理、字幕管理。
/// 只在详情页「更多」菜单中对管理员显示；所有写操作提交到服务器后即对所有客户端生效。
struct MetadataManagerView: View {
    let item: MediaItem
    /// 详情页当前选中的媒体源：字幕管理按它列出与删除外挂字幕。
    let mediaSource: MediaSourceInfo?
    /// 非 nil 时跳过入口列表，直接进入对应管理子页。
    var initialDestination: MetadataDestination? = nil
    /// 有修改时回调，详情页据此重新加载。
    let onChange: () -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            rootContent
                #if os(iOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
                .toolbar {
                    // 直达编辑/识别等子页时，子页会占用 `.confirmationAction`（如「保存」），关闭按钮改放左侧 `.cancellationAction`。
                    ToolbarItem(placement: initialDestination == nil ? .confirmationAction : .cancellationAction) {
                        Button(initialDestination == nil ? "完成" : "关闭") { dismiss() }
                    }
                }
        }
        // 与设置页一致的分组样式，加在导航栈上使推入的子页面经环境继承（macOS 默认的分栏表单不适合这里的长文本与图片）。
        .formStyle(.grouped)
        #if os(macOS)
        // macOS 的 sheet 按内容理想尺寸定大小，表单的理想高度接近 0，不设下限只剩标题栏；
        // 编辑、识别、图片等子页面也在这个导航栈里推入，按其中内容最多的页面取尺寸。
        .frame(minWidth: 560, minHeight: 640)
        #endif
    }

    @ViewBuilder
    private var rootContent: some View {
        switch initialDestination {
        case .edit:
            MetadataEditView(item: item, onChange: onChange)
        case .identify:
            IdentifyView(item: item, onChange: onChange)
        case .images:
            ImageManagerView(item: item, onChange: onChange)
        case .subtitles:
            SubtitleManagerView(item: item, mediaSource: mediaSource, onChange: onChange)
        case nil:
            Form {
                Section {
                    NavigationLink { MetadataEditView(item: item, onChange: onChange) } label: {
                        Label("编辑元数据", systemImage: "pencil")
                    }
                    if MediaServerClient.remoteSearchType(for: item.kind) != nil {
                        NavigationLink { IdentifyView(item: item, onChange: onChange) } label: {
                            Label("识别", systemImage: "magnifyingglass")
                        }
                    }
                    NavigationLink { ImageManagerView(item: item, onChange: onChange) } label: {
                        Label("编辑图片", systemImage: "photo.on.rectangle")
                    }
                    if item.kind.isPlayable {
                        NavigationLink { SubtitleManagerView(item: item, mediaSource: mediaSource, onChange: onChange) } label: {
                            Label("管理字幕", systemImage: "captions.bubble")
                        }
                    }
                } footer: {
                    Text("修改提交到服务器后对所有客户端生效。")
                }
            }
            .navigationTitle(item.name)
        }
    }
}

// MARK: - 编辑

private struct MetadataEditView: View {
    let item: MediaItem
    let onChange: () -> Void
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var metadata: EditableMetadata?
    @State private var original: EditableMetadata?
    @State private var error: String?
    @State private var notice: String?
    @State private var isSaving = false
    @State private var isRefreshing = false
    @State private var confirmRefresh = false

    var body: some View {
        Form {
            if let error {
                Section { Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.red) }
            }
            if let notice {
                Section { Label(notice, systemImage: "checkmark.circle").foregroundStyle(.secondary) }
            }
            if let binding = Binding($metadata) {
                Section("基本信息") {
                    TextField("标题", text: binding.name)
                    TextField("原标题", text: binding.originalTitle)
                    TextField("排序标题", text: binding.sortName)
                    TextField("年份", value: binding.productionYear, format: .number.grouping(.never))
                        #if os(iOS)
                        .keyboardType(.numberPad)
                        #endif
                    TextField("分级", text: binding.officialRating)
                    TextField("评分", value: binding.communityRating, format: .number.precision(.fractionLength(0...1)))
                        #if os(iOS)
                        .keyboardType(.decimalPad)
                        #endif
                }
                Section("简介") {
                    TextField("简介", text: binding.overview, axis: .vertical).lineLimit(4...12)
                }
                Section {
                    TextField("类型", text: listBinding(binding.genres))
                    TextField("标签", text: listBinding(binding.tags))
                    TextField("制片公司", text: listBinding(binding.studios))
                } footer: {
                    Text("多个值用逗号分隔。")
                }
                Section {
                    Toggle("锁定元数据", isOn: binding.lockData)
                } footer: {
                    Text("锁定后服务器刷新元数据时不会覆盖这里的修改。")
                }
                Section {
                    Button { confirmRefresh = true } label: {
                        HStack {
                            Label("从元数据提供方刷新…", systemImage: "arrow.clockwise")
                            Spacer()
                            if isRefreshing { ProgressView() }
                        }
                    }
                    .disabled(isRefreshing || isSaving)
                }
            } else if error == nil {
                ProgressView().frame(maxWidth: .infinity)
            }
        }
        .navigationTitle("编辑元数据")
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                if isSaving {
                    ProgressView()
                } else {
                    Button("保存") { Task { await save() } }.disabled(metadata == nil || metadata == original || isRefreshing)
                }
            }
        }
        .confirmationDialog("刷新元数据", isPresented: $confirmRefresh, titleVisibility: .visible) {
            Button("补充缺失的元数据") { Task { await refresh(kind: .missing) } }
            Button("替换全部元数据（保留图片）") { Task { await refresh(kind: .replaceMetadata) } }
            Button("替换全部元数据与图片", role: .destructive) { Task { await refresh(kind: .replaceAll) } }
            Button("仅扫描文件变更") { Task { await refresh(kind: .scan) } }
        } message: {
            Text(metadata?.lockData == true
                 ? "当前条目已锁定元数据，刷新不会覆盖已锁定的内容。"
                 : "替换全部会覆盖未锁定的字段；任务会在服务器后台执行。")
        }
        .task { await load() }
    }

    private func listBinding(_ list: Binding<[String]>) -> Binding<String> {
        Binding(
            get: { list.wrappedValue.joined(separator: ", ") },
            set: { text in
                list.wrappedValue = text.split(whereSeparator: { $0 == "," || $0 == "，" })
                    .map { $0.trimmingCharacters(in: .whitespaces) }
                    .filter { !$0.isEmpty }
            }
        )
    }

    private func load() async {
        guard original == nil, let client = app.client(forServerID: item.serverID) else { return }
        do {
            let loaded = try await client.editableMetadata(itemID: item.id)
            guard !Task.isCancelled, original == nil else { return }
            metadata = loaded
            original = loaded
        } catch {
            self.error = "读取失败：\(error.localizedDescription)"
        }
    }

    private func save() async {
        guard !isSaving, !isRefreshing, let client = app.client(forServerID: item.serverID),
              let metadata, metadata != original else { return }
        isSaving = true
        error = nil
        notice = nil
        defer { isSaving = false }
        do {
            try await client.updateMetadata(itemID: item.id, metadata)
            original = metadata
            onChange()
            if self.metadata == metadata { dismiss() }
        } catch {
            self.error = "保存失败：\(error.localizedDescription)"
        }
    }

    private func refresh(kind: MetadataRefreshKind) async {
        guard !isRefreshing, let client = app.client(forServerID: item.serverID) else { return }
        isRefreshing = true
        error = nil
        notice = nil
        defer { isRefreshing = false }
        do {
            try await client.refreshMetadata(itemID: item.id, kind: kind)
            notice = "已提交刷新任务，服务器正在后台更新元数据，稍后自动同步。"
            onChange()
            // 服务器 QueueRefresh 为异步队列执行；短暂等待后在用户未做本地修改时同步一次最新字段。
            try? await Task.sleep(for: .seconds(3))
            if !Task.isCancelled, metadata == original, let refreshed = try? await client.editableMetadata(itemID: item.id),
               !Task.isCancelled, metadata == original {
                metadata = refreshed
                original = refreshed
            }
        } catch {
            self.error = "刷新失败：\(error.localizedDescription)"
        }
    }
}

// MARK: - 识别

private struct IdentifyView: View {
    let item: MediaItem
    let onChange: () -> Void
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var year: Int?
    /// 外部 ID 输入框，来自服务器的 `ExternalIdInfos`（含插件提供方）；取不到时退回 TMDB / IMDb。
    @State private var idFields: [ExternalIDInfo] = []
    /// 提供方键 → 输入的 ID。
    @State private var ids: [String: String] = [:]
    @State private var loadedFields = false
    @State private var isLocked = false
    @State private var results: LoadState<[RemoteMetadataResult]> = .idle
    @State private var replaceImages = true
    @State private var pending: RemoteMetadataResult?
    @State private var isApplying = false
    @State private var notice: String?
    @State private var error: String?

    var body: some View {
        Form {
            if isLocked {
                Section {
                    Label("当前条目已锁定元数据，识别后服务器可能不会覆盖已锁定的内容，可先在「编辑元数据」中关闭锁定。", systemImage: "lock.fill")
                        .foregroundStyle(.orange)
                }
            }
            if isApplying {
                Section {
                    HStack(spacing: 12) {
                        ProgressView()
                        Text("正在应用识别结果并由服务器拉取元数据与图片，请稍候…")
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                    }
                }
            }
            if let notice {
                Section { Label(notice, systemImage: "checkmark.circle").foregroundStyle(.secondary) }
            }
            if let error {
                Section { Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.red) }
            }
            Section {
                TextField("名称", text: $name)
                TextField("年份", value: $year, format: .number.grouping(.never))
                ForEach(idFields) { field in
                    TextField(Self.label(field), text: Binding(get: { ids[field.id] ?? "" }, set: { ids[field.id] = $0 }))
                        .autocorrectionDisabled()
                }
                Button("搜索", systemImage: "magnifyingglass") { Task { await search() } }
                    .disabled(isApplying || (name.trimmingCharacters(in: .whitespaces).isEmpty && filledIDs.isEmpty))
            } footer: {
                Text("按名称与年份搜索，或填写外部 ID 精确匹配。")
            }
            .disabled(isApplying)
            Section {
                Toggle("替换现有图片", isOn: $replaceImages)
                    .disabled(isApplying)
            }
            switch results {
            case .loaded(let list) where list.isEmpty:
                Section { Text("没有找到匹配的条目").foregroundStyle(.secondary) }
            case .loaded(let list):
                Section("搜索结果") {
                    ForEach(list) { result in
                        Button { pending = result } label: {
                            ResultRow(
                                result: result,
                                previewURL: result.imageURL.flatMap { app.client(forServerID: item.serverID)?.remoteImageDisplayURL($0.absoluteString) ?? $0 }
                            )
                        }
                        .buttonStyle(.plain)
                        .disabled(isApplying)
                    }
                }
            case .loading:
                Section { ProgressView().frame(maxWidth: .infinity) }
            case .failed(let message):
                Section { Label(message, systemImage: "exclamationmark.triangle").foregroundStyle(.secondary) }
            case .idle:
                EmptyView()
            }
        }
        .navigationTitle("识别")
        .toolbar {
            if isApplying {
                ToolbarItem(placement: .confirmationAction) { ProgressView() }
            }
        }
        .onAppear {
            if name.isEmpty {
                name = item.name
                year = item.productionYear
            }
        }
        .task { await loadFields() }
        .confirmationDialog(
            "将「\(item.name)」识别为「\(pending?.name ?? "")」？",
            isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }),
            titleVisibility: .visible
        ) {
            Button("应用") { if let pending { Task { await apply(pending) } } }
        } message: {
            Text("服务器会按新的外部 ID 重新获取元数据\(replaceImages ? "并替换图片" : "")。")
        }
    }

    private func search() async {
        guard !isApplying, let client = app.client(forServerID: item.serverID) else { return }
        error = nil
        notice = nil
        results = .loading
        let providerIDs = filledIDs
        let (itemID, kind, name, year) = (item.id, item.kind, name, year)
        results = LoadState(await capture {
            try await client.remoteMetadataSearch(itemID: itemID, kind: kind, name: name, year: year, providerIDs: providerIDs)
        })
    }

    private var filledIDs: [String: String] {
        ids.compactMapValues { value in
            let trimmed = value.trimmingCharacters(in: .whitespaces)
            return trimmed.isEmpty ? nil : trimmed
        }
    }

    /// 「TMDB Id」；Jellyfin 同一提供方有多种实体类型时附上类型（如「TheMovieDb Id · Movie」）。
    private static func label(_ field: ExternalIDInfo) -> String {
        let base = "\(field.name ?? field.key ?? "") Id"
        guard let type = field.type, !type.isEmpty else { return base }
        return "\(base) · \(type)"
    }

    /// 取外部 ID 输入框并预填条目现有的 ID（映射时键已转小写，按小写匹配）。只在首次出现时执行。
    private func loadFields() async {
        guard !loadedFields, let client = app.client(forServerID: item.serverID) else { return }
        loadedFields = true
        async let fetchedFields = try? client.externalIDInfos(itemID: item.id)
        async let fetchedMeta = try? client.editableMetadata(itemID: item.id)
        var fields = await fetchedFields ?? []
        isLocked = await fetchedMeta?.lockData ?? false
        if fields.isEmpty {
            fields = [ExternalIDInfo(name: "TMDB", key: "Tmdb"), ExternalIDInfo(name: "IMDb", key: "Imdb")]
        }
        // Jellyfin 可能对同一键返回多种实体类型，ID 只按键提交，同键只保留一个输入框。
        var seen: Set<String> = []
        idFields = fields.filter { seen.insert($0.id.lowercased()).inserted }
        for field in idFields where ids[field.id] == nil {
            ids[field.id] = item.providerIDs[field.id.lowercased()] ?? ""
        }
    }

    private func apply(_ result: RemoteMetadataResult) async {
        guard !isApplying, let client = app.client(forServerID: item.serverID) else { return }
        isApplying = true
        error = nil
        notice = nil
        let startedAt = ContinuousClock.now
        defer { isApplying = false }
        do {
            try await client.applyRemoteMetadata(itemID: item.id, result: result, replaceAllImages: replaceImages)
            onChange()
            dismiss()
        } catch let apiError as APIError where apiError.isConnectionTimeoutOrDrop && (ContinuousClock.now - startedAt) >= .seconds(10) {
            // Jellyfin ApplySearchCriteria 使用 CancellationToken.None 同步执行刮削与图片下载；
            // 若反向代理或客户端在较长等待后断开 socket，服务端通常仍在后台继续完成。
            notice = "识别请求已发送，但等待服务器完成时连接超时或断开。服务器通常仍在后台继续拉取元数据与图片，请稍候返回详情页查看。"
            onChange()
        } catch {
            self.error = "应用失败：\(error.localizedDescription)"
        }
    }

    private struct ResultRow: View {
        let result: RemoteMetadataResult
        let previewURL: URL?

        var body: some View {
            HStack(alignment: .top, spacing: 12) {
                RemoteArtwork(url: previewURL, placeholderSymbol: "film")
                    .frame(width: 50, height: 75)
                    .clipShape(.rect(cornerRadius: 6))
                VStack(alignment: .leading, spacing: 3) {
                    Text([result.name, result.year.map(String.init)].compactMap { $0 }.joined(separator: " · "))
                        .font(.subheadline.weight(.semibold))
                    if let provider = result.providerName {
                        Text(provider).font(.caption).foregroundStyle(.secondary)
                    }
                    if let overview = result.overview {
                        Text(overview).font(.caption).foregroundStyle(.secondary).lineLimit(3)
                    }
                }
            }
            .contentShape(.rect)
        }
    }
}

// MARK: - 字幕

private struct SubtitleManagerView: View {
    let item: MediaItem
    let mediaSource: MediaSourceInfo?
    let onChange: () -> Void
    @Environment(AppModel.self) private var app
    @State private var language = "chi"
    @State private var results: LoadState<[RemoteSubtitle]> = .idle
    @State private var downloading: String?
    @State private var deleted: Set<Int> = []
    @State private var pendingDelete: MediaStreamInfo?
    @State private var message: String?

    /// 常用字幕语言（ISO 639-2，与服务器字幕插件一致）。
    private static let languages: [(String, String)] = [("chi", "中文"), ("eng", "英语"), ("jpn", "日语"), ("kor", "韩语"), ("fre", "法语"), ("ger", "德语"), ("spa", "西班牙语")]

    private var externalSubtitles: [MediaStreamInfo] {
        (mediaSource?.subtitleStreams ?? []).filter { $0.isExternal == true && !deleted.contains($0.index) }
    }

    var body: some View {
        Form {
            if let message {
                Section { Label(message, systemImage: "info.circle") }
            }
            Section {
                if externalSubtitles.isEmpty {
                    Text("没有外挂字幕").foregroundStyle(.secondary)
                }
                ForEach(externalSubtitles, id: \.index) { stream in
                    HStack {
                        Text(stream.displayTitle ?? stream.title ?? "字幕 \(stream.index)")
                        Spacer()
                        Button("删除", systemImage: "trash", role: .destructive) { pendingDelete = stream }
                            .labelStyle(.iconOnly)
                            .buttonStyle(.borderless)
                    }
                }
            } header: {
                Text("外挂字幕")
            } footer: {
                Text("内嵌字幕属于视频文件，不能在这里删除。")
            }
            Section("在线搜索") {
                Picker("语言", selection: $language) {
                    ForEach(Self.languages, id: \.0) { Text($0.1).tag($0.0) }
                }
                Button("搜索", systemImage: "magnifyingglass") { Task { await search() } }
                switch results {
                case .loaded(let list) where list.isEmpty:
                    Text("没有找到字幕").foregroundStyle(.secondary)
                case .loaded(let list):
                    ForEach(list) { subtitle in
                        Button { Task { await download(subtitle) } } label: {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(subtitle.name ?? subtitle.id).lineLimit(2)
                                    Text([subtitle.providerName, subtitle.format, subtitle.isHashMatch == true ? "哈希匹配" : nil,
                                          subtitle.downloadCount.map { "\($0) 次下载" }].compactMap { $0 }.joined(separator: " · "))
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                                Spacer()
                                if downloading == subtitle.id { ProgressView() }
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        .disabled(downloading != nil)
                    }
                case .loading:
                    ProgressView().frame(maxWidth: .infinity)
                case .failed(let message):
                    Label(message, systemImage: "exclamationmark.triangle").foregroundStyle(.secondary)
                case .idle:
                    EmptyView()
                }
            }
        }
        .navigationTitle("字幕")
        .confirmationDialog("删除字幕「\(pendingDelete?.displayTitle ?? "")」？", isPresented: Binding(get: { pendingDelete != nil }, set: { if !$0 { pendingDelete = nil } }), titleVisibility: .visible) {
            Button("删除", role: .destructive) { if let stream = pendingDelete { Task { await delete(stream) } } }
        } message: {
            Text("将删除服务器上的字幕文件。")
        }
    }

    private func search() async {
        guard let client = app.client(forServerID: item.serverID) else { return }
        results = .loading
        results = LoadState(await capture {
            try await client.searchRemoteSubtitles(itemID: item.id, mediaSourceID: mediaSource?.id, language: language)
        })
    }

    private func download(_ subtitle: RemoteSubtitle) async {
        guard let client = app.client(forServerID: item.serverID) else { return }
        downloading = subtitle.id
        defer { downloading = nil }
        do {
            try await client.downloadRemoteSubtitle(itemID: item.id, subtitleID: subtitle.id)
            message = "已下载「\(subtitle.name ?? subtitle.id)」，服务器刷新后出现在字幕列表中"
            onChange()
        } catch {
            message = "下载失败：\(error.localizedDescription)"
        }
    }

    private func delete(_ stream: MediaStreamInfo) async {
        guard let client = app.client(forServerID: item.serverID) else { return }
        do {
            try await client.deleteSubtitle(itemID: item.id, mediaSourceID: mediaSource?.id, streamIndex: stream.index)
            deleted.insert(stream.index)
            message = "已删除字幕"
            onChange()
        } catch {
            message = "删除失败：\(error.localizedDescription)"
        }
    }
}
