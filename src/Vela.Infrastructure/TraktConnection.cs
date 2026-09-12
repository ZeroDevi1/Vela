namespace Vela.Infrastructure;

public sealed class TraktAppCredentials
{
    public string ClientId { get; }
    internal string ClientSecret { get; }
    public string RedirectUri { get; }
    public TraktAppCredentials(string clientId, string clientSecret, string redirectUri = "urn:ietf:wg:oauth:2.0:oob")
    {
        ClientId = Validate(clientId); ClientSecret = Validate(clientSecret);
        if (string.IsNullOrWhiteSpace(redirectUri) || redirectUri.Length > 2048 || redirectUri.Any(char.IsControl) || !Uri.TryCreate(redirectUri, UriKind.Absolute, out _))
            throw new ArgumentException("Trakt 回调 URI 无效。");
        RedirectUri = redirectUri;
    }
    internal static string Validate(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) throw new ArgumentException("Trakt 凭据格式无效。");
        return value;
    }
    public override string ToString() => "Trakt application credentials [redacted]";
}
public sealed class TraktTokens
{
    internal string AccessToken { get; }
    internal string RefreshToken { get; }
    public DateTimeOffset ExpiresAt { get; }
    public TraktTokens(string accessToken, string refreshToken, DateTimeOffset expiresAt)
    { AccessToken = TraktAppCredentials.Validate(accessToken); RefreshToken = TraktAppCredentials.Validate(refreshToken); ExpiresAt = expiresAt; }
    public override string ToString() => "Trakt session tokens [redacted]";
}
public sealed record TraktUser(string UserName, string Subject);
public sealed record TraktDevicePrompt(string UserCode, Uri VerificationUri, DateTimeOffset ExpiresAt);
public sealed record TraktConnectionState(Guid Revision, TraktAppCredentials? Credentials, TraktTokens? Tokens, TraktUser? User,
    bool RefreshPending = false, DateTimeOffset? RetryAt = null, Guid? ScrobbleGrant = null)
{
    public bool LoggedIn => Credentials is not null && Tokens is not null && !RefreshPending;
    public override string ToString() => $"Trakt state {Revision} [credentials redacted]";
}
public sealed class TraktHttpException(int status, TimeSpan? retryAfter = null) : HttpRequestException("Trakt 请求失败。", null, (System.Net.HttpStatusCode)status)
{
    public int Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
