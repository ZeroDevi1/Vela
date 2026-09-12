namespace Vela.Infrastructure;

/// <summary>一个 MoviePilot 连接的独立凭据；地址与令牌一起保存，不能借用媒体服务器认证。</summary>
public sealed class MoviePilotConnection
{
    public Uri ApiUri { get; }
    public string UserName { get; }
    public bool Enabled { get; }
    public bool SyncRemoval { get; }
    internal string Token { get; }
    public MoviePilotConnection(string address, string userName, string token, bool enabled = true, bool syncRemoval = true)
    {
        ApiUri = MoviePilotClient.NormalizeAddress(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length is < 1 or > 16384 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '~' or '+' or '/' or '=')))
            throw new ArgumentException("MoviePilot 令牌无效。", nameof(token));
        UserName = userName; Token = token; Enabled = enabled; SyncRemoval = syncRemoval;
    }
    public MoviePilotConnection WithEnabled(bool enabled) => new(ApiUri.AbsoluteUri, UserName, Token, enabled, SyncRemoval);
    public MoviePilotConnection WithRemoval(bool enabled) => new(ApiUri.AbsoluteUri, UserName, Token, Enabled, enabled);
    public override string ToString() => "MoviePilot 连接";
}

/// <summary>新版本服务端明确要求二次验证；不携带响应正文或登录凭据。</summary>
public sealed class MoviePilotMfaRequiredException() : Exception("MoviePilot 需要二次验证，请输入验证码后重试。");
