using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class LineRouterTests : TemporaryDirectoryTest
{
    private static readonly ServerLine Lan = new("lan", "", new Uri("http://192.168.1.2:8096"));
    private static readonly ServerLine Wan = new("wan", "", new Uri("https://media.example.com"));

    /// <summary>可达线路集合由测试控制的探测桩；其余线路不可达。</summary>
    private readonly HashSet<string> _reachableHosts = [];
    private int _probeCount;

    private (ServerStore Store, LineRouter Router) Setup(string activeLine = "wan", bool autoRoute = true)
    {
        var store = NewStore();
        store.Upsert(Server(lines: [Wan, Lan]), "t");
        store.Update(store.Servers[0] with { ActiveLineId = activeLine, AutoRouteEnabled = autoRoute });
        var router = new LineRouter(
            store, action => action(),
            (url, _, _, _) =>
            {
                Interlocked.Increment(ref _probeCount);
                return Task.FromResult<LineProbeResult>(_reachableHosts.Contains(url.Host)
                    ? new LineProbeResult.Reachable(TimeSpan.FromMilliseconds(5))
                    : new LineProbeResult.Unreachable());
            },
            pathDebounce: TimeSpan.Zero);
        return (store, router);
    }

    private static async Task SettleAsync(LineRouter router)
    {
        // 去抖计时器在线程池上触发，稍等后再等待探测结束。
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await router.WhenIdleAsync();
    }

    [Fact]
    public async Task SwitchesToLanOnFirstNetworkReportAndNotifies()
    {
        _reachableHosts.UnionWith(["192.168.1.2", "media.example.com"]);
        var (store, router) = Setup();
        router.HandleAccessChange(NetworkAccess.LanCapable);
        await SettleAsync(router);

        Assert.Equal("lan", store.Servers[0].ActiveLineId);
        Assert.Equal("局域网", router.Notice?.LineName);
        Assert.False(router.Notice?.IsFailure);
        Assert.IsType<LineProbeResult.Reachable>(router.Statuses["lan"]);
        Assert.Empty(router.ProbingServerIds);

        // 网络类型没变时不重复评估。
        var probes = _probeCount;
        router.HandleAccessChange(NetworkAccess.LanCapable);
        await SettleAsync(router);
        Assert.Equal(probes, _probeCount);
    }

    [Fact]
    public async Task TransportFailureCoolsLineAndFallsBack()
    {
        _reachableHosts.Add("media.example.com");
        var (store, router) = Setup(activeLine: "lan");
        router.ReportTransportFailure(store.Servers[0].Id, Lan.Url);
        await router.WhenIdleAsync();
        Assert.Equal("wan", store.Servers[0].ActiveLineId);
        Assert.Equal(LineRouteReason.LineFailed, router.Notice?.Reason);

        // 迟到的旧线路失败（线路已切换）不再触发探测。
        var probes = _probeCount;
        router.ReportTransportFailure(store.Servers[0].Id, Lan.Url);
        await router.WhenIdleAsync();
        Assert.Equal(probes, _probeCount);
    }

    [Fact]
    public async Task AllLinesDownKeepsCurrentAndReportsFailure()
    {
        var (store, router) = Setup(activeLine: "lan");
        router.ReportTransportFailure(store.Servers[0].Id, Lan.Url);
        await router.WhenIdleAsync();
        Assert.Equal("lan", store.Servers[0].ActiveLineId);
        Assert.True(router.Notice?.IsFailure);
        router.DismissNotice();
        Assert.Null(router.Notice);
    }

    /// <summary>手动检测只更新状态；关闭自动切换的服务器不参与自动评估。</summary>
    [Fact]
    public async Task ManualCheckNeverSwitches()
    {
        _reachableHosts.Add("192.168.1.2");
        var (store, router) = Setup(autoRoute: false);
        await router.CheckLinesAsync(store.Servers[0].Id);
        Assert.Equal("wan", store.Servers[0].ActiveLineId);
        Assert.IsType<LineProbeResult.Unreachable>(router.Statuses["wan"]);
        Assert.Null(router.Notice);

        var probes = _probeCount;
        router.EvaluateAll(LineRouteReason.Foreground);
        await router.WhenIdleAsync();
        Assert.Equal(probes, _probeCount);

        router.SwitchManually(store.Servers[0].Id, "lan");
        Assert.Equal("lan", store.Servers[0].ActiveLineId);
    }

    [Fact]
    public async Task ResolveNewLineRequiresSameServer()
    {
        var store = NewStore();
        store.Upsert(Server(), "t");
        var router = new LineRouter(store, action => action(), (url, _, _, _) => Task.FromResult<LineProbeResult>(url.Host switch
        {
            "good.example.com" when url.Scheme == "https" && url.AbsolutePath == "/" => new LineProbeResult.Reachable(TimeSpan.Zero),
            "other.example.com" => new LineProbeResult.Mismatch(),
            _ => new LineProbeResult.Unreachable()
        }));
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("https://good.example.com", (await router.ResolveNewLineAsync("good.example.com", store.Servers[0], token)).OriginalString);
        Assert.Equal(LineErrorKind.DifferentServer, (await Assert.ThrowsAsync<LineException>(() => router.ResolveNewLineAsync("other.example.com", store.Servers[0], token))).Kind);
        Assert.Equal(LineErrorKind.Unreachable, (await Assert.ThrowsAsync<LineException>(() => router.ResolveNewLineAsync("down.example.com", store.Servers[0], token))).Kind);
        Assert.Equal(LineErrorKind.InvalidAddress, (await Assert.ThrowsAsync<LineException>(() => router.ResolveNewLineAsync("  ", store.Servers[0], token))).Kind);
    }
}

public class PrivacyGuardTests
{
    private sealed class FakeAuthenticator(DeviceAuthOutcome outcome) : IDeviceAuthenticator
    {
        public int Prompts { get; private set; }

        public Task<bool> IsAvailableAsync() => Task.FromResult(outcome.Status != DeviceAuthStatus.Unavailable);

        public Task<DeviceAuthOutcome> VerifyAsync(string reason)
        {
            Prompts++;
            return Task.FromResult(outcome);
        }
    }

    [Fact]
    public async Task UnlockIsRememberedUntilLocked()
    {
        var authenticator = new FakeAuthenticator(new DeviceAuthOutcome(DeviceAuthStatus.Verified));
        var guard = new PrivacyGuard(authenticator);
        Assert.False(guard.IsUnlocked("a"));
        Assert.True(await guard.UnlockAsync("a"));
        Assert.True(await guard.UnlockAsync("a"));
        Assert.Equal(1, authenticator.Prompts);
        Assert.False(guard.IsUnlocked("b"));
        guard.LockAll();
        Assert.False(guard.IsUnlocked("a"));
    }

    /// <summary>取消不算错误；没有可用认证方式时保持锁定并说明原因。</summary>
    [Fact]
    public async Task CancelAndUnavailableStayLocked()
    {
        var canceled = new PrivacyGuard(new FakeAuthenticator(new DeviceAuthOutcome(DeviceAuthStatus.Canceled)));
        Assert.False(await canceled.UnlockAsync("a"));
        Assert.Null(canceled.LastError);

        var unavailable = new PrivacyGuard(new FakeAuthenticator(new DeviceAuthOutcome(DeviceAuthStatus.Unavailable)));
        Assert.False(await unavailable.IsAvailableAsync());
        Assert.False(await unavailable.UnlockAsync("a"));
        Assert.NotNull(unavailable.LastError);
        Assert.False(unavailable.IsUnlocked("a"));
    }
}
