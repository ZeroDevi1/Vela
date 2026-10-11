using Vela.Core;

namespace Vela.Network;

/// <summary>
/// 服务器「为你推荐」的一组（<c>/Movies/Recommendations</c>，Jellyfin 与 Emby 相同）：
/// 按最近观看 / 喜欢的条目、导演、演员给出的相似电影。
/// </summary>
/// <param name="Kind">服务器的推荐类型，如 <c>SimilarToRecentlyPlayed</c>、<c>HasLikedActor</c>。</param>
/// <param name="BaselineName">推荐依据（条目名或人名）。</param>
public sealed record MediaRecommendation(string? Kind, string? BaselineName, IReadOnlyList<MediaItem> Items)
{
    /// <summary>分组标题；依据缺失时为 null。</summary>
    public string? Title
    {
        get
        {
            var baseline = BaselineName?.Trim();
            if (string.IsNullOrEmpty(baseline)) return null;
            return Kind switch
            {
                "HasDirectorFromRecentlyPlayed" or "HasLikedDirector" => $"{baseline} 执导",
                "HasActorFromRecentlyPlayed" or "HasLikedActor" => $"{baseline} 主演",
                "SimilarToLikedItem" => $"因为你喜欢《{baseline}》",
                "SimilarToRecentlyPlayed" => $"因为你看过《{baseline}》",
                _ => baseline
            };
        }
    }

    /// <summary>同名分组合并（多个电影库各返回一份），条目按 id 去重，空组与无标题的组丢弃，保持首次出现的顺序。</summary>
    public static IReadOnlyList<MediaRecommendation> Merged(IEnumerable<MediaRecommendation> groups)
    {
        var order = new List<string>();
        var byTitle = new Dictionary<string, MediaRecommendation>();
        foreach (var group in groups)
        {
            if (group.Title is not { } title || group.Items.Count == 0) continue;
            if (byTitle.TryGetValue(title, out var existing))
            {
                var known = existing.Items.Select(item => item.Id).ToHashSet();
                byTitle[title] = existing with { Items = [.. existing.Items, .. group.Items.Where(item => known.Add(item.Id))] };
            }
            else
            {
                order.Add(title);
                byTitle[title] = group;
            }
        }
        return [.. order.Select(title => byTitle[title])];
    }
}

internal sealed record RecommendationDto
{
    public string? BaselineItemName { get; init; }
    public string? RecommendationType { get; init; }
    public List<BaseItemDto>? Items { get; init; }
}

public sealed partial class MediaServerClient
{
    /// <summary>电影推荐；<paramref name="parentId"/> 为电影库 id（null 为全部库）。</summary>
    public async Task<IReadOnlyList<MediaRecommendation>> MovieRecommendationsAsync(
        string? parentId, int categoryLimit = 8, int itemLimit = 18, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem>
        {
            Q("UserId", UserId), Q("CategoryLimit", categoryLimit), Q("ItemLimit", itemLimit), Q("Fields", ListFields)
        };
        if (parentId is not null) query.Add(Q("ParentId", parentId));
        var groups = await GetAsync<List<RecommendationDto>>("/Movies/Recommendations", query, cancellationToken).ConfigureAwait(false);
        return [.. groups.Select(group => new MediaRecommendation(group.RecommendationType, group.BaselineItemName, Map(group.Items ?? [])))];
    }
}
