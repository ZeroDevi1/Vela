using Vela.Core;

namespace Vela.Network;

/// <summary>一次 Quick Connect 配对。</summary>
/// <param name="Code">显示给用户、在已登录设备上输入的配对码。</param>
/// <param name="Secret">本次配对的凭据，只保存在内存中，不得写入日志。</param>
public sealed record QuickConnectChallenge(string Code, string Secret);

internal sealed record QuickConnectStateDto
{
    public string? Code { get; init; }
    public string? Secret { get; init; }
    public bool? Authenticated { get; init; }
}

internal sealed record QuickConnectBody(string Secret);

/// <summary>Quick Connect（Jellyfin 专有，Windows 增项）：在已登录的设备上输入配对码完成登录，不需要在本机输入密码。</summary>
public static class QuickConnect
{
    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    /// <summary>服务器是否开启了 Quick Connect。Emby 与未提供该接口的旧版本（404）视为未开启。</summary>
    /// <exception cref="ApiException">连接失败等其他错误。</exception>
    public static async Task<bool> IsEnabledAsync(Uri baseUrl, MediaServerKind kind, HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        if (kind != MediaServerKind.Jellyfin) return false;
        try
        {
            return await (http ?? new HttpApiClient()).DecodeAsync<bool>(
                new ApiRequest("/QuickConnect/Enabled"), baseUrl, NoHeaders, cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException error) when (error.StatusCode == 404)
        {
            return false;
        }
    }

    /// <summary>发起配对，取得配对码。</summary>
    /// <exception cref="ApiException">服务器未开启 Quick Connect、连接失败，或返回的配对数据不完整。</exception>
    public static async Task<QuickConnectChallenge> InitiateAsync(
        Uri baseUrl, ClientIdentity identity, HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        var state = await (http ?? new HttpApiClient()).DecodeAsync<QuickConnectStateDto>(
            new ApiRequest("/QuickConnect/Initiate") { Method = HttpMethod.Post },
            baseUrl, new AuthorizationHeader(MediaServerKind.Jellyfin, identity).Headers, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(state.Code) || string.IsNullOrEmpty(state.Secret)) throw ApiException.Decoding("Quick Connect 未返回配对码");
        return new QuickConnectChallenge(state.Code, state.Secret);
    }

    /// <summary>查询配对是否已在其他设备上获得授权。</summary>
    /// <exception cref="ApiException">配对已失效（404）或连接失败。</exception>
    public static async Task<bool> IsAuthorizedAsync(
        Uri baseUrl, QuickConnectChallenge challenge, HttpApiClient? http = null, CancellationToken cancellationToken = default)
    {
        var state = await (http ?? new HttpApiClient()).DecodeAsync<QuickConnectStateDto>(
            new ApiRequest("/QuickConnect/Connect") { Query = [new QueryItem("Secret", challenge.Secret)] },
            baseUrl, NoHeaders, cancellationToken).ConfigureAwait(false);
        return state.Authenticated == true;
    }

    /// <summary>用已授权的配对换取访问 token。</summary>
    /// <exception cref="ApiException">配对未授权或已失效。</exception>
    public static Task<AuthenticationResult> AuthenticateAsync(
        Uri baseUrl, ClientIdentity identity, QuickConnectChallenge challenge, HttpApiClient? http = null, CancellationToken cancellationToken = default) =>
        (http ?? new HttpApiClient()).DecodeAsync<AuthenticationResult>(
            ApiRequest.Post("/Users/AuthenticateWithQuickConnect", new QuickConnectBody(challenge.Secret)),
            baseUrl, new AuthorizationHeader(MediaServerKind.Jellyfin, identity).Headers, cancellationToken);
}
