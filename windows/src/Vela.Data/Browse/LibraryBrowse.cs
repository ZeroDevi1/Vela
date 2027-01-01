using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>媒体库页的分段。</summary>
public enum LibraryTab { All, Recommended, Genres, Folders }

/// <summary>网格卡片样式：竖版海报或横版剧照。全局记住。</summary>
public enum LibraryImageStyle { Poster, Landscape }

/// <summary>媒体库排序：字段 + 方向，按库分别记住（键 <c>library.sort.{库 id}</c>，值 <c>字段:asc|desc</c>，与 macOS 版一致）。</summary>
public sealed record LibrarySort(ItemSortField Field, bool Descending)
{
    public sealed record Option(ItemSortField Field, string Title);

    /// <summary>没有记录时的默认排序：按添加日期倒序。</summary>
    public static LibrarySort Default { get; } = new(ItemSortField.DateCreated, true);

    /// <summary>某类媒体库可选的排序字段；剧集库多一项「最后一集添加日期」。</summary>
    public static IReadOnlyList<Option> Options(string? collectionType)
    {
        var options = new List<Option>
        {
            new(ItemSortField.Name, "名称"),
            new(ItemSortField.DateCreated, "添加日期"),
            new(ItemSortField.PremiereDate, "发行日期"),
            new(ItemSortField.ProductionYear, "年份"),
            new(ItemSortField.CommunityRating, "IMDb 评分"),
            new(ItemSortField.CriticRating, "影评人评分"),
            new(ItemSortField.DatePlayed, "播放日期")
        };
        if (string.Equals(collectionType, "tvshows", StringComparison.OrdinalIgnoreCase))
        {
            options.Add(new(ItemSortField.DateLastContentAdded, "最后一集添加日期"));
        }
        options.AddRange([new(ItemSortField.PlayCount, "播放次数"), new(ItemSortField.Random, "随机"), new(ItemSortField.OfficialRating, "分级")]);
        return options;
    }

    /// <summary>用户在排序菜单中选择某个字段：再次选择当前字段切换升 / 降序，换字段时名称升序、其余降序。</summary>
    public LibrarySort Selecting(ItemSortField field) =>
        field == Field ? this with { Descending = !Descending } : new LibrarySort(field, field != ItemSortField.Name);

    /// <summary>工具栏上的文字，例如「发行日期 ↓」；随机排序没有方向。</summary>
    public string Label(string? collectionType)
    {
        var title = Options(collectionType).FirstOrDefault(option => option.Field == Field)?.Title ?? "排序";
        return Field == ItemSortField.Random ? title : $"{title} {(Descending ? "↓" : "↑")}";
    }

    public static LibrarySort Load(PreferencesStore store, string libraryId)
    {
        var parts = store.GetString(Key(libraryId))?.Split(':');
        return parts is { Length: 2 } && Enum.TryParse<ItemSortField>(parts[0], out var field) && Enum.IsDefined(field)
            ? new LibrarySort(field, parts[1] == "desc")
            : Default;
    }

    public void Save(PreferencesStore store, string libraryId) => store.Set(Key(libraryId), $"{Field}:{(Descending ? "desc" : "asc")}");

    private static string Key(string libraryId) => $"library.sort.{libraryId}";
}

/// <summary>媒体库页的查询规则（纯逻辑）。</summary>
public static class LibraryBrowse
{
    private static string? Type(MediaItem library) => library.CollectionType?.ToLowerInvariant();

    /// <summary>按库类型取条目：合集库只列合集，其余库列影片 / 剧集 / 视频（不把合集混进电影库）。</summary>
    public static IReadOnlyList<string> ItemTypes(MediaItem library) => Type(library) switch
    {
        "boxsets" => ["BoxSet"],
        "movies" => ["Movie"],
        "tvshows" => ["Series"],
        _ => ["Movie", "Series", "Video", "BoxSet"]
    };

    /// <summary>「全部」分段的查询模板（不含排序、分页与观看状态）。</summary>
    /// <param name="showCollections">「列表中显示合集」：电影库把同一合集的电影折叠为合集条目。</param>
    public static ItemQuery AllItemsQuery(MediaItem library, bool showCollections)
    {
        var query = new ItemQuery { ParentId = library.Id, IncludeItemTypes = ItemTypes(library), Recursive = true };
        return showCollections && Type(library) == "movies"
            ? query with { CollapseBoxSets = true, IncludeItemTypes = [.. query.IncludeItemTypes, "BoxSet"] }
            : query;
    }

