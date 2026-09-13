using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private int _seekBackwardSeconds = 10, _seekForwardSeconds = 10;
    private bool _skipIntroEnabled = true, _chapterMarkersEnabled = true;
    private bool _startMaximized;
    private bool _playerGesturesEnabled = true;
    private bool _progressSeekGestureEnabled = true;
    private bool _volumeBrightnessGesturesEnabled = true;
    private bool _zoomGestureEnabled = true;

    private void UpdateSeekLabels()
    {
        AutomationProperties.SetName(RewindButton, $"后退 {_seekBackwardSeconds} 秒");
        ToolTipService.SetToolTip(RewindButton, $"后退 {_seekBackwardSeconds} 秒（←）");
        AutomationProperties.SetName(ForwardButton, $"前进 {_seekForwardSeconds} 秒");
        ToolTipService.SetToolTip(ForwardButton, $"前进 {_seekForwardSeconds} 秒（→）");
    }

    private async void SeekSettingsClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || _player is null || _switchingEpisode || _playbackSettingsBusy || _qualityDialogOpen) return;
        _playbackSettingsBusy = true;
        var saved = false;
        try
        {
            ComboBox Choice(string header, int value) => new()
            {
                Header = header, ItemsSource = Enumerable.Range(1, 6).Select(x => x * 5).Append(value).Distinct().Order().ToArray(),
                SelectedItem = value, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var backward = Choice("后退间隔（秒）", _seekBackwardSeconds);
            var forward = Choice("前进间隔（秒）", _seekForwardSeconds);
            var hold = new ComboBox { Header = "长按临时倍速", ItemsSource = new double[] { 1.5, 2, 2.5, 3 }, SelectedItem = _holdSpeed, HorizontalAlignment = HorizontalAlignment.Stretch };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(backward); content.Children.Add(forward); content.Children.Add(hold);
            var skipIntro = new CheckBox { Content = "显示片头 / 片尾跳过按钮", IsChecked = _skipIntroEnabled };
            var chapters = new CheckBox { Content = "显示进度条章节标记", IsChecked = _chapterMarkersEnabled };
            content.Children.Add(skipIntro); content.Children.Add(chapters);
            var maximized = new CheckBox { Content = "下次打开播放器时最大化窗口", IsChecked = _startMaximized };
            content.Children.Add(maximized);
            var gestures = new CheckBox { Content = "启用画面手势（双击、长按和滑动）", IsChecked = _playerGesturesEnabled };
            content.Children.Add(gestures);
            var swipeSeek = new CheckBox { Content = "启用水平滑动定位（需开启画面手势）", IsChecked = _progressSeekGestureEnabled };
            content.Children.Add(swipeSeek);
            var vertical = new CheckBox { Content = "启用垂直滑动音量 / 画面亮度（需开启画面手势）", IsChecked = _volumeBrightnessGesturesEnabled };
            content.Children.Add(vertical);
            var pinch = new CheckBox { Content = "启用普通视频双指缩放（需开启画面手势）", IsChecked = _zoomGestureEnabled };
            content.Children.Add(pinch);
            content.Children.Add(new TextBlock { Text = "普通视频双指张开切换裁切填充，合拢恢复完整适应；全景展平的双指视场角控制只受手势总开关控制。也可通过对应设置菜单调整。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(new TextBlock { Text = "右侧上下滑动调整播放器音量，左侧调整视频画面亮度。松开保留本窗口设置，取消恢复；不修改系统音量或显示器亮度。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(new TextBlock { Text = "关闭后仍可点按显示控制条，使用按钮和键盘快捷键（包括 H 临时倍速）。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(new TextBlock { Text = "按钮和方向键使用相同间隔。播放操作保存后立即生效；启动最大化从下次打开在线或离线播放器生效。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
                Title = "播放操作偏好", Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(120, Root.ActualHeight - 200) }, PrimaryButtonText = "保存", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed) return;
            var nextBackward = (int)backward.SelectedItem;
            var nextForward = (int)forward.SelectedItem;
            var nextSkip = skipIntro.IsChecked == true;
            var nextChapters = chapters.IsChecked == true;
            var nextHoldSpeed = (double)hold.SelectedItem;
            var nextMaximized = maximized.IsChecked == true;
            var nextGestures = gestures.IsChecked == true;
            var nextSwipeSeek = swipeSeek.IsChecked == true;
            var nextVertical = vertical.IsChecked == true;
            var nextZoom = pinch.IsChecked == true;
            await _playbackPreferences.UpdateAsync(current => current with
            {
                SeekBackwardSeconds = nextBackward, SeekForwardSeconds = nextForward, SkipIntroEnabled = nextSkip,
                ChapterMarkersEnabled = nextChapters, HoldPlaybackSpeed = nextHoldSpeed, StartMaximized = nextMaximized,
                PlayerGesturesEnabled = nextGestures, ProgressSeekGestureEnabled = nextSwipeSeek, VolumeBrightnessGesturesEnabled = nextVertical, ZoomGestureEnabled = nextZoom
            });
            saved = true;
            _startMaximized = nextMaximized;
            _playerGesturesEnabled = nextGestures;
            _progressSeekGestureEnabled = nextSwipeSeek;
            _volumeBrightnessGesturesEnabled = nextVertical;
            _zoomGestureEnabled = nextZoom;
            if (!_closed && (!nextGestures || !nextSwipeSeek || !nextVertical || !nextZoom)) EndHoldSpeed();
            _holdSpeed = nextHoldSpeed;
            _seekBackwardSeconds = nextBackward; _seekForwardSeconds = nextForward;
            _skipIntroEnabled = nextSkip; _chapterMarkersEnabled = nextChapters;
            if (!_closed) { UpdateSeekLabels(); UpdateSkipSegment(_segmentDuration); RenderChapterMarkers(); }
        }
        catch
        {
            if (!_closed) ShowQueueStatus(saved ? "播放偏好已保存，但控件更新失败，请重新打开播放器。" : "播放偏好保存失败，仍使用原设置。", InfoBarSeverity.Error);
        }
        finally { _playbackSettingsBusy = false; }
    }
}
