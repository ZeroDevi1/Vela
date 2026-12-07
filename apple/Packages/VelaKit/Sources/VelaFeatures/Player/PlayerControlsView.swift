import AVKit
import SwiftUI
import UniformTypeIdentifiers
import VelaCore
import VelaDesignSystem
import VelaPlayer

/// 播放控制层。布局与 Android 版（`ControlsOverlay`）一致，保留 iOS 的 SF Symbols、原生菜单、AirPlay 与系统画中画：
///
/// - 顶部：返回、（横屏）剧集 Logo | 内核标签、AirPlay、画中画、媒体信息、画面比例、旋转、章节、更多
/// - 左侧居中：截图、锁定；右侧居中：倍速（＋ / 当前值 / －）
/// - 中央：快退、播放 / 暂停（缓冲时转圈）、快进
/// - 底部：上一集 / 下一集、标题块（剧名 · 单集 · HDR 标记，点按看单集信息）；时间 + 按章节分段的进度条；
///   剧集 / 音轨 / 字幕按钮（横屏在进度条右侧，竖屏居中在下方）
///
/// 按钮用半透明圆底而不是玻璃材质：玻璃需要对下方逐帧变化的视频实时模糊，十余个按钮叠在 4K 画面上会持续占用 GPU。
/// 拖动进度时只保留进度行，其余控件淡出，让预览帧与时间成为唯一焦点（与 Android 版相同）。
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
    /// 倍速 ＋ / － 的步长与范围，与 Android 版一致。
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
                .transition(.opacity.combined(with: .scale(scale: 0.985)))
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

    private var hasFailed: Bool {
        if case .failed = controller.engine.status { return true }
        return false
    }

    private func fullControls(landscape: Bool, compact: Bool) -> some View {
        let isGestureScrub = controller.isScrubbing && controller.scrubSource == .gesture
        let chrome: Double = controller.isScrubbing ? 0 : 1
        let edge: CGFloat = landscape ? 20 : 12
        let showTopScrubTime = controller.isScrubbing && controller.scrubSource == .bar
            && (controller.preferences.scrubPreview != .window || !controller.scrubPreview.isEnabled)
        return ZStack {
            VStack(spacing: 0) {
                VStack(spacing: 4) {
                    topSection(landscape: landscape, compact: compact)
                    #if os(iOS)
                    PlayerTopStatusStrip(controller: controller, landscape: landscape)
                    #endif
                }
                .opacity(chrome)
                .overlay(alignment: .top) {
                    if showTopScrubTime {
                        ScrubTimeIndicator(controller: controller)
                    }
                }
                Spacer(minLength: 0)
                bottomSection(landscape: landscape, chrome: chrome)
                    .opacity(isGestureScrub ? 0 : 1)
            }

            // 播放出错时中央显示错误与重试按钮，不再叠放传输控件与两侧按钮。
            if !hasFailed {
                HStack {
                    leftColumn(landscape: landscape, compact: compact)
                    Spacer(minLength: 0)
                    if buttons.speed { speedControl(landscape: landscape, compact: compact) }
                }
                .padding(.horizontal, edge)
                .opacity(chrome)

                transportControls(landscape: landscape, compact: compact)
                    .opacity(chrome)
            }
        }
        .padding(.horizontal, landscape ? 8 : 0)
        .background { scrims(landscape: landscape).opacity(isGestureScrub ? 0.35 : 1) }
        .foregroundStyle(.white)
        .animation(VelaTheme.Motion.interactive, value: controller.isScrubbing)
    }

    /// 上下多段缓出渐变遮罩：在暗场与高亮 HDR 画面上都平滑无断层，保证白色控件清晰易读。
    private func scrims(landscape: Bool) -> some View {
        VStack {
            LinearGradient(
                stops: [
                    .init(color: .black.opacity(0.72), location: 0),
                    .init(color: .black.opacity(0.38), location: 0.42),
                    .init(color: .black.opacity(0.10), location: 0.78),
                    .init(color: .clear, location: 1)
                ],
                startPoint: .top,
                endPoint: .bottom
            )
            .frame(height: landscape ? 148 : 196)
            Spacer()
            LinearGradient(
                stops: [
                    .init(color: .clear, location: 0),
                    .init(color: .black.opacity(0.12), location: 0.28),
                    .init(color: .black.opacity(0.46), location: 0.65),
                    .init(color: .black.opacity(0.78), location: 1)
                ],
                startPoint: .top,
                endPoint: .bottom
            )
            .frame(height: landscape ? 196 : 286)
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
    }

    // MARK: - 顶部

    private func topSection(landscape: Bool, compact: Bool = false) -> some View {
        #if os(macOS)
        let size = Self.barButtonSize
        let spacing: CGFloat = 8
        #else
        let size: CGFloat = compact ? 38 : (landscape ? 46 : 40)
        let spacing: CGFloat = compact ? 7 : 10
        #endif
        return HStack(spacing: spacing) {
            #if !os(macOS)
            circleButton("chevron.backward", label: "关闭播放器", size: size, action: onClose)
                .keyboardShortcut(.cancelAction)
            #endif
            if landscape, !compact, let logo = session.logoURL {
                CachedImage(url: logo, contentMode: .fit) { EmptyView() }
                    .frame(maxWidth: 200, maxHeight: 44, alignment: .leading)
                    #if !os(macOS)
                    .padding(.leading, 6)
                    #endif
                    .accessibilityHidden(true)
            }
            Spacer(minLength: 6)
            if session.canSwitchEngine {
                engineBadge(size: size)
            }
            #if os(macOS)
            circleButton(
                controller.isAlwaysOnTop ? "pin.fill" : "pin",
                label: controller.isAlwaysOnTop ? "取消窗口置顶" : "窗口置顶",
                size: size,
                isActive: controller.isAlwaysOnTop
            ) {
                controller.toggleAlwaysOnTop()
                controller.touchControls()
            }
            .help(controller.isAlwaysOnTop ? "取消窗口置顶（⌥⌘T）" : "窗口置顶（⌥⌘T）")
            #endif
            if buttons.cast {
                AirPlayButton()
                    .frame(width: size, height: size)
                    .background {
                        Circle()
                            .fill(Self.buttonFill)
                            .overlay(Circle().strokeBorder(.white.opacity(0.12), lineWidth: 0.5))
                    }
                    .accessibilityLabel("AirPlay")
            }
            if buttons.pictureInPicture {
                circleButton(controller.isPictureInPictureActive ? "pip.exit" : "pip.enter", label: "画中画", size: size) {
                    controller.requestPictureInPictureToggle()
                }
            }
            // 窄屏竖屏时将次要顶栏按钮收纳到「更多」菜单，保证顶栏绝不挤压换行或被屏幕裁切。
            if !compact {
                circleButton("info.circle", label: "媒体信息", size: size) { open(.info) }
                    .playerPanelPopover([.info], panel: $panel, session: session, arrowEdge: .bottom)
                if buttons.zoom {
                    circleButton(controller.videoGravity.symbol, label: "画面比例：\(controller.videoGravity.title)", size: size) {
                        controller.cycleVideoGravity()
                        controller.touchControls()
                    }
                }
            }
            #if os(iOS)
            if buttons.rotate, OrientationController.isSupported {
                circleButton("arrow.trianglehead.2.clockwise.rotate.90", label: "横竖屏切换", size: size) {
                    OrientationController.toggle()
                    controller.touchControls()
                }
            }
            #endif
            if !compact, buttons.chapters, session.chapters.count > 1 {
                circleButton("book", label: "章节", size: size) { open(.chapters) }
                    .playerPanelPopover([.chapters], panel: $panel, session: session, arrowEdge: .bottom)
            }
            moreMenu(size: size)
                .playerPanelPopover([.subtitleStyle, .subtitleDelay], panel: $panel, session: session, arrowEdge: .bottom)
        }
        #if os(macOS)
        .padding(.horizontal, 20)
        .padding(.top, 10)
        #else
        .padding(.horizontal, landscape ? 16 : 14)
        .padding(.top, landscape ? 8 : 4)
        #endif
    }

    /// 当前内核的胶囊标签（与顶栏圆形按钮同源材质与描边），固定单行尺寸防止窄屏挤压换行。
    private func engineBadge(size: CGFloat) -> some View {
        let current = controller.engine.kind
        let dotColor: Color = current == .avFoundation ? VelaTheme.accentLight : VelaTheme.accentSecondary
        return Menu {
            engineChoices
        } label: {
            HStack(spacing: 5) {
                Circle()
                    .fill(dotColor)
                    .frame(width: 5.5, height: 5.5)
                Text(Self.badgeText(current))
                    .font(.system(size: max(11, size * 0.31), weight: .bold, design: .rounded))
                    .tracking(0.3)
                    .lineLimit(1)
            }
            .padding(.horizontal, max(9, size * 0.25))
            .frame(height: size)
            .fixedSize(horizontal: true, vertical: false)
            .background {
                Capsule()
                    .fill(Self.buttonFill)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.12), lineWidth: 0.5))
            }
            .contentShape(.capsule)
        }
        .menuIndicator(.hidden)
        .buttonStyle(.plain)
        .fixedSize()
        .disabled(!session.canSwitchEngine)
        .accessibilityLabel("当前\(current.title)内核，点按切换内核")
    }

    /// 四个内核的单选列表（当前内核打勾），选择后从当前位置用新内核重新起播。
    @ViewBuilder
    private var engineChoices: some View {
        ForEach(PlaybackEngineKind.allCases, id: \.self) { kind in
            Toggle(isOn: Binding(
                get: { controller.engine.kind == kind },
                set: { if $0 { session.switchEngine(to: kind) } }
            )) { Text(kind.title) }
        }
    }

    private static func badgeText(_ kind: PlaybackEngineKind) -> String {
        switch kind {
        case .avFoundation: "AV"
        case .ksPlayer: "KS"
        }
    }

    private func moreMenu(size: CGFloat) -> some View {
        Menu {
            if session.canSwitchEngine {
                Menu("切换内核", systemImage: "arrow.left.arrow.right") { engineChoices }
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
                .font(.system(size: size * 0.45, weight: .semibold))
        }
        .menuIndicator(.hidden)
        .buttonStyle(OverlayCircleButtonStyle(size: size))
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

    /// macOS：不用触屏的中央大按钮与两侧按钮列（锁屏、竖排倍速），改为常见桌面播放器的结构——
    /// 顶栏（关闭、内核、画中画、信息、更多）+ 底部工具条（标题、进度、播放控制与各面板入口、倍速、全屏）。
    /// 键盘操作由菜单栏「播放」菜单提供（`PlayerCommands`）。
    private var macControls: some View {
        let chrome: Double = controller.isScrubbing ? 0 : 1
        let showTopScrubTime = controller.isScrubbing && controller.scrubSource == .bar
            && (controller.preferences.scrubPreview != .window || !controller.scrubPreview.isEnabled)
        let hasNavigation = (session.item?.kind == .episode || session.partPosition != nil) && buttons.switchMedia
        return VStack(spacing: 0) {
            topSection(landscape: true)
                .opacity(chrome)
                .overlay(alignment: .top) {
                    if showTopScrubTime {
                        ScrubTimeIndicator(controller: controller)
                    }
                }
            Spacer(minLength: 0)
            VStack(alignment: .leading, spacing: 6) {
                titleBlock.opacity(chrome)
                HStack(spacing: 10) {
                    PlaybackTimeLabel(controller: controller)
                    PlayerScrubber(controller: controller, chapters: session.chapters.map(\.chapter))
                }
                HStack(spacing: 8) {
                    if hasNavigation {
                        circleButton("backward.end.fill", label: "上一集", size: Self.barButtonSize) { session.playPreviousEpisode() }
                            .disabled(session.previousEpisode == nil)
                    }
                    if buttons.seek {
                        circleButton(Self.seekSymbol("gobackward", controller.preferences.seekBackwardSeconds), label: "快退", size: Self.barButtonSize) {
                            controller.skipBackward()
                        }
                    }
                    MacPlayPauseControl(session: session)
                    if buttons.seek {
                        circleButton(Self.seekSymbol("goforward", controller.preferences.seekForwardSeconds), label: "快进", size: Self.barButtonSize) {
                            controller.skipForward()
                        }
                    }
                    if hasNavigation {
                        circleButton("forward.end.fill", label: "下一集", size: Self.barButtonSize) { controller.playNextNow() }
                            .disabled(session.nextEpisode == nil)
                    }
                    Spacer(minLength: 0)
                    if buttons.screenshot {
                        circleButton("camera", label: "截图", size: Self.barButtonSize) { session.captureScreenshot() }
                    }
                    bottomActions
                    if buttons.speed { macSpeedMenu }
                    circleButton("arrow.up.left.and.arrow.down.right", label: "全屏", size: Self.barButtonSize) {
                        NSApp.keyWindow?.toggleFullScreen(nil)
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

    /// 倍速：当前倍速胶囊，非 1× 时以品牌高亮提示，与同排圆形按钮统一描边与阴影。
    private var macSpeedMenu: some View {
        let rate = controller.engine.rate
        let isCustom = abs(rate - 1) > 0.001
        return Menu {
            Picker("播放速度", selection: Binding(
                get: { controller.engine.rate },
                set: { controller.engine.setRate($0) }
            )) {
                ForEach(Self.speedPresets, id: \.self) { speed in
                    Text(speed == 1 ? "正常" : "\(speed.formatted())×").tag(speed)
                }
            }
            pinWhileOpen
        } label: {
            Text("\(rate.formatted())×")
                .font(.callout.weight(isCustom ? .bold : .semibold).monospacedDigit())
                .foregroundStyle(isCustom ? VelaTheme.accentLight : Color.white)
                .padding(.horizontal, 10)
                .frame(minWidth: Self.barButtonSize, minHeight: Self.barButtonSize)
                .background {
                    Capsule()
                        .fill(Self.buttonFill)
                        .overlay(Capsule().strokeBorder(isCustom ? VelaTheme.accentLight.opacity(0.45) : Color.white.opacity(0.18), lineWidth: 0.6))
                        .shadow(color: .black.opacity(0.28), radius: 6, y: 2)
                }
                .contentShape(.capsule)
        }
        .menuIndicator(.hidden)
        .buttonStyle(.plain)
        .fixedSize()
        .accessibilityLabel("播放速度")
        .accessibilityValue("\(rate.formatted())×")
    }
    #endif

    // MARK: - 两侧

    private func leftColumn(landscape: Bool, compact: Bool) -> some View {
        let size: CGFloat = compact ? 40 : (landscape ? 50 : 44)
        return VStack(spacing: compact ? 16 : 20) {
            if buttons.screenshot {
                circleButton("camera", label: "截图", size: size) { session.captureScreenshot() }
            }
            circleButton("lock.open", label: "锁定屏幕", size: size) {
                controller.isLocked = true
                controller.touchControls()
            }
        }
    }

    /// 右侧倍速：胶囊控制簇（上/下微调 0.25×，中间点按展开预设），呈现连贯的 iOS 悬浮控制感。
    private func speedControl(landscape: Bool, compact: Bool) -> some View {
        let size: CGFloat = compact ? 34 : (landscape ? 44 : 38)
        let rate = controller.engine.rate
        return VStack(spacing: compact ? 3 : 4) {
            Button { stepSpeed(Self.speedStep) } label: {
                Image(systemName: "plus")
                    .font(.system(size: size * 0.4, weight: .semibold))
                    .frame(width: size, height: size)
                    .contentShape(.circle)
            }
            .buttonStyle(.velaPress)
            .disabled(rate >= Self.speedRange.upperBound - 0.001)
            .opacity(rate >= Self.speedRange.upperBound - 0.001 ? 0.35 : 1)
            .accessibilityLabel("加快播放")

            Menu {
                Picker("播放速度", selection: Binding(
                    get: { controller.engine.rate },
                    set: { controller.engine.setRate($0) }
                )) {
                    ForEach(Self.speedPresets, id: \.self) { speed in
                        Text(speed == 1 ? "正常" : "\(speed.formatted())×").tag(speed)
                    }
                }
                pinWhileOpen
            } label: {
                Text("\(rate.formatted())×")
                    .font(.footnote.weight(rate == 1 ? .semibold : .bold).monospacedDigit())
                    .lineLimit(1)
                    .foregroundStyle(rate == 1 ? Color.white : VelaTheme.accentLight)
                    .padding(.horizontal, 6)
                    .frame(minWidth: size, minHeight: compact ? 26 : 30)
                    .fixedSize(horizontal: true, vertical: false)
                    .background(Capsule().fill(.white.opacity(rate == 1 ? 0.12 : 0.18)))
                    .contentShape(.capsule)
            }
            .menuIndicator(.hidden)
            .buttonStyle(.plain)
            .accessibilityLabel("播放速度")
            .accessibilityValue("\(rate.formatted())×")

            Button { stepSpeed(-Self.speedStep) } label: {
                Image(systemName: "minus")
                    .font(.system(size: size * 0.4, weight: .semibold))
                    .frame(width: size, height: size)
                    .contentShape(.circle)
            }
            .buttonStyle(.velaPress)
            .disabled(rate <= Self.speedRange.lowerBound + 0.001)
            .opacity(rate <= Self.speedRange.lowerBound + 0.001 ? 0.35 : 1)
            .accessibilityLabel("减慢播放")
        }
        .padding(.vertical, 5)
        .padding(.horizontal, 4)
        .background(Capsule().fill(Self.buttonFill))
        .overlay(Capsule().strokeBorder(.white.opacity(0.12), lineWidth: 0.5))
    }

    /// 按步长调整并对齐到 0.05×，消除浮点累加误差。
    private func stepSpeed(_ delta: Float) {
        let stepped = ((controller.engine.rate + delta) * 20).rounded() / 20
        controller.engine.setRate(min(max(stepped, Self.speedRange.lowerBound), Self.speedRange.upperBound))
        controller.touchControls()
    }

    // MARK: - 中央

    private func transportControls(landscape: Bool, compact: Bool) -> some View {
        let skipSize: CGFloat = compact ? 48 : 56
        let playSize: CGFloat = compact ? 64 : 74
        return HStack(spacing: compact ? 20 : (landscape ? 48 : 28)) {
            if buttons.seek {
                circleButton(Self.seekSymbol("gobackward", controller.preferences.seekBackwardSeconds), label: "快退", size: skipSize, iconScale: 0.5) {
                    controller.skipBackward()
                }
            }
            if buttons.playPause {
                PlayPauseControl(session: session, size: playSize, onClose: onClose)
            }
            if buttons.seek {
                circleButton(Self.seekSymbol("goforward", controller.preferences.seekForwardSeconds), label: "快进", size: skipSize, iconScale: 0.5) {
                    controller.skipForward()
                }
            }
        }
    }

    /// SF Symbols 只提供部分秒数的快进 / 快退图标，其余用通用图标。
    private static func seekSymbol(_ base: String, _ seconds: Int) -> String {
        [5, 10, 15, 30, 45, 60, 75, 90].contains(seconds) ? "\(base).\(seconds)" : base
    }

    // MARK: - 底部

    private func bottomSection(landscape: Bool, chrome: Double) -> some View {
        // 剧集与多段文件（CD1 / CD2）都提供上一个 / 下一个。
        let hasNavigation = (session.item?.kind == .episode || session.partPosition != nil) && buttons.switchMedia
        return VStack(spacing: 4) {
            HStack(spacing: 8) {
                if hasNavigation { episodeNavigation }
                titleBlock
                Spacer(minLength: 0)
            }
            .opacity(chrome)

            HStack(spacing: 12) {
                PlaybackTimeLabel(controller: controller)
                PlayerScrubber(controller: controller, chapters: session.chapters.map(\.chapter))
                if landscape {
                    bottomActions.opacity(chrome)
                }
            }
            if !landscape {
                bottomActions
                    .padding(.top, 8)
                    .opacity(chrome)
            }
        }
        .padding(.horizontal, landscape ? 16 : 14)
        .padding(.bottom, landscape ? 8 : 12)
    }

    private var episodeNavigation: some View {
        HStack(spacing: 8) {
            let isPart = session.partPosition != nil
            circleButton("backward.end.fill", label: isPart ? "上一段" : "上一集", size: Self.barButtonSize) { session.playPreviousEpisode() }
                .disabled(session.previousEpisode == nil)
            circleButton("forward.end.fill", label: isPart ? "下一段" : "下一集", size: Self.barButtonSize) { controller.playNextNow() }
                .disabled(session.nextEpisode == nil)
                // 下一集已预加载：服务器已开始准备，切换会更快。
                .overlay(alignment: .topTrailing) {
                    if session.isNextPreloaded {
                        Image(systemName: "bolt.fill")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundStyle(.yellow)
                            .accessibilityLabel("已预加载")
                    }
                }
        }
    }

    /// 标题块：剧名（次要）+ 单集 / 片名 + HDR 微型胶囊 + 箭头；左缘与下方时间轴严格齐平。
    private var titleBlock: some View {
        let title = controller.source?.title ?? ""
        let subtitle = controller.source?.subtitle
        return Button { open(.episodeInfo) } label: {
            VStack(alignment: .leading, spacing: 2) {
                if subtitle != nil {
                    Text(title)
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.white.opacity(0.72))
                        .lineLimit(1)
                }
                HStack(spacing: 7) {
                    Text(subtitle ?? title)
                        .font(.headline.weight(.semibold))
                        .lineLimit(1)
                    if let hdr = session.dynamicRangeLabel {
                        dynamicRangeBadge(hdr)
                    }
                    Image(systemName: "chevron.right")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.white.opacity(0.68))
                        .fixedSize()
                }
            }
            .padding(.trailing, 4)
            .frame(minHeight: 40, alignment: .leading)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityHint("查看单集信息")
        .playerPanelPopover([.episodeInfo], panel: $panel, session: session, arrowEdge: .top)
    }

    private func dynamicRangeBadge(_ hdr: String) -> some View {
        let isDolby = hdr.localizedCaseInsensitiveContains("Dolby")
        let textColor: Color = isDolby ? Color(red: 1.0, green: 0.86, blue: 0.56) : Color.white.opacity(0.92)
        let fillColor: Color = isDolby ? Color.orange.opacity(0.22) : Color.white.opacity(0.14)
        let strokeColor: Color = isDolby ? Color.orange.opacity(0.45) : Color.white.opacity(0.28)
        return Text(hdr)
            .font(.system(size: 10, weight: .bold, design: .rounded))
            .tracking(0.3)
            .lineLimit(1)
            .foregroundStyle(textColor)
            .padding(.horizontal, 6)
            .padding(.vertical, 2.5)
            .fixedSize()
            .background(Capsule().fill(fillColor))
            .overlay(Capsule().strokeBorder(strokeColor, lineWidth: 0.6))
    }

    /// 串流画质 / 剧集或分段 / 音轨 / 字幕（与 Android 版顺序一致）。
    private var bottomActions: some View {
        HStack(spacing: 12) {
            // 串流画质只对服务器条目有意义（由服务器按码率上限转码）；采用 HQ 徽标与 Android 端语义一致。
            if session.item != nil {
                let isQualityLimited = session.maxBitrateOverride != nil
                Button { open(.quality) } label: {
                    Text("HQ")
                        .font(.system(size: Self.barButtonSize * 0.27, weight: .bold, design: .rounded))
                        .tracking(0.3)
                        .foregroundStyle(isQualityLimited ? VelaTheme.accentLight : Color.white)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 2.5)
                        .overlay(
                            RoundedRectangle(cornerRadius: 4.5, style: .continuous)
                                .strokeBorder(isQualityLimited ? VelaTheme.accentLight : Color.white.opacity(0.9), lineWidth: 1.4)
                        )
                }
                .buttonStyle(OverlayCircleButtonStyle(size: Self.barButtonSize, isActive: isQualityLimited))
                .accessibilityLabel("串流画质")
                .disabled(session.isSwitchingStream)
                .playerPanelPopover([.quality], panel: $panel, session: session, arrowEdge: .top)
            }
            if !session.seasonEpisodes.isEmpty {
                circleButton("list.bullet", label: "剧集列表", size: Self.barButtonSize) { open(.episodes) }
                    .playerPanelPopover([.episodes], panel: $panel, session: session, arrowEdge: .top)
            }
            if session.partPosition != nil, !session.parts.isEmpty {
                circleButton("list.bullet", label: "分段列表", size: Self.barButtonSize) { open(.parts) }
                    .playerPanelPopover([.parts], panel: $panel, session: session, arrowEdge: .top)
            }
            if !session.audioOptions.isEmpty {
                let isMuted = controller.engine.isMuted
                circleButton(isMuted ? "speaker.slash" : "waveform", label: isMuted ? "音轨（已静音）" : "音轨", size: Self.barButtonSize) { open(.audio) }
                    .disabled(session.isSwitchingStream)
                    .playerPanelPopover([.audio], panel: $panel, session: session, arrowEdge: .top)
            }
            circleButton(
                session.selectedSubtitleIndex == nil ? "captions.bubble" : "captions.bubble.fill",
                label: "字幕",
                size: Self.barButtonSize,
                isActive: session.selectedSubtitleIndex != nil
            ) {
                open(.subtitle)
            }
            .disabled(session.isSwitchingStream)
            .playerPanelPopover([.subtitle], panel: $panel, session: session, arrowEdge: .top)
        }
    }

    // MARK: - 通用

    /// 圆形按钮底色（收轻不透明度与描边，降低对竖屏画面的视觉遮挡）。
    static let buttonFill = Color.black.opacity(0.28)

    /// 顶栏与底栏按钮的直径：iOS 按触控目标取 44pt；macOS 用鼠标操作，取接近系统工具栏控件的 32pt。
    #if os(macOS)
    static let barButtonSize: CGFloat = 32
    #else
    static let barButtonSize: CGFloat = 44
    #endif

    private func circleButton(_ symbol: String, label: String, size: CGFloat, iconScale: CGFloat = 0.45, isActive: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: size * iconScale, weight: .medium))
                .foregroundStyle(isActive ? VelaTheme.accentLight : Color.white)
                .contentTransition(.symbolEffect(.replace))
        }
        .buttonStyle(OverlayCircleButtonStyle(size: size, isActive: isActive))
        .accessibilityLabel(label)
    }

    private func lockedOverlay(landscape: Bool) -> some View {
        HStack {
            circleButton("lock.fill", label: "解除锁定", size: 52) {
                controller.isLocked = false
                controller.touchControls()
            }
            Spacer()
        }
        .padding(.horizontal, landscape ? 28 : 12)
        .frame(maxHeight: .infinity)
        .foregroundStyle(.white)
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

/// 独立订阅播放 / 缓冲状态的中央按钮（iOS）：状态切换与按压动画只刷新自身，不牵动整层控制栏。
private struct PlayPauseControl: View {
    let session: PlayerSession
    var size: CGFloat = 74
    let onClose: () -> Void
    @State private var isPressed = false

    var body: some View {
        let controller = session.controller
        let status = controller.engine.status
        let suppressingSeekSpinner = controller.engine.pendingSeekPosition != nil || controller.engine.isSeekTransitionActive
        let buffering = (status == .buffering && !suppressingSeekSpinner) || status == .loading || session.isSwitchingStream
        ZStack {
            Circle()
                .fill(PlayerControlsView.buttonFill)
                .overlay(Circle().strokeBorder(.white.opacity(0.16), lineWidth: 0.6))
            if buffering {
                PlayerBufferingRing(size: size * 0.48)
            } else {
                Image(systemName: controller.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: size * 0.43, weight: .semibold))
                    .offset(x: controller.isPlaying ? 0 : 2)
                    .contentTransition(.symbolEffect(.replace))
            }
        }
        .frame(width: size, height: size)
        .scaleEffect(isPressed ? 0.88 : 1)
        .animation(VelaTheme.Motion.bouncy, value: isPressed)
        .contentShape(.circle)
        .onTapGesture { controller.togglePlayPause() }
        .onLongPressGesture(minimumDuration: 0.6, pressing: { pressing in
            isPressed = pressing
        }) {
            if controller.preferences.longPressPlayPauseExits { onClose() }
        }
        .accessibilityElement()
        .accessibilityAddTraits(.isButton)
        .accessibilityLabel(controller.isPlaying ? "暂停" : "播放")
        .accessibilityAction { controller.togglePlayPause() }
    }
}

#if os(macOS)
/// 独立订阅播放 / 缓冲状态的 macOS 底栏播放按钮。
private struct MacPlayPauseControl: View {
    let session: PlayerSession

    var body: some View {
        let controller = session.controller
        let status = controller.engine.status
        let suppressingSeekSpinner = controller.engine.pendingSeekPosition != nil || controller.engine.isSeekTransitionActive
        if (status == .buffering && !suppressingSeekSpinner) || status == .loading || session.isSwitchingStream {
            ProgressView().controlSize(.small).tint(.white)
                .frame(width: 40, height: 40)
        } else {
            Button {
                controller.togglePlayPause()
            } label: {
                Image(systemName: controller.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: 20, weight: .medium))
                    .offset(x: controller.isPlaying ? 0 : 1)
                    .contentTransition(.symbolEffect(.replace))
            }
            .buttonStyle(OverlayCircleButtonStyle(size: 40))
            .accessibilityLabel(controller.isPlaying ? "暂停" : "播放")
        }
    }
}
#endif

/// 半透明圆底按钮：按下时轻微缩小；激活态带品牌高光描边；禁用时降低不透明度。
private struct OverlayCircleButtonStyle: ButtonStyle {
    let size: CGFloat
    var isActive = false

    func makeBody(configuration: Configuration) -> some View {
        CircleLabel(configuration: configuration, size: size, isActive: isActive)
    }

    private struct CircleLabel: View {
        let configuration: Configuration
        let size: CGFloat
        let isActive: Bool
        @Environment(\.isEnabled) private var isEnabled

        var body: some View {
            configuration.label
                .frame(width: size, height: size)
                .background {
                    Circle()
                        .fill(PlayerControlsView.buttonFill)
                        .overlay(
                            Circle()
                                .strokeBorder(isActive ? VelaTheme.accentLight.opacity(0.45) : Color.white.opacity(0.12), lineWidth: 0.5)
                        )
                }
                .contentShape(.circle)
                .opacity(isEnabled ? 1 : 0.4)
                .scaleEffect(configuration.isPressed ? 0.88 : 1)
                .animation(VelaTheme.Motion.bouncy, value: configuration.isPressed)
        }
    }
}

/// 「当前 / 总时长」：点按在总时长与剩余时长之间切换（「进度条时间模式」）。
/// 独立子视图：进度每 0.25 秒变化一次，只让这段文字刷新，不牵动整个控制层。
private struct PlaybackTimeLabel: View {
    let controller: PlayerController

    var body: some View {
        let prebuffering = controller.engine.isPrebufferingSeek
        let position = controller.scrubTime
            ?? (prebuffering ? controller.engine.currentTime : (controller.engine.pendingSeekPosition ?? controller.engine.currentTime))
        let duration = controller.displayDuration
        let remaining = controller.preferences.progressTimeMode == .remaining && duration > 0
        // 时长未知（起播中、直播）时不显示误导性的 0:00。
        let total = duration <= 0 ? "--:--" : remaining ? "-" + PlayerTime.format(max(0, duration - position)) : PlayerTime.format(duration)
        Text("\(PlayerTime.format(position))\(Text(" / \(total)").foregroundStyle(.white.opacity(0.72)))")
            .font(.footnote.weight(.medium).monospacedDigit())
            .lineLimit(1)
            .fixedSize(horizontal: true, vertical: false)
            .padding(.vertical, 6)
            .contentShape(.rect)
            .onTapGesture {
                let preferences = controller.preferences
                preferences.progressTimeMode = preferences.progressTimeMode == .total ? .remaining : .total
                controller.touchControls()
            }
    }
}

// MARK: - 进度条

/// 细进度条：未播放 / 已缓冲 / 已播放三段，拖动时轨道加粗、圆形滑块放大，并在上方浮出跟随位置的预览卡。
/// 不用系统 `Slider`：需要缓冲段，并且预览卡要按滑块的横向位置定位。
fileprivate struct PlayerScrubber: View {
    let controller: PlayerController
    /// 章节列表，用于分段显示未播放轨道并在预览卡中展示当前章节名。
    var chapters: [MediaChapter] = []

    private static let segmentGap: CGFloat = 5
    /// 预览卡底边距进度条顶部的距离：越过手指与次级按钮行，避免遮挡操作区。
    private static let previewLift: CGFloat = 34
    private static let height: CGFloat = 32
    /// 未缓存底轨与已缓存进度的分层色调：通透熏黑底轨 + 清澈银白缓冲段，暗场与亮场均清晰可读。
    fileprivate static let unbufferedTrackColor = Color.white.opacity(0.22)
    fileprivate static let bufferedTrackColor = Color.white.opacity(0.58)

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
            let knobSize: CGFloat = isBarScrubbing ? 18 : 12.5

            Canvas { context, size in
                draw(
                    in: &context, size: size, progress: progress, buffered: buffered,
                    bufferedRanges: bufferedRanges, targetFraction: targetFraction,
                    duration: duration, thick: isBarScrubbing
                )
            }
            .frame(height: 12)
            .overlay(alignment: .leading) {
                ZStack {
                    if isBarScrubbing {
                        Circle()
                            .fill(VelaTheme.accentLight.opacity(0.32))
                            .frame(width: knobSize + 10, height: knobSize + 10)
                    }
                    Circle()
                        .fill(.white)
                        .frame(width: knobSize, height: knobSize)
                        .shadow(color: .black.opacity(0.45), radius: isBarScrubbing ? 6 : 3, y: 1.5)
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
        let lineWidth: CGFloat = thick ? 7 : 4.5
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

        // 批处理合并所有章节底轨与缓存段路径：整条进度条仅需 3 次 stroke，120 Hz 拖动零卡顿。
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

        // 第三层：已播放品牌渐变高亮段。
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

        // 后台预缓冲目标位置信标：提示目标关键帧正在预读就绪。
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
                    gestureScrubCard(time: time, compact: compact)
                        .transition(.scale(scale: 0.93).combined(with: .opacity))
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                        .padding(.top, proxy.size.height > proxy.size.width ? proxy.size.height * 0.22 : 42)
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

/// 手势反馈：亮度、音量（带 iOS 控制中心风格动态液态进度条）、倍速、快进快退与一次性提示。
struct PlayerHUDView: View {
    let controller: PlayerController

    var body: some View {
        ZStack {
            if let hud = controller.hud, !controller.isScrubbing, controller.jumpPreview == nil {
                hudContent(hud)
                    .foregroundStyle(.white)
                    .padding(.horizontal, 18)
                    .padding(.vertical, 11)
                    .glassEffect(.regular.tint(.black.opacity(0.55)), in: .capsule)
                    .overlay(Capsule().strokeBorder(.white.opacity(0.22), lineWidth: 0.6))
                    .shadow(color: .black.opacity(0.38), radius: 14, y: 5)
                    .transition(.opacity.combined(with: .scale(scale: 0.9)))
                    .allowsHitTesting(false)
                    .frame(maxHeight: .infinity, alignment: .top)
                    .padding(.top, 76)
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
            HStack(spacing: 8) {
                Image(systemName: "forward.fill")
                    .font(.subheadline.weight(.bold))
                    .foregroundStyle(VelaTheme.accentLight)
                Text("\(rate.formatted())× 倍速")
                    .font(.subheadline.weight(.bold).monospacedDigit())
            }
        case .skip(let seconds):
            Label("\(seconds > 0 ? "+" : "")\(Int(seconds)) 秒", systemImage: seconds > 0 ? "goforward" : "gobackward")
                .font(.subheadline.weight(.bold).monospacedDigit())
        case .message(let text, let symbol):
            Label(text, systemImage: symbol)
                .font(.subheadline.weight(.semibold))
        }
    }

    private func levelMeter(symbol: String, value: Double, tint: Color) -> some View {
        let clamped = min(1, max(0, value))
        return HStack(spacing: 10) {
            Image(systemName: symbol)
                .font(.body.weight(.semibold))
                .foregroundStyle(tint)
                .frame(width: 22)
                .contentTransition(.symbolEffect(.replace))
            Capsule()
                .fill(.white.opacity(0.22))
                .frame(width: 112, height: 6)
                .overlay(alignment: .leading) {
                    Capsule()
                        .fill(
                            LinearGradient(
                                colors: [tint.opacity(0.85), .white],
                                startPoint: .leading,
                                endPoint: .trailing
                            )
                        )
                        .frame(width: max(6, 112 * clamped), height: 6)
                }
            Text("\(Int((clamped * 100).rounded()))%")
                .font(.caption.weight(.bold).monospacedDigit())
                .contentTransition(.numericText())
                .frame(width: 36, alignment: .trailing)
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

/// 中央细圆环缓冲指示器（对齐 Android 播放器的轻盈动效，替代过粗的系统大菊花）。
private struct PlayerBufferingRing: View {
    let size: CGFloat
    @State private var spinning = false

    var body: some View {
        Circle()
            .trim(from: 0.08, to: 0.78)
            .stroke(
                AngularGradient(
                    colors: [.white.opacity(0.15), .white],
                    center: .center
                ),
                style: StrokeStyle(lineWidth: 2.8, lineCap: .round)
            )
            .frame(width: size, height: size)
            .rotationEffect(.degrees(spinning ? 360 : 0))
            .onAppear {
                withAnimation(.linear(duration: 0.9).repeatForever(autoreverses: false)) {
                    spinning = true
                }
            }
            .accessibilityLabel("正在缓冲")
    }
}

#if os(iOS)
/// 顶栏下方紧凑状态条（电量、时间、实时网速），对齐 Android 端播放控制层信息密度；仅在控制层显示时采样。
private struct PlayerTopStatusStrip: View {
    let controller: PlayerController
    let landscape: Bool
    @State private var sampler = DeviceMetricsSampler()

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { context in
            let battery = DeviceMetrics.batteryLevel()
            let engineBps = controller.engine.networkThroughput.map { $0 / 8.0 }
            let sampledBps = sampler.networkBytesPerSecond(at: context.date)
            let speedText = (engineBps ?? sampledBps).flatMap(Self.formatByteRate)

            HStack(spacing: 8) {
                Spacer(minLength: 0)
                if let battery {
                    let percent = Int((battery * 100).rounded())
                    Text("\(percent)")
                        .font(.system(size: 11, weight: .bold).monospacedDigit())
                        .foregroundStyle(.black.opacity(0.88))
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(
                            RoundedRectangle(cornerRadius: 4.5, style: .continuous)
                                .fill(percent <= 20 ? Color.orange : Color(red: 0.27, green: 0.84, blue: 0.47))
                        )
                }
                Text(context.date.formatted(date: .omitted, time: .shortened))
                    .font(.caption.weight(.semibold).monospacedDigit())
                if let speedText {
                    Text(speedText)
                        .font(.caption.weight(.semibold).monospacedDigit())
                        .foregroundStyle(.white.opacity(0.88))
                }
            }
            .foregroundStyle(.white.opacity(0.92))
            .shadow(color: .black.opacity(0.65), radius: 2, y: 1)
            .padding(.horizontal, landscape ? 18 : 16)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private static func formatByteRate(_ bytesPerSecond: Double) -> String? {
        guard bytesPerSecond.isFinite, bytesPerSecond >= 0 else { return nil }
        if bytesPerSecond >= 1_000_000 {
            return String(format: "%.1f MB/s", bytesPerSecond / 1_000_000)
        }
        return String(format: "%.0f KB/s", bytesPerSecond / 1_000)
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
