#if os(iOS)
import QuartzCore
import SwiftUI
import UIKit

/// 移动端（iOS / iPadOS）窗口级后台隐私遮罩控制器。
///
/// 使用独立高优先级 `UIWindow`（层级高于 `.alert`）覆盖所属 `UIWindowScene`，
/// 在 `UIScene` / `UIApplication` 失活与切后台通知里同步呈现不透明空白页，
/// 同时遮盖主界面、全屏播放器（`.fullScreenCover`）、图片预览与各类 `.sheet` 弹窗，
/// 避免 SwiftUI `scenePhase` 异步滞后或半透明材质导致多任务快照泄露画面。
@MainActor
final class PrivacyCurtainController: NSObject {
    static let shared = PrivacyCurtainController()

    private var isStarted = false
    private var shouldProtectProvider: (@MainActor () -> Bool)?
    private var appearanceProvider: (@MainActor () -> AppPreferences.AppearanceMode)?
    /// 每个 `UIWindowScene` 维护一张独立遮罩窗口，兼容 iPad 多窗口 / 分屏 / 台前调度。
    private var windows: [ObjectIdentifier: UIWindow] = [:]
    /// 已收到失活或切后台通知、尚未重新激活的场景集合（`willDeactivate` 时 `activationState` 仍为 `.foregroundActive`）。
    private var inactiveScenes: Set<ObjectIdentifier> = []

    private override init() {
        super.init()
    }

    func configure(
        shouldProtect: @escaping @MainActor () -> Bool,
        appearance: @escaping @MainActor () -> AppPreferences.AppearanceMode
    ) {
        shouldProtectProvider = shouldProtect
        appearanceProvider = appearance
        startIfNeeded()
        reconcileAllScenes()
    }

    /// 隐私模式开关、私密服务器状态或外观主题变更时同步所有场景的遮罩。
    func refresh() {
        reconcileAllScenes()
    }

    private func startIfNeeded() {
        guard !isStarted else { return }
        isStarted = true
        let center = NotificationCenter.default
        // 使用 selector 方式同步接收系统通知，确保在 UIKit 截取多任务快照前完成遮罩绘制。
        center.addObserver(
            self,
            selector: #selector(sceneWillDeactivate(_:)),
            name: UIScene.willDeactivateNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(sceneDidEnterBackground(_:)),
            name: UIScene.didEnterBackgroundNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(sceneDidActivate(_:)),
            name: UIScene.didActivateNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(sceneDidDisconnect(_:)),
            name: UIScene.didDisconnectNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(applicationWillResignActive(_:)),
            name: UIApplication.willResignActiveNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(applicationDidEnterBackground(_:)),
            name: UIApplication.didEnterBackgroundNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(applicationDidBecomeActive(_:)),
            name: UIApplication.didBecomeActiveNotification,
            object: nil
        )
    }

    @objc private func sceneWillDeactivate(_ notification: Notification) {
        guard let scene = notification.object as? UIWindowScene else {
            markAllScenesInactive()
            return
        }
        inactiveScenes.insert(ObjectIdentifier(scene))
        reconcile(scene: scene)
    }

    @objc private func sceneDidEnterBackground(_ notification: Notification) {
        guard let scene = notification.object as? UIWindowScene else {
            markAllScenesInactive()
            return
        }
        inactiveScenes.insert(ObjectIdentifier(scene))
        reconcile(scene: scene)
    }

    @objc private func sceneDidActivate(_ notification: Notification) {
        guard let scene = notification.object as? UIWindowScene else {
            reconcileAllScenes()
            return
        }
        inactiveScenes.remove(ObjectIdentifier(scene))
        reconcile(scene: scene)
    }

    @objc private func sceneDidDisconnect(_ notification: Notification) {
        guard let scene = notification.object as? UIWindowScene else { return }
        let id = ObjectIdentifier(scene)
        inactiveScenes.remove(id)
        if let window = windows.removeValue(forKey: id) {
            window.isHidden = true
            window.windowScene = nil
        }
    }

    @objc private func applicationWillResignActive(_ notification: Notification) {
        markAllScenesInactive()
    }

    @objc private func applicationDidEnterBackground(_ notification: Notification) {
        markAllScenesInactive()
    }

