import AVKit
import SwiftUI
#if os(iOS)
import UIKit
#endif
import UniformTypeIdentifiers
import VelaCore
import VelaDesignSystem
import VelaPlayer

/// 播放控制层（Vela 影院布局，触屏与桌面端按人体工学分区）：
///
/// - 顶部：左侧返回圆钮（macOS 为剧集 Logo）| 右侧单个轻透胶囊收拢投屏、画中画、比例/旋屏、章节与更多；
///   iOS 竖屏直接复用系统状态栏（零重复），横屏仅在顶栏留白处弱显「时间 · 电量」。
/// - 触屏端（iPhone / iPad）：
///   - 画面正中：高触达主传输区（上一集 / 快退 / 播放暂停 / 快进 / 下一集），缓冲时自动让位给加载圈，拖动进度时平滑淡出；
///   - 底部：全宽 Vela 标题块 → 全宽品牌蓝章节分段进度条 → 左侧辅助胶囊（倍速 · 截图 · 锁屏）与右侧媒体胶囊（HQ · 剧集 · 音轨 · 字幕）左右平衡分布。
/// - 桌面端（macOS）：
///   - 画面中央保持零遮挡；
///   - 底部：全宽 Vela 标题块 → 全宽进度条 → 左辅助胶囊 · 正下方居中传输控制 · 右媒体胶囊三段对称排布。
///
/// 拖动进度时仅保留进度条与预览帧，其余控件平滑淡出。
struct PlayerControlsView: View {
    let session: PlayerSession
    @Binding var panel: PlayerPanel?
    let onClose: () -> Void
    /// 「更多 → 添加本地字幕」的文件选择器。
    @State private var isImportingSubtitle = false

    private var controller: PlayerController { session.controller }
    /// 「自定义播放器按钮」。
    private var buttons: PlayerButtons { controller.preferences.buttons }

    private static let speedPresets: [Float] = [0.5, 0.75, 1, 1.25, 1.5, 2, 3]
    private static let speedStep: Float = 0.25
    private static let speedRange: ClosedRange<Float> = 0.25...4

    var body: some View {
        // iOS 面板打开时隐藏控制层；macOS 面板是锚在按钮上的 popover，控制层保持显示。
        #if os(macOS)
        let visible = controller.controlsVisible
        #else
        let visible = controller.controlsVisible && panel == nil
        #endif
        // 隐藏时移出视图树而不是只设透明度：否则进度与时间仍按 4 Hz 刷新，整层也随之重新合成。
        ZStack {
            if visible {
                GeometryReader { proxy in
                    let landscape = proxy.size.width > proxy.size.height
                    let compactWidth = proxy.size.width < 520
                    if controller.isLocked {
                        lockedOverlay(landscape: landscape)
                    } else {
                        #if os(macOS)
                        macControls
                        #else
                        fullControls(landscape: landscape, compact: compactWidth)
                        #endif
                    }
                }
                .transition(.opacity)
            }
        }
        .animation(VelaTheme.Motion.snappy, value: visible)
        .fileImporter(isPresented: $isImportingSubtitle, allowedContentTypes: Self.subtitleTypes) { result in
            switch result {
            case .success(let url): session.loadLocalSubtitle(from: url)
            case .failure(let error): controller.showMessage("无法打开文件：\(error.localizedDescription)", symbol: "exclamationmark.triangle", duration: .seconds(3))
            }
        }
    }

    /// 本地字幕可选的文件类型。SRT / ASS 没有系统声明的类型，按扩展名生成动态类型；部分文件管理器把它们标成纯文本。
    private static let subtitleTypes: [UTType] =
        ["srt", "ass", "ssa", "vtt"].compactMap { UTType(filenameExtension: $0) } + [.plainText]

    private func fullControls(landscape: Bool, compact: Bool) -> some View {
        let isGestureScrub = controller.isScrubbing && controller.scrubSource == .gesture
        let chrome: Double = controller.isScrubbing ? 0 : 1
        let centerVisible = !controller.isScrubbing && controller.jumpPreview == nil
        let showTopScrubTime = controller.isScrubbing && controller.scrubSource == .bar
            && (controller.preferences.scrubPreview != .window || !controller.scrubPreview.isEnabled)
        return ZStack {
            scrims(landscape: landscape)
                .opacity(isGestureScrub ? 0.3 : 1)

            VStack(spacing: 0) {
                topSection(landscape: landscape, compact: compact)
                    .opacity(chrome)
                    .overlay(alignment: .top) {
                        if showTopScrubTime {
                            ScrubTimeIndicator(controller: controller)
                                .padding(.top, 8)
                        }
                    }

                Spacer(minLength: 0)

                bottomSection(landscape: landscape, compact: compact, chrome: chrome)
                    .opacity(isGestureScrub ? 0 : 1)
            }
            .padding(.horizontal, landscape ? 8 : 0)

            // 触屏端几何正中主传输区：独立居中对齐，与视频中心及缓冲指示器同轴，不随安全区偏移。
            centerTransport(landscape: landscape, compact: compact)
                .opacity(centerVisible ? 1 : 0)
                .scaleEffect(centerVisible ? 1 : 0.94)
                .allowsHitTesting(centerVisible)
        }
        .foregroundStyle(.white)
        .animation(VelaTheme.Motion.interactive, value: controller.isScrubbing)
        .animation(VelaTheme.Motion.snappy, value: controller.jumpPreview != nil)
    }

