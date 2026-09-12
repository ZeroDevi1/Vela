using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取固定用户可见的附加视频分段，保持来源顺序、排除主条目；不把分段当作同片的媒体版本。</summary>
    /// <remarks>此端点无分页参数。缺字段、重复分段 ID、非视频或返回数量不一致时失败，不截断为成功结果。网络错误向调用方传播。</remarks>
    public async Task<IReadOnlyList<MediaItem>> GetAdditionalPartsAsync(string userId, string itemId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId); ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (_token is null) throw new InvalidOperationException("读取影片分段需要认证。");
        using var json = await SendAsync(HttpMethod.Get, $"Videos/{Segment(itemId)}/AdditionalParts?{Query(new() { ["UserId"] = userId })}", null, token);
        var page = ReadPage(json.RootElement);
        if (page.TotalCount is { } total && total != page.Items.Count) throw new InvalidDataException("影片分段数量与响应不一致。");
        var seen = new HashSet<string>(StringComparer.Ordinal); var parts = new List<MediaItem>();
        foreach (var item in page.Items)
        {
            if (item.Id == itemId) continue;
            if (!seen.Add(item.Id) || item.Type is not ("Movie" or "Video" or "Episode") || item.IsFolder)
                throw new InvalidDataException("影片分段身份无效。");
            parts.Add(item);
        }
        return parts;
    }
}
