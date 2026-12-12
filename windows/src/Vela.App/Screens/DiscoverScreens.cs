using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>目录（TMDB）条目的卡片与错误文字。目录条目不是库条目：卡片只能进入目录详情，不提供播放与条目菜单。</summary>
internal static class CatalogCards
{
    public static MediaCardData Poster(CatalogTitle title, double width, Action open) => new()
    {
        Title = title.Title,
        Subtitle = title.Year?.ToString(),
        ImageUrl = CatalogImage.Url(title.PosterPath, CatalogImageSize.Poster),
        Rating = title.VoteAverage,
        Width = width,
        Open = open
    };

    /// <summary>TMDB 与 Wikidata 请求可能抛出的两类错误。</summary>
    public static bool IsRequestError(Exception error) => error is TmdbException or ApiException;
}

/// <summary>
/// 发现：TMDB 目录分区（推荐 / 电影 / 剧集 / 动画）+ 跨服务器继续观看。
/// 已加载的分区按屏幕实例缓存，切换分类不重复请求；刷新时重新加载当前分类。凭据变化后（在设置中修改）回到页面时清空重载。
/// </summary>
internal sealed class DiscoverScreen : Screen
{
    private CatalogCategory _category = CatalogCategory.Recommended;
    private readonly Dictionary<CatalogShelf, IReadOnlyList<CatalogTitle>> _shelves = [];
    private readonly Dictionary<CatalogShelf, string> _errors = [];
    private readonly HashSet<CatalogShelf> _loading = [];
    private IReadOnlyList<CatalogMatch> _resume = [];
    /// <summary>聚合继续观看所用的服务器 id 组合；服务器增删后重新聚合。null 为尚未加载。</summary>
    private string? _resumeKey;
    /// <summary>已加载分区所用的凭据。</summary>
    private string _credential = "";
    /// <summary>页面显示期间有效，离开时取消。</summary>
    private CancellationTokenSource? _source;

    public override string Title => "发现";

    public override void Appeared()
    {
        _source ??= new CancellationTokenSource();
        if (_credential != App.Catalog.UserCredential)
        {
            _credential = App.Catalog.UserCredential;
            _shelves.Clear();
            _errors.Clear();
            Refresh();
        }
        _ = LoadShelvesAsync(force: false);
        _ = LoadResumeAsync(force: false);
    }

    public override void Disappeared()
    {
        _source?.Cancel();
        _source = null;
    }

    private CancellationToken Token => (_source ??= new CancellationTokenSource()).Token;

    /// <summary>加载当前分类中尚未加载（或 <paramref name="force"/> 时全部）的分区；各分区并发请求，全部结束后统一刷新界面。</summary>
    private async Task LoadShelvesAsync(bool force)
    {
        if (App.Catalog.Client is not { } client) return;
        var token = Token;
        var pending = _category.Shelves().Where(shelf => !_loading.Contains(shelf) && (force || !_shelves.ContainsKey(shelf))).ToList();
        if (pending.Count == 0) return;
        foreach (var shelf in pending)
        {
            _loading.Add(shelf);
            _errors.Remove(shelf);
        }
        Refresh();
        await Task.WhenAll(pending.Select(async shelf =>
        {
            try
            {
                _shelves[shelf] = (await client.PageAsync(CatalogRequest.Make(shelf), shelf.MediaType(), token)).Results;
            }
            catch (OperationCanceledException)
            {
                // 离开页面：保留已有内容，下次显示时补齐。
            }
            catch (Exception error) when (CatalogCards.IsRequestError(error))
            {
                _errors[shelf] = error.Message;
            }
            finally
            {
                _loading.Remove(shelf);
            }
        }));
        Refresh();
    }

    private async Task LoadResumeAsync(bool force)
    {
        var sources = App.SearchableSources;
        var key = string.Join('|', sources.Select(source => source.Id));
        if (!force && key == _resumeKey) return;
        _resumeKey = key;
        try
        {
            _resume = await CatalogService.FederatedResumeAsync(sources, cancellationToken: Token);
        }
        catch (OperationCanceledException)
        {
            _resumeKey = null;
            return;
        }
        Refresh();
    }