    /// 轻柔上下渐变遮罩：仅托底顶部与底部控件区，保持中央画面纯净通透。
    private func scrims(landscape: Bool) -> some View {
        VStack {
            LinearGradient(
                stops: [
                    .init(color: .black.opacity(0.60), location: 0),
                    .init(color: .black.opacity(0.24), location: 0.50),
                    .init(color: .clear, location: 1)
                ],
                startPoint: .top,
                endPoint: .bottom
            )
            .frame(height: landscape ? 108 : 132)
            Spacer()
            LinearGradient(
                stops: [
                    .init(color: .clear, location: 0),
                    .init(color: .black.opacity(0.26), location: 0.40),
                    .init(color: .black.opacity(0.72), location: 1)
                ],
                startPoint: .top,
                endPoint: .bottom
            )
            .frame(height: landscape ? 176 : 216)
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
    }

    // MARK: - 顶部

    private func topSection(landscape: Bool, compact: Bool = false) -> some View {
        #if os(macOS)
        let iconSize: CGFloat = 15
        let itemSize: CGFloat = 32
        #else
        let iconSize: CGFloat = compact ? 16.5 : 17.5
        let itemSize: CGFloat = compact ? 36 : 40
        #endif
        return HStack(spacing: 10) {
            #if os(macOS)
            if let logo = session.logoURL {
                CachedImage(url: logo, contentMode: .fit) { EmptyView() }
                    .frame(maxWidth: 180, maxHeight: 34, alignment: .leading)
                    .accessibilityHidden(true)
            }
            Spacer(minLength: 8)
            HStack(spacing: 2) {
                capsuleIconButton(
                    controller.isAlwaysOnTop ? "pin.fill" : "pin",
                    label: controller.isAlwaysOnTop ? "取消窗口置顶" : "窗口置顶",
                    iconSize: iconSize,
                    hitSize: itemSize,
                    isActive: controller.isAlwaysOnTop
                ) {
                    controller.toggleAlwaysOnTop()
                    controller.touchControls()
                }
                .help(controller.isAlwaysOnTop ? "取消窗口置顶（⌥⌘T）" : "窗口置顶（⌥⌘T）")

                if buttons.cast {
                    AirPlayButton()
                        .frame(width: itemSize, height: itemSize)
                        .accessibilityLabel("AirPlay")
                }
                if buttons.pictureInPicture {
                    capsuleIconButton(
                        controller.isPictureInPictureActive ? "pip.exit" : "pip.enter",
                        label: "画中画",
                        iconSize: iconSize,
                        hitSize: itemSize
                    ) {
                        controller.requestPictureInPictureToggle()
                    }
                }
                capsuleIconButton("info.circle", label: "媒体信息", iconSize: iconSize, hitSize: itemSize) { open(.info) }
                    .playerPanelPopover([.info], panel: $panel, session: session, arrowEdge: .bottom)
                if buttons.zoom {
                    capsuleIconButton(
                        controller.videoGravity.symbol,
                        label: "画面比例：\(controller.videoGravity.title)",
                        iconSize: iconSize,
                        hitSize: itemSize
                    ) {
                        controller.cycleVideoGravity()
                        controller.touchControls()
                    }
                }
                if buttons.chapters, session.chapters.count > 1 {
                    capsuleIconButton("book", label: "章节", iconSize: iconSize, hitSize: itemSize) { open(.chapters) }
                        .playerPanelPopover([.chapters], panel: $panel, session: session, arrowEdge: .bottom)
                }
                moreMenu(iconSize: iconSize, hitSize: itemSize)
                    .playerPanelPopover([.subtitleStyle, .subtitleDelay], panel: $panel, session: session, arrowEdge: .bottom)
            }
            .padding(.horizontal, 4)
            .velaControlCapsule()
            #else
            // 左侧：Vela 返回圆钮 +（横屏）剧集 Logo
            Button(action: onClose) {
                Image(systemName: "chevron.backward")
                    .font(.system(size: iconSize, weight: .semibold))
                    .foregroundStyle(.white)
                    .frame(width: itemSize, height: itemSize)
            }
            .buttonStyle(VelaCapsuleItemButtonStyle())
            .velaControlCapsule()
            .keyboardShortcut(.cancelAction)
            .accessibilityLabel("关闭播放器")

            if landscape, !compact, let logo = session.logoURL {
                CachedImage(url: logo, contentMode: .fit) { EmptyView() }
                    .frame(maxWidth: 180, maxHeight: 38, alignment: .leading)
                    .padding(.leading, 4)
                    .accessibilityHidden(true)
            }

            Spacer(minLength: 8)

            // 仅 iPhone 横屏（系统状态栏自动隐藏）时呈现极轻的时间与电量弱提示；
            // iPhone 竖屏与 iPad 横竖屏均已显示系统原生状态栏，避免重复。
            if landscape, UIDevice.current.userInterfaceIdiom == .phone {
                LandscapeStatusHint()
            }

            // 右侧：单个轻透胶囊收拢高频顶栏操作
            HStack(spacing: compact ? 0 : 2) {
                if buttons.cast {
                    AirPlayButton()
                        .frame(width: itemSize, height: itemSize)
                        .accessibilityLabel("AirPlay")
                }
                if buttons.pictureInPicture {
                    capsuleIconButton(
                        controller.isPictureInPictureActive ? "pip.exit" : "pip.enter",
                        label: "画中画",
                        iconSize: iconSize,
                        hitSize: itemSize
                    ) {
                        controller.requestPictureInPictureToggle()
                    }
                }
                if !compact, buttons.zoom {
                    capsuleIconButton(
                        controller.videoGravity.symbol,
                        label: "画面比例：\(controller.videoGravity.title)",
                        iconSize: iconSize,
                        hitSize: itemSize
                    ) {
                        controller.cycleVideoGravity()
                        controller.touchControls()
                    }
                }
                if buttons.rotate, OrientationController.isSupported {
                    capsuleIconButton(
                        "arrow.trianglehead.2.clockwise.rotate.90",
                        label: "横竖屏切换",
                        iconSize: iconSize,
                        hitSize: itemSize
                    ) {
                        OrientationController.toggle()
                        controller.touchControls()
                    }
                }
                if !compact, buttons.chapters, session.chapters.count > 1 {
                    capsuleIconButton("book", label: "章节", iconSize: iconSize, hitSize: itemSize) { open(.chapters) }
                }
                moreMenu(iconSize: iconSize, hitSize: itemSize)
            }
            .padding(.horizontal, 4)
            .velaControlCapsule()
            #endif
        }
        #if os(macOS)
        .padding(.horizontal, 20)
        .padding(.top, 12)
        #else
        .padding(.horizontal, landscape ? 16 : 14)
        .padding(.top, landscape ? 10 : 6)
        #endif
    }

    /// 倍速菜单：紧凑数值标签，非 1× 以品牌蓝高亮；菜单内支持预设与 ±0.25× 微调。
    private func speedMenu(hitSize: CGFloat) -> some View {
        let rate = controller.engine.rate
        let isCustom = abs(rate - 1) > 0.001
        return Menu {
            Picker("播放速度", selection: Binding(
                get: { controller.engine.rate },
                set: {
                    controller.engine.setRate($0)
                    controller.touchControls()
                }
            )) {
                ForEach(Self.speedPresets, id: \.self) { speed in
                    Text(speed == 1 ? "正常" : "\(speed.formatted())×").tag(speed)
                }
            }
            Divider()
            Button("加快 (+0.25×)", systemImage: "plus") { stepSpeed(Self.speedStep) }
                .disabled(rate >= Self.speedRange.upperBound - 0.001)
            Button("减慢 (-0.25×)", systemImage: "minus") { stepSpeed(-Self.speedStep) }
                .disabled(rate <= Self.speedRange.lowerBound + 0.001)
            pinWhileOpen
        } label: {
            Text("\(rate.formatted())×")
                .font(.system(size: 12.5, weight: isCustom ? .bold : .semibold, design: .rounded).monospacedDigit())
                .foregroundStyle(isCustom ? VelaTheme.accentLight : Color.white.opacity(0.92))
                .lineLimit(1)
                .fixedSize()
                .padding(.horizontal, 7)
                .frame(minWidth: hitSize, minHeight: hitSize)
        }
        .menuIndicator(.hidden)
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel("播放速度")
        .accessibilityValue("\(rate.formatted())×")
    }

    /// 按步长调整并对齐到 0.05×，消除浮点累加误差。
    private func stepSpeed(_ delta: Float) {
        let stepped = ((controller.engine.rate + delta) * 20).rounded() / 20
        controller.engine.setRate(min(max(stepped, Self.speedRange.lowerBound), Self.speedRange.upperBound))
        controller.touchControls()
    }

    /// 内核单选列表（当前内核打勾），选择后从当前位置用新内核重新起播。
    @ViewBuilder
    private var engineChoices: some View {
        ForEach(PlaybackEngineKind.allCases, id: \.self) { kind in
            Toggle(isOn: Binding(
                get: { controller.engine.kind == kind },
                set: { if $0 { session.switchEngine(to: kind) } }
            )) { Text(kind.title) }
        }
    }

    private func moreMenu(iconSize: CGFloat, hitSize: CGFloat) -> some View {
        Menu {
            if session.canSwitchEngine {
                Menu("切换内核（\(controller.engine.kind.title)）", systemImage: "arrow.left.arrow.right") { engineChoices }
            }
            #if os(macOS)
            Toggle(isOn: Binding(
                get: { controller.isAlwaysOnTop },
                set: { _ in controller.toggleAlwaysOnTop() }
            )) {
                Label("窗口置顶", systemImage: "pin")
            }
            #endif
            sleepTimerMenu
            Button("媒体信息", systemImage: "info.circle") { open(.info) }
            if session.chapters.count > 1 {
                Button("章节", systemImage: "book") { open(.chapters) }
            }
            Picker("调整画面尺寸", systemImage: "aspectratio", selection: Binding(
                get: { controller.videoGravity },
                set: { controller.videoGravity = $0 }
            )) {
                ForEach(PlayerController.VideoGravity.allCases, id: \.self) { gravity in
                    Label(gravity.title, systemImage: gravity.symbol).tag(gravity)
                }
            }
            Button("画面旋转 90°", systemImage: "rotate.right") { controller.rotateClockwise() }
            Divider()
            Button("添加本地字幕", systemImage: "plus") { isImportingSubtitle = true }
            Button("字幕缩放与位置", systemImage: "textformat.size") { open(.subtitleStyle) }
            Button("字幕时间偏移", systemImage: "clock.arrow.trianglehead.counterclockwise.rotate.90") { open(.subtitleDelay) }
            Divider()
            vrMenu
            pinWhileOpen
        } label: {
            Image(systemName: "ellipsis")
                .font(.system(size: iconSize, weight: .semibold))
                .frame(width: hitSize, height: hitSize)
        }
        .menuIndicator(.hidden)
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel("更多选项")
    }

    /// 定时关闭（与 Android 版相同的预设）：到时暂停播放。
    private var sleepTimerMenu: some View {
        Menu {
            Button {
                session.setSleepTimer(minutes: nil)
            } label: {
                if session.sleepDeadline == nil { Label("关闭", systemImage: "checkmark") } else { Text("关闭") }
            }
            ForEach(PlayerSession.sleepTimerPresets, id: \.self) { minutes in
                Button("\(minutes) 分钟") { session.setSleepTimer(minutes: minutes) }
            }
        } label: {
            if let deadline = session.sleepDeadline {
                let minutes = max(1, Int((deadline.timeIntervalSinceNow / 60).rounded(.up)))
                Label("定时关闭（剩余 \(minutes) 分钟）", systemImage: "moon.zzz.fill")
            } else {
                Label("定时关闭", systemImage: "moon.zzz")
            }
        }
    }

    /// VR 转平面：两种内核都支持。任何片源都可手动选择排布（文件名不规范时自动识别会漏掉）。
    private var vrMenu: some View {
        Menu {
            if controller.effectiveVRLayout != nil {
                Toggle(isOn: Binding(get: { controller.vrEnabled }, set: { _ in controller.toggleVR() })) {
                    Text("开启")
                }
                if VRMotionTracker.isAvailable {
                    Toggle(isOn: Binding(get: { controller.preferences.vrGyroscope }, set: { controller.preferences.vrGyroscope = $0 })) {
                        Text("重力感应")
                    }
                }
            }
            Section(controller.source?.vrLayout.map { "自动识别：\($0.displayName)" } ?? "未自动识别，手动选择排布") {
                ForEach(VRLayoutParser.manualOptions, id: \.self) { layout in
                    Button {
                        controller.selectVRLayout(layout)
                    } label: {
                        if controller.vrEnabled, controller.effectiveVRLayout == layout {
                            Label(layout.displayName, systemImage: "checkmark")
                        } else {
                            Text(layout.displayName)
                        }
                    }
                }
            }
            if session.canSaveVRLayoutTag {
                Button("保存排布到服务器标签", systemImage: "tag") { session.saveVRLayoutTag() }
            }
        } label: {
            Label("VR 转平面", systemImage: "visionpro")
        }
    }

    #if os(macOS)
    // MARK: - macOS 控制层

    /// macOS 控制层：顶栏 Logo + 轻胶囊，底栏全宽标题块 + 品牌蓝分段进度条 + 左辅助胶囊 / 正下方居中传输控制 / 右媒体胶囊。
    private var macControls: some View {
        let chrome: Double = controller.isScrubbing ? 0 : 1
        let showTopScrubTime = controller.isScrubbing && controller.scrubSource == .bar
            && (controller.preferences.scrubPreview != .window || !controller.scrubPreview.isEnabled)
        let hasNavigation = (session.item?.kind == .episode || session.partPosition != nil) && buttons.switchMedia
        let hitSize: CGFloat = 32
        let iconSize: CGFloat = 15
        return VStack(spacing: 0) {
            topSection(landscape: true)
                .opacity(chrome)
                .overlay(alignment: .top) {
                    if showTopScrubTime {
                        ScrubTimeIndicator(controller: controller)
                            .padding(.top, 10)
                    }
                }
            Spacer(minLength: 0)
            VStack(spacing: 6) {
                HStack(alignment: .bottom, spacing: 12) {
                    titleBlock(compact: false)
                    Spacer(minLength: 8)
                }
                .opacity(chrome)

                HStack(spacing: 10) {
                    PlaybackCurrentTimeLabel(controller: controller)
                    PlayerScrubber(
                        controller: controller,
                        chapters: session.chapters.map(\.chapter),
                        segments: controller.segments
                    )
                    PlaybackDurationLabel(controller: controller)
                }

                // 桌面端底栏三段对称排布：传输控制几何正中，兼顾视觉锚点与最短鼠标移动路径。
                ZStack {
                    HStack(spacing: 10) {
                        if buttons.speed || buttons.screenshot {
                            HStack(spacing: 2) {
                                if buttons.speed { speedMenu(hitSize: hitSize) }
                                if buttons.screenshot {
                                    capsuleIconButton("camera", label: "截图", iconSize: iconSize, hitSize: hitSize) {
                                        session.captureScreenshot()
                                    }
                                }
                            }
                            .padding(.horizontal, 4)
                            .velaControlCapsule()
                        }

                        Spacer(minLength: 8)

                        HStack(spacing: 2) {
                            qualityButton(hitSize: hitSize)
                            episodesOrPartsButton(iconSize: iconSize, hitSize: hitSize)
                            audioButton(iconSize: iconSize, hitSize: hitSize)
                            subtitleButton(iconSize: iconSize, hitSize: hitSize)
                            capsuleIconButton("arrow.up.left.and.arrow.down.right", label: "全屏", iconSize: 14, hitSize: hitSize) {
                                NSApp.keyWindow?.toggleFullScreen(nil)
                            }
                        }
                        .padding(.horizontal, 4)
                        .velaControlCapsule()
                    }

                    HStack(spacing: 6) {
                        if hasNavigation {
                            bareTransportButton("backward.end.fill", label: "上一集", iconSize: 15, hitSize: hitSize) {
                                session.playPreviousEpisode()
                            }
                            .disabled(session.previousEpisode == nil)
                        }
                        if buttons.seek {
                            bareTransportButton(
                                Self.seekSymbol("gobackward", controller.preferences.seekBackwardSeconds),
                                label: "快退",
                                iconSize: 16.5,
                                hitSize: hitSize
                            ) {
                                controller.skipBackward()
                            }
                        }
                        if buttons.playPause {
                            MacPlayPauseControl(session: session)
                        }
                        if buttons.seek {
                            bareTransportButton(
                                Self.seekSymbol("goforward", controller.preferences.seekForwardSeconds),
                                label: "快进",
                                iconSize: 16.5,
                                hitSize: hitSize
                            ) {
                                controller.skipForward()
                            }
                        }
                        if hasNavigation {
                            nextEpisodeButton(iconSize: 15, hitSize: hitSize)
                        }
                    }
                }
                .opacity(chrome)
            }
            .padding(.horizontal, 20)
            .padding(.bottom, 14)
        }
        .background { scrims(landscape: true) }
        .foregroundStyle(.white)
        .animation(VelaTheme.Motion.interactive, value: controller.isScrubbing)
    }
    #endif

    // MARK: - 画面中央主传输区（iOS / iPadOS）

    /// 触屏端屏幕正中主传输区：大热区圆形按钮便于单手竖屏与双手横屏拇指盲点；缓冲时播放键平滑让位给居中加载圈。
    private func centerTransport(landscape: Bool, compact: Bool) -> some View {
        let hasNavigation = (session.item?.kind == .episode || session.partPosition != nil) && buttons.switchMedia
        let playSize: CGFloat = compact ? 62 : 68
        let seekSize: CGFloat = compact ? 48 : 54
        let navSize: CGFloat = compact ? 40 : 44
        let spacing: CGFloat = compact ? 14 : (landscape ? 34 : 26)
        let isPart = session.partPosition != nil

        return HStack(spacing: spacing) {
            if hasNavigation {
                centerTransportCircleButton(
                    "backward.end.fill",
                    label: isPart ? "上一段" : "上一集",
                    iconSize: compact ? 16 : 18,
                    size: navSize
                ) {
                    session.playPreviousEpisode()
                }
                .disabled(session.previousEpisode == nil)
            }
            if buttons.seek {
                centerTransportCircleButton(
                    Self.seekSymbol("gobackward", controller.preferences.seekBackwardSeconds),
                    label: "快退",
                    iconSize: compact ? 22 : 25,
                    size: seekSize
                ) {
                    controller.skipBackward()
                }
            }
            if buttons.playPause {
                CenterPlayPauseControl(session: session, size: playSize, onClose: onClose)
            }
            if buttons.seek {
                centerTransportCircleButton(
                    Self.seekSymbol("goforward", controller.preferences.seekForwardSeconds),
                    label: "快进",
                    iconSize: compact ? 22 : 25,
                    size: seekSize
                ) {
                    controller.skipForward()
                }
            }
            if hasNavigation {
                centerNextEpisodeButton(iconSize: compact ? 16 : 18, size: navSize)
            }
        }
    }

    private func centerTransportCircleButton(
        _ symbol: String,
        label: String,
        iconSize: CGFloat,
        size: CGFloat,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: iconSize, weight: .semibold))
                .foregroundStyle(.white)
                .shadow(color: .black.opacity(0.42), radius: 3, y: 1)
                .contentTransition(.symbolEffect(.replace))
                .frame(width: size, height: size)
                .background(Color.black.opacity(0.36), in: .circle)
                .overlay(Circle().strokeBorder(.white.opacity(0.15), lineWidth: 0.5))
        }
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel(label)
    }

    private func centerNextEpisodeButton(iconSize: CGFloat, size: CGFloat) -> some View {
        let isPart = session.partPosition != nil
        return centerTransportCircleButton(
            "forward.end.fill",
            label: isPart ? "下一段" : "下一集",
            iconSize: iconSize,
            size: size
        ) {
            controller.playNextNow()
        }
        .disabled(session.nextEpisode == nil)
        .overlay(alignment: .topTrailing) {
            if session.isNextPreloaded {
                Image(systemName: "bolt.fill")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.yellow)
                    .offset(x: -3, y: 3)
                    .accessibilityLabel("已预加载")
            }
        }
    }

    // MARK: - 底部（iOS）

    private func bottomSection(landscape: Bool, compact: Bool, chrome: Double) -> some View {
        let pillHitSize: CGFloat = compact ? 36 : 38
        let mediaIconSize: CGFloat = compact ? 16.5 : 17.5
        let utilityIconSize: CGFloat = compact ? 15 : 16

        return VStack(spacing: landscape ? 6 : 8) {
            // 第一行：全宽 Vela 标题块（剧名 + 单集 + HDR），不被右侧工具胶囊挤压截断
            HStack(alignment: .bottom, spacing: 10) {
                titleBlock(compact: compact)
                Spacer(minLength: 6)
            }
            .opacity(chrome)

            // 第二行：当前时间 — Vela 品牌蓝章节分段进度条 — 总时长/剩余时长
            HStack(spacing: 10) {
                PlaybackCurrentTimeLabel(controller: controller)
                PlayerScrubber(
                    controller: controller,
                    chapters: session.chapters.map(\.chapter),
                    segments: controller.segments
                )
                PlaybackDurationLabel(controller: controller)
            }

            // 第三行：左侧辅助胶囊（倍速 · 截图 · 锁屏）| 右侧统一媒体胶囊（HQ · 剧集 · 音轨 · 字幕）
            HStack(spacing: 8) {
                HStack(spacing: compact ? 0 : 2) {
                    if buttons.speed {
                        speedMenu(hitSize: pillHitSize)
                    }
                    if buttons.screenshot {
                        capsuleIconButton("camera", label: "截图", iconSize: utilityIconSize, hitSize: pillHitSize) {
                            session.captureScreenshot()
                        }
                    }
                    capsuleIconButton("lock.open", label: "锁定屏幕", iconSize: utilityIconSize, hitSize: pillHitSize) {
                        controller.isLocked = true
                        controller.touchControls()
                    }
                }
                .padding(.horizontal, 4)
                .velaControlCapsule()

                Spacer(minLength: 8)

                HStack(spacing: compact ? 0 : 2) {
                    qualityButton(hitSize: pillHitSize)
                    episodesOrPartsButton(iconSize: mediaIconSize, hitSize: pillHitSize)
                    audioButton(iconSize: mediaIconSize, hitSize: pillHitSize)
                    subtitleButton(iconSize: mediaIconSize, hitSize: pillHitSize)
                }
                .padding(.horizontal, 4)
                .velaControlCapsule()
            }
            .opacity(chrome)
        }
        .padding(.horizontal, landscape ? 16 : 14)
        .padding(.bottom, landscape ? 10 : 12)
    }

    /// Vela 标志性标题块：剧名（次要）+ 单集 / 片名 + HDR 微型胶囊 + 箭头，点按直达单集信息。
    private func titleBlock(compact: Bool) -> some View {
        let title = controller.source?.title ?? session.request.title
        let subtitle = controller.source?.subtitle
        let canOpen = session.item != nil
        return Button {
            if canOpen { open(.episodeInfo) }
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                if let subtitle, !subtitle.isEmpty {
                    Text(title)
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.white.opacity(0.68))
                        .lineLimit(1)
                }
                HStack(spacing: 6) {
                    Text((subtitle?.isEmpty == false ? subtitle : nil) ?? title)
                        .font(compact ? .subheadline.weight(.semibold) : .headline.weight(.semibold))
                        .foregroundStyle(.white)
                        .lineLimit(1)
                    if let hdr = session.dynamicRangeLabel {
                        dynamicRangeBadge(hdr)
                    }
                    if canOpen {
                        Image(systemName: "chevron.right")
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(.white.opacity(0.62))
                            .fixedSize()
                    }
                }
            }
            .shadow(color: .black.opacity(0.5), radius: 2, y: 1)
            .padding(.trailing, 4)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .disabled(!canOpen)
        .accessibilityHint("查看单集信息")
        .playerPanelPopover([.episodeInfo], panel: $panel, session: session, arrowEdge: .top)
    }

    private func dynamicRangeBadge(_ hdr: String) -> some View {
        let isDolby = hdr.localizedCaseInsensitiveContains("Dolby")
        let label = isDolby ? "Dolby Vision" : hdr
        let textColor: Color = isDolby ? Color(red: 1.0, green: 0.86, blue: 0.56) : Color.white.opacity(0.92)
        let fillColor: Color = isDolby ? Color.orange.opacity(0.20) : Color.white.opacity(0.14)
        let strokeColor: Color = isDolby ? Color.orange.opacity(0.42) : Color.white.opacity(0.26)
        return Text(label)
            .font(.system(size: 9.5, weight: .bold, design: .rounded))
            .tracking(0.2)
            .lineLimit(1)
            .foregroundStyle(textColor)
            .padding(.horizontal, 5.5)
            .padding(.vertical, 2)
            .fixedSize()
            .background(Capsule().fill(fillColor))
            .overlay(Capsule().strokeBorder(strokeColor, lineWidth: 0.5))
    }

    private func nextEpisodeButton(iconSize: CGFloat, hitSize: CGFloat) -> some View {
        let isPart = session.partPosition != nil
        return bareTransportButton("forward.end.fill", label: isPart ? "下一段" : "下一集", iconSize: iconSize, hitSize: hitSize) {
            controller.playNextNow()
        }
        .disabled(session.nextEpisode == nil)
        .overlay(alignment: .topTrailing) {
            if session.isNextPreloaded {
                Image(systemName: "bolt.fill")
                    .font(.system(size: 8.5, weight: .bold))
                    .foregroundStyle(.yellow)
                    .offset(x: -2, y: 3)
                    .accessibilityLabel("已预加载")
            }
        }
    }

    @ViewBuilder
    private func qualityButton(hitSize: CGFloat) -> some View {
        if session.item != nil {
            let isQualityLimited = !session.selectedQuality.isOriginal
            let isAudioTranscodeCustom = session.audioTranscodeMode != .auto
            let isActive = isQualityLimited || isAudioTranscodeCustom
            let badgeText = isQualityLimited ? session.selectedQuality.resolutionLabel : "HQ"
            Button { open(.quality) } label: {
                Text(badgeText)
                    .font(.system(size: 10, weight: .bold, design: .rounded))
                    .tracking(0.2)
                    .lineLimit(1)
                    .foregroundStyle(isActive ? VelaTheme.accentLight : Color.white.opacity(0.92))
                    .padding(.horizontal, 4.5)
                    .padding(.vertical, 2)
                    .overlay(
                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                            .strokeBorder(isActive ? VelaTheme.accentLight : Color.white.opacity(0.84), lineWidth: 1.2)
                    )
                    .frame(minWidth: hitSize, minHeight: hitSize)
            }
            .buttonStyle(VelaCapsuleItemButtonStyle())
            .accessibilityLabel("串流画质与转码")
            .disabled(session.isSwitchingStream)
            .playerPanelPopover([.quality], panel: $panel, session: session, arrowEdge: .top)
        }
    }

    @ViewBuilder
    private func audioButton(iconSize: CGFloat, hitSize: CGFloat) -> some View {
        if !session.audioOptions.isEmpty {
            let isMuted = controller.engine.isMuted
            capsuleIconButton(
                isMuted ? "speaker.slash" : "waveform",
                label: isMuted ? "音轨（已静音）" : "音轨",
                iconSize: iconSize,
                hitSize: hitSize,
                isActive: isMuted
            ) { open(.audio) }
                .disabled(session.isSwitchingStream)
                .playerPanelPopover([.audio], panel: $panel, session: session, arrowEdge: .top)
        }
    }

    private func subtitleButton(iconSize: CGFloat, hitSize: CGFloat) -> some View {
        capsuleIconButton(
            session.selectedSubtitleIndex == nil ? "captions.bubble" : "captions.bubble.fill",
            label: "字幕",
            iconSize: iconSize,
            hitSize: hitSize,
            isActive: session.selectedSubtitleIndex != nil
        ) { open(.subtitle) }
            .disabled(session.isSwitchingStream)
            .playerPanelPopover([.subtitle], panel: $panel, session: session, arrowEdge: .top)
    }

    @ViewBuilder
    private func episodesOrPartsButton(iconSize: CGFloat, hitSize: CGFloat) -> some View {
        if !session.seasonEpisodes.isEmpty {
            capsuleIconButton("list.bullet", label: "剧集列表", iconSize: iconSize, hitSize: hitSize) { open(.episodes) }
                .playerPanelPopover([.episodes], panel: $panel, session: session, arrowEdge: .top)
        } else if session.partPosition != nil, !session.parts.isEmpty {
            capsuleIconButton("list.bullet", label: "分段列表", iconSize: iconSize, hitSize: hitSize) { open(.parts) }
                .playerPanelPopover([.parts], panel: $panel, session: session, arrowEdge: .top)
        }
    }

    /// SF Symbols 只提供部分秒数的快进 / 快退图标，其余用通用图标。
    private static func seekSymbol(_ base: String, _ seconds: Int) -> String {
        [5, 10, 15, 30, 45, 60, 75, 90].contains(seconds) ? "\(base).\(seconds)" : base
    }

    // MARK: - 通用

    private func capsuleIconButton(
        _ symbol: String,
        label: String,
        iconSize: CGFloat,
        hitSize: CGFloat,
        isActive: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: iconSize, weight: .medium))
                .foregroundStyle(isActive ? VelaTheme.accentLight : Color.white)
                .contentTransition(.symbolEffect(.replace))
                .frame(width: hitSize, height: hitSize)
        }
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel(label)
    }

    private func bareTransportButton(
        _ symbol: String,
        label: String,
        iconSize: CGFloat,
        hitSize: CGFloat,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: iconSize, weight: .semibold))
                .foregroundStyle(.white)
                .shadow(color: .black.opacity(0.45), radius: 2, y: 1)
                .contentTransition(.symbolEffect(.replace))
                .frame(width: hitSize, height: hitSize)
        }
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel(label)
    }

    private func lockedOverlay(landscape: Bool) -> some View {
        VStack {
            Spacer()
            HStack {
                Spacer()
                Button {
                    controller.isLocked = false
                    controller.touchControls()
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "lock.fill")
                            .font(.system(size: 15, weight: .semibold))
                        Text("点击解锁")
                            .font(.caption.weight(.semibold))
                    }
                    .foregroundStyle(.white)
                    .padding(.horizontal, 14)
                    .padding(.vertical, 10)
                    .velaControlCapsule()
                }
                .buttonStyle(.velaPress)
                .accessibilityLabel("解除锁定")
                Spacer()
            }
            .padding(.bottom, landscape ? 20 : 28)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    /// 菜单打开期间固定显示控制层（自动隐藏会连带关闭菜单）。
    private var pinWhileOpen: some View {
        Color.clear.frame(width: 0, height: 0)
            .onAppear { controller.pinControls(true) }
            .onDisappear { controller.pinControls(false) }
    }

    private func open(_ target: PlayerPanel) {
        withAnimation(.snappy) { panel = target }
    }
}

