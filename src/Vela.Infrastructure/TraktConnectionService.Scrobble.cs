namespace Vela.Infrastructure;

public sealed partial class TraktConnectionService
{
    /// <summary>显式启用生成新的授权代次；关闭、退出或重新授权使旧播放窗口失效。</summary>
    public async Task SetScrobblingAsync(bool enabled, CancellationToken token)
    {
        var state = await _store.LoadAsync(token);
        if (enabled && !state.LoggedIn) throw new InvalidOperationException("请先授权 Trakt。");
        await _store.CompareExchangeAsync(state.Revision, state with { ScrobbleGrant = enabled ? Guid.NewGuid() : null }, token);
    }

    /// <summary>仅在显式授权仍有效时建立播放会话。调用方按媒体切换创建新实例，不跨窗口复用。</summary>
    public async Task<TraktPlaybackSession?> CreatePlaybackSessionAsync(CancellationToken token)
    {
        var state = await _store.LoadAsync(token);
        return state.LoggedIn && state.ScrobbleGrant is { } grant && state.User is { } user
            ? new TraktPlaybackSession(this, grant, user.Subject) : null;
    }

    internal async Task SendScrobbleAsync(Guid grant, string subject, TraktScrobbleMedia media, TraktScrobbleAction action, double progress, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _coordinator.Capture()); token = linked.Token;
        void Check(TraktConnectionState state)
        {
            if (!state.LoggedIn || state.ScrobbleGrant != grant || state.User?.Subject != subject) throw new OperationCanceledException("Trakt 播放上报授权已变化。");
        }
        var state = await _store.LoadAsync(token); Check(state);
        if (state.Tokens!.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)) { state = await ValidateAsync(token); Check(state); }
        for (var attempt = 0; ; attempt++)
        {
            state = await _store.LoadAsync(token); Check(state);
            using var client = _client(state.Credentials!);
            try { await client.ScrobbleAsync(state.Tokens!, media, action, progress, token); return; }
            catch (TraktHttpException error) when (error.Status == 401 && attempt == 0)
            {
                var current = await _store.LoadAsync(token); Check(current);
                if (current.Tokens!.AccessToken == state.Tokens!.AccessToken) { state = await ValidateAsync(token, forceRefresh: true); Check(state); }
            }
            catch (TraktHttpException error) when (error.Status == 429 && attempt == 0 && error.RetryAfter is { } wait && wait <= TimeSpan.FromSeconds(5))
            { await Task.Delay(wait, token); }
        }
    }
}

/// <summary>每个播放条目独立的串行状态机。调用方最多保留一个在途请求，之后用最新播放器状态收敛；不积压或重放离线历史。</summary>
public sealed class TraktPlaybackSession
{
    private readonly TraktConnectionService _service;
    private readonly Guid _grant;
    private readonly string _subject;
    private readonly SemaphoreSlim _gate = new(1);
    private bool? _paused;
    private bool _terminal;
    internal TraktPlaybackSession(TraktConnectionService service, Guid grant, string subject) { _service = service; _grant = grant; _subject = subject; }
    public async Task ObserveAsync(TraktScrobbleMedia media, double seconds, double duration, bool paused, bool ended, CancellationToken token)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || !double.IsFinite(duration) || duration <= 0) return;
        await _gate.WaitAsync(token);
        try
        {
            if (_terminal || !ended && _paused == paused) return;
            var action = ended ? TraktScrobbleAction.Stop : paused ? TraktScrobbleAction.Pause : TraktScrobbleAction.Start;
            _paused = paused; _terminal = ended;
            try { await _service.SendScrobbleAsync(_grant, _subject, media, action, Math.Clamp(seconds / duration * 100, 0, 100), token); }
            catch { _terminal = true; throw; }
        }
        finally { _gate.Release(); }
    }
}
