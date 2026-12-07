using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

public enum LineRouteReason { NetworkChanged, Foreground, LineFailed, Manual }

public static class LineRouteReasonExtensions
{
    public static string Text(this LineRouteReason reason) => reason switch
    {
        LineRouteReason.NetworkChanged => "网络变化",
        LineRouteReason.Foreground => "回到前台",
        LineRouteReason.LineFailed => "当前线路连接失败",
        LineRouteReason.Manual => "手动检测",
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };
}

/// <summary>切换提示，界面显示后调用 <see cref="LineRouter.DismissNotice"/>。</summary>
/// <param name="Id">每条提示唯一，用于判断自动收起时是否仍是同一条。</param>
/// <param name="IsFailure">true 表示所有线路都不可达，没有切换。</param>
public sealed record LineNotice(Guid Id, string ServerName, string LineName, LineRouteReason Reason, bool IsFailure);

public enum LineErrorKind { InvalidAddress, Unreachable, DifferentServer }

/// <summary>新增线路时地址校验失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class LineException(LineErrorKind kind) : Exception(kind switch
{
    LineErrorKind.InvalidAddress => "地址无效",
    LineErrorKind.Unreachable => "无法连接到该地址",
    _ => "该地址上是另一台服务器，不能作为此服务器的线路"
})
{
    public LineErrorKind Kind { get; } = kind;
}

/// <summary>探测一条线路是否可达且是同一台服务器。</summary>
public delegate Task<LineProbeResult> LineProbe(Uri baseUrl, string expectedServerId, TimeSpan timeout, CancellationToken cancellationToken);

/// <summary>
/// 多线路自动路由：并发探测各线路、按局域网 / 公网偏好切换，失败线路冷却后再参与选择。触发时机：
/// 网络类型变化（去抖 1.5 秒）；应用回到前台（30 秒内不重复）；
/// 请求遇到连接层失败（同一服务器 10 秒内只处理一次），失败线路进入冷却；用户在线路管理中手动「检测」。
/// 只处理开启了自动切换且有多条线路的服务器；手动检测只更新状态，不受自动切换开关影响也不会切换。
/// 生命周期与应用相同。除 <see cref="ReportTransportFailure"/> 外只在界面线程使用。
/// </summary>
public sealed partial class LineRouter : ObservableObject
{
    /// <summary>网络变化的去抖时长：切换 Wi-Fi 时系统会连续上报多次。</summary>
    private static readonly TimeSpan PathDebounce = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan FailureThrottle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ForegroundThrottle = TimeSpan.FromSeconds(30);

    private readonly ServerStore _store;
    private readonly Action<Action> _dispatch;
    private readonly LineProbe _probe;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pathDebounce;
    /// <summary>服务器 id → 冷却记录。</summary>
    private readonly Dictionary<string, LineCooldown> _cooldowns = [];
    /// <summary>服务器 id → 进行中的探测；同一服务器同时只有一次探测。</summary>
    private readonly Dictionary<string, Task> _tasks = [];
    private readonly Dictionary<string, DateTimeOffset> _lastFailureHandled = [];
    private DateTimeOffset _lastForegroundCheck = DateTimeOffset.MinValue;
    /// <summary>去抖中的网络变化评估；null 表示尚未收到过网络状态（首次回调也要评估）。</summary>
    private CancellationTokenSource? _pathDebounceSource;

    [ObservableProperty]
    public partial NetworkAccess Access { get; private set; } = NetworkAccess.LanCapable;

    /// <summary>线路 id → 最近一次探测结果。</summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<string, LineProbeResult> Statuses { get; private set; } = new Dictionary<string, LineProbeResult>();

    [ObservableProperty]
    public partial IReadOnlySet<string> ProbingServerIds { get; private set; } = new HashSet<string>();

    [ObservableProperty]
    public partial LineNotice? Notice { get; private set; }