private extension View {
    /// Vela 统一轻透胶囊容器：用单层暗透底衬 + 0.5pt 细高光描边收拢同组控件，兼顾 4K 零模糊开销与亮场对比度。
    func velaControlCapsule() -> some View {
        self
            .background(Color.black.opacity(0.36), in: .capsule)
            .overlay(Capsule().strokeBorder(.white.opacity(0.14), lineWidth: 0.5))
    }

    /// macOS：`targets` 中的面板打开时从这个控件弹出 popover；iOS 不变（面板由 `PlayerScreen` 的 `PlayerPanelHost` 显示）。
    /// 一个面板只锚在一个控件上（例如「媒体信息」只锚在顶栏的信息按钮，「更多」菜单里的同名项也从那里弹出）。
    @ViewBuilder
    func playerPanelPopover(_ targets: Set<PlayerPanel>, panel: Binding<PlayerPanel?>, session: PlayerSession, arrowEdge: Edge) -> some View {
        #if os(macOS)
        popover(
            isPresented: Binding(
                get: { panel.wrappedValue.map(targets.contains) ?? false },
                set: { presented in
                    if !presented, let current = panel.wrappedValue, targets.contains(current) { panel.wrappedValue = nil }
                }
            ),
            arrowEdge: arrowEdge
        ) {
            if let current = panel.wrappedValue, targets.contains(current) {
                PlayerPanelPopover(panel: current, session: session) { panel.wrappedValue = nil }
            }
        }
        #else
        self
        #endif
    }
}

