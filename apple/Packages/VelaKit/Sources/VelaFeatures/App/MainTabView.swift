import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

public enum AppTab: String, Hashable, Sendable {
    case home, media, favorites, settings, discover, subscriptions, search
}

extension FocusedValues {
    /// 当前窗口的主导航选择；macOS「前往」菜单的快捷键（⌘1… / ⌘F）通过它切换标签。
    @Entry public var selectedTab: Binding<AppTab>?
    /// 聚焦搜索页输入框（macOS ⌘F 已处于搜索页时也能立即重新聚焦）。
    @Entry public var focusSearch: (@MainActor () -> Void)?
}

/// 主导航外壳，按平台原生形态适配：
/// - **iPhone 与 iPad**：系统 `TabView` 底部悬浮 Liquid Glass 标签栏（下滑自动收起，参考 SenPlayer），
///   5 项顺序与 Android 一致：首页 / 我的媒体 / 收藏 / 设置 / 搜索；发现与订阅收纳在「设置 → 探索」。
///   iPad 全屏与台前调度窄窗均保持底部悬浮玻璃标签栏，各页内再恢复真实宽度档用于宽屏版式。
/// - **macOS**：`NavigationSplitView` 原生侧边栏（含服务器切换与条目数量角标），独立设置窗口（⌘,）。
/// 各页的数据刷新由 `.task(id:)` 按服务器触发，不依赖出现事件。
struct MainTabView: View {
    #if DEBUG
    @MainActor private static var didOpenDebugPlayURL = false
    #endif
    @Environment(AppModel.self) private var app
    @Environment(\.playMedia) private var playMedia
    @SceneStorage("selectedTab") private var selection: AppTab = .home
    /// 每个标签各自的导航记录（切换标签不影响其他标签的返回 / 前进）。
    @State private var histories: [AppTab: NavigationHistory] = Dictionary(
        uniqueKeysWithValues: [AppTab.home, .media, .favorites, .settings, .discover, .subscriptions, .search].map { ($0, NavigationHistory()) }
    )
    /// 窗口级首页数据模型：macOS 切换标签重建视图时保留已加载的轮播海报，避免切回首页自动重抽。
    @State private var homeModel = HomeModel()
    /// 窗口级搜索数据模型：切出并切回搜索页时保留推荐与搜索结果，同时隔离输入框按键状态与结果渲染树。
    @State private var searchModel = SearchModel()
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var sizeClass
    #else
    @State private var counts = SidebarCounts()
    @State private var columnVisibility: NavigationSplitViewVisibility = .all
    #endif

    var body: some View {
        shell
            .focusedSceneValue(\.selectedTab, $selection)
            .focusedSceneValue(\.navigationHistory, histories[selection])
            // 恢复到当前平台不存在的标签（macOS 的设置、iOS 的发现 / 订阅）时回到首页。
            .onAppear {
                if !isAvailable(selection) { selection = .home }
                #if DEBUG
                // 仅 Debug：`VELA_DEBUG_TAB=<AppTab>` 指定启动标签；`VELA_DEBUG_OPEN_ITEM` 由首页处理
                // （见 `HomeView.openDebugLaunchItem`），需先切到首页。用于真机命令行启动后截图验收。
                let environment = ProcessInfo.processInfo.environment
                if let tab = environment["VELA_DEBUG_TAB"].flatMap(AppTab.init(rawValue:)), isAvailable(tab) {
                    selection = tab
                } else if environment["VELA_DEBUG_OPEN_ITEM"] != nil {
                    selection = .home
                }
                // `VELA_DEBUG_PLAY_URL`：直接播放该地址（可配合 `VELA_DEBUG_ENGINE` 指定内核），
                // 用公开测试片源验证内核，不触碰服务器上的播放记录。
                // macOS 上 `onAppear` 会触发两次，只打开一次播放器。
                if !Self.didOpenDebugPlayURL, let url = environment["VELA_DEBUG_PLAY_URL"].flatMap(URL.init(string:)) {
                    Self.didOpenDebugPlayURL = true
                    playMedia(PlaybackRequest(target: .url(url), title: url.lastPathComponent))
                }
                #endif
            }
            #if os(macOS)
            // 切换服务器或标签时刷新侧边栏数量（例如在详情页收藏后回到侧边栏）。
            .task(id: CountsKey(server: app.servers.activeServer?.id, accessible: app.isActiveServerAccessible, tab: selection)) {
                // 私密服务器未解锁时不在侧边栏透露内容数量（与 `PrivacyGate` 一致）。
                guard app.isActiveServerAccessible, let client = app.activeClient else {
                    counts = SidebarCounts()
                    return
                }
                counts = await SidebarCounts.load(client: client)
            }
            #endif
    }