    /// <param name="dispatch">把回调送回界面线程执行；<see cref="ReportTransportFailure"/> 与去抖计时器通过它回到界面线程。</param>
    /// <param name="probe">线路探测实现；null 时请求真实服务器。</param>
    /// <param name="pathDebounce">网络变化去抖时长；null 为 1.5 秒。</param>
    public LineRouter(ServerStore store, Action<Action> dispatch, LineProbe? probe = null, TimeProvider? time = null, TimeSpan? pathDebounce = null)
    {
        _store = store;
        _dispatch = dispatch;
        _probe = probe ?? ((url, expected, timeout, token) => MediaServerProbe.ProbeLineAsync(url, expected, timeout, cancellationToken: token));
        _time = time ?? TimeProvider.System;
        _pathDebounce = pathDebounce ?? PathDebounce;
    }

    // 触发入口

    /// <summary>网络状态变化。首次调用（启动）也评估一次，之后只在类型变化时评估；离线时不评估。</summary>
    public void HandleAccessChange(NetworkAccess access)
    {
        var changed = access != Access;
        var first = _pathDebounceSource is null;
        Access = access;
        if (access == NetworkAccess.Offline || (!changed && !first)) return;
        _pathDebounceSource?.Cancel();
        var source = _pathDebounceSource = new CancellationTokenSource();
        _ = DebounceAsync(source.Token);
    }

