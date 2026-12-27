import SwiftUI
import VelaCore
import VelaPlayer

/// 设置中「播放」相关的子页面入口。
struct PlaybackSettingsLinks: View {
    var body: some View {
        NavigationLink("播放设置") { PlayerSettingsView() }
        NavigationLink("视频设置") { VideoSettingsView() }
        NavigationLink("音频设置") { AudioSettingsView() }
        NavigationLink("字幕设置") { SubtitleSettingsView() }
        #if os(iOS)
        NavigationLink("播放手势") { GestureSettingsView() }
        #endif
        NavigationLink("界面偏好") { InterfaceSettingsView() }
    }
}

// MARK: - 播放设置

/// 播放内核选项卡片：名称、测试标签、能力说明与选中对勾（参考 Forward 的内核设置）。
private struct EngineOptionRow: View {
    let mode: PlaybackEngineMode
    let isSelected: Bool
    let select: () -> Void

    var body: some View {
        Button(action: select) {
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(mode.title).font(.body.weight(.semibold))
                    Text(mode.summary)
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 8)
                Image(systemName: "checkmark")
                    .font(.body.weight(.semibold))
                    .foregroundStyle(.tint)
                    .opacity(isSelected ? 1 : 0)
            }
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

private extension PlaybackEngineMode {
    var summary: String {
        switch self {
        case .ksPlayer:
            "默认 · 原文件直放，格式与字幕兼容性最佳"
        case .auto:
            "优先原生 AVPlayer，按需自动切换 KSPlayer"
        case .system:
            "原生 AVPlayer，能耗最低"
        }
    }
}

struct PlayerSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section("播放内核") {
                ForEach(PlaybackEngineMode.allCases, id: \.self) { mode in
                    EngineOptionRow(mode: mode, isSelected: prefs.engineMode == mode) {
                        prefs.engineMode = mode
                    }
                }
            }

            Section {
                Toggle("从上次进度播放", isOn: $prefs.resumePlayback)
                #if os(iOS)
                Toggle("切后台继续播放音频", isOn: $prefs.backgroundAudio)
                Toggle("回到前台自动播放", isOn: $prefs.resumeOnForeground)
                Toggle("暂停后自动锁屏", isOn: $prefs.lockWhenPaused)
                Toggle("后台自动画中画", isOn: $prefs.autoPictureInPicture)
                #endif
            }

            Section {
                Toggle("精准定位进度", isOn: $prefs.preciseSeek)
                Toggle("预缓冲切换", isOn: $prefs.prebufferSeek)
                Picker("快退时间", selection: $prefs.seekBackwardSeconds) {
                    ForEach(PlayerPreferences.seekIntervals, id: \.self) { Text("\($0) 秒").tag($0) }
                }
                Picker("快进时间", selection: $prefs.seekForwardSeconds) {
                    ForEach(PlayerPreferences.seekIntervals, id: \.self) { Text("\($0) 秒").tag($0) }
                }
                Picker("进度跳转预览", selection: $prefs.scrubPreview) {
                    ForEach(ScrubPreviewMode.allCases, id: \.self) { Text($0.title).tag($0) }
                }
            }

            Section("播放缓存") {
                Picker("预缓冲时长", selection: $prefs.forwardBufferSeconds) {
                    ForEach(PlayerPreferences.forwardBufferOptions, id: \.self) { seconds in
                        Text(Self.bufferOptionLabel(seconds)).tag(seconds)
                    }
                }
            }

            Section("剧集") {
                Picker("预加载下一集", selection: $prefs.preloadNextPercent) {
                    ForEach(PlayerPreferences.preloadOptions, id: \.self) { percent in
                        Text(percent == 0 ? "禁用" : "播放到 \(percent)%").tag(percent)
                    }
                }
                Toggle("自动跳过片头", isOn: $prefs.autoSkipIntro)
                Toggle("自动播放下一集", isOn: $prefs.autoPlayNext)
            }

            Section {
                Picker("默认串流画质", selection: $prefs.streamingQualityID) {
                    ForEach(TranscodeProfile.presets) { profile in
                        Text(profile.label).tag(profile.id)
                    }
                }
            } header: {
                Text("转码")
            } footer: {
                Text("选择低于片源码率或分辨率的档位时由服务器转码播放；原画不限制码率与分辨率。")
            }
        }
        .formStyle(.grouped)
        .navigationTitle("播放设置")
    }

    private static func bufferOptionLabel(_ seconds: Int) -> String {
        switch seconds {
        case 0: "自动"
        case ..<0: "尽可能多"
        case let s where s >= 3600 && s % 3600 == 0: "\(s / 3600) 小时"
        case let s where s >= 60 && s % 60 == 0: "\(s / 60) 分钟"
        default: "\(seconds) 秒"
        }
    }
}

