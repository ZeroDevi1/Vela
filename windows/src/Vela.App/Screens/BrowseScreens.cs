using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>加载一次数据后展示的页面：统一处理加载中、失败（可重试）与取消。</summary>
internal abstract class LoadedScreen<T> : Screen where T : class
{
    private bool _loading;
    protected T? Value { get; private set; }
    protected string? Error { get; private set; }

    /// <summary>加载数据；网络错误抛出 <see cref="ApiException"/>。</summary>
    protected abstract Task<T> LoadAsync(MediaServerClient client);

    /// <summary>加载用的服务器；默认当前服务器。</summary>
    protected virtual MediaServerClient? Client => App.ActiveClient;

    public override void Appeared()
    {
        if (Value is null && !_loading) _ = ReloadAsync();
    }

    protected async Task ReloadAsync()
    {
        if (Client is not { } client)
        {
            Error = "无法连接当前服务器";
            Refresh();
            return;
        }
        _loading = true;
        Error = null;
        Refresh();
        var (value, error) = await TryLoad(() => LoadAsync(client));
        _loading = false;
        if (value is not null) Value = value;
        Error = error;
        Refresh();
    }

    protected void UpdateValue(T value)
    {
        Value = value;
        Refresh();
    }

    protected sealed override UIElement Build()
    {
        if (Value is { } value) return BuildLoaded(value);
        return Page(Error is { } error ? Failure(error, () => _ = ReloadAsync()) : Loading());
    }

    protected abstract UIElement BuildLoaded(T value);

    /// <summary>页面右上角的刷新按钮所在的标题行。</summary>
    protected Grid HeadingWithRefresh()
    {
        var refresh = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 16 }, Style = VelaStyles.IconButton, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, PageMargin, 0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(refresh, "刷新");
        ToolTipService.SetToolTip(refresh, "刷新");
        refresh.Click += (_, _) => _ = ReloadAsync();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(refresh, 1);
        grid.Children.Add(Heading(Title));
        grid.Children.Add(refresh);
        return grid;
    }

    /// <summary>与 <see cref="Screen.Page"/> 相同，但标题行带刷新按钮。</summary>
    protected ScrollViewer RefreshablePage(IEnumerable<UIElement> sections)
    {
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(HeadingWithRefresh());
        foreach (var section in sections) stack.Children.Add(section);
        return new ScrollViewer { Content = stack };
    }
}

/// <summary>我的媒体：顶部「为你推荐」「已观看」「获奖作品」入口 + 媒体库大卡网格。</summary>
internal sealed class MyMediaScreen : LoadedScreen<IReadOnlyList<MediaItem>>
{
    public override string Title => "我的媒体";

    protected override Task<IReadOnlyList<MediaItem>> LoadAsync(MediaServerClient client) => client.UserViewsAsync();

    protected override UIElement BuildLoaded(IReadOnlyList<MediaItem> libraries)
    {
        var entries = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        foreach (var (feed, glyph) in ((DiscoverFeed, string)[])[(DiscoverFeed.Recommendations, ""), (DiscoverFeed.Watched, "")])
        {
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = feed.Title() } }
                }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, feed.Title());
            button.Click += (_, _) => Open(new FeedScreen(feed));
            entries.Children.Add(button);
        }
        // 获奖作品的标题与海报来自 TMDB；未配置时在页面内说明，入口照常显示。
        var awards = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = "获奖作品" } }
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(awards, "获奖作品");
        awards.Click += (_, _) => Open(new AwardsScreen());
        entries.Children.Add(awards);

        if (libraries.Count == 0) return RefreshablePage([entries, Message("", "没有媒体库", "这个账号在服务器上没有可访问的媒体库。")]);
        var width = Layout switch { VelaLayout.Compact => 260.0, VelaLayout.Regular => 300, _ => 340 };
        var grid = new ItemsRepeater
        {
            ItemTemplate = new MediaCardFactory(), Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = width, MinColumnSpacing = VelaTheme.SpacingL, MinRowSpacing = VelaTheme.SpacingL,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            },
            ItemsSource = libraries.Select(library => Cards.Landscape(library, width, subtitle: LibrarySubtitle(library))).ToList()
        };
        CardSizing.FillGrid(grid, width);
        return RefreshablePage([entries, grid]);
    }

    /// <summary>媒体库卡片的副标题「类型 · N 项」；类型未知（混合内容等）或没有数量时省略对应部分。</summary>
    private static string LibrarySubtitle(MediaItem library)
    {
        var type = library.CollectionType?.ToLowerInvariant() switch
        {
            "movies" => "电影",
            "tvshows" => "剧集",
            "music" => "音乐",
            "musicvideos" => "音乐视频",
            "homevideos" => "家庭视频与照片",
            "boxsets" => "合集",
            "playlists" => "播放列表",
            "books" => "图书",
            "livetv" => "电视直播",
            _ => null
        };
        var count = library.ChildCount is { } value ? $"{value} 项" : null;
        return string.Join(" · ", ((string?[])[type, count]).Where(part => part is not null));
    }
}

