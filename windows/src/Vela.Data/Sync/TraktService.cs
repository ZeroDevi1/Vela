using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>设备码授权进行中：展示给用户的验证码与网址。</summary>
public sealed record TraktPendingAuthorization(string UserCode, Uri VerificationUrl);

/// <summary>
/// Trakt 同步：设备码授权、令牌刷新、播放 scrobble。Client ID / Secret 与令牌存 DPAPI 凭据，开关存偏好。
/// scrobble 失败只记日志，不影响播放。只在界面线程使用（授权轮询的续体回到调用线程）。
/// </summary>
public sealed partial class TraktService : ObservableObject
{
    private const string ClientIdAccount = "trakt.clientID";
    private const string ClientSecretAccount = "trakt.clientSecret";
    private const string TokensAccount = "trakt.tokens";
    private const string EnabledKey = "trakt.scrobbleEnabled";

    private readonly PreferencesStore _preferences;
    private readonly ProtectedDataStore _store;
    /// <summary>scrobble 失败的原因（不含令牌），由调用方写日志。</summary>
    private readonly Action<string> _onScrobbleFailure;
    private readonly HttpApiClient? _http;
    private TraktTokens? _tokens;
    /// <summary>授权轮询；新的授权或取消时取消上一次。</summary>
    private CancellationTokenSource? _poll;

    [ObservableProperty] public partial string ClientId { get; private set; }
    /// <summary>已保存令牌。</summary>
    [ObservableProperty] public partial bool IsConnected { get; private set; }
    /// <summary>授权进行中时为验证码与网址；否则为 null。</summary>
    [ObservableProperty] public partial TraktPendingAuthorization? Pending { get; private set; }
    /// <summary>最近一次授权失败的原因；开始新的授权时清除。</summary>
    [ObservableProperty] public partial string? LastError { get; private set; }

    /// <param name="onScrobbleFailure">scrobble 失败时调用，参数为可记录的原因；在请求所在的线程上调用。</param>
    /// <param name="http">测试用的 HTTP 层；null 为默认。</param>
    public TraktService(PreferencesStore preferences, ProtectedDataStore store, Action<string> onScrobbleFailure, HttpApiClient? http = null)
    {
        _preferences = preferences;
        _store = store;
        _onScrobbleFailure = onScrobbleFailure;
        _http = http;
        ClientId = ReadSecret(ClientIdAccount) ?? "";
        try
        {
            _tokens = ReadSecret(TokensAccount) is { } json ? JsonSerializer.Deserialize<TraktTokens>(json) : null;
        }
        catch (JsonException)
        {
            // 令牌损坏：按未连接处理，重新授权后覆盖。
            _tokens = null;
        }
        IsConnected = _tokens is not null;
    }

    /// <summary>播放时是否 scrobble；默认开启。</summary>
    public bool ScrobbleEnabled
    {
        get => _preferences.Get(EnabledKey, true);
        set
        {
            if (value == ScrobbleEnabled) return;
            _preferences.Set(EnabledKey, value);
            OnPropertyChanged();
        }
    }

    public bool HasCredentials => Client is not null;

    private TraktClient? Client =>
        ClientId.Length > 0 && ReadSecret(ClientSecretAccount) is { Length: > 0 } secret ? new TraktClient(ClientId, secret, _http) : null;

    private string? ReadSecret(string account)
    {
        try
        {
            return _store.GetString(account);
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            return null;
        }
    }

    /// <exception cref="IOException">凭据无法写入。</exception>
    public void SaveCredentials(string clientId, string clientSecret)
    {
        var id = clientId.Trim();
        _store.Set(ClientIdAccount, id);
        _store.Set(ClientSecretAccount, clientSecret.Trim());
        ClientId = id;
        OnPropertyChanged(nameof(HasCredentials));
    }

    // 授权

