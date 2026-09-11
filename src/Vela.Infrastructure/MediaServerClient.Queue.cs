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
    {
        if (current.Type != "Episode" || current.Metadata.SeriesId is not { Length: > 0 } seriesId)
            throw new ArgumentException("下一集需要明确的系列身份。", nameof(current));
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
            }
            start = checked(start + page.Items.Count);
            if (page.Items.Count == 0 || (page.TotalCount is { } total ? start >= total : page.Items.Count < 100)) break;
        }
        if (!found) throw new InvalidDataException("当前单集不在服务器系列列表中。");
        return null;
    }
}
