using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private string _hardwareDecoding = "auto-safe";

    private async void DecodingClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _player is null || _playbackSettingsBusy || _qualityDialogOpen || _item.Type is "Audio" or "AudioBook") return;
        _playbackSettingsBusy = true;
        var player = _player;
        var previous = _hardwareDecoding;
        var applied = false;
        var saved = false;
        var prefetchDiscarded = false;
        try
        {
            string[] values = ["auto-safe", "no", "d3d11va", "d3d11va-copy"];
            var choice = new ComboBox { Header = "解码偏好", ItemsSource = new[] { "自动", "软件解码", "D3D11VA", "D3D11VA（复制模式）" }, SelectedIndex = Array.IndexOf(values, previous), HorizontalAlignment = HorizontalAlignment.Stretch };
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(choice);
            content.Children.Add(new TextBlock { Text = "切换可能短暂重新加载画面。是否使用硬件解码取决于显卡、驱动和媒体格式；实际方式可在媒体信息中查看。设置保存到本机，下次播放继续使用。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "视频解码", Content = content, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || choice.SelectedIndex < 0 || _closed || _switchingEpisode || !ReferenceEquals(player, _player)) return;
            var selected = values[choice.SelectedIndex];
            if (selected == previous) return;
            prefetchDiscarded = true;
            await DrainPrefetchAsync(discard: true);
            if (_closed || _switchingEpisode || !ReferenceEquals(player, _player)) return;
            EndHoldSpeed();
            if (!_loaded || !ReferenceEquals(player, _player)) return;
            applied = true;
            player.Command("set", "hwdec", selected);
            await _playbackPreferences.UpdateAsync(current => current with { HardwareDecoding = selected });
            _hardwareDecoding = selected;
            saved = true;
            if (!_closed && _player is not null && !ReferenceEquals(player, _player)) _player.Command("set", "hwdec", selected);
            ShowQueueStatus("解码偏好已保存，实际解码方式请查看媒体信息。", InfoBarSeverity.Informational);
        }
        catch (Exception error)
        {
            if (applied && !saved && !_closed && ReferenceEquals(player, _player))
            {
                try { player.Command("set", "hwdec", previous); }
                catch (Exception restoreError) { ShowFailure(restoreError); return; }
            }
            ShowQueueStatus(saved ? $"解码偏好已保存，但当前会话更新失败（{error.GetType().Name}）。" : $"解码偏好未能应用或保存（{error.GetType().Name}），仍使用原设置。", InfoBarSeverity.Warning);
        }
        finally
        {
            if (prefetchDiscarded && !_closed) await DrainPrefetchAsync(discard: true);
            _playbackSettingsBusy = false;
            if (prefetchDiscarded)
            {
                _prefetchAttemptItem = null;
                BeginNextEpisodePrefetch();
            }
        }
    }
}
