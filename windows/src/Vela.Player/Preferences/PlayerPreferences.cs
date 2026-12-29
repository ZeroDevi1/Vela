using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;

namespace Vela.Player;

public enum DecodeMode { Hardware, Software }

/// <summary>mpv 视频渲染器（Windows 增项）。</summary>
public enum MpvRenderer
{
    /// <summary>gpu-next（libplacebo）：杜比视界 P5 / P8 色彩映射、HDR 输出、动态色调映射。</summary>
    HighQuality,
    /// <summary>gpu：旧渲染器，GPU 负担更轻；杜比视界画面颜色会不正确，服务器按不支持杜比视界选流。</summary>
    Compatible
}

/// <summary>HDR 片源的输出方式（Windows 增项，仅 mpv）。</summary>
public enum HdrOutputMode
{
    /// <summary>显示器已开启 HDR 时输出 HDR 信号，否则色调映射为 SDR。</summary>
    Auto,
    /// <summary>总是色调映射为 SDR。</summary>
    Off
}

public enum ScreenshotFormat { Png, Jpg }

/// <summary>触屏单击 / 双击动作。「快退快进」「倍速」按点击位置在左 / 右半屏区分方向与倍速。</summary>
public enum PlayerTapAction { ToggleControls, PlayPause, Seek, Speed, None }

/// <summary>播放器画面上的鼠标点击动作。</summary>
public enum MouseClickAction { PlayPause, FullScreen, ToggleControls, None }

public enum ProgressTimeMode { Total, Remaining }

public enum ScrubPreviewMode
{
    /// <summary>进度条上方小窗。</summary>
    Window,
    /// <summary>预览帧铺满画面。</summary>
    Fullscreen,
    Off
}

public enum OsdTextSize { Small, Standard, Large }

public static class PlayerOptionTitles
{
    public static string Title(this DecodeMode value) => value == DecodeMode.Hardware ? "硬解码 (HW/GPU)" : "软解码 (CPU)";
    public static string Title(this MpvRenderer value) => value == MpvRenderer.HighQuality ? "高质量 (gpu-next)" : "兼容 (gpu)";
    public static string Title(this HdrOutputMode value) => value == HdrOutputMode.Auto ? "自动（显示器开启 HDR 时输出 HDR）" : "关闭（映射为 SDR）";
    public static string Title(this ProgressTimeMode value) => value == ProgressTimeMode.Total ? "总时长" : "剩余时长";

    public static string Title(this PlayerTapAction value) => value switch
    {
        PlayerTapAction.ToggleControls => "显示/隐藏控制栏",
        PlayerTapAction.PlayPause => "播放/暂停",
        PlayerTapAction.Seek => "快退快进",
        PlayerTapAction.Speed => "倍速播放",
        _ => "无"
    };

    public static string Title(this MouseClickAction value) => value switch
    {
        MouseClickAction.PlayPause => "播放/暂停",
        MouseClickAction.FullScreen => "全屏",
        MouseClickAction.ToggleControls => "显示/隐藏控制栏",
        _ => "无"
    };

    public static string Title(this ScrubPreviewMode value) => value switch
    {
        ScrubPreviewMode.Window => "小窗模式",
        ScrubPreviewMode.Fullscreen => "全屏模式",
        _ => "关闭"
    };

    public static string Title(this OsdTextSize value) => value switch
    {
        OsdTextSize.Small => "小",
        OsdTextSize.Standard => "标准",
        _ => "大"
    };
}

/// <summary>
/// 播放偏好，修改即时持久化并通知界面。键名与 macOS 版一致（<c>player.*</c>；键鼠专用项沿用 <c>player.mac.*</c>）。
/// 多数选项在播放中即时生效，涉及选流 / 内核参数的选项（解码、缓存、音频能力）在下次起播时生效。
/// iOS 专属的选项（后台音频、锁屏、屏幕方向、触感）不提供。只在界面线程使用。
/// </summary>
public sealed class PlayerPreferences(IPreferenceStore store) : ObservableObject
{
    // 可选值

