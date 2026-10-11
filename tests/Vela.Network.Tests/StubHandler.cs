using System.Net;
using System.Text;

namespace Vela.Network.Tests;

/// <summary>用固定响应替代网络：记录最后一次请求，返回预设的状态码、响应头与正文。</summary>
internal sealed class StubHandler(string body, int status = 200, Dictionary<string, string>? headers = null) : HttpMessageHandler
{
    /// <summary>最后一次请求的地址；尚未发出请求时为 null。</summary>
    public Uri? LastUrl { get; private set; }
    /// <summary>最后一次请求的 Authorization 头原文。</summary>
    public string? LastAuthorization { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastUrl = request.RequestUri;
        LastAuthorization = request.Headers.TryGetValues("Authorization", out var values) ? values.FirstOrDefault() : null;
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (key, value) in headers ?? []) response.Headers.TryAddWithoutValidation(key, value);
        return Task.FromResult(response);
    }
}