    /// <summary>开始设备码授权：显示验证码，按服务端给的间隔轮询，用户在网页确认后保存令牌。失败原因写入 <see cref="LastError"/>。</summary>
    public async Task BeginAuthorizationAsync()
    {
        if (Client is not { } client)
        {
            LastError = "请先填写 Client ID 与 Client Secret";
            return;
        }
        _poll?.Cancel();
        var poll = _poll = new CancellationTokenSource();
        LastError = null;
        TraktDeviceCode code;
        try
        {
            code = await client.RequestDeviceCodeAsync(poll.Token);
        }
        catch (Exception error) when (error is TraktException or ApiException)
        {
            LastError = error.Message;
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Pending = new TraktPendingAuthorization(code.UserCode, code.VerificationUrl);
        await PollAsync(client, code, poll.Token);
    }

    public void CancelAuthorization()
    {
        _poll?.Cancel();
        _poll = null;
        Pending = null;
    }

    /// <summary>按间隔轮询直到用户确认、拒绝、设备码过期或被取消；收到「过快」时间隔加 1 秒。</summary>
    private async Task PollAsync(TraktClient client, TraktDeviceCode code, CancellationToken cancellationToken)
    {
        var interval = code.Interval;
        var deadline = DateTimeOffset.UtcNow + code.ExpiresIn;
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(interval, cancellationToken);
                try
                {
                    Store(await client.PollTokenAsync(code.DeviceCode, cancellationToken));
                    Pending = null;
                    return;
                }
                catch (TraktException error) when (error.Kind == TraktErrorKind.Pending)
                {
                    // 用户尚未确认：按原间隔继续。
                }
                catch (TraktException error) when (error.Kind == TraktErrorKind.SlowDown)
                {
                    interval += TimeSpan.FromSeconds(1);
                }
            }
            LastError = new TraktException(TraktErrorKind.Expired).Message;
        }
        catch (OperationCanceledException)
        {
            // 用户取消或开始了新的授权：由取消方处理界面状态。
            return;
        }
        catch (Exception error) when (error is TraktException or ApiException or IOException)
        {
            LastError = error.Message;
        }
        Pending = null;
    }

    /// <exception cref="IOException">令牌无法写入。</exception>
    private void Store(TraktTokens tokens)
    {
        _store.Set(TokensAccount, JsonSerializer.Serialize(tokens));
        _tokens = tokens;
        IsConnected = true;
    }

    public void Disconnect()
    {
        try
        {
            _store.Remove(TokensAccount);
        }
        catch (IOException)
        {
            // 文件被占用：内存中已断开，残留文件下次授权时覆盖。
        }
        _tokens = null;
        IsConnected = false;
    }

    // Scrobble

    /// <summary>播放状态变化时调用；未连接、已关闭或条目没有 provider id 时不做任何事。请求在后台进行，不阻塞调用方。</summary>
    /// <param name="position">当前位置（秒）。</param>
    /// <param name="duration">总时长（秒）。</param>
    public void Scrobble(TraktScrobbleAction action, MediaItem item, double position, double duration)
    {
        if (!ScrobbleEnabled || !IsConnected || Client is not { } client || TraktScrobble.Body(item) is null) return;
        var progress = TraktScrobble.Progress(position, duration);
        _ = ScrobbleAsync(client, action, item, progress);
    }

    private async Task ScrobbleAsync(TraktClient client, TraktScrobbleAction action, MediaItem item, double progress)
    {
        try
        {
            var token = await ValidAccessTokenAsync(client);
            await client.ScrobbleAsync(action, item, progress, token);
        }
        catch (Exception error) when (error is TraktException or ApiException or IOException)
        {
            _onScrobbleFailure(error.Message);
            // 令牌被撤销：断开，设置页显示未连接，用户可重新授权。
            if (error is TraktException { Kind: TraktErrorKind.Unauthorized }) Disconnect();
        }
    }

    private async Task<string> ValidAccessTokenAsync(TraktClient client)
    {
        if (_tokens is not { } tokens) throw new TraktException(TraktErrorKind.Unauthorized);
        if (!tokens.IsExpired) return tokens.AccessToken;
        var refreshed = await client.RefreshAsync(tokens);
        Store(refreshed);
        return refreshed.AccessToken;
    }
}
