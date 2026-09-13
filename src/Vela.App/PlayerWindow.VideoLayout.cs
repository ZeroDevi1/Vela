using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private enum VideoFit { Fit, Fill, Width }
    private VideoFit _videoFit;
    private double _videoWidthFraction = 1;
    private bool _videoLayoutDialogOpen;
    private bool _videoLayoutPending;

    private async void VideoLayoutClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _videoLayoutDialogOpen || _player is null || _item.Type is "Audio" or "AudioBook") return;
        _videoLayoutDialogOpen = true;
        var player = _player;
        try
        {
            var mode = new ComboBox { Header = "画面适配", ItemsSource = new[] { "完整适应", "裁切填充", "按宽度" }, SelectedIndex = (int)_videoFit, HorizontalAlignment = HorizontalAlignment.Stretch };
            var width = new Slider { Header = "占窗口宽度（%）", Minimum = 50, Maximum = 200, StepFrequency = 1, Value = _videoWidthFraction * 100, IsEnabled = _videoFit == VideoFit.Width };
            mode.SelectionChanged += (_, _) => width.IsEnabled = mode.SelectedIndex == (int)VideoFit.Width;
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(mode); content.Children.Add(width);
            content.Children.Add(new TextBlock { Text = "保持原画面比例。填充及放大可能裁切边缘；选择完整适应可恢复全部画面。设置用于当前播放窗口。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "画面大小", Content = content, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || !_loaded || !ReferenceEquals(player, _player)) return;
            var previous = (_videoFit, _videoWidthFraction);
            try
            {
                _videoFit = (VideoFit)mode.SelectedIndex;
                _videoWidthFraction = width.Value / 100;
                ApplyVideoLayout(requireDimensions: true);
            }
            catch
            {
                (_videoFit, _videoWidthFraction) = previous;
                ApplyVideoLayout();
                ShowQueueStatus("画面大小未能应用，已恢复原设置。", InfoBarSeverity.Warning);
            }
        }
        catch (Exception error) { ShowFailure(error); }
        finally { _videoLayoutDialogOpen = false; }
    }

    private void ApplyVideoLayout(bool requireDimensions = false)
    {
        if (_player is null || !_loaded || _item.Type is "Audio" or "AudioBook") return;
        double zoom = 0;
        if (_videoFit == VideoFit.Width)
        {
            if (VideoPanel.ActualWidth <= 0 || VideoPanel.ActualHeight <= 0) return;
            // file-loaded 可早于首帧输出；等待引擎提供真实尺寸，不能猜测 16:9 或终止起播。
            if (!double.TryParse(_player.GetText("dwidth"), CultureInfo.InvariantCulture, out var width) ||
                !double.TryParse(_player.GetText("dheight"), CultureInfo.InvariantCulture, out var height) ||
                !double.TryParse(_player.GetText("video-out-params/rotate"), CultureInfo.InvariantCulture, out var rotation))
            {
                _videoLayoutPending = true;
                if (requireDimensions) throw new InvalidDataException("无法读取实际视频尺寸。");
                return;
            }
            zoom = PlaybackVideoLayout.WidthZoom(VideoPanel.ActualWidth * VideoPanel.CompositionScaleX, VideoPanel.ActualHeight * VideoPanel.CompositionScaleY,
                width, height, rotation, _videoWidthFraction);
        }
        _player.Command("set", "keepaspect", "yes");
        _player.Command("set", "panscan", _videoFit == VideoFit.Fill ? "1" : "0");
        _player.Command("set", "video-zoom", zoom.ToString(CultureInfo.InvariantCulture));
        _videoLayoutPending = false;
    }
}