    private async Task DebounceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_pathDebounce, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 去抖期间又来了新的网络变化，由新的计时接手。
            return;
        }
        _dispatch(() =>
        {
            if (!cancellationToken.IsCancellationRequested) EvaluateAll(LineRouteReason.NetworkChanged);
        });
    }

    public void EvaluateAll(LineRouteReason reason)
    {
        foreach (var server in _store.Servers.Where(server => server.AutoRouteEnabled && server.Lines.Count > 1).ToList())
        {
            _ = EvaluateAsync(server.Id, reason, allowSwitch: true);
        }
    }

    /// <summary>窗口重新激活；30 秒内不重复评估。</summary>
    public void AppDidBecomeActive()
    {
        var now = _time.GetUtcNow();
        if (now - _lastForegroundCheck <= ForegroundThrottle) return;
        _lastForegroundCheck = now;
        EvaluateAll(LineRouteReason.Foreground);
    }

    /// <summary>来自 client 的连接层失败。可在任意线程调用，处理被送回界面线程。</summary>
    public void ReportTransportFailure(string serverId, Uri baseUrl) => _dispatch(() => HandleTransportFailure(serverId, baseUrl));

    private void HandleTransportFailure(string serverId, Uri baseUrl)
    {
        var server = _store.Servers.FirstOrDefault(candidate => candidate.Id == serverId);
        // 失败的请求若不是发往当前线路（线路已切换后的迟到失败），不再处理。
        if (server is null || server.ActiveLine.Url != baseUrl || !server.AutoRouteEnabled || server.Lines.Count <= 1) return;
        var now = _time.GetUtcNow();
        if (_lastFailureHandled.TryGetValue(serverId, out var last) && now - last < FailureThrottle) return;
        _lastFailureHandled[serverId] = now;
        Cooldown(serverId).MarkFailed(server.ActiveLineId, now);
        _ = EvaluateAsync(serverId, LineRouteReason.LineFailed, allowSwitch: true);
    }

    /// <summary>用户手动检测：探测所有线路并刷新状态，不切换。返回的任务在探测结束后完成。</summary>
    public Task CheckLinesAsync(string serverId) => EvaluateAsync(serverId, LineRouteReason.Manual, allowSwitch: false);

    /// <summary>用户手动选择线路：立即切换，并清除该线路的冷却。</summary>
    public void SwitchManually(string serverId, string lineId)
    {
        if (_cooldowns.TryGetValue(serverId, out var cooldown)) cooldown.Clear(lineId);
        _store.SetActiveLine(serverId, lineId);
    }

    public void DismissNotice() => Notice = null;

    /// <summary>校验新线路地址：按添加服务器的规则补全协议与 <c>/emby</c>，返回第一个确认是同一台服务器的地址。</summary>
    /// <exception cref="LineException">地址无效、都不可达，或地址上是另一台服务器。</exception>
    public async Task<Uri> ResolveNewLineAsync(string input, SavedServer server, CancellationToken cancellationToken = default)
    {
        var candidates = ServerDiscovery.Candidates(input);
        if (candidates.Count == 0) throw new LineException(LineErrorKind.InvalidAddress);
        var sawMismatch = false;
        foreach (var url in candidates)
        {
            switch (await _probe(url, server.ServerInstanceId, TimeSpan.FromSeconds(6), cancellationToken))
            {
                case LineProbeResult.Reachable:
                    return url;
                case LineProbeResult.Mismatch:
                    sawMismatch = true;
                    break;
            }
        }
        throw new LineException(sawMismatch ? LineErrorKind.DifferentServer : LineErrorKind.Unreachable);
    }

    /// <summary>等待当前所有进行中的探测结束（测试与启动流程使用）。</summary>
    public Task WhenIdleAsync() => Task.WhenAll(_tasks.Values.ToArray());

    // 探测与切换

    private LineCooldown Cooldown(string serverId)
    {
        if (!_cooldowns.TryGetValue(serverId, out var cooldown)) _cooldowns[serverId] = cooldown = new LineCooldown();
        return cooldown;
    }

    private Task EvaluateAsync(string serverId, LineRouteReason reason, bool allowSwitch)
    {
        // 同一服务器已有探测在进行时复用它，不并发重复探测。
        if (_tasks.TryGetValue(serverId, out var running) && !running.IsCompleted) return running;
        var server = _store.Servers.FirstOrDefault(candidate => candidate.Id == serverId);
        if (server is null) return Task.CompletedTask;
        ProbingServerIds = new HashSet<string>(ProbingServerIds) { serverId };
        var task = ProbeAndApplyAsync(server, reason, allowSwitch);
        if (!task.IsCompleted) _tasks[serverId] = task;
        return task;
    }

    private async Task ProbeAndApplyAsync(SavedServer server, LineRouteReason reason, bool allowSwitch)
    {
        var lines = server.Lines;
        var results = await Task.WhenAll(lines.Select(line => _probe(line.Url, server.ServerInstanceId, TimeSpan.FromSeconds(4), CancellationToken.None)));
        _tasks.Remove(server.Id);
        var probing = new HashSet<string>(ProbingServerIds);
        probing.Remove(server.Id);
        ProbingServerIds = probing;

        var statuses = new Dictionary<string, LineProbeResult>(Statuses);
        var cooldown = Cooldown(server.Id);
        var reachable = new HashSet<string>();
        var now = _time.GetUtcNow();
        for (var index = 0; index < lines.Count; index++)
        {
            statuses[lines[index].Id] = results[index];
            if (results[index] is LineProbeResult.Reachable) reachable.Add(lines[index].Id);
            else cooldown.MarkFailed(lines[index].Id, now);
        }
        Statuses = statuses;

        // 用户可能在探测期间删除了服务器或关闭了自动切换，用最新状态决策。
        var current = _store.Servers.FirstOrDefault(candidate => candidate.Id == server.Id);
        if (current is null || !allowSwitch || !current.AutoRouteEnabled) return;
        switch (LineRouting.Decide(current.Lines, reachable, Access, current.ActiveLineId, cooldown, now))
        {
            case LineDecision.SwitchTo decision:
                _store.SetActiveLine(current.Id, decision.Line.Id);
                Notice = new LineNotice(Guid.NewGuid(), current.DisplayName, LineRouting.DisplayName(decision.Line), reason, IsFailure: false);
                break;
            // 只在当前线路确实失败时提示，避免网络切换瞬间的误报。
            case LineDecision.Unreachable when reason == LineRouteReason.LineFailed:
                Notice = new LineNotice(Guid.NewGuid(), current.DisplayName, LineRouting.DisplayName(current.ActiveLine), reason, IsFailure: true);
                break;
        }
    }
}
