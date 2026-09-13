using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private enum VideoFit { Fit, Fill, Width }
    private VideoFit _videoFit;
    private double _videoWidthFraction = 1;
    private bool _videoLayoutPending;
    private Task _videoLayoutTask = Task.CompletedTask;
    private CancellationTokenSource? _videoLayoutCancellation;

    private async void VideoLayoutClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _failed || _player is null || _audioOutputBusy || !_monitorBrightnessTask.IsCompleted || !_videoLayoutTask.IsCompleted) return;
        _videoLayoutTask = ConfigureVideoLayoutAsync();
        await _videoLayoutTask;
    }

    private async Task ConfigureVideoLayoutAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _videoLayoutCancellation = cancellation;
        try
        {
            var mode = new ComboBox { Header = "画面适配", ItemsSource = new[] { "完整适应", "裁切填充", "按宽度" }, SelectedIndex = (int)_videoFit, HorizontalAlignment = HorizontalAlignment.Stretch };
            var width = new Slider { Header = "占窗口宽度（%）", Minimum = 50, Maximum = 200, StepFrequency = 1, Value = _videoWidthFraction * 100, IsEnabled = _videoFit == VideoFit.Width };
            mode.SelectionChanged += (_, _) => width.IsEnabled = mode.SelectedIndex == 2;
            var panel = new StackPanel { Spacing = 16 };
            panel.Children.Add(mode); panel.Children.Add(width);
            panel.Children.Add(new TextBlock { Text = "保持原画面比例。填充和放大可能裁切边缘；完整适应可恢复全部画面。只用于当前播放窗口。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.ActualTheme, Title = "画面大小", PrimaryButtonText = "应用", CloseButtonText = "取消",
                Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, _root.ActualHeight - 200) } };
            using var registration = cancellation.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _failed) return;
            var previous = (_videoFit, _videoWidthFraction);
            try
            {
                _videoFit = (VideoFit)mode.SelectedIndex; _videoWidthFraction = width.Value / 100;
                ApplyVideoLayout(requireDimensions: true);
            }
            catch
            {
                (_videoFit, _videoWidthFraction) = previous;
                ApplyVideoLayout();
                _status.Message = "画面大小未能应用，已恢复原设置。";
                _status.Severity = InfoBarSeverity.Warning; _status.IsOpen = true;
            }
        }
        catch { if (!_closed) Fail("画面设置操作失败，请重新打开文件。"); }
        finally { _videoLayoutCancellation = null; }
    }

    private void ApplyVideoLayout(bool requireDimensions = false)
    {
        if (_closed || !_loaded || _player is null || _task.MediaType is "Audio" or "AudioBook") return;
        double zoom = 0;
        if (_videoFit == VideoFit.Width)
        {
            if (_video.ActualWidth <= 0 || _video.ActualHeight <= 0) { if (requireDimensions) throw new InvalidDataException("画面尺寸尚不可用。"); return; }
            if (!double.TryParse(_player.GetText("dwidth"), CultureInfo.InvariantCulture, out var width) ||
                !double.TryParse(_player.GetText("dheight"), CultureInfo.InvariantCulture, out var height) ||
                !double.TryParse(_player.GetText("video-out-params/rotate"), CultureInfo.InvariantCulture, out var rotation))
            {
                _videoLayoutPending = true;
                if (requireDimensions) throw new InvalidDataException("实际视频尺寸尚不可用。");
                return;
            }
            zoom = PlaybackVideoLayout.WidthZoom(_video.ActualWidth * _video.CompositionScaleX, _video.ActualHeight * _video.CompositionScaleY, width, height, rotation, _videoWidthFraction);
        }
        _player.Command("set", "keepaspect", "yes");
        _player.Command("set", "panscan", _videoFit == VideoFit.Fill ? "1" : "0");
        _player.Command("set", "video-zoom", zoom.ToString(CultureInfo.InvariantCulture));
        _videoLayoutPending = false;
    }
}
