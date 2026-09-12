namespace Vela.Infrastructure;

/// <summary>绑定本地媒体账号的 Seerr 会话；Cookie 只供 Seerr 客户端使用，不输出到显示或日志。</summary>
public sealed class SeerrConnection
{
    public Guid AccountId { get; }
    public Uri BaseUri { get; }
    public int UserId { get; }
    public string UserName { get; }
    public string Version { get; }
    internal string Cookie { get; }
    public DateTimeOffset? Expires { get; }
    public SeerrConnection(Guid accountId, string address, int userId, string userName, string version, string cookie, DateTimeOffset? expires)
    {
        if (accountId == Guid.Empty || userId <= 0) throw new ArgumentException("Seerr 账号标识无效。");
        ArgumentNullException.ThrowIfNull(cookie);
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > 2048 || version is null || version.Length > 256)
            throw new ArgumentException("Seerr 用户或版本信息无效。");
        BaseUri = SeerrClient.NormalizeAddress(address);
        if (!cookie.StartsWith("connect.sid=", StringComparison.Ordinal) || cookie.Length is <= 12 or > 16384 ||
            cookie.Any(c => c < 0x21 || c > 0x7e || c is ';' or ',' or '"' or '\\'))
            throw new ArgumentException("Seerr 会话格式无效。");
        AccountId = accountId; UserId = userId; UserName = userName; Version = version; Cookie = cookie; Expires = expires;
    }
    public override string ToString() => "Seerr 连接";
}

/// <summary>服务端明确返回的身份与权限；权限缺失为未知，不推断管理员权限。</summary>
public sealed record SeerrUser(int Id, string Name, long? Permissions);

/// <summary>会话已对应其他用户，调用方必须清除旧用户内容并要求重新登录。</summary>
public sealed class SeerrSessionIdentityException() : Exception("Seerr 会话用户已改变，请重新登录。");
