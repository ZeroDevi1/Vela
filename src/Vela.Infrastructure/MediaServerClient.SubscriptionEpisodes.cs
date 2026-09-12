using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>完整读取固定系列的季内单集；保留季号缺失的记录供调用方标记未知。重复/空洞/变化分页失败，最多 10000 条。</summary>
    public async Task<IReadOnlyList<MediaItem>> GetSubscriptionEpisodesAsync(string userId, string seriesId, int season, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(season);
        var result = new List<MediaItem>(); var ids = new HashSet<string>(StringComparer.Ordinal); var start = 0; int? expectedTotal = null;
        while (true)
        {
            if (start >= 10000) throw new InvalidDataException("系列单集数量超过读取上限。");
            var page = await GetEpisodesAsync(userId, seriesId, null, start, token);
            if (page.TotalCount is { } total)
            {
                if (total < 0 || expectedTotal is { } previous && total != previous) throw new InvalidDataException("单集分页总数发生变化。");
                expectedTotal = total;
            }
            foreach (var item in page.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) || item.Type != "Episode"
                    || item.Metadata.SeriesId is { Length: > 0 } actual && actual != seriesId)
                    throw new InvalidDataException("单集身份或分页不一致。");
                if (item.Metadata.ParentIndexNumber is null || item.Metadata.ParentIndexNumber == season) result.Add(item);
            }
            start = checked(start + page.Items.Count);
            if (start > 10000 || expectedTotal is { } count && start > count) throw new InvalidDataException("单集分页范围无效。");
            if (page.Items.Count == 0 && expectedTotal > start) throw new InvalidDataException("单集分页提前结束。");
            if (expectedTotal is { } known ? start >= known : page.Items.Count < 100) break;
        }
        return result;
    }
}