    protected override UIElement Build()
    {
        if (!App.Catalog.IsConfigured) return Page(NotConfigured());

        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, VelaTheme.SpacingXS, 0, VelaTheme.SpacingXL) };
        if (_category == CatalogCategory.Recommended && _resume.Count > 0)
        {
            stack.Children.Add(new MediaShelf("跨服务器继续观看", [.. _resume.Select(ResumeCard)], PageMargin));
        }
        foreach (var shelf in _category.Shelves())
        {
            if (Shelf(shelf) is { } section) stack.Children.Add(section);
        }
        // 与首页相同：工具条固定在顶部，不随内容滚动。
        var scroller = new ScrollViewer { Content = stack };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroller, 1);
        root.Children.Add(Toolbar());
        root.Children.Add(scroller);
        return root;
    }

    private UIElement NotConfigured()
    {
        var panel = (StackPanel)Message("", "未配置 TMDB", "发现页的榜单与目录来自 TMDB，需要先填写 TMDB API Key 或 Read Access Token。");
        var button = new Button { Content = "填写 TMDB 凭据", Style = VelaStyles.AccentButton, HorizontalAlignment = HorizontalAlignment.Center };
        button.Click += async (_, _) =>
        {
            if (XamlRoot is { } root && await ConnectionDialogs.EditTmdbAsync(App, root)) Appeared();
        };
        panel.Children.Add(button);
        return panel;
    }

    private Grid Toolbar()
    {
        // SelectorBar 的项自带 12 的左内边距，向左收回使文字与页面边距对齐（同首页）。
        var bar = new SelectorBar { Margin = new Thickness(-12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var category in Enum.GetValues<CatalogCategory>())
        {
            bar.Items.Add(new SelectorBarItem { Text = category.Title(), Tag = category, IsSelected = category == _category });
        }
        bar.SelectionChanged += (sender, args) =>
        {
            if (sender.SelectedItem?.Tag is not CatalogCategory category || category == _category) return;
            _category = category;
            Refresh();
            _ = LoadShelvesAsync(force: false);
        };

        var refresh = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = "刷新", IsEnabled = _loading.Count == 0 };
        refresh.Click += (_, _) =>
        {
            _ = LoadShelvesAsync(force: true);
            if (_category == CatalogCategory.Recommended) _ = LoadResumeAsync(force: true);
        };
        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = null, PrimaryCommands = { refresh } };

        var grid = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(commands, 1);
        grid.Children.Add(bar);
        grid.Children.Add(commands);
        return grid;
    }

    /// <summary>一个分区：已加载为横滑卡片（空列表不显示），失败为一行警告，加载中为标题 + 进度环。</summary>
    private UIElement? Shelf(CatalogShelf shelf)
    {
        if (_shelves.TryGetValue(shelf, out var titles))
        {
            if (titles.Count == 0) return null;
            return new MediaShelf(
                shelf.Title(), [.. titles.Select(title => CatalogCards.Poster(title, Layout.PosterWidth(), () => Open(new CatalogDetailScreen(title))))],
                PageMargin, MediaShelf.ViewAllButton(null, () => Open(new CatalogBrowseScreen(shelf))));
        }
        if (_errors.TryGetValue(shelf, out var error)) return Warning($"{shelf.Title()}加载失败：{error}");
        var heading = VelaStyles.SingleLine(shelf.Title(), VelaStyles.Subtitle);
        return new StackPanel
        {
            Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Children = { heading, new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left } }
        };
    }

    /// <summary>继续观看卡片，副标题前注明来自哪台服务器。</summary>
    private MediaCardData ResumeCard(CatalogMatch match)
    {
        var card = Cards.Resume(match.Item);
        return card with { Subtitle = string.Join(" · ", ((string?[])[match.ServerName, card.Subtitle]).Where(part => !string.IsNullOrEmpty(part))) };
    }
}

/// <summary>
/// 分区的「查看全部」：分页网格，接近底部时加载下一页；可筛选的分区提供排序 / 类型 / 年份。
/// 界面只在首次显示或版式变化时重建，翻页与筛选只更新网格与底部状态，保持滚动位置。
/// </summary>
internal sealed class CatalogBrowseScreen(CatalogShelf shelf) : Screen
{
    /// <summary>距离底部多少像素时开始加载下一页（同 <see cref="PagedGrid"/>）。</summary>
    private const double PrefetchDistance = 900;

    private readonly List<CatalogTitle> _titles = [];
    private int _page;
    private int _totalPages = 1;
    private bool _loading;
    private string? _error;
    private CatalogFilter _filter = new();
    private IReadOnlyList<TmdbGenre> _genres = [];
    /// <summary>筛选变化时递增；旧筛选的请求返回后丢弃。</summary>
    private int _generation;

    private ItemsRepeater? _repeater;
    private StackPanel? _footer;
    private ScrollViewer? _scroller;

    public override string Title => shelf.Title();

    public override void Appeared()
    {
        if (_page == 0 && !_loading) _ = LoadMoreAsync();
        if (shelf.IsFilterable() && _genres.Count == 0) _ = LoadGenresAsync();
    }

