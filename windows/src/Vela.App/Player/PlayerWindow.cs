using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;
using Vela.Player;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using VirtualKey = Windows.System.VirtualKey;

namespace Vela.App.Player;

/// <summary>
/// 独立播放器窗口：画面、字幕、控制层、面板与键鼠输入。状态来自 <see cref="PlayerSession"/> / <see cref="PlayerController"/>，
/// 界面每 100 ms 按它们的当前值刷新一次（字幕需要比内核 250 ms 的观察刷新更细的粒度）。
/// 同一时刻只有一个播放器窗口；关闭窗口即结束会话。
/// 窗口内容恒为深色主题（压在视频上），与应用主题无关；画面延伸到标题栏下，系统标题按钮保留在右上角。
/// </summary>
public sealed class PlayerWindow : Window
{
    /// <summary>长按方向键多久后从「快退 / 快进」变为临时倍速。与 macOS 版一致。</summary>
    private static readonly TimeSpan HoldThreshold = TimeSpan.FromMilliseconds(350);
    /// <summary>单击动作的等待时间：配置了双击动作时须先确认不是双击。</summary>
    private static readonly TimeSpan ClickDelay = TimeSpan.FromMilliseconds(250);
    /// <summary>方向键上下 / 滚轮调节音量的步长。</summary>
    private const double VolumeStep = 0.05;
    /// <summary>顶行高度（DIP），与高标题栏的系统按钮同高。</summary>
    private const double TopRowHeight = 48;
    /// <summary>底栏离底边距离（DIP）：全宽通透影院底栏贴底留出克制呼吸感。</summary>
    private const double ControlsBottomInset = 14;
    /// <summary>跳过片头按钮与下一集卡片离底边的距离：位于三层底栏上方。</summary>
    private const double OverlayBottomInset = ControlsBottomInset + 132;
    /// <summary>内容区窄于此宽度（DIP）时隐藏次要按钮，置顶小窗等小窗口里保证底部三段布局不互相挤压。</summary>
    private const double CompactWidth = 680;
    /// <summary>窗口连续缩放时的字幕重排静默期（毫秒），避免拖动窗口边角期间高频调用 libass 重绘。</summary>
    private const double ResizeSettleMs = 180;
    /// <summary>内容区窄于 <see cref="CompactWidth"/>；由尺寸变化更新，刷新时据此隐藏次要按钮。</summary>
    private bool _compactControls;
    private double _lastCaptionRightInset = -1;
    private double _lastCaptionTopInset = -1;
    private double _lastBottomHorizontal = -1;
    private double _lastBottomInset = -1;
    private DateTime _lastSizeChangedUtc;
    private double _lastSubtitleFontSize = -1;
    private double _lastSubtitleBottomMargin = -1;
    private string? _lastHdrBadgeKey;
    private Button _infoButton = null!;
    /// <summary>取得系统按钮实际宽度之前，顶行右侧的留白（DIP）。经验值：三个标题按钮在 100% 缩放下约 138。</summary>
    private const double CaptionInsetFallback = 146;