/// <summary>收藏：按 电影 / 剧集 / 单集 分区，分区标题右侧「→」进入完整网格。</summary>
internal sealed class FavoritesScreen : LoadedScreen<IReadOnlyList<MediaItem>>
{
    /// <summary>首屏取的收藏数量；超过时在完整网格中分页查看。</summary>
    private const int Limit = 200;

    public override string Title => "收藏";

    protected override async Task<IReadOnlyList<MediaItem>> LoadAsync(MediaServerClient client) => (await client.ItemsAsync(new ItemQuery
    {
        IncludeItemTypes = ["Movie", "Series", "Episode"], Recursive = true, SortBy = ItemSortField.Name, Limit = Limit, IsFavorite = true
    })).Items;

    protected override UIElement BuildLoaded(IReadOnlyList<MediaItem> items)
    {
        if (items.Count == 0) return RefreshablePage([Message("", "还没有收藏", "在条目的右键菜单或详情页中收藏后，会出现在这里。")]);
        UIElement ViewAll() => MediaShelf.ViewAllButton(null, () => Open(new ItemListScreen(HomeListRoute.Favorites)));
        var sections = new List<UIElement>();
        var movies = items.Where(item => item.Kind == MediaItemKind.Movie).ToList();
        var series = items.Where(item => item.Kind == MediaItemKind.Series).ToList();
        var episodes = items.Where(item => item.Kind == MediaItemKind.Episode).ToList();
        if (movies.Count > 0) sections.Add(new MediaShelf("电影", [.. movies.Select(item => Cards.Poster(item))], PageMargin, ViewAll()));
        if (series.Count > 0) sections.Add(new MediaShelf("剧集", [.. series.Select(item => Cards.Poster(item))], PageMargin, ViewAll()));
        if (episodes.Count > 0) sections.Add(new MediaShelf("单集", [.. episodes.Select(item => Cards.Resume(item))], PageMargin, ViewAll()));
        return RefreshablePage(sections);
    }
}

/// <summary>首页分区与收藏的「查看全部」。</summary>
internal enum HomeListRoute { Resume, NextUp, Favorites }

/// <summary>分页网格：继续观看 / 接下来播放用横版卡，收藏用海报。</summary>
internal sealed class ItemListScreen(HomeListRoute route) : Screen
{
    private const int PageSize = 40;
    private PagedItemList? _list;

    public override string Title => route switch
    {
        HomeListRoute.Resume => "继续观看",
        HomeListRoute.NextUp => "接下来播放",
        _ => "我的收藏"
    };

    public override void Appeared()
    {
        if (_list is { LoadedOnce: false, IsLoading: false }) _ = _list.ReloadAsync();
    }

    public override void Disappeared() => _list?.Cancel();

    protected override UIElement Build()
    {
        if (App.ActiveClient is not { } client) return Page(Message("", "无法连接当前服务器"));
        _list ??= new PagedItemList((start, limit, token) => route switch
        {
            HomeListRoute.Resume => client.ResumeAsync(limit, start, cancellationToken: token),
            HomeListRoute.NextUp => client.NextUpAsync(limit, start, cancellationToken: token),
            _ => client.ItemsAsync(new ItemQuery
            {
                IncludeItemTypes = ["Movie", "Series", "Episode"], Recursive = true, SortBy = ItemSortField.Name, StartIndex = start,
                Limit = limit, IsFavorite = true
            }, token)
        }, PageSize);
        var landscape = route != HomeListRoute.Favorites;
        var width = landscape ? (Layout == VelaLayout.Compact ? 210.0 : 260) : Layout.PosterWidth();
        return new PagedGrid(
            _list, item => landscape ? Cards.Resume(item, width) : Cards.Poster(item), width, PageMargin, Heading(Title),
            route == HomeListRoute.Favorites ? "还没有收藏" : "暂无内容").Element;
    }
}

/// <summary>「为你推荐」「已观看」：分组横滑列表。</summary>
internal sealed class FeedScreen(DiscoverFeed feed) : LoadedScreen<IReadOnlyList<TitledShelf>>
{
    public override string Title => feed.Title();

    protected override Task<IReadOnlyList<TitledShelf>> LoadAsync(MediaServerClient client) => feed == DiscoverFeed.Watched
        ? DiscoverFeeds.WatchedAsync(client)
        : DiscoverFeeds.RecommendationsAsync(client);

    protected override UIElement BuildLoaded(IReadOnlyList<TitledShelf> shelves)
    {
        if (shelves.Count == 0)
        {
            return RefreshablePage([Message("", "暂无内容", feed == DiscoverFeed.Watched ? "还没有看完的电影或剧集。" : "看过或收藏几部电影后，这里会出现相似推荐。")]);
        }
        return RefreshablePage(shelves.Select(shelf => new MediaShelf(
            shelf.Title, [.. shelf.Items.Select(item => Cards.SeriesPoster(item, MediaPresentation.LabelOrYear(item)))], PageMargin)));
    }
}
