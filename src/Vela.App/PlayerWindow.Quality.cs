using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private sealed record PlaybackReconfiguration(VideoPlaybackRequest Video, PlaybackTrackSelection Tracks, PlaybackTrackSelection? Remember = null);
    private bool _resumePaused;
    private bool _qualityDialogOpen;

    private async void QualityClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy) return;
        _qualityDialogOpen = true;
        try
        {
            int?[] bitrates = [null, 20_000_000, 8_000_000, 4_000_000, 2_000_000];
            var bitrate = new ComboBox { Header = "码率上限", ItemsSource = bitrates.Select(value => value is null ? "原质量 · 不限制" : $"{value / 1_000_000} Mbps").ToArray(),
                SelectedIndex = Array.IndexOf(bitrates, _offer.VideoRequest.MaxBitrate), HorizontalAlignment = HorizontalAlignment.Stretch };
            var compatible = new CheckBox { Content = "兼容视频（服务器转换为 H.264）", IsChecked = _offer.VideoRequest.ForceTranscoding };
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(bitrate);
            content.Children.Add(compatible);
            content.Children.Add(new TextBlock { Text = "应用后继续当前进度；服务器需要允许所选转换方式。", TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "播放画质", Content = content, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _switchingEpisode || bitrate.SelectedIndex < 0) return;
            var request = new VideoPlaybackRequest(bitrates[bitrate.SelectedIndex], compatible.IsChecked == true);
            if (request == _offer.VideoRequest) return;
            _transitionTask = AdvanceEpisodeAsync(reconfigure: new(request, CurrentSourceTracks()));
            await _transitionTask;
        }
        catch (Exception error) { ShowQueueStatus($"画质切换失败（{error.GetType().Name}）。", InfoBarSeverity.Error); }
        finally { _qualityDialogOpen = false; }
    }
}
