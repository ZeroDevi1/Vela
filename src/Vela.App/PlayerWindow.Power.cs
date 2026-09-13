using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private readonly PlaybackDisplayRequest _displayRequest = new();

    private void UpdateDisplayRequest(bool active)
    {
        if (_displayRequest.Update(active) is not { } error) return;
        var message = $"屏幕保持请求{(active ? "启用" : "释放")}失败（{error.GetType().Name}）。";
        if (_closed) ReportingFailed?.Invoke(message);
        else ShowQueueStatus(message, InfoBarSeverity.Warning);
    }
}