// MARK: - 视频设置

struct VideoSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section("解码（KSPlayer）") {
                Picker("首选解码模式", selection: $prefs.decodeMode) {
                    ForEach(DecodeMode.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                if prefs.decodeMode != .hardware {
                    Picker("软件解码线程", selection: $prefs.softwareDecodeThreads) {
                        ForEach(PlayerPreferences.decodeThreadOptions, id: \.self) { Text($0 == 0 ? "自动" : "\($0)").tag($0) }
                    }
                }
            }

            Section("视频截图") {
                Picker("截图格式", selection: $prefs.screenshotFormat) {
                    ForEach(ScreenshotFormat.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
                if prefs.screenshotFormat != .png {
                    Stepper(value: $prefs.screenshotQuality, in: 0.1...1, step: 0.1) {
                        LabeledContent("\(prefs.screenshotFormat == .heic ? "HEIC" : "JPEG") 图像质量", value: "\(Int((prefs.screenshotQuality * 100).rounded()))%")
                    }
                }
                #if os(iOS)
                Toggle("自动保存到相册", isOn: $prefs.screenshotSavesToPhotos)
                #endif
            }
        }
        .formStyle(.grouped)
        .navigationTitle("视频设置")
    }
}

// MARK: - 音频设置

struct AudioSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section {
                Toggle("记住所选音轨", isOn: $prefs.rememberAudioTrack)
                LanguagePicker(title: "音频首选语言", selection: $prefs.preferredAudioLanguage)
            }
            Section("多声道") {
                Toggle("杜比全景声", isOn: $prefs.enableAtmos)
                Toggle("原生多声道音频", isOn: $prefs.nativeAudio)
            }
            Section {
                Picker("音频转码模式", selection: $prefs.audioTranscodeMode) {
                    ForEach(AudioTranscodeMode.allCases) { mode in
                        Text("\(mode.title)（\(mode.channelBadge)）").tag(mode)
                    }
                }
            } header: {
                Text("转码")
            } footer: {
                Text(prefs.audioTranscodeMode.summary)
            }
        }
        .formStyle(.grouped)
        .navigationTitle("音频设置")
    }
}

// MARK: - 字幕设置

struct SubtitleSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section {
                Toggle("记住所选字幕", isOn: $prefs.rememberSubtitle)
                LanguagePicker(title: "字幕首选语言", selection: $prefs.preferredSubtitleLanguage)
            }

            Section("样式") {
                LabeledContent("字号") {
                    Slider(value: $prefs.subtitleScale, in: 0.6...2.0, step: 0.1) {
                        Text("字号")
                    } minimumValueLabel: {
                        Image(systemName: "textformat.size.smaller")
                    } maximumValueLabel: {
                        Image(systemName: "textformat.size.larger")
                    }
                }
                LabeledContent("底部距离") {
                    Slider(value: $prefs.subtitleBottomOffset, in: 0...200, step: 10) {
                        Text("底部距离")
                    }
                }
                Text("字幕预览 Subtitle Preview")
                    .font(.system(size: 20 * prefs.subtitleScale, weight: .semibold))
                    .foregroundStyle(.white)
                    .shadow(color: .black, radius: 2)
                    .frame(maxWidth: .infinity, minHeight: 80)
                    .background(.black.gradient, in: .rect(cornerRadius: 12))
                    .accessibilityHidden(true)
            }
        }
        .formStyle(.grouped)
        .navigationTitle("字幕设置")
    }
}

private struct LanguagePicker: View {
    let title: String
    @Binding var selection: String

    var body: some View {
        Picker(title, selection: $selection) {
            ForEach(PlayerPreferences.languageOptions, id: \.code) { Text($0.title).tag($0.code) }
        }
    }
}

// MARK: - 播放手势

