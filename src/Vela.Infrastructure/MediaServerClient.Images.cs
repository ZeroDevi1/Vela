using System.Net;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取当前账号的缩略封面；认证只放请求头，拒绝重定向及超大响应。</summary>
    /// <param name="itemId">本服务器条目 ID，不接受外部图片 URL。</param>
    /// <param name="imageTag">服务端主图版本，必须非空。</param>
    /// <param name="cancellationToken">离页、切账号或关闭窗口时取消。</param>
    /// <returns>最多 4 MiB 图片字节；404 表示缺图并返回 null，其他失败抛出脱敏异常。</returns>
    public async Task<byte[]?> GetPrimaryImageAsync(string itemId, string imageTag, CancellationToken cancellationToken)
        => await GetImageAsync(itemId, imageTag, "Primary", 480, cancellationToken);

    /// <summary>读取首页横图与精选背景，仍使用固定账号的认证头及大小上限。</summary>
    /// <param name="itemId">服务器明确返回的背景图所属条目 ID。</param>
    /// <param name="imageTag">背景图版本标签，不能为空。</param>
    /// <param name="cancellationToken">离页或换账号的取消信号。</param>
    /// <param name="maxWidth">目标宽度，允许 320–1600 像素；不能请求原始无限尺寸图。</param>
    /// <returns>最多 4 MiB 的图片字节，404 返回 null，其他失败抛异常。</returns>
    public async Task<byte[]?> GetBackdropImageAsync(string itemId, string imageTag, CancellationToken cancellationToken, int maxWidth = 640)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWidth, 320);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxWidth, 1600);
        return await GetImageAsync(itemId, imageTag, "Backdrop/0", maxWidth, cancellationToken);
    }

    /// <summary>读取固定类型图片；仅被本类的封面与背景图入口调用。</summary>
    /// <param name="itemId">已绑定服务器上的条目 ID。</param>
    /// <param name="imageTag">非空版本标签。</param>
    /// <param name="imageType">本类固定的 Primary 或 Backdrop/0 路径，不接受用户输入。</param>
    /// <param name="width">由入口验证的缩略图宽度，单位像素。</param>
    /// <param name="cancellationToken">覆盖请求头与正文读取的取消信号。</param>
    /// <returns>图片字节；404 为 null，其他失败保持脱敏异常。</returns>
    private async Task<byte[]?> GetImageAsync(string itemId, string imageTag, string imageType, int width, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageTag);
        // 请求固定实例的缩略图，不让服务端数据控制目标主机或携带查询令牌。
        var query = Query(new() { ["tag"] = imageTag, ["maxWidth"] = width.ToString(System.Globalization.CultureInfo.InvariantCulture), ["quality"] = "85" });
        return await ReadImageBytesAsync($"Items/{Segment(itemId)}/Images/{imageType}?{query}", 4 * 1024 * 1024, cancellationToken);
    }

    /// <summary>读取调用方构造的同服图片路径，统一限制大小、时间和重定向边界。</summary>
    /// <param name="path">本类可信入口构造的相对路径。</param>
    /// <param name="maximumBytes">当前图片用途的字节预算。</param>
    /// <param name="cancellationToken">请求和正文读取的取消信号。</param>
    /// <returns>图片字节，404 为 null，其他失败直接抛出。</returns>
    private async Task<byte[]?> ReadImageBytesAsync(string path, int maximumBytes, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(path,
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("封面请求失败。", null, response.StatusCode);
        // 即使未声明 Content-Length，也限制实际读取体积和正文读取时间。
        await response.Content.LoadIntoBufferAsync(maximumBytes, timeout.Token);
        return await response.Content.ReadAsByteArrayAsync(timeout.Token);
    }

    /// <summary>读取某一版本的预览拼图，认证只放请求头，缓存由播放窗口独占。</summary>
    /// <param name="itemId">当前条目 ID。</param>
    /// <param name="info">已选中版本的预览网格。</param>
    /// <param name="sheet">零基拼图编号，不能超出总帧数量。</param>
    /// <param name="token">离开进度条、切片或关闭窗口时取消。</param>
    /// <returns>最多 16 MiB 图片字节；未生成对应拼图时为 null。</returns>
    public Task<byte[]?> GetTrickplayImageAsync(string itemId, Vela.Domain.TrickplayInfo info, int sheet, CancellationToken token)
    {
        info.Validate();
        if (sheet < 0 || sheet > (info.ThumbnailCount - 1) / (info.TileWidth * info.TileHeight)) throw new ArgumentOutOfRangeException(nameof(sheet));
        var query = Query(new() { ["MediaSourceId"] = info.SourceId });
        return ReadImageBytesAsync($"Videos/{Segment(itemId)}/Trickplay/{info.Width}/{sheet}.jpg?{query}", 16 * 1024 * 1024, token);
    }
}