/// 胶囊内项按钮样式：按下轻微缩放，macOS 悬停时呈现柔和圆形高光。
private struct VelaCapsuleItemButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        ItemLabel(configuration: configuration)
    }

    private struct ItemLabel: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var isEnabled
        #if os(macOS)
        @State private var isHovered = false
        #endif

        var body: some View {
            configuration.label
                #if os(macOS)
                .background {
                    if isHovered || configuration.isPressed {
                        Capsule()
                            .fill(.white.opacity(configuration.isPressed ? 0.22 : 0.12))
                    }
                }
                .onHover { isHovered = $0 }
                #endif
                .contentShape(.rect)
                .opacity(isEnabled ? 1 : 0.36)
                .scaleEffect(configuration.isPressed ? 0.88 : 1)
                .animation(VelaTheme.Motion.bouncy, value: configuration.isPressed)
        }
    }
}

/// 触屏端屏幕正中主播放 / 暂停圆钮：高触达热区 + 细腻暗透底衬，起播 / 缓冲期间自动让位给居中加载圈，支持长按退出播放器。
private struct CenterPlayPauseControl: View {
    let session: PlayerSession
    let size: CGFloat
    let onClose: () -> Void
    @State private var isPressed = false

    var body: some View {
        let controller = session.controller
        let isBuffering = session.phase != .ready
            || session.isSwitchingStream
            || controller.engine.status == .buffering
            || controller.engine.status == .loading

        ZStack {
            if !isBuffering {
                Image(systemName: controller.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: size * 0.42, weight: .bold))
                    .foregroundStyle(.white)
                    .shadow(color: .black.opacity(0.45), radius: 3, y: 1)
                    .offset(x: controller.isPlaying ? 0 : 2)
                    .contentTransition(.symbolEffect(.replace))
                    .frame(width: size, height: size)
                    .background(Color.black.opacity(0.46), in: .circle)
                    .overlay(Circle().strokeBorder(.white.opacity(0.20), lineWidth: 0.6))
                    .shadow(color: .black.opacity(0.32), radius: 12, y: 4)
                    .scaleEffect(isPressed ? 0.88 : 1)
                    .animation(VelaTheme.Motion.bouncy, value: isPressed)
                    .contentShape(.circle)
                    .onTapGesture { controller.togglePlayPause() }
                    .onLongPressGesture(minimumDuration: 0.6, pressing: { pressing in
                        isPressed = pressing
                    }) {
                        if controller.preferences.longPressPlayPauseExits { onClose() }
                    }
                    .transition(.opacity.combined(with: .scale(scale: 0.88)))
                    .accessibilityElement()
                    .accessibilityAddTraits(.isButton)
                    .accessibilityLabel(controller.isPlaying ? "暂停" : "播放")
                    .accessibilityAction { controller.togglePlayPause() }
            }
        }
        .frame(width: size, height: size)
        .animation(VelaTheme.Motion.snappy, value: isBuffering)
    }
}

