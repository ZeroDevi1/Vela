using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private readonly DispatcherTimer _chromeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTimeOffset _lastInteraction = DateTimeOffset.UtcNow;
    private bool _overTransport;
    private bool _keyboardNavigation;

    /// <summary>浮层不参与视频尺寸测量；菜单、暂停、错误和键盘操作期间保持可见。</summary>
    private void InitializePlayerChrome()
    {
        InitializeHoldSpeed();
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PlayerPointerMoved), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PlayerPointerMoved), true);
        TransportPanel.PointerEntered += (_, _) => { _overTransport = true; RevealPlayerChrome(); };
        TransportPanel.PointerExited += (_, _) => _overTransport = false;
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerKeyDown), true);
        _chromeTimer.Tick += (_, _) =>
        {
            if (_closed || _controlsLocked) return;
            var keepVisible = !_loaded || _paused || _switchingEpisode || PlaybackStatus.IsOpen ||
                _item.Type is "Audio" or "AudioBook" || _overTransport || _keyboardNavigation ||
                _seekTimer.IsEnabled || HasPlaybackPopup();
            var visible = keepVisible || DateTimeOffset.UtcNow - _lastInteraction < TimeSpan.FromSeconds(3);
            TransportPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            PlayerHeading.Visibility = visible && AppWindow.Presenter.Kind != AppWindowPresenterKind.CompactOverlay ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) StopPreview();
            var fullscreen = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
            FullscreenGlyph.Glyph = fullscreen ? "\uE73F" : "\uE740";
            AutomationProperties.SetName(FullscreenButton, fullscreen ? "退出全屏" : "全屏");
            ToolTipService.SetToolTip(FullscreenButton, fullscreen ? "退出全屏（Esc）" : "全屏（F）");
        };
        Root.SizeChanged += (_, _) => UpdateTransportLayout();
        AppWindow.Changed += (_, args) => { if (args.DidPresenterChange) UpdateTransportLayout(); };
        TransportPanel.SizeChanged += (_, _) =>
        {
            var margin = new Thickness(24, 0, 24, TransportPanel.ActualHeight + 40);
            SeekPreview.Margin = SkipSegmentButton.Margin = margin;
        };
        Root.Loaded += (_, _) => { UpdateTransportLayout(); _chromeTimer.Start(); };
        Root.Loaded += (_, _) => VideoInteraction.Focus(FocusState.Programmatic);
        AppWindow.TitleBar.BackgroundColor = Microsoft.UI.Colors.Black;
        AppWindow.TitleBar.ForegroundColor = Microsoft.UI.Colors.White;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Black;
        AppWindow.TitleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
    }

    private bool HasPlaybackPopup() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
        .Any(popup => popup.Child is not ToolTip);

    private void UpdateTransportLayout()
    {
        var mini = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
        LeftPlaybackTools.Visibility = SpeedButton.Visibility = MediaInformationButton.Visibility = MoreOptionsButton.Visibility = CacheStatus.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        RewindButton.Visibility = ForwardButton.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(MiniPlayerButton, mini ? "返回普通窗口（Esc / M）" : "迷你播放器（M）");
        AutomationProperties.SetName(MiniPlayerButton, mini ? "返回普通窗口" : "迷你播放器");
        if (mini)
        {
            PlayerHeading.Visibility = Visibility.Collapsed;
            Grid.SetRow(PrimaryPlaybackTools, 0); Grid.SetColumn(PrimaryPlaybackTools, 0); Grid.SetColumnSpan(PrimaryPlaybackTools, 2);
            Grid.SetRow(RightPlaybackTools, 0); Grid.SetColumn(RightPlaybackTools, 2); Grid.SetColumnSpan(RightPlaybackTools, 1);
            PrimaryPlaybackTools.HorizontalAlignment = HorizontalAlignment.Left;
            return;
        }
        var narrow = Root.ActualWidth < 820;
        var compact = Root.ActualWidth < 540;
        Grid.SetRow(LeftPlaybackTools, narrow ? 1 : 0);
        Grid.SetRow(RightPlaybackTools, compact ? 2 : narrow ? 1 : 0);
        Grid.SetColumn(RightPlaybackTools, compact ? 0 : 2);
        Grid.SetColumnSpan(RightPlaybackTools, compact ? 3 : 1);
        Grid.SetColumn(PrimaryPlaybackTools, narrow ? 0 : 1);
        Grid.SetColumnSpan(PrimaryPlaybackTools, narrow ? 3 : 1);
        PrimaryPlaybackTools.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private void RevealPlayerChrome()
    {
        _lastInteraction = DateTimeOffset.UtcNow;
        if (_controlsLocked) return;
        TransportPanel.Visibility = Visibility.Visible;
        PlayerHeading.Visibility = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PlayerPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _keyboardNavigation = false;
        RevealPlayerChrome();
    }

    private void PlayerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        _keyboardNavigation = e.Key == VirtualKey.Tab;
        for (var current = e.OriginalSource as DependencyObject; current is not null && current != Root; current = VisualTreeHelper.GetParent(current))
            if (current == TransportPanel) { _keyboardNavigation = true; break; }
        RevealPlayerChrome();
        if (e.Handled || _closed || HasPlaybackPopup()) return;
        if (_controlsLocked)
        {
            if (e.Key is VirtualKey.L or VirtualKey.Escape) SetControlsLocked(false);
            e.Handled = e.Key != VirtualKey.Tab;
            return;
        }
        if (e.Key == VirtualKey.Escape && AppWindow.Presenter.Kind is AppWindowPresenterKind.FullScreen or AppWindowPresenterKind.CompactOverlay)
        {
            SetPlayerPresenter(AppWindowPresenterKind.Overlapped);
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.F)
        {
            FullscreenClicked(FullscreenButton, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        // 滑块、按钮与组合框先处理自己的按键，避免调整音量时触发跳转。
        if (e.OriginalSource is DependencyObject source)
        {
            for (var current = source; current is not null && current != Root; current = VisualTreeHelper.GetParent(current))
                if (current is Control && current != VideoInteraction) return;
        }
        switch (e.Key)
        {
            case VirtualKey.L when _loaded && !_switchingEpisode:
                SetControlsLocked(true); break;
            case VirtualKey.H when CanHoldSpeed():
                if (!_holdKey && _holdPointer is null) { _holdKey = true; BeginHoldSpeed(); }
                break;
            case VirtualKey.M:
                MiniPlayerClicked(MiniPlayerButton, new RoutedEventArgs()); break;
            case VirtualKey.Space when PauseButton.IsEnabled:
                PauseClicked(PauseButton, new RoutedEventArgs()); break;
            case VirtualKey.Left when RewindButton.IsEnabled:
                RewindClicked(RewindButton, new RoutedEventArgs()); break;
            case VirtualKey.Right when ForwardButton.IsEnabled:
                ForwardClicked(ForwardButton, new RoutedEventArgs()); break;
            default: return;
        }
        e.Handled = true;
    }

    private void MiniPlayerClicked(object sender, RoutedEventArgs e) => SetPlayerPresenter(
        AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.CompactOverlay);

    private void SetPlayerPresenter(AppWindowPresenterKind kind)
    {
        if (_closed) return;
        try { AppWindow.SetPresenter(kind); UpdateTransportLayout(); RevealPlayerChrome(); }
        catch { ShowQueueStatus("窗口模式切换失败，当前播放会话保留。", InfoBarSeverity.Error); }
    }

    private void VideoTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_controlsLocked) { e.Handled = true; return; }
        RevealPlayerChrome();
        // 单击只唤出控制层并交还快捷键焦点，双击全屏不会顺带切换播放状态。
        VideoInteraction.Focus(FocusState.Pointer);
    }

    private void VideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_controlsLocked || !_playerGesturesEnabled) { e.Handled = true; return; }
        RevealPlayerChrome();
        FullscreenClicked(FullscreenButton, new RoutedEventArgs());
        e.Handled = true;
    }

    private void UpdatePauseAppearance(bool ended, bool paused)
    {
        PauseGlyph.Glyph = ended ? "\uE72C" : paused ? "\uE768" : "\uE769";
        var label = ended ? "重新播放" : paused ? "继续播放" : "暂停";
        AutomationProperties.SetName(PauseButton, label);
        ToolTipService.SetToolTip(PauseButton, label + "（空格）");
    }

    private void UpdateMediaTitle()
    {
        var metadata = _item.Metadata;
        var episode = metadata.IndexNumber is { } index
            ? metadata.ParentIndexNumber is { } season ? $"S{season}E{index} · " : $"第 {index} 集 · "
            : "";
        MediaTitle.Text = _item.Type == "Episode" && !string.IsNullOrWhiteSpace(metadata.SeriesName)
            ? $"{metadata.SeriesName} · {episode}{_item.Name}" : _item.Name;
    }

    private static string FormatPlaybackTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Max(0, seconds) : 0);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }
}
