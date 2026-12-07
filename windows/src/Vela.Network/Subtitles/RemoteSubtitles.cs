using System.Text.Json.Serialization;

namespace Vela.Network;

/// <summary>
/// 服务器端在线字幕搜索结果（Jellyfin / Emby 的 <c>RemoteSubtitleInfo</c>）。
/// 搜索与下载都由服务器的字幕插件完成（如 OpenSubtitles），下载后字幕保存为该条目的外挂字幕，所有客户端可用。
/// 需要账号具备「字幕管理」权限，否则服务器返回 403。
/// </summary>
public sealed record RemoteSubtitle
{
    public required string Id { get; init; }
    public string? Name { get; init; }
    public string? ProviderName { get; init; }
    public string? Format { get; init; }
    public string? Author { get; init; }
    public string? Comment { get; init; }
    public int? DownloadCount { get; init; }
    public double? CommunityRating { get; init; }
    /// <summary>按文件哈希精确匹配（与视频文件逐字节对应，时间轴最可靠）。</summary>
    public bool? IsHashMatch { get; init; }
    [JsonPropertyName("ThreeLetterISOLanguageName")]
    public string? Language { get; init; }
}

public sealed partial class MediaServerClient
{
    /// <summary>在线搜索字幕。字幕插件要逐个查询外部站点，响应较慢，超时 60 秒。</summary>
    /// <param name="mediaSourceId">Emby 按版本区分（多版本条目时搜索对应文件的哈希）；Jellyfin 忽略该参数。</param>
    /// <param name="language">ISO 639-2 三字母语言代码（<c>chi</c>、<c>eng</c> …），与服务器 <c>Language</c> 字段一致。</param>
    public async Task<IReadOnlyList<RemoteSubtitle>> SearchRemoteSubtitlesAsync(
        string itemId, string? mediaSourceId, string language, CancellationToken cancellationToken = default) =>
        await _http.DecodeAsync<List<RemoteSubtitle>>(
            new ApiRequest($"/Items/{itemId}/RemoteSearch/Subtitles/{language}")
            {
                Query = mediaSourceId is null ? [] : [Q("MediaSourceId", mediaSourceId)], Timeout = TimeSpan.FromSeconds(60)
            },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);

    /// <summary>让服务器下载所选字幕并保存为该条目的外挂字幕。服务器随后刷新条目，新字幕要稍后才出现在媒体流列表中。</summary>
    public Task DownloadRemoteSubtitleAsync(string itemId, string subtitleId, CancellationToken cancellationToken = default) =>
        _http.DataAsync(
            // 字幕 id 可能含 `/` 等字符，作为单个路径段编码。
            new ApiRequest($"/Items/{itemId}/RemoteSearch/Subtitles/{Uri.EscapeDataString(subtitleId)}")
            {
                Method = HttpMethod.Post, Timeout = TimeSpan.FromSeconds(60)
            },
            BaseUrl, Headers, cancellationToken);
}