    /// <summary>可用的分段：合集库没有推荐 / 类型维度。</summary>
    public static IReadOnlyList<(LibraryTab Tab, string Title)> Tabs(MediaItem library) => Type(library) == "boxsets"
        ? [(LibraryTab.All, "全部"), (LibraryTab.Folders, "文件夹")]
        : [(LibraryTab.All, "全部"), (LibraryTab.Recommended, "推荐"), (LibraryTab.Genres, "类型"), (LibraryTab.Folders, "文件夹")];

    /// <summary>进入媒体库时默认打开的分段：未指定类型的混合内容库按「混合内容优先展示视图」，其余为「全部」。</summary>
    public static LibraryTab InitialTab(MediaItem library, MixedContentView mixedContentView) =>
        string.IsNullOrEmpty(library.CollectionType) && mixedContentView == MixedContentView.Folders ? LibraryTab.Folders : LibraryTab.All;

    /// <summary>从本库随机挑一个可播放条目（剧集库挑单集）；库里没有可播放条目时为 null。</summary>
    /// <exception cref="ApiException">请求失败。</exception>
    public static async Task<MediaItem?> ShuffleAsync(MediaServerClient client, MediaItem library, CancellationToken cancellationToken = default)
    {
        string[] types = Type(library) switch
        {
            "movies" => ["Movie"],
            "tvshows" => ["Episode"],
            _ => ["Movie", "Episode", "Video"]
        };
        var page = await client.ItemsAsync(
            new ItemQuery { ParentId = library.Id, IncludeItemTypes = types, Recursive = true, SortBy = ItemSortField.Random, Limit = 1 },
            cancellationToken).ConfigureAwait(false);
        return page.Items.FirstOrDefault();
    }

    /// <summary>某个风格 / 工作室下的条目查询模板。</summary>
    public static ItemQuery FacetItemsQuery(MediaItem library, ItemFacet facet, string facetId)
    {
        var query = new ItemQuery { ParentId = library.Id, IncludeItemTypes = ItemTypes(library), Recursive = true };
        return facet == ItemFacet.Genres ? query with { GenreIds = [facetId] } : query with { StudioIds = [facetId] };
    }

    /// <summary>按服务器上的目录结构浏览某个文件夹的直接子项（按名称），最多 500 项。</summary>
    public static ItemQuery FolderQuery(string parentId) => new() { ParentId = parentId, SortBy = ItemSortField.Name, Limit = 500 };

    /// <summary>媒体库「推荐」分段的一行。</summary>
    /// <param name="Landscape">继续观看 / 接下来用横版卡，其余用海报。</param>
    public sealed record RecommendationRow(string Title, IReadOnlyList<MediaItem> Items, bool Landscape);

    /// <summary>媒体库「推荐」分段：本库继续观看、接下来、最近添加、评分最高、随机发现。单行失败只少一行。</summary>
    public static async Task<IReadOnlyList<RecommendationRow>> RecommendationsAsync(
        MediaServerClient client, MediaItem library, int limit = 16, CancellationToken cancellationToken = default, bool mergeVersions = true)
    {
        var types = ItemTypes(library);
        async Task<IReadOnlyList<MediaItem>> Try(Func<Task<IReadOnlyList<MediaItem>>> load)
        {
            try
            {
                return await load().ConfigureAwait(false);
            }
            catch (ApiException)
            {
                return [];
            }
        }
        var resume = Try(async () => (await client.ResumeAsync(limit, parentId: library.Id, cancellationToken: cancellationToken).ConfigureAwait(false)).Items);
        var nextUp = Try(async () => Type(library) == "tvshows"
            ? (await client.NextUpAsync(limit, parentId: library.Id, cancellationToken: cancellationToken).ConfigureAwait(false)).Items
            : []);
        var latest = Try(() => client.LatestItemsAsync(library.Id, limit, cancellationToken));
        var topRated = Try(async () => (await client.ItemsAsync(
            new ItemQuery
            {
                ParentId = library.Id, IncludeItemTypes = types, Recursive = true, SortBy = ItemSortField.CommunityRating,
                SortDescending = true, Limit = limit
            },
            cancellationToken).ConfigureAwait(false)).Items);
        var random = Try(async () => (await client.ItemsAsync(
            new ItemQuery { ParentId = library.Id, IncludeItemTypes = types, Recursive = true, SortBy = ItemSortField.Random, Limit = limit },
            cancellationToken).ConfigureAwait(false)).Items);

        (string Title, IReadOnlyList<MediaItem> Items, bool Landscape)[] candidates =
        [
            ("继续观看", await resume.ConfigureAwait(false), true),
            ("接下来", await nextUp.ConfigureAwait(false), true),
            ("最近添加", await latest.ConfigureAwait(false), false),
            ("评分最高", await topRated.ConfigureAwait(false), false),
            ("随机发现", await random.ConfigureAwait(false), false)
        ];
        return
        [
            .. candidates
                .Where(row => row.Items.Count > 0)
                .Select(row => new RecommendationRow(row.Title, row.Landscape || !mergeVersions ? row.Items : MediaItemMerger.Merge(row.Items), row.Landscape))
        ];
    }
}

