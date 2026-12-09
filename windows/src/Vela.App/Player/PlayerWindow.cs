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
    /// <summary>控制坞默认离底边距离（DIP）：紧贴底部留出轻盈呼吸感，不再突兀悬在字幕正上方；仍支持按住空白拖动。</summary>
    private const double ControlsBottomInset = 24;
    /// <summary>跳过片头按钮与下一集卡片离底边的距离：位于控制块上方。</summary>
    private const double OverlayBottomInset = ControlsBottomInset + 104;
    /// <summary>内容区窄于此宽度（DIP）时隐藏次要按钮，置顶小窗等小窗口里控制块放得下。</summary>
    private const double CompactWidth = 640;
    /// <summary>内容区窄于 <see cref="CompactWidth"/>；由尺寸变化更新，刷新时据此隐藏次要按钮。</summary>
    private bool _compactControls;
    private Button _infoButton = null!;
    /// <summary>取得系统按钮实际宽度之前，顶行右侧的留白（DIP）。经验值：三个标题按钮在 100% 缩放下约 138。</summary>
    private const double CaptionInsetFallback = 138;

    private static PlayerWindow? _current;

    private readonly AppModel _model;
    private readonly PlayerSession _session;
    private readonly PlayerController _controller;
    private readonly PlayerPreferences _preferences;
    private readonly NowPlaying _nowPlaying;
    private readonly DispatcherQueueTimer _refreshTimer;
    private readonly DispatcherQueueTimer _clickTimer;
    private readonly ScrollSeekAccumulator _scroll = new();

    private readonly Border _surfaceHost = new();
    private readonly Border _subtitleBox;
    private readonly TextBlock _subtitleText;
    private readonly Grid _controls = new();
    /// <summary>底部控制块；拖动时经 <see cref="_controlShift"/> 偏移，偏移量按比例存入偏好。</summary>
    private Border _controlCard = null!;
    private readonly TranslateTransform _controlShift = new();
    /// <summary>拖动控制块时按下的位置（相对内容区）与当时的偏移；未拖动时为 null。</summary>
    private (Windows.Foundation.Point Pointer, double X, double Y)? _controlDrag;
    /// <summary>顶行：关闭按钮 + 拖动区。右边距随系统标题按钮的宽度更新。</summary>
    private readonly Grid _topRow = new() { Height = TopRowHeight, VerticalAlignment = VerticalAlignment.Top, ColumnSpacing = 4 };
    /// <summary>窗口的拖动区（交给 <c>SetTitleBar</c>），里面只放不可交互的标题文字；按钮必须在它之外才能点到。</summary>
    private readonly Grid _dragRegion = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly TextBlock _titleText = VelaStyles.SingleLine("", VelaStyles.BodyStrong);
    private readonly TextBlock _subtitleLine = VelaStyles.SingleLine("", VelaStyles.CaptionSecondary);
    /// <summary>自绘影院级细进度条（底轨 / 银白缓冲 / 品牌蓝渐变已播 / 章节缺口 / 发光滑块）。</summary>
    private readonly VelaPlayerScrubber _scrubber = new();
    private string? _chapterMarkersKey;
    private Grid _buttonsRow = null!;
    private readonly TextBlock _positionText = new() { Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _durationText = new() { Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _playButton;
    private readonly ProgressRing _playSpinner = new() { Width = 18, Height = 18, IsActive = false, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly FontIcon _playIcon = new() { Glyph = "\uF5B0", FontSize = 16 };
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
    private readonly Button _vrButton;
    private readonly Button _fullScreenButton;
    private readonly Button _engineChip;
    private readonly TextBlock _engineChipLabel = new() { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _engineChipDot = new() { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _pinButton;
    private readonly Button _lockButton;
    private readonly Button _unlockButton;
    private readonly RemoteImage _topLogo = new("")
    {
        Stretch = Stretch.Uniform, MaxHeight = 28, MaxWidth = 140, VerticalAlignment = VerticalAlignment.Center,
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
    private readonly Button _skipButton = new()
    {
        Style = VelaStyles.OverlayButton, Padding = new Thickness(16, 8, 16, 8), HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, OverlayBottomInset), Visibility = Visibility.Collapsed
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
    /// <summary>拖动 / 悬停进度时的预览帧卡片：包含缩略图、时间码与当前章节名。</summary>
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _previewMetaText = new()
    {
        Style = VelaStyles.Caption,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(6, 4, 6, 4)
    };
    private readonly Border _previewBox = new()
    {
        Style = VelaStyles.OverlayCard, Padding = new Thickness(3), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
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

    /// <summary>打开播放器播放 <paramref name="request"/>；已有播放器窗口时先关闭它。</summary>
    public static void Show(AppModel model, PlaybackRequest request)
    {
        _current?.Close();
        _current = new PlayerWindow(model, request);
        _current.Activate();
    }

    private PlayerWindow(AppModel model, PlaybackRequest request)
    {
        _model = model;
        _session = new PlayerSession(model, request, () => PlaybackCapabilityProbe.IsHdrDisplay(AppWindow.Id));
        _controller = _session.Controller;
        _preferences = model.PlayerPreferences;

        Title = request.Title;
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

        _playButton = new Button
        {
            Content = new Grid { Children = { _playIcon, _playSpinner } },
            Style = VelaStyles.PlayerIconButton,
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
            Minimum = 0, Maximum = 100, Value = _controller.Engine.Volume * 100, Width = 72,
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
        _episodesButton = PopoverButton("\uE8FD", "选集", "本季剧集", BuildEpisodesPopover);
        _chaptersButton = PopoverButton("\uE82D", "章节", "章节", BuildChaptersPopover);
        _partsButton = PopoverButton("\uE8F1", "分段", "影片分段", BuildPartsPopover);
        _aspectButton = IconButton("\uE799", "画面比例", () => _controller.CycleGravity());
        _audioButton = PopoverButton("\uE8D6", "音轨", "音轨", BuildAudioPopover);
        _subtitleButton = PopoverButton("\uED1E", "字幕", "字幕", BuildSubtitlePopover);
        _qualityButton = PopoverButton("\uE9E9", "串流画质", "串流画质", BuildQualityPopover);
        _vrButton = PopoverButton("\uE809", "VR 转平面", "VR 转平面", BuildVrPopover);
        _fullScreenButton = IconButton("\uE740", "全屏（F）", ToggleFullScreen);

        _engineChip = new Button
        {
            Style = VelaStyles.SubtleButton,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 0, 10, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = false,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _engineChipDot, _engineChipLabel } }
        };
        ToolTipService.SetToolTip(_engineChip, "切换播放内核");
        var engineFlyout = new MenuFlyout { Placement = FlyoutPlacementMode.Bottom };
        engineFlyout.Opening += (_, _) =>
        {
            engineFlyout.Items.Clear();
            foreach (var kind in (PlaybackEngineKind[])[PlaybackEngineKind.Mpv, PlaybackEngineKind.System])
            {
                engineFlyout.Items.Add(Choice(
                    kind == PlaybackEngineKind.Mpv ? "mpv 内核（推荐）" : "系统内核", "engine-top", _controller.Engine.Kind == kind, () => _ = _session.RestartAsync(kind)));
            }
            _controller.PinControls(true);
        };
        engineFlyout.Closed += (_, _) => _controller.PinControls(false);
        _engineChip.Flyout = engineFlyout;

        _pinButton = IconButton("\uE718", "窗口置顶（Ctrl+Alt+T）", ToggleAlwaysOnTop);
        _lockButton = IconButton("\uE72E", "锁定控制层", () =>
        {
            _controller.IsLocked = true;
            _controller.ShowMessage("已锁定：点击左侧锁图标解除", seconds: 1.5);
        });
        _unlockButton = new Button
        {
            Style = VelaStyles.OverlayButton,
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            Content = new FontIcon { Glyph = "\uE785", FontSize = 16 },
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
                new Border { CornerRadius = new CornerRadius(10), Child = _previewImage },
                _previewMetaText
            }
        };
        foreach (var layer in (UIElement[])[_surfaceHost, _subtitleBox, _osdBox, input, _previewBox, _controls, _unlockButton, scrubBox, _hudBox, _skipButton, _upNextCard, _loading, _errorCard])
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
        root.PointerWheelChanged += OnWheel;
        root.PreviewKeyDown += OnKeyDown;
        root.PreviewKeyUp += OnKeyUp;
        root.Loaded += (_, _) =>
        {
            if (_closing) return;
            UpdateCaptionInset();
            UpdateControlLayout(root);
            ApplyControlOffset();
            _refreshTimer.Start();
            _playButton.Focus(FocusState.Programmatic);
        };
        // 窗口尺寸、全屏切换与 DPI 变化都会经过这里。
        root.SizeChanged += (_, _) =>
        {
            if (_closing) return;
            UpdateCaptionInset();
            UpdateControlLayout(root);
            // 控制块的默认位置要等这次布局完成才确定。
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closing) ApplyControlOffset();
            });
        };
        Content = root;
        // 只有顶行的标题区域可拖动窗口；不指定时系统把顶部整条都当拖动区，顶行按钮会点不到。
        SetTitleBar(_dragRegion);

        _model.Servers.PropertyChanged += OnPrivateSessionDependencyChanged;
        _model.Privacy.PropertyChanged += OnPrivateSessionDependencyChanged;

        Closed += (_, _) =>
        {
            _closing = true;
            _model.Servers.PropertyChanged -= OnPrivateSessionDependencyChanged;
            _model.Privacy.PropertyChanged -= OnPrivateSessionDependencyChanged;
            AppWindow.Changed -= OnAppWindowChanged;
            if (_boundsBeforeMini is null && AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
            {
                WindowBoundsStore.Save(AppWindow, _model.Preferences, "player", _lastNormalBounds);
            }
            UpdateCursor(controlsVisible: true);
            _refreshTimer.Stop();
            _clickTimer.Stop();
            _nowPlaying.Dispose();
            // 先把画面元素移出可视树，再让会话停止内核。
            _surfaceHost.Child = null;
            if (ReferenceEquals(_current, this)) _current = null;
            _ = _session.CloseAsync();
        };
        _ = _session.StartAsync();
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

    /// <summary>
    /// 锚定式 Fluent Acrylic Popover 按钮：替代多层嵌套 MenuFlyout，
    /// 既符合 specs/brand-and-tokens.md §2 桌面端面板规范，也规避 SwapChainPanel 上子菜单偶发点不动的问题。
    /// </summary>
    private Button PopoverButton(string glyph, string tooltip, string header, Func<Flyout, UIElement> build)
    {
        var button = IconButton(glyph, tooltip, () => { });
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top };
        flyout.Opening += (_, _) =>
        {
            var body = new StackPanel { Spacing = VelaTheme.SpacingS, MinWidth = 240, MaxWidth = 360, RequestedTheme = ElementTheme.Dark };
            body.Children.Add(new TextBlock { Text = header, Style = VelaStyles.BodyStrong, Margin = new Thickness(4, 0, 4, 2) });
            body.Children.Add(build(flyout));
            flyout.Content = body;
            _controller.PinControls(true);
        };
        flyout.Closed += (_, _) => _controller.PinControls(false);
        button.Flyout = flyout;
        return button;
    }

    private static Button PopoverOption(string primary, string? secondary, bool selected, Action click)
    {
        var check = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 12,
            Opacity = selected ? 1 : 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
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
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(check);
        row.Children.Add(text);

        var button = new Button
        {
            Style = VelaStyles.SubtleButton,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Content = row
        };
        if (selected) button.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        button.Click += (_, _) => click();
        return button;
    }

    private static ScrollViewer PopoverScroll(StackPanel list, double maxHeight = 340) => new()
    {
        Content = list,
        MaxHeight = maxHeight,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    /// <summary>带菜单的按钮：菜单内容每次打开时重建；打开期间固定显示控制层。</summary>
    private Button MenuButton(string glyph, string tooltip, Action<MenuFlyout> build)
    {
        var button = IconButton(glyph, tooltip, () => { });
        var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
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
        // 全出血影院视频：去掉旧版实黑顶栏，改用上下双段柔和渐变遮罩（仅随控制层淡入淡出），画面 100% 通透。
        _controls.Children.Add(new Border
        {
            Height = 96,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xB8, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x4A, 0, 0, 0), Offset = 0.55 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0, 0, 0), Offset = 1 }
                }
            }
        });
        _controls.Children.Add(new Border
        {
            Height = 160,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x8C, 0, 0, 0), Offset = 1 }
                }
            }
        });

        // 标题栏内容：关闭 + Logo + 拖动标题区 + 顶栏工具（内核胶囊 / 置顶 / 锁定）。右侧留出系统标题按钮的位置（见 UpdateCaptionInset）。
        var titleInfoFlyout = new Flyout { Placement = FlyoutPlacementMode.Bottom };
        titleInfoFlyout.Opening += (_, _) =>
        {
            titleInfoFlyout.Content = BuildEpisodeInfoPopover(titleInfoFlyout);
            _controller.PinControls(true);
        };
        titleInfoFlyout.Closed += (_, _) => _controller.PinControls(false);

        var titleInfoButton = new Button
        {
            Style = VelaStyles.SubtleButton,
            Padding = new Thickness(6, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsTabStop = false,
            Flyout = titleInfoFlyout,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _topLogo, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _titleText, _subtitleLine } } }
            }
        };
        ToolTipService.SetToolTip(titleInfoButton, "查看节目简介与详情");

        var topTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
            Children = { _engineChip, _pinButton, _lockButton }
        };

        var close = IconButton("\uE72B", "关闭播放器（Esc）", Close);
        close.VerticalAlignment = VerticalAlignment.Center;
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleInfoButton, 1);
        Grid.SetColumn(_dragRegion, 2);
        Grid.SetColumn(topTools, 3);
        _topRow.Children.Add(close);
        _topRow.Children.Add(titleInfoButton);
        _topRow.Children.Add(_dragRegion);
        _topRow.Children.Add(topTools);
        _topRow.Margin = new Thickness(4, 0, CaptionInsetFallback, 0);
        _controls.Children.Add(_topRow);
        _controls.Children.Add(_vrStatusPill);

        // 底部：进度行 + 按钮行。点击时长文字即可切换总时长 / 剩余时长。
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

        var progressRow = new Grid { ColumnSpacing = 10 };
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

        // 播放/暂停主按钮加轻盈圆形玻璃高光，建立传输栏视觉重心。
        _playButton.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        VelaMotion.AttachPressSpring(_playButton);
        var seekBackButton = SeekStepButton(forward: false, _seekBackLabel, () => _controller.SkipBackward());
        var seekForwardButton = SeekStepButton(forward: true, _seekForwardLabel, () => _controller.SkipForward());
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                _previousButton,
                seekBackButton,
                _playButton,
                seekForwardButton,
                _nextButton,
                _muteButton,
                _volumeSlider
            }
        };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                (_infoButton = PopoverButton("\uE946", "播放信息", "播放信息", BuildInfoPopover)),
                _episodesButton,
                _chaptersButton,
                _partsButton,
                _aspectButton,
                _audioButton,
                _subtitleButton,
                _qualityButton,
                _vrButton,
                PopoverButton("\uEC4A", "倍速", "播放倍速", BuildSpeedPopover),
                MenuButton("\uE712", "更多", BuildMoreMenu),
                _fullScreenButton
            }
        };
        // 可在设置中隐藏的按钮：按上面两组里的位置取引用。
        _seekButtons = [seekBackButton, seekForwardButton];
        _speedButton = (Button)right.Children[9];
        _buttonsRow = new Grid { Children = { left, right } };
        _controlCard = new Border
        {
            // 真磨砂 Acrylic 悬浮控制坞：限宽并居中，轻盈贴底，仍支持按住空白拖动定位。
            Style = VelaStyles.OverlayCard, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 980, Margin = new Thickness(20, 0, 20, ControlsBottomInset),
            Padding = new Thickness(18, 8, 16, 8),
            Child = new StackPanel { Spacing = 4, Children = { progressRow, _buttonsRow } }
        };
        AttachControlDrag(_controlCard);
        _controls.Children.Add(_controlCard);
    }

    // 控制块拖动

    /// <summary>
    /// 按住控制块的空白处拖动它；按钮与进度条照常响应、不触发拖动。松开时把偏移按内容区宽 / 高的比例存入偏好，
    /// 下次打开播放器、窗口大小变化后保持相对位置。双击空白处恢复默认位置。
    /// </summary>
    private void AttachControlDrag(Border card)
    {
        card.RenderTransform = _controlShift;
        card.Loaded += (_, _) => ApplyControlOffset();
        card.PointerPressed += (_, args) =>
        {
            if (Content is not FrameworkElement root || IsInsideControl(args.OriginalSource, card)) return;
            var point = args.GetCurrentPoint(root);
            if (!point.Properties.IsLeftButtonPressed) return;
            _controlDrag = (point.Position, _controlShift.X, _controlShift.Y);
            card.CapturePointer(args.Pointer);
            _controller.PinControls(true);
            args.Handled = true;
        };
        card.PointerMoved += (_, args) =>
        {
            if (_controlDrag is not { } drag || Content is not FrameworkElement root) return;
            var position = args.GetCurrentPoint(root).Position;
            SetControlShift(drag.X + position.X - drag.Pointer.X, drag.Y + position.Y - drag.Pointer.Y);
            args.Handled = true;
        };
        void EndDrag()
        {
            if (_controlDrag is null || Content is not FrameworkElement root) return;
            _controlDrag = null;
            card.ReleasePointerCaptures();
            _controller.PinControls(false);
            if (root.ActualWidth <= 0 || root.ActualHeight <= 0) return;
            _preferences.ControlsOffsetX = _controlShift.X / root.ActualWidth;
            _preferences.ControlsOffsetY = _controlShift.Y / root.ActualHeight;
        }
        card.PointerReleased += (_, _) => EndDrag();
        card.PointerCaptureLost += (_, _) => EndDrag();
        card.DoubleTapped += (_, args) =>
        {
            if (IsInsideControl(args.OriginalSource, card)) return;
            ResetControlPosition();
            args.Handled = true;
        };
    }

    /// <summary>事件源是否在控制块里的按钮、进度条等可交互控件内（这些控件的按下 / 双击不算拖动或复位）。</summary>
    private static bool IsInsideControl(object source, Border card)
    {
        for (var element = source as DependencyObject; element is not null && element != card; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Control) return true;
        }
        return false;
    }

    /// <summary>按偏好里的比例重新放置控制块；内容区尺寸变化（窗口、全屏、DPI）后在下一次布局完成时调用。</summary>
    private void ApplyControlOffset()
    {
        if (Content is not FrameworkElement root || _controlDrag is not null) return;
        SetControlShift(_preferences.ControlsOffsetX * root.ActualWidth, _preferences.ControlsOffsetY * root.ActualHeight);
    }

    /// <summary>设置偏移并限制在内容区内（顶部让出标题栏），控制块不会被拖出窗口。</summary>
    private void SetControlShift(double x, double y)
    {
        if (Content is not FrameworkElement root || _controlCard.ActualWidth <= 0) return;
        var offset = _controlCard.ActualOffset;
        _controlShift.X = Math.Clamp(x, -offset.X, Math.Max(-offset.X, root.ActualWidth - offset.X - _controlCard.ActualWidth));
        _controlShift.Y = Math.Clamp(y, TopRowHeight - offset.Y, Math.Max(TopRowHeight - offset.Y, root.ActualHeight - offset.Y - _controlCard.ActualHeight));
    }

    /// <summary>
    /// 按内容区尺寸调整控制块：离底边的距离取高度的 17%（上限 <see cref="ControlsBottomInset"/>），小窗里不至于压到画面中部；
    /// 窄于 <see cref="CompactWidth"/> 时隐藏次要按钮。跳过片头按钮与下一集卡片随之上下移动。
    /// </summary>
    private void UpdateControlLayout(FrameworkElement root)
    {
        var inset = Math.Min(ControlsBottomInset, root.ActualHeight * 0.17);
        _controlCard.Margin = new Thickness(16, 0, 16, inset);
        _skipButton.Margin = _upNextCard.Margin = new Thickness(0, 0, 24, inset + OverlayBottomInset - ControlsBottomInset);
        _compactControls = root.ActualWidth < CompactWidth;
    }

    private void ResetControlPosition()
    {
        _preferences.ControlsOffsetX = 0;
        _preferences.ControlsOffsetY = 0;
        _controlShift.X = _controlShift.Y = 0;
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

    /// <summary>按系统标题按钮的实际宽度更新顶行右边距。<c>RightInset</c> 为物理像素，换算为 DIP；全屏时系统按钮隐藏，值为 0。</summary>
    private void UpdateCaptionInset()
    {
        if (_closing) return;
        var scale = (Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
        _topRow.Margin = new Thickness(4, 0, AppWindow.TitleBar.RightInset / scale, 0);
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
        return PopoverScroll(list);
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

        // 扁平化内联样式控制：字号、底部距离与延迟一步到位，无需二次悬停子菜单。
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

        var posCombo = new ComboBox { Header = "底部距离", HorizontalAlignment = HorizontalAlignment.Stretch };
        var positions = ((double Offset, string Title)[])[(0, "底部（默认）"), (40, "稍高"), (80, "较高"), (140, "更高"), (200, "最高")];
        posCombo.ItemsSource = positions.Select(p => p.Title).ToList();
        posCombo.SelectedIndex = Math.Max(0, Array.FindIndex(positions, p => Math.Abs(_preferences.SubtitleBottomOffset - p.Offset) < 0.5));
        posCombo.SelectionChanged += (_, _) =>
        {
            if (posCombo.SelectedIndex < 0) return;
            _preferences.SubtitleBottomOffset = positions[posCombo.SelectedIndex].Offset;
            _session.ApplyDisplayPreferences();
        };

        var styleGrid = new Grid { ColumnSpacing = VelaTheme.SpacingS };
        styleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        styleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(posCombo, 1);
        styleGrid.Children.Add(sizeCombo);
        styleGrid.Children.Add(posCombo);
        root.Children.Add(styleGrid);

        (double Current, Action<double> Set)? delay = _controller.Engine is ISubtitleRendering renderer
            ? (renderer.SubtitleDelay, value => renderer.SubtitleDelay = value)
            : _controller.SubtitleTrack is { } track ? (track.Delay, value => track.Delay = value) : null;
        if (delay is { } access)
        {
            var delayLabel = new TextBlock { Text = $"延迟：{access.Current:+0.0;-0.0;0} 秒", Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center };
            void Adjust(double next)
            {
                access.Set(next);
                delayLabel.Text = $"延迟：{next:+0.0;-0.0;0} 秒";
            }
            var earlier = new Button { Content = "-0.5s" };
            earlier.Click += (_, _) => Adjust((_controller.Engine is ISubtitleRendering r ? r.SubtitleDelay : _controller.SubtitleTrack?.Delay ?? 0) - 0.5);
            var reset = new Button { Content = "重置" };
            reset.Click += (_, _) => Adjust(0);
            var later = new Button { Content = "+0.5s" };
            later.Click += (_, _) => Adjust((_controller.Engine is ISubtitleRendering r ? r.SubtitleDelay : _controller.SubtitleTrack?.Delay ?? 0) + 0.5);
            root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { delayLabel, earlier, reset, later } });
        }
        return root;
    }

    private UIElement BuildQualityPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var quality in QualityOption.All)
        {
            list.Children.Add(PopoverOption(quality.Label, null, quality == _session.Quality, () =>
            {
                _ = _session.SelectQualityAsync(quality);
                flyout.Hide();
            }));
        }
        return PopoverScroll(list);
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

    private UIElement BuildVrPopover(Flyout flyout)
    {
        var root = new StackPanel { Spacing = 10, MinWidth = 280 };
        var toggleRow = new Grid { ColumnSpacing = 8 };
        toggleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var statusText = new TextBlock
        {
            Text = _controller.VrEnabled && _controller.EffectiveVrLayout is { } active
                ? $"已开启 · {active.DisplayName}"
                : "选择下方片源排布即可开启",
            Style = VelaStyles.CaptionSecondary,
            VerticalAlignment = VerticalAlignment.Center
        };
        var offButton = new Button
        {
            Content = "关闭 VR",
            IsEnabled = _controller.VrEnabled,
            Padding = new Thickness(10, 4, 10, 4)
        };
        offButton.Click += (_, _) =>
        {
            _controller.DisableVr();
            flyout.Hide();
        };
        Grid.SetColumn(offButton, 1);
        toggleRow.Children.Add(statusText);
        toggleRow.Children.Add(offButton);
        root.Children.Add(toggleRow);

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (var col = 0; col < 3; col++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var options = VRLayoutParser.ManualOptions;
        for (var row = 0; row < (options.Count + 2) / 3; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var index = 0; index < options.Count; index++)
        {
            var layout = options[index];
            var selected = _controller.VrEnabled && _controller.EffectiveVrLayout == layout;
            var tile = new Button
            {
                Content = new TextBlock { Text = layout.DisplayName, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 7, 6, 7),
                CornerRadius = new CornerRadius(8),
                Style = selected ? VelaStyles.AccentButton : VelaStyles.SubtleButton
            };
            if (!selected) tile.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            tile.Click += (_, _) =>
            {
                _controller.SelectVrLayout(layout);
                flyout.Hide();
            };
            Grid.SetRow(tile, index / 3);
            Grid.SetColumn(tile, index % 3);
            grid.Children.Add(tile);
        }
        root.Children.Add(grid);

        if (_controller.VrEnabled)
        {
            var fovValue = new TextBlock { Text = $"{_controller.VrView.OutputFov:0}°", Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
            var fovHeader = new Grid();
            fovHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fovHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fovHeader.Children.Add(new TextBlock { Text = "输出视场角 (FOV)", Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(fovValue, 1);
            fovHeader.Children.Add(fovValue);

            var fovSlider = new Slider
            {
                Minimum = VRViewport.MinOutputFov,
                Maximum = VRViewport.MaxOutputFov,
                Value = _controller.VrView.OutputFov,
                StepFrequency = 2,
                IsThumbToolTipEnabled = false
            };
            fovSlider.ValueChanged += (_, args) =>
            {
                _controller.SetVrFov(args.NewValue);
                fovValue.Text = $"{args.NewValue:0}°";
                FlushVrThrottled();
            };

            var resetBtn = new Button
            {
                Content = "重置视角 (R)",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            resetBtn.Click += (_, _) =>
            {
                _controller.ResetVrView();
                fovSlider.Value = VRViewport.DefaultOutputFov;
            };
            root.Children.Add(fovHeader);
            root.Children.Add(fovSlider);
            root.Children.Add(resetBtn);
        }

        root.Children.Add(new TextBlock
        {
            Text = "左键拖动或 WASD/IJKL 转动视角 · 滚轮缩放 · Shift+滚轮快进 · R 重置",
            Style = VelaStyles.CaptionSecondary,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11
        });
        return root;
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

    /// <summary>扁平化选集 Acrylic Popover：展示当前季缩略图、集数与时长，一键切集。</summary>
    private UIElement BuildEpisodesPopover(Flyout flyout)
    {
        var list = new StackPanel { Spacing = 4, Width = 330 };
        if (_session.Item is not { Kind: MediaItemKind.Episode } playing) return list;
        var (episodes, multiSeason) = EpisodesForPopover(playing);
        foreach (var episode in episodes)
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
            var info = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = titleText, Style = selected ? VelaStyles.BodyStrong : VelaStyles.Body, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = meta, Style = VelaStyles.CaptionSecondary, TextTrimming = TextTrimming.CharacterEllipsis }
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
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(8),
                Content = row
            };
            if (selected) button.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0x21, 0x96, 0xF3));
            var target = episode;
            button.Click += (_, _) =>
            {
                flyout.Hide();
                if (target.Id != playing.Id) _ = _session.SwitchToAsync(target);
            };
            list.Children.Add(button);
        }
        return PopoverScroll(list, maxHeight: 380);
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
            var info = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = name, Style = isCurrent ? VelaStyles.BodyStrong : VelaStyles.Body, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = Clock(chapter.Start), Style = VelaStyles.CaptionSecondary }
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
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(8),
                Content = row
            };
            if (isCurrent) button.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0x21, 0x96, 0xF3));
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

    /// <summary>点击顶栏标题打开的节目详情 Popover：海报、标题、评分、简介与快捷切集。</summary>
    private UIElement BuildEpisodeInfoPopover(Flyout flyout)
    {
        var root = new StackPanel { Spacing = 10, Width = 340, RequestedTheme = ElementTheme.Dark };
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
            DecodePixelWidth = 180,
            Width = 72,
            Height = item.Kind == MediaItemKind.Episode ? 54 : 104,
            CornerRadius = new CornerRadius(8)
        };
        var meta = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock { Text = _session.Title, Style = VelaStyles.BodyStrong, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        if (!string.IsNullOrEmpty(_session.Subtitle)) meta.Children.Add(new TextBlock { Text = _session.Subtitle, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap });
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
                MaxHeight = 160,
                Content = new TextBlock { Text = item.Overview.Trim(), Style = VelaStyles.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Opacity = 0.88 }
            });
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
            var episodes = new MenuFlyoutSubItem { Text = "选集" };
            var (items, multiSeason) = EpisodesForPopover(playing);
            foreach (var episode in items)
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
        if (_controlShift.X != 0 || _controlShift.Y != 0) menu.Items.Add(Item("重置控制栏位置", ResetControlPosition));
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

        _titleText.Text = _session.Title;
        _subtitleLine.Text = _session.Subtitle ?? "";
        _subtitleLine.Visibility = string.IsNullOrEmpty(_session.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        if (Title != _session.Title) Title = _session.Title;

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

        _engineChip.Visibility = _session.HasServerItem && _session.MpvAvailable && !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        var isMpv = engine.Kind == PlaybackEngineKind.Mpv;
        _engineChipLabel.Text = isMpv ? "mpv" : "系统";
        _engineChipDot.Fill = new SolidColorBrush(isMpv
            ? Windows.UI.Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6)
            : Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xAF, 0x50));

        var pinned = AppWindow.Presenter is OverlappedPresenter ov && ov.IsAlwaysOnTop && _boundsBeforeMini is null;
        ((FontIcon)_pinButton.Content).Glyph = pinned ? "\uE840" : "\uE718";
        _pinButton.Background = pinned
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0x21, 0x96, 0xF3))
            : new SolidColorBrush(Colors.Transparent);
        _pinButton.Visibility = AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        _lockButton.Visibility = !_compactControls ? Visibility.Visible : Visibility.Collapsed;
        _unlockButton.Visibility = _controller.IsLocked && _controller.ControlsVisible ? Visibility.Visible : Visibility.Collapsed;

        var showControls = _controller.ControlsVisible && !_controller.IsLocked;
        if (showControls != _lastControlsVisible)
        {
            _lastControlsVisible = showControls;
            VelaMotion.FadeAndSlide(_controls, showControls ? 1f : 0f, durationMs: showControls ? 200 : 260);
            if (_controlDrag is null)
            {
                VelaMotion.FadeAndSlide(_controlCard, showControls ? 1f : 0f, showControls ? 8f : 0f, showControls ? 0f : 8f, showControls ? 220 : 240);
            }
        }
        _controls.IsHitTestVisible = showControls;
        // 拖动进度时淡出按钮行，突出预览帧与时间轴（specs/brand-and-tokens.md §2）。
        _buttonsRow.Opacity = _controller.ScrubTime is not null ? 0.25 : 1;
        UpdateCursor(showControls);
        UpdateRefreshCadence();
        UpdateOsd(showControls);
        UpdateScrubPreview();
        UpdateChapterMarkers();
        // 拖动 / 缩放累积的 VR 视角变化按刷新节拍（100 ms）交给内核：每次更新都要重新加载着色器，不宜逐事件应用。
        _controller.FlushVr();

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
        // 窄窗口（小窗）里只保留播放、快退快进、音量、音轨、字幕、更多与全屏。
        _previousButton.Visibility = _nextButton.Visibility = Shown(_preferences.ButtonSwitchMedia && !_compactControls);
        _playButton.Visibility = Shown(_preferences.ButtonPlayPause);
        _volumeSlider.Visibility = Shown(!_compactControls);
        _vrButton.Visibility = Shown(_controller.SupportsVr && !_compactControls);
        if (_speedButton is not null)
        {
            _speedButton.Visibility = Shown(_preferences.ButtonSpeed && !_compactControls);
            if (Math.Abs(engine.Rate - 1.0) > 0.01)
            {
                _speedButton.Content = new TextBlock
                {
                    Text = $"{engine.Rate:0.##}×",
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                _speedButton.Width = double.NaN;
                _speedButton.MinWidth = 40;
                _speedButton.Padding = new Thickness(8, 0, 8, 0);
            }
            else if (_speedButton.Content is not FontIcon)
            {
                _speedButton.Content = new FontIcon { Glyph = "\uEC4A", FontSize = 16 };
                _speedButton.Width = 36;
                _speedButton.MinWidth = 36;
                _speedButton.Padding = new Thickness(0);
            }
        }
        _infoButton.Visibility = _qualityButton.Visibility = Shown(!_compactControls);
        _episodesButton.Visibility = Shown(!_compactControls && _session.Item is { Kind: MediaItemKind.Episode } && _session.Episodes.Count > 1);
        _chaptersButton.Visibility = Shown(!_compactControls && _preferences.ButtonChapters && _session.Item is { Chapters.Count: > 1 });
        _partsButton.Visibility = Shown(!_compactControls && _session.Parts.Count > 1);
        _aspectButton.Visibility = Shown(!_compactControls && _preferences.ButtonZoom && !_controller.VrEnabled);
        ToolTipService.SetToolTip(_aspectButton, $"画面比例：{_controller.Gravity.Title()}");

        _vrButton.Background = _controller.VrEnabled
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0x21, 0x96, 0xF3))
            : new SolidColorBrush(Colors.Transparent);
        if (_controller.VrEnabled && _controller.EffectiveVrLayout is { } activeVr)
        {
            _vrStatusText.Text = $"VR · {activeVr.DisplayName} · {_controller.VrView.OutputFov:0}°";
            _vrStatusPill.Visibility = Visibility.Visible;
        }
        else
        {
            _vrStatusPill.Visibility = Visibility.Collapsed;
        }

        // 同步静音图标、音轨静音指示与内联音量条。
        var muted = engine.IsMuted || engine.Volume <= 0.001;
        ((FontIcon)_muteButton.Content).Glyph = muted
            ? "\uE74F"
            : engine.Volume < 0.35 ? "\uE993" : engine.Volume < 0.7 ? "\uE994" : "\uE767";
        var audioIcon = (FontIcon)_audioButton.Content;
        audioIcon.Glyph = muted ? "\uE74F" : "\uE8D6";
        audioIcon.Foreground = muted
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x8A, 0x80))
            : new SolidColorBrush(Colors.White);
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

        Show(_subtitleBox, _subtitleText, _controller.CurrentSubtitleText());
        _subtitleText.FontSize = 26 * _preferences.SubtitleScale;
        // 控制坞显示时自动将应用绘制字幕和 libass 内核字幕同步向上轻抬避让，隐藏后自然贴近底部。
        _subtitleBox.Margin = new Thickness(0, 0, 0, (showControls ? 118 : 36) + _preferences.SubtitleBottomOffset);
        if (engine is ISubtitleRendering subRenderer)
        {
            var basePercent = _preferences.SubtitleBottomOffset / 10.0;
            var dockPercent = showControls && Content is FrameworkElement host && host.ActualHeight > 220
                ? Math.Clamp(132.0 / host.ActualHeight * 100.0, 12.0, 23.0)
                : 0.0;
            var effectivePercent = Math.Max(basePercent, dockPercent);
            var targetStyle = (Engine: (IPlaybackEngine?)engine, Scale: _preferences.SubtitleScale, OffsetPercent: Math.Round(effectivePercent, 1));
            if (targetStyle != _lastAppliedSubStyle)
            {
                _lastAppliedSubStyle = targetStyle;
                subRenderer.SetSubtitleStyle(targetStyle.Scale, targetStyle.OffsetPercent);
            }
        }
        Show(_hudBox, _hudText, HudText(_controller.Hud));
        var scrubDisplay = _controller.ScrubTime is { } scrub
            ? $"{Clock(scrub)}  {(scrub >= _controller.ScrubOrigin ? "+" : "−")}{Clock(Math.Abs(scrub - _controller.ScrubOrigin))}"
            : engine.IsPrebufferingSeek && engine.PendingSeekPosition is { } prebufTarget
                ? $"预缓冲 {Clock(prebufTarget)} · {Math.Round(engine.SeekPrebufferProgress * 100):0}%"
                : _hoverPreviewTime is { } hover ? Clock(hover) : null;
        Show((Border)_scrubText.Parent, _scrubText, scrubDisplay);

        var segment = _controller.ActiveSkippableSegment;
        _skipButton.Visibility = segment?.End is not null && _controller.UpNext is null ? Visibility.Visible : Visibility.Collapsed;
        if (segment is not null) _skipButton.Content = segment.Kind == PlaybackSegmentKind.Intro ? "跳过片头" : "跳过";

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

        _nowPlaying.Update();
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
            // 拖动 / 悬停结束：清掉当前帧（缓存保留，下次拖回同一位置直接命中）。
            if (_previewBox.Visibility == Visibility.Visible || preview.ImagePath is not null) preview.Clear();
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
        _previewMetaText.Text = string.IsNullOrEmpty(chapterTitle) ? Clock(scrub) : $"{Clock(scrub)} · {chapterTitle}";
        _previewMetaText.MaxWidth = 228;

        // 仅在真正拖动进度条且选择了全屏预览时全屏铺开；普通悬停始终使用精巧悬浮小窗避免打断观看。
        if (_controller.ScrubTime is not null && _preferences.ScrubPreview == ScrubPreviewMode.Fullscreen)
        {
            _previewMetaText.Visibility = Visibility.Collapsed;
            _previewBox.HorizontalAlignment = HorizontalAlignment.Stretch;
            _previewBox.VerticalAlignment = VerticalAlignment.Stretch;
            _previewBox.Margin = new Thickness(0);
            _previewImage.Width = double.NaN;
        }
        else if (_scrubber.IsLoaded && _scrubber.ActualWidth > 0)
        {
            _previewMetaText.Visibility = Visibility.Visible;
            const double width = 240, gap = 14;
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
        _osdBox.Background = _preferences.OsdTextBackground ? new SolidColorBrush(Windows.UI.Color.FromArgb(115, 0, 0, 0)) : null;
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
}