#if os(macOS)
/// 独立订阅播放状态的 macOS 底栏居中播放主锚点。
private struct MacPlayPauseControl: View {
    let session: PlayerSession

    var body: some View {
        let controller = session.controller
        Button {
            controller.togglePlayPause()
        } label: {
            Image(systemName: controller.isPlaying ? "pause.fill" : "play.fill")
                .font(.system(size: 17, weight: .bold))
                .offset(x: controller.isPlaying ? 0 : 1.2)
                .contentTransition(.symbolEffect(.replace))
                .shadow(color: .black.opacity(0.45), radius: 2, y: 1)
                .frame(width: 38, height: 38)
                .background(Color.white.opacity(0.14), in: .circle)
                .overlay(Circle().strokeBorder(.white.opacity(0.20), lineWidth: 0.5))
        }
        .buttonStyle(VelaCapsuleItemButtonStyle())
        .accessibilityLabel(controller.isPlaying ? "暂停" : "播放")
    }
}
#endif

/// 进度条左侧当前时间（独立子视图，避免 4 Hz 刷新牵动整个控制层）。
private struct PlaybackCurrentTimeLabel: View {
    let controller: PlayerController

    var body: some View {
        let prebuffering = controller.engine.isPrebufferingSeek
        let position = controller.scrubTime
            ?? (prebuffering ? controller.engine.currentTime : (controller.engine.pendingSeekPosition ?? controller.engine.currentTime))
        Text(PlayerTime.format(position))
            .font(.system(size: 12, weight: .medium).monospacedDigit())
            .foregroundStyle(.white.opacity(0.9))
            .lineLimit(1)
            .fixedSize(horizontal: true, vertical: false)
            .shadow(color: .black.opacity(0.5), radius: 2, y: 1)
    }
}

/// 进度条右侧总时长 / 剩余时长：点按在总时长与剩余时长之间切换。
private struct PlaybackDurationLabel: View {
    let controller: PlayerController

    var body: some View {
        let prebuffering = controller.engine.isPrebufferingSeek
        let position = controller.scrubTime
            ?? (prebuffering ? controller.engine.currentTime : (controller.engine.pendingSeekPosition ?? controller.engine.currentTime))
        let duration = controller.displayDuration
        let remaining = controller.preferences.progressTimeMode == .remaining && duration > 0
        let label = duration <= 0 ? "--:--" : remaining ? "-" + PlayerTime.format(max(0, duration - position)) : PlayerTime.format(duration)
        Text(label)
            .font(.system(size: 12, weight: .medium).monospacedDigit())
            .foregroundStyle(.white.opacity(0.74))
            .lineLimit(1)
            .fixedSize(horizontal: true, vertical: false)
            .padding(.vertical, 4)
            .contentShape(.rect)
            .shadow(color: .black.opacity(0.5), radius: 2, y: 1)
            .onTapGesture {
                let preferences = controller.preferences
                preferences.progressTimeMode = preferences.progressTimeMode == .total ? .remaining : .total
                controller.touchControls()
            }
    }
}

// MARK: - 进度条