    private async Task LoadGenresAsync()
    {
        if (App.Catalog.Client is not { } client || shelf.MediaType() is not { } type) return;
        try
        {
            _genres = await client.GenresAsync(type);
        }
        catch (Exception error) when (CatalogCards.IsRequestError(error))
        {
            // 类型列表只用于筛选；失败时类型下拉只有「全部类型」，不影响浏览。
            return;
        }
        Refresh();
    }

    private async Task LoadMoreAsync()
    {
        if (_loading || _page >= _totalPages || App.Catalog.Client is not { } client) return;
        var generation = _generation;
        _loading = true;
        _error = null;
        UpdateView();
        try
        {
            var result = await client.PageAsync(CatalogRequest.Make(shelf, _filter, _page + 1), shelf.MediaType());
            if (generation != _generation) return;
            // 榜单翻页时 TMDB 偶尔返回重复条目，按 id 去重。
            var known = _titles.Select(title => title.Id).ToHashSet();
            _titles.AddRange(result.Results.Where(title => known.Add(title.Id)));
            _page = result.Page;
            _totalPages = result.TotalPages;
        }
        catch (Exception error) when (CatalogCards.IsRequestError(error))
        {
            if (generation != _generation) return;
            _error = error.Message;
        }
        _loading = false;
        UpdateView();
        LoadMoreIfNearEnd();
    }

    private void SetFilter(CatalogFilter filter)
    {
        if (filter == _filter) return;
        _filter = filter;
        _generation++;
        _titles.Clear();
        _page = 0;
        _totalPages = 1;
        _loading = false;
        _error = null;
        // 清除按钮的可用状态随筛选变化，整页重建（网格此时为空，没有滚动位置可保持）。
        Refresh();
        _ = LoadMoreAsync();
    }

