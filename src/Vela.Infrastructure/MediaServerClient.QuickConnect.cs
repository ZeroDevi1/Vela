using System.Net;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>仅本次匿名客户端可用的临时配对请求；Secret 不公开、不记录、不持久化，关闭弹窗后释放。</summary>
public sealed class QuickConnectChallenge : IDisposable
{
    internal Guid Owner { get; }
    internal string? Secret { get; private set; }
    internal bool Authorized { get; set; }
    /// <summary>用户在已登录设备上输入的配对码；不是访问令牌。</summary>
    public string Code { get; }
    /// <summary>客户端停止等待的 UTC 时间，不声明为服务端实际失效时间。</summary>
    public DateTimeOffset WaitUntil { get; }
    internal QuickConnectChallenge(Guid owner, string code, string secret)
    {
        Owner = owner; Code = code; Secret = secret;
        WaitUntil = DateTimeOffset.UtcNow.AddMinutes(2);
    }
    public void Dispose() => Secret = null;
    public override string ToString() => "Quick Connect";
}

public sealed partial class MediaServerClient
{
    private readonly Guid _quickConnectOwner = Guid.NewGuid();

    /// <summary>读取 Jellyfin Quick Connect 开关；Emby 不发送不支持的请求，404 视为无能力，认证/网络错误仍抛出。</summary>
    public async Task<bool> IsQuickConnectEnabledAsync(CancellationToken cancellationToken)
    {
        if (Kind != ServerKind.Jellyfin) return false;
        try
        {
            using var json = await SendAsync(HttpMethod.Get, "QuickConnect/Enabled", null, cancellationToken);
            return json.RootElement.GetBoolean();
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { return false; }
    }

    /// <summary>使用 POST 请求临时配对码；仅匿名 Jellyfin 客户端可调用，服务端关闭/拒绝时失败，不自动重试。</summary>
    public async Task<QuickConnectChallenge> InitiateQuickConnectAsync(CancellationToken cancellationToken)
    {
        RequireQuickConnectClient();
        using var json = await SendAsync(HttpMethod.Post, "QuickConnect/Initiate", null, cancellationToken);
        var code = Required(json.RootElement, "Code");
        var secret = Required(json.RootElement, "Secret");
        if (code.Length != 6 || !code.All(char.IsAsciiLetterOrDigit) || secret.Length > 512 || secret.Any(char.IsControl))
            throw new InvalidDataException("Quick Connect 返回无效配对数据。");
        return new(_quickConnectOwner, code, secret);
    }

    /// <summary>读取配对授权状态；未确认返回 false，404 或客户端等待到期抛 TimeoutException，其他失败停止本次等待。</summary>
    /// <param name="challenge">同一匿名客户端生成、尚未兑换或释放的请求。</param>
    /// <param name="cancellationToken">弹窗关闭或取消信号；调用方轮询间隔至少三秒。</param>
    public async Task<bool> IsQuickConnectAuthorizedAsync(QuickConnectChallenge challenge, CancellationToken cancellationToken)
    {
        ValidateChallenge(challenge);
        try
        {
            using var json = await SendAsync(HttpMethod.Get, $"QuickConnect/Connect?{Query(new() { ["Secret"] = challenge.Secret! })}", null, cancellationToken);
            var returnedSecret = Text(json.RootElement, "Secret");
            var returnedCode = Text(json.RootElement, "Code");
            if (returnedSecret.Length > 0 && returnedSecret != challenge.Secret || returnedCode.Length > 0 && returnedCode != challenge.Code)
                throw new InvalidDataException("配对状态不属于当前请求。");
            challenge.Authorized = Boolean(json.RootElement, "Authenticated") ?? throw new InvalidDataException("配对状态缺少授权字段。");
            return challenge.Authorized;
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            throw new TimeoutException("配对请求已失效，请重新获取配对码。");
        }
    }

    /// <summary>兑换已确认的配对请求并返回真实账号；密钥只允许一次兑换尝试，失败需重新配对，不保存账号或令牌。</summary>
    /// <param name="identity">本客户端已核验的服务器实例。</param>
    /// <param name="challenge">已经轮询到授权成功的当前请求。</param>
    /// <param name="note">本地显示备注。</param>
    /// <param name="isPrivate">是否排除跨服聚合。</param>
    /// <param name="cancellationToken">取消信号；成功后调用方在本地提交前再次检查取消。</param>
    public async Task<(ServerAccount Account, string Token)> LoginWithQuickConnectAsync(ServerIdentity identity, QuickConnectChallenge challenge,
        string note, bool isPrivate, CancellationToken cancellationToken)
    {
        ValidateChallenge(challenge);
        if (!challenge.Authorized) throw new InvalidOperationException("配对尚未获得授权。");
        cancellationToken.ThrowIfCancellationRequested();
        var secret = challenge.Secret!;
        challenge.Dispose();
        using var json = await SendAsync(HttpMethod.Post, "Users/AuthenticateWithQuickConnect", new { Secret = secret }, cancellationToken);
        return ReadLoginResult(identity, json.RootElement, note, isPrivate);
    }

    private void RequireQuickConnectClient()
    {
        if (Kind != ServerKind.Jellyfin) throw new NotSupportedException("Quick Connect 仅支持 Jellyfin。");
        if (_token is not null) throw new InvalidOperationException("请使用独立匿名客户端进行配对。");
    }

    private void ValidateChallenge(QuickConnectChallenge challenge)
    {
        RequireQuickConnectClient();
        ArgumentNullException.ThrowIfNull(challenge);
        if (challenge.Owner != _quickConnectOwner) throw new ArgumentException("配对请求属于其他客户端。", nameof(challenge));
        if (challenge.Secret is null) throw new InvalidOperationException("配对请求已释放或已尝试兑换。");
        if (DateTimeOffset.UtcNow >= challenge.WaitUntil) throw new TimeoutException("本次配对等待已结束，请重新获取配对码。");
    }
}
