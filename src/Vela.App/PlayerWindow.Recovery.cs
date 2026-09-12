using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;
using Vela.Playback;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private Uri? _playbackUri;
    private (string ItemId, PlaybackTrackSelection Tracks)? _lastPlaybackTracks;
    private readonly PlaybackRecoveryBudget _recoveryBudget = new();
    private Task _recoveryTask = Task.CompletedTask;

    /// <summary>播放器已接管替代线路客户端后通知浏览页；不声明 file-loaded 或画面恢复成功。</summary>
    public event Action<ServerAccount>? RouteRecovered;

    private bool CanRecoverLoading(Exception error)
    {
        if (_closed || _item.Type is not ("Movie" or "Episode" or "Video") ||
            error is not (MpvException { ErrorCode: -13 } or TimeoutException) || _playbackUri is not { } uri) return false;
        if (_source.RemoteUri is not null && _client.GetPlaybackMethod(_offer, _source) == PlaybackMethod.DirectPlay) return false;
        // 只为本服务器 API 路径内的媒体尝试线路恢复，外部 STRM/CDN 失败不能带动服务器账号切线。
        return uri.Scheme == _client.BaseUri.Scheme && uri.Authority == _client.BaseUri.Authority &&
            uri.AbsolutePath.StartsWith(_client.BaseUri.AbsolutePath, StringComparison.Ordinal);
    }

    private async Task RecoverVideoLoadAsync()
    {
        var itemId = _item.Id;
        var failedAddress = _client.BaseUri;
        try
        {
            var account = await _accountStore.GetAsync(_accountId);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!account.AutoRouteEnabled || AccountRouteService.GetLines(account).Count < 2 || _item.Id != itemId || _client.BaseUri != failedAddress) return;
            if (!_recoveryBudget.TryBegin(itemId, failedAddress))
            {
                ShowQueueStatus("本次视频的自动线路恢复已停止。请检查媒体和线路，关闭播放窗口后重试。", InfoBarSeverity.Error);
                return;
            }
            ShowQueueStatus("视频加载失败，正在检查其他线路…", InfoBarSeverity.Warning);
            var connection = await new AccountRouteService(_accountStore).ConnectAsync(_accountId,
                await _accountStore.ReadTokenAsync(_accountId), _lifetime.Token, excludedAddresses: _recoveryBudget.FailedAddresses);
            connection.Client.Dispose();
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_item.Id != itemId || _client.BaseUri != failedAddress) return;
            if (connection.Account.BaseUri == failedAddress)
            {
                ShowQueueStatus("自动选路已关闭或没有可替代线路，请检查线路后重试。", InfoBarSeverity.Error);
                return;
            }
            if (!RequestRouteChange(connection.Account, _accountStore)) return;
            await _routeTask;
            if (!_closed && _item.Id == itemId && _client.BaseUri == connection.Account.BaseUri)
                RouteRecovered?.Invoke(connection.Account);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowQueueStatus($"没有完成视频线路恢复（{error.GetType().Name}）。请检查线路或媒体后重试。", InfoBarSeverity.Error);
        }
    }
}