/// Vela 标志性进度条：章节分段底轨 + 已缓冲段 + 品牌蓝渐变已播段 + 片头片尾轻标记；拖动时轨道加粗并浮出预览卡。
fileprivate struct PlayerScrubber: View {
    let controller: PlayerController
    /// 章节列表，用于分段显示未播放轨道并在预览卡中展示当前章节名。
    var chapters: [MediaChapter] = []
    /// 片头 / 片尾区段，用于在轨道上绘制轻量起止点。
    var segments: [PlaybackSegment] = []

    private static let segmentGap: CGFloat = 4.5
    /// 预览卡底边距进度条顶部的距离：越过手指与标题行，避免遮挡操作区。
    private static let previewLift: CGFloat = 38
    private static let height: CGFloat = 30
    fileprivate static let unbufferedTrackColor = Color.white.opacity(0.22)
    fileprivate static let bufferedTrackColor = Color.white.opacity(0.50)

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let duration = controller.displayDuration
            let prebufferingTarget = controller.engine.isPrebufferingSeek ? controller.engine.pendingSeekPosition : nil
            let position = controller.scrubTime
                ?? (prebufferingTarget != nil ? controller.engine.currentTime : (controller.engine.pendingSeekPosition ?? controller.engine.currentTime))
            let progress = fraction(position, of: duration)
            let buffered = fraction(controller.engine.bufferedTime, of: duration)
            let bufferedRanges = controller.engine.bufferedRanges
            let targetFraction = prebufferingTarget.map { fraction($0, of: duration) }
            let isBarScrubbing = controller.isScrubbing && controller.scrubSource == .bar
            let knobSize: CGFloat = isBarScrubbing ? 16 : 10

            Canvas { context, size in
                draw(
                    in: &context, size: size, progress: progress, buffered: buffered,
                    bufferedRanges: bufferedRanges, targetFraction: targetFraction,
                    duration: duration, thick: isBarScrubbing
                )
            }
            .frame(height: 14)
            .overlay(alignment: .leading) {
                ZStack {
                    if isBarScrubbing {
                        Circle()
                            .fill(VelaTheme.accentLight.opacity(0.34))
                            .frame(width: knobSize + 10, height: knobSize + 10)
                    }
                    Circle()
                        .fill(.white)
                        .frame(width: knobSize, height: knobSize)
                        .shadow(color: .black.opacity(0.42), radius: isBarScrubbing ? 5 : 2.5, y: 1)
                }
                .frame(width: knobSize, height: knobSize)
                .offset(x: min(max(0, width * progress - knobSize / 2), max(0, width - knobSize)))
            }
            .frame(maxHeight: .infinity)
            .contentShape(.rect)
            .overlay(alignment: .bottomLeading) {
                if isBarScrubbing, controller.scrubPreview.isEnabled, controller.preferences.scrubPreview == .window {
                    let size = previewSize(trackWidth: width)
                    let cardWidth = size.width + 12
                    ScrubPreviewFrame(
                        controller: controller,
                        size: size,
                        time: position,
                        delta: position - controller.scrubOrigin,
                        chapterTitle: chapterTitle(at: position)
                    )
                    .offset(
                        x: min(max(0, width * progress - cardWidth / 2), max(0, width - cardWidth)),
                        y: -(Self.height + Self.previewLift)
                    )
                    .transition(.scale(scale: 0.92, anchor: .bottom).combined(with: .opacity))
                    .allowsHitTesting(false)
                }
            }
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        guard duration > 0 else { return }
                        if controller.scrubTime == nil { controller.beginScrub(source: .bar) }
                        controller.updateScrub(to: duration * fraction(value.location.x, of: width))
                    }
                    .onEnded { _ in
                        if controller.scrubTime != nil { controller.endScrub() }
                    }
            )
            .animation(VelaTheme.Motion.interactive, value: isBarScrubbing)
            .sensoryFeedback(trigger: isBarScrubbing) { _, _ in
                controller.preferences.hapticScrubBar ? .impact(weight: .light) : nil
            }
        }
        .frame(height: Self.height)
        .disabled(controller.displayDuration <= 0)
        .accessibilityElement()
        .accessibilityLabel("播放进度")
        .accessibilityValue("\(PlayerTime.format(controller.engine.currentTime)) / \(PlayerTime.format(controller.displayDuration))")
        .accessibilityAdjustableAction { direction in
            switch direction {
            case .increment: controller.skipForward()
            case .decrement: controller.skipBackward()
            @unknown default: break
            }
        }
    }

    private func chapterTitle(at time: TimeInterval) -> String? {
        Self.binarySearchChapterTitle(in: chapters, at: time)
    }

    fileprivate static func binarySearchChapterTitle(in chapters: [MediaChapter], at time: TimeInterval) -> String? {
        guard !chapters.isEmpty else { return nil }
        let target = time + 0.5
        var lo = 0
        var hi = chapters.count - 1
        var matched = -1
        while lo <= hi {
            let mid = (lo + hi) >> 1
            if chapters[mid].start <= target {
                matched = mid
                lo = mid + 1
            } else {
                hi = mid - 1
            }
        }
        guard matched >= 0,
              let name = chapters[matched].name?.trimmingCharacters(in: .whitespacesAndNewlines),
              !name.isEmpty else { return nil }
        return name
    }

    private func draw(
        in context: inout GraphicsContext, size: CGSize, progress: Double, buffered: Double,
        bufferedRanges: [ClosedRange<TimeInterval>], targetFraction: Double?,
        duration: TimeInterval, thick: Bool
    ) {
        let width = size.width
        let midY = size.height / 2
        let lineWidth: CGFloat = thick ? 6.5 : 4
        let halfCap = lineWidth / 2
        let playedX = width * progress
        let style = StrokeStyle(lineWidth: lineWidth, lineCap: .round)

        var bounds: [CGFloat] = []
        bounds.reserveCapacity(chapters.count + 2)
        bounds.append(0)
        if duration > 0 {
            for chapter in chapters where chapter.start > 0 && chapter.start < duration {
                bounds.append(CGFloat(chapter.start / duration) * width)
            }
        }
        bounds.append(width)

        var cachedSpans: [(CGFloat, CGFloat)] = []
        if duration > 0 {
            cachedSpans.reserveCapacity(bufferedRanges.count + 1)
            for range in bufferedRanges {
                let s = CGFloat(fraction(range.lowerBound, of: duration)) * width
                let e = CGFloat(fraction(range.upperBound, of: duration)) * width
                if e > s + 0.5 { cachedSpans.append((s, e)) }
            }
            let bufferedX = width * buffered
            if bufferedX > playedX + 0.5 {
                cachedSpans.append((playedX, bufferedX))
            }
        }

        // 批处理合并所有章节底轨与缓存段路径
        var trackPath = Path()
        var cachedPath = Path()
        for index in 0..<(bounds.count - 1) {
            let a = bounds[index]
            let b = bounds[index + 1]
            let segStart = a + (a > 0 ? Self.segmentGap / 2 : halfCap)
            let segEnd = b - (b < width ? Self.segmentGap / 2 : halfCap)
            guard segEnd > segStart else { continue }

            trackPath.move(to: CGPoint(x: segStart, y: midY))
            trackPath.addLine(to: CGPoint(x: segEnd, y: midY))

            for (spanStart, spanEnd) in cachedSpans {
                let clippedStart = max(segStart, spanStart)
                let clippedEnd = min(segEnd, spanEnd)
                guard clippedEnd > clippedStart + 0.5 else { continue }
                cachedPath.move(to: CGPoint(x: clippedStart, y: midY))
                cachedPath.addLine(to: CGPoint(x: clippedEnd, y: midY))
            }
        }

        context.stroke(trackPath, with: .color(Self.unbufferedTrackColor), style: style)
        if !cachedPath.isEmpty {
            context.stroke(cachedPath, with: .color(Self.bufferedTrackColor), style: style)
        }

        // Vela 品牌蓝渐变已播放段
        if playedX > halfCap {
            var played = Path()
            played.move(to: CGPoint(x: halfCap, y: midY))
            played.addLine(to: CGPoint(x: min(width - halfCap, playedX), y: midY))
            context.stroke(
                played,
                with: .linearGradient(
                    Gradient(colors: [VelaTheme.accentDeep, VelaTheme.accentLight]),
                    startPoint: CGPoint(x: 0, y: midY),
                    endPoint: CGPoint(x: max(playedX, 1), y: midY)
                ),
                style: style
            )
        }

        // 片头 / 片尾区段轻标记点
        if duration > 0, !segments.isEmpty {
            var markerPoints: [TimeInterval] = []
            for seg in segments {
                if seg.start > 0 && seg.start < duration { markerPoints.append(seg.start) }
                if let end = seg.end, end > 0 && end < duration { markerPoints.append(end) }
            }
            let radius: CGFloat = thick ? 3.5 : 2.6
            for point in markerPoints {
                let x = min(max(radius + 1, CGFloat(point / duration) * width), width - radius - 1)
                let rect = CGRect(x: x - radius, y: midY - radius, width: radius * 2, height: radius * 2)
                context.fill(Path(ellipseIn: rect), with: .color(.white.opacity(0.92)))
            }
        }

        // 后台预缓冲目标位置信标
        if let targetFraction {
            let targetX = min(max(halfCap, width * targetFraction), width - halfCap)
            let haloRadius: CGFloat = lineWidth * 1.05
            let dotRadius: CGFloat = lineWidth * 0.52
            context.fill(
                Path(ellipseIn: CGRect(x: targetX - haloRadius, y: midY - haloRadius, width: haloRadius * 2, height: haloRadius * 2)),
                with: .color(VelaTheme.accentLight.opacity(0.42))
            )
            context.fill(
                Path(ellipseIn: CGRect(x: targetX - dotRadius, y: midY - dotRadius, width: dotRadius * 2, height: dotRadius * 2)),
                with: .color(.white)
            )
        }
    }

    private func previewSize(trackWidth: CGFloat) -> CGSize {
        let width: CGFloat = trackWidth < 400 ? 176 : 236
        return CGSize(width: width, height: width * 9 / 16)
    }

    private func fraction(_ value: Double, of total: Double) -> Double {
        guard total > 0, value.isFinite else { return 0 }
        return min(1, max(0, value / total))
    }
}

/// 底部进度条拖动预览卡：16:9 缩略图 + 时间与偏移量 + 章节标题，采用 iOS 玻璃卡片质感。
private struct ScrubPreviewFrame: View {
    let controller: PlayerController
    let size: CGSize
    let time: TimeInterval
    let delta: TimeInterval
    let chapterTitle: String?

