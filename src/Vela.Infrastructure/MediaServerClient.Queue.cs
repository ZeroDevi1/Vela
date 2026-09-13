using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>按服务器的全系列顺序查找下一集，跨季及跨分页保留实际条目身份。</summary>
    /// <param name="userId">本播放窗口固定账号的用户 ID。</param>
    /// <param name="current">当前单集，必须含系列 ID；不通过标题或集号猜测相邻项。</param>
    /// <param name="cancellationToken">切集或窗口生命周期取消信号。</param>
    /// <returns>后续单集完整详情；已是最后一集为 null，当前条目不在系列中或坏分页显式失败。</returns>
    public async Task<MediaItem?> GetFollowingEpisodeAsync(string userId, MediaItem current, CancellationToken cancellationToken)
        => await GetAdjacentEpisodeAsync(userId, current, 1, cancellationToken);

    /// <summary>按服务器顺序查找相邻单集，支持跨季和跨页，不通过集号推算身份。</summary>
    /// <param name="userId">固定账号的用户 ID。</param>
    /// <param name="current">当前单集及系列身份。</param>
    /// <param name="direction">-1 为上一集，1 为下一集。</param>
    /// <param name="cancellationToken">播放窗口取消信号。</param>
    /// <returns>完整相邻详情；首尾边界返回 null，分页或身份异常抛出。</returns>
    public async Task<MediaItem?> GetAdjacentEpisodeAsync(string userId, MediaItem current, int direction, CancellationToken cancellationToken)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        // previous 跨分页保存上一项；found 表示当前项已出现，seen 防止服务端重复分页。
        MediaItem? previous = null;
        if (current.Type != "Episode" || current.Metadata.SeriesId is not { Length: > 0 } seriesId)
            throw new ArgumentException("相邻单集需要明确的系列身份。", nameof(current));
        var found = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        while (true)
        {
            var page = await GetEpisodesAsync(userId, seriesId, null, start, cancellationToken);
            foreach (var episode in page.Items)
            {
                // 重复 ID 意味着分页不稳定，不能循环请求或跳到错误单集。
                if (!seen.Add(episode.Id)) throw new InvalidDataException("系列分页包含重复单集。");
                if (episode.Type != "Episode") continue;
                if (found) return await GetItemAsync(userId, episode.Id, cancellationToken);
                found = episode.Id == current.Id;
                if (found && direction == -1)
                    return previous is null ? null : await GetItemAsync(userId, previous.Id, cancellationToken);
                previous = episode;
            }
            start = checked(start + page.Items.Count);
            if (page.Items.Count == 0 || (page.TotalCount is { } total ? start >= total : page.Items.Count < 100)) break;
        }
        if (!found) throw new InvalidDataException("当前单集不在服务器系列列表中。");
        return null;
    }
}
