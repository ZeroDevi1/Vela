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
    /// <summary>鼠标离开视频窗口的时间；重新进入时清空，以独立的350 毫秒延迟收起控件。</summary>
    private DateTimeOffset? _pointerExitedAt;
    /// <summary>每 100 毫秒检查显示状态；隐藏时间的调度误差最多约一个检查周期。</summary>
    private readonly DispatcherTimer _chromeTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DateTimeOffset _lastInteraction = DateTimeOffset.UtcNow;
    private bool _overTransport;
    private bool _keyboardNavigation;

    /// <summary>浮层不参与视频尺寸测量；空闲一秒收起，离开窗口 350 毫秒收起，菜单和键盘操作期间保持可见。</summary>
    private void InitializePlayerChrome()
    {
        InitializeHoldSpeed();
        Root.PointerExited += PlayerPointerExited;
        Root.PointerEntered += PlayerPointerEntered;
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PlayerPointerMoved), true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PlayerPointerMoved), true);
        TransportPanel.PointerEntered += (_, _) => { _overTransport = true; RevealPlayerChrome(); };
        TransportPanel.PointerExited += (_, _) => _overTransport = false;
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerKeyDown), true);
        _chromeTimer.Tick += (_, _) =>
        {
            if (_closed || _controlsLocked) return;
            var keepVisible = !_loaded || _switchingEpisode || PlaybackStatus.IsOpen ||
                _item.Type is "Audio" or "AudioBook" || _overTransport || _keyboardNavigation ||
                _seekTimer.IsEnabled || HasPlaybackPopup();
            // 离开视频区域后，暂停或残留的控件悬浮状态不能无限保持浮层；菜单和拖动仍受保护。
            var visible = _pointerExitedAt is { } exited && _item.Type is not "Audio" and not "AudioBook"
                ? HasPlaybackPopup() || _seekTimer.IsEnabled || DateTimeOffset.UtcNow - exited < TimeSpan.FromMilliseconds(350)
                : keepVisible || DateTimeOffset.UtcNow - _lastInteraction < TimeSpan.FromMilliseconds(1000);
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

    /// <summary>鼠标真正越过根区域边界时开始350 毫秒隐藏倒计时，忽略子控件间的移动。</summary>
    /// <param name="sender">视频窗口根元素。</param>
    /// <param name="e">指针退出坐标。</param>
    private void PlayerPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // 根坐标排除画面与覆盖控件之间的内部切换。
        var point = e.GetCurrentPoint(Root).Position;
        if (point.X >= 0 && point.Y >= 0 && point.X < Root.ActualWidth && point.Y < Root.ActualHeight) return;
        _pointerExitedAt = DateTimeOffset.UtcNow;
        _overTransport = false;
        _keyboardNavigation = false;
    }

    /// <summary>重新进入视频区域时取消退出倒计时并显示控件。</summary>
    /// <param name="sender">视频窗口根元素。</param>
    /// <param name="e">指针进入事件。</param>
    private void PlayerPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerExitedAt = null;
        RevealPlayerChrome();
    }

    private bool HasPlaybackPopup() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
        .Any(popup => popup.Child is not ToolTip);

    /// <summary>宽窗口保持一行按钮，窄窗口分两行；迷你模式仅保留播放和窗口按钮。</summary>
    private void UpdateTransportLayout()
    {
        // 以实际 DIP 宽度判断可容纳的按钮，避免全屏和高 DPI 使用不同布局规则。
        var mini = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
        var narrow = Root.ActualWidth < 1040;
        LeftPlaybackTools.Visibility = SpeedButton.Visibility = MediaInformationButton.Visibility = MoreOptionsButton.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        CacheStatus.Visibility = Visibility.Collapsed;
        RewindButton.Visibility = ForwardButton.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        VideoLayoutButton.Visibility = ChaptersButton.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        QualityButton.Visibility = !mini && _item.Type is "Movie" or "Episode" or "Video" ? Visibility.Visible : Visibility.Collapsed;
        EpisodeListButton.Visibility = !mini && _item.Type == "Episode" && !string.IsNullOrEmpty(_item.Metadata.SeriesId) ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(MiniPlayerButton, mini ? "返回普通窗口（Esc / M）" : "迷你播放器（M）");
        AutomationProperties.SetName(MiniPlayerButton, mini ? "返回普通窗口" : "迷你播放器");
        Grid.SetRow(PrimaryPlaybackTools, 0); Grid.SetColumn(PrimaryPlaybackTools, 0); Grid.SetColumnSpan(PrimaryPlaybackTools, mini ? 2 : 1);
        PrimaryPlaybackTools.HorizontalAlignment = HorizontalAlignment.Left;
        LeftPlaybackTools.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grid.SetRow(LeftPlaybackTools, narrow ? 1 : 0); Grid.SetColumn(LeftPlaybackTools, narrow ? 0 : 1);
        Grid.SetRow(RightPlaybackTools, narrow && !mini ? 1 : 0); Grid.SetColumn(RightPlaybackTools, narrow && !mini ? 1 : 2);
        Grid.SetColumnSpan(RightPlaybackTools, narrow && !mini ? 2 : 1);
        // 更小的普通窗口允许右侧入口横向滚动，保持按钮可达。
        RightPlaybackTools.MaxWidth = Math.Max(160, Root.ActualWidth - (narrow ? 200 : 430));
        if (mini) PlayerHeading.Visibility = Visibility.Collapsed;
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
        if (_controlsLocked) { e.Handled = true; return; }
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
