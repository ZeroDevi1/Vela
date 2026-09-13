using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private Task _monitorBrightnessTask = Task.CompletedTask;
    private CancellationTokenSource? _monitorBrightnessCancellation;

    private async void MonitorBrightnessClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || _failed || !_loaded || _audioOutputBusy || !_monitorBrightnessTask.IsCompleted || !_videoLayoutTask.IsCompleted) return;
        _monitorBrightnessTask = ShowMonitorBrightnessAsync();
        await _monitorBrightnessTask;
    }

    private async Task ShowMonitorBrightnessAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _monitorBrightnessCancellation = cancellation;
        try
        {
            var actual = await MonitorBrightnessDialog.ShowAsync(this, _root, cancellation.Token);
            if (actual is { } value && !_closed)
            {
                _status.Severity = InfoBarSeverity.Informational;
                _status.Message = $"显示器亮度已回读为 {value:0.#}%。";
                _status.IsOpen = true;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_closed)
            {
                _status.Severity = InfoBarSeverity.Warning;
                _status.Message = $"显示器亮度操作未完成（{error.GetType().Name}）。请查看显示器菜单或 Windows 显示设置。";
                _status.IsOpen = true;
            }
        }
        finally { _monitorBrightnessCancellation = null; }
    }
}
