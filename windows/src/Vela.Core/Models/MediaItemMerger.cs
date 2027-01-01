namespace Vela.Core;

/// <summary>
/// 把同一部电影的多个库条目（不同版本的文件被刮削成独立条目）合并成一项显示。
/// 只按 provider id（TMDB 优先，其次 IMDb）精确匹配，不按标题模糊匹配；没有 provider id 的条目原样保留。
/// 只合并电影：剧集合并会打乱季 / 集结构。合并后保留首次出现的条目（保持排序），其余条目 id 记入 <see cref="MediaItem.MergedItemIds"/>。
/// </summary>
public static class MediaItemMerger
{
    public static IReadOnlyList<MediaItem> Merge(IEnumerable<MediaItem> items)
    {
        var result = new List<MediaItem>();
        Append(result, new Dictionary<string, int>(), items);
        return result;
    }

    /// <summary>分页列表按原始顺序追加，只为新页构造合并键，保留跨页的首个版本及其位置。</summary>
    public sealed class Pages
    {
        private readonly List<MediaItem> _items = [];
        private readonly Dictionary<string, int> _index = [];

        public IReadOnlyList<MediaItem> AddPage(IEnumerable<MediaItem> page)
        {
            Append(_items, _index, page);
            return _items.ToArray();
        }
    }

    private static void Append(List<MediaItem> result, Dictionary<string, int> indexByKey, IEnumerable<MediaItem> items)
    {
        foreach (var item in items)
        {
            if (MergeKey(item) is not { } key)
            {
                result.Add(item);
                continue;
            }
            if (!indexByKey.TryGetValue(key, out var index))
            {
                indexByKey[key] = result.Count;
                result.Add(item);
                continue;
            }
            var kept = result[index];
            // 同一条目重复出现（分页重叠）时不重复记入。
            if (kept.Id == item.Id || kept.MergedItemIds.Contains(item.Id)) continue;
            result[index] = kept with
            {
                MergedItemIds = [.. kept.MergedItemIds, item.Id],
                // 合并后的观看状态：任一版本看过即视为看过。
                IsPlayed = kept.IsPlayed || item.IsPlayed
            };
        }
    }

    /// <summary>合并键；非电影或没有可用 provider id 时为 null（不参与合并）。</summary>
    internal static string? MergeKey(MediaItem item)
    {
        if (item.Kind != MediaItemKind.Movie) return null;
        if (item.ProviderIds.TryGetValue("tmdb", out var tmdb) && tmdb.Length > 0) return $"{item.ServerId}|tmdb|{tmdb}";
        if (item.ProviderIds.TryGetValue("imdb", out var imdb) && imdb.Length > 0) return $"{item.ServerId}|imdb|{imdb}";
        return null;
    }
}