    #if os(iOS)
    /// 底部悬浮 Liquid Glass 标签栏（下滑自动收起）：iPhone 与 iPad（含横屏全屏与窄分屏）统一采用底部悬浮 5 项底栏
    /// （参考 SenPlayer），避免顶部系统标签栏 / 侧边栏切换器遮挡首页全幅头图；各页内部再恢复真实 `horizontalSizeClass`。
    private var shell: some View {
        // 无网络时只保留首页（显示已下载内容）与设置，与 Android 版一致。
        let online = app.network.isOnline
        return TabView(selection: $selection) {
            Tab("首页", systemImage: "house", value: AppTab.home) { page(.home) }
            if online {
                Tab("我的媒体", systemImage: "play.square.stack", value: AppTab.media) { page(.media) }
                Tab("收藏", systemImage: "heart", value: AppTab.favorites) { page(.favorites) }
            }
            Tab("设置", systemImage: "gearshape", value: AppTab.settings) { page(.settings) }
            if online {
                Tab(value: AppTab.search, role: .search) { page(.search) }
            }
        }
        .tabBarMinimizeBehavior(.onScrollDown)
        .environment(\.horizontalSizeClass, .compact)
        .onChange(of: online) { _, isOnline in
            if !isOnline, selection != .home, selection != .settings { selection = .home }
        }
    }
    #else
    /// 系统侧边栏容器 + 自绘内容。系统在工具栏提供显示 / 隐藏边栏按钮，各页不再画自己的边栏按钮。
    private var shell: some View {
        let toggle = {
            withAnimation(.snappy) { columnVisibility = columnVisibility == .detailOnly ? .all : .detailOnly }
        }
        return NavigationSplitView(columnVisibility: $columnVisibility) {
            SidebarPanel(selection: $selection, counts: counts)
                .navigationSplitViewColumnWidth(min: 200, ideal: 230, max: 280)
        } detail: {
            tabs
        }
        .focusedSceneValue(\.toggleSidebar, toggle)
    }

    /// 仅渲染当前选中的标签页（各标签导航栈保存在 `histories` 中，切换回来自动恢复路径）。
    /// 不再用 `ZStack + opacity(0)` 叠放多个 `NavigationStack`：SwiftUI 会收集隐藏子视图的 `.toolbar` / `.navigationTitle` / `.searchable`，
    /// 导致首页的「首页 / 电影 / 剧集」及下载按钮等工具栏项泄漏到所有其他标签页。
    private var tabs: some View {
        page(selection)
            .id(selection)
    }

    private struct CountsKey: Hashable {
        var server: SavedServer.ID?
        var accessible: Bool
        var tab: AppTab
    }
    #endif

    @ViewBuilder
    private func page(_ tab: AppTab) -> some View {
        #if os(iOS)
        pageContent(tab)
            .environment(\.horizontalSizeClass, sizeClass)
            .environment(histories[tab])
        #else
        pageContent(tab).environment(histories[tab])
        #endif
    }

    @ViewBuilder
    private func pageContent(_ tab: AppTab) -> some View {
        switch tab {
        case .home: PrivacyGate { HomeView(model: homeModel) }.measuresVelaLayout()
        case .media: PrivacyGate { MyMediaView() }.measuresVelaLayout()
        case .favorites: PrivacyGate { FavoritesView() }.measuresVelaLayout()
        case .discover: DiscoverView().measuresVelaLayout()
        case .subscriptions: SubscriptionsView().measuresVelaLayout()
        case .search: PrivacyGate { SearchView(model: searchModel) }.measuresVelaLayout()
        case .settings: SettingsView()
        }
    }

    private func isAvailable(_ tab: AppTab) -> Bool {
        switch tab {
        case .settings:
            #if os(iOS)
            true
            #else
            false
            #endif
        case .discover, .subscriptions:
            #if os(iOS)
            false
            #else
            true
            #endif
        default: true
        }
    }
}
