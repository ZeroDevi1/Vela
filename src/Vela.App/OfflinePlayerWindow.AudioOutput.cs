using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private bool _audioOutputBusy;

    private async Task ShowAudioOutputAsync()
    {
        if (_closed || _failed || !_loaded || _player is null || _audioOutputBusy || !_monitorBrightnessTask.IsCompleted || !_videoLayoutTask.IsCompleted) return;
        _audioOutputBusy = true;
        var player = _player;
        string? original = null;
        var applied = false;
        var saved = false;
        try
        {
            original = player.GetText("audio-device") ?? throw new InvalidDataException("无法读取音频输出。");
            var devices = PlayerAudioOutput.ReadDevices(player);
            var choice = new ComboBox { Header = "音频输出设备", ItemsSource = devices, DisplayMemberPath = "Name",
                SelectedItem = devices.FirstOrDefault(device => device.Id == original), HorizontalAlignment = HorizontalAlignment.Stretch };
            var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = ElementTheme.Dark, Title = "音频输出（在线和离线共用）",
                Content = choice, PrimaryButtonText = "应用并保存", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _failed || !ReferenceEquals(player, _player)) return;
            if (choice.SelectedItem is not AudioOutputDevice selected || !PlayerAudioOutput.ReadDevices(player).Any(device => device.Id == selected.Id))
                throw new InvalidOperationException("所选设备已移除。");
            var store = new PlaybackPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "playback-cache.json"));
            if (_closed || _failed || !ReferenceEquals(player, _player)) return;
            applied = true;
            player.Command("set", "audio-device", selected.Id);
            await store.UpdateAsync(current => current with { AudioDevice = selected.Id });
            saved = true;
            _audioDeviceUnavailable = false;
            if (!_closed) { _status.IsOpen = true; _status.Severity = InfoBarSeverity.Informational; _status.Message = "音频输出已保存。"; }
        }
        catch (Exception error)
        {
            if (applied && !saved && !_closed && ReferenceEquals(player, _player) && original is not null)
            {
                try { _audioDeviceUnavailable = !PlayerAudioOutput.Apply(player, original); }
                catch { Fail("恢复原音频输出失败，请重新打开本地文件。"); return; }
            }
            if (!_closed)
            {
                _status.IsOpen = true; _status.Severity = InfoBarSeverity.Warning;
                _status.Message = _audioDeviceUnavailable ? "音频设备不可用，播放已暂停。请重新选择设备；直接继续将使用默认输出。"
                    : $"音频输出未能应用或保存（{error.GetType().Name}），请重新选择。";
            }
        }
        finally { _audioOutputBusy = false; }
    }
}
