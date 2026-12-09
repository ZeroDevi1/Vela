import SwiftUI
import VelaFeatures

/// 应用入口：只负责 Scene 组织与依赖创建，业务代码在 VelaKit 包中。
@main
struct VelaApp: App {
    @State private var app = AppModel()
    #if os(iOS)
    /// 播放器横竖屏锁定需要由 App 代理返回当前允许的方向。
    @UIApplicationDelegateAdaptor(VelaAppDelegate.self) private var appDelegate
    #endif

    var body: some Scene {
        WindowGroup {
            VelaRootView()
                .environment(app)
                #if os(macOS)
                // 侧边栏约 220pt + 内容区合理桌面展示宽度；保持桌面留白与网格密度平衡。
                .frame(minWidth: 880, minHeight: 580)
                #endif
        }
        #if os(macOS)
        .defaultSize(width: 1280, height: 800)
        .windowResizability(.contentMinSize)
        .windowToolbarStyle(.unified(showsTitle: false))
        .commands {
            VelaCommands()
            PlayerCommands()
        }
        #endif

        #if os(macOS)
        // macOS 播放器使用单一可复用独立窗口，可与浏览窗口并排、单独全屏；点击不同视频原地切片不重复开窗。
        Window("播放器", id: PlayerScreen.windowID) {
            if let presentation = app.macPlayerPresentation {
                PlayerScreen(request: presentation.request)
                    .id(presentation.id)
                    .environment(app)
                    .preferredColorScheme(app.appPreferences.appearance.colorScheme)
            }
        }
        .windowStyle(.hiddenTitleBar)
        // 不恢复上次退出时开着的播放器窗口：否则下次启动会自动重新起播（还会写入服务器播放记录）。
        .restorationBehavior(.disabled)
        .defaultSize(width: 1280, height: 720)
        .windowResizability(.contentMinSize)

        // macOS 图片预览使用单一可复用独立窗口，复用原生窗口栏关闭与全屏，避免 sheet 弹窗黑边与自绘关闭按钮。
        Window("图片预览", id: ImagePreviewWindow.windowID) {
            if let presentation = app.macImagePreviewPresentation {
                ImagePreviewWindow(selection: presentation.selection)
                    .id(presentation.id)
                    .environment(app)
            }
        }
        .windowStyle(.hiddenTitleBar)
        .restorationBehavior(.disabled)
        .defaultSize(width: 960, height: 640)
        .windowResizability(.contentMinSize)

        Settings {
            // `velaPlaybackEnvironment()` 自身读取 `AppModel`，必须位于 `.environment(app)` 之内（先写），
            // 否则修饰符拿不到环境对象，打开设置窗口即崩溃（No Observable object of type AppModel）。
            SettingsView()
                .velaPlaybackEnvironment()
                .environment(app)
        }
        // 窗口尺寸跟随内容（`MacSettingsView` 固定 680×620）：否则会沿用旧版设置页留下的较小窗口尺寸，
        // 内容比窗口高时居中显示，顶部的标签栏与首个分组被裁掉。
        .windowResizability(.contentSize)
        #endif
    }
}
