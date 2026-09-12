namespace Vela.Domain;

public sealed record SubscriptionResource(ServerAccount Account, MediaItem Item);
public sealed record SubscriptionEpisode(int Number, IReadOnlyList<SubscriptionResource> Resources)
{
    public bool Watched => Resources.Any(row => row.Item.Played == true);
    public bool Pending => !Watched && Resources.Any(row => row.Item.Played == false);
}

/// <summary>一次订阅片库检查；不完整结果只能表达已知范围，不能推断离线服务器的观看状态。</summary>
public sealed record SubscriptionUpdates(SubscriptionRecord Record, IReadOnlyList<SubscriptionResource> Resources,
    IReadOnlyList<SubscriptionEpisode> Episodes, IReadOnlyList<string> Issues, bool Complete, bool ProgressKnown)
{
    public string Title => Record.DisplayName;
    public int Watched => Episodes.Count(row => row.Watched);
    public int Pending => Record.MediaType == CatalogMediaType.Movie
        ? Resources.Any(row => row.Item.Played == true) ? 0 : Resources.Any(row => row.Item.Played == false) ? 1 : 0
        : Episodes.Count(row => row.Pending);
    public string Summary => (ProgressKnown ? "已核对" : "部分或未知") + " · " + (Record.MediaType == CatalogMediaType.Movie
        ? $"{Resources.Count} 个电影资源 · 已知待看 {Pending} 部"
        : $"已知入库 {Episodes.Count} 集 · 已看 {Watched} 集 · 待看 {Pending} 集")
        + (Record.Season is { } season ? $" · 第 {season} 季" : "");
}

public static class SubscriptionUpdateSummary
{
    /// <summary>同季同集跨服合并；任一资源已看即计一次已看，多集文件展开最多 1000 集，字段缺失保留问题而不补造进度。</summary>
    public static SubscriptionUpdates Create(SubscriptionRecord record, IReadOnlyList<SubscriptionResource> resources,
        IReadOnlyList<SubscriptionResource> episodes, IReadOnlyList<string> issues, bool complete)
    {
        var messages = issues.ToList();
        var groups = new Dictionary<int, List<SubscriptionResource>>();
        var unknown = false;
        foreach (var row in episodes.DistinctBy(row => (row.Account.Id, row.Item.Id)))
        {
            if (row.Item.Type != "Episode" || row.Item.Metadata.ParentIndexNumber != record.Season || row.Item.Metadata.IndexNumber is not (> 0))
            { unknown = true; messages.Add($"{row.Account.DisplayName} · {row.Item.Name}：季号或集号缺失/不匹配，未计入集数。"); continue; }
            var start = row.Item.Metadata.IndexNumber.Value; var end = row.Item.Metadata.IndexNumberEnd ?? start;
            if (end < start || (long)end - start >= 1000)
            { unknown = true; messages.Add($"{row.Account.DisplayName} · {row.Item.Name}：多集范围无效，仅保留起始集。"); end = start; }
            if (row.Item.Played is null) unknown = true;
            for (var number = (long)start; number <= end; number++)
            {
                if (!groups.TryGetValue((int)number, out var values)) groups[(int)number] = values = [];
                values.Add(row);
            }
        }
        if (episodes.Any(row => row.Item.Played is null)) messages.Add("部分单集缺少已看状态，待看仅表示已知资源范围。");
        if (record.MediaType == CatalogMediaType.Movie && resources.Any(row => row.Item.Played is null))
        { unknown = true; messages.Add("部分电影资源缺少已看状态。"); }
        return new(record, resources, groups.OrderBy(row => row.Key).Select(row => new SubscriptionEpisode(row.Key, row.Value)).ToArray(),
            messages.Distinct().ToArray(), complete, complete && !unknown);
    }
}
