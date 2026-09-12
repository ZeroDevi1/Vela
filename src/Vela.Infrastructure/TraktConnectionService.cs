using System.Collections.Concurrent;

namespace Vela.Infrastructure;

/// <summary>设备授权与单次续期协调器；同进程同文件续期串行，退出取消本进程旧操作，文件修订号阻止其他实例重复交换或迟到回写。</summary>
public sealed partial class TraktConnectionService
{
    private sealed class Coordinator
    {
        public SemaphoreSlim Requests { get; } = new(1);
        private readonly object _sync = new();
        private CancellationTokenSource _lifetime = new();
        public CancellationToken Capture() { lock (_sync) return _lifetime.Token; }
        public void Cancel() { lock (_sync) { var previous = _lifetime; _lifetime = new(); previous.Cancel(); previous.Dispose(); } }
    }
    private static readonly ConcurrentDictionary<string, Coordinator> Coordinators = new(StringComparer.OrdinalIgnoreCase);
    private readonly TraktConnectionStore _store;
    private readonly Func<TraktAppCredentials, TraktClient> _client;
    private readonly Coordinator _coordinator;
    public TraktConnectionService(TraktConnectionStore store, Func<TraktAppCredentials, TraktClient>? client = null)
    { _store = store; _client = client ?? (credentials => new(credentials)); _coordinator = Coordinators.GetOrAdd(store.PathKey, _ => new()); }
    public async Task<TraktConnectionState> AuthorizeAsync(TraktAppCredentials credentials, Action<TraktDevicePrompt> showCode, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _coordinator.Capture());
        var expected = await _store.LoadAsync(linked.Token);
        using var client = _client(credentials);
        var tokens = await client.AuthorizeAsync(showCode, linked.Token);
        var user = await client.GetUserAsync(tokens, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        return await _store.CompareExchangeAsync(expected.Revision, new(Guid.Empty, credentials, tokens, user), linked.Token);
    }
    /// <summary>读取本人资料，过期前一分钟或首次 401 续期一次；不自动重试未确认的单次刷新令牌交换。</summary>
    public async Task<TraktConnectionState> ValidateAsync(CancellationToken token, bool forceRefresh = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _coordinator.Capture()); token = linked.Token;
        await _coordinator.Requests.WaitAsync(token);
        try
        {
            var state = await _store.LoadAsync(token);
            if (state.RefreshPending) throw new InvalidOperationException("上次 Trakt 续期结果未确认，旧刷新令牌可能已使用，请重新授权。");
            if (!state.LoggedIn) throw new InvalidOperationException("尚未授权 Trakt。");
            using var client = _client(state.Credentials!);
            var refreshed = false;
            if (forceRefresh || state.Tokens!.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)) { state = await RefreshAsync(client, state, token); refreshed = true; }
            TraktUser user;
            try
            {
                try { user = await client.GetUserAsync(state.Tokens!, token); }
                catch (TraktHttpException error) when (error.Status == 401 && !refreshed)
                { state = await RefreshAsync(client, state, token); user = await client.GetUserAsync(state.Tokens!, token); }
            }
            catch (TraktHttpException error) when (error.Status == 401)
            {
                if ((await _store.LoadAsync(CancellationToken.None)).Revision != state.Revision) throw;
                await _store.CompareExchangeAsync(state.Revision, state with { Tokens = null, User = null, RefreshPending = false }, CancellationToken.None);
                throw new InvalidOperationException("Trakt 登录已失效，请重新授权。");
            }
            if (state.User?.Subject != user.Subject)
            {
                await _store.CompareExchangeAsync(state.Revision, state with { Tokens = null, User = null, RefreshPending = false }, CancellationToken.None);
                throw new InvalidOperationException("Trakt 账号身份发生变化，请重新授权。");
            }
            return await _store.CompareExchangeAsync(state.Revision, state with { User = user }, token);
        }
        finally { _coordinator.Requests.Release(); }
    }
    private async Task<TraktConnectionState> RefreshAsync(TraktClient client, TraktConnectionState state, CancellationToken token)
    {
        if (state.RetryAt > DateTimeOffset.UtcNow) throw new TraktHttpException(429, state.RetryAt.Value - DateTimeOffset.UtcNow);
        // 先标记未决，进程中止/取消/丢响应后不能重新使用可能已轮换的刷新令牌。
        var pending = await _store.CompareExchangeAsync(state.Revision, state with { RefreshPending = true, RetryAt = null }, token);
        try
        {
            var tokens = await client.RefreshAsync(state.Tokens!, token);
            // 已取得轮换后的令牌，即使 UI 取消也完成落盘；退出的修订号仍能阻止旧会话恢复。
            return await _store.CompareExchangeAsync(pending.Revision, state with { Tokens = tokens, RefreshPending = false, RetryAt = null }, CancellationToken.None);
        }
        catch (TraktHttpException error) when (error.Status == 429)
        {
            await _store.CompareExchangeAsync(pending.Revision, state with { RefreshPending = false, RetryAt = DateTimeOffset.UtcNow + (error.RetryAfter ?? TimeSpan.FromSeconds(60)) }, CancellationToken.None);
            throw;
        }
    }
    public async Task LogoutAsync(CancellationToken token)
    { _coordinator.Cancel(); await _store.ClearAsync(token); }
}