#if os(iOS)
struct GestureSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section {
                Toggle("双指缩放画面", isOn: $prefs.pinchToZoom)
                if prefs.pinchToZoom {
                    Toggle("记住缩放大小", isOn: $prefs.rememberZoom)
                }
                Toggle("双指移动画面", isOn: $prefs.twoFingerPan)
                Toggle("双指单击重置画面", isOn: $prefs.twoFingerTapReset)
            }

            Section {
                Toggle("水平滑动调节进度", isOn: $prefs.enableSwipeSeek)
                Toggle("左侧上下滑动调亮度", isOn: $prefs.enableBrightnessSwipe)
                Toggle("右侧上下滑动调音量", isOn: $prefs.enableVolumeSwipe)
                Toggle("中间上下滑动切集", isOn: $prefs.enableSwipeSwitchMedia)
                Toggle("长按播放/暂停键退出", isOn: $prefs.longPressPlayPauseExits)
            }

            Section("倍速手势") {
                SpeedPicker(title: "左侧长按/双击倍速", selection: $prefs.leadingSpeed)
                SpeedPicker(title: "右侧长按/双击倍速", selection: $prefs.trailingSpeed)
            }

            Section("单击手势") {
                TapActionPicker(title: "单击屏幕中间", selection: $prefs.singleTapCenter, allowed: [.toggleControls, .playPause, .none])
                TapActionPicker(title: "单击屏幕两边", selection: $prefs.singleTapSides, allowed: [.toggleControls, .playPause, .none])
            }

            Section("双击手势") {
                TapActionPicker(title: "双击屏幕中间", selection: $prefs.doubleTapCenter, allowed: [.playPause, .toggleControls, .speed, .none])
                TapActionPicker(title: "双击屏幕两边", selection: $prefs.doubleTapSides, allowed: [.seek, .playPause, .speed, .none])
            }

            Section("震动反馈") {
                Toggle("长按屏幕", isOn: $prefs.hapticLongPress)
                Toggle("滑动调节进度", isOn: $prefs.hapticSwipeSeek)
                Toggle("拖动进度条", isOn: $prefs.hapticScrubBar)
            }
        }
        .formStyle(.grouped)
        .navigationTitle("播放手势")
    }
}

private struct SpeedPicker: View {
    let title: String
    @Binding var selection: Float

    var body: some View {
        Picker(title, selection: $selection) {
            ForEach(PlayerPreferences.speedOptions, id: \.self) { Text(String(format: "%.2f X", $0)).tag($0) }
        }
    }
}

private struct TapActionPicker: View {
    let title: String
    @Binding var selection: PlayerTapAction
    let allowed: [PlayerTapAction]

    var body: some View {
        Picker(title, selection: $selection) {
            ForEach(allowed, id: \.self) { Text($0.title).tag($0) }
        }
    }
}
#endif

// MARK: - 界面偏好

