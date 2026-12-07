using System.Globalization;
using System.Text.Json.Serialization;

namespace Vela.Network;

/// <summary>Jellyfin Trickplay 缩略图板规格。</summary>
public sealed record JellyfinTrickplayLayout
{
    public int Width { get; init; }
    public int Height { get; init; }
    [JsonPropertyName("TileWidth")]
    public int Columns { get; init; }
    [JsonPropertyName("TileHeight")]
    public int Rows { get; init; }
    public int ThumbnailCount { get; init; }
    /// <summary>相邻预览帧的时间间隔（毫秒）。</summary>
    public int Interval { get; init; }
}

/// <summary>Emby BIF / ThumbnailSet 的单帧索引条目。</summary>
public sealed record EmbySeekThumbnail
{
    public long PositionTicks { get; init; }
    public string? ImageTag { get; init; }
}

internal sealed record TrickplayManifestDto
{
    public Dictionary<string, Dictionary<string, JellyfinTrickplayLayout>>? Trickplay { get; init; }
}

internal sealed record EmbyThumbnailSetDto
{
    public List<EmbySeekThumbnail>? Thumbnails { get; init; }
}

public sealed partial class MediaServerClient
{
    private static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(4);

    /// <summary>查询 Jellyfin 媒体源的 Trickplay 图板列表；服务器未生成时返回空列表。</summary>
    public async Task<IReadOnlyList<JellyfinTrickplayLayout>> TrickplayLayoutsAsync(
        string itemId, string mediaSourceId, CancellationToken cancellationToken = default)
    {
        var manifest = await _http.DecodeAsync<TrickplayManifestDto>(
            new ApiRequest($"/Users/{UserId}/Items/{itemId}") { Query = [Q("Fields", "Trickplay")], Timeout = PreviewTimeout },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        if (manifest.Trickplay is null) return [];
        var normalized = NormalizeSourceId(mediaSourceId);
        foreach (var (key, layouts) in manifest.Trickplay)
        {
            if (NormalizeSourceId(key) == normalized) return [.. layouts.Values];
        }
        return [];
    }

    /// <summary>下载一张 Jellyfin Trickplay 图板（JPEG 字节）。</summary>
    public Task<byte[]> TrickplayTileAsync(
        string itemId, string mediaSourceId, int width, int index, CancellationToken cancellationToken = default) =>
        SeekPreviewDataAsync($"/Videos/{itemId}/Trickplay/{width}/{index}.jpg", [Q("MediaSourceId", mediaSourceId)], cancellationToken);

    /// <summary>查询 Emby BIF / ThumbnailSet 索引列表。</summary>
    public async Task<IReadOnlyList<EmbySeekThumbnail>> EmbySeekThumbnailsAsync(
        string itemId, CancellationToken cancellationToken = default)
    {
        var result = await _http.DecodeAsync<EmbyThumbnailSetDto>(
            new ApiRequest($"/Items/{itemId}/ThumbnailSet") { Timeout = PreviewTimeout },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        return result.Thumbnails ?? [];
    }

    /// <summary>生成单张 Emby 预览缩略图的直接图片地址（可供 RemoteImage 直接加载与磁盘缓存，用于章节缩略图回退）。</summary>
    public Uri EmbySeekThumbnailUrl(string itemId, string mediaSourceId, EmbySeekThumbnail thumbnail, int maxWidth = 480)
    {
        var query = new List<QueryItem>
        {
            Q("MediaSourceId", mediaSourceId),
            Q("PositionTicks", thumbnail.PositionTicks.ToString(CultureInfo.InvariantCulture)),
            Q("MaxWidth", maxWidth)
        };
        if (!string.IsNullOrEmpty(thumbnail.ImageTag)) query.Add(Q("Tag", thumbnail.ImageTag));
        return HttpApiClient.MakeUrl(BaseUrl, $"/Items/{itemId}/Images/Thumbnail", query);
    }

    /// <summary>下载单张 Emby 预览缩略图（JPEG 字节）。</summary>
    public Task<byte[]> EmbySeekThumbnailAsync(
        string itemId, string mediaSourceId, EmbySeekThumbnail thumbnail, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem>
        {
            Q("MediaSourceId", mediaSourceId),
            Q("PositionTicks", thumbnail.PositionTicks.ToString(CultureInfo.InvariantCulture)),
            Q("MaxWidth", "480")
        };
        if (!string.IsNullOrEmpty(thumbnail.ImageTag)) query.Add(Q("Tag", thumbnail.ImageTag));
        return SeekPreviewDataAsync($"/Items/{itemId}/Images/Thumbnail", query, cancellationToken);
    }

    private async Task<byte[]> SeekPreviewDataAsync(string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(Headers) { ["Accept"] = "image/jpeg,image/*" };
        var response = await _http.DataAsync(
            new ApiRequest(path) { Query = query, Timeout = PreviewTimeout }, BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        return response.Data;
    }

    private static string NormalizeSourceId(string id) => id.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
}
