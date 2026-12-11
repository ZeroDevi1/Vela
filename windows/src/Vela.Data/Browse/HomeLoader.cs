using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>首页左上角的分类。</summary>
public enum HomeCategory { Home, Movies, TvShows }

public static class HomeCategoryExtensions
{
    public static string Title(this HomeCategory category) => category switch
    {
        HomeCategory.Home => "首页",
        HomeCategory.Movies => "电影",
        _ => "剧集"
    };

    /// <summary>分类对应的条目类型；首页为 null（不限制）。</summary>
    public static string? ItemType(this HomeCategory category) => category switch
    {
        HomeCategory.Movies => "Movie",
        HomeCategory.TvShows => "Series",
        _ => null
    };
}

/// <summary>某个媒体库的「最近添加」分区。</summary>
public sealed record LibraryShelf(MediaItem Library, IReadOnlyList<MediaItem> Items, int Total);

/// <summary>某个风格的分区。</summary>
public sealed record GenreShelf(MediaItem Genre, IReadOnlyList<MediaItem> Items);

/// <summary>首页一次加载的结果。分区失败记录在 <see cref="Failures"/>，不把失败当成「没有内容」。</summary>
public sealed record HomeContent
{
    /// <summary>轮播条目（都有背景图）。</summary>
    public IReadOnlyList<MediaItem> Featured { get; init; } = [];
    public IReadOnlyList<MediaItem> Resume { get; init; } = [];
    public int ResumeTotal { get; init; }
    public IReadOnlyList<MediaItem> NextUp { get; init; } = [];
    public int NextUpTotal { get; init; }
    /// <summary>适合海报分区的媒体库（不含音乐、图书、播放列表、直播等）。</summary>
    public IReadOnlyList<MediaItem> Libraries { get; init; } = [];
    public IReadOnlyList<LibraryShelf> Shelves { get; init; } = [];
    /// <summary>分区名 → 失败原因。</summary>
    public IReadOnlyDictionary<string, string> Failures { get; init; } = new Dictionary<string, string>();

    public bool IsEmpty => Failures.Count == 0 && Featured.Count == 0 && Resume.Count == 0 && NextUp.Count == 0
        && Shelves.All(shelf => shelf.Items.Count == 0);
}

/// <summary>
/// 首页数据加载：轮播、继续观看、接下来播放、媒体库、各库最新；「电影」「剧集」分类下按风格分区。
/// 各分区并发加载、各自失败：单个分区失败只记录原因，不影响其他分区。无状态，可并发使用。
/// </summary>
public static class HomeLoader
{
    /// <summary>每个分区的条目数。</summary>
    private const int ShelfLimit = 16;
    /// <summary>轮播图数量。</summary>
    private const int FeaturedLimit = 8;
    /// <summary>每个分类最多显示的风格分区数（按条目数从多到少）。</summary>
    private const int GenreShelfLimit = 10;

    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public static async Task<HomeContent> LoadAsync(
        MediaServerClient client,
        CancellationToken cancellationToken = default,
        bool mergeVersions = true,
        IReadOnlyList<MediaItem>? existingFeatured = null)
    {
        var shouldFetchFeatured = existingFeatured is null or { Count: 0 };
        var featuredTask = shouldFetchFeatured
            ? Capture(() => client.ItemsAsync(
                new ItemQuery
                {
                    IncludeItemTypes = ["Movie", "Series"], Recursive = true, SortBy = ItemSortField.Random, Limit = FeaturedLimit,
                    ImageTypes = ["Backdrop"]
                },
                cancellationToken))
            : Task.FromResult<(ItemPage? Value, string? Error)>((null, null));
        var resumeTask = Capture(() => client.ResumeAsync(ShelfLimit, cancellationToken: cancellationToken));
        var nextUpTask = Capture(() => client.NextUpAsync(ShelfLimit, cancellationToken: cancellationToken));
        var librariesTask = Capture(() => client.UserViewsAsync(cancellationToken));

        var failures = new Dictionary<string, string>();
        var (featured, _) = await featuredTask.ConfigureAwait(false);
        var (resume, resumeError) = await resumeTask.ConfigureAwait(false);
        var (nextUp, nextUpError) = await nextUpTask.ConfigureAwait(false);
        var (views, librariesError) = await librariesTask.ConfigureAwait(false);
        if (resumeError is not null) failures["继续观看"] = resumeError;
        if (nextUpError is not null) failures["接下来播放"] = nextUpError;
        if (librariesError is not null) failures["媒体库"] = librariesError;

        IReadOnlyList<MediaItem> libraries = [.. (views ?? []).Where(view => ShelfQuery(view) is not null)];
        var shelfResults = await Task.WhenAll(libraries.Select(library =>
            Capture(() => client.ItemsAsync(ShelfQuery(library)!, cancellationToken)))).ConfigureAwait(false);
        var shelves = new List<LibraryShelf>();
        for (var index = 0; index < libraries.Count; index++)
        {
            var (page, error) = shelfResults[index];
            if (error is not null) failures[libraries[index].Name] = error;
            else if (page is { Items.Count: > 0 })
            {
                var items = mergeVersions ? MediaItemMerger.Merge(page.Items) : page.Items;
                shelves.Add(new LibraryShelf(libraries[index], items, page.Total));
            }
        }

        return new HomeContent
        {
            // 轮播只是装饰，失败时不提示；非手动刷新时沿用已有轮播避免返回首页自动换图。
            Featured = shouldFetchFeatured
                ? [.. (featured?.Items ?? []).Where(item => item.BackdropImageTags.Count > 0)]
                : existingFeatured!,
            Resume = resume?.Items ?? [],
            ResumeTotal = resume?.Total ?? 0,
            NextUp = nextUp?.Items ?? [],
            NextUpTotal = nextUp?.Total ?? 0,
            Libraries = libraries,
            Shelves = shelves,
            Failures = failures
        };
    }

