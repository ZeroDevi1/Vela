import SwiftUI
import VelaCore
import VelaDesignSystem
import VelaNetwork

extension FocusedValues {
    /// macOS「显示 / 隐藏边栏」菜单项作用于当前窗口。
    @Entry var toggleSidebar: (() -> Void)?
}

#if os(macOS)
/// Mac 原生侧边栏：采用 `List(selection:)` 桌面紧凑密度与系统高亮语义，支持键盘方向键导航；
/// 顶部轻量品牌标识，主体按「主导航 / 媒体库 / 服务器」分组，并内置添加服务器入口，避免各页工具栏重复堆叠。
struct SidebarPanel: View {
    @Binding var selection: AppTab
    let counts: SidebarCounts
    @Environment(AppModel.self) private var app
    @State private var isAddingServer = false

    var body: some View {
        List(selection: $selection) {
            Section {
                navRow(.home, "首页", "house", count: counts.resume)
                navRow(.search, "搜索", "magnifyingglass")
            }

            Section("媒体库") {
                navRow(.media, "我的媒体", "play.square.stack", count: counts.libraries)
                navRow(.favorites, "收藏", "heart", count: counts.favorites)
                navRow(.discover, "发现", "safari")
                navRow(.subscriptions, "订阅", "calendar")
            }

            if !app.servers.servers.isEmpty {
                Section {
                    ForEach(app.servers.servers) { server in
                        SidebarServerRow(server: server, isActive: server.id == app.servers.activeServer?.id) {
                            app.servers.activate(server.id)
                        }
                        .listRowInsets(EdgeInsets(top: 2, leading: 4, bottom: 2, trailing: 4))
                    }
                } header: {
                    HStack {
                        Text("服务器")
                        Spacer(minLength: 0)
                        Button {
                            isAddingServer = true
                        } label: {
                            Image(systemName: "plus")
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(.secondary)
                        }
                        .buttonStyle(.plain)
                        .help("添加服务器")
                        .accessibilityLabel("添加服务器")
                    }
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaInset(edge: .top, spacing: 0) {
            HStack(spacing: 8) {
                Image("VelaMark", bundle: .main)
                    .resizable()
                    .scaledToFit()
                    .frame(width: 20, height: 20)
                    .accessibilityHidden(true)
                Text("Vela")
                    .font(.headline.weight(.bold))
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 16)
            .padding(.top, 6)
            .padding(.bottom, 8)
        }
        .sheet(isPresented: $isAddingServer) { AddServerView() }
    }

    @ViewBuilder
    private func navRow(_ tab: AppTab, _ title: String, _ symbol: String, count: Int? = nil) -> some View {
        let label = Label(title, systemImage: symbol)
            .tag(tab)
        if let count, count > 0 {
            label.badge(count)
        } else {
            label
        }
    }
}

private struct SidebarServerRow: View {
    let server: SavedServer
    let isActive: Bool
    let activate: () -> Void
    @Environment(AppModel.self) private var app
    @State private var hovering = false

    var body: some View {
        Button(action: activate) {
            HStack(spacing: 9) {
                CachedImage(url: app.client(forServerID: server.id)?.userImageURL) {
                    ZStack {
                        Circle().fill(VelaTheme.accent.opacity(0.22))
                        Text(server.displayName.prefix(1))
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(VelaTheme.accent)
                    }
                }
                .frame(width: 24, height: 24)
                .clipShape(.circle)

                VStack(alignment: .leading, spacing: 1) {
                    Text(server.displayName)
                        .font(.callout.weight(isActive ? .semibold : .regular))
                        .foregroundStyle(isActive ? .primary : .secondary)
                        .lineLimit(1)
                    Text(isActive ? "已连接" : server.kind.displayName)
                        .font(.caption2)
                        .foregroundStyle(.tertiary)
                        .lineLimit(1)
                }

                Spacer(minLength: 0)

                if server.isPrivate {
                    Image(systemName: "lock.fill")
                        .font(.caption2)
                        .foregroundStyle(.tertiary)
                }
                if isActive {
                    Circle()
                        .fill(VelaTheme.accent)
                        .frame(width: 6, height: 6)
                        .accessibilityHidden(true)
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 5)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(isActive ? Color.primary.opacity(0.08) : (hovering ? Color.primary.opacity(0.04) : .clear))
            )
            .contentShape(.rect(cornerRadius: 8, style: .continuous))
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .accessibilityAddTraits(isActive ? .isSelected : [])
        .accessibilityHint(isActive ? "" : "切换到该服务器")
    }
}

/// 侧边栏条目右侧的数量：继续观看、媒体库、收藏。单项请求失败时该项不显示（nil），不影响其他项。
struct SidebarCounts {
    var resume: Int?
    var libraries: Int?
    var favorites: Int?

    static func load(client: MediaServerClient) async -> SidebarCounts {
        async let resume = try? client.resume(limit: 1).total
        async let libraries = try? client.userViews().count
        async let favorites = try? client.items(ItemQuery(
            includeItemTypes: ["Movie", "Series", "Episode"], recursive: true, limit: 1, isFavorite: true
        )).total
        return await SidebarCounts(resume: resume, libraries: libraries, favorites: favorites)
    }
}
#endif