    var body: some View {
        VStack(spacing: 6) {
            ZStack {
                Color.black
                if let image = controller.scrubPreview.image {
                    // 预览框 2 倍像素即可，再大只是放大低分辨率的预览源。
                    ScrubPreviewImage(image: image, controller: controller, pixelSize: CGSize(width: size.width * 2, height: size.height * 2))
                } else {
                    ProgressView().controlSize(.small).tint(.white)
                }
            }
            .overlay(alignment: .bottomTrailing) {
                if controller.scrubPreview.image != nil, controller.scrubPreview.isLoading {
                    ProgressView()
                        .controlSize(.mini)
                        .tint(.white)
                        .padding(5)
                        .background(.black.opacity(0.55), in: .circle)
                        .padding(6)
                }
            }
            .frame(width: size.width, height: size.height)
            .clipShape(.rect(cornerRadius: 10, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(.white.opacity(0.24), lineWidth: 0.75)
            )

            VStack(spacing: 3) {
                HStack(spacing: 6) {
                    Text(PlayerTime.format(time))
                        .font(.footnote.weight(.bold).monospacedDigit())
                        .foregroundStyle(.white)
                        .contentTransition(.numericText())
                    if abs(delta) >= 1 {
                        Text((delta >= 0 ? "+" : "-") + PlayerTime.format(abs(delta)))
                            .font(.caption2.weight(.bold).monospacedDigit())
                            .foregroundStyle(VelaTheme.accentLight)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(VelaTheme.accentLight.opacity(0.18), in: .capsule)
                    }
                }
                if let chapterTitle {
                    Text(chapterTitle)
                        .font(.caption2.weight(.medium))
                        .foregroundStyle(.white.opacity(0.76))
                        .lineLimit(1)
                }
            }
            .frame(maxWidth: size.width)
        }
        .padding(7)
        .glassEffect(.regular, in: .rect(cornerRadius: 18))
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .strokeBorder(.white.opacity(0.22), lineWidth: 0.6)
        )
        .shadow(color: .black.opacity(0.46), radius: 16, y: 6)
    }
}

/// 全场景进度跳转预览浮层（独立于控制层显隐）：
/// - 屏幕中间横向滑动调节进度：在画面中上方浮出居中玻璃预览卡（小图 + 时间 + 偏移量 + 章节 + 迷你进度条）；
/// - 快进 / 快退等离散跳转（双击、按钮、快捷键）：在画面上方浮出紧凑小图预览卡，连续点击自动累加偏移量。
struct PlayerSeekPreviewOverlay: View {
    let controller: PlayerController
    var chapters: [MediaChapter] = []

    var body: some View {
        GeometryReader { proxy in
            let compact = proxy.size.width < 520
            ZStack {
                if controller.isScrubbing, controller.scrubSource == .gesture, let time = controller.scrubTime {
                    let showThumbnail = controller.preferences.scrubPreview == .window && controller.scrubPreview.isEnabled
                    gestureScrubCard(time: time, compact: compact)
                        .transition(.scale(scale: 0.93).combined(with: .opacity))
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                        .padding(.top, portraitTopPadding(in: proxy, showThumbnail: showThumbnail, hasChapter: chapterTitle(at: time) != nil))
                } else if !controller.isScrubbing, let jump = controller.jumpPreview {
                    quickJumpCard(jump: jump, compact: compact)
                        .transition(.scale(scale: 0.92).combined(with: .opacity))
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                        .padding(.top, 50)
                }
            }
            .animation(VelaTheme.Motion.snappy, value: controller.isScrubbing)
            .animation(VelaTheme.Motion.snappy, value: controller.jumpPreview != nil)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    /// 竖屏存在上方黑边时把预览卡片紧贴放置在视频画面上边缘之上，避免遮挡居中视频主体。
    private func portraitTopPadding(in proxy: GeometryProxy, showThumbnail: Bool, hasChapter: Bool) -> CGFloat {
        guard proxy.size.height > proxy.size.width else { return 42 }
        let video = controller.engine.videoSize
        guard controller.videoGravity == .fit, controller.quarterTurns % 2 == 0,
              video.width > 0, video.height > 0 else {
            return proxy.size.height * 0.16
        }
        let insets = proxy.safeAreaInsets
        let fullWidth = proxy.size.width + insets.leading + insets.trailing
        let fullHeight = proxy.size.height + insets.top + insets.bottom
        let videoHeight = min(fullHeight, fullWidth * video.height / video.width)
        let videoTopInSafe = (fullHeight - videoHeight) / 2 - insets.top
        let estimatedHeight: CGFloat = showThumbnail ? (hasChapter ? 216 : 196) : (hasChapter ? 104 : 88)
        guard videoTopInSafe >= 140 else { return max(20, proxy.size.height * 0.14) }
        return max(20, videoTopInSafe - estimatedHeight - 16)
    }

    @ViewBuilder
    private func gestureScrubCard(time: TimeInterval, compact: Bool) -> some View {
        let duration = controller.displayDuration
        let delta = time - controller.scrubOrigin
        let showThumbnail = controller.preferences.scrubPreview == .window && controller.scrubPreview.isEnabled
        let thumbWidth: CGFloat = compact ? 204 : 244
        let thumbSize = CGSize(width: thumbWidth, height: thumbWidth * 9 / 16)
        let progress = duration > 0 ? min(1, max(0, time / duration)) : 0
        let buffered = duration > 0 ? min(1, max(progress, controller.engine.bufferedTime / duration)) : progress

        VStack(spacing: 8) {
            if showThumbnail {
                thumbnailBox(size: thumbSize)
            }
            VStack(spacing: 5) {
                HStack(spacing: 8) {
                    Text(PlayerTime.format(time))
                        .font(.headline.weight(.bold).monospacedDigit())
                        .foregroundStyle(.white)
                    if duration > 0 {
                        Text("/ \(PlayerTime.format(duration))")
                            .font(.subheadline.weight(.medium).monospacedDigit())
                            .foregroundStyle(.white.opacity(0.68))
                    }
                    if abs(delta) >= 1 {
                        Text((delta >= 0 ? "+" : "-") + PlayerTime.format(abs(delta)))
                            .font(.caption.weight(.bold).monospacedDigit())
                            .foregroundStyle(VelaTheme.accentLight)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2.5)
                            .background(VelaTheme.accentLight.opacity(0.18), in: .capsule)
                    }
                }
                if let chapter = chapterTitle(at: time) {
                    Text(chapter)
                        .font(.caption)
                        .foregroundStyle(.white.opacity(0.75))
                        .lineLimit(1)
                }
                if duration > 0 {
                    miniProgressBar(width: showThumbnail ? thumbWidth : 196, progress: progress, buffered: buffered)
                        .padding(.top, 2)
                }
            }
            .frame(maxWidth: showThumbnail ? thumbWidth : 240)
        }
        .padding(showThumbnail ? 10 : 14)
        .glassEffect(.regular.tint(.black.opacity(0.55)), in: .rect(cornerRadius: 20))
        .overlay(
            RoundedRectangle(cornerRadius: 20, style: .continuous)
                .strokeBorder(.white.opacity(0.22), lineWidth: 0.6)
        )
        .shadow(color: .black.opacity(0.46), radius: 18, y: 8)
    }

    @ViewBuilder
    private func quickJumpCard(jump: PlayerController.JumpPreview, compact: Bool) -> some View {
        let showThumbnail = controller.preferences.scrubPreview != .off && controller.scrubPreview.isEnabled
        let thumbWidth: CGFloat = compact ? 168 : 204
        let thumbSize = CGSize(width: thumbWidth, height: thumbWidth * 9 / 16)
        let progress = jump.duration > 0 ? min(1, max(0, jump.targetTime / jump.duration)) : 0
        let buffered = jump.duration > 0 ? min(1, max(progress, controller.engine.bufferedTime / jump.duration)) : progress
        let deltaSeconds = Int(jump.delta.rounded())

        VStack(spacing: 7) {
            if showThumbnail {
                thumbnailBox(size: thumbSize)
            }
            HStack(spacing: 6) {
                Image(systemName: jump.delta >= 0 ? "goforward" : "gobackward")
                    .font(.caption.weight(.bold))
                    .foregroundStyle(VelaTheme.accentLight)
                Text("\(deltaSeconds > 0 ? "+" : "")\(deltaSeconds) 秒")
                    .font(.subheadline.weight(.bold).monospacedDigit())
                    .foregroundStyle(.white)
                    .contentTransition(.numericText())
                Text("·")
                    .foregroundStyle(.white.opacity(0.45))
                Text(PlayerTime.format(jump.targetTime))
                    .font(.footnote.weight(.semibold).monospacedDigit())
                    .foregroundStyle(.white.opacity(0.85))
            }
            if jump.duration > 0 {
                miniProgressBar(width: showThumbnail ? thumbWidth : 168, progress: progress, buffered: buffered)
            }
        }
        .padding(9)
        .glassEffect(.regular.tint(.black.opacity(0.55)), in: .rect(cornerRadius: 18))
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .strokeBorder(.white.opacity(0.22), lineWidth: 0.6)
        )
        .shadow(color: .black.opacity(0.44), radius: 16, y: 6)
    }

