using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>添加服务器：探测地址 → 识别类型 → 登录（用户名密码或 Quick Connect）→ 生成 <see cref="SavedServer"/>。不负责持久化。</summary>
public sealed class ServerLoginService(ClientIdentity identity, HttpApiClient? http = null)
{
    /// <summary>Quick Connect 配对码有效期内的轮询间隔。经验值：足够及时，又不给服务器造成压力。</summary>
    private static readonly TimeSpan QuickConnectPollInterval = TimeSpan.FromSeconds(2);

    /// <param name="AccessToken">登录得到的访问 token，只应交给凭据存储，不得写入日志。</param>
    public sealed record Output(SavedServer Server, string AccessToken);

    /// <summary>进行中的 Quick Connect 配对：服务器探测结果与配对码。</summary>
    public sealed record QuickConnectSession(MediaServerProbe.Result Probe, QuickConnectChallenge Challenge)
    {
        /// <summary>显示给用户的配对码。</summary>
        public string Code => Challenge.Code;
    }

    /// <param name="address">用户输入的地址，可不带协议与 <c>/emby</c>。</param>
    /// <param name="note">用户备注；null 为不设置。</param>
    /// <exception cref="ApiException">地址不可达、不是媒体服务器、用户名或密码错误，或服务器未返回实例 id。</exception>
    public async Task<Output> LoginAsync(string address, string username, string password, string? note = null, CancellationToken cancellationToken = default)
    {
        var probe = await MediaServerProbe.ProbeAsync(address, http, cancellationToken).ConfigureAwait(false);
        var auth = await MediaServerProbe.AuthenticateAsync(
            probe.BaseUrl, probe.Kind, username, password, identity, http, cancellationToken).ConfigureAwait(false);
        return MakeOutput(probe, auth, note);
    }

    /// <summary>探测地址并发起 Quick Connect 配对。</summary>
    /// <exception cref="ApiException">地址不可达；服务器不是 Jellyfin 或未开启 Quick Connect 时为 <see cref="ApiErrorKind.Http"/> 以外的说明性错误。</exception>
    public async Task<QuickConnectSession> StartQuickConnectAsync(string address, CancellationToken cancellationToken = default)
    {
        var probe = await MediaServerProbe.ProbeAsync(address, http, cancellationToken).ConfigureAwait(false);
        if (!await QuickConnect.IsEnabledAsync(probe.BaseUrl, probe.Kind, http, cancellationToken).ConfigureAwait(false))
        {
            throw ApiException.Transport(probe.Kind == MediaServerKind.Jellyfin
                ? "该服务器未开启 Quick Connect，请用用户名和密码登录"
                : "Quick Connect 仅支持 Jellyfin，请用用户名和密码登录");
        }
        var challenge = await QuickConnect.InitiateAsync(probe.BaseUrl, identity, http, cancellationToken).ConfigureAwait(false);
        return new QuickConnectSession(probe, challenge);
    }

    /// <summary>轮询直到用户在其他设备上输入配对码，然后完成登录。由调用方通过取消令牌决定等待多久。</summary>
    /// <exception cref="ApiException">配对失效或连接失败。</exception>
    /// <exception cref="OperationCanceledException">用户取消或等待超时（由调用方的令牌触发）。</exception>
    public async Task<Output> CompleteQuickConnectAsync(QuickConnectSession session, string? note = null, CancellationToken cancellationToken = default)
    {
        while (!await QuickConnect.IsAuthorizedAsync(session.Probe.BaseUrl, session.Challenge, http, cancellationToken).ConfigureAwait(false))
        {
            await Task.Delay(QuickConnectPollInterval, cancellationToken).ConfigureAwait(false);
        }
        var auth = await QuickConnect.AuthenticateAsync(session.Probe.BaseUrl, identity, session.Challenge, http, cancellationToken).ConfigureAwait(false);
        return MakeOutput(session.Probe, auth, note);
    }

    private static Output MakeOutput(MediaServerProbe.Result probe, AuthenticationResult auth, string? note)
    {
        var instanceId = probe.Info.Id ?? auth.ServerId ?? auth.User.ServerId ?? throw ApiException.Decoding("服务器未返回实例 id");
        var server = new SavedServer(
            instanceId,
            probe.Info.ServerName ?? probe.Kind.DisplayName(),
            probe.Kind,
            auth.User.Name,
            auth.User.Id,
            [ServerLine.Create(probe.BaseUrl)],
            note);
        return new Output(server, auth.AccessToken);
    }
}
