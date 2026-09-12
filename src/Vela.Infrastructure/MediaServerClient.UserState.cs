using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>设置固定账号的收藏或已看状态；支持系列/季由服务器更新其子项，不自动重试写请求。</summary>
    /// <param name="userId">当前客户端所属用户。</param>
    /// <param name="itemId">当前详情的条目 ID。</param>
    /// <param name="favorite">true 操作收藏，false 操作已看。</param>
    /// <param name="value">目标状态；true 使用 POST，false 使用 DELETE。</param>
    /// <param name="cancellationToken">取消等待；取消或网络异常不保证服务器尚未执行，调用方必须重新读取状态。</param>
    /// <returns>收到 2xx 后完成，不要求响应包含 JSON；其他状态直接抛出。</returns>
    public async Task SetUserStateAsync(string userId, string itemId, bool favorite, bool value, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (_token is null) throw new InvalidOperationException("用户状态修改需要认证。");
        var collection = favorite ? "FavoriteItems" : "PlayedItems";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(value ? HttpMethod.Post : HttpMethod.Delete,
            $"Users/{Segment(userId)}/{collection}/{Segment(itemId)}");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"更新用户状态失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
    }
}
