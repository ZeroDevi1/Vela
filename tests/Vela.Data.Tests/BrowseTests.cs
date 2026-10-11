using System.Net;
using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class MediaPresentationTests
{
    private static MediaItem Item(MediaItemKind kind = MediaItemKind.Movie) => new() { Id = "1", ServerId = "s", Name = "英雄", Kind = kind };

    [Fact]
    public void EpisodeSubtitleAndRemainingCaption()
    {
        var episode = Item(MediaItemKind.Episode) with { ParentIndexNumber = 1, IndexNumber = 5 };
        Assert.Equal("S01 E05 - 英雄", MediaPresentation.EpisodeSubtitle(episode));
        Assert.Equal("英雄", MediaPresentation.EpisodeSubtitle(Item(MediaItemKind.Episode)));
        Assert.Equal("2010", MediaPresentation.EpisodeSubtitle(Item() with { ProductionYear = 2010 }));

        var hour = 3600 * Ticks.PerSecond;
        Assert.Equal("剩余 15 分钟", MediaPresentation.RemainingCaption(Item() with { RunTimeTicks = hour, PlaybackPositionTicks = hour * 3 / 4 }));
        Assert.Equal("剩余 1 小时 5 分钟", MediaPresentation.RemainingCaption(Item() with { RunTimeTicks = hour * 2, PlaybackPositionTicks = hour * 55 / 60 }));
        Assert.Null(MediaPresentation.RemainingCaption(Item() with { RunTimeTicks = hour }));
        Assert.Null(MediaPresentation.RemainingCaption(Item() with { RunTimeTicks = hour, PlaybackPositionTicks = hour }));
    }

    /// <summary>剧集显示未看集数（超过 99 为 99+），电影显示已看勾。</summary>
    [Fact]
    public void BadgesByKind()
    {
        var series = PosterBadges.For(Item(MediaItemKind.Series) with { UnplayedItemCount = 120, IsPlayed = true });
        Assert.Equal("99+", series.UnplayedText);
        Assert.False(series.IsPlayed);
        var movie = PosterBadges.For(Item() with { IsPlayed = true, UnplayedItemCount = 3, MediaSourceCount = 2 });
        Assert.Null(movie.UnplayedText);
        Assert.True(movie.IsPlayed);
        Assert.Equal(2, movie.VersionCount);
    }
}

public class LibraryBrowseTests
{
    private static MediaItem Library(string? type) => new() { Id = "lib", ServerId = "s", Name = "库", Kind = MediaItemKind.CollectionFolder, CollectionType = type };

    [Fact]
    public void SortSelectionAndPersistence()
    {
        var store = new PreferencesStore(null);
        Assert.Equal(LibrarySort.Default, LibrarySort.Load(store, "lib"));
        var byName = LibrarySort.Default.Selecting(ItemSortField.Name);
        Assert.Equal(new LibrarySort(ItemSortField.Name, false), byName);
        // 再次选择当前字段切换方向。
        Assert.True(byName.Selecting(ItemSortField.Name).Descending);
        Assert.True(byName.Selecting(ItemSortField.PremiereDate).Descending);

        new LibrarySort(ItemSortField.PremiereDate, true).Save(store, "lib");
        Assert.Equal("PremiereDate:desc", store.GetString("library.sort.lib"));
        Assert.Equal(new LibrarySort(ItemSortField.PremiereDate, true), LibrarySort.Load(store, "lib"));
        Assert.Equal("发行日期 ↓", LibrarySort.Load(store, "lib").Label("movies"));
        Assert.Contains(LibrarySort.Options("tvshows"), option => option.Field == ItemSortField.DateLastContentAdded);
        Assert.DoesNotContain(LibrarySort.Options("movies"), option => option.Field == ItemSortField.DateLastContentAdded);
    }

    [Fact]
    public void QueriesFollowLibraryType()
    {
        Assert.Equal(["Movie"], LibraryBrowse.AllItemsQuery(Library("movies"), showCollections: false).IncludeItemTypes);
        var collapsed = LibraryBrowse.AllItemsQuery(Library("movies"), showCollections: true);
        Assert.True(collapsed.CollapseBoxSets);
        Assert.Equal(["Movie", "BoxSet"], collapsed.IncludeItemTypes);
        // 「列表中显示合集」只作用于电影库。
        Assert.False(LibraryBrowse.AllItemsQuery(Library("tvshows"), showCollections: true).CollapseBoxSets);

        Assert.Equal(2, LibraryBrowse.Tabs(Library("boxsets")).Count);
        Assert.Equal(4, LibraryBrowse.Tabs(Library("movies")).Count);
        Assert.Equal(LibraryTab.Folders, LibraryBrowse.InitialTab(Library(null), MixedContentView.Folders));
        Assert.Equal(LibraryTab.All, LibraryBrowse.InitialTab(Library(null), MixedContentView.All));
        Assert.Equal(LibraryTab.All, LibraryBrowse.InitialTab(Library("movies"), MixedContentView.Folders));

        Assert.Equal(ItemSortField.DateLastContentAdded, HomeLoader.ShelfQuery(Library("tvshows"))?.SortBy);
        Assert.Null(HomeLoader.ShelfQuery(Library("music")));
        Assert.Equal(["Movie", "Series"], HomeLoader.ShelfQuery(Library(null))?.IncludeItemTypes);
    }
}

