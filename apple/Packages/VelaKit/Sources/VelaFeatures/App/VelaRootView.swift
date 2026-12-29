import SwiftUI
import VelaDesignSystem

/// 应用根视图：没有服务器时进入引导，否则进入主界面。负责注入播放入口与布局环境。
public struct VelaRootView: View {
    @Environment(AppModel.self) private var app
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var sizeClass
    #endif
    @Environment(\.scenePhase) private var scenePhase

    public init() {}

    private var posterDisplay: PosterDisplayOptions {
        let prefs = app.libraryPreferences
        return PosterDisplayOptions(
            titleAlignment: prefs.titleAlignment == .leading ? .leading : .center,
            showRating: prefs.showRating,
            showPlayedMark: prefs.showPlayedMark,
            showUnplayedCount: prefs.showUnplayedCount
        )
    }

    public var body: some View {
        @Bindable var app = app
        @Bindable var updateChecker = app.updateChecker
        Group {
            if app.servers.servers.isEmpty {
                OnboardingView()
            } else if let server = app.servers.activeServer, server.kind == .navidrome {
                MusicSpace(server: server).id(server.id)
            } else {
                MainTabView()
            }
        }
        .tint(VelaTheme.accent)
        .preferredColorScheme(app.appPreferences.appearance.colorScheme)
        .velaPlaybackEnvironment()
        .environment(\.posterDisplay, posterDisplay)
        #if os(iOS)
        .environment(\.isCompactLayout, sizeClass == .compact)
        .fullScreenCover(item: $app.presentedPlayback) { request in
            // 从画中画恢复（或再次播放画中画中的同一条目）时复用原会话。
            let resuming = app.pictureInPictureSession.flatMap { $0.request.id == request.id ? $0 : nil }
            PlayerScreen(request: request, resuming: resuming)
        }
        #endif
        .overlay(alignment: .top) {
            VStack(spacing: 8) {
                LineSwitchBanner().animation(.snappy, value: app.lineRouter.notice)
                AppToastBanner().animation(.snappy, value: app.toast)
            }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { app.lineRouter.appDidBecomeActive() }
        }
        .task {
            await app.updateChecker.checkOnLaunchIfNeeded()
        }
        .sheet(item: $updateChecker.launchPromptRelease) { release in
            AppUpdatePromptSheet(
                release: release,
                currentVersion: app.updateChecker.currentVersion,
                onIgnore: { app.updateChecker.ignoreVersion(release.version) }
            )
        }
        .onChange(of: app.servers.activeServer) { _, _ in
            app.reconcileMusicSession()
            app.reconcilePrivateVideoSession()
        }
        .onChange(of: app.isActiveServerAccessible) { _, _ in
            app.reconcileMusicSession()
            app.reconcilePrivateVideoSession()
        }
        #if os(iOS)
        // iOS / iPadOS 使用窗口级不透明空白遮罩，同时覆盖主界面、全屏播放器与弹窗。
        .velaPrivacyCurtain()
        #else
        // 进入多任务切换器时遮挡私密服务器内容，防止快照泄露。
        .overlay {
            if scenePhase != .active, app.servers.activeServer?.isPrivate == true {
                Rectangle().fill(.regularMaterial).ignoresSafeArea()
            }
        }
        #endif
    }
}

extension View {
    /// 注入播放入口：iPhone / iPad 设置全屏覆盖的播放请求，macOS 打开播放器窗口。
    /// 任何可能发起播放的场景根视图（主窗口、macOS 设置窗口）都需要调用。
    public func velaPlaybackEnvironment() -> some View {
        modifier(PlaybackEnvironmentModifier())
    }
}

private struct PlaybackEnvironmentModifier: ViewModifier {
    @Environment(AppModel.self) private var app
    #if os(macOS)
    @Environment(\.openWindow) private var openWindow
    #endif

    func body(content: Content) -> some View {
        content.environment(\.playMedia, action)
    }

    private var action: PlayMediaAction {
        #if os(macOS)
        let app = app
        let openWindow = openWindow
        return PlayMediaAction { request in
            app.openMacPlayer(request)
            openWindow(id: PlayerScreen.windowID)
        }
        #else
        let app = app
        return PlayMediaAction { request in app.present(request) }
        #endif
    }
}

/// 线路自动切换 / 全部失联的提示条，3 秒后自动收起。
private struct LineSwitchBanner: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        if let notice = app.lineRouter.notice {
            Label {
                VStack(alignment: .leading, spacing: 2) {
                    Text(notice.isFailure ? "\(notice.serverName) 的所有线路都无法连接" : "\(notice.serverName) 已切换到「\(notice.lineName)」")
                        .font(.subheadline.weight(.semibold))
                    Text(notice.isFailure ? "将继续使用「\(notice.lineName)」，网络恢复后自动重试" : notice.reason.text)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            } icon: {
                Image(systemName: notice.isFailure ? "exclamationmark.triangle.fill" : "arrow.triangle.branch")
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .velaGlassPill(interactive: true)
            .padding(.top, 8)
            .transition(.move(edge: .top).combined(with: .opacity))
            .onTapGesture { app.lineRouter.dismissNotice() }
            .task(id: notice.id) {
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled, app.lineRouter.notice?.id == notice.id { app.lineRouter.dismissNotice() }
            }
            .accessibilityAddTraits(.updatesFrequently)
        }
    }
}

/// 应用级轻量提示条（图片保存等），2.4 秒后自动收起。
private struct AppToastBanner: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        if let toast = app.toast {
            Label {
                Text(toast.message)
                    .font(.subheadline.weight(.medium))
            } icon: {
                Image(systemName: toast.symbol)
                    .foregroundStyle(toast.isError ? .orange : .green)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .velaGlassPill(interactive: true)
            .padding(.top, 8)
            .transition(.move(edge: .top).combined(with: .opacity))
            .onTapGesture { app.dismissToast() }
            .task(id: toast.id) {
                try? await Task.sleep(for: .milliseconds(2400))
                if !Task.isCancelled, app.toast?.id == toast.id { app.dismissToast() }
            }
            .accessibilityAddTraits(.updatesFrequently)
        }
    }
}