struct InterfaceSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            #if os(iOS)
            Section {
                NavigationLink("OSD 信息显示") { OSDSettingsView() }
                NavigationLink("自定义播放器按钮") { PlayerButtonsSettingsView() }
            }
            #endif

            #if os(iOS)
            Section("亮度") {
                Toggle("播放器独立亮度", isOn: $prefs.independentBrightness)
            }
            #endif

            Section("控制栏") {
                Picker("进度条时间模式", selection: $prefs.progressTimeMode) {
                    ForEach(ProgressTimeMode.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Picker("自动隐藏", selection: $prefs.autoHideSeconds) {
                    ForEach(PlayerPreferences.autoHideOptions, id: \.self) { Text($0 == 0 ? "从不" : "\($0) 秒").tag($0) }
                }
            }

            #if os(iOS)
            Section("屏幕方向") {
                Picker("进入播放器屏幕方向", selection: $prefs.orientationOnEnter) {
                    ForEach(PlayerOrientation.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Picker("切换视频后屏幕方向", selection: $prefs.orientationOnSwitch) {
                    ForEach(PlayerOrientation.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Picker("设备横屏方向", selection: $prefs.landscapeSide) {
                    ForEach(LandscapeSide.allCases, id: \.self) { Text($0.title).tag($0) }
                }
            }
            #endif

            Section("提示信息") {
                Toggle("即将跳过片头/片尾", isOn: $prefs.hintBeforeSkip)
            }

            #if os(macOS)
            // Mac 设置窗口放得下：OSD 与自定义按钮直接展开，不再进入子页面。
            OSDSections()
            PlayerButtonsSection()
            #endif
        }
        .formStyle(.grouped)
        .navigationTitle("界面偏好")
    }
}

#if os(iOS)
private struct OSDSettingsView: View {
    var body: some View {
        Form { OSDSections() }
            .formStyle(.grouped)
            .navigationTitle("OSD 信息显示")
    }
}

private struct PlayerButtonsSettingsView: View {
    var body: some View {
        Form { PlayerButtonsSection() }
            .formStyle(.grouped)
            .navigationTitle("自定义播放器按钮")
    }
}
#endif

private struct OSDSections: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Group {
            Section("OSD") {
                Toggle("系统时间", isOn: $prefs.osd.clock)
                Toggle("实时帧率", isOn: $prefs.osd.frameRate)
                Toggle("设备网速", isOn: $prefs.osd.networkSpeed)
                Toggle("播放速度", isOn: $prefs.osd.playbackSpeed)
                Toggle("播放时间", isOn: $prefs.osd.playbackTime)
                Toggle("CPU 占用", isOn: $prefs.osd.cpuUsage)
                #if os(iOS)
                Toggle("设备电量", isOn: $prefs.osd.battery)
                #endif
            }
            Section("显示样式") {
                Toggle("文字背景", isOn: $prefs.osd.textBackground)
                Picker("文字大小", selection: $prefs.osd.textSize) {
                    ForEach(OSDTextSize.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Toggle("紧贴两侧显示", isOn: $prefs.osd.hugEdges)
                Toggle("仅横屏显示", isOn: $prefs.osd.landscapeOnly)
            }
        }
    }
}

private struct PlayerButtonsSection: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Section {
            Toggle("快退快进按钮", isOn: $prefs.buttons.seek)
            Toggle("切换媒体按钮", isOn: $prefs.buttons.switchMedia)
            Toggle("播放暂停按钮", isOn: $prefs.buttons.playPause)
            Toggle("画面缩放按钮", isOn: $prefs.buttons.zoom)
            #if os(iOS)
            Toggle("旋屏按钮", isOn: $prefs.buttons.rotate)
            #endif
            Toggle("画中画按钮", isOn: $prefs.buttons.pictureInPicture)
            Toggle("章节选择按钮", isOn: $prefs.buttons.chapters)
            Toggle("速度调节按钮", isOn: $prefs.buttons.speed)
            Toggle("投屏按钮", isOn: $prefs.buttons.cast)
            Toggle("截图按钮", isOn: $prefs.buttons.screenshot)
        } header: {
            // iOS 是单独的子页面（标题即此名），只在 Mac 展开到「界面」页时显示分组标题。
            #if os(macOS)
            Text("自定义播放器按钮")
            #endif
        }
    }
}

#if os(macOS)
// MARK: - 手势（macOS：键盘与鼠标）

/// Mac 没有触屏手势，对应设置为键盘长按倍速、数字键倍速与鼠标点击动作（参考 SenPlayer macOS）。
struct MacGestureSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var prefs = app.playerPreferences
        Form {
            Section("键盘") {
                Picker("长按 ← 倍速", selection: $prefs.keyHoldLeftSpeed) {
                    ForEach(PlayerPreferences.keyHoldSpeedOptions, id: \.self) { Text(String(format: "%.2f X", $0)).tag($0) }
                }
                Picker("长按 → 倍速", selection: $prefs.keyHoldRightSpeed) {
                    ForEach(PlayerPreferences.keyHoldSpeedOptions, id: \.self) { Text(String(format: "%.2f X", $0)).tag($0) }
                }
                Toggle("数字键 0–4 切换倍速", isOn: $prefs.digitKeysSetSpeed)
            }

            Section("鼠标") {
                MouseActionPicker(title: "左键单击", selection: $prefs.leftClickAction)
                MouseActionPicker(title: "左键双击", selection: $prefs.leftDoubleClickAction)
                MouseActionPicker(title: "右键单击", selection: $prefs.rightClickAction)
                MouseActionPicker(title: "右键双击", selection: $prefs.rightDoubleClickAction)
            }
        }
        .formStyle(.grouped)
        .navigationTitle("手势")
    }
}

private struct MouseActionPicker: View {
    let title: String
    @Binding var selection: MouseClickAction

    var body: some View {
        Picker(title, selection: $selection) {
            ForEach(MouseClickAction.allCases, id: \.self) { Text($0.title).tag($0) }
        }
    }
}
#endif
