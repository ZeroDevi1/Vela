using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private Task _monitorBrightnessTask = Task.CompletedTask;

    private async void MonitorBrightnessClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || !_monitorBrightnessTask.IsCompleted || _playbackSettingsBusy || _qualityDialogOpen) return;
        EndHoldSpeed();
        if (_closed || !_loaded) return;
        _playbackSettingsBusy = true;
        _monitorBrightnessTask = ConfigureMonitorBrightnessAsync();
        await _monitorBrightnessTask;
    }

    private async Task ConfigureMonitorBrightnessAsync()
    {
        try
        {
            var actual = await MonitorBrightnessDialog.ShowAsync(this, Root, _lifetime.Token);
            if (actual is { } value && !_closed) ShowQueueStatus($"显示器亮度已回读为 {value:0.#}%。", InfoBarSeverity.Informational);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_closed) ShowQueueStatus($"显示器亮度操作未完成（{error.GetType().Name}）。设备可能不支持 DDC/CI，请查看显示器菜单或 Windows 显示设置。", InfoBarSeverity.Warning);
        }
        finally { _playbackSettingsBusy = false; }
    }
}
