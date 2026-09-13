using System.Net.NetworkInformation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _routeTimer;
    private Guid? _pendingRouteAccount;
    private Uri? _failedRouteAddress;
    private Uri? _confirmedRouteAddress;
    private bool _rerouting;
    private readonly Dictionary<Guid, DateTimeOffset> _lastRouteFailure = [];

    private void InitializeRouteMonitoring()
    {
        _routeTimer = DispatcherQueue.CreateTimer();
        _routeTimer.Interval = TimeSpan.FromSeconds(1);
        _routeTimer.IsRepeating = false;
        _routeTimer.Tick += RouteTimerTick;
        NetworkChange.NetworkAddressChanged += NetworkAddressChanged;
    }

    private void StopRouteMonitoring()
    {
        NetworkChange.NetworkAddressChanged -= NetworkAddressChanged;
        _routeTimer?.Stop();
        if (_routeTimer is not null) _routeTimer.Tick -= RouteTimerTick;
        _pendingRouteAccount = null;
    }

    private void NetworkAddressChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => QueueRouteCheck());

    // 系统回调可能突发或发生在表单/播放操作期间；只在 UI 队列合并，等待当前操作自然结束。
    private void QueueRouteCheck(Uri? failedAddress = null, Uri? confirmedAddress = null)
    {
        if (_closed || _account is not { AutoRouteEnabled: true } account || account.Lines.Count < 2) return;
        if (failedAddress is not null && _lastRouteFailure.TryGetValue(account.Id, out var last) &&
            DateTimeOffset.UtcNow - last < TimeSpan.FromSeconds(30)) return;
        if (_pendingRouteAccount != account.Id) { _failedRouteAddress = null; _confirmedRouteAddress = null; }
        _pendingRouteAccount = account.Id;
        if (failedAddress is not null)
        {
            _failedRouteAddress = failedAddress;
            if (_confirmedRouteAddress == failedAddress) _confirmedRouteAddress = null;
        }
        if (confirmedAddress is not null)
        {
            _confirmedRouteAddress = confirmedAddress;
            if (_failedRouteAddress == confirmedAddress) _failedRouteAddress = null;
        }
        ScheduleRouteCheck();
    }

    private void ScheduleRouteCheck()
    {
        if (_closed || _pendingRouteAccount is null || _operation is not null || _rerouting || _showingSettings ||
            _loginDialogOpen || _location.Page == BrowsePage.Aggregate) return;
        _routeTimer?.Stop();
        _routeTimer?.Start();
    }

    private async void RouteTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_closed || _operation is not null || _rerouting || _showingSettings || _loginDialogOpen || _location.Page == BrowsePage.Aggregate) return;
        var pendingId = _pendingRouteAccount;
        var excluded = _failedRouteAddress;
        var confirmed = _confirmedRouteAddress;
        _pendingRouteAccount = null;
        _failedRouteAddress = null;
        _confirmedRouteAddress = null;
        if (pendingId is null || _account?.Id != pendingId) return;
        _rerouting = true;
        try
        {
            await RunAsync(async token =>
            {
                var current = await RequireStore().GetAsync(pendingId.Value);
                if (!current.AutoRouteEnabled || AccountRouteService.GetLines(current).Count < 2) return;
                if (excluded is not null) _lastRouteFailure[current.Id] = DateTimeOffset.UtcNow;
                var entry = CaptureNavigation();
                var service = new AccountRouteService(RequireStore());
                var accessToken = await RequireStore().ReadTokenAsync(current.Id);
                // 播放器已经选择的线路仍需符合最新持久化配置；不能因局域网优先而立即切回故障地址。
                var connection = confirmed == current.BaseUri
                    ? (Account: current, Client: await service.OpenVerifiedAsync(current, accessToken, token))
                    : await service.ConnectAsync(current.Id, accessToken, token, excluded);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (_account?.Id != current.Id) return;
                    if (_client?.BaseUri == connection.Account.BaseUri) return;
                    if (entry.Detail is { } detail)
                    {
                        await OpenDetailAsync(detail.Id, connection.Account, token, entry.ChildrenStart, connection.Client);
                        if (entry.EpisodeId is { } episodeId) FocusEpisode(episodeId);
                        DetailView.UpdateLayout();
                        DetailView.ChangeView(null, entry.DetailOffset, null, true);
                        _location = entry.Location;
                    }
                    else await BrowseAsync(entry.Location, token, connection);
                    UpdateAccounts(await RequireStore().ListAsync());
                    var line = AccountRouteService.GetLines(connection.Account).Single(value => value.BaseUri == connection.Account.BaseUri);
                    Status.Severity = InfoBarSeverity.Informational;
                    Status.Message = FormatInterfaceText("RouteSwitched", "已自动切换到线路「{0}」。", line.Name);
                    Status.IsOpen = true;
                }
                finally { if (!ReferenceEquals(_client, connection.Client)) connection.Client.Dispose(); }
            }, clearStatus: false);
        }
        finally { _rerouting = false; ScheduleRouteCheck(); }
    }

    /// <summary>候选页面数据已经读取后提交线路；同账号视频排队重连，其余旧播放结束，旧上报保持原身份。</summary>
    private void CommitBrowsingRoute(ServerAccount account, MediaServerClient candidate)
    {
        InvalidateHomeCache();
        _homeOffset = 0;
        if (_playerWindow is { } player && (_account?.Id != account.Id || _account.BaseUri != account.BaseUri) &&
            !player.RequestRouteChange(account, RequireStore())) player.Close();
        CancelPosters();
        _client?.Dispose();
        _client = candidate;
        _account = account;
    }
}