    /// <summary>媒体库分区的查询；音乐、图书、播放列表、直播等不适合海报分区的库返回 null。</summary>
    public static ItemQuery? ShelfQuery(MediaItem library)
    {
        (string[] Types, ItemSortField Sort)? plan = library.CollectionType?.ToLowerInvariant() switch
        {
            "movies" => (["Movie"], ItemSortField.DateCreated),
            // 剧集按最近新增单集排序，追更的剧会排在前面。
            "tvshows" => (["Series"], ItemSortField.DateLastContentAdded),
            "boxsets" => (["BoxSet"], ItemSortField.DateCreated),
            "homevideos" => (["Video"], ItemSortField.DateCreated),
            "musicvideos" => (["MusicVideo"], ItemSortField.DateCreated),
            null or "mixed" or "" => (["Movie", "Series"], ItemSortField.DateCreated),
            _ => null
        };
        return plan is { } value
            ? new ItemQuery
            {
                ParentId = library.Id, IncludeItemTypes = value.Types, Recursive = true, SortBy = value.Sort, SortDescending = true,
                Limit = ShelfLimit
            }
            : null;
    }

    /// <summary>某个分类的风格分区：取该类型条目最多的若干风格，每个风格一行最新条目。单个风格失败只少一行。</summary>
    /// <returns>首页分类（没有条目类型）返回空列表。</returns>
    /// <exception cref="ApiException">风格列表本身加载失败。</exception>
    public static async Task<IReadOnlyList<GenreShelf>> LoadGenresAsync(
        HomeCategory category, MediaServerClient client, CancellationToken cancellationToken = default, bool mergeVersions = true)
    {
        if (category.ItemType() is not { } type) return [];
        var genres = (await client.FacetsAsync(ItemFacet.Genres, null, [type], cancellationToken).ConfigureAwait(false))
            .OrderByDescending(genre => genre.ChildCount ?? 0)
            .Take(GenreShelfLimit)
            .ToList();
        var results = await Task.WhenAll(genres.Select(genre => Capture(() => client.ItemsAsync(
            new ItemQuery
            {
                IncludeItemTypes = [type], Recursive = true, SortBy = ItemSortField.DateCreated, SortDescending = true, Limit = ShelfLimit,
                GenreIds = [genre.Id]
            },
            cancellationToken)))).ConfigureAwait(false);
        return
        [
            .. genres.Zip(results)
                .Where(pair => pair.Second.Value is { Items.Count: > 0 })
                .Select(pair => new GenreShelf(pair.First, mergeVersions ? MediaItemMerger.Merge(pair.Second.Value!.Items) : pair.Second.Value!.Items))
        ];
    }

    /// <summary>执行请求并把 <see cref="ApiException"/> 转成错误文字，使并发的各分区互不影响。取消照常传播。</summary>
    private static async Task<(T? Value, string? Error)> Capture<T>(Func<Task<T>> load) where T : class
    {
        try
        {
            return (await load().ConfigureAwait(false), null);
        }
        catch (ApiException error)
        {
            return (null, error.Message);
        }
    }
}