/// <summary>
/// 分页条目列表：按需加载下一页，同一部电影的多个文件合并为一张卡片。
/// 查询条件变化时创建新实例。只在界面线程使用；属性变化通过 <see cref="ObservableObject"/> 通知。
/// </summary>
/// <param name="fetchPage">取一页：参数为起始偏移与页大小。</param>
/// <param name="pageSize">每页条目数。</param>
public sealed partial class PagedItemList(Func<int, int, CancellationToken, Task<ItemPage>> fetchPage, int pageSize = 60, bool mergeVersions = true) : ObservableObject
{
    private CancellationTokenSource? _loading;
    private MediaItemMerger.Pages? _mergedPages;

    /// <summary>已加载并合并后的条目。</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MediaItem> Items { get; private set; } = [];

    /// <summary>服务器报告的总条目数（合并前）。</summary>
    [ObservableProperty]
    public partial int Total { get; private set; }

    /// <summary>已取到的原始条目数（合并前）；分页偏移与「是否还有下一页」都以它为准。</summary>
    [ObservableProperty]
    public partial int FetchedCount { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>最近一次加载失败的原因；成功后清除。已加载的条目保留。</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>至少完成过一次加载（无论成败），用于区分「加载中」与「没有内容」。</summary>
    [ObservableProperty]
    public partial bool LoadedOnce { get; private set; }

    public bool HasMore => FetchedCount == 0 ? !LoadedOnce : FetchedCount < Total;

    /// <summary>为 <see cref="MediaServerClient.ItemsAsync(ItemQuery, CancellationToken)"/> 的查询建立分页列表。</summary>
    public static PagedItemList ForQuery(MediaServerClient client, ItemQuery template, LibrarySort sort, bool? played, int pageSize = 60, bool mergeVersions = true) =>
        new((start, limit, token) => client.ItemsAsync(
            template with { SortBy = sort.Field, SortDescending = sort.Descending, StartIndex = start, Limit = limit, IsPlayed = played }, token), pageSize, mergeVersions);

    /// <summary>清空并从第一页重新加载。</summary>
    public async Task ReloadAsync()
    {
        _loading?.Cancel();
        _loading = null;
        IsLoading = false;
        _mergedPages = null;
        Items = [];
        Total = 0;
        FetchedCount = 0;
        Error = null;
        LoadedOnce = false;
        await LoadMoreAsync();
    }

    /// <summary>加载下一页；正在加载或已到末尾时不做任何事。失败写入 <see cref="Error"/>，不抛出。</summary>
    public async Task LoadMoreAsync()
    {
        if (IsLoading || !HasMore) return;
        using var source = _loading = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var page = await fetchPage(FetchedCount, pageSize, source.Token);
            if (source.IsCancellationRequested) return;
            Items = mergeVersions
                ? (_mergedPages ??= new MediaItemMerger.Pages()).AddPage(page.Items)
                : [.. Items, .. page.Items];
            FetchedCount += page.Items.Count;
            // 服务器不返回总数时以已取到的数量为准；本页为空说明已到末尾。
            Total = page.Items.Count == 0 ? FetchedCount : Math.Max(page.Total, FetchedCount);
            Error = null;
        }
        catch (ApiException error)
        {
            if (!source.IsCancellationRequested) Error = error.Message;
        }
        catch (OperationCanceledException)
        {
            // 被新的 Reload 取代。
        }
        finally
        {
            if (_loading == source)
            {
                _loading = null;
                if (!source.IsCancellationRequested) LoadedOnce = true;
                IsLoading = false;
            }
        }
    }

    /// <summary>页面离开时取消进行中的请求。</summary>
    public void Cancel() => _loading?.Cancel();
}
