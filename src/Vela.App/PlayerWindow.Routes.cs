using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private (ServerAccount Account, AccountStore Store)? _pendingPlaybackRoute;
    private long _routeRevision;
    private Task _routeTask = Task.CompletedTask;
    private bool _playbackStarted;

    /// <summary>接收同账号视频的新线路；与切集/设置串行，最后一次请求优先。返回 true 表示接收请求，不表示已经恢复画面。</summary>
    /// <param name="account">浏览页已核验并提交的同账号线路；不同账号、用户、设备或协议拒绝。</param>
    /// <param name="store">凭据事实源；令牌不经控件传递，候选线路重新匿名核对实例。</param>
    /// <returns>音频、不匹配身份或正在关闭时返回 false，由调用方结束旧窗口。</returns>
    public bool RequestRouteChange(ServerAccount account, AccountStore store)
    {
        if (_closed || _accountId != account.Id || _userId != account.UserId || _client.Kind != account.Kind ||
            _client.DeviceId != account.DeviceId || _item.Type is not ("Movie" or "Episode" or "Video")) return false;
        _pendingPlaybackRoute = (account, store);
        _routeRevision++;
        if (_routeTask.IsCompleted) _routeTask = ApplyPendingRoutesAsync();
        return true;
    }

    private async Task ApplyPendingRoutesAsync()
    {
        try
        {
            while (_pendingPlaybackRoute is { } pending)
            {
                _pendingPlaybackRoute = null;
                var revision = _routeRevision;
                // 主窗不能打断播放器自己的模态选择；关闭窗口可取消等待，不占用 UI 线程。
                while (!_playbackStarted || !_initializationTask.IsCompleted || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || !_loaded && _timer.IsEnabled)
                    await Task.Delay(100, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                if (revision != _routeRevision || _client.BaseUri == pending.Account.BaseUri) continue;
                MediaServerClient? candidate = null;
                try
                {
                    ShowQueueStatus("正在验证新的播放线路…", InfoBarSeverity.Informational);
                    candidate = await new AccountRouteService(pending.Store).OpenVerifiedAsync(pending.Account,
                        await pending.Store.ReadTokenAsync(_accountId), _lifetime.Token);
                    if (revision != _routeRevision) continue;
                    // 验证期间用户可能切集或打开设置，回到稳定状态后再捕获当前媒体与轨道。
                    while (_switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || !_loaded && _timer.IsEnabled)
                        await Task.Delay(100, _lifetime.Token);
                    _lifetime.Token.ThrowIfCancellationRequested();
                    if (revision != _routeRevision) continue;
                    _transitionTask = AdvanceEpisodeAsync(reconfigure: new(_offer.VideoRequest, CurrentSourceTracks()), replacement: candidate);
                    await _transitionTask;
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    ShowQueueStatus($"播放线路验证失败（{error.GetType().Name}），保留原播放会话。", InfoBarSeverity.Error);
                }
                finally { if (candidate is not null && !ReferenceEquals(_client, candidate)) candidate.Dispose(); }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
}
