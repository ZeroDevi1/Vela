namespace Vela.Domain;

/// <summary>MoviePilot 订阅记录，以服务端行 ID 为身份；缺少目录编号、年份或季号不使记录消失。</summary>
public sealed record SubscriptionRecord(int Id, string Name, string Type, string Year, int? Season, int? TmdbId,
    string DoubanId, int? BangumiId, string State, string Added, string Updated, int? TotalEpisodes, string EpisodeGroup)
{
    public CatalogMediaType? MediaType => Type switch { "电影" or "movie" => CatalogMediaType.Movie, "电视剧" or "tv" => CatalogMediaType.Tv, _ => null };
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"未命名订阅 #{Id}" : Name;
    public string TypeLabel => MediaType switch { CatalogMediaType.Movie => "电影", CatalogMediaType.Tv => "剧集", _ => Type.Length == 0 ? "类型未知" : Type };
    public string StateLabel => State switch { "N" => "新建", "R" => "订阅中", "P" => "待定", "S" => "暂停", "" => "状态未知", _ => $"其他状态（{State}）" };
    public string Summary => $"{TypeLabel} · {(Year.Length > 0 ? Year : "年份未定")}"
        + (MediaType == CatalogMediaType.Tv ? Season is { } season ? $" · 第 {season} 季" : " · 季号未知" : "") + $" · {StateLabel}";
    public CatalogIdentity? Catalog => MediaType is { } type && TmdbId is > 0 and { } id ? new(type, id) : null;
}

public enum SubscriptionTypeFilter { All, Movies, Series, Unknown }
public enum SubscriptionSort { ServerOrder, Name, Year, Season }

/// <summary>在完整服务端快照上筛选/排序，不按 TMDB ID 合并不同订阅行；未筛选时保留所有记录。</summary>
public static class SubscriptionQuery
{
    public static IReadOnlyList<SubscriptionRecord> Apply(IReadOnlyList<SubscriptionRecord> records, string search,
        SubscriptionTypeFilter type, string? state, SubscriptionSort sort)
    {
        if (!Enum.IsDefined(type) || !Enum.IsDefined(sort)) throw new ArgumentException("订阅筛选无效。");
        var query = search.Trim();
        IEnumerable<SubscriptionRecord> rows = records.Where(row => (query.Length == 0 || row.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.Year.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == query)
            && (state is null || row.State == state)
            && (type == SubscriptionTypeFilter.All || type == SubscriptionTypeFilter.Movies && row.MediaType == CatalogMediaType.Movie
                || type == SubscriptionTypeFilter.Series && row.MediaType == CatalogMediaType.Tv || type == SubscriptionTypeFilter.Unknown && row.MediaType is null));
        rows = sort switch
        {
            SubscriptionSort.Name => rows.OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            SubscriptionSort.Year => rows.OrderByDescending(row => int.TryParse(row.Year, out var year) ? year : (int?)null),
            SubscriptionSort.Season => rows.OrderBy(row => row.Season is null).ThenBy(row => row.Season),
            _ => rows
        };
        return rows.ToArray();
    }
}
