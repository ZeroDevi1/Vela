namespace Vela.Network;

public enum ApiErrorKind
{
    InvalidUrl,
    /// <summary>连接层失败：超时、无法连接主机、DNS、TLS 等。</summary>
    Transport,
    /// <summary>服务器返回非 2xx 状态码（401 除外）。</summary>
    Http,
    Decoding,
    /// <summary>会话失效（401）。</summary>
    Unauthorized,
    /// <summary>登录接口返回 401：用户名或密码错误。与会话失效区分，避免误导用户。</summary>
    InvalidCredentials
}

/// <summary>网络层统一错误。<see cref="Exception.Message"/> 是可直接展示给用户的中文说明，不含 token 与完整 URL。</summary>
public sealed class ApiException : Exception
{
    public ApiErrorKind Kind { get; }
    /// <summary>HTTP 状态码；只有 <see cref="ApiErrorKind.Http"/> 才有，其余为 null。</summary>
    public int? StatusCode { get; }

    private ApiException(ApiErrorKind kind, string message, int? statusCode = null, Exception? inner = null) : base(message, inner)
    {
        Kind = kind;
        StatusCode = statusCode;
    }

    public static ApiException InvalidUrl(string raw) => new(ApiErrorKind.InvalidUrl, $"无效的服务器地址：{raw}");

    public static ApiException Transport(string message, Exception? inner = null) => new(ApiErrorKind.Transport, message, inner: inner);

    /// <param name="body">响应正文的前若干字节；服务器的错误正文通常是一句可读原因（例如 Emby 的「账号已被禁用」），截取后附在提示里。</param>
    public static ApiException Http(int status, string? body)
    {
        var message = status == 403 ? "服务器拒绝访问（HTTP 403）" : $"服务器返回错误（HTTP {status}）";
        var detail = body?.Trim() ?? "";
        // HTML 错误页与过长的正文不适合直接展示。
        if (detail.Length is > 0 and <= 200 && !detail.StartsWith('<')) message += "：" + detail;
        return new(ApiErrorKind.Http, message, status);
    }

    public static ApiException Decoding(string detail, Exception? inner = null) =>
        new(ApiErrorKind.Decoding, $"无法解析服务器响应：{detail}", inner: inner);

    public static ApiException Unauthorized() => new(ApiErrorKind.Unauthorized, "登录已失效，请重新登录");

    public static ApiException InvalidCredentials() => new(ApiErrorKind.InvalidCredentials, "用户名或密码错误");
}
