using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private string _audioDevice = "auto";
    private bool _audioDeviceUnavailable;
    private const string AudioDeviceUnavailableMessage = "保存的音频设备当前不可用，播放已暂停。请在“音频输出”中选择设备；直接继续播放将使用默认输出。";

    private async void AudioOutputClicked(object sender, RoutedEventArgs args)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _player is null || _playbackSettingsBusy || _qualityDialogOpen) return;
        _playbackSettingsBusy = true;
        var player = _player;
        string? original = null;
        var applied = false;
        var saved = false;
        try
        {
            original = player.GetText("audio-device") ?? throw new InvalidDataException("无法读取当前音频输出。");
            var devices = PlayerAudioOutput.ReadDevices(player);
            var choice = new ComboBox { Header = "音频输出设备", ItemsSource = devices, DisplayMemberPath = "Name",
                SelectedItem = devices.FirstOrDefault(device => device.Id == _audioDevice) ?? devices.First(device => device.Id == "auto"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(choice);
            content.Children.Add(new TextBlock { Text = "选择保存到本机，在线与离线播放共用。切换设备可能短暂中断声音；不会修改 Windows 默认设备或系统音量。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "音频输出", Content = content, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || !ReferenceEquals(player, _player)) return;
            var selected = ((AudioOutputDevice)choice.SelectedItem).Id;
            if (!PlayerAudioOutput.ReadDevices(player).Any(device => device.Id == selected)) throw new InvalidOperationException("所选设备已移除。");
            applied = true;
            player.Command("set", "audio-device", selected);
            await _playbackPreferences.UpdateAsync(current => current with { AudioDevice = selected });
            _audioDevice = selected;
            _audioDeviceUnavailable = false;
            saved = true;
            ShowQueueStatus("音频输出设备已保存。", InfoBarSeverity.Informational);
        }
        catch (Exception error)
        {
            if (applied && !saved && !_closed && ReferenceEquals(player, _player) && original is not null)
            {
                try
                {
                    if (!PlayerAudioOutput.Apply(player, original))
                    {
                        _audioDeviceUnavailable = true;
                        ShowQueueStatus(AudioDeviceUnavailableMessage, InfoBarSeverity.Warning);
                        return;
                    }
                }
                catch (Exception restoreError) { ShowFailure(restoreError); return; }
            }
            ShowQueueStatus($"音频输出未能应用或保存（{error.GetType().Name}），请重新选择。", InfoBarSeverity.Warning);
        }
        finally { _playbackSettingsBusy = false; }
    }
}