    @objc private func applicationDidBecomeActive(_ notification: Notification) {
        for case let scene as UIWindowScene in UIApplication.shared.connectedScenes
        where scene.activationState == .foregroundActive {
            inactiveScenes.remove(ObjectIdentifier(scene))
        }
        reconcileAllScenes()
    }

    private func markAllScenesInactive() {
        for case let scene as UIWindowScene in UIApplication.shared.connectedScenes {
            inactiveScenes.insert(ObjectIdentifier(scene))
            reconcile(scene: scene)
        }
    }

    private func reconcileAllScenes() {
        let connected = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        let connectedIDs = Set(connected.map(ObjectIdentifier.init))
        for staleID in Array(windows.keys) where !connectedIDs.contains(staleID) {
            if let window = windows.removeValue(forKey: staleID) {
                window.isHidden = true
                window.windowScene = nil
            }
        }
        for staleID in Array(inactiveScenes) where !connectedIDs.contains(staleID) {
            inactiveScenes.remove(staleID)
        }
        for scene in connected {
            reconcile(scene: scene)
        }
    }

    private func reconcile(scene: UIWindowScene) {
        let id = ObjectIdentifier(scene)
        let shouldProtect = shouldProtectProvider?() ?? false
        let isSceneInactive = inactiveScenes.contains(id) || scene.activationState != .foregroundActive
        if shouldProtect && isSceneInactive {
            let window: UIWindow
            if let existing = windows[id] {
                window = existing
            } else {
                let created = makeWindow(for: scene)
                windows[id] = created
                window = created
            }
            window.overrideUserInterfaceStyle = userInterfaceStyle
            window.frame = scene.coordinateSpace.bounds
            if window.isHidden {
                window.isHidden = false
            }
            window.layoutIfNeeded()
            window.layer.displayIfNeeded()
            CATransaction.flush()
        } else if let window = windows[id] {
            window.isHidden = true
            if !shouldProtect {
                window.windowScene = nil
                windows.removeValue(forKey: id)
            }
        }
    }

    private func makeWindow(for scene: UIWindowScene) -> UIWindow {
        let window = UIWindow(windowScene: scene)
        window.windowLevel = UIWindow.Level(rawValue: UIWindow.Level.alert.rawValue + 1)
        window.isUserInteractionEnabled = false
        window.isOpaque = true
        window.backgroundColor = .systemBackground
        window.overrideUserInterfaceStyle = userInterfaceStyle
        window.rootViewController = PrivacyCurtainViewController()
        window.isHidden = true
        return window
    }

    private var userInterfaceStyle: UIUserInterfaceStyle {
        switch appearanceProvider?() ?? .system {
        case .system: .unspecified
        case .light: .light
        case .dark: .dark
        }
    }
}

/// 纯色空白遮罩控制器：保持不透明空白表面，并遵循当前播放器方向锁定避免切换后台时意外旋转。
private final class PrivacyCurtainViewController: UIViewController {
    override var supportedInterfaceOrientations: UIInterfaceOrientationMask {
        OrientationController.supportedMask
    }

    override func loadView() {
        let root = UIView()
        root.backgroundColor = .systemBackground
        root.isOpaque = true
        root.isUserInteractionEnabled = false
        view = root
    }
}

extension View {
    /// 绑定 iOS / iPadOS 窗口级后台空白隐私遮罩。
    func velaPrivacyCurtain() -> some View {
        modifier(PrivacyCurtainModifier())
    }
}

private struct PrivacyCurtainModifier: ViewModifier {
    @Environment(AppModel.self) private var app

    func body(content: Content) -> some View {
        let model = app
        content
            .onAppear {
                PrivacyCurtainController.shared.configure(
                    shouldProtect: { [weak model] in model?.shouldShieldPrivateBackground ?? false },
                    appearance: { [weak model] in model?.appPreferences.appearance ?? .system }
                )
            }
            .onChange(of: app.shouldShieldPrivateBackground) { _, _ in
                PrivacyCurtainController.shared.refresh()
            }
            .onChange(of: app.appPreferences.appearance) { _, _ in
                PrivacyCurtainController.shared.refresh()
            }
    }
}
#endif