    /// <summary>可选的快进 / 快退秒数。</summary>
    public static IReadOnlyList<int> SeekIntervals { get; } = [5, 10, 15, 30, 60];
    /// <summary>可选的长按 / 双击倍速。</summary>
    public static IReadOnlyList<double> SpeedOptions { get; } = [1.25, 1.5, 2, 2.5, 3];
    /// <summary>长按方向键的可选倍速（左键常用于慢放，含小于 1 的值）。</summary>
    public static IReadOnlyList<double> KeyHoldSpeedOptions { get; } = [0.25, 0.5, 0.75, 1.25, 1.5, 2, 2.5, 3];
    /// <summary>可选的前向缓冲时长（秒）；0 为自动，-1 为尽可能多。</summary>
    public static IReadOnlyList<int> ForwardBufferOptions { get; } = [0, 15, 30, 60, 120, 300, 600, 1800, 3600, -1];
    /// <summary>软件解码线程数；0 为自动（按 CPU 核心数）。</summary>
    public static IReadOnlyList<int> DecodeThreadOptions { get; } = [0, 1, 2, 4, 6, 8];
    /// <summary>控制栏自动隐藏秒数；0 为不自动隐藏。</summary>
    public static IReadOnlyList<int> AutoHideOptions { get; } = [3, 5, 8, 10, 0];
    /// <summary>预加载下一集的进度阈值（%）；0 为禁用。</summary>
    public static IReadOnlyList<int> PreloadOptions { get; } = [0, 50, 80, 90];
    /// <summary>倍速范围与步进。</summary>
    public const double MinRate = 0.25;
    public const double MaxRate = 4;
    public const double RateStep = 0.25;

    /// <summary>音轨 / 字幕首选语言（ISO 639-2，与服务器 <c>Language</c> 字段一致）；空串为服务器默认。</summary>
    public static IReadOnlyList<(string Code, string Title)> LanguageOptions { get; } =
    [
        ("", "默认"), ("chi", "中文"), ("yue", "粤语"), ("eng", "英语"), ("jpn", "日语"), ("kor", "韩语"),
        ("fre", "法语"), ("ger", "德语"), ("spa", "西班牙语"), ("rus", "俄语")
    ];

    /// <summary>「数字键切换倍速」：0 为 0.5×，1–4 为对应倍速；其他数字为 null。</summary>
    public static double? DigitKeySpeed(int digit) => digit switch
    {
        0 => 0.5,
        >= 1 and <= 4 => digit,
        _ => null
    };

    // 内核与缓存

    /// <summary>播放内核：自动（mpv 优先）/ 系统 / mpv。未知存储值回到自动。</summary>
    public PlaybackEngineMode EngineMode
    {
        get => PlaybackEngineExtensions.ParseMode(store.GetString("player.engineMode")) ?? PlaybackEngineMode.Auto;
        set => Set("player.engineMode", value.StorageValue());
    }

    /// <summary>前向缓冲（秒），0 为自动。</summary>
    public int ForwardBufferSeconds { get => store.Get("player.forwardBufferSeconds", 0); set => Set("player.forwardBufferSeconds", value); }
    /// <summary>mpv 首选解码：硬解（D3D11VA）/ 软解（CPU）。系统内核始终由系统决定。</summary>
    public DecodeMode DecodeMode { get => Choice("player.decodeMode", DecodeMode.Hardware); set => SetChoice("player.decodeMode", value); }
    public int SoftwareDecodeThreads { get => store.Get("player.softwareDecodeThreads", 0); set => Set("player.softwareDecodeThreads", value); }
    /// <summary>mpv 渲染器；下次起播时生效。</summary>
    public MpvRenderer Renderer { get => Choice("player.video.renderer", MpvRenderer.HighQuality); set => SetChoice("player.video.renderer", value); }
    /// <summary>HDR 输出方式；只在高质量渲染器下生效，下次起播时生效。</summary>
    public HdrOutputMode HdrOutput { get => Choice("player.video.hdrOutput", HdrOutputMode.Auto); set => SetChoice("player.video.hdrOutput", value); }
    /// <summary>
    /// 音频直通（Windows 增项，仅 mpv）：AC3 / E-AC3 / DTS / DTS-HD / TrueHD 原样经 S/PDIF / HDMI 送给接收器解码。
    /// 默认关闭：没有接收器时开启会没有声音。下次起播时生效。
    /// </summary>
    public bool AudioPassthrough { get => store.Get("player.audio.passthrough", false); set => Set("player.audio.passthrough", value); }

