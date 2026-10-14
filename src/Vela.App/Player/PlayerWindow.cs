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
    /// <summary>
    /// 控制块离窗口底边的距离（DIP）：给画面底部的字幕（含双语两行）留出位置，控制层显示时不遮住字幕。
    /// 经验值；调大会让控制块更多地压在画面中部。
    /// </summary>
    private const double ControlsBottomInset = 140;
    /// <summary>跳过片头按钮与下一集卡片离底边的距离：位于控制块（约 80 DIP 高）上方。</summary>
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
    private readonly Slider _progress = new() { IsThumbToolTipEnabled = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>已缓冲段：中性色，叠在进度条轨道上；已播段由 <see cref="Slider"/> 自身以系统强调色绘制。</summary>
    private readonly ProgressBar _buffered = new() { Style = VelaStyles.BufferBar, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly TextBlock _positionText = new() { Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _durationText = new() { Style = VelaStyles.Caption, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _playButton;
    private readonly Button _previousButton;
    private readonly Button _nextButton;
    private readonly Button _audioButton;
    private readonly Button _subtitleButton;
    private readonly Button _qualityButton;
    private readonly Button _fullScreenButton;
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

    /// <summary>用户正用指针拖动进度条。</summary>
    private bool _draggingProgress;
    /// <summary>代码正在同步进度条的值，忽略由此触发的 ValueChanged。</summary>
    private bool _syncingProgress;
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
    /// <summary>拖动进度时的预览帧。小窗模式跟在进度条上方，全屏模式铺满画面（见 <see cref="UpdateScrubPreview"/>）。</summary>
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly Border _previewBox = new()
    {
        Style = VelaStyles.OverlayCard, Padding = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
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
    /// <summary>VR 转平面时按住拖动转视角：上一次的指针位置（相对输入层）；未按下时为 null。</summary>
    private Windows.Foundation.Point? _vrDragPoint;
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
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 760));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 480;
            presenter.PreferredMinimumHeight = 300;
        }

        (_subtitleBox, _subtitleText) = CaptionBox(26, new Thickness(0, 0, 0, 48), VerticalAlignment.Bottom);
        (_hudBox, _hudText) = CaptionBox(18, new Thickness(0), VerticalAlignment.Center);
        var (scrubBox, scrubText) = CaptionBox(20, new Thickness(0, 64, 0, 0), VerticalAlignment.Top);
        _scrubText = scrubText;

        _playButton = IconButton("", "播放 / 暂停（空格）", () => _controller.TogglePlayPause(), isTabStop: true);
        _previousButton = IconButton("", "上一集（Ctrl+←）", () => _ = _session.PlayPreviousAsync());
        _nextButton = IconButton("", "下一集（Ctrl+→）", () => _ = _session.PlayNextAsync());
        _audioButton = MenuButton("", "音轨", BuildAudioMenu);
        _subtitleButton = MenuButton("", "字幕", BuildSubtitleMenu);
        _qualityButton = MenuButton("", "串流画质", BuildQualityMenu);
        _fullScreenButton = IconButton("", "全屏（F）", ToggleFullScreen);

        _upNextCard = BuildUpNextCard();
        _errorCard = BuildErrorCard();
        _skipButton.Click += (_, _) =>
        {
            if (_controller.ActiveSkippableSegment is { } segment) _controller.Skip(segment);
        };
        BuildControls();

        // 输入层盖在画面上方、控制层下方：画面元素（SwapChainPanel）自己不处理指针。
        var input = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        input.Tapped += OnTapped;
        input.DoubleTapped += OnDoubleTapped;
        input.RightTapped += (_, _) => OnRightTapped();
        // VR 转平面：按住左键（或触摸）拖动转视角。没有位移的按下抬起仍是单击，由上面的 Tapped 处理。
        input.PointerPressed += (_, args) =>
        {
            if (!_controller.VrEnabled || args.GetCurrentPoint(input).Properties.IsRightButtonPressed) return;
            _vrDragPoint = args.GetCurrentPoint(input).Position;
            input.CapturePointer(args.Pointer);
        };
        input.PointerMoved += (_, args) =>
        {
            if (_vrDragPoint is not { } last) return;
            var point = args.GetCurrentPoint(input).Position;
            _controller.DragVr(point.X - last.X, point.Y - last.Y, input.ActualWidth, input.ActualHeight);
            _vrDragPoint = point;
        };
        PointerEventHandler endVrDrag = (_, args) =>
        {
            if (_vrDragPoint is null) return;
            _vrDragPoint = null;
            input.ReleasePointerCapture(args.Pointer);
        };
        input.PointerReleased += endVrDrag;
        input.PointerCaptureLost += (_, _) => _vrDragPoint = null;

        var root = new Grid { Background = new SolidColorBrush(Colors.Black), RequestedTheme = ElementTheme.Dark };
        _osdBox.Child = _osdText;
        _previewBox.Child = _previewImage;
        foreach (var layer in (UIElement[])[_surfaceHost, _subtitleBox, _osdBox, input, _previewBox, _controls, scrubBox, _hudBox, _skipButton, _upNextCard, _loading, _errorCard])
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
        // 切到别的窗口时不会收到 PointerExited，这里一并恢复指针。
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) _pointerInside = false;
        };
        root.PointerWheelChanged += OnWheel;
        root.PreviewKeyDown += OnKeyDown;
        root.PreviewKeyUp += OnKeyUp;
        root.Loaded += (_, _) =>
        {
            UpdateCaptionInset();
            _playButton.Focus(FocusState.Programmatic);
        };
        // 窗口尺寸、全屏切换与 DPI 变化都会经过这里。
        root.SizeChanged += (_, _) =>
        {
            UpdateCaptionInset();
            UpdateControlLayout(root);
            // 控制块的默认位置要等这次布局完成才确定。
            DispatcherQueue.TryEnqueue(ApplyControlOffset);
        };
        Content = root;
        // 只有顶行的标题区域可拖动窗口；不指定时系统把顶部整条都当拖动区，顶行按钮会点不到。
        SetTitleBar(_dragRegion);
        // 播放器默认以带标题栏的最大化窗口打开；全屏由 F / 全屏按钮切换。
        if (AppWindow.Presenter is OverlappedPresenter opening) opening.Maximize();

        _controller.OnRequestClose = Close;
        _nowPlaying = new NowPlaying(_session, DispatcherQueue);
        _clickTimer = DispatcherQueue.CreateTimer();
        _clickTimer.Interval = ClickDelay;
        _clickTimer.IsRepeating = false;
        _clickTimer.Tick += (_, _) =>
        {
            var action = _pendingClick;
            _pendingClick = null;
            action?.Invoke();
        };
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _refreshTimer.Tick += (_, _) => CrashLog.Guard(Refresh);
        _refreshTimer.Start();

        Closed += (_, _) =>
        {
            _closing = true;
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

    private static Button IconButton(string glyph, string tooltip, Action click, bool isTabStop = false)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Style = VelaStyles.PlayerIconButton, IsTabStop = isTabStop };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => click();
        return button;
    }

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
        // 画面上不铺渐变遮罩：顶部是一条实色标题栏（与系统标题按钮同高，按钮因此在任何画面上都清楚），
        // 底部是悬浮的控制块，其余画面保持原样。两者随控制层一起显示与隐藏。
        _controls.Children.Add(new Border
        {
            Style = VelaStyles.TitleBarBackdrop, Height = TopRowHeight, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
        });

        // 标题栏内容：关闭 + 标题。标题所在的整块区域即窗口拖动区；右侧留出系统标题按钮的位置（见 UpdateCaptionInset）。
        _dragRegion.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _titleText, _subtitleLine } });
        var close = IconButton("\uE72B", "关闭播放器（Esc）", Close);
        close.VerticalAlignment = VerticalAlignment.Center;
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_dragRegion, 1);
        _topRow.Children.Add(close);
        _topRow.Children.Add(_dragRegion);
        _topRow.Margin = new Thickness(4, 0, CaptionInsetFallback, 0);
        _controls.Children.Add(_topRow);

        // 底部：进度行 + 按钮行。
        var progressRow = new Grid { ColumnSpacing = 12 };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bar = new Grid { Children = { _buffered, _progress } };
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(_durationText, 2);
        progressRow.Children.Add(_positionText);
        progressRow.Children.Add(bar);
        progressRow.Children.Add(_durationText);
        _progress.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            _draggingProgress = true;
            _controller.BeginScrub();
        }), true);
        PointerEventHandler release = (_, _) =>
        {
            if (!_draggingProgress) return;
            _draggingProgress = false;
            _controller.EndScrub();
        };
        _progress.AddHandler(UIElement.PointerReleasedEvent, release, true);
        _progress.AddHandler(UIElement.PointerCaptureLostEvent, release, true);
        _progress.ValueChanged += (_, change) =>
        {
            if (_syncingProgress) return;
            _controller.UpdateScrub(change.NewValue);
            // 点击轨道 / 键盘调整没有拖动过程，立即跳转。
            if (!_draggingProgress) _controller.EndScrub();
        };

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2,
            Children =
            {
                _previousButton,
                IconButton("", "快退（←）", () => _controller.SkipBackward()),
                _playButton,
                IconButton("", "快进（→）", () => _controller.SkipForward()),
                _nextButton,
                IconButton("", "静音（M）", () => _controller.ToggleMute())
            }
        };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                (_infoButton = MenuButton("", "播放信息", BuildInfoMenu)), _audioButton, _subtitleButton, _qualityButton,
                MenuButton("", "倍速", BuildSpeedMenu), MenuButton("", "更多", BuildMoreMenu), _fullScreenButton
            }
        };
        // 可在设置中隐藏的按钮：按上面两组里的位置取引用。
        _seekButtons = [(Button)left.Children[1], (Button)left.Children[3]];
        _speedButton = (Button)right.Children[4];
        var buttons = new Grid { Children = { left, right } };
        _controlCard = new Border
        {
            // 悬浮块：限宽并居中，宽窗口下不横贯整个画面。默认位置在底部，可拖到别处（见 AttachControlDrag）。
            Style = VelaStyles.OverlayCard, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 960, Margin = new Thickness(16, 0, 16, ControlsBottomInset),
            Padding = new Thickness(16, 6, 12, 6),
            Child = new StackPanel { Spacing = 2, Children = { progressRow, buttons } }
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

    // 菜单

    private void BuildAudioMenu(MenuFlyout menu)
    {
        if (_session.Stream is not { } stream) return;
        // 「关闭」即静音：音轨选择不变（进度上报与记忆的语言不受影响），重新选择任一音轨时取消静音。
        var muted = _controller.Engine.IsMuted;
        menu.Items.Add(Choice("关闭", "audio", muted, () => _controller.Engine.SetMuted(true)));
        foreach (var audio in stream.MediaSource.AudioStreams)
        {
            var index = audio.Index;
            menu.Items.Add(TrackChoice(audio, "audio", !muted && index == _session.AudioIndex, () =>
            {
                _controller.Engine.SetMuted(false);
                _ = _session.SelectAudioAsync(index);
            }));
        }
    }

    private void BuildSubtitleMenu(MenuFlyout menu)
    {
        if (_session.Stream is not { } stream) return;
        menu.Items.Add(Choice("关闭", "subtitle", _session.SubtitleIndex is null, () => _ = _session.SelectSubtitleAsync(null)));
        foreach (var subtitle in stream.MediaSource.SubtitleStreams)
        {
            var index = subtitle.Index;
            menu.Items.Add(TrackChoice(subtitle, "subtitle", index == _session.SubtitleIndex, () => _ = _session.SelectSubtitleAsync(index)));
        }
        if (_session.HasServerItem) menu.Items.Add(Item("在线搜索字幕…", () => _ = SearchSubtitlesAsync()));
        menu.Items.Add(new MenuFlyoutSeparator());

        // 字号与位置写入播放偏好（对之后的播放同样生效），并立即应用到当前内核；服务器烧录进画面的字幕不受影响。
        var size = new MenuFlyoutSubItem { Text = "字号" };
        foreach (var (scale, title) in ((double, string)[])[(0.8, "小"), (1.0, "标准"), (1.25, "大"), (1.5, "特大"), (2.0, "最大")])
        {
            size.Items.Add(Choice(title, "subtitle-size", Math.Abs(_preferences.SubtitleScale - scale) < 0.01, () =>
            {
                _preferences.SubtitleScale = scale;
                _session.ApplyDisplayPreferences();
            }));
        }
        menu.Items.Add(size);
        var position = new MenuFlyoutSubItem { Text = "位置" };
        foreach (var (offset, title) in ((double, string)[])[(0, "底部（默认）"), (40, "稍高"), (80, "较高"), (140, "更高"), (200, "最高")])
        {
            position.Items.Add(Choice(title, "subtitle-position", Math.Abs(_preferences.SubtitleBottomOffset - offset) < 0.5, () =>
            {
                _preferences.SubtitleBottomOffset = offset;
                _session.ApplyDisplayPreferences();
            }));
        }
        menu.Items.Add(position);

        // 延迟只对本次播放有效。内核渲染的字幕由内核计时，应用绘制的字幕由字幕轨计时。
        (double Current, Action<double> Set)? delay = _controller.Engine is ISubtitleRendering renderer
            ? (renderer.SubtitleDelay, value => renderer.SubtitleDelay = value)
            : _controller.SubtitleTrack is { } track ? (track.Delay, value => track.Delay = value) : null;
        if (delay is not { } access) return;
        var (current, set) = access;
        var timing = new MenuFlyoutSubItem { Text = $"延迟（{current:+0.0;-0.0;0} 秒）" };
        timing.Items.Add(Item("延后 0.5 秒", () => set(current + 0.5)));
        timing.Items.Add(Item("提前 0.5 秒", () => set(current - 0.5)));
        var reset = Item("重置", () => set(0));
        reset.IsEnabled = Math.Abs(current) > 0.001;
        timing.Items.Add(reset);
        menu.Items.Add(timing);
    }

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

    private void BuildQualityMenu(MenuFlyout menu)
    {
        foreach (var quality in QualityOption.All)
        {
            menu.Items.Add(Choice(quality.Label, "quality", quality == _session.Quality, () => _ = _session.SelectQualityAsync(quality)));
        }
    }

    private void BuildSpeedMenu(MenuFlyout menu)
    {
        foreach (var rate in (double[])[0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3, 4])
        {
            menu.Items.Add(Choice($"{rate:0.##}×", "speed", Math.Abs(_controller.Engine.Rate - rate) < 0.001, () => _controller.SetRate(rate)));
        }
    }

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
            // 只列当前季，长篇剧集全列出来菜单过长；跨季用上一集 / 下一集或回详情页。
            var episodes = new MenuFlyoutSubItem { Text = "选集" };
            foreach (var episode in _session.Episodes.Where(candidate => candidate.SeasonId == playing.SeasonId))
            {
                var title = episode.IndexNumber is { } number ? $"{number}. {episode.Name}" : episode.Name;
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

    /// <summary>播放信息：播放方式、原因、片源参数与内核诊断。只读条目，点击不做任何事。</summary>
    private void BuildInfoMenu(MenuFlyout menu)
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
        foreach (var (name, value) in lines) menu.Items.Add(new MenuFlyoutItem { Text = $"{name}：{value}" });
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

    /// <summary>
    /// 音轨 / 字幕菜单项：主文字为中文语言名（无法识别时为原始标题），原始标题、参数与默认 / 外挂等标记放在右侧的灰色说明里
    /// （与详情页的轨道选择一致，见 <see cref="MediaFormat.StreamTexts"/>）。
    /// </summary>
    private RadioMenuFlyoutItem TrackChoice(MediaStreamInfo stream, string group, bool isChecked, Action click)
    {
        // 图形字幕：mpv 自己渲染，系统内核需要服务器烧录进画面。
        var (primary, secondary) = MediaFormat.StreamTexts(stream, _controller.Engine is ISubtitleRendering ? "图形字幕" : "图形字幕 · 服务器烧录");
        var item = Choice(primary, group, isChecked, click);
        if (secondary.Length > 0) item.KeyboardAcceleratorTextOverride = secondary;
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

        var showControls = _controller.ControlsVisible && !_controller.IsLocked;
        _controls.Opacity = showControls ? 1 : 0;
        _controls.IsHitTestVisible = showControls;
        UpdateCursor(showControls);
        UpdateOsd(showControls);
        UpdateScrubPreview();
        // 拖动 / 缩放累积的 VR 视角变化按刷新节拍（100 ms）交给内核：每次更新都要重新加载着色器，不宜逐事件应用。
        _controller.FlushVr();

        static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in _seekButtons) button.Visibility = Shown(_preferences.ButtonSeek);
        // 窄窗口（小窗）里只保留播放、快退快进、音量、音轨、字幕、更多与全屏。
        _previousButton.Visibility = _nextButton.Visibility = Shown(_preferences.ButtonSwitchMedia && !_compactControls);
        _playButton.Visibility = Shown(_preferences.ButtonPlayPause);
        if (_speedButton is not null) _speedButton.Visibility = Shown(_preferences.ButtonSpeed && !_compactControls);
        _infoButton.Visibility = _qualityButton.Visibility = Shown(!_compactControls);

        var position = _controller.ScrubTime ?? engine.CurrentTime;
        _syncingProgress = true;
        _progress.Maximum = Math.Max(engine.Duration, 1);
        _progress.IsEnabled = engine.Duration > 0;
        if (!_draggingProgress) _progress.Value = Math.Min(position, _progress.Maximum);
        _buffered.Maximum = _progress.Maximum;
        _buffered.Value = Math.Min(engine.BufferedTime, _buffered.Maximum);
        _syncingProgress = false;
        _positionText.Text = Clock(position);
        _durationText.Text = _preferences.ProgressTimeMode == ProgressTimeMode.Remaining && engine.Duration > 0
            ? "-" + Clock(engine.Duration - position)
            : Clock(engine.Duration);

        ((FontIcon)_playButton.Content).Glyph = _controller.IsPlaying ? "" : "";
        _previousButton.IsEnabled = _session.PreviousItem is not null;
        _nextButton.IsEnabled = _session.NextItem is not null;
        var hasStream = _session.Stream is not null;
        // 只有一条音轨时菜单里仍有「关闭」可选。
        _audioButton.IsEnabled = hasStream && _session.Stream!.MediaSource.AudioStreams.Count > 0;
        _subtitleButton.IsEnabled = hasStream && _session.Stream!.MediaSource.SubtitleStreams.Count > 0;
        _qualityButton.IsEnabled = hasStream;

        Show(_subtitleBox, _subtitleText, _controller.CurrentSubtitleText());
        _subtitleText.FontSize = 26 * _preferences.SubtitleScale;
        _subtitleBox.Margin = new Thickness(0, 0, 0, 48 + _preferences.SubtitleBottomOffset);
        Show(_hudBox, _hudText, HudText(_controller.Hud));
        Show((Border)_scrubText.Parent, _scrubText, _controller.ScrubTime is { } scrub
            ? $"{Clock(scrub)}  {(scrub >= _controller.ScrubOrigin ? "+" : "−")}{Clock(Math.Abs(scrub - _controller.ScrubOrigin))}"
            : null);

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
        if (_controller.ScrubTime is not { } scrub || _preferences.ScrubPreview == ScrubPreviewMode.Off)
        {
            // 拖动结束：清掉当前帧（缓存保留，下次拖回同一位置直接命中）。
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

        if (_preferences.ScrubPreview == ScrubPreviewMode.Fullscreen)
        {
            _previewBox.HorizontalAlignment = HorizontalAlignment.Stretch;
            _previewBox.VerticalAlignment = VerticalAlignment.Stretch;
            _previewBox.Margin = new Thickness(0);
            _previewImage.Width = double.NaN;
        }
        else
        {
            const double width = 240, gap = 12;
            // 进度条在窗口内的位置：预览框的中线对准拖动位置，并留在窗口两侧 8 DIP 以内。
            var bar = _progress.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, _progress.ActualWidth, _progress.ActualHeight));
            var fraction = _progress.Maximum > 0 ? Math.Clamp(scrub / _progress.Maximum, 0, 1) : 0;
            var left = Math.Clamp(bar.X + bar.Width * fraction - width / 2, 8, Math.Max(8, root.ActualWidth - width - 8));
            _previewBox.HorizontalAlignment = HorizontalAlignment.Left;
            _previewBox.VerticalAlignment = VerticalAlignment.Bottom;
            _previewBox.Margin = new Thickness(left, 0, 0, Math.Max(0, root.ActualHeight - bar.Y) + gap);
            _previewImage.Width = width;
        }
        _previewBox.Visibility = Visibility.Visible;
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
        if (_controller.IsLocked) return;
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

    /// <summary>滚轮 / 触控板：每累计一步快进或快退一次（向上 / 向右为快进）。</summary>
    private void OnWheel(object sender, PointerRoutedEventArgs args)
    {
        if (_controller.IsLocked) return;
        var properties = args.GetCurrentPoint(null).Properties;
        if (_controller.VrEnabled && args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control))
        {
            // VR 转平面：Ctrl + 滚轮缩放视场角，向上放大。每格 10%。
            _controller.ZoomVr(properties.MouseWheelDelta > 0 ? 1.1 : 1 / 1.1);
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

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // 菜单或对话框打开时按键归它们（Esc 关菜单、空格 / 方向键选项）；这里是隧道事件，不让开就会先被播放器处理，
        // 例如 Esc 在关菜单的同时关掉播放器。悬停提示也是弹出层，不算在内。
        if (Content.XamlRoot is { } root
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

    private async Task CaptureAsync()
    {
        var path = await _session.CaptureScreenshotAsync();
        _controller.ShowMessage(path is null ? "当前内核或画面无法截图" : $"截图已保存到 {path}", seconds: 2.5);
    }
}