    private func thumbnailBox(size: CGSize) -> some View {
        ZStack {
            Color.black
            if let image = controller.scrubPreview.image {
                ScrubPreviewImage(
                    image: image,
                    controller: controller,
                    pixelSize: CGSize(width: size.width * 2, height: size.height * 2)
                )
            } else {
                ProgressView().controlSize(.small).tint(.white)
            }
        }
        .overlay(alignment: .bottomTrailing) {
            if controller.scrubPreview.image != nil, controller.scrubPreview.isLoading {
                ProgressView()
                    .controlSize(.mini)
                    .tint(.white)
                    .padding(5)
                    .background(.black.opacity(0.55), in: .circle)
                    .padding(6)
            }
        }
        .frame(width: size.width, height: size.height)
        .clipShape(.rect(cornerRadius: 11, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .strokeBorder(.white.opacity(0.24), lineWidth: 0.75)
        )
    }

    private func miniProgressBar(width: CGFloat, progress: Double, buffered: Double) -> some View {
        ZStack(alignment: .leading) {
            Capsule().fill(PlayerScrubber.unbufferedTrackColor)
            Capsule()
                .fill(PlayerScrubber.bufferedTrackColor)
                .frame(width: width * buffered)
            Capsule()
                .fill(
                    LinearGradient(
                        colors: [VelaTheme.accentDeep, VelaTheme.accentLight],
                        startPoint: .leading,
                        endPoint: .trailing
                    )
                )
                .frame(width: max(4, width * progress))
        }
        .frame(width: width, height: 4)
    }

    private func chapterTitle(at time: TimeInterval) -> String? {
        PlayerScrubber.binarySearchChapterTitle(in: chapters, at: time)
    }
}

/// 拖动预览帧：开启 VR 转平面时按当前视角转成平面画面，与主画面一致（否则预览显示的是整幅 VR 原图）。
///
/// 转换在后台进行；新帧转换完成前继续显示上一张转换结果，避免在 VR 原图与平面画面之间闪烁。
struct ScrubPreviewImage: View {
    let image: CGImage
    let controller: PlayerController
    /// 转平面输出的像素尺寸（决定宽高比与清晰度）。
    let pixelSize: CGSize

    @State private var flattened: (source: ObjectIdentifier, image: CGImage)?

    private struct FlattenKey: Hashable {
        var source: ObjectIdentifier
        var layout: VRLayout?
        var view: VRViewState
        var width: Int
        var height: Int
    }

    var body: some View {
        let layout = controller.vrEnabled ? controller.effectiveVRLayout : nil
        Group {
            if layout == nil {
                Image(decorative: image, scale: 1).resizable().scaledToFit()
            } else if let flattened {
                Image(decorative: flattened.image, scale: 1).resizable().scaledToFill()
            } else {
                ProgressView().tint(.white)
            }
        }
        .task(id: FlattenKey(
            source: ObjectIdentifier(image), layout: layout, view: controller.vrState,
            width: Int(pixelSize.width), height: Int(pixelSize.height)
        )) {
            guard let layout else {
                flattened = nil
                return
            }
            let source = image, view = controller.vrState, size = pixelSize
            let result = await Task.detached(priority: .userInitiated) {
                VRPreviewFlattener.flatten(source, layout: layout, view: view, outputSize: size)
            }.value
            guard !Task.isCancelled, let result else { return }
            flattened = (ObjectIdentifier(source), result)
        }
    }
}

/// 拖动时在顶部居中显示：「当前 / 总时长」、迷你进度条、偏移量。用于全屏预览或关闭小图时的进度条拖动。
private struct ScrubTimeIndicator: View {
    let controller: PlayerController

    var body: some View {
        if let time = controller.scrubTime {
            let duration = controller.displayDuration
            let offset = time - controller.scrubOrigin
            let progress = duration > 0 ? min(1, max(0, time / duration)) : 0
            let buffered = duration > 0 ? min(1, max(progress, controller.engine.bufferedTime / duration)) : progress
            VStack(spacing: 6) {
                HStack(spacing: 6) {
                    Text(PlayerTime.format(time))
                        .font(.headline.weight(.bold).monospacedDigit())
                        .contentTransition(.numericText())
                    if duration > 0 {
                        Text("/ \(PlayerTime.format(duration))")
                            .font(.subheadline.weight(.medium).monospacedDigit())
                            .foregroundStyle(.white.opacity(0.68))
                    }
                    if abs(offset) >= 1 {
                        Text((offset >= 0 ? "+" : "-") + PlayerTime.format(abs(offset)))
                            .font(.caption.weight(.bold).monospacedDigit())
                            .foregroundStyle(VelaTheme.accentLight)
                            .padding(.horizontal, 6.5)
                            .padding(.vertical, 2)
                            .background(VelaTheme.accentLight.opacity(0.18), in: .capsule)
                    }
                }
                if duration > 0 {
                    ZStack(alignment: .leading) {
                        Capsule().fill(PlayerScrubber.unbufferedTrackColor)
                        Capsule()
                            .fill(PlayerScrubber.bufferedTrackColor)
                            .frame(width: 184 * buffered)
                        Capsule()
                            .fill(
                                LinearGradient(
                                    colors: [VelaTheme.accentDeep, VelaTheme.accentLight],
                                    startPoint: .leading,
                                    endPoint: .trailing
                                )
                            )
                            .frame(width: max(4, 184 * progress))
                    }
                    .frame(width: 184, height: 4)
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .glassEffect(.regular.tint(.black.opacity(0.55)), in: .rect(cornerRadius: 18))
            .overlay(
                RoundedRectangle(cornerRadius: 18, style: .continuous)
                    .strokeBorder(.white.opacity(0.22), lineWidth: 0.6)
            )
            .shadow(color: .black.opacity(0.42), radius: 14, y: 6)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
    }
}

/// 手势反馈：亮度、音量、倍速、快进快退与一次性提示。
struct PlayerHUDView: View {
    let controller: PlayerController

    var body: some View {
        ZStack {
            if let hud = controller.hud, !controller.isScrubbing, controller.jumpPreview == nil {
                hudContent(hud)
                    .foregroundStyle(.white)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .background(.black.opacity(0.54), in: .capsule)
                    .glassEffect(.regular.tint(.black.opacity(0.42)), in: .capsule)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 0.6))
                    .shadow(color: .black.opacity(0.32), radius: 12, y: 4)
                    .transition(.opacity.combined(with: .scale(scale: 0.92)))
                    .allowsHitTesting(false)
                    .frame(maxHeight: .infinity, alignment: .top)
                    .padding(.top, 72)
            }
        }
        .animation(VelaTheme.Motion.snappy, value: controller.hud)
    }

    @ViewBuilder
    private func hudContent(_ hud: PlayerController.HUD) -> some View {
        switch hud {
        case .brightness(let value):
            levelMeter(symbol: value < 0.3 ? "sun.min.fill" : "sun.max.fill", value: value, tint: .yellow)
        case .volume(let value):
            levelMeter(symbol: volumeSymbol(value), value: value, tint: VelaTheme.accentLight)
        case .speed(let rate):
            HStack(spacing: 7) {
                Image(systemName: "forward.fill")
                    .font(.footnote.weight(.bold))
                    .foregroundStyle(VelaTheme.accentLight)
                Text("\(rate.formatted())× 倍速")
                    .font(.subheadline.weight(.semibold).monospacedDigit())
            }
        case .skip(let seconds):
            Label("\(seconds > 0 ? "+" : "")\(Int(seconds)) 秒", systemImage: seconds > 0 ? "goforward" : "gobackward")
                .font(.subheadline.weight(.semibold).monospacedDigit())
        case .message(let text, let symbol):
            Label(text, systemImage: symbol)
                .font(.subheadline.weight(.medium))
        }
    }

    private func levelMeter(symbol: String, value: Double, tint: Color) -> some View {
        let clamped = min(1, max(0, value))
        return HStack(spacing: 10) {
            Image(systemName: symbol)
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(tint)
                .frame(width: 20)
                .contentTransition(.symbolEffect(.replace))
            Capsule()
                .fill(.white.opacity(0.24))
                .frame(width: 108, height: 4.5)
                .overlay(alignment: .leading) {
                    Capsule()
                        .fill(
                            LinearGradient(
                                colors: [tint.opacity(0.85), .white],
                                startPoint: .leading,
                                endPoint: .trailing
                            )
                        )
                        .frame(width: max(5, 108 * clamped), height: 4.5)
                }
            Text("\(Int((clamped * 100).rounded()))%")
                .font(.caption.weight(.semibold).monospacedDigit())
                .contentTransition(.numericText())
                .frame(width: 34, alignment: .trailing)
        }
    }

    private func volumeSymbol(_ value: Double) -> String {
        switch value {
        case ...0.001: "speaker.slash.fill"
        case ..<0.35: "speaker.wave.1.fill"
        case ..<0.7: "speaker.wave.2.fill"
        default: "speaker.wave.3.fill"
        }
    }
}

#if os(iOS)
/// 仅在 iOS 横屏（系统状态栏自动隐藏）时显示的极轻时间与电量弱提示，无底框、无色块。
private struct LandscapeStatusHint: View {
    var body: some View {
        TimelineView(.periodic(from: .now, by: 30)) { context in
            let battery = DeviceMetrics.batteryLevel()
            HStack(spacing: 5) {
                Text(context.date.formatted(date: .omitted, time: .shortened))
                if let battery {
                    Text("·")
                        .opacity(0.55)
                    Text("\(Int((battery * 100).rounded()))%")
                }
            }
            .font(.system(size: 11.5, weight: .medium).monospacedDigit())
            .foregroundStyle(.white.opacity(0.72))
            .shadow(color: .black.opacity(0.55), radius: 2, y: 1)
            .fixedSize()
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}
#endif

/// 系统 AirPlay 路由选择按钮。
#if os(iOS)
private struct AirPlayButton: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.tintColor = .white
        view.prioritizesVideoDevices = true
        return view
    }

    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}
#else
private struct AirPlayButton: NSViewRepresentable {
    func makeNSView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.isRoutePickerButtonBordered = false
        view.setRoutePickerButtonColor(.white, for: .normal)
        return view
    }

    func updateNSView(_ nsView: AVRoutePickerView, context: Context) {}
}
#endif