    // 视频截图

    public ScreenshotFormat ScreenshotFormat { get => Choice("player.screenshotFormat", ScreenshotFormat.Jpg); set => SetChoice("player.screenshotFormat", value); }
    /// <summary>JPEG 压缩质量，0.1...1。</summary>
    public double ScreenshotQuality { get => Math.Clamp(store.Get("player.screenshotQuality", 0.8), 0.1, 1); set => Set("player.screenshotQuality", value); }
    /// <summary>截图后直接保存到图片库；否则每次询问保存位置。</summary>
    public bool ScreenshotSavesToPhotos { get => store.Get("player.screenshotSavesToPhotos", false); set => Set("player.screenshotSavesToPhotos", value); }

    // 音频

    /// <summary>记住在某部剧 / 电影中手动选择的音轨语言，下次播放同一作品时优先选择。</summary>
    public bool RememberAudioTrack { get => store.Get("player.rememberAudioTrack", true); set => Set("player.rememberAudioTrack", value); }
    public string PreferredAudioLanguage { get => store.GetString("player.preferredAudioLanguage") ?? ""; set => Set("player.preferredAudioLanguage", value); }
    /// <summary>向服务器声明支持 E-AC3（含杜比全景声 JOC）直通；关闭时服务器把 E-AC3 转为 AC3 / AAC。</summary>
    public bool EnableAtmos { get => store.Get("player.enableAtmos", true); set => Set("player.enableAtmos", value); }
    /// <summary>多声道原样输出；关闭时声明 2 声道，服务器下混为立体声。</summary>
    public bool NativeAudio { get => store.Get("player.nativeAudio", true); set => Set("player.nativeAudio", value); }
    /// <summary>音频转码模式（自动 / 立体声 / 5.1 环绕声 / 直通），对齐 Android 音频转码设置。</summary>
    public AudioTranscodeMode AudioTranscodeMode
    {
        get => AudioTranscodeModeExtensions.Parse(store.GetString("player.audioTranscodeMode"));
        set => Set("player.audioTranscodeMode", value.StorageValue());
    }
    /// <summary>默认串流画质档位 ID（与 <see cref="TranscodeProfile.Id"/> 对应，默认原画）；播放中切换也会同步保存。</summary>
    public string StreamingQualityId
    {
        get => TranscodeProfile.Resolve(store.GetString("player.streamingQuality")).Id;
        set
        {
            Set("player.streamingQuality", TranscodeProfile.Resolve(value).Id);
            OnPropertyChanged(nameof(StreamingQuality));
        }
    }
    /// <summary>当前默认串流画质档位。</summary>
    public TranscodeProfile StreamingQuality
    {
        get => TranscodeProfile.Resolve(store.GetString("player.streamingQuality"));
        set
        {
            Set("player.streamingQuality", value.Id);
            OnPropertyChanged(nameof(StreamingQualityId));
        }
    }

    // 字幕

    public bool RememberSubtitle { get => store.Get("player.rememberSubtitle", true); set => Set("player.rememberSubtitle", value); }
    public string PreferredSubtitleLanguage { get => store.GetString("player.preferredSubtitleLanguage") ?? ""; set => Set("player.preferredSubtitleLanguage", value); }