    // 播放器控制层复用的实例画刷：绑定当前窗口 UI 线程，避免 10 Hz Refresh 反复分配新 SolidColorBrush 触发合成失效。
    private readonly SolidColorBrush _brushWhite = new(Colors.White);
    private readonly SolidColorBrush _brushAccentLight;
    private readonly SolidColorBrush _brushWhite92 = new(Windows.UI.Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushWhite84 = new(Windows.UI.Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushDolbyText = new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xDB, 0x8F));
    private readonly SolidColorBrush _brushDolbyFill = new(Windows.UI.Color.FromArgb(0x36, 0xFF, 0x98, 0x00));
    private readonly SolidColorBrush _brushDolbyBorder = new(Windows.UI.Color.FromArgb(0x6E, 0xFF, 0x98, 0x00));
    private readonly SolidColorBrush _brushHdrFill = new(Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushHdrBorder = new(Windows.UI.Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushOsdBackground = new(Windows.UI.Color.FromArgb(115, 0, 0, 0));
    private readonly SolidColorBrush _brushPlayCenterBg = new(Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushPlayCenterBorder = new(Windows.UI.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _brushDeltaPillFill;
    private readonly SolidColorBrush _brushSelectedRowFill;

    private static PlayerWindow? _current;

    private readonly AppModel _model;
    private readonly PlayerSession _session;
    private readonly PlayerController _controller;
    private readonly PlayerPreferences _preferences;
    private readonly NowPlaying _nowPlaying;
    private readonly TaskbarThumbBar _taskbarThumbBar;
    private readonly DispatcherQueueTimer _refreshTimer;
    private readonly DispatcherQueueTimer _clickTimer;
    private readonly ScrollSeekAccumulator _scroll = new();

    private readonly Border _surfaceHost = new();
    private readonly Border _subtitleBox;
    private readonly TextBlock _subtitleText;
    private readonly Grid _subtitleAdjustOverlay = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x01, 0, 0, 0)) };
    private Border _subtitleAdjustHandle = null!;
    private TextBlock _subtitleAdjustLabel = null!;
    private bool _isAdjustingSubtitlePosition;
    private bool _isDraggingSubtitleHandle;
    private double _subtitleDragStartY;
    private double _subtitleDragStartOffset;
    private readonly Grid _controls = new();
    /// <summary>底部三层控制区（标题行 + 进度行 + 传输/媒体行），无沉重外框，压在柔和底渐变遮罩上。</summary>
    private StackPanel _bottomSection = null!;
    private Grid _bottomHeaderRow = null!;
    private Border _utilityPill = null!;
    private Border _captionDivider = null!;
    private Button _closeButton = null!;
    /// <summary>顶行：返回圆钮 + 剧集 Logo + 标题栏拖动区 + 与系统三键对齐的无边框工具按钮组。右边距随系统标题按钮宽度更新。</summary>
    private readonly Grid _topRow = new() { Height = TopRowHeight, VerticalAlignment = VerticalAlignment.Top, ColumnSpacing = 8 };
    /// <summary>窗口的拖动区（交给 <c>SetTitleBar</c>），保持透明让出窗口拖拽与双击最大化能力。</summary>
    private readonly Grid _dragRegion = new() { Background = new SolidColorBrush(Colors.Transparent) };
    /// <summary>底部 Vela 标题块：次要剧名 + 粗体单集/片名 + HDR/DV 动态范围微胶囊。</summary>
    private readonly TextBlock _seriesTitleText = new()
    {
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.Medium,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _headlineText = new()
    {
        FontSize = 15,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Colors.White),
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _hdrBadgeText = new()
    {
        FontSize = 10,
        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        CharacterSpacing = 20,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _hdrBadge;
    /// <summary>自绘影院级细进度条（底轨 / 银白缓冲 / 品牌蓝渐变已播 / 章节缺口 / 片头片尾标记点 / 发光滑块）。</summary>
    private readonly VelaPlayerScrubber _scrubber = new();
    private string? _chapterMarkersKey;
    private string? _segmentMarkersKey;
    private Grid _buttonsRow = null!;
    private readonly TextBlock _positionText = new()
    {
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.Medium,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _durationText = new()
    {
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.Medium,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xBD, 0xFF, 0xFF, 0xFF)),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _playButton;
    private readonly ProgressRing _playSpinner = new() { Width = 18, Height = 18, IsActive = false, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly FontIcon _playIcon = new() { Glyph = "\uF5B0", FontSize = 19 };
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private readonly Button _muteButton;
    private readonly Slider _volumeSlider;
    private readonly Button _episodesButton;
    private readonly Button _chaptersButton;
    private readonly Button _partsButton;
    private readonly Button _aspectButton;
    private readonly Button _audioButton;
    private readonly Button _subtitleButton;
    private readonly Button _qualityButton;
    private readonly Border _qualityBadgeBorder;
    private readonly TextBlock _qualityBadgeText;
    private readonly Button _fullScreenButton;
    private readonly Button _pinButton;
    private readonly Button _pipButton;
    private readonly Button _screenshotButton;
    private readonly Button _unlockButton;
    private readonly TextBlock _speedLabel = new()
    {
        Text = "1×",
        FontSize = 12.5,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly RemoteImage _topLogo = new("")
    {
        Stretch = Stretch.Uniform, MaxHeight = 32, MaxWidth = 176, VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Colors.Transparent), Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private Uri? _shownLogoUrl;
    private readonly Border _vrStatusPill;
    private readonly TextBlock _vrStatusText;
    private readonly TextBlock _seekBackLabel;
    private readonly TextBlock _seekForwardLabel;
    private int _shownSeekBackSeconds = -1;
    private int _shownSeekForwardSeconds = -1;
    private readonly Border _hudBox;
    private readonly TextBlock _hudText;
    private readonly Button _skipButton;
    private readonly TextBlock _skipButtonText = new()
    {
        FontSize = 13,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Colors.White),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _upNextCard;
    private readonly TextBlock _upNextHeading = VelaStyles.SingleLine("", VelaStyles.CaptionSecondary);
    private readonly TextBlock _upNextTitle = VelaStyles.SingleLine("", VelaStyles.BodyStrong);
    private readonly ProgressRing _loading = new() { Width = 48, Height = 48, IsActive = false, IsHitTestVisible = false };
    private readonly Border _errorCard;
    private readonly TextBlock _errorText = new() { Style = VelaStyles.Body, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _scrubText;

    /// <summary>用户鼠标悬停在进度条上对应的预览时刻（秒）；未悬停或正在拖动时为 null。</summary>
    private double? _hoverPreviewTime;
    /// <summary>代码正在同步音量条的值，忽略由此触发的 ValueChanged。</summary>
    private bool _syncingVolume;
    /// <summary>上次应用到 mpv 的动态字幕样式状态，避免每帧重复下发属性。</summary>
    private (IPlaybackEngine? Engine, double Scale, double OffsetPercent) _lastAppliedSubStyle;
    private IPlaybackEngine? _shownEngine;
    /// <summary>方向键按下的时刻与方向（-1 左 / 1 右）；未按下时为 null。</summary>
    private (DateTime At, int Direction)? _arrowDown;
    private bool _arrowHolding;

    /// <summary>「OSD 信息显示」：左上角的文字块，每秒更新一次；偏好全部关闭时不显示。</summary>
    private readonly Border _osdBox = new()
    {
        CornerRadius = new CornerRadius(VelaTheme.ControlRadius), Padding = new Thickness(8, 6, 8, 6), IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _osdText = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), LineHeight = 0 };
    private readonly PlayerOsd _osd = new();
    private DateTime _osdUpdatedAt;
    /// <summary>拖动 / 悬停进度时的预览帧卡片：缩略图 + 时间码 + 蓝色偏移量微胶囊 + 章节名（对齐 Apple / Android）。</summary>
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _previewTimeText = new()
    {
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        Foreground = new SolidColorBrush(Colors.White),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _previewDeltaText = new()
    {
        FontSize = 10.5,
        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _previewDeltaPill;
    private readonly TextBlock _previewChapterText = new()
    {
        Style = VelaStyles.Caption,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xC2, 0xFF, 0xFF, 0xFF)),
        TextTrimming = TextTrimming.CharacterEllipsis,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    private readonly StackPanel _previewMetaPanel;
    private readonly Border _previewBox = new()
    {
        Style = VelaStyles.OverlayCard, Padding = new Thickness(6), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom
    };
    /// <summary>已显示在 <see cref="_previewImage"/> 里的帧文件路径。</summary>
    private string? _shownPreviewPath;
    /// <summary>快退 / 快进按钮与倍速按钮；可在设置中隐藏。<c>BuildControls</c> 中赋值。</summary>
    private Button[] _seekButtons = [];
    private Button? _speedButton;
    /// <summary>置顶小窗的尺寸（DIP，16:9）与距工作区边缘的距离。经验值：不遮挡主要工作区域，字幕仍可读。</summary>
    private const int MiniWidth = 480, MiniHeight = 270, MiniMargin = 16;
    /// <summary>进入置顶小窗前的窗口位置与大小（物理像素）；不在小窗状态时为 null。</summary>
    private Windows.Graphics.RectInt32? _boundsBeforeMini;
    /// <summary>进入置顶小窗前窗口是最大化的：退出时恢复最大化（最大化窗口的位置与大小不能直接存下来还原）。</summary>
    private bool _maximizedBeforeMini;
    /// <summary>最近一次普通还原窗口的几何位置，关闭播放器时持久化供下次恢复。</summary>
    private Windows.Graphics.RectInt32? _lastNormalBounds;
    /// <summary>控制层当前是否正在显示；状态变化时触发平滑 GPU 淡入淡出动效。</summary>
    private bool _lastControlsVisible = true;
    /// <summary>防止小窗贴角 / 锁定比例重入 <see cref="AppWindow.Changed"/>。</summary>
    private bool _adjustingMiniBounds;
    /// <summary>窗口当前处于激活状态；失活且控制层隐藏时降频刷新以节省电耗。</summary>
    private bool _windowActive = true;
    /// <summary>触屏拖动状态（横滑进度 / 左亮右音 / 中间切集）。</summary>
    private PanKind? _touchPanKind;
    private double _touchStartX;
    private double _touchStartLevel;
    private bool _touchSwitchConsumed;
    /// <summary>VR 转平面时按住拖动转视角：上一次的指针位置（相对输入层）；未按下时为 null。</summary>
    private Windows.Foundation.Point? _vrDragPoint;
    private Windows.Foundation.Point _vrDragStart;
    private bool _vrDragged;
    private bool _suppressNextTap;
    private DateTime _lastVrFlushAt;
    /// <summary>右键已点过一下、正在等待是否为双击。</summary>
    private bool _pendingRightClick;
    /// <summary>指针在窗口内容上方。</summary>
    private bool _pointerInside;
    /// <summary>本窗口已调用 <c>ShowCursor(false)</c> 且尚未恢复；该调用是计数式的，须成对。</summary>
    private bool _cursorHidden;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);
    private Action? _pendingClick;
    private bool _closing;

    /// <summary>打开播放器播放 <paramref name="request"/>；已有播放器窗口时先安全关闭它。</summary>
    public static void Show(AppModel model, PlaybackRequest request)
    {
        var previous = _current;
        _current = null;
        if (previous is not null && !previous._closing)
        {
            try { previous.Close(); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException) { }
        }
        var next = new PlayerWindow(model, request);
        _current = next;
        next.Activate();
        next.Start();
    }

    private void Start() => _ = _session.StartAsync();

    private PlayerWindow(AppModel model, PlaybackRequest request)
    {
        _model = model;
        _session = new PlayerSession(model, request, () => !_closing && PlaybackCapabilityProbe.IsHdrDisplay(AppWindow.Id));
        _controller = _session.Controller;
        _preferences = model.PlayerPreferences;

        var (accentDeep, accentLight) = VelaBrandAccent.ResolvePlayerAccent(model.FollowSystemAccent);
        _brushAccentLight = new SolidColorBrush(accentLight);
        _brushDeltaPillFill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2E, accentLight.R, accentLight.G, accentLight.B));
        _brushSelectedRowFill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x28, accentLight.R, accentLight.G, accentLight.B));
        _scrubber.SetAccentColors(accentDeep, accentLight);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_positionText, FontNumeralAlignment.Tabular);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_durationText, FontNumeralAlignment.Tabular);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_previewTimeText, FontNumeralAlignment.Tabular);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_previewDeltaText, FontNumeralAlignment.Tabular);

        Title = request.Title;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        ExtendsContentIntoTitleBar = true;
        ConfigureCaptionButtons();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 480;
            presenter.PreferredMinimumHeight = 300;
        }
        // 恢复上次播放器的窗口大小、位置与最大化状态；首次启动以 1280×740 居中打开，不再强制全屏/最大化。
        WindowBoundsStore.Restore(AppWindow, model.Preferences, "player", 1280, 740);

        (_subtitleBox, _subtitleText) = CaptionBox(26, new Thickness(0, 0, 0, 48), VerticalAlignment.Bottom);
        (_hudBox, _hudText) = HudPillBox(17, new Thickness(0), VerticalAlignment.Center);
        var (scrubBox, scrubText) = HudPillBox(18, new Thickness(0, 64, 0, 0), VerticalAlignment.Top);
        _scrubText = scrubText;

        _hdrBadge = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0.75),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _hdrBadgeText
        };

        _playButton = new Button
        {
            Content = new Grid { Children = { _playIcon, _playSpinner } },
            Style = VelaStyles.PlayerIconButton,
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(21),
            Background = _brushPlayCenterBg,
            BorderBrush = _brushPlayCenterBorder,
            BorderThickness = new Thickness(1),
            IsTabStop = true
        };
        ToolTipService.SetToolTip(_playButton, "播放 / 暂停（空格）");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_playButton, "播放 / 暂停（空格）");
        _playButton.Click += (_, _) => _controller.TogglePlayPause();
        _previousButton = IconButton("\uE892", "上一集（Ctrl+←）", () => _ = _session.PlayPreviousAsync());
        _nextButton = IconButton("\uE893", "下一集（Ctrl+→）", () => _ = _session.PlayNextAsync());
        _muteButton = IconButton("\uE767", "静音（M）", () =>
        {
            if (_controller.Engine.IsMuted && _controller.Engine.Volume <= 0.001) _controller.Engine.SetVolume(0.5);
            _controller.ToggleMute();
        });
        _volumeSlider = new Slider
        {
            Minimum = 0, Maximum = 100, Value = _controller.Engine.Volume * 100, Width = 76,
            IsThumbToolTipEnabled = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        _volumeSlider.ValueChanged += (_, args) =>
        {
            if (_syncingVolume) return;
            var level = Math.Clamp(args.NewValue / 100.0, 0, 1);
            _controller.Engine.SetVolume(level);
            if (level > 0 && _controller.Engine.IsMuted) _controller.Engine.SetMuted(false);
        };
        _seekBackLabel = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _seekForwardLabel = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

        _episodesButton = CapsulePopoverButton("\uE8FD", "选集", "本季剧集", BuildEpisodesPopover, FlyoutPlacementMode.TopEdgeAlignedRight, "点击切换当前季剧集");
        _chaptersButton = CapsulePopoverButton("\uE82D", "章节", "章节", BuildChaptersPopover, FlyoutPlacementMode.BottomEdgeAlignedRight, "选择章节快速跳转", VelaStyles.PlayerTitleBarButton);
        _partsButton = CapsulePopoverButton("\uE8F1", "分段", "影片分段", BuildPartsPopover, FlyoutPlacementMode.TopEdgeAlignedRight, "切换多段影片");
        _aspectButton = CapsuleIconButton("\uE799", "画面比例", () => _controller.CycleGravity(), style: VelaStyles.PlayerTitleBarButton);
        _audioButton = CapsulePopoverButton("\uE8D6", "音轨", "音轨", BuildAudioPopover, FlyoutPlacementMode.TopEdgeAlignedRight, "选择首选播放曲目");
        _subtitleButton = CapsulePopoverButton("\uED1E", "字幕", "字幕", BuildSubtitlePopover, FlyoutPlacementMode.TopEdgeAlignedRight, "切换字幕或调整样式");
        _qualityBadgeText = new TextBlock
        {
            Text = "HQ",
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            CharacterSpacing = 20,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF))
        };
        _qualityBadgeBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1.2),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(4.5, 1.5, 4.5, 1.5),
            Child = _qualityBadgeText
        };
        _qualityButton = CapsuleContentPopoverButton(_qualityBadgeBorder, "串流画质与转码", "串流画质与转码", BuildQualityPopover, FlyoutPlacementMode.TopEdgeAlignedRight, "选择视频画质上限与音频转码模式");
        _fullScreenButton = CapsuleIconButton("\uE740", "全屏（F）", ToggleFullScreen);

        _pinButton = CapsuleIconButton("\uE718", "窗口置顶（Ctrl+Alt+T）", ToggleAlwaysOnTop, style: VelaStyles.PlayerTitleBarButton);
        _pipButton = CapsuleIconButton("\uE8A7", "画中画（Ctrl+Alt+Shift+P）", TogglePictureInPicture, style: VelaStyles.PlayerTitleBarButton);
        _screenshotButton = CapsuleIconButton("\uE722", "截图（Ctrl+Shift+S）", () => _ = CaptureAsync());
        _previewDeltaText.Foreground = _brushAccentLight;
        _previewDeltaPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = _brushDeltaPillFill,
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _previewDeltaText
        };
        _previewMetaPanel = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(4, 5, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { _previewTimeText, _previewDeltaPill }
                },
                _previewChapterText
            }
        };
        _skipButton = new Button
        {
            Style = VelaStyles.OverlayButton,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x94, 0x00, 0x00, 0x00)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0.75),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(15, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 24, OverlayBottomInset),
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE893", FontSize = 12.5, Foreground = _brushAccentLight, VerticalAlignment = VerticalAlignment.Center },
                    _skipButtonText
                }
            }
        };
        VelaMotion.AttachPressSpring(_skipButton);
        _unlockButton = new Button
        {
            Style = VelaStyles.OverlayButton,
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(16, 9, 16, 9),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 24),
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE72E", FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "点击解锁", FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            IsTabStop = false
        };
        ToolTipService.SetToolTip(_unlockButton, "解除锁定");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_unlockButton, "解除锁定");
        _unlockButton.Click += (_, _) =>
        {
            _controller.IsLocked = false;
            _controller.TouchControls();
            _controller.ShowMessage("已解除锁定", seconds: 1.2);
        };

        _vrStatusText = new TextBlock { Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
        var vrResetChip = new Button
        {
            Content = "重置",
            Style = VelaStyles.SubtleButton,
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            IsTabStop = false
        };
        vrResetChip.Click += (_, _) => _controller.ResetVrView();
        _vrStatusPill = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xC8, 0x0B, 0x10, 0x1A)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0x64, 0xB5, 0xF6)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, TopRowHeight + 8, 16, 0),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE809", FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6)), VerticalAlignment = VerticalAlignment.Center },
                    _vrStatusText,
                    vrResetChip
                }
            }
        };

        _upNextCard = BuildUpNextCard();
        _errorCard = BuildErrorCard();
        _skipButton.Click += (_, _) =>
        {
            if (_controller.ActiveSkippableSegment is { } segment) _controller.Skip(segment);
        };
        BuildControls();

        // 输入层盖在画面上方、控制层下方：画面元素（SwapChainPanel）自己不处理指针。
        var input = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY | ManipulationModes.Scale
        };
        input.Tapped += OnTapped;
        input.DoubleTapped += OnDoubleTapped;
        input.RightTapped += (_, _) => OnRightTapped();
        input.ManipulationStarted += OnTouchManipulationStarted;
        input.ManipulationDelta += OnTouchManipulationDelta;
        input.ManipulationCompleted += OnTouchManipulationCompleted;
        // VR 转平面：按住左键（或触摸）拖动转视角；拖过 5 DIP 后抑制松手触发单击暂停，并按 ~35Hz 流畅刷新着色器。
        input.PointerPressed += (_, args) =>
        {
            if (!_controller.VrEnabled || args.GetCurrentPoint(input).Properties.IsRightButtonPressed) return;
            var pos = args.GetCurrentPoint(input).Position;
            _vrDragPoint = pos;
            _vrDragStart = pos;
            _vrDragged = false;
            input.CapturePointer(args.Pointer);
        };
        input.PointerMoved += (_, args) =>
        {
            if (_vrDragPoint is not { } last) return;
            var point = args.GetCurrentPoint(input).Position;
            if (!_vrDragged && double.Hypot(point.X - _vrDragStart.X, point.Y - _vrDragStart.Y) > 5) _vrDragged = true;
            _controller.DragVr(point.X - last.X, point.Y - last.Y, input.ActualWidth, input.ActualHeight);
            _vrDragPoint = point;
            FlushVrThrottled();
        };
        PointerEventHandler endVrDrag = (_, args) =>
        {
            if (_vrDragPoint is null) return;
            if (_vrDragged) _suppressNextTap = true;
            _vrDragPoint = null;
            _vrDragged = false;
            input.ReleasePointerCapture(args.Pointer);
            _controller.FlushVr();
        };
        input.PointerReleased += endVrDrag;
        input.PointerCaptureLost += (_, _) =>
        {
            _vrDragPoint = null;
            _vrDragged = false;
            _controller.FlushVr();
        };

        var root = new Grid { Background = new SolidColorBrush(Colors.Black), RequestedTheme = ElementTheme.Dark, AllowDrop = true };
        root.DragOver += OnPlayerDragOver;
        root.Drop += OnPlayerDrop;
        _osdBox.Child = _osdText;
        _previewBox.Child = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(0.75),
                    Child = _previewImage
                },
                _previewMetaPanel
            }
        };
        InitializeSubtitleAdjustOverlay();
        foreach (var layer in (UIElement[])[_surfaceHost, _subtitleBox, _osdBox, input, _previewBox, _controls, _unlockButton, scrubBox, _hudBox, _skipButton, _upNextCard, _loading, _errorCard, _subtitleAdjustOverlay])
        {
            root.Children.Add(layer);
        }
        root.PointerMoved += (_, _) =>
        {
            _pointerInside = true;
            _controller.TouchControls();
        };
        // 指针离开窗口内容（含移到系统标题按钮上）后尽快收起控制层。
        root.PointerExited += (_, _) =>
        {
            _pointerInside = false;
            _controller.PointerLeftWindow();
        };
        _controller.OnRequestClose = Close;
        _nowPlaying = new NowPlaying(_session, DispatcherQueue);
        _taskbarThumbBar = new TaskbarThumbBar(WinRT.Interop.WindowNative.GetWindowHandle(this), _session, DispatcherQueue);
        _clickTimer = DispatcherQueue.CreateTimer();
        _clickTimer.Interval = ClickDelay;
        _clickTimer.IsRepeating = false;
        _clickTimer.Tick += (_, _) =>
        {
            if (_closing) return;
            var action = _pendingClick;
            _pendingClick = null;
            action?.Invoke();
        };
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _refreshTimer.Tick += (_, _) => CrashLog.Guard(Refresh);

        // 切到别的窗口时不会收到 PointerExited，这里一并恢复指针并按需降低刷新频率。
        Activated += (_, args) =>
        {
            _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
            if (!_windowActive) _pointerInside = false;
            UpdateRefreshCadence();
        };
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        root.PointerWheelChanged += OnWheel;
        root.PreviewKeyDown += OnKeyDown;
        root.PreviewKeyUp += OnKeyUp;
        root.Loaded += (_, _) =>
        {
            if (_closing) return;
            UpdateCaptionInset();
            UpdateControlLayout(root);
            _refreshTimer.Start();
            _playButton.Focus(FocusState.Programmatic);
        };
        // 窗口尺寸、全屏切换与 DPI 变化都会经过这里。
        root.SizeChanged += (_, _) =>
        {
            if (_closing) return;
            _lastSizeChangedUtc = DateTime.UtcNow;
            UpdateCaptionInset();
            UpdateControlLayout(root);
        };
        Content = root;
        // 只有顶行的标题区域可拖动窗口；不指定时系统把顶部整条都当拖动区，顶行按钮会点不到。
        SetTitleBar(_dragRegion);

        _model.Servers.PropertyChanged += OnPrivateSessionDependencyChanged;
        _model.Privacy.PropertyChanged += OnPrivateSessionDependencyChanged;

        Closed += (_, _) =>
        {
            // 最先标记关闭并释放单例引用：即便后续 WinUI 销毁期间抛出 COM 异常，也不会锁死 _current 导致无法再次打开播放器。
            _closing = true;
            if (ReferenceEquals(_current, this)) _current = null;
            try
            {
                _model.Servers.PropertyChanged -= OnPrivateSessionDependencyChanged;
                _model.Privacy.PropertyChanged -= OnPrivateSessionDependencyChanged;
                try
                {
                    AppWindow.Changed -= OnAppWindowChanged;
                    AppWindow.Closing -= OnAppWindowClosing;
                }
                catch (System.Runtime.InteropServices.COMException) { }
                UpdateCursor(controlsVisible: true);
                _refreshTimer.Stop();
                _clickTimer.Stop();
                try { _nowPlaying.Dispose(); }
                catch (System.Runtime.InteropServices.COMException) { }
                try { _taskbarThumbBar.Dispose(); }
                catch (System.Runtime.InteropServices.COMException) { }
                // 释放可视树与图片引用，避免 WinUI 二级窗口关闭后长久滞留 SwapChainPanel 与位图。
                _surfaceHost.Child = null;
                _shownPreviewPath = null;
                _previewImage.Source = null;
                _topLogo.Source = null;
                Content = null;
            }
            finally
            {
                _ = _session.CloseAsync();
            }
        };
    }

    /// <summary>在窗口尚未销毁的 Closing 阶段持久化窗口位置与大小，避免 Closed 阶段访问 AppWindow 触发 RO_E_CLOSED。</summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            if (_boundsBeforeMini is null && sender.Presenter.Kind == AppWindowPresenterKind.Overlapped)
            {
                WindowBoundsStore.Save(sender, _model.Preferences, "player", _lastNormalBounds);
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>切换服务器或锁定私密服务器时立即关闭私密播放窗口，触发 SMTC 与播放会话彻底清理。</summary>
    private void OnPrivateSessionDependencyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_closing || _session.PrivateServerId is not { } privateId) return;
        if (_model.Servers.ActiveServer?.Id != privateId || !_model.Privacy.IsUnlocked(privateId))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closing) Close();
            });
        }
    }

    // 界面搭建

    private static (Border Box, TextBlock Text) CaptionBox(double fontSize, Thickness margin, VerticalAlignment vertical)
    {
        // 字号随用途（字幕按用户设置缩放）由调用方给出；前景取窗口深色主题的主文字色。
        var text = new TextBlock { FontSize = fontSize, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var box = new Border
        {
            Child = text, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(VelaTheme.ControlRadius),
            Padding = new Thickness(12, 6, 12, 6), Margin = margin, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = vertical,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed, MaxWidth = 1100
        };
        return (box, text);
    }

    private static (Border Box, TextBlock Text) HudPillBox(double fontSize, Thickness margin, VerticalAlignment vertical)
    {
        var text = new TextBlock
        {
            FontSize = fontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var box = new Border
        {
            Child = text,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0x0A, 0x0E, 0x18)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 8, 16, 8),
            Margin = margin,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = vertical,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            MaxWidth = 600
        };
        return (box, text);
    }

    private Button SeekStepButton(bool forward, TextBlock label, Action click)
    {
        var icon = new FontIcon { Glyph = forward ? "\uE7A6" : "\uE7A7", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        if (forward)
        {
            content.Children.Add(label);
            content.Children.Add(icon);
        }
        else
        {
            content.Children.Add(icon);
            content.Children.Add(label);
        }
        var button = new Button
        {
            Content = content,
            Style = VelaStyles.PlayerIconButton,
            Width = double.NaN,
            MinWidth = 42,
            Padding = new Thickness(8, 0, 8, 0),
            IsTabStop = false
        };
        button.Click += (_, _) => click();
        return button;
    }

    private void FlushVrThrottled()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastVrFlushAt).TotalMilliseconds < 28) return;
        _lastVrFlushAt = now;
        _controller.FlushVr();
    }

    private static Button IconButton(string glyph, string tooltip, Action click, bool isTabStop = false)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Style = VelaStyles.PlayerIconButton, IsTabStop = isTabStop };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button CapsuleIconButton(string glyph, string tooltip, Action click, bool isTabStop = false, Style? style = null)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14.5 }, Style = style ?? VelaStyles.PlayerCapsuleItemButton, IsTabStop = isTabStop };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Fluent 2 Acrylic 轻透胶囊容器：收拢同组高频控件，兼顾 Windows 11 玻璃质感与 4K 渲染性能。</summary>
    private static Border FluentCapsule(double spacing = 2, params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in items) row.Children.Add(item);
        return new Border
        {
            Style = VelaStyles.PlayerCapsule,
            VerticalAlignment = VerticalAlignment.Center,
            Child = row
        };
    }

    /// <summary>
    /// 锚定式 Fluent Acrylic Popover 按钮：替代多层嵌套 MenuFlyout，
    /// 既符合 specs/brand-and-tokens.md §2 桌面端面板规范，也规避 SwapChainPanel 上子菜单偶发点不动的问题。
    /// </summary>
    private Button CapsulePopoverButton(
        string glyph,
        string tooltip,
        string header,
        Func<Flyout, UIElement> build,
        FlyoutPlacementMode placement = FlyoutPlacementMode.TopEdgeAlignedRight,
        string? subtitle = null,
        Style? style = null) =>
        CapsuleContentPopoverButton(new FontIcon { Glyph = glyph, FontSize = 14.5 }, tooltip, header, build, placement, subtitle, style);

    private Button CapsuleContentPopoverButton(
        UIElement content,
        string tooltip,
        string header,
        Func<Flyout, UIElement> build,
        FlyoutPlacementMode placement = FlyoutPlacementMode.TopEdgeAlignedRight,
        string? subtitle = null,
        Style? style = null)
    {
        var button = new Button
        {
            Content = content,
            Style = style ?? VelaStyles.PlayerCapsuleItemButton,
            IsTabStop = false
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        var flyout = new Flyout
        {
            Placement = placement,
            FlyoutPresenterStyle = VelaStyles.PlayerFlyoutPresenter
        };
        flyout.Opening += (_, _) =>
        {
            var headerPanel = new StackPanel { Spacing = 2, Margin = new Thickness(2, 0, 2, 4) };
            headerPanel.Children.Add(new TextBlock { Text = header, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(subtitle))
            {
                headerPanel.Children.Add(new TextBlock { Text = subtitle, Style = VelaStyles.CaptionSecondary });
            }
            var body = new StackPanel { Spacing = VelaTheme.SpacingS, MinWidth = 248, MaxWidth = 372, RequestedTheme = ElementTheme.Dark };
            body.Children.Add(headerPanel);
            body.Children.Add(build(flyout));
            flyout.Content = body;
            _controller.PinControls(true);
        };
        flyout.Closed += (_, _) =>
        {
            flyout.Content = null;
            _controller.PinControls(false);
        };
        button.Flyout = flyout;
        return button;
    }

    private Button PopoverOption(string primary, string? secondary, bool selected, Action click, string? trailingBadge = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock
        {
            Text = primary,
            Style = selected ? VelaStyles.BodyStrong : VelaStyles.Body,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrEmpty(secondary))
        {
            text.Children.Add(new TextBlock { Text = secondary, Style = VelaStyles.CaptionSecondary, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.Children.Add(text);

        if (!string.IsNullOrEmpty(trailingBadge))
        {
            var badge = new TextBlock
            {
                Text = trailingBadge,
                Style = VelaStyles.CaptionSecondary,
                FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (selected) badge.Foreground = _brushAccentLight;
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(badge, FontNumeralAlignment.Tabular);
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
        }

        var check = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 13,
            Foreground = _brushAccentLight,
            Opacity = selected ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(check, 2);
        row.Children.Add(check);

        var button = new Button
        {
            Style = VelaStyles.SubtleButton,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Content = row
        };
        if (selected) button.Background = _brushSelectedRowFill;
        button.Click += (_, _) => click();
        return button;
    }

    private static ScrollViewer PopoverScroll(StackPanel list, double maxHeight = 340) => new()
    {
        Content = list,
        MaxHeight = maxHeight,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    /// <summary>带菜单的工具按钮：菜单内容每次打开时重建；打开期间固定显示控制层。</summary>
    private Button CapsuleMenuButton(string glyph, string tooltip, Action<MenuFlyout> build, FlyoutPlacementMode placement = FlyoutPlacementMode.Bottom, Style? style = null)
    {
        var button = CapsuleIconButton(glyph, tooltip, () => { }, style: style);
        var flyout = new MenuFlyout { Placement = placement };
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            build(flyout);
            _controller.PinControls(true);
        };
        flyout.Closed += (_, _) => _controller.PinControls(false);
        button.Flyout = flyout;
        return button;
    }

    private void BuildControls()
    {
        // 全出血影院视频：柔和上下双段渐变遮罩托底，中央画面 100% 零遮挡通透。
        _controls.Children.Add(new Border
        {
            Height = 112,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x9E, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x3D, 0, 0, 0), Offset = 0.52 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0, 0, 0), Offset = 1 }
                }
            }
        });
        _controls.Children.Add(new Border
        {
            Height = 196,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x45, 0, 0, 0), Offset = 0.38 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xBF, 0, 0, 0), Offset = 1 }
                }
            }
        });

        // 顶栏：左侧全屏返回圆钮（窗口模式隐藏以对齐 macOS，避免与右上系统 × 重复）+ 剧集 Logo | 中间拖动区 | 右侧工具胶囊（对齐 macOS）。
        _closeButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE76B", FontSize = 15 },
            Style = VelaStyles.OverlayButton,
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsTabStop = false
        };
        ToolTipService.SetToolTip(_closeButton, "关闭播放器（Esc）");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_closeButton, "关闭播放器（Esc）");
        _closeButton.Click += (_, _) => Close();

        _infoButton = CapsulePopoverButton("\uE946", "媒体信息", "媒体信息", BuildInfoPopover, FlyoutPlacementMode.BottomEdgeAlignedRight, "当前码流与解码参数", VelaStyles.PlayerTitleBarButton);
        var moreButton = CapsuleMenuButton("\uE712", "更多选项", BuildMoreMenu, FlyoutPlacementMode.BottomEdgeAlignedRight, VelaStyles.PlayerTitleBarButton);
        _captionDivider = new Border
        {
            Width = 1,
            Height = 16,
            CornerRadius = new CornerRadius(0.5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 2, 0),
            IsHitTestVisible = false
        };
        var topToolsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _pinButton,
                _pipButton,
                _infoButton,
                _aspectButton,
                _chaptersButton,
                moreButton,
                _captionDivider
            }
        };

        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_closeButton, 0);
        Grid.SetColumn(_topLogo, 1);
        Grid.SetColumn(_dragRegion, 2);
        Grid.SetColumn(topToolsBar, 3);
        _topRow.Children.Add(_closeButton);
        _topRow.Children.Add(_topLogo);
        _topRow.Children.Add(_dragRegion);
        _topRow.Children.Add(topToolsBar);
        _topRow.Margin = new Thickness(16, 0, CaptionInsetFallback, 0);
        _controls.Children.Add(_topRow);
        _controls.Children.Add(_vrStatusPill);

        // 底栏第一行：全宽 Vela 标志性标题块（弱化剧名 + 粗体单集/片名 + HDR 微胶囊 + 箭头），对齐其余四端。
        var titleInfoFlyout = new Flyout
        {
            Placement = FlyoutPlacementMode.TopEdgeAlignedLeft,
            FlyoutPresenterStyle = VelaStyles.PlayerFlyoutPresenter
        };
        titleInfoFlyout.Opening += (_, _) =>
        {
            titleInfoFlyout.Content = BuildEpisodeInfoPopover(titleInfoFlyout);
            _controller.PinControls(true);
        };
        titleInfoFlyout.Closed += (_, _) =>
        {
            titleInfoFlyout.Content = null;
            _controller.PinControls(false);
        };

        var headlineRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _headlineText,
                _hdrBadge,
                new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF)),
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        var titleInfoButton = new Button
        {
            Style = VelaStyles.SubtleButton,
            Padding = new Thickness(4, 2, 8, 2),
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsTabStop = false,
            Flyout = titleInfoFlyout,
            Content = new StackPanel
            {
                Spacing = 2,
                Children = { _seriesTitleText, headlineRow }
            }
        };
        ToolTipService.SetToolTip(titleInfoButton, "查看节目简介与详情");

        _speedButton = CapsuleContentPopoverButton(_speedLabel, "播放倍速", "播放倍速", BuildSpeedPopover, FlyoutPlacementMode.TopEdgeAlignedLeft, "选择播放速率");
        _speedButton.Width = double.NaN;
        _speedButton.MinWidth = 38;
        _speedButton.Padding = new Thickness(8, 0, 8, 0);

        _utilityPill = FluentCapsule(spacing: 1, _speedButton, _screenshotButton);
        _bottomHeaderRow = new Grid();
        _bottomHeaderRow.Children.Add(titleInfoButton);

        // 底栏第二行：左侧当前时间 — 全宽 Vela 品牌蓝章节分段进度条 — 右侧总时长 / 剩余时长（点击切换）。
        void ToggleTimeMode()
        {
            _preferences.ProgressTimeMode = _preferences.ProgressTimeMode == ProgressTimeMode.Total ? ProgressTimeMode.Remaining : ProgressTimeMode.Total;
            _controller.TouchControls();
        }
        var durationTap = new Button
        {
            Style = VelaStyles.SubtleButton,
            Padding = new Thickness(4, 2, 4, 2),
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = false,
            Content = _durationText
        };
        ToolTipService.SetToolTip(durationTap, "点击切换总时长 / 剩余时长");
        durationTap.Click += (_, _) => ToggleTimeMode();

        var progressRow = new Grid { ColumnSpacing = 12 };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_scrubber, 1);
        Grid.SetColumn(durationTap, 2);
        progressRow.Children.Add(_positionText);
        progressRow.Children.Add(_scrubber);
        progressRow.Children.Add(durationTap);
        _scrubber.HoverChanged += time =>
        {
            _hoverPreviewTime = time;
            if (_preferences.ScrubPreview != ScrubPreviewMode.Off) _session.Preview.Request(time);
        };
        _scrubber.HoverExited += () => _hoverPreviewTime = null;
        _scrubber.ScrubStarted += time =>
        {
            _hoverPreviewTime = null;
            _controller.BeginScrub();
            _controller.UpdateScrub(time);
        };
        _scrubber.ScrubMoved += time => _controller.UpdateScrub(time);
        _scrubber.ScrubEnded += _ => _controller.EndScrub();

        // 底栏第三行（三段对称，对齐 macOS）：左辅助胶囊（倍速 · 截图）+ 内联音量 | 居中传输控制 | 右统一媒体胶囊（HQ · 选集 · 音轨 · 字幕 · 全屏）。
        VelaMotion.AttachPressSpring(_playButton);
        var seekBackButton = SeekStepButton(forward: false, _seekBackLabel, () => _controller.SkipBackward());
        var seekForwardButton = SeekStepButton(forward: true, _seekForwardLabel, () => _controller.SkipForward());
        var leftGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { _utilityPill, _muteButton, _volumeSlider }
        };
        var transportCenter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                _previousButton,
                seekBackButton,
                _playButton,
                seekForwardButton,
                _nextButton
            }
        };
        var mediaPill = FluentCapsule(
            spacing: 2,
            _qualityButton,
            _episodesButton,
            _partsButton,
            _audioButton,
            _subtitleButton,
            _fullScreenButton
        );
        mediaPill.HorizontalAlignment = HorizontalAlignment.Right;

        _seekButtons = [seekBackButton, seekForwardButton];
        _buttonsRow = new Grid { ColumnSpacing = 10 };
        _buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(leftGroup, 0);
        Grid.SetColumn(transportCenter, 1);
        Grid.SetColumn(mediaPill, 2);
        _buttonsRow.Children.Add(leftGroup);
        _buttonsRow.Children.Add(transportCenter);
        _buttonsRow.Children.Add(mediaPill);

        _bottomSection = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(20, 0, 20, ControlsBottomInset),
            Spacing = 4,
            Children = { _bottomHeaderRow, progressRow, _buttonsRow }
        };
        _controls.Children.Add(_bottomSection);
    }

    /// <summary>
    /// 按内容区尺寸调整底栏与浮层间距；窄于 <see cref="CompactWidth"/> 时收起次要工具按钮，适配置顶小窗与窄窗。
    /// 仅在边距实际变化时写回，避免拖动缩放窗口时在 SizeChanged 内触发冗余二级布局。
    /// </summary>
    private void UpdateControlLayout(FrameworkElement root)
    {
        var horizontal = root.ActualWidth < CompactWidth ? 14.0 : 20.0;
        var inset = Math.Round(Math.Min(ControlsBottomInset, Math.Max(8.0, root.ActualHeight * 0.04)));
        if (Math.Abs(horizontal - _lastBottomHorizontal) > 0.1 || Math.Abs(inset - _lastBottomInset) > 0.1)
        {
            _lastBottomHorizontal = horizontal;
            _lastBottomInset = inset;
            _bottomSection.Margin = new Thickness(horizontal, 0, horizontal, inset);
            _skipButton.Margin = _upNextCard.Margin = new Thickness(0, 0, horizontal, inset + OverlayBottomInset - ControlsBottomInset);
        }
        _compactControls = root.ActualWidth < CompactWidth;
    }

    /// <summary>系统标题按钮固定为深色主题的外观（浅色字形、透明底），高度与顶行一致。</summary>
    private void ConfigureCaptionButtons()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Colors.White;
        titleBar.ButtonHoverForegroundColor = Colors.White;
        titleBar.ButtonPressedForegroundColor = Colors.White;
        titleBar.ButtonInactiveForegroundColor = Colors.Gray;
        // 悬停 / 按下底色不支持半透明，取深色主题下标题按钮的近似实色。
        titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 48, 48, 48);
        titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 64, 64, 64);
    }

    /// <summary>按系统标题按钮的实际宽度更新顶行边距。<c>RightInset</c> 为物理像素，换算为 DIP；窗口模式顶边距 0 与高标题栏三键水平对齐，全屏时系统按钮隐藏，右侧留 16 DIP。</summary>
    private void UpdateCaptionInset()
    {
        if (_closing) return;
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
        var captionWidth = AppWindow.TitleBar.RightInset / scale;
        var hasCaptionButtons = captionWidth > 0;
        var topInset = hasCaptionButtons ? 0.0 : 6.0;
        var rightInset = Math.Round(hasCaptionButtons ? captionWidth + 4 : 16);
        _captionDivider.Visibility = hasCaptionButtons ? Visibility.Visible : Visibility.Collapsed;
        if (Math.Abs(rightInset - _lastCaptionRightInset) < 0.5 && Math.Abs(topInset - _lastCaptionTopInset) < 0.5) return;
        _lastCaptionRightInset = rightInset;
        _lastCaptionTopInset = topInset;
        _topRow.Margin = new Thickness(16, topInset, rightInset, 0);
    }

    private Border BuildUpNextCard()
    {
        var play = new Button { Content = "立即播放", Style = VelaStyles.AccentButton };
        play.Click += (_, _) => _controller.PlayNextNow();
        var dismiss = new Button { Content = "取消" };
        dismiss.Click += (_, _) => _controller.DismissUpNext();
        return new Border
        {
            Style = VelaStyles.OverlayCard, Padding = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, OverlayBottomInset),
            Width = 300, Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { _upNextHeading, _upNextTitle, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { play, dismiss } } }
            }
        };
    }

    private Border BuildErrorCard()
    {
        var retry = new Button { Content = "从当前位置重试", Style = VelaStyles.AccentButton };
        retry.Click += (_, _) => _ = _session.RestartAsync();
        var otherEngine = new Button { Content = "换用另一内核重试" };
        otherEngine.Click += (_, _) => _ = _session.RestartAsync(
            _controller.Engine.Kind == PlaybackEngineKind.Mpv ? PlaybackEngineKind.System : PlaybackEngineKind.Mpv);
        var downscale = new Button { Content = "服务器转码为 4K" };
        downscale.Click += (_, _) => _ = _session.RetryDownscaledAsync();
        var close = new Button { Content = "关闭" };
        close.Click += (_, _) => Close();
        return new Border
        {
            Style = VelaStyles.OverlayCard, Padding = new Thickness(20),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "无法播放", Style = VelaStyles.Subtitle }, _errorText,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { retry, otherEngine, downscale, close } }
                }
            }
        };
    }

    // 锚定 Popover 面板（单选类高频交互无嵌套子菜单，避免 SwapChainPanel 上悬停子菜单失灵）

    private UIElement BuildAudioPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 2 };
        if (_session.Stream is not { } stream) return list;
        var muted = _controller.Engine.IsMuted;
        list.Children.Add(PopoverOption("关闭（静音）", null, muted, () =>
        {
            _controller.Engine.SetMuted(true);
            flyout.Hide();
        }));
        foreach (var audio in stream.MediaSource.AudioStreams)
        {
            var index = audio.Index;
            var (primary, secondary) = MediaFormat.StreamTexts(audio, "");
            list.Children.Add(PopoverOption(primary, secondary, !muted && index == _session.AudioIndex, () =>
            {
                _controller.Engine.SetMuted(false);
                _ = _session.SelectAudioAsync(index);
                flyout.Hide();
            }));
        }
        var root = new StackPanel { Spacing = VelaTheme.SpacingS };
        root.Children.Add(PopoverScroll(list, maxHeight: 240));
        if (_session.HasServerItem)
        {
            root.Children.Add(BuildAudioTranscodeSelector(flyout));
        }
        return root;
    }

    private UIElement BuildAudioTranscodeSelector(Flyout flyout)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "音频转码", Style = VelaStyles.CaptionSecondary, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var badge = new TextBlock { Text = _session.AudioTranscodeMode.ChannelBadge(), Style = VelaStyles.CaptionSecondary };
        Grid.SetColumn(badge, 1);
        header.Children.Add(badge);

        var modes = Enum.GetValues<AudioTranscodeMode>();
        var buttons = new Grid { ColumnSpacing = 4 };
        for (var i = 0; i < modes.Length; i++)
        {
            var mode = modes[i];
            var selected = mode == _session.AudioTranscodeMode;
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var button = new Button
            {
                Content = mode.ShortTitle(),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 5, 4, 5),
                FontSize = 11.5,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(selected
                    ? Windows.UI.Color.FromArgb(0x46, 0x7A, 0xB8, 0xFF)
                    : Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(selected
                    ? Windows.UI.Color.FromArgb(0xD8, 0x7A, 0xB8, 0xFF)
                    : Windows.UI.Color.FromArgb(0x00, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1)
            };
            button.Click += (_, _) =>
            {
                _ = _session.SelectAudioTranscodeModeAsync(mode);
                flyout.Hide();
            };
            Grid.SetColumn(button, i);
            buttons.Children.Add(button);
        }

        var summary = new TextBlock
        {
            Text = _session.AudioTranscodeMode.Summary(),
            Style = VelaStyles.CaptionSecondary,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        return new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new StackPanel { Spacing = 6, Children = { header, buttons, summary } }
        };
    }

    private UIElement BuildSubtitlePopover(Flyout flyout)
    {
        var root = new StackPanel { Spacing = VelaTheme.SpacingS };
        var list = new StackPanel { Spacing = 2 };
        if (_session.Stream is { } stream)
        {
            list.Children.Add(PopoverOption("关闭", null, _session.SubtitleIndex is null, () =>
            {
                _ = _session.SelectSubtitleAsync(null);
                flyout.Hide();
            }));
            foreach (var subtitle in stream.MediaSource.SubtitleStreams)
            {
                var index = subtitle.Index;
                var (primary, secondary) = MediaFormat.StreamTexts(subtitle, _controller.Engine is ISubtitleRendering ? "图形字幕" : "图形字幕 · 服务器烧录");
                list.Children.Add(PopoverOption(primary, secondary, index == _session.SubtitleIndex, () =>
                {
                    _ = _session.SelectSubtitleAsync(index);
                    flyout.Hide();
                }));
            }
        }
        if (!string.IsNullOrEmpty(_session.LocalSubtitleName))
        {
            list.Children.Add(PopoverOption($"本地：{_session.LocalSubtitleName}", "已加载本地外挂字幕", true, () => flyout.Hide()));
        }
        root.Children.Add(PopoverScroll(list, maxHeight: 220));

        var subActions = new Grid { ColumnSpacing = 6 };
        subActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var importLocal = new Button { Content = "导入本地字幕…", HorizontalAlignment = HorizontalAlignment.Stretch };
        importLocal.Click += (_, _) =>
        {
            flyout.Hide();
            _ = PickLocalSubtitleAsync();
        };
        subActions.Children.Add(importLocal);
        if (_session.HasServerItem)
        {
            subActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var online = new Button { Content = "在线搜索字幕…", HorizontalAlignment = HorizontalAlignment.Stretch };
            online.Click += (_, _) =>
            {
                flyout.Hide();
                _ = SearchSubtitlesAsync();
            };
            Grid.SetColumn(online, 1);
            subActions.Children.Add(online);
        }
        root.Children.Add(subActions);

        // 扁平化内联样式控制：字号、连续位置滑块、自由拖拽调位与延迟一步到位。
        var sizeCombo = new ComboBox { Header = "字号", HorizontalAlignment = HorizontalAlignment.Stretch };
        var sizes = ((double Scale, string Title)[])[(0.8, "小"), (1.0, "标准"), (1.25, "大"), (1.5, "特大"), (2.0, "最大")];
        sizeCombo.ItemsSource = sizes.Select(s => s.Title).ToList();
        sizeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(sizes, s => Math.Abs(_preferences.SubtitleScale - s.Scale) < 0.01));
        sizeCombo.SelectionChanged += (_, _) =>
        {
            if (sizeCombo.SelectedIndex < 0) return;
            _preferences.SubtitleScale = sizes[sizeCombo.SelectedIndex].Scale;
            _session.ApplyDisplayPreferences();
        };

        var posValueLabel = new TextBlock
        {
            Text = FormatSubtitleOffset(_preferences.SubtitleBottomOffset),
            Style = VelaStyles.CaptionSecondary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(posValueLabel, FontNumeralAlignment.Tabular);
        var posHeader = new Grid();
        posHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        posHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        posHeader.Children.Add(new TextBlock { Text = "字幕位置", Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(posValueLabel, 1);
        posHeader.Children.Add(posValueLabel);

        var posSlider = new Slider
        {
            Minimum = -100,
            Maximum = 200,
            StepFrequency = 2,
            Value = _preferences.SubtitleBottomOffset,
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        posSlider.ValueChanged += (_, args) =>
        {
            var next = Math.Round(args.NewValue);
            if (Math.Abs(_preferences.SubtitleBottomOffset - next) < 0.5) return;
            _preferences.SubtitleBottomOffset = next;
            posValueLabel.Text = FormatSubtitleOffset(next);
            _session.ApplyDisplayPreferences();
        };
        var posPanel = new StackPanel { Spacing = 2, Children = { posHeader, posSlider } };

        var styleGrid = new Grid { ColumnSpacing = VelaTheme.SpacingS };
        styleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        styleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(posPanel, 1);
        styleGrid.Children.Add(sizeCombo);
        styleGrid.Children.Add(posPanel);
        root.Children.Add(styleGrid);

        var dragPosButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE7C2", FontSize = 13 },
                    new TextBlock { Text = "自由拖拽调整字幕位置", VerticalAlignment = VerticalAlignment.Center }
                }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        dragPosButton.Click += (_, _) =>
        {
            flyout.Hide();
            EnterSubtitlePositionAdjustMode();
        };
        root.Children.Add(dragPosButton);

        if (TryGetSubtitleDelayAccess(out var access))
        {
            var delayLabel = new TextBlock { Text = $"字幕延迟：{FormatSubtitleDelay(access.Get())}", Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(delayLabel, FontNumeralAlignment.Tabular);
            void SetDelay(double next)
            {
                var rounded = Math.Round(next, 2);
                if (Math.Abs(rounded) < 0.005) rounded = 0;
                access.Set(rounded);
                delayLabel.Text = $"字幕延迟：{FormatSubtitleDelay(rounded)}";
            }
            Button DelayStepButton(string label, double delta)
            {
                var button = new Button
                {
                    Content = label,
                    Style = VelaStyles.SubtleButton,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(4, 5, 4, 5),
                    CornerRadius = new CornerRadius(6)
                };
                button.Click += (_, _) => SetDelay(access.Get() + delta);
                return button;
            }
            var reset = new Button
            {
                Content = "重置",
                Style = VelaStyles.SubtleButton,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 5, 4, 5),
                CornerRadius = new CornerRadius(6)
            };
            reset.Click += (_, _) => SetDelay(0);
            var controls = new Grid { ColumnSpacing = 4 };
            Button[] delayButtons =
            [
                DelayStepButton("−0.5s", -0.5),
                DelayStepButton("−0.1s", -0.1),
                reset,
                DelayStepButton("+0.1s", 0.1),
                DelayStepButton("+0.5s", 0.5)
            ];
            for (var index = 0; index < delayButtons.Length; index++)
            {
                controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(delayButtons[index], index);
                controls.Children.Add(delayButtons[index]);
            }
            var delayPanel = new StackPanel { Spacing = 6, Children = { delayLabel, controls } };
            root.Children.Add(new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 7, 10, 7),
                Child = delayPanel
            });
        }
        return root;
    }

    private UIElement BuildQualityPopover(Flyout flyout)
    {
        var root = new StackPanel { Spacing = VelaTheme.SpacingS };
        root.Children.Add(BuildAudioTranscodeSelector(flyout));

        var list = new StackPanel { Spacing = 2 };
        string? previousGroup = null;
        foreach (var quality in _session.AvailableQualityOptions)
        {
            var head = quality.ResolutionLabel;
            var tail = quality.BitrateLabel;
            if (previousGroup is not null && !string.Equals(previousGroup, head, StringComparison.OrdinalIgnoreCase))
            {
                list.Children.Add(new TextBlock
                {
                    Text = head,
                    Style = VelaStyles.CaptionSecondary,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(10, 8, 10, 2)
                });
            }
            var row = PopoverOption(
                head,
                quality.IsOriginal ? "不限制码率与分辨率" : null,
                quality == _session.Quality,
                () =>
                {
                    _ = _session.SelectQualityAsync(quality);
                    flyout.Hide();
                },
                trailingBadge: tail);
            previousGroup = head;
            list.Children.Add(row);
        }
        root.Children.Add(PopoverScroll(list, maxHeight: 320));
        return root;
    }

    private UIElement BuildSpeedPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var rate in (double[])[0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3, 4])
        {
            list.Children.Add(PopoverOption($"{rate:0.##}×", rate == 1 ? "正常速度" : null, Math.Abs(_controller.Engine.Rate - rate) < 0.001, () =>
            {
                _controller.SetRate(rate);
                flyout.Hide();
            }));
        }
        return PopoverScroll(list);
    }

    private UIElement BuildInfoPopover(Flyout _)
    {
        var engine = _controller.Engine;
        var lines = new List<(string Name, string Value)>
        {
            ("内核", engine.Kind == PlaybackEngineKind.Mpv ? "mpv" : "系统"),
            ("状态", engine.Status.Kind switch
            {
                PlaybackStatusKind.Playing => "播放中",
                PlaybackStatusKind.Paused => "已暂停",
                PlaybackStatusKind.Buffering => "缓冲中",
                PlaybackStatusKind.Loading => "加载中",
                PlaybackStatusKind.Ended => "已结束",
                PlaybackStatusKind.Failed => "失败",
                _ => "空闲"
            })
        };
        if (_session.Stream is { } stream)
        {
            var reencodes = PlaybackEngineChoice.ReencodesVideo(stream.TranscodeReasons);
            lines.Add(("播放方式", stream.Method == StreamMethod.DirectPlay ? "直接播放" : reencodes ? "转码" : "转封装"));
            if (stream.TranscodeReasons.Count > 0) lines.Add(("原因", string.Join("、", stream.TranscodeReasons)));
            lines.Add(("版本", MediaFormat.SourceTitle(stream.MediaSource)));
            if (stream.MediaSource.Bitrate is { } bitrate) lines.Add(("片源码率", $"{bitrate / 1_000_000.0:0.0} Mbps"));
            if (stream.BurnedSubtitleIndex is not null) lines.Add(("字幕", "服务器烧录"));
            else if (_session.SubtitleIndex is not null) lines.Add(("字幕", engine is ISubtitleRendering ? "内核渲染" : "应用绘制"));
        }
        if (engine.VideoSize.Width > 0) lines.Add(("画面", $"{engine.VideoSize.Width}×{engine.VideoSize.Height}"));
        if (engine.CurrentFrameRate() is { } fps) lines.Add(("帧率", $"{fps:0.###} fps"));
        if (engine.NetworkThroughput is { } speed) lines.Add(("网速", $"{speed / 1_000_000:0.0} Mbps"));
        lines.Add(("已缓冲", $"{Math.Max(0, engine.BufferedTime - engine.CurrentTime):0} 秒"));
        lines.AddRange(engine.Diagnostics());

        var stack = new StackPanel { Spacing = 4 };
        foreach (var (name, value) in lines)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var key = new TextBlock { Text = name, Style = VelaStyles.CaptionSecondary };
            var val = new TextBlock { Text = value, Style = VelaStyles.Caption, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(val, 1);
            row.Children.Add(key);
            row.Children.Add(val);
            stack.Children.Add(row);
        }
        return PopoverScroll(stack, maxHeight: 380);
    }

    /// <summary>筛选播放器「选集」要展示的单集：优先当前季 SeasonId，回退同季号 ParentIndexNumber，仍不足时展示全剧。</summary>
    private (IReadOnlyList<MediaItem> List, bool MultiSeason) EpisodesForPopover(MediaItem playing)
    {
        if (!string.IsNullOrEmpty(playing.SeasonId))
        {
            var bySeasonId = _session.Episodes.Where(candidate => candidate.SeasonId == playing.SeasonId).ToList();
            if (bySeasonId.Count > 1 || (bySeasonId.Count == 1 && _session.Episodes.Count == 1)) return (bySeasonId, false);
        }
        if (playing.ParentIndexNumber is { } seasonNum)
        {
            var bySeasonNum = _session.Episodes.Where(candidate => candidate.ParentIndexNumber == seasonNum).ToList();
            if (bySeasonNum.Count > 1 || (bySeasonNum.Count == 1 && _session.Episodes.Count == 1)) return (bySeasonNum, false);
        }
        var multi = _session.Episodes.Select(e => e.ParentIndexNumber).Distinct().Count() > 1;
        return (_session.Episodes, multi);
    }

    /// <summary>扁平化选集 Acrylic Popover：按 30 集区间分段展示当前季缩略图、集数与时长，默认定位当前集，一键切集。</summary>
    private UIElement BuildEpisodesPopover(Flyout flyout)
    {
        var container = new StackPanel { Spacing = 8, Width = 336 };
        if (_session.Item is not { Kind: MediaItemKind.Episode } playing) return container;
        var (episodes, multiSeason) = EpisodesForPopover(playing);
        var pages = EpisodePaging.Count(episodes.Count);
        var currentPage = Math.Clamp(EpisodePaging.InitialPage(episodes, playing.Id), 0, Math.Max(pages - 1, 0));

        var list = new StackPanel { Spacing = 4 };
        var scroller = PopoverScroll(list, maxHeight: pages > 1 ? 336 : 380);

        void RenderPage(int pageIndex)
        {
            list.Children.Clear();
            Button? selectedButton = null;
            foreach (var episode in episodes.Take(EpisodePaging.Range(pageIndex, episodes.Count)))
            {
                var selected = episode.Id == playing.Id;
                var thumb = new RemoteImage("\uE714")
                {
                    Source = _session.EpisodeImageUrl(episode),
                    DecodePixelWidth = 220,
                    Width = 96,
                    Height = 54,
                    CornerRadius = new CornerRadius(6)
                };
                var titleText = multiSeason && episode.EpisodeLabel is { } epLabel
                    ? $"{epLabel} · {episode.Name}"
                    : episode.IndexNumber is { } number ? $"{number}. {episode.Name}" : episode.Name;
                var meta = string.Join(" · ", new[] { MediaFormat.Runtime(episode.RunTimeTicks), selected ? "正在播放" : episode.IsPlayed ? "已看" : null }.Where(s => !string.IsNullOrEmpty(s)));
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var metaText = new TextBlock
                {
                    Text = meta,
                    Style = VelaStyles.CaptionSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (selected) metaText.Foreground = _brushAccentLight;
                var info = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = titleText, Style = selected ? VelaStyles.BodyStrong : VelaStyles.Body, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                        metaText
                    }
                };
                Grid.SetColumn(info, 1);
                row.Children.Add(thumb);
                row.Children.Add(info);

                var button = new Button
                {
                    Style = VelaStyles.SubtleButton,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(7),
                    CornerRadius = new CornerRadius(10),
                    Content = row
                };
                if (selected)
                {
                    button.Background = _brushSelectedRowFill;
                    selectedButton = button;
                }
                var target = episode;
                button.Click += (_, _) =>
                {
                    flyout.Hide();
                    if (target.Id != playing.Id) _ = _session.SwitchToAsync(target);
                };
                list.Children.Add(button);
            }

            if (selectedButton is { } currentBtn)
            {
                currentBtn.Loaded += (_, _) => ScrollIntoVerticalCenter(scroller, list, currentBtn);
            }
            else
            {
                scroller.ChangeView(null, 0, null, disableAnimation: true);
            }
        }

        if (pages > 1)
        {
            var pillBar = new VelaPillBar<int>(
                Enumerable.Range(0, pages).Select(index => (index, EpisodePaging.Label(episodes, index))),
                currentPage,
                RenderPage)
            {
                MaxWidth = 336
            };
            container.Children.Add(pillBar);
        }
        container.Children.Add(scroller);
        RenderPage(currentPage);
        return container;
    }

    private static void ScrollIntoVerticalCenter(ScrollViewer scroller, UIElement container, FrameworkElement item)
    {
        item.DispatcherQueue?.TryEnqueue(() =>
        {
            if (!item.IsLoaded || scroller.ScrollableHeight <= 1 || scroller.ViewportHeight <= 0) return;
            try
            {
                var origin = item.TransformToVisual(container).TransformPoint(new Windows.Foundation.Point(0, 0));
                var target = Math.Clamp(origin.Y + item.ActualHeight / 2 - scroller.ViewportHeight / 2, 0, scroller.ScrollableHeight);
                scroller.ChangeView(null, target, null, disableAnimation: true);
            }
            catch (ArgumentException) { }
        });
    }

    private static void ScrollIntoHorizontalCenter(ScrollViewer scroller, UIElement container, FrameworkElement item)
    {
        item.DispatcherQueue?.TryEnqueue(() =>
        {
            if (!item.IsLoaded || scroller.ScrollableWidth <= 1 || scroller.ViewportWidth <= 0) return;
            try
            {
                var origin = item.TransformToVisual(container).TransformPoint(new Windows.Foundation.Point(0, 0));
                var target = Math.Clamp(origin.X + item.ActualWidth / 2 - scroller.ViewportWidth / 2, 0, scroller.ScrollableWidth);
                scroller.ChangeView(target, null, null, disableAnimation: true);
            }
            catch (ArgumentException) { }
        });
    }

    /// <summary>扁平化章节 Acrylic Popover：附带章节缩略图与时间码，点击即跳。</summary>
    private UIElement BuildChaptersPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 4, Width = 320 };
        if (_session.Item is not { Chapters.Count: > 1 } item) return list;
        var position = _controller.Engine.CurrentTime;
        for (var index = 0; index < item.Chapters.Count; index++)
        {
            var chapter = item.Chapters[index];
            var isCurrent = chapter.Start <= position && (index + 1 == item.Chapters.Count || item.Chapters[index + 1].Start > position);
            var name = string.IsNullOrEmpty(chapter.Name) ? $"章节 {index + 1}" : chapter.Name;
            var thumb = new RemoteImage("\uE714")
            {
                Source = _session.ChapterImageUrl(index, chapter),
                DecodePixelWidth = 200,
                Width = 88,
                Height = 50,
                CornerRadius = new CornerRadius(6)
            };
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var timeLabel = new TextBlock { Text = Clock(chapter.Start), Style = VelaStyles.CaptionSecondary };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(timeLabel, FontNumeralAlignment.Tabular);
            if (isCurrent) timeLabel.Foreground = _brushAccentLight;
            var info = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = name, Style = isCurrent ? VelaStyles.BodyStrong : VelaStyles.Body, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                    timeLabel
                }
            };
            Grid.SetColumn(info, 1);
            row.Children.Add(thumb);
            row.Children.Add(info);

            var button = new Button
            {
                Style = VelaStyles.SubtleButton,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7),
                CornerRadius = new CornerRadius(10),
                Content = row
            };
            if (isCurrent) button.Background = _brushSelectedRowFill;
            var targetStart = chapter.Start;
            button.Click += (_, _) =>
            {
                flyout.Hide();
                _controller.Seek(targetStart);
            };
            list.Children.Add(button);
        }
        return PopoverScroll(list, maxHeight: 380);
    }

    /// <summary>多段影片（CD1 / CD2）分段切换 Popover。</summary>
    private UIElement BuildPartsPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 2 };
        var currentId = _session.Item?.Id;
        for (var index = 0; index < _session.Parts.Count; index++)
        {
            var part = _session.Parts[index];
            var selected = part.Id == currentId;
            list.Children.Add(PopoverOption(
                $"第 {index + 1} 段 · {part.Name}",
                MediaFormat.Runtime(part.RunTimeTicks),
                selected,
                () =>
                {
                    flyout.Hide();
                    if (!selected) _ = _session.SwitchToAsync(part);
                }));
        }
        return PopoverScroll(list);
    }

    /// <summary>点击底栏标题打开的节目详情 Popover：剧集竖版海报、标题、评分、简介与本季快捷切集。</summary>
    private UIElement BuildEpisodeInfoPopover(Flyout flyout)
    {
        var root = new StackPanel { Spacing = 12, Width = 368, RequestedTheme = ElementTheme.Dark };
        if (_session.Item is not { } item)
        {
            root.Children.Add(new TextBlock { Text = _session.Title, Style = VelaStyles.BodyStrong, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(_session.Subtitle)) root.Children.Add(new TextBlock { Text = _session.Subtitle, Style = VelaStyles.CaptionSecondary });
            return root;
        }
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var poster = new RemoteImage("\uE714")
        {
            Source = _session.PosterUrl(item),
            DecodePixelWidth = 220,
            Width = 78,
            Height = 114,
            CornerRadius = new CornerRadius(10)
        };
        var meta = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = _session.Title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        if (!string.IsNullOrEmpty(_session.Subtitle)) meta.Children.Add(new TextBlock { Text = _session.Subtitle, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        var facts = string.Join(" · ", new[]
        {
            item.ProductionYear?.ToString(CultureInfo.InvariantCulture),
            item.CommunityRating is > 0 and var r ? $"★ {r:F1}" : null,
            MediaFormat.Runtime(item.RunTimeTicks)
        }.Where(s => !string.IsNullOrEmpty(s)));
        if (facts.Length > 0) meta.Children.Add(new TextBlock { Text = facts, Style = VelaStyles.CaptionSecondary });
        Grid.SetColumn(meta, 1);
        header.Children.Add(poster);
        header.Children.Add(meta);
        root.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(item.Overview))
        {
            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 156,
                Content = new TextBlock { Text = item.Overview.Trim(), Style = VelaStyles.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Opacity = 0.88 }
            });
        }

        if (item.Kind == MediaItemKind.Episode && _session.Episodes.Count > 1)
        {
            var (episodes, multiSeason) = EpisodesForPopover(item);
            if (episodes.Count > 1)
            {
                var pages = EpisodePaging.Count(episodes.Count);
                var currentPage = Math.Clamp(EpisodePaging.InitialPage(episodes, item.Id), 0, Math.Max(pages - 1, 0));
                var rangeLabel = pages > 1 ? $"（{EpisodePaging.Label(episodes, currentPage)}）" : "";
                var heading = item.ParentIndexNumber is { } seasonNum && !multiSeason
                    ? $"来自 第 {seasonNum} 季{rangeLabel}"
                    : $"剧集{rangeLabel}";
                root.Children.Add(new TextBlock { Text = heading, Style = VelaStyles.BodyStrong, Margin = new Thickness(0, 2, 0, -4) });
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var subtleBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                var transparent = new SolidColorBrush(Colors.Transparent);
                Button? currentButton = null;
                foreach (var episode in episodes.Take(EpisodePaging.Range(currentPage, episodes.Count)))
                {
                    var isCurrent = episode.Id == item.Id;
                    var thumb = new RemoteImage("\uE714")
                    {
                        Source = _session.EpisodeImageUrl(episode),
                        DecodePixelWidth = 260,
                        Width = 140,
                        Height = 79,
                        CornerRadius = new CornerRadius(8)
                    };
                    var label = episode.IndexNumber is { } num ? $"{num}. {episode.Name}" : episode.Name;
                    var cardContent = new StackPanel
                    {
                        Width = 140,
                        Spacing = 4,
                        Children =
                        {
                            new Border
                            {
                                CornerRadius = new CornerRadius(8),
                                BorderThickness = new Thickness(isCurrent ? 1.5 : 0.75),
                                BorderBrush = isCurrent ? _brushAccentLight : subtleBorder,
                                Child = thumb
                            },
                            new TextBlock
                            {
                                Text = label,
                                Style = isCurrent ? VelaStyles.BodyStrong : VelaStyles.Caption,
                                Foreground = isCurrent ? _brushAccentLight : _brushWhite92,
                                MaxLines = 1,
                                TextTrimming = TextTrimming.CharacterEllipsis
                            }
                        }
                    };
                    var epButton = new Button
                    {
                        Style = VelaStyles.SubtleButton,
                        Padding = new Thickness(3),
                        CornerRadius = new CornerRadius(10),
                        Background = isCurrent ? _brushSelectedRowFill : transparent,
                        Content = cardContent
                    };
                    if (isCurrent) currentButton = epButton;
                    var target = episode;
                    epButton.Click += (_, _) =>
                    {
                        flyout.Hide();
                        if (target.Id != item.Id) _ = _session.SwitchToAsync(target);
                    };
                    strip.Children.Add(epButton);
                }
                var stripScroller = new ScrollViewer
                {
                    HorizontalScrollMode = ScrollMode.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollMode = ScrollMode.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = strip
                };
                if (currentButton is { } selectedBtn)
                {
                    selectedBtn.Loaded += (_, _) => ScrollIntoHorizontalCenter(stripScroller, strip, selectedBtn);
                }
                root.Children.Add(stripScroller);
            }
        }
        return root;
    }

    // 菜单（低频工具集合）

    /// <summary>
    /// 在线搜索字幕：选语言（最近搜索过的在前）→ 由服务器的字幕插件搜索 → 点选结果让服务器下载并直接选中。
    /// 对话框打开期间控制层保持显示。
    /// </summary>
    private async Task SearchSubtitlesAsync()
    {
        if ((Content as FrameworkElement)?.XamlRoot is not { } root) return;
        var all = PlayerPreferences.LanguageOptions.Where(option => option.Code.Length > 0).ToList();
        var recent = _preferences.RecentSubtitleSearchLanguages.Select(code => all.FirstOrDefault(option => option.Code == code)).Where(option => option.Code is not null).ToList();
        var languages = recent.Concat(all.Where(option => recent.All(known => known.Code != option.Code))).ToList();
        var initial = recent.FirstOrDefault().Code ?? (_preferences.PreferredSubtitleLanguage.Length > 0 ? _preferences.PreferredSubtitleLanguage : "chi");

        var picker = new ComboBox { ItemsSource = languages.Select(option => option.Title).ToList(), MinWidth = 160 };
        picker.SelectedIndex = Math.Max(0, languages.FindIndex(option => option.Code == initial));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, "字幕语言");
        var search = new Button { Content = "搜索", Style = VelaStyles.AccentButton };
        var status = new TextBlock { Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap };
        var results = new StackPanel { Spacing = 2 };
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = ElementTheme.Dark, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "在线搜索字幕", CloseButtonText = "关闭",
            Content = new StackPanel
            {
                Spacing = VelaTheme.SpacingS, MinWidth = 420,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { picker, search } },
                    status,
                    new ScrollViewer { Content = results, MaxHeight = 360 }
                }
            }
        };

        // 403 多为账号没有「字幕管理」权限，给出可操作的提示。
        static string Describe(ApiException error) =>
            error.StatusCode == 403 ? "服务器拒绝：当前账号没有字幕管理权限（在服务器的用户设置中开启）" : error.Message;

        async Task DownloadAsync(RemoteSubtitle subtitle)
        {
            results.IsHitTestVisible = false;
            search.IsEnabled = false;
            status.Text = $"正在下载「{subtitle.Name ?? subtitle.Id}」，等待服务器刷新字幕列表…";
            try
            {
                if (await _session.DownloadRemoteSubtitleAsync(subtitle))
                {
                    dialog.Hide();
                    _controller.ShowMessage("已加载在线字幕", seconds: 2);
                    return;
                }
                status.Text = "字幕已下载到服务器，但服务器尚未刷新完条目，请稍后重新打开播放器";
            }
            catch (ApiException error)
            {
                status.Text = $"下载失败：{Describe(error)}";
            }
            results.IsHitTestVisible = true;
            search.IsEnabled = true;
        }

        search.Click += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            search.IsEnabled = false;
            results.Children.Clear();
            status.Text = "正在搜索（字幕插件逐个查询外部站点，可能需要一些时间）…";
            try
            {
                var found = await _session.SearchRemoteSubtitlesAsync(languages[picker.SelectedIndex].Code);
                status.Text = found.Count == 0 ? "没有找到字幕" : $"找到 {found.Count} 个字幕，点选即下载";
                foreach (var subtitle in found)
                {
                    var details = string.Join(" · ", ((string?[])
                    [
                        subtitle.ProviderName, subtitle.Format?.ToUpperInvariant(), subtitle.DownloadCount is { } count ? $"下载 {count}" : null,
                        subtitle.IsHashMatch == true ? "文件匹配" : null
                    ]).Where(part => !string.IsNullOrEmpty(part)));
                    var row = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Style = VelaStyles.SubtleButton,
                        Content = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = subtitle.Name ?? subtitle.Id, TextWrapping = TextWrapping.Wrap, MaxLines = 2 },
                                new TextBlock { Text = details, Style = VelaStyles.CaptionSecondary }
                            }
                        }
                    };
                    row.Click += (_, _) => _ = DownloadAsync(subtitle);
                    results.Children.Add(row);
                }
            }
            catch (ApiException error)
            {
                status.Text = $"搜索失败：{Describe(error)}";
            }
            search.IsEnabled = true;
        };

        _controller.PinControls(true);
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _controller.PinControls(false);
        }
    }

    // （BuildQualityMenu / BuildSpeedMenu / BuildInfoMenu 已升级为锚定 Acrylic Popover）

    private void BuildMoreMenu(MenuFlyout menu)
    {
        if (_preferences.ButtonChapters && _session.Item is { Chapters.Count: > 1 } chaptered)
        {
            var chapters = new MenuFlyoutSubItem { Text = "章节" };
            var position = _controller.Engine.CurrentTime;
            for (var index = 0; index < chaptered.Chapters.Count; index++)
            {
                var chapter = chaptered.Chapters[index];
                // 当前章节：起点不晚于当前位置的最后一章。
                var isCurrent = chapter.Start <= position && (index + 1 == chaptered.Chapters.Count || chaptered.Chapters[index + 1].Start > position);
                var name = string.IsNullOrEmpty(chapter.Name) ? $"章节 {index + 1}" : chapter.Name;
                chapters.Items.Add(Choice($"{Clock(chapter.Start)}　{name}", "chapter", isCurrent, () => _controller.Seek(chapter.Start)));
            }
            menu.Items.Add(chapters);
        }
        if (_session.Item is { Kind: MediaItemKind.Episode } playing && _session.Episodes.Count > 1)
        {
            var (items, multiSeason) = EpisodesForPopover(playing);
            var pages = EpisodePaging.Count(items.Count);
            var currentPage = Math.Clamp(EpisodePaging.InitialPage(items, playing.Id), 0, Math.Max(pages - 1, 0));
            var episodes = new MenuFlyoutSubItem { Text = pages > 1 ? $"选集（{EpisodePaging.Label(items, currentPage)}）" : "选集" };
            foreach (var episode in items.Take(EpisodePaging.Range(currentPage, items.Count)))
            {
                var title = multiSeason && episode.EpisodeLabel is { } epLabel
                    ? $"{epLabel} · {episode.Name}"
                    : episode.IndexNumber is { } number ? $"{number}. {episode.Name}" : episode.Name;
                episodes.Items.Add(Choice(title, "episode", episode.Id == playing.Id, () =>
                {
                    if (episode.Id != playing.Id) _ = _session.SwitchToAsync(episode);
                }));
            }
            menu.Items.Add(episodes);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        if (_preferences.ButtonScreenshot) menu.Items.Add(Item("截图（Ctrl+Shift+S）", () => _ = CaptureAsync()));
        menu.Items.Add(Item($"画面比例：{_controller.Gravity.Title()}", () => _controller.CycleGravity()));
        if (_preferences.ButtonRotate) menu.Items.Add(Item("旋转 90°", () => _controller.RotateClockwise()));
        if (_preferences.ButtonPictureInPicture)
        {
            menu.Items.Add(Item(_boundsBeforeMini is null ? "置顶小窗（Ctrl+Alt+P）" : "退出置顶小窗（Ctrl+Alt+P）", ToggleMiniWindow));
            var inPictureInPicture = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
            menu.Items.Add(Item(inPictureInPicture ? "退出画中画（Ctrl+Alt+Shift+P）" : "画中画（Ctrl+Alt+Shift+P）", TogglePictureInPicture));
        }
        if (_controller.SupportsVr)
        {
            var vr = new MenuFlyoutSubItem { Text = "VR 转平面" };
            if (_controller.EffectiveVrLayout is { } current)
            {
                vr.Items.Add(Item(_controller.VrEnabled ? $"关闭（当前：{current.DisplayName}）" : $"开启（{current.DisplayName}）", _controller.ToggleVr));
                vr.Items.Add(new MenuFlyoutSeparator());
            }
            // 自动识别不出或识别有误时手动指定排布。
            foreach (var layout in VRLayoutParser.ManualOptions)
            {
                vr.Items.Add(Choice(layout.DisplayName, "vr-layout", _controller.VrEnabled && _controller.EffectiveVrLayout == layout, () => _controller.SelectVrLayout(layout)));
            }
            menu.Items.Add(vr);
        }
        if (_controller.Engine is IBrightnessAdjustable)
        {
            // 播放器独立亮度：只对画面做增益，不改变显示器亮度。写入偏好并立即应用。
            var brightness = new MenuFlyoutSubItem { Text = "画面亮度" };
            brightness.Items.Add(Choice("跟随显示器（不调整）", "brightness", !_preferences.IndependentBrightness, () =>
            {
                _preferences.IndependentBrightness = false;
                _session.ApplyDisplayPreferences();
            }));
            foreach (var (level, title) in ((double, string)[])[(0.3, "更暗"), (0.4, "稍暗"), (0.5, "标准"), (0.6, "稍亮"), (0.7, "更亮")])
            {
                var selected = _preferences.IndependentBrightness && Math.Abs(_preferences.PlayerBrightness - level) < 0.01;
                brightness.Items.Add(Choice(title, "brightness", selected, () =>
                {
                    _preferences.IndependentBrightness = true;
                    _preferences.PlayerBrightness = level;
                    _session.ApplyDisplayPreferences();
                }));
            }
            menu.Items.Add(brightness);
        }
        if (_controller.ZoomScale > 1) menu.Items.Add(Item("重置画面缩放", () => _controller.ResetZoom()));
        if (_session.HasServerItem && _session.MpvAvailable)
        {
            var engines = new MenuFlyoutSubItem { Text = "切换内核" };
            foreach (var kind in (PlaybackEngineKind[])[PlaybackEngineKind.Mpv, PlaybackEngineKind.System])
            {
                engines.Items.Add(Choice(
                    kind == PlaybackEngineKind.Mpv ? "mpv" : "系统", "engine", _controller.Engine.Kind == kind, () => _ = _session.RestartAsync(kind)));
            }
            menu.Items.Add(engines);
        }
    }

    private static MenuFlyoutItem Item(string text, Action click)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => click();
        return item;
    }

    private static RadioMenuFlyoutItem Choice(string text, string group, bool isChecked, Action click)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = isChecked };
        item.Click += (_, _) => click();
        return item;
    }

    // 刷新

    private void Refresh()
    {
        if (_closing) return;
        var engine = _controller.Engine;
        if (!ReferenceEquals(engine, _shownEngine))
        {
            _shownEngine = engine;
            _surfaceHost.Child = engine.Surface;
        }
        var status = engine.Status.Kind;

        if (Title != _session.Title) Title = _session.Title;
        _unlockButton.Visibility = _controller.IsLocked && _controller.ControlsVisible ? Visibility.Visible : Visibility.Collapsed;

        var showControls = _controller.ControlsVisible && !_controller.IsLocked && !_isAdjustingSubtitlePosition;
        if (showControls != _lastControlsVisible)
        {
            _lastControlsVisible = showControls;
            VelaMotion.FadeAndSlide(_controls, showControls ? 1f : 0f, durationMs: showControls ? 200 : 260);
            VelaMotion.FadeAndSlide(_bottomSection, showControls ? 1f : 0f, showControls ? 8f : 0f, showControls ? 0f : 8f, showControls ? 220 : 240);
        }
        _controls.IsHitTestVisible = showControls;
        UpdateCursor(showControls);
        UpdateRefreshCadence();
        UpdateOsd(showControls);
        UpdateScrubPreview();
        // 拖动 / 缩放累积的 VR 视角变化按刷新节拍（100 ms）交给内核：每次更新都要重新加载着色器，不宜逐事件应用。
        _controller.FlushVr();

        // 控制层隐藏时仍更新字幕、系统媒体控制和播放提示，跳过不可见控件的布局与资源查询。
        if (showControls) RefreshVisibleControls(engine, status);
        else if (_playSpinner.IsActive) _playSpinner.IsActive = false;

        RefreshOverlays(engine, status, showControls);
        _nowPlaying.Update();
        _taskbarThumbBar.Update();
    }

    private void RefreshVisibleControls(IPlaybackEngine engine, PlaybackStatusKind status)
    {
        // 底部 Vela 标题块：剧集显示「弱化剧名 + 粗体单集」，电影/本地文件显示单行粗体片名。
        var hasEpisodeSubtitle = !string.IsNullOrEmpty(_session.Subtitle);
        _seriesTitleText.Text = hasEpisodeSubtitle ? _session.Title : "";
        _seriesTitleText.Visibility = hasEpisodeSubtitle ? Visibility.Visible : Visibility.Collapsed;
        _headlineText.Text = hasEpisodeSubtitle ? _session.Subtitle! : _session.Title;

        var dynamicRange = _session.Stream is { MediaSource.VideoStream: { } video } stream
            && (stream.Method == StreamMethod.DirectPlay || !PlaybackEngineChoice.ReencodesVideo(stream.TranscodeReasons))
            ? MediaFormat.DynamicRangeLabel(video)
            : null;
        if (dynamicRange != _lastHdrBadgeKey)
        {
            _lastHdrBadgeKey = dynamicRange;
            if (!string.IsNullOrEmpty(dynamicRange))
            {
                var isDolby = dynamicRange.Contains("Dolby", StringComparison.OrdinalIgnoreCase);
                _hdrBadgeText.Text = isDolby ? "Dolby Vision" : dynamicRange;
                _hdrBadgeText.Foreground = isDolby ? _brushDolbyText : _brushWhite92;
                _hdrBadge.Background = isDolby ? _brushDolbyFill : _brushHdrFill;
                _hdrBadge.BorderBrush = isDolby ? _brushDolbyBorder : _brushHdrBorder;
                _hdrBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _hdrBadge.Visibility = Visibility.Collapsed;
            }
        }

        var logoUrl = _session.LogoUrl;
        if (logoUrl != _shownLogoUrl)
        {
            _shownLogoUrl = logoUrl;
            _topLogo.Source = logoUrl;
            _topLogo.Visibility = logoUrl is not null && !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (logoUrl is not null)
        {
            _topLogo.Visibility = !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        }

        _closeButton.Visibility = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? Visibility.Visible : Visibility.Collapsed;

        var pinned = AppWindow.Presenter is OverlappedPresenter ov && ov.IsAlwaysOnTop && _boundsBeforeMini is null;
        var pinIcon = (FontIcon)_pinButton.Content;
        var pinGlyph = pinned ? "\uE840" : "\uE718";
        if (pinIcon.Glyph != pinGlyph) pinIcon.Glyph = pinGlyph;
        var pinBrush = pinned ? _brushAccentLight : _brushWhite84;
        if (!ReferenceEquals(pinIcon.Foreground, pinBrush)) pinIcon.Foreground = pinBrush;
        _pinButton.Visibility = AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && !_compactControls ? Visibility.Visible : Visibility.Collapsed;

        var inPip = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
        var pipIcon = (FontIcon)_pipButton.Content;
        var pipGlyph = inPip ? "\uE944" : "\uE8A7";
        if (pipIcon.Glyph != pipGlyph) pipIcon.Glyph = pipGlyph;
        var pipBrush = inPip ? _brushAccentLight : _brushWhite84;
        if (!ReferenceEquals(pipIcon.Foreground, pipBrush)) pipIcon.Foreground = pipBrush;
        _pipButton.Visibility = _preferences.ButtonPictureInPicture ? Visibility.Visible : Visibility.Collapsed;

        _screenshotButton.Visibility = _preferences.ButtonScreenshot && !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        // 拖动进度时淡出顶栏、标题行与按钮行，让进度条与预览帧成为唯一视觉焦点（specs/brand-and-tokens.md §2）。
        var isScrubbing = _controller.ScrubTime is not null;
        _topRow.Opacity = _bottomHeaderRow.Opacity = _buttonsRow.Opacity = isScrubbing ? 0 : 1;
        _topRow.IsHitTestVisible = _bottomHeaderRow.IsHitTestVisible = _buttonsRow.IsHitTestVisible = !isScrubbing;
        UpdateChapterMarkers();
        UpdateSegmentMarkers();

        static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in _seekButtons) button.Visibility = Shown(_preferences.ButtonSeek);
        if (_shownSeekBackSeconds != _preferences.SeekBackwardSeconds && _seekButtons.Length >= 2)
        {
            _shownSeekBackSeconds = _preferences.SeekBackwardSeconds;
            _seekBackLabel.Text = _shownSeekBackSeconds.ToString(CultureInfo.InvariantCulture);
            var tip = $"快退 {_shownSeekBackSeconds} 秒（←）";
            ToolTipService.SetToolTip(_seekButtons[0], tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_seekButtons[0], tip);
        }
        if (_shownSeekForwardSeconds != _preferences.SeekForwardSeconds && _seekButtons.Length >= 2)
        {
            _shownSeekForwardSeconds = _preferences.SeekForwardSeconds;
            _seekForwardLabel.Text = _shownSeekForwardSeconds.ToString(CultureInfo.InvariantCulture);
            var tip = $"快进 {_shownSeekForwardSeconds} 秒（→）";
            ToolTipService.SetToolTip(_seekButtons[1], tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_seekButtons[1], tip);
        }
        // 窄窗口（小窗）里精简次要按钮，只保留播放、快退快进、静音、音轨/字幕与全屏，保证正下方传输组不挤压。
        _previousButton.Visibility = _nextButton.Visibility = Shown(_preferences.ButtonSwitchMedia && !_compactControls);
        _playButton.Visibility = Shown(_preferences.ButtonPlayPause);
        _volumeSlider.Visibility = Shown(!_compactControls);
        if (_speedButton is not null)
        {
            _speedButton.Visibility = Shown(_preferences.ButtonSpeed);
            var customRate = Math.Abs(engine.Rate - 1.0) > 0.01;
            var speedText = $"{engine.Rate:0.##}×";
            if (_speedLabel.Text != speedText) _speedLabel.Text = speedText;
            var speedWeight = customRate ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold;
            if (_speedLabel.FontWeight.Weight != speedWeight.Weight) _speedLabel.FontWeight = speedWeight;
            var speedBrush = customRate ? _brushAccentLight : _brushWhite92;
            if (!ReferenceEquals(_speedLabel.Foreground, speedBrush)) _speedLabel.Foreground = speedBrush;
        }
        _utilityPill.Visibility = Shown(_preferences.ButtonSpeed || (_preferences.ButtonScreenshot && !_compactControls));

        _infoButton.Visibility = Shown(!_compactControls);
        _qualityButton.Visibility = Shown(!_compactControls && _session.HasServerItem);
        var isQualityLimited = !_session.Quality.IsOriginal;
        var isTranscodeActive = isQualityLimited || _session.AudioTranscodeMode != AudioTranscodeMode.Auto;
        var qualityBadge = isQualityLimited ? _session.Quality.ResolutionLabel : "HQ";
        if (_qualityBadgeText.Text != qualityBadge) _qualityBadgeText.Text = qualityBadge;
        var qualityTextBrush = isTranscodeActive ? _brushAccentLight : _brushWhite92;
        var qualityBorderBrush = isTranscodeActive ? _brushAccentLight : _brushWhite84;
        if (!ReferenceEquals(_qualityBadgeText.Foreground, qualityTextBrush)) _qualityBadgeText.Foreground = qualityTextBrush;
        if (!ReferenceEquals(_qualityBadgeBorder.BorderBrush, qualityBorderBrush)) _qualityBadgeBorder.BorderBrush = qualityBorderBrush;

        _episodesButton.Visibility = Shown(!_compactControls && _session.Item is { Kind: MediaItemKind.Episode } && _session.Episodes.Count > 1);
        _chaptersButton.Visibility = Shown(!_compactControls && _preferences.ButtonChapters && _session.Item is { Chapters.Count: > 1 });
        _partsButton.Visibility = Shown(!_compactControls && _session.Parts.Count > 1);
        _aspectButton.Visibility = Shown(!_compactControls && _preferences.ButtonZoom && !_controller.VrEnabled);
        ToolTipService.SetToolTip(_aspectButton, $"画面比例：{_controller.Gravity.Title()}");

        if (_controller.VrEnabled && _controller.EffectiveVrLayout is { } activeVr)
        {
            var vrLabel = $"VR · {activeVr.DisplayName} · {_controller.VrView.OutputFov:0}°";
            if (_vrStatusText.Text != vrLabel) _vrStatusText.Text = vrLabel;
            _vrStatusPill.Visibility = Visibility.Visible;
        }
        else
        {
            _vrStatusPill.Visibility = Visibility.Collapsed;
        }

        // 同步静音图标、音轨静音指示、字幕激活态与内联音量条。
        var muted = engine.IsMuted || engine.Volume <= 0.001;
        var muteGlyph = muted
            ? "\uE74F"
            : engine.Volume < 0.35 ? "\uE993" : engine.Volume < 0.7 ? "\uE994" : "\uE767";
        var muteIcon = (FontIcon)_muteButton.Content;
        if (muteIcon.Glyph != muteGlyph) muteIcon.Glyph = muteGlyph;
        var audioIcon = (FontIcon)_audioButton.Content;
        var audioGlyph = muted ? "\uE74F" : "\uE8D6";
        if (audioIcon.Glyph != audioGlyph) audioIcon.Glyph = audioGlyph;
        var audioBrush = muted ? _brushAccentLight : _brushWhite;
        if (!ReferenceEquals(audioIcon.Foreground, audioBrush)) audioIcon.Foreground = audioBrush;
        var subtitleActive = _session.SubtitleIndex is not null || !string.IsNullOrEmpty(_session.LocalSubtitleName);
        var subIcon = (FontIcon)_subtitleButton.Content;
        var subBrush = subtitleActive ? _brushAccentLight : _brushWhite;
        if (!ReferenceEquals(subIcon.Foreground, subBrush)) subIcon.Foreground = subBrush;
        var desiredVolume = engine.IsMuted ? 0 : Math.Round(engine.Volume * 100);
        if (Math.Abs(_volumeSlider.Value - desiredVolume) >= 1)
        {
            _syncingVolume = true;
            _volumeSlider.Value = desiredVolume;
            _syncingVolume = false;
        }

        var position = _controller.ScrubTime ?? engine.PendingSeekPosition ?? engine.CurrentTime;
        _scrubber.Update(position, engine.BufferedTime, engine.Duration);
        _positionText.Text = Clock(position);
        _durationText.Text = _preferences.ProgressTimeMode == ProgressTimeMode.Remaining && engine.Duration > 0
            ? "-" + Clock(engine.Duration - position)
            : Clock(engine.Duration);

        var inlineBuffering = _session.Error is null && (_session.IsPreparing || status is PlaybackStatusKind.Loading or PlaybackStatusKind.Buffering);
        _playSpinner.IsActive = inlineBuffering;
        _playSpinner.Visibility = inlineBuffering ? Visibility.Visible : Visibility.Collapsed;
        _playIcon.Visibility = inlineBuffering ? Visibility.Collapsed : Visibility.Visible;
        _playIcon.Glyph = _controller.IsPlaying ? "\uE769" : "\uF5B0";
        _previousButton.IsEnabled = _session.PreviousItem is not null;
        _nextButton.IsEnabled = _session.NextItem is not null;
        var hasStream = _session.Stream is not null;
        // 只有一条音轨时菜单里仍有「关闭」可选；字幕面板支持导入本地字幕，始终可打开。
        _audioButton.IsEnabled = hasStream && _session.Stream!.MediaSource.AudioStreams.Count > 0;
        _subtitleButton.IsEnabled = true;
        _qualityButton.IsEnabled = hasStream;
    }

    private void RefreshOverlays(IPlaybackEngine engine, PlaybackStatusKind status, bool showControls)
    {
        Show(_subtitleBox, _subtitleText, _controller.CurrentSubtitleText());
        var targetFontSize = 26 * _preferences.SubtitleScale;
        if (Math.Abs(_lastSubtitleFontSize - targetFontSize) > 0.05)
        {
            _lastSubtitleFontSize = targetFontSize;
            _subtitleText.FontSize = targetFontSize;
        }
        // 底栏控制显示时对字幕做克制避让：扣除视频底部黑边与字幕自带边距，避免 ASS/双语字幕跳到画面中下部。
        // 处于透明拖拽调位模式时展示真实静息位置，不再叠加底栏抬升。
        var effectiveShowControls = showControls && !_isAdjustingSubtitlePosition;
        var targetSubBottom = Math.Max(8.0, (effectiveShowControls ? 104 : 36) + _preferences.SubtitleBottomOffset);
        if (Math.Abs(_lastSubtitleBottomMargin - targetSubBottom) > 0.5)
        {
            _lastSubtitleBottomMargin = targetSubBottom;
            _subtitleBox.Margin = new Thickness(0, 0, 0, targetSubBottom);
        }
        var activelyResizing = (DateTime.UtcNow - _lastSizeChangedUtc).TotalMilliseconds < ResizeSettleMs;
        if (!activelyResizing && engine is ISubtitleRendering subRenderer)
        {
            var rawOffset = _preferences.SubtitleBottomOffset;
            // 负偏移按 2x 灵敏度映射到 sub-pos（100..120），让用户可直观将偏高的 ASS 压低至黑边。
            var basePercent = rawOffset < 0 ? rawOffset / 5.0 : rawOffset / 10.0;
            var dockPercent = 0.0;
            if (effectiveShowControls && Content is FrameworkElement host && host.ActualHeight > 220)
            {
                var hostH = host.ActualHeight;
                var hostW = host.ActualWidth;
                var renderedVideoH = hostH;
                var bottomLetterboxDip = 0.0;
                if (_controller.Gravity == VideoGravity.Fit && engine.VideoSize is { Width: > 0, Height: > 0 } && hostW > 0)
                {
                    renderedVideoH = Math.Min(hostH, hostW * engine.VideoSize.Height / engine.VideoSize.Width);
                    bottomLetterboxDip = Math.Max(0, (hostH - renderedVideoH) / 2.0);
                }
                var intrusionDip = Math.Max(0, 88.0 - bottomLetterboxDip);
                var extraLiftDip = Math.Max(0, intrusionDip - 36.0);
                dockPercent = renderedVideoH > 120
                    ? Math.Clamp(extraLiftDip / renderedVideoH * 100.0, 0.0, 10.0)
                    : 0.0;
            }
            var effectivePercent = effectiveShowControls && basePercent >= 0
                ? Math.Max(basePercent, dockPercent)
                : basePercent;
            var targetStyle = (Engine: (IPlaybackEngine?)engine, Scale: _preferences.SubtitleScale, OffsetPercent: Math.Round(effectivePercent, 1));
            if (targetStyle != _lastAppliedSubStyle)
            {
                _lastAppliedSubStyle = targetStyle;
                subRenderer.SetSubtitleStyle(targetStyle.Scale, targetStyle.OffsetPercent);
            }
        }
        if (_isAdjustingSubtitlePosition) UpdateSubtitleAdjustVisual();
        Show(_hudBox, _hudText, HudText(_controller.Hud));
        // 底部小窗预览卡已带时间码与偏移量胶囊，避免顶部重复弹出第二份相同时间码；无预览卡或全屏预览时保留顶部提示。
        var previewCardShowsTime = _previewBox.Visibility == Visibility.Visible && _previewMetaPanel.Visibility == Visibility.Visible;
        var scrubDisplay = engine.IsPrebufferingSeek && engine.PendingSeekPosition is { } prebufTarget
            ? $"预缓冲 {Clock(prebufTarget)} · {Math.Round(engine.SeekPrebufferProgress * 100):0}%"
            : previewCardShowsTime
                ? null
                : _controller.ScrubTime is { } scrub
                    ? $"{Clock(scrub)}  {(scrub >= _controller.ScrubOrigin ? "+" : "−")}{Clock(Math.Abs(scrub - _controller.ScrubOrigin))}"
                    : _hoverPreviewTime is { } hover ? Clock(hover) : null;
        Show((Border)_scrubText.Parent, _scrubText, scrubDisplay);

        var segment = _controller.ActiveSkippableSegment;
        _skipButton.Visibility = segment?.End is not null && _controller.UpNext is null ? Visibility.Visible : Visibility.Collapsed;
        if (segment is not null) _skipButtonText.Text = segment.Kind == PlaybackSegmentKind.Intro ? "跳过片头" : "跳过";

        if (_controller.UpNext is { } upNext)
        {
            _upNextHeading.Text = upNext.Countdown is { } seconds ? $"{upNext.Heading} · {seconds} 秒后播放" : upNext.Heading;
            _upNextTitle.Text = string.Join(" · ", new[] { upNext.Subtitle, upNext.Title }.Where(text => !string.IsNullOrEmpty(text)));
            _upNextCard.Visibility = Visibility.Visible;
        }
        else
        {
            _upNextCard.Visibility = Visibility.Collapsed;
        }

        var error = _session.Error;
        _errorCard.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (error is not null) _errorText.Text = error;
        _loading.IsActive = error is null && (_session.IsPreparing || status is PlaybackStatusKind.Loading or PlaybackStatusKind.Buffering);
    }

    /// <summary>控制层隐藏且指针停在画面上时隐藏指针；控制层显示、指针离开或窗口关闭时恢复。</summary>
    private void UpdateCursor(bool controlsVisible)
    {
        var hide = _pointerInside && !controlsVisible && !_closing;
        if (hide == _cursorHidden) return;
        _cursorHidden = hide;
        ShowCursor(!hide);
    }

    /// <summary>
    /// 拖动进度条期间显示预览帧。小窗模式：240 DIP 宽，水平跟随拖动位置、贴在进度条上方；
    /// 全屏模式：铺满画面（在控制层之下）。拖动结束、没有预览源或偏好为关闭时隐藏。
    /// </summary>
    private void UpdateScrubPreview()
    {
        var preview = _session.Preview;
        var activeTime = _controller.ScrubTime ?? _hoverPreviewTime;
        if (activeTime is not { } scrub || _preferences.ScrubPreview == ScrubPreviewMode.Off)
        {
            // 拖动 / 悬停结束：清掉当前帧与位图引用（磁盘缓存保留，下次拖回同一位置直接命中）。
            if (_previewBox.Visibility == Visibility.Visible || preview.ImagePath is not null) preview.Clear();
            if (_shownPreviewPath is not null)
            {
                _shownPreviewPath = null;
                _previewImage.Source = null;
            }
            _previewBox.Visibility = Visibility.Collapsed;
            return;
        }
        if (preview.ImagePath is not { } path || Content is not FrameworkElement root)
        {
            _previewBox.Visibility = Visibility.Collapsed;
            return;
        }
        if (path != _shownPreviewPath)
        {
            _shownPreviewPath = path;
            _previewImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path));
        }

        var chapterTitle = ChapterNameAt(scrub);
        _previewTimeText.Text = Clock(scrub);
        var isDraggingScrub = _controller.ScrubTime is not null;
        var delta = isDraggingScrub ? scrub - _controller.ScrubOrigin : 0;
        if (isDraggingScrub && Math.Abs(delta) >= 1)
        {
            _previewDeltaText.Text = (delta >= 0 ? "+" : "-") + Clock(Math.Abs(delta));
            _previewDeltaPill.Visibility = Visibility.Visible;
        }
        else
        {
            _previewDeltaPill.Visibility = Visibility.Collapsed;
        }
        _previewChapterText.Text = chapterTitle ?? "";
        _previewChapterText.MaxWidth = 228;
        _previewChapterText.Visibility = string.IsNullOrEmpty(chapterTitle) ? Visibility.Collapsed : Visibility.Visible;

        // 仅在真正拖动进度条且选择了全屏预览时全屏铺开；普通悬停始终使用精巧悬浮小窗避免打断观看。
        if (isDraggingScrub && _preferences.ScrubPreview == ScrubPreviewMode.Fullscreen)
        {
            _previewMetaPanel.Visibility = Visibility.Collapsed;
            _previewBox.HorizontalAlignment = HorizontalAlignment.Stretch;
            _previewBox.VerticalAlignment = VerticalAlignment.Stretch;
            _previewBox.Margin = new Thickness(0);
            _previewImage.Width = double.NaN;
        }
        else if (_scrubber.IsLoaded && _scrubber.ActualWidth > 0)
        {
            _previewMetaPanel.Visibility = Visibility.Visible;
            const double width = 240;
            // 拖动时标题行已淡出，预览卡贴近进度条；悬停时越过标题行，避免遮挡文字。
            var gap = isDraggingScrub ? 14.0 : 44.0;
            // 进度条在窗口内的位置：预览框的中线对准拖动位置，并留在窗口两侧 8 DIP 以内。
            var bar = _scrubber.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, _scrubber.ActualWidth, _scrubber.ActualHeight));
            var fraction = _scrubber.Maximum > 0 ? Math.Clamp(scrub / _scrubber.Maximum, 0, 1) : 0;
            var left = Math.Clamp(bar.X + bar.Width * fraction - width / 2, 8, Math.Max(8, root.ActualWidth - width - 8));
            _previewBox.HorizontalAlignment = HorizontalAlignment.Left;
            _previewBox.VerticalAlignment = VerticalAlignment.Bottom;
            _previewBox.Margin = new Thickness(left, 0, 0, Math.Max(0, root.ActualHeight - bar.Y) + gap);
            _previewImage.Width = width;
        }
        else
        {
            _previewBox.Visibility = Visibility.Collapsed;
            return;
        }
        _previewBox.Visibility = Visibility.Visible;
    }

    /// <summary>同步章节起点到自绘进度条的分段缺口。</summary>
    private void UpdateChapterMarkers()
    {
        var chapters = _session.Item?.Chapters;
        var key = $"{_session.Item?.Id}|{chapters?.Count ?? 0}";
        if (key == _chapterMarkersKey) return;
        _chapterMarkersKey = key;
        _scrubber.SetChapters(chapters is { Count: > 1 } ? [.. chapters.Select(c => c.Start)] : []);
    }

    /// <summary>同步片头 / 片尾区段起止点到自绘进度条的亮白标记点。</summary>
    private void UpdateSegmentMarkers()
    {
        var segments = _controller.Segments;
        var key = segments.Count == 0
            ? ""
            : string.Join('|', segments.Select(s => $"{s.Start:F1}:{s.End?.ToString("F1", CultureInfo.InvariantCulture) ?? ""}"));
        if (key == _segmentMarkersKey) return;
        _segmentMarkersKey = key;
        if (segments.Count == 0)
        {
            _scrubber.SetSegmentMarkers([]);
            return;
        }
        var points = new List<double>(segments.Count * 2);
        foreach (var seg in segments)
        {
            if (seg.Start > 0) points.Add(seg.Start);
            if (seg.End is { } end && end > 0) points.Add(end);
        }
        _scrubber.SetSegmentMarkers(points);
    }

    /// <summary>窗口失活且控制层隐藏时降频到 500 ms，激活或显示控制层时恢复 100 ms。</summary>
    private void UpdateRefreshCadence()
    {
        var desired = !_windowActive && !_controller.ControlsVisible && _controller.SubtitleTrack is null
            ? TimeSpan.FromMilliseconds(500)
            : TimeSpan.FromMilliseconds(100);
        if (_refreshTimer.Interval != desired) _refreshTimer.Interval = desired;
    }

    /// <summary>每秒更新一次 OSD 文字；位置在标题栏下方，控制层显示与否都不被标题栏遮住。</summary>
    private void UpdateOsd(bool controlsVisible)
    {
        if (!_preferences.OsdHasContent)
        {
            _osdBox.Visibility = Visibility.Collapsed;
            return;
        }
        var now = DateTime.Now;
        if ((now - _osdUpdatedAt).TotalSeconds < 1 && _osdBox.Visibility == Visibility.Visible) return;
        _osdUpdatedAt = now;
        _osdText.Text = string.Join('\n', _osd.Lines(_preferences, _controller.Engine, now, Clock));
        // 字号取系统字体阶梯的 Caption / Body / BodyLarge。
        _osdText.FontSize = _preferences.OsdTextSize switch { OsdTextSize.Small => 12, OsdTextSize.Large => 16, _ => 14 };
        _osdBox.Background = _preferences.OsdTextBackground ? _brushOsdBackground : null;
        _osdBox.Margin = new Thickness(_preferences.OsdHugEdges ? 4 : 16, TopRowHeight + 8, 0, 0);
        _osdBox.Visibility = Visibility.Visible;
    }

    private static void Show(Border box, TextBlock label, string? text)
    {
        box.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrEmpty(text) && label.Text != text) label.Text = text;
    }

    private static string? HudText(PlayerHud? hud) => hud switch
    {
        PlayerHud.Volume { Muted: true } => "静音",
        PlayerHud.Volume volume => $"音量 {volume.Level * 100:0}%",
        PlayerHud.Brightness brightness => $"亮度 {brightness.Level * 100:0}%",
        PlayerHud.Speed speed => $"{speed.Rate:0.##}×",
        PlayerHud.Skip skip => $"{(skip.Seconds >= 0 ? "+" : "−")}{Math.Abs(skip.Seconds):0} 秒",
        PlayerHud.Message message => message.Text,
        _ => null
    };

    private static string Clock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    // 输入

    /// <summary>
    /// 右键单击 / 双击。右键没有系统的双击事件：配置了双击动作时，<see cref="ClickDelay"/> 内的第二下视为双击，
    /// 第一下的单击动作等这段时间过后才执行（与左键的处理一致）。
    /// </summary>
    private void OnRightTapped()
    {
        if (_controller.IsLocked) return;
        var doubleAction = _preferences.RightDoubleClickAction;
        if (doubleAction == MouseClickAction.None)
        {
            PerformClick(_preferences.RightClickAction);
            return;
        }
        _clickTimer.Stop();
        if (_pendingRightClick)
        {
            _pendingRightClick = false;
            _pendingClick = null;
            PerformClick(doubleAction);
            return;
        }
        _pendingRightClick = true;
        _pendingClick = () =>
        {
            _pendingRightClick = false;
            PerformClick(_preferences.RightClickAction);
        };
        _clickTimer.Start();
    }

    private void OnTapped(object sender, TappedRoutedEventArgs args)
    {
        if (_suppressNextTap)
        {
            _suppressNextTap = false;
            return;
        }
        if (_controller.IsLocked)
        {
            _controller.TouchControls();
            return;
        }
        // 左键介入后，之前那一下右键不再参与双击判定。
        _pendingRightClick = false;
        Action single;
        bool hasDouble;
        if (args.PointerDeviceType == PointerDeviceType.Touch && _preferences.TouchGestures)
        {
            var zone = Zone(args.GetPosition((UIElement)sender).X, ((FrameworkElement)sender).ActualWidth);
            var action = zone == TapZone.Center ? _preferences.SingleTapCenter : _preferences.SingleTapSides;
            single = () => _controller.Perform(action, zone);
            hasDouble = (zone == TapZone.Center ? _preferences.DoubleTapCenter : _preferences.DoubleTapSides) != PlayerTapAction.None;
        }
        else if (args.PointerDeviceType == PointerDeviceType.Touch)
        {
            single = _controller.ToggleControls;
            hasDouble = false;
        }
        else
        {
            single = () => PerformClick(_preferences.LeftClickAction);
            hasDouble = _preferences.LeftDoubleClickAction != MouseClickAction.None;
        }
        if (!hasDouble)
        {
            single();
            return;
        }
        // 可能是双击的第一下：稍等再执行，双击到来时取消。
        _pendingClick = single;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (_controller.IsLocked) return;
        _clickTimer.Stop();
        _pendingClick = null;
        if (args.PointerDeviceType == PointerDeviceType.Touch)
        {
            if (!_preferences.TouchGestures) return;
            var zone = Zone(args.GetPosition((UIElement)sender).X, ((FrameworkElement)sender).ActualWidth);
            _controller.Perform(zone == TapZone.Center ? _preferences.DoubleTapCenter : _preferences.DoubleTapSides, zone);
            return;
        }
        PerformClick(_preferences.LeftDoubleClickAction);
    }

    private static TapZone Zone(double x, double width) => PlayerGestureModel.TapZone(x, width, isLandscape: true);

    private void PerformClick(MouseClickAction action)
    {
        switch (action)
        {
            case MouseClickAction.PlayPause:
                _controller.TogglePlayPause();
                break;
            case MouseClickAction.FullScreen:
                ToggleFullScreen();
                break;
            case MouseClickAction.ToggleControls:
                _controller.ToggleControls();
                break;
        }
    }

    /// <summary>滚轮 / 触控板：VR 模式下直接滚轮缩放视野（Shift+滚轮仍可快进/快退）；普通模式下快进或快退。</summary>
    private void OnWheel(object sender, PointerRoutedEventArgs args)
    {
        if (_controller.IsLocked) return;
        var properties = args.GetCurrentPoint(null).Properties;
        if (_controller.VrEnabled && !args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            // VR 转平面：滚轮直接缩放视场角，向上放大；每格 8%，同时给出轻量 HUD 反馈。
            _controller.ZoomVr(properties.MouseWheelDelta > 0 ? 1.08 : 1 / 1.08, showHud: true);
            FlushVrThrottled();
            args.Handled = true;
            return;
        }
        // 精确触控板的增量不是 120 的整数倍，按位移累计；鼠标滚轮每格一步。
        var isWheelNotch = properties.MouseWheelDelta % (int)ScrollSeekAccumulator.WheelNotch == 0;
        var steps = _scroll.Add(properties.MouseWheelDelta, isWheelNotch ? ScrollSeekAccumulator.WheelNotch : ScrollSeekAccumulator.TouchpadStep);
        for (var count = Math.Abs(steps); count > 0; count--)
        {
            if (steps > 0) _controller.SkipForward();
            else _controller.SkipBackward();
        }
        args.Handled = true;
    }

    // 触屏手势（横滑进度、左亮右音、中间切集、捏合缩放）

    private void OnTouchManipulationStarted(object sender, ManipulationStartedRoutedEventArgs args)
    {
        if (args.PointerDeviceType != PointerDeviceType.Touch || !_preferences.TouchGestures || _controller.IsLocked || _controller.VrEnabled) return;
        _touchPanKind = null;
        _touchStartX = args.Position.X;
        _touchSwitchConsumed = false;
    }

    private void OnTouchManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs args)
    {
        if (args.PointerDeviceType != PointerDeviceType.Touch || !_preferences.TouchGestures || _controller.IsLocked || _controller.VrEnabled) return;
        var host = (FrameworkElement)sender;
        if (Math.Abs(args.Delta.Scale - 1) > 0.005)
        {
            if (_preferences.PinchToZoom) _controller.Zoom(args.Delta.Scale);
            else if (Math.Abs(args.Cumulative.Scale - 1) >= PlayerGestureModel.PinchToggleThreshold && !_touchSwitchConsumed)
            {
                _touchSwitchConsumed = true;
                _controller.CycleGravity();
            }
            return;
        }

        if (_touchPanKind is null)
        {
            _touchPanKind = PlayerGestureModel.PanKind(
                args.Cumulative.Translation.X, args.Cumulative.Translation.Y, _touchStartX, host.ActualWidth, _preferences.EnableSwipeSwitchMedia);
            if (_touchPanKind == PanKind.Seek && _preferences.EnableSwipeSeek) _controller.BeginScrub();
            else if (_touchPanKind == PanKind.Volume) _touchStartLevel = _controller.Engine.Volume;
            else if (_touchPanKind == PanKind.Brightness) _touchStartLevel = _preferences.PlayerBrightness;
        }

        switch (_touchPanKind)
        {
            case PanKind.Seek when _preferences.EnableSwipeSeek:
                _controller.UpdateScrubOffset(PlayerGestureModel.SeekOffset(args.Cumulative.Translation.X, host.ActualWidth, _controller.Engine.Duration));
                break;
            case PanKind.Volume when _preferences.EnableVolumeSwipe:
                var volume = Math.Clamp(_touchStartLevel + PlayerGestureModel.LevelDelta(args.Cumulative.Translation.Y, host.ActualHeight), 0, 1);
                _controller.Engine.SetVolume(volume);
                if (volume > 0 && _controller.Engine.IsMuted) _controller.Engine.SetMuted(false);
                _controller.ShowLevel(new PlayerHud.Volume(volume, _controller.Engine.IsMuted));
                break;
            case PanKind.Brightness when _preferences.EnableBrightnessSwipe && _controller.Engine is IBrightnessAdjustable:
                var brightness = Math.Clamp(_touchStartLevel + PlayerGestureModel.LevelDelta(args.Cumulative.Translation.Y, host.ActualHeight), 0, 1);
                _preferences.IndependentBrightness = true;
                _preferences.PlayerBrightness = brightness;
                _session.ApplyDisplayPreferences();
                _controller.ShowLevel(new PlayerHud.Brightness(brightness));
                break;
            case PanKind.SwitchMedia when _preferences.EnableSwipeSwitchMedia && !_touchSwitchConsumed
                && Math.Abs(args.Cumulative.Translation.Y) >= PlayerGestureModel.SwitchMediaDistance:
                _touchSwitchConsumed = true;
                _ = args.Cumulative.Translation.Y < 0 ? _session.PlayNextAsync() : _session.PlayPreviousAsync();
                break;
        }
    }

    private void OnTouchManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs args)
    {
        if (_touchPanKind == PanKind.Seek) _controller.EndScrub();
        else if (_touchPanKind is PanKind.Volume or PanKind.Brightness) _controller.ClearHud();
        _touchPanKind = null;
    }

    /// <summary>记录普通窗口位置尺寸，并在置顶小窗模式下自动贴角吸附与保持 16:9 宽高比。</summary>
    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_closing || _adjustingMiniBounds) return;
        if (_boundsBeforeMini is null)
        {
            if ((args.DidPositionChange || args.DidSizeChange)
                && sender.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Restored)
            {
                _lastNormalBounds = new Windows.Graphics.RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
            }
            return;
        }
        if (!args.DidPositionChange && !args.DidSizeChange) return;
        var area = DisplayArea.GetFromWindowId(sender.Id, DisplayAreaFallback.Nearest).WorkArea;
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
        var margin = (int)(MiniMargin * scale);
        var snap = (int)(28 * scale);

        var x = sender.Position.X;
        var y = sender.Position.Y;
        var w = sender.Size.Width;
        var h = sender.Size.Height;

        if (args.DidSizeChange && w > 0)
        {
            var expectedH = (int)Math.Round(w * 9.0 / 16.0);
            if (Math.Abs(expectedH - h) > 6) h = expectedH;
        }
        if (args.DidPositionChange)
        {
            if (Math.Abs(x - (area.X + margin)) <= snap) x = area.X + margin;
            else if (Math.Abs((x + w) - (area.X + area.Width - margin)) <= snap) x = area.X + area.Width - margin - w;
            if (Math.Abs(y - (area.Y + margin)) <= snap) y = area.Y + margin;
            else if (Math.Abs((y + h) - (area.Y + area.Height - margin)) <= snap) y = area.Y + area.Height - margin - h;
        }
        if (x == sender.Position.X && y == sender.Position.Y && w == sender.Size.Width && h == sender.Size.Height) return;
        _adjustingMiniBounds = true;
        try { sender.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h)); }
        finally { _adjustingMiniBounds = false; }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_closing) return;
        // 菜单或对话框打开时按键归它们（Esc 关菜单、空格 / 方向键选项）；这里是隧道事件，不让开就会先被播放器处理，
        // 例如 Esc 在关菜单的同时关掉播放器。悬停提示也是弹出层，不算在内。
        if ((Content as FrameworkElement)?.XamlRoot is { } root
            && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is not ToolTip))
        {
            return;
        }
        var control = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var handled = true;
        switch (args.Key)
        {
            case VirtualKey.P when control && IsDown(VirtualKey.Menu) && !args.KeyStatus.WasKeyDown:
                if (shift) TogglePictureInPicture();
                else ToggleMiniWindow();
                break;
            case VirtualKey.T when control && IsDown(VirtualKey.Menu) && !args.KeyStatus.WasKeyDown:
                ToggleAlwaysOnTop();
                break;
            case VirtualKey.Left or VirtualKey.Right when control:
                if (!args.KeyStatus.WasKeyDown) _ = args.Key == VirtualKey.Left ? _session.PlayPreviousAsync() : _session.PlayNextAsync();
                break;
            case VirtualKey.Left or VirtualKey.Right:
                var direction = args.Key == VirtualKey.Left ? -1 : 1;
                if (_arrowDown is not { } down || down.Direction != direction)
                {
                    _arrowDown = (DateTime.UtcNow, direction);
                }
                else if (!_arrowHolding && DateTime.UtcNow - down.At >= HoldThreshold)
                {
                    _arrowHolding = true;
                    _controller.BeginHoldSpeed(direction < 0 ? _preferences.KeyHoldLeftSpeed : _preferences.KeyHoldRightSpeed);
                }
                break;
            case VirtualKey.Space when !args.KeyStatus.WasKeyDown:
                _controller.TogglePlayPause();
                break;
            case VirtualKey.Up:
                _controller.AdjustVolume(VolumeStep);
                break;
            case VirtualKey.Down:
                _controller.AdjustVolume(-VolumeStep);
                break;
            case VirtualKey.M:
                _controller.ToggleMute();
                break;
            case VirtualKey.F or VirtualKey.F11 when !args.KeyStatus.WasKeyDown:
                ToggleFullScreen();
                break;
            case VirtualKey.Escape:
                if (_isAdjustingSubtitlePosition)
                {
                    ExitSubtitlePositionAdjustMode();
                    break;
                }
                if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
                else Close();
                break;
            case VirtualKey.S when control && shift:
                _ = CaptureAsync();
                break;
            // VR 转平面键盘控制：WASD / IJKL 旋转视角，=/- 缩放视野，R 重置视角。
            case VirtualKey.W or VirtualKey.I when _controller.VrEnabled && !control:
                _controller.RotateVr(0, 6);
                FlushVrThrottled();
                break;
            case VirtualKey.S or VirtualKey.K when _controller.VrEnabled && !control:
                _controller.RotateVr(0, -6);
                FlushVrThrottled();
                break;
            case VirtualKey.A or VirtualKey.J when _controller.VrEnabled && !control:
                _controller.RotateVr(-8, 0);
                FlushVrThrottled();
                break;
            case VirtualKey.D or VirtualKey.L when _controller.VrEnabled && !control:
                _controller.RotateVr(8, 0);
                FlushVrThrottled();
                break;
            case (VirtualKey)187 or VirtualKey.Add when _controller.VrEnabled && !control:
                _controller.ZoomVr(1.08, showHud: true);
                FlushVrThrottled();
                break;
            case (VirtualKey)189 or VirtualKey.Subtract when _controller.VrEnabled && !control:
                _controller.ZoomVr(1 / 1.08, showHud: true);
                FlushVrThrottled();
                break;
            case VirtualKey.R when _controller.VrEnabled && !control && !args.KeyStatus.WasKeyDown:
                _controller.ResetVrView();
                break;
            // Z / X 微调字幕延迟（±0.1s；按住 Shift 为 ±0.5s）。
            case VirtualKey.Z when !control:
                AdjustSubtitleDelay(shift ? -0.5 : -0.1);
                break;
            case VirtualKey.X when !control:
                AdjustSubtitleDelay(shift ? 0.5 : 0.1);
                break;
            // ] 加快、[ 减慢、\ 恢复正常速度。
            case (VirtualKey)221:
                _controller.StepRate(1);
                break;
            case (VirtualKey)219:
                _controller.StepRate(-1);
                break;
            case (VirtualKey)220:
                _controller.SetRate(1);
                break;
            case >= VirtualKey.Number0 and <= VirtualKey.Number9 when _preferences.DigitKeysSetSpeed && !control:
                if (PlayerPreferences.DigitKeySpeed(args.Key - VirtualKey.Number0) is { } rate) _controller.SetRate(rate);
                break;
            default:
                handled = false;
                break;
        }
        args.Handled = handled;
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Left or VirtualKey.Right) || _arrowDown is not { } down) return;
        _arrowDown = null;
        if (_arrowHolding)
        {
            _arrowHolding = false;
            _controller.EndHoldSpeed();
        }
        else if (down.Direction < 0)
        {
            _controller.SkipBackward();
        }
        else
        {
            _controller.SkipForward();
        }
        args.Handled = true;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>
    /// 置顶小窗（Ctrl+Alt+P）：窗口缩到屏幕右下角并保持在其他窗口之上；再次调用恢复原来的位置与大小。
    /// 小窗仍是普通窗口，可拖动、可调整大小。全屏或系统画中画状态下先回到窗口。
    /// </summary>
    private void ToggleMiniWindow()
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
        else if (AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped) AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;

        if (_boundsBeforeMini is { } previous)
        {
            _boundsBeforeMini = null;
            presenter.IsAlwaysOnTop = false;
            presenter.PreferredMinimumWidth = 480;
            presenter.PreferredMinimumHeight = 300;
            AppWindow.MoveAndResize(previous);
            if (_maximizedBeforeMini) presenter.Maximize();
            _controller.ShowMessage("已退出小窗", seconds: 1.5);
            return;
        }
        _maximizedBeforeMini = presenter.State == OverlappedPresenterState.Maximized;
        if (_maximizedBeforeMini) presenter.Restore();
        _boundsBeforeMini = new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
        var (width, height, margin) = ((int)(MiniWidth * scale), (int)(MiniHeight * scale), (int)(MiniMargin * scale));
        // 小窗小于平时的最小尺寸，先放宽限制。
        presenter.PreferredMinimumWidth = MiniWidth / 2;
        presenter.PreferredMinimumHeight = MiniHeight / 2;
        presenter.IsAlwaysOnTop = true;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - width - margin, area.Y + area.Height - height - margin, width, height));
        _controller.ShowMessage("置顶小窗：再按 Ctrl+Alt+P 恢复", seconds: 2);
    }

    /// <summary>系统画中画（Ctrl+Alt+Shift+P）：切到系统的紧凑置顶窗口（CompactOverlay），再次调用回到普通窗口。</summary>
    private void TogglePictureInPicture()
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            return;
        }
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
        // 从置顶小窗进入时先恢复成普通窗口：退出画中画后回到原来的位置与大小，而不是停在小窗状态。
        if (_boundsBeforeMini is not null) ToggleMiniWindow();
        AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
    }

    private void ToggleFullScreen()
    {
        var fullScreen = AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        ((FontIcon)_fullScreenButton.Content).Glyph = fullScreen ? "" : "";
    }

    private string? ChapterNameAt(double time)
    {
        var chapters = _session.Item?.Chapters;
        if (chapters is not { Count: > 0 }) return null;
        var target = time + 0.5;
        int lo = 0, hi = chapters.Count - 1, matched = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (chapters[mid].Start <= target) { matched = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return matched >= 0 && !string.IsNullOrWhiteSpace(chapters[matched].Name) ? chapters[matched].Name!.Trim() : null;
    }

    private bool TryGetSubtitleDelayAccess(out (Func<double> Get, Action<double> Set) access)
    {
        if (_controller.Engine is ISubtitleRendering renderer)
        {
            access = (() => renderer.SubtitleDelay, value => renderer.SubtitleDelay = value);
            return true;
        }
        if (_controller.SubtitleTrack is { } track)
        {
            access = (() => track.Delay, value => track.Delay = value);
            return true;
        }
        access = default;
        return false;
    }

    private void AdjustSubtitleDelay(double delta)
    {
        if (!TryGetSubtitleDelayAccess(out var access)) return;
        var next = Math.Round(access.Get() + delta, 2);
        if (Math.Abs(next) < 0.005) next = 0;
        access.Set(next);
        _controller.ShowMessage($"字幕延迟：{FormatSubtitleDelay(next)}", seconds: 1.5);
    }

    private static string FormatSubtitleDelay(double seconds) =>
        Math.Abs(seconds) < 0.005 ? "0 秒" : $"{seconds:+0.0#;-0.0#;0} 秒";

    private void ToggleAlwaysOnTop()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || _boundsBeforeMini is not null) return;
        presenter.IsAlwaysOnTop = !presenter.IsAlwaysOnTop;
        _controller.ShowMessage(presenter.IsAlwaysOnTop ? "窗口已置顶（Ctrl+Alt+T）" : "已取消窗口置顶", seconds: 1.5);
    }

    private async Task PickLocalSubtitleAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in new[] { ".srt", ".ass", ".ssa", ".vtt" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        _controller.PinControls(true);
        try
        {
            var file = await picker.PickSingleFileAsync();
            if (file is not null) await _session.LoadLocalSubtitleAsync(file.Path);
        }
        finally
        {
            _controller.PinControls(false);
        }
    }

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".flv", ".wmv", ".m4v" };

    private void OnPlayerDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        args.DragUIOverride.Caption = "加载本地字幕或播放视频";
    }

    private async void OnPlayerDrop(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        var items = await args.DataView.GetStorageItemsAsync();
        foreach (var storage in items.OfType<Windows.Storage.StorageFile>())
        {
            var ext = Path.GetExtension(storage.Path);
            if (SubtitleExtensions.Contains(ext))
            {
                await _session.LoadLocalSubtitleAsync(storage.Path);
                return;
            }
            if (VideoExtensions.Contains(ext))
            {
                await _session.PlayLocalFileAsync(storage.Path);
                return;
            }
        }
    }

    private async Task CaptureAsync()
    {
        string? explicitPath = null;
        if (!_preferences.ScreenshotSavesToPhotos)
        {
            var isPng = _preferences.ScreenshotFormat == ScreenshotFormat.Png;
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(_session.DefaultScreenshotFileName())
            };
            picker.FileTypeChoices.Add(isPng ? "PNG 图像" : "JPEG 图像", [isPng ? ".png" : ".jpg"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            _controller.PinControls(true);
            try
            {
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                explicitPath = file.Path;
            }
            finally
            {
                _controller.PinControls(false);
            }
        }
        var path = await _session.CaptureScreenshotAsync(explicitPath);
        _controller.ShowMessage(path is null ? "当前内核或画面无法截图" : $"截图已保存到 {path}", seconds: 2.5);
    }

    private static string FormatSubtitleOffset(double offset)
    {
        var rounded = (int)Math.Round(offset);
        if (rounded == 0) return "默认";
        return rounded > 0 ? $"+{rounded}" : $"{rounded}";
    }

    /// <summary>构建透明可拖拽字幕调位浮层：仅负责交互定位，拖动时实时驱动底层 mpv / 文本字幕位置。</summary>
    private void InitializeSubtitleAdjustOverlay()
    {
        _subtitleAdjustOverlay.PointerPressed += (_, args) =>
        {
            // 点击手柄外空白区域即退出调位模式。
            if (!_isDraggingSubtitleHandle)
            {
                ExitSubtitlePositionAdjustMode();
                args.Handled = true;
            }
        };
        _subtitleAdjustOverlay.PointerWheelChanged += (_, args) =>
        {
            var delta = args.GetCurrentPoint(_subtitleAdjustOverlay).Properties.MouseWheelDelta;
            if (delta == 0) return;
            _preferences.SubtitleBottomOffset = Math.Clamp(Math.Round(_preferences.SubtitleBottomOffset + (delta > 0 ? 4 : -4)), -100, 200);
            ApplyLiveSubtitlePosition();
            args.Handled = true;
        };

        var guideLine = new Border
        {
            Height = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        };

        _subtitleAdjustLabel = new TextBlock
        {
            Text = "上下拖动调整字幕位置 · 默认",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_subtitleAdjustLabel, FontNumeralAlignment.Tabular);

        var resetButton = new Button
        {
            Content = "重置",
            Style = VelaStyles.SubtleButton,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(999)
        };
        resetButton.Click += (_, _) =>
        {
            _preferences.SubtitleBottomOffset = 0;
            ApplyLiveSubtitlePosition();
        };

        var doneButton = new Button
        {
            Content = "完成",
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(999)
        };
        doneButton.Click += (_, _) => ExitSubtitlePositionAdjustMode();

        var handleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE7C2", FontSize = 14, Foreground = _brushAccentLight },
                _subtitleAdjustLabel,
                resetButton,
                doneButton
            }
        };

        _subtitleAdjustHandle = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB8, 0x10, 0x13, 0x18)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 8, 10, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = handleRow
        };

        _subtitleAdjustHandle.PointerPressed += (_, args) =>
        {
            // 点在按钮上时不抢占按钮点击。
            if (IsInsideButton(args.OriginalSource as DependencyObject, _subtitleAdjustHandle)) return;
            _isDraggingSubtitleHandle = true;
            _subtitleDragStartY = args.GetCurrentPoint(_subtitleAdjustOverlay).Position.Y;
            _subtitleDragStartOffset = _preferences.SubtitleBottomOffset;
            _subtitleAdjustHandle.CapturePointer(args.Pointer);
            args.Handled = true;
        };
        _subtitleAdjustHandle.PointerMoved += (_, args) =>
        {
            if (!_isDraggingSubtitleHandle) return;
            var currentY = args.GetCurrentPoint(_subtitleAdjustOverlay).Position.Y;
            var deltaUp = _subtitleDragStartY - currentY;
            var next = Math.Clamp(Math.Round(_subtitleDragStartOffset + deltaUp), -100, 200);
            if (Math.Abs(_preferences.SubtitleBottomOffset - next) >= 0.5)
            {
                _preferences.SubtitleBottomOffset = next;
                ApplyLiveSubtitlePosition();
            }
            args.Handled = true;
        };
        void EndDrag(PointerRoutedEventArgs args)
        {
            if (!_isDraggingSubtitleHandle) return;
            _isDraggingSubtitleHandle = false;
            _subtitleAdjustHandle.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }
        _subtitleAdjustHandle.PointerReleased += (_, args) => EndDrag(args);
        _subtitleAdjustHandle.PointerCanceled += (_, args) => EndDrag(args);
        _subtitleAdjustHandle.PointerCaptureLost += (_, _) => _isDraggingSubtitleHandle = false;

        var trackContainer = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { guideLine, _subtitleAdjustHandle }
        };
        _subtitleAdjustOverlay.Children.Add(trackContainer);
    }

    private static bool IsInsideButton(DependencyObject? node, DependencyObject stopAt)
    {
        var current = node;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Button) return true;
            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void EnterSubtitlePositionAdjustMode()
    {
        _isAdjustingSubtitlePosition = true;
        _isDraggingSubtitleHandle = false;
        _subtitleAdjustOverlay.Visibility = Visibility.Visible;
        UpdateSubtitleAdjustVisual();
        ApplyLiveSubtitlePosition();
    }

    private void ExitSubtitlePositionAdjustMode()
    {
        if (!_isAdjustingSubtitlePosition) return;
        _isAdjustingSubtitlePosition = false;
        _isDraggingSubtitleHandle = false;
        _subtitleAdjustOverlay.Visibility = Visibility.Collapsed;
        _controller.TouchControls();
        Refresh();
    }

    private void ApplyLiveSubtitlePosition()
    {
        UpdateSubtitleAdjustVisual();
        _session.ApplyDisplayPreferences();
        Refresh();
    }

    private void UpdateSubtitleAdjustVisual()
    {
        var offset = _preferences.SubtitleBottomOffset;
        _subtitleAdjustLabel.Text = $"上下拖动或滚轮微调字幕 · {FormatSubtitleOffset(offset)}";
        var bottomMargin = Math.Clamp(36.0 + offset, 12.0, Math.Max(48.0, (Content as FrameworkElement)?.ActualHeight - 72.0 ?? 360.0));
        if (_subtitleAdjustOverlay.Children.Count > 0 && _subtitleAdjustOverlay.Children[0] is FrameworkElement track)
        {
            track.Margin = new Thickness(0, 0, 0, bottomMargin);
        }
    }
}