    protected override UIElement Build()
    {
        var width = Layout.PosterWidth();
        _repeater = new ItemsRepeater
        {
            ItemTemplate = new MediaCardFactory(), Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = width, MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            }
        };
        CardSizing.FillGrid(_repeater, width);
        _footer = new StackPanel { Margin = new Thickness(0, 16, 0, 16) };
        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, 0) };
        stack.Children.Add(Heading(Title));
        if (shelf.IsFilterable() && shelf.MediaType() is not null) stack.Children.Add(FilterBar());
        stack.Children.Add(_repeater);
        stack.Children.Add(_footer);
        _scroller = new ScrollViewer { Content = stack };
        _scroller.ViewChanged += (_, _) => LoadMoreIfNearEnd();
        UpdateView();
        return _scroller;
    }

    private StackPanel FilterBar()
    {
        var current = DateTime.Now.Year;
        var sort = Picker("排序", [(null, "默认排序"), .. Enum.GetValues<CatalogSort>().Select(value => ((CatalogSort?)value, value.Title()))],
            _filter.Sort, value => SetFilter(_filter with { Sort = value }));
        var genre = Picker("类型", [(null, "全部类型"), .. _genres.Select(item => ((int?)item.Id, item.Name))],
            _filter.GenreId, value => SetFilter(_filter with { GenreId = value }));
        var year = Picker("年份", [(null, "全部年份"), .. Enumerable.Range(1950, current - 1950 + 2).Reverse().Select(value => ((int?)value, value.ToString()))],
            _filter.Year, value => SetFilter(_filter with { Year = value }));
        var clear = new Button { Content = "清除筛选", Style = VelaStyles.SubtleButton, IsEnabled = !_filter.IsEmpty };
        clear.Click += (_, _) => SetFilter(new CatalogFilter());
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Children = { sort, genre, year, clear }
        };
    }

    private static ComboBox Picker<T>(string name, IReadOnlyList<(T Value, string Title)> options, T current, Action<T> set)
    {
        var box = new ComboBox { MinWidth = 120, ItemsSource = options.Select(option => option.Title).ToList() };
        box.SelectedIndex = Math.Max(0, options.ToList().FindIndex(option => EqualityComparer<T>.Default.Equals(option.Value, current)));
        AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) set(options[box.SelectedIndex].Value);
        };
        return box;
    }

    private void UpdateView()
    {
        if (_repeater is null || _footer is null) return;
        var width = Layout.PosterWidth();
        _repeater.ItemsSource = _titles.Select(title => CatalogCards.Poster(title, width, () => Open(new CatalogDetailScreen(title)))).ToList();
        _footer.Children.Clear();
        if (_loading)
        {
            _footer.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }
        else if (_error is { } error)
        {
            var retry = new Button { Content = "重试", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            retry.Click += (_, _) => _ = LoadMoreAsync();
            _footer.Children.Add(new TextBlock { Text = error, Style = VelaStyles.BodySecondary, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            _footer.Children.Add(retry);
        }
        else if (_page > 0 && _titles.Count == 0)
        {
            _footer.Children.Add(new TextBlock
            {
                Text = "没有符合条件的作品", Style = VelaStyles.BodySecondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0)
            });
        }
    }

    private void LoadMoreIfNearEnd()
    {
        if (_scroller is { } scroller && _error is null && scroller.VerticalOffset >= scroller.ScrollableHeight - PrefetchDistance) _ = LoadMoreAsync();
    }
}

/// <summary>
/// 目录详情：TMDB 资料 + 各服务器中的同一作品。只有按 TMDB / IMDb id 精确匹配到的库条目才提供进入与播放；
/// 未匹配到时明确显示「没有这部作品」，查询失败的服务器单独列出，不当作「没有资源」。
/// </summary>
internal sealed class CatalogDetailScreen(CatalogTitle title) : Screen
{
    private TmdbDetail? _detail;
    private string? _detailError;
    private CatalogMatchResult? _matches;
    private bool _started;
    /// <summary>MoviePilot 上已订阅的季（电影为 {0}）；未连接或读取中为 null。</summary>
    private IReadOnlySet<int>? _subscribed;
    private string? _subscriptionError;
    private bool _subscriptionBusy;
    /// <summary>条目在当前服务器所连 Seerr 中的状态；未连接或读取中为 null。</summary>
    private SeerrTitle? _seerr;
    private string? _seerrMessage;
    private bool _seerrBusy;

    private CatalogTitle Shown => _detail?.Title ?? title;

    public override string Title => title.Title;

    public override bool ExtendsUnderTitleBar => true;

    public override void Appeared()
    {
        if (_started) return;
        _started = true;
        _ = LoadAsync();
        if (App.Subscriptions.IsConnected) _ = LoadSubscriptionAsync();
        if (App.Seerr.Client(App.Servers.ActiveServer?.Id) is not null) _ = LoadSeerrAsync();
    }

    // MoviePilot 订阅：状态每次从 MoviePilot 读取。

    private async Task LoadSubscriptionAsync()
    {
        try
        {
            _subscribed = await App.Subscriptions.SubscribedSeasonsAsync(title);
            _subscriptionError = null;
        }
        catch (Exception error) when (error is MoviePilotException or ApiException)
        {
            _subscribed = new HashSet<int>();
            _subscriptionError = error.Message;
        }
        Refresh();
    }

    /// <param name="season">剧集的季号；电影为 null。</param>
    private async Task SetSubscriptionAsync(int? season, bool subscribed)
    {
        _subscriptionBusy = true;
        Refresh();
        try
        {
            await App.Subscriptions.SetSubscriptionAsync(Shown, season, subscribed);
            _subscriptionError = null;
        }
        catch (Exception error) when (error is MoviePilotException or ApiException)
        {
            _subscriptionError = error.Message;
        }
        _subscriptionBusy = false;
        // 以服务端为准重新读取（失败时也读，界面不保留未生效的状态）。
        var previousError = _subscriptionError;
        await LoadSubscriptionAsync();
        _subscriptionError ??= previousError;
        Refresh();
    }

    // Seerr 请求

    private async Task LoadSeerrAsync()
    {
        if (App.Seerr.Client(App.Servers.ActiveServer?.Id) is not { } client) return;
        try
        {
            _seerr = await client.TitleAsync(title.MediaType, title.TmdbId);
            _seerrMessage = null;
        }
        catch (Exception error) when (error is SeerrException or ApiException)
        {
            _seerrMessage = $"Seerr：{error.Message}";
        }
        Refresh();
    }

    /// <param name="seasons">剧集要请求的季；电影为 null。</param>
    private async Task RequestSeerrAsync(IReadOnlyList<int>? seasons)
    {
        if (App.Seerr.Client(App.Servers.ActiveServer?.Id) is not { } client) return;
        _seerrBusy = true;
        Refresh();
        string message;
        try
        {
            await client.RequestAsync(title.MediaType, title.TmdbId, seasons);
            message = "已提交请求";
        }
        catch (Exception error) when (error is SeerrException or ApiException)
        {
            message = $"请求失败：{error.Message}";
        }
        _seerrBusy = false;
        await LoadSeerrAsync();
        _seerrMessage = message;
        Refresh();
    }

    private async Task LoadAsync()
    {
        // IMDb id 只在详情中，先取详情再匹配；详情失败时仍按 TMDB id 匹配。
        if (App.Catalog.Client is not { } client)
        {
            _detailError = "未配置 TMDB，无法加载资料";
        }
        else
        {
            try
            {
                _detail = await client.DetailAsync(title.MediaType, title.TmdbId);
            }
            catch (Exception error) when (CatalogCards.IsRequestError(error))
            {
                _detailError = $"TMDB 资料加载失败：{error.Message}";
            }
        }
        Refresh();
        var identity = new CatalogIdentity(title.MediaType, title.TmdbId, _detail?.ImdbId);
        _matches = await CatalogService.MatchAsync(identity, App.SearchableSources, App.Servers.ActiveServer?.Id);
        Refresh();
    }

    protected override UIElement Build()
    {
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, 0, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(Hero());

        var body = new StackPanel { Spacing = VelaTheme.SpacingL, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        if (Requests() is { } requests) body.Children.Add(requests);
        body.Children.Add(Availability());
        if (_detail?.Tagline is { } tagline) body.Children.Add(new TextBlock { Text = tagline, Style = VelaStyles.BodyStrong, TextWrapping = TextWrapping.Wrap });
        if (Shown.Overview is { } overview) body.Children.Add(new TextBlock { Text = overview, Style = VelaStyles.Body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (_detailError is { } error) body.Children.Add(new TextBlock { Text = error, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(body);

        if (_detail?.Cast is { Count: > 0 } cast)
        {
            stack.Children.Add(new MediaShelf("演职人员", [.. cast.Select(member => new MediaCardData
            {
                Title = member.Name, Subtitle = member.Character, ImageUrl = CatalogImage.Url(member.ProfilePath, CatalogImageSize.Profile),
                Width = 110, PlaceholderGlyph = ""
            })], PageMargin));
        }
        if (_detail?.Recommendations is { Count: > 0 } recommendations)
        {
            stack.Children.Add(new MediaShelf("相关推荐", [.. recommendations.Select(other =>
                CatalogCards.Poster(other, Layout.PosterWidth(), () => Open(new CatalogDetailScreen(other))))], PageMargin));
        }
        return new ScrollViewer { Content = stack };
    }

    /// <summary>头图：背景图铺满并向下渐隐，左下为海报与标题、原名、「类型 · 年份 · 风格 · 时长 / 季数」、评分。</summary>
    private Grid Hero()
    {
        var compact = Layout == VelaLayout.Compact;
        var shown = Shown;
        var image = new RemoteImage("")
        {
            Source = CatalogImage.Url(shown.BackdropPath, CatalogImageSize.Backdrop) ?? CatalogImage.Url(shown.PosterPath, CatalogImageSize.PosterLarge),
            SaveSource = CatalogImage.Url(shown.BackdropPath, CatalogImageSize.Original) ?? CatalogImage.Url(shown.PosterPath, CatalogImageSize.Original),
            SaveName = shown.Title,
            DecodePixelWidth = 1280
        };
        var scrim = new Border { Background = VelaStyles.BottomScrim(0.3, 0xE0), IsHitTestVisible = false };
        var titleBarScrim = new Border { Style = VelaStyles.TitleBarScrim, Height = VelaTheme.TitleBarHeight * 2, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };

        var poster = new RemoteImage("")
        {
            Source = CatalogImage.Url(shown.PosterPath, CatalogImageSize.Poster),
            SaveSource = CatalogImage.Url(shown.PosterPath, CatalogImageSize.Original) ?? CatalogImage.Url(shown.PosterPath, CatalogImageSize.PosterLarge),
            SaveName = shown.Title,
            DecodePixelWidth = 260,
            Width = compact ? 100 : 130, Height = compact ? 150 : 195, CornerRadius = new CornerRadius(VelaTheme.CardRadius), VerticalAlignment = VerticalAlignment.Bottom
        };
        var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
        var heading = new TextBlock { Text = shown.Title, Style = VelaStyles.Title, TextWrapping = TextWrapping.Wrap, MaxLines = 3 };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        text.Children.Add(heading);
        if (shown.OriginalTitle is { } original && original != shown.Title) text.Children.Add(VelaStyles.SingleLine(original, VelaStyles.BodySecondary));
        text.Children.Add(new TextBlock { Text = Metadata(), Style = VelaStyles.BodySecondary, TextWrapping = TextWrapping.Wrap });
        if (shown.VoteAverage is { } rating) text.Children.Add(new TextBlock { Text = $"★ {rating:F1}", Style = VelaStyles.BodyStrong });

        var info = new Grid
        {
            ColumnSpacing = VelaTheme.SpacingL, VerticalAlignment = VerticalAlignment.Bottom, RequestedTheme = ElementTheme.Dark,
            Margin = new Thickness(PageMargin, 0, PageMargin, VelaTheme.SpacingL)
        };
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        info.Children.Add(poster);
        info.Children.Add(text);
        // 头图延伸到标题栏下方，高度加上标题栏，标题栏以下可见的画面不变（同条目详情页）。
        return new Grid { Height = (compact ? 380 : 460) + VelaTheme.TitleBarHeight, Children = { image, scrim, titleBarScrim, info } };
    }

    private string Metadata()
    {
        var parts = new List<string> { Shown.MediaType == CatalogMediaType.Movie ? "电影" : "剧集" };
        if (Shown.Year is { } year) parts.Add(year.ToString());
        if (_detail?.Genres is { Count: > 0 } genres) parts.Add(string.Join(" / ", genres.Take(3).Select(genre => genre.Name)));
        if (_detail?.Runtime is > 0 and var runtime) parts.Add($"{runtime} 分钟");
        if (_detail?.NumberOfSeasons is > 0 and var seasons) parts.Add($"{seasons} 季");
        return string.Join(" · ", parts);
    }

    /// <summary>MoviePilot 订阅与 Seerr 请求一行；两者都未连接时为 null。下方附各自的状态或错误说明。</summary>
    private StackPanel? Requests()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
        var notes = new List<string>();
        if (App.Subscriptions.IsConnected)
        {
            row.Children.Add(SubscribeControl());
            if (_subscriptionError is { } error) notes.Add(error);
        }
        if (App.Seerr.Connection(App.Servers.ActiveServer?.Id) is not null)
        {
            row.Children.Add(SeerrControl());
            if (_seerrMessage is { } message) notes.Add(message);
        }
        if (row.Children.Count == 0) return null;
        if (_subscriptionBusy || _seerrBusy) row.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
        var panel = new StackPanel { Spacing = VelaTheme.SpacingXS, Children = { row } };
        foreach (var note in notes) panel.Children.Add(new TextBlock { Text = note, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    private static StackPanel Labeled(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } }
    };

    /// <summary>电影一键订阅 / 取消；剧集按季勾选（季数取 TMDB 详情，未知时只列第 1 季）。</summary>
    private FrameworkElement SubscribeControl()
    {
        var subscribed = _subscribed;
        var enabled = subscribed is not null && !_subscriptionBusy;
        if (title.MediaType == CatalogMediaType.Movie)
        {
            var isOn = subscribed?.Contains(0) == true;
            var button = new Button { Content = Labeled(isOn ? "" : "", isOn ? "已订阅" : "订阅"), IsEnabled = enabled };
            button.Click += (_, _) => _ = SetSubscriptionAsync(null, !isOn);
            return button;
        }
        var menu = new MenuFlyout();
        for (var season = 1; season <= Math.Max(_detail?.NumberOfSeasons ?? 1, 1); season++)
        {
            var number = season;
            var item = new ToggleMenuFlyoutItem { Text = $"第 {number} 季", IsChecked = subscribed?.Contains(number) == true };
            item.Click += (_, _) => _ = SetSubscriptionAsync(number, item.IsChecked);
            menu.Items.Add(item);
        }
        var seasons = subscribed?.Where(value => value > 0).Order().ToList() ?? [];
        var summary = seasons.Count == 0 ? "订阅" : "已订阅 " + string.Join("、", seasons.Select(value => $"S{value}"));
        var dropDown = new DropDownButton { Content = Labeled(seasons.Count == 0 ? "" : "", summary), Flyout = menu, IsEnabled = enabled };
        AutomationProperties.SetName(dropDown, $"MoviePilot 订阅：{summary}");
        return dropDown;
    }

    /// <summary>Seerr：已入库 / 已屏蔽只显示状态；电影一键请求（已请求后不可重复）；剧集选择要请求的季（仍可补请求其他季）。</summary>
    private FrameworkElement SeerrControl()
    {
        if (_seerr is not { } info)
        {
            return _seerrMessage is null
                ? new ProgressRing { IsActive = true, Width = 20, Height = 20 }
                : new TextBlock { Text = "Seerr", Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center };
        }
        if (info.Status is SeerrMediaStatus.Available or SeerrMediaStatus.Blacklisted)
        {
            return new TextBlock { Text = $"Seerr：{info.Status.Title()}", Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center };
        }
        var unrequested = info.Status == SeerrMediaStatus.Unknown;
        var button = new Button
        {
            Content = Labeled(unrequested ? "" : "", unrequested ? "通过 Seerr 请求" : $"Seerr：{info.Status.Title()}"),
            IsEnabled = !_seerrBusy && (title.MediaType == CatalogMediaType.Tv || unrequested)
        };
        button.Click += async (_, _) =>
        {
            if (title.MediaType == CatalogMediaType.Movie) await RequestSeerrAsync(null);
            else if (await PickSeasonsAsync(info) is { Count: > 0 } seasons) await RequestSeerrAsync(seasons);
        };
        return button;
    }

    /// <summary>选择要请求的季：已入库或已在处理的季不可选；默认勾选全部可请求的季。取消时为 null。</summary>
    private async Task<IReadOnlyList<int>?> PickSeasonsAsync(SeerrTitle info)
    {
        if (XamlRoot is not { } root) return null;
        var boxes = new List<(int Number, CheckBox Box)>();
        var list = new StackPanel { Spacing = VelaTheme.SpacingXS };
        foreach (var season in info.Seasons)
        {
            var available = season.Status == SeerrMediaStatus.Unknown;
            var name = season.Name ?? $"第 {season.Number} 季";
            var box = new CheckBox { Content = available ? name : $"{name}（{season.Status.Title()}）", IsChecked = available, IsEnabled = available };
            boxes.Add((season.Number, box));
            list.Children.Add(box);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = App.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "选择要请求的季", Content = new ScrollViewer { Content = list, MaxHeight = 360 },
            PrimaryButtonText = "请求", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary
        };
        void Update() => dialog.IsPrimaryButtonEnabled = boxes.Any(entry => entry.Box.IsChecked == true);
        foreach (var (_, box) in boxes)
        {
            box.Checked += (_, _) => Update();
            box.Unchecked += (_, _) => Update();
        }
        Update();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return [.. boxes.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.Number)];
    }

    /// <summary>「在服务器中」：匹配到的库条目逐条列出；查询失败的服务器单独注明。</summary>
    private StackPanel Availability()
    {
        var panel = new StackPanel { Spacing = VelaTheme.SpacingS };
        var heading = new TextBlock { Text = "在服务器中", Style = VelaStyles.Subtitle };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        panel.Children.Add(heading);
        if (_matches is not { } result)
        {
            panel.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Left });
            return panel;
        }
        if (result.Matches.Count == 0 && result.Failures.Count == 0)
        {
            var empty = App.SearchableSources.Count == 0 ? "没有可查询的服务器（私密服务器不参与匹配）" : "所有服务器中都没有这部作品";
            panel.Children.Add(new TextBlock { Text = empty, Style = VelaStyles.BodySecondary });
        }
        foreach (var match in result.Matches) panel.Children.Add(MatchRow(match));
        foreach (var (serverName, message) in result.Failures)
        {
            panel.Children.Add(new TextBlock { Text = $"{serverName}：查询失败（{message}）", Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap });
        }
        return panel;
    }

    /// <summary>一条匹配到的库资源：点按进入条目详情；可播放的条目（电影）右侧另有播放按钮。</summary>
    private Grid MatchRow(CatalogMatch match)
    {
        var item = match.Item;
        var line = string.Join(" · ", ((string?[])[item.Name, item.ProductionYear?.ToString()]).Where(part => part is not null));
        var content = new Grid { ColumnSpacing = VelaTheme.SpacingM };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var check = new FontIcon { Glyph = "", Foreground = (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"], VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel
        {
            Children = { VelaStyles.SingleLine(match.ServerName, VelaStyles.BodyStrong), VelaStyles.SingleLine(line, VelaStyles.CaptionSecondary) }
        };
        var chevron = new FontIcon { Glyph = "", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(check);
        content.Children.Add(text);
        content.Children.Add(chevron);
        var open = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(VelaTheme.SpacingM)
        };
        AutomationProperties.SetName(open, $"{match.ServerName}：{line}");
        open.Click += (_, _) => Cards.OpenItem(item);

        var row = new Grid { ColumnSpacing = VelaTheme.SpacingS };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(open);
        if (App.CanPlay && item.Kind.IsPlayable())
        {
            var play = new Button { Content = new FontIcon { Glyph = "\uF5B0", FontSize = 16 }, Style = VelaStyles.AccentButton, VerticalAlignment = VerticalAlignment.Stretch };
            var name = $"在 {match.ServerName} 播放";
            AutomationProperties.SetName(play, name);
            ToolTipService.SetToolTip(play, name);
            play.Click += (_, _) => App.Play(PlaybackRequest.ForItem(item));
            Grid.SetColumn(play, 1);
            row.Children.Add(play);
        }
        return row;
    }
}

/// <summary>
/// 获奖作品（与 macOS / Android 一致）：按 Wikidata 的获奖 / 提名记录列出作品，TMDB 补全标题与海报，点按进入目录详情。
/// 行的顺序：头奖得主、头奖提名、其余类别得主。需要配置 TMDB。
/// </summary>
internal sealed class AwardsScreen : Screen
{
    /// <summary>每行补全的作品数：每部要请求一次 TMDB。</summary>
    private const int PerRow = 12;

    private string _awardId = AwardsCatalog.Awards[0].Id;
    private IReadOnlyList<(string Title, IReadOnlyList<CatalogTitle> Titles)>? _rows;
    private string? _error;
    private bool _loading;

    public override string Title => "获奖作品";

    public override void Appeared()
    {
        if (_rows is null && !_loading) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (App.Catalog.Client is not { } tmdb || AwardsCatalog.Awards.FirstOrDefault(award => award.Id == _awardId) is not { } award) return;
        _loading = true;
        _rows = null;
        _error = null;
        Refresh();
        try
        {
            var headline = award.Categories[0];
            var winners = App.Awards.TitlesAsync([.. award.Categories.Select(category => category.Qid)], AwardMode.Winners);
            var nominees = App.Awards.TitlesAsync([headline.Qid], AwardMode.Nominees);
            var (winnerRefs, nomineeRefs) = (await winners, await nominees);
            var plan = new List<(string Title, IReadOnlyList<AwardTitleRef> Refs)>
            {
                ($"{headline.Label} · 获奖", winnerRefs.GetValueOrDefault(headline.Qid) ?? []),
                ($"{headline.Label} · 提名", nomineeRefs.GetValueOrDefault(headline.Qid) ?? [])
            };
            plan.AddRange(award.Categories.Skip(1).Select(category => (category.Label, winnerRefs.GetValueOrDefault(category.Qid) ?? [])));
            var rows = new List<(string, IReadOnlyList<CatalogTitle>)>();
            foreach (var (title, refs) in plan.Where(entry => entry.Refs.Count > 0))
            {
                var titles = await HydrateAsync([.. refs.Take(PerRow)], tmdb);
                if (titles.Count > 0) rows.Add((title, titles));
            }
            // 加载期间切换了奖项：结果作废，新的加载会接着进行。
            if (award.Id != _awardId) return;
            _rows = rows;
        }
        catch (Exception error) when (CatalogCards.IsRequestError(error))
        {
            if (award.Id != _awardId) return;
            _error = error.Message;
        }
        _loading = false;
        Refresh();
    }

    /// <summary>并发向 TMDB 补全标题与海报，单部失败时跳过，保持引用顺序。</summary>
    private static async Task<IReadOnlyList<CatalogTitle>> HydrateAsync(IReadOnlyList<AwardTitleRef> refs, TmdbClient tmdb)
    {
        var resolved = await Task.WhenAll(refs.Select(async reference =>
        {
            try
            {
                return await tmdb.TitleAsync(reference.MediaType, reference.TmdbId);
            }
            catch (Exception error) when (CatalogCards.IsRequestError(error))
            {
                return null;
            }
        }));
        return [.. resolved.OfType<CatalogTitle>()];
    }

    protected override UIElement Build()
    {
        if (!App.Catalog.IsConfigured) return Page(Message("", "需要 TMDB", "获奖作品的标题与海报来自 TMDB，请先在设置的「连接」中填写 TMDB API Key。"));

        var picker = new ComboBox { MinWidth = 200, ItemsSource = AwardsCatalog.Awards.Select(award => award.Label).ToList(), Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        picker.SelectedIndex = AwardsCatalog.Awards.ToList().FindIndex(award => award.Id == _awardId);
        AutomationProperties.SetName(picker, "奖项");
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0 || AwardsCatalog.Awards[picker.SelectedIndex].Id == _awardId) return;
            _awardId = AwardsCatalog.Awards[picker.SelectedIndex].Id;
            _ = LoadAsync();
        };

        var sections = new List<UIElement?> { picker };
        if (_error is { } error) sections.Add(Failure(error, () => _ = LoadAsync()));
        else if (_rows is null) sections.Add(Loading());
        else if (_rows.Count == 0) sections.Add(Message("", "暂无数据", "Wikidata 中没有找到该奖项带 TMDB 信息的作品。"));
        else
        {
            sections.AddRange(_rows.Select(row => (UIElement)new MediaShelf(
                row.Title, [.. row.Titles.Select(title => CatalogCards.Poster(title, Layout.PosterWidth(), () => Open(new CatalogDetailScreen(title))))], PageMargin)));
        }
        return Page([.. sections]);
    }
}
