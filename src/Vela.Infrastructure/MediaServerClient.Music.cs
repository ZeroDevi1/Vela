using System.Globalization;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取专辑或歌单的完整音频队列，逐页保留重复条目；混合视频歌单明确拒绝。</summary>
    /// <param name="userId">固定用户身份。</param>
    /// <param name="parent">已读取的专辑或歌单详情。</param>
    /// <param name="token">用户取消或页面离开信号。</param>
    /// <returns>完整队列；超过一万项、分页截断或非音频内容时抛异常，不静默缩短。</returns>
    public async Task<AudioQueue> GetAudioQueueAsync(string userId, MediaItem parent, CancellationToken token)
    {
        if (parent.Type is not ("MusicAlbum" or "Playlist")) throw new ArgumentException("请选择专辑或歌单。", nameof(parent));
        var items = new List<MediaItem>();
        while (true)
        {
            // 偏移使用实际累计数，歌单不能按媒体 ID 去重，否则重复曲目会破坏位置。
            var page = parent.Type == "Playlist" ? await GetPlaylistItemsAsync(userId, parent.Id, items.Count, token)
                : await GetItemsAsync(userId, new MediaQuery { ParentId = parent.Id, Start = items.Count, Limit = 100, Sort = MediaSort.IndexNumber, Types = ["Audio"] }, token);
            if (items.Count + page.Items.Count > 10_000) throw new InvalidDataException("队列超过一万项，请缩小歌单范围。");
            items.AddRange(page.Items);
            if (page.TotalCount is { } total)
            {
                if (items.Count >= total) break;
                if (page.Items.Count == 0) throw new InvalidDataException("音频队列分页提前结束。");
            }
            else if (page.Items.Count < 100) break;
            token.ThrowIfCancellationRequested();
        }
        return new AudioQueue(items);
    }

    /// <summary>读取歌单的有序条目；相同媒体允许重复出现，不按名称或 ID 去重。</summary>
    /// <param name="userId">当前客户端绑定的服务端用户。</param>
    /// <param name="playlistId">歌单条目 ID，编码为单个路径段。</param>
    /// <param name="start">零起点分页偏移，必须非负。</param>
    /// <param name="token">离开详情或切换分页时取消。</param>
    /// <returns>最多 100 个条目和服务端总数；错误直接传播。</returns>
    public async Task<MediaPage> GetPlaylistItemsAsync(string userId, string playlistId, int start, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        // 使用歌单专用端点保留用户编排的顺序；ParentId 查询不能替代此契约。
        var query = Query(new() { ["UserId"] = userId, ["StartIndex"] = start.ToString(CultureInfo.InvariantCulture),
            ["Limit"] = "100", ["Fields"] = MetadataFields, ["EnableUserData"] = "true" });
        using var json = await SendAsync(HttpMethod.Get, $"Playlists/{Segment(playlistId)}/Items?{query}", null, token);
        return ReadPage(json.RootElement);
    }
}
