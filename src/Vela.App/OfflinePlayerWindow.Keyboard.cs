using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private void PlayerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || _closed || VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Count != 0) return;
        if (_controlsLocked)
        {
            if (e.Key is VirtualKey.L or VirtualKey.Escape) SetControlsLocked(false);
            e.Handled = e.Key != VirtualKey.Tab;
            return;
        }
        if (e.Key == VirtualKey.L && _loaded && !_failed) { SetControlsLocked(true); e.Handled = true; return; }
        if (e.Key == VirtualKey.Escape && AppWindow.Presenter.Kind is AppWindowPresenterKind.FullScreen or AppWindowPresenterKind.CompactOverlay)
        {
            SetPlayerPresenter(AppWindowPresenterKind.Overlapped); e.Handled = true; return;
        }
        if (e.Key == VirtualKey.F) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.Key == VirtualKey.M) { ToggleMiniPlayer(); e.Handled = true; return; }
        // 保留滑块、按钮和选择器自己的方向键/空格行为。
        for (var current = e.OriginalSource as DependencyObject; current is not null && current != _root; current = VisualTreeHelper.GetParent(current))
            if (current is Control && current != _videoInput) return;
        if (e.Key == VirtualKey.Space && _pause.IsEnabled) TogglePause();
        else if (e.Key == VirtualKey.Left && _rewind.IsEnabled) Execute(() => SeekRelative(-_seekBackwardSeconds));
        else if (e.Key == VirtualKey.Right && _forward.IsEnabled) Execute(() => SeekRelative(_seekForwardSeconds));
        else return;
        e.Handled = true;
    }

    private void TogglePause() => Execute(() =>
    {
        if (_player!.GetText("pause") == "yes" || _player.GetText("eof-reached") == "yes") AcquirePlaybackFocus();
        if (_player.GetText("eof-reached") == "yes") { _player.Command("seek", "0", "absolute+exact"); _player.Command("set", "pause", "no"); }
        else _player.Command("cycle", "pause");
    });

    private void ToggleFullscreen() => SetPlayerPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);

    private void ToggleMiniPlayer() => SetPlayerPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.CompactOverlay);

    private void SetPlayerPresenter(AppWindowPresenterKind kind)
    {
        if (_closed) return;
        try { AppWindow.SetPresenter(kind); }
        catch
        {
            _status.Severity = InfoBarSeverity.Warning;
            _status.Message = "窗口模式切换失败，当前播放会话保留。";
            _status.IsOpen = true;
        }
    }
}