public class PagedItemListTests
{
    private static MediaItem Movie(int index, string? tmdb = null) => new()
    {
        Id = $"m{index}", ServerId = "s", Name = $"M{index}", Kind = MediaItemKind.Movie,
        ProviderIds = tmdb is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["tmdb"] = tmdb }
    };

    [Fact]
    public async Task LoadsPagesUntilTotalAndMergesAcrossPages()
    {
        // 5 个条目，其中 m0 与 m3 是同一部电影的两个文件，分在两页。
        MediaItem[] all = [Movie(0, "9"), Movie(1), Movie(2), Movie(3, "9"), Movie(4)];
        var requests = new List<int>();
        var list = new PagedItemList((start, limit, _) =>
        {
            requests.Add(start);
            return Task.FromResult(new ItemPage([.. all.Skip(start).Take(limit)], all.Length));
        }, pageSize: 3);

        await list.ReloadAsync();
        Assert.Equal(3, list.FetchedCount);
        Assert.True(list.HasMore);
        await list.LoadMoreAsync();
        Assert.Equal(5, list.FetchedCount);
        Assert.Equal(["m0", "m1", "m2", "m4"], list.Items.Select(item => item.Id));
        Assert.Equal(["m3"], list.Items[0].MergedItemIds);
        Assert.False(list.HasMore);
        await list.LoadMoreAsync();
        Assert.Equal([0, 3], requests);
    }

    /// <summary>失败保留已加载的条目并记录原因，可重试。</summary>
    [Fact]
    public async Task FailureKeepsItemsAndAllowsRetry()
    {
        var fail = false;
        var list = new PagedItemList((start, _, _) => fail
            ? Task.FromException<ItemPage>(ApiException.Transport("请求超时"))
            : Task.FromResult(new ItemPage([Movie(start)], 3)), pageSize: 1);
        await list.ReloadAsync();
        fail = true;
        await list.LoadMoreAsync();
        Assert.Equal("请求超时", list.Error);
        Assert.Single(list.Items);
        Assert.True(list.HasMore);
        fail = false;
        await list.LoadMoreAsync();
        Assert.Null(list.Error);
        Assert.Equal(2, list.Items.Count);
    }

    [Fact]
    public async Task EmptyResultIsDistinguishedFromNotLoaded()
    {
        var list = new PagedItemList((_, _, _) => Task.FromResult(new ItemPage([], 0)));
        Assert.False(list.LoadedOnce);
        await list.ReloadAsync();
        Assert.True(list.LoadedOnce);
        Assert.Empty(list.Items);
        Assert.False(list.HasMore);
    }
}

public class SearchResultsTests
{
    private static MediaItem Item(string id, string name, MediaItemKind kind, string server = "a", string? series = null) =>
        new() { Id = id, ServerId = server, Name = name, Kind = kind, SeriesName = series, ProductionYear = 2020 };

    [Fact]
    public void RanksGroupsAndLabelsBySource()
    {
        FederatedSearchSection[] sections =
        [
            new("a", "家", [Item("1", "Avatar: The Way of Water", MediaItemKind.Movie), Item("2", "Pilot", MediaItemKind.Episode, series: "Avatar")]),
            new("b", "公司", [Item("3", "Avatar", MediaItemKind.Series, "b"), Item("4", "Titanic", MediaItemKind.Movie, "b")], null),
            new("c", "坏的", [], "请求超时")
        ];
        var ranked = SearchResults.Ranked(sections, "avatar");
        Assert.Equal(["2", "3", "1"], ranked.Select(item => item.Id));
        Assert.Equal(["3"], ranked.Where(item => SearchKind.Series.Matches(item)).Select(item => item.Id));
        Assert.Equal(["Avatar", "Avatar: The Way of Water"], SearchResults.Completions(ranked, "avatar"));
        Assert.Equal("2020 · 公司", SearchResults.Subtitle(ranked[1], sections));
        Assert.Equal("2020", SearchResults.Subtitle(ranked[1], [sections[1]]));
    }
}

