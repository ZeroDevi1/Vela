using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>添加服务器：探测地址 → 识别类型 → 用户名密码登录 → 生成 <see cref="SavedServer"/>。不负责持久化。</summary>
public sealed class ServerLoginService(ClientIdentity identity, HttpApiClient? http = null)
{
    /// <param name="AccessToken">登录得到的访问 token，只应交给凭据存储，不得写入日志。</param>
    public sealed record Output(SavedServer Server, string AccessToken);

    /// <param name="address">用户输入的地址，可不带协议与 <c>/emby</c>。</param>
    /// <param name="note">用户备注；null 为不设置。</param>
    /// <exception cref="ApiException">地址不可达、不是媒体服务器、用户名或密码错误，或服务器未返回实例 id。</exception>
    public async Task<Output> LoginAsync(string address, string username, string password, string? note = null, CancellationToken cancellationToken = default)
    {
        var probe = await MediaServerProbe.ProbeAsync(address, http, cancellationToken).ConfigureAwait(false);
        var auth = await MediaServerProbe.AuthenticateAsync(
            probe.BaseUrl, probe.Kind, username, password, identity, http, cancellationToken).ConfigureAwait(false);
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
