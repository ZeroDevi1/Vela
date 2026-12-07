using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>搜索结果分类。</summary>
public enum SearchKind { Movie, Series, Episode }

public static class SearchKindExtensions
{
    public static string Title(this SearchKind kind) => kind switch
    {
        SearchKind.Movie => "电影",
        SearchKind.Series => "剧集",
        _ => "单集"
    };

    /// <summary>视频 / 音乐视频 / 合集归入电影，季归入剧集，其余类型不显示。</summary>
    public static bool Matches(this SearchKind kind, MediaItem item) => kind switch
    {
        SearchKind.Movie => item.Kind is MediaItemKind.Movie or MediaItemKind.Video or MediaItemKind.MusicVideo or MediaItemKind.BoxSet,
        SearchKind.Series => item.Kind is MediaItemKind.Series or MediaItemKind.Season,
        _ => item.Kind == MediaItemKind.Episode
    };
}

/// <summary>聚合搜索结果的整理规则（纯逻辑）。</summary>
public static class SearchResults
{
    /// <summary>所有服务器的结果合并后按相关度排序；同一匹配等级内保持服务器顺序。</summary>
    public static IReadOnlyList<MediaItem> Ranked(IEnumerable<FederatedSearchSection> sections, string query) =>
        SearchRanking.Rank(sections.SelectMany(section => section.Items), query, item => [item.Name, item.SeriesName]);

    /// <summary>输入联想：已返回结果中最匹配的标题，去重、不含与输入相同的项，最多 6 个。</summary>
    public static IReadOnlyList<string> Completions(IEnumerable<MediaItem> ranked, string query) =>
        [.. ranked.Select(MediaPresentation.SeriesOrName).Where(title => title != query).Distinct().Take(6)];

    /// <summary>卡片副标题：集号或年份；搜索了多台服务器时附上来源服务器名。</summary>
    public static string? Subtitle(MediaItem item, IReadOnlyList<FederatedSearchSection> sections)
    {
        var basis = MediaPresentation.LabelOrYear(item);
        if (sections.Count <= 1 || sections.FirstOrDefault(section => section.SourceId == item.ServerId) is not { } source) return basis;
        return basis is null ? source.SourceName : $"{basis} · {source.SourceName}";
    }
}

/// <summary>「我的媒体」顶部的发现入口。</summary>
public enum DiscoverFeed { Recommendations, Watched, Awards }

public static class DiscoverFeedExtensions
{
    public static string Title(this DiscoverFeed feed) => feed switch
    {
        DiscoverFeed.Recommendations => "为你推荐",
        DiscoverFeed.Watched => "已观看",
        _ => "获奖作品"
    };
}

/// <summary>带标题的一行条目。</summary>
public sealed record TitledShelf(string Title, IReadOnlyList<MediaItem> Items);

/// <summary>「为你推荐」「已观看」的数据加载。无状态。</summary>
public static class DiscoverFeeds
{
    /// <summary>「已观看」每类最多取的条目数。</summary>
    private const int WatchedLimit = 30;

    /// <summary>服务器的电影推荐：按每个电影库请求后同名分组合并。没有识别出电影库时不限定父级。</summary>
    /// <exception cref="ApiException">请求失败。</exception>
    public static async Task<IReadOnlyList<TitledShelf>> RecommendationsAsync(MediaServerClient client, CancellationToken cancellationToken = default)
    {
        var libraries = (await client.UserViewsAsync(cancellationToken).ConfigureAwait(false))
            .Where(view => view.CollectionType == "movies").ToList();
        IEnumerable<string?> parents = libraries.Count == 0 ? [null] : libraries.Select(library => (string?)library.Id);
        var all = new List<MediaRecommendation>();
        foreach (var parent in parents)
        {
            all.AddRange(await client.MovieRecommendationsAsync(parent, cancellationToken: cancellationToken).ConfigureAwait(false));
        }
        return [.. MediaRecommendation.Merged(all).Select(group => new TitledShelf(group.Title ?? "", group.Items))];
    }

    /// <summary>
    /// 已看过的电影、剧集与单集（按最近播放排序）。剧集按单集的最近播放顺序列出
    /// （服务器不直接给「已看剧集」的播放时间）；单部剧取不到时跳过。空的分类不返回。
    /// </summary>
    /// <exception cref="ApiException">电影或单集列表请求失败。</exception>
    public static async Task<IReadOnlyList<TitledShelf>> WatchedAsync(MediaServerClient client, CancellationToken cancellationToken = default)
    {
        static ItemQuery Query(string type) => new()
        {
            IncludeItemTypes = [type], Recursive = true, SortBy = ItemSortField.DatePlayed, SortDescending = true, Limit = WatchedLimit,
            IsPlayed = true
        };
        var moviesTask = client.ItemsAsync(Query("Movie"), cancellationToken);
        var episodesTask = client.ItemsAsync(Query("Episode"), cancellationToken);
        var movies = (await moviesTask.ConfigureAwait(false)).Items;
        var episodes = (await episodesTask.ConfigureAwait(false)).Items;

        var series = new List<MediaItem>();
        foreach (var id in episodes.Select(episode => episode.SeriesId).OfType<string>().Distinct().Take(WatchedLimit))
        {
            try
            {
                series.Add(await client.ItemAsync(id, cancellationToken).ConfigureAwait(false));
            }
            catch (ApiException)
            {
                // 剧已被删除或无权访问：少显示一部，不影响其余。
            }
        }
        TitledShelf[] shelves = [new("电影", movies), new("剧集", series), new("单集", episodes)];
        return [.. shelves.Where(shelf => shelf.Items.Count > 0)];
    }
}