    /// <summary>「字幕搜索记录」：最近在线搜索字幕用过的语言（ISO 639-2，最新在前，最多 5 个）。以逗号分隔存储。</summary>
    public IReadOnlyList<string> RecentSubtitleSearchLanguages =>
        (store.GetString("player.recentSubtitleSearchLanguages") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>记一次字幕搜索语言：移到最前并去重。</summary>
    public void RememberSubtitleSearch(string language)
    {
        var updated = RecentSubtitleSearchLanguages.Where(known => known != language).Prepend(language).Take(5);
        Set("player.recentSubtitleSearchLanguages", string.Join(',', updated), nameof(RecentSubtitleSearchLanguages));
    }

    /// <summary>字幕字号倍率，0.6...2.0。</summary>
    public double SubtitleScale { get => Math.Clamp(store.Get("player.subtitle.scale", 1.0), 0.6, 2); set => Set("player.subtitle.scale", value); }
    /// <summary>字幕距画面底部的额外距离（DIP），-100...200；负值允许向下微调贴近底边或黑边。</summary>
    public double SubtitleBottomOffset { get => Math.Clamp(store.Get("player.subtitle.bottomOffset", 0.0), -100, 200); set => Set("player.subtitle.bottomOffset", value); }

    // 触屏手势

    /// <summary>触屏手势总开关（Windows 增项）：关闭后触摸只显示 / 隐藏控制栏。</summary>
    public bool TouchGestures { get => store.Get("player.gesture.enabled", true); set => Set("player.gesture.enabled", value); }
    public bool PinchToZoom { get => store.Get("player.gesture.pinchToZoom", true); set => Set("player.gesture.pinchToZoom", value); }
    public bool EnableSwipeSeek { get => store.Get("player.gesture.swipeSeek", true); set => Set("player.gesture.swipeSeek", value); }
    public bool EnableBrightnessSwipe { get => store.Get("player.gesture.brightness", true); set => Set("player.gesture.brightness", value); }
    public bool EnableVolumeSwipe { get => store.Get("player.gesture.volume", true); set => Set("player.gesture.volume", value); }
    /// <summary>屏幕中间竖直滑动：上滑下一集、下滑上一集。</summary>
    public bool EnableSwipeSwitchMedia { get => store.Get("player.gesture.switchMedia", false); set => Set("player.gesture.switchMedia", value); }
    /// <summary>长按 / 双击（倍速动作）时左半屏使用的倍速。</summary>
    public double LeadingSpeed { get => store.Get("player.gesture.leadingSpeed", 2.0); set => Set("player.gesture.leadingSpeed", value); }
    /// <summary>长按 / 双击（倍速动作）时右半屏使用的倍速。</summary>
    public double TrailingSpeed { get => store.Get("player.gesture.trailingSpeed", 2.0); set => Set("player.gesture.trailingSpeed", value); }
    public PlayerTapAction SingleTapCenter { get => Choice("player.gesture.singleTapCenter", PlayerTapAction.ToggleControls); set => SetChoice("player.gesture.singleTapCenter", value); }
    public PlayerTapAction SingleTapSides { get => Choice("player.gesture.singleTapSides", PlayerTapAction.ToggleControls); set => SetChoice("player.gesture.singleTapSides", value); }
    public PlayerTapAction DoubleTapCenter { get => Choice("player.gesture.doubleTapCenter", PlayerTapAction.PlayPause); set => SetChoice("player.gesture.doubleTapCenter", value); }
    public PlayerTapAction DoubleTapSides { get => Choice("player.gesture.doubleTapSides", PlayerTapAction.Seek); set => SetChoice("player.gesture.doubleTapSides", value); }

    // 键盘与鼠标

    /// <summary>长按 ← 时的临时倍速（松开恢复）；短按仍为快退。</summary>
    public double KeyHoldLeftSpeed { get => store.Get("player.mac.keyHoldLeftSpeed", 0.5); set => Set("player.mac.keyHoldLeftSpeed", value); }
    /// <summary>长按 → 时的临时倍速（松开恢复）；短按仍为快进。</summary>
    public double KeyHoldRightSpeed { get => store.Get("player.mac.keyHoldRightSpeed", 2.0); set => Set("player.mac.keyHoldRightSpeed", value); }
    /// <summary>数字键直接设定倍速（见 <see cref="DigitKeySpeed"/>）。</summary>
    public bool DigitKeysSetSpeed { get => store.Get("player.mac.digitKeysSetSpeed", false); set => Set("player.mac.digitKeysSetSpeed", value); }
    public MouseClickAction LeftClickAction { get => Choice("player.mac.leftClick", MouseClickAction.PlayPause); set => SetChoice("player.mac.leftClick", value); }
    public MouseClickAction LeftDoubleClickAction { get => Choice("player.mac.leftDoubleClick", MouseClickAction.FullScreen); set => SetChoice("player.mac.leftDoubleClick", value); }
    public MouseClickAction RightClickAction { get => Choice("player.mac.rightClick", MouseClickAction.ToggleControls); set => SetChoice("player.mac.rightClick", value); }
    public MouseClickAction RightDoubleClickAction { get => Choice("player.mac.rightDoubleClick", MouseClickAction.FullScreen); set => SetChoice("player.mac.rightDoubleClick", value); }

    // 界面：OSD

    public bool OsdClock { get => store.Get("player.osd.clock", false); set => Set("player.osd.clock", value); }
    public bool OsdFrameRate { get => store.Get("player.osd.frameRate", false); set => Set("player.osd.frameRate", value); }
    public bool OsdNetworkSpeed { get => store.Get("player.osd.networkSpeed", false); set => Set("player.osd.networkSpeed", value); }
    public bool OsdPlaybackSpeed { get => store.Get("player.osd.playbackSpeed", false); set => Set("player.osd.playbackSpeed", value); }
    public bool OsdPlaybackTime { get => store.Get("player.osd.playbackTime", false); set => Set("player.osd.playbackTime", value); }
    public bool OsdCpuUsage { get => store.Get("player.osd.cpuUsage", false); set => Set("player.osd.cpuUsage", value); }
    public bool OsdBattery { get => store.Get("player.osd.battery", false); set => Set("player.osd.battery", value); }
    public bool OsdTextBackground { get => store.Get("player.osd.textBackground", true); set => Set("player.osd.textBackground", value); }
    public OsdTextSize OsdTextSize { get => Choice("player.osd.textSize", OsdTextSize.Standard); set => SetChoice("player.osd.textSize", value); }
    /// <summary>贴近窗口左右边缘。</summary>
    public bool OsdHugEdges { get => store.Get("player.osd.hugEdges", false); set => Set("player.osd.hugEdges", value); }

    public bool OsdHasContent => OsdClock || OsdFrameRate || OsdNetworkSpeed || OsdPlaybackSpeed || OsdPlaybackTime || OsdCpuUsage || OsdBattery;

    // 界面：控制栏中可隐藏的按钮

    public bool ButtonSeek { get => store.Get("player.buttons.seek", true); set => Set("player.buttons.seek", value); }
    public bool ButtonSwitchMedia { get => store.Get("player.buttons.switchMedia", true); set => Set("player.buttons.switchMedia", value); }
    public bool ButtonPlayPause { get => store.Get("player.buttons.playPause", true); set => Set("player.buttons.playPause", value); }
    public bool ButtonZoom { get => store.Get("player.buttons.zoom", true); set => Set("player.buttons.zoom", value); }
    public bool ButtonRotate { get => store.Get("player.buttons.rotate", true); set => Set("player.buttons.rotate", value); }
    public bool ButtonPictureInPicture { get => store.Get("player.buttons.pictureInPicture", true); set => Set("player.buttons.pictureInPicture", value); }
    public bool ButtonChapters { get => store.Get("player.buttons.chapters", true); set => Set("player.buttons.chapters", value); }
    public bool ButtonSpeed { get => store.Get("player.buttons.speed", true); set => Set("player.buttons.speed", value); }
    public bool ButtonScreenshot { get => store.Get("player.buttons.screenshot", true); set => Set("player.buttons.screenshot", value); }

    // 界面：其他

    /// <summary>播放器独立亮度：对画面做增益（不改变显示器亮度）。</summary>
    public bool IndependentBrightness { get => store.Get("player.independentBrightness", false); set => Set("player.independentBrightness", value); }
    /// <summary>画面亮度 0...1，0.5 为不调整。</summary>
    /// <summary>
    /// 控制块相对默认位置（底部居中）的偏移，按播放器内容区宽 / 高的比例记（-1...1），窗口大小变化后保持相对位置。
    /// 两者均为 0 表示默认位置。Windows 增项（macOS 的控制层固定）。
    /// </summary>
    public double ControlsOffsetX { get => Math.Clamp(store.Get("player.controls.offsetX", 0.0), -1, 1); set => Set("player.controls.offsetX", value); }
    /// <inheritdoc cref="ControlsOffsetX"/>
    public double ControlsOffsetY { get => Math.Clamp(store.Get("player.controls.offsetY", 0.0), -1, 1); set => Set("player.controls.offsetY", value); }

    public double PlayerBrightness { get => Math.Clamp(store.Get("player.brightness", 0.5), 0, 1); set => Set("player.brightness", value); }
    public ProgressTimeMode ProgressTimeMode { get => Choice("player.progressTimeMode", ProgressTimeMode.Total); set => SetChoice("player.progressTimeMode", value); }
    /// <summary>控制栏自动隐藏秒数；0 为不自动隐藏。</summary>
    public int AutoHideSeconds { get => store.Get("player.autoHideSeconds", 5); set => Set("player.autoHideSeconds", value); }
    /// <summary>自动跳过片头前先提示几秒（期间可取消）；关闭则直接跳过。</summary>
    public bool HintBeforeSkip { get => store.Get("player.hint.skip", true); set => Set("player.hint.skip", value); }

    // 播放

    /// <summary>从上次进度继续；关闭时总是从头播放。</summary>
    public bool ResumePlayback { get => store.Get("player.resume", true); set => Set("player.resume", value); }
    /// <summary>精准定位：跳转到确切的帧；关闭时跳到最近的关键帧，远程片源明显更快。</summary>
    public bool PreciseSeek { get => store.Get("player.preciseSeek", false); set => Set("player.preciseSeek", value); }
    /// <summary>跳转前预缓冲切换：开启后跳转到未缓存位置先蓄水再恢复播放；弱网下建议关闭以加快响应。</summary>
    public bool PrebufferSeek { get => store.Get("player.prebufferSeek", false); set => Set("player.prebufferSeek", value); }
    public int SeekBackwardSeconds { get => store.Get("player.seekBackwardSeconds", 10); set => Set("player.seekBackwardSeconds", value); }
    public int SeekForwardSeconds { get => store.Get("player.seekForwardSeconds", 10); set => Set("player.seekForwardSeconds", value); }
    public ScrubPreviewMode ScrubPreview { get => Choice("player.scrubPreview", ScrubPreviewMode.Window); set => SetChoice("player.scrubPreview", value); }
    /// <summary>播放进度超过该百分比时预先请求下一集并让服务器开始准备；0 为禁用。</summary>
    public int PreloadNextPercent { get => store.Get("player.preloadNextPercent", 0); set => Set("player.preloadNextPercent", value); }
    /// <summary>进入片头区段时直接跳过；关闭时只显示「跳过片头」按钮。</summary>
    public bool AutoSkipIntro { get => store.Get("player.autoSkipIntro", false); set => Set("player.autoSkipIntro", value); }
    /// <summary>剧集结束后倒计时自动播放下一集。</summary>
    public bool AutoPlayNext { get => store.Get("player.autoPlayNext", true); set => Set("player.autoPlayNext", value); }

    /// <summary>枚举以首字母小写的成员名存储，与 macOS 的原始值一致；未知值回到默认。</summary>
    private T Choice<T>(string key, T fallback) where T : struct, Enum =>
        store.GetString(key) is { Length: > 0 } raw && Enum.TryParse<T>(raw, ignoreCase: true, out var value) && Enum.IsDefined(value)
            ? value
            : fallback;

    private void SetChoice<T>(string key, T value, [CallerMemberName] string? property = null) where T : struct, Enum
    {
        var name = value.ToString();
        Set(key, char.ToLowerInvariant(name[0]) + name[1..], property);
    }

    private void Set<T>(string key, T value, [CallerMemberName] string? property = null)
    {
        store.Set(key, value);
        OnPropertyChanged(property);
    }
}