public class PreferencesTests : TemporaryDirectoryTest
{
    [Fact]
    public void LibraryPreferencesPersistWithMacKeyNames()
    {
        var path = Path.Combine(Root, "preferences.json");
        var preferences = new LibraryPreferences(new PreferencesStore(path));
        Assert.True(preferences.ShowHero);
        Assert.Equal(ArtworkStyle.Poster, preferences.HeroStyle);
        var changed = new List<string?>();
        preferences.PropertyChanged += (_, change) => changed.Add(change.PropertyName);
        preferences.ShowHero = false;
        preferences.HeroStyle = ArtworkStyle.Backdrop;
        preferences.PreferredVersion = MediaVersionPreference.Uhd4K;
        Assert.Equal([nameof(LibraryPreferences.ShowHero), nameof(LibraryPreferences.HeroStyle), nameof(LibraryPreferences.PreferredVersion)], changed);

        var store = new PreferencesStore(path);
        Assert.False(store.Get("library.showHero", true));
        Assert.Equal("backdrop", store.GetString("library.heroStyle"));
        Assert.Equal("uhd4K", store.GetString("library.preferredVersion"));
        var reloaded = new LibraryPreferences(store);
        Assert.Equal(ArtworkStyle.Backdrop, reloaded.HeroStyle);
        Assert.Equal(MediaVersionPreference.Uhd4K, reloaded.PreferredVersion);
        // 未知的存储值回到默认。
        store.Set("library.heroStyle", "weird");
        Assert.Equal(ArtworkStyle.Poster, reloaded.HeroStyle);
    }
}

public class ImageCacheTests : TemporaryDirectoryTest
{
    /// <summary>按路径返回固定大小的图片数据；<c>/missing</c> 返回 404，<c>/down</c> 返回 503。记录每个地址的请求次数。</summary>
    private sealed class ImageHandler : HttpMessageHandler
    {
        public Dictionary<string, int> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests) Requests[path] = Requests.GetValueOrDefault(path) + 1;
            await Task.Delay(20, cancellationToken);
            return path switch
            {
                "/missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "/down" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) }
            };
        }
    }

    private static Uri Url(string path) => new($"http://host/{path}");

    [Fact]
    public async Task DownloadsOnceAndServesFromDisk()
    {
        var handler = new ImageHandler();
        var cache = new ImageCache(Path.Combine(Root, "images"), new PreferencesStore(null), handler);
        // 并发请求同一地址只下载一次。
        var paths = await Task.WhenAll(cache.FileAsync(Url("a")), cache.FileAsync(Url("a")), cache.FileAsync(Url("a")));
        Assert.All(paths, path => Assert.True(File.Exists(path)));
        Assert.Equal(1, handler.Requests["/a"]);
        Assert.Equal(paths[0], await cache.FileAsync(Url("a")));
        Assert.Equal(1, handler.Requests["/a"]);
        Assert.Equal(1000, await cache.DiskUsageAsync());

        await cache.RemoveAllAsync();
        Assert.Equal(0, await cache.DiskUsageAsync());
    }

    /// <summary>服务器明确没有该图（4xx）时短期记住；暂时性失败（5xx）不记，可立即重试。</summary>
    [Fact]
    public async Task RemembersMissingButRetriesTransientFailures()
    {
        var handler = new ImageHandler();
        var cache = new ImageCache(Path.Combine(Root, "images"), new PreferencesStore(null), handler);
        Assert.Null(await cache.FileAsync(Url("missing")));
        Assert.Null(await cache.FileAsync(Url("missing")));
        Assert.Equal(1, handler.Requests["/missing"]);
        Assert.Null(await cache.FileAsync(Url("down")));
        Assert.Null(await cache.FileAsync(Url("down")));
        Assert.Equal(2, handler.Requests["/down"]);
    }

    [Fact]
    public async Task TrimsOldestFilesWhenOverLimit()
    {
        var preferences = new PreferencesStore(null);
        var cache = new ImageCache(Path.Combine(Root, "images"), preferences, new ImageHandler());
        Assert.Equal(512L << 20, cache.DiskLimit);
        var oldest = await cache.FileAsync(Url("1"));
        File.SetLastWriteTimeUtc(oldest!, DateTime.UtcNow.AddDays(-3));
        var newer = await cache.FileAsync(Url("2"));
        await cache.TrimAsync();
        // 上限 2500 字节：第三张写入后超限，淘汰到 80%（2000 字节），删掉最旧的一张。
        cache.DiskLimit = 2500;
        var newest = await cache.FileAsync(Url("3"));
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(newer));
        Assert.True(File.Exists(newest));
        Assert.Equal(2000, await cache.DiskUsageAsync());
    }
}
