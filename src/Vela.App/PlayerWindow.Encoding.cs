using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>已向 MPV 提交取流、可能创建了服务器编码的会话；领取清理任务时置空以防重复停止。</summary>
    private (PlaybackOffer Offer, PlaybackSource Source)? _activeEncoding;
    /// <summary>当前会话编码清理任务；切换和关闭必须等待，客户端在任务完成前不可释放。</summary>
    private Task _encodingStopTask = Task.CompletedTask;

    /// <summary>先等待引擎断开取流，再停止已登记会话；失败显式提示并通知主窗口，不阻断其余资源释放。</summary>
    /// <param name="streamStopped">对应 MPV 的释放任务；即使释放失败仍尝试清理服务器编码。</param>
    /// <returns>本次清理成功或失败已通知后完成；无已登记编码时直接完成。</returns>
    private async Task StopActiveEncodingAsync(Task streamStopped)
    {
        // 在首次 await 前领取旧身份；后续新曲目不会被迟到的清理请求误停。
        var offer = _activeEncoding;
        var client = _client;
        _activeEncoding = null;
        if (offer is null) return;
        try
        {
            try { await streamStopped; }
            finally { await client.StopEncodingAsync(offer.Value.Offer, offer.Value.Source, CancellationToken.None); }
        }
        catch (Exception error)
        {
            var message = $"服务器转码清理失败（{error.GetType().Name}），请检查服务器活动编码。";
            ShowQueueStatus(message, InfoBarSeverity.Warning);
            ReportingFailed?.Invoke(message);
        }
    }
}
