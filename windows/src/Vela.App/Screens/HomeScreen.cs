using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 首页：分类（首页 / 电影 / 剧集）、轮播、媒体库、继续观看、接下来、各库最近添加；电影 / 剧集分类下按风格分区。
/// 数据按屏幕实例缓存：返回首页不重复请求，手动刷新或切换服务器（标签被重建）时重新加载。
/// 没有网络时改为显示已下载的内容（离线首页），网络恢复后回到正常首页。
/// </summary>
internal sealed class HomeScreen : Screen
{
    private HomeContent? _content;
    private string? _error;
    private bool _loading;
    private string? _loadedServerKey;
    private HomeCategory _category = HomeCategory.Home;
    /// <summary>分类 → 风格分区；切换到该分类时才加载。null 值表示加载失败，原因在 <see cref="_genreErrors"/>。</summary>
    private readonly Dictionary<HomeCategory, IReadOnlyList<GenreShelf>> _genres = [];
    private readonly Dictionary<HomeCategory, string> _genreErrors = [];
    private CancellationTokenSource? _loadSource;

    public override string Title => "首页";

    /// <summary>离线首页的下载列表；只在离线显示期间存在。</summary>
    private DownloadList? _offline;
    /// <summary>首页顶部柔和氛围光晕层；随影院展台当前影片动态变化。</summary>
    private Border? _ambientGlow;
    private Windows.UI.Color? _ambientTone;

    private string? CurrentServerKey() =>
        App.Servers.ActiveServer is { } server ? $"{server.Id}|{server.ActiveLineId}" : null;

    public override void Appeared()
    {
        App.Network.PropertyChanged += OnNetworkChanged;
        App.Downloads.PropertyChanged += OnDownloadsChanged;
        App.Servers.PropertyChanged += OnServersChanged;
        var currentKey = CurrentServerKey();
        if (_loadedServerKey is not null && _loadedServerKey != currentKey)
        {
            ResetForServerChange();
        }
        if (_content is null && !_loading && App.Network.IsOnline) _ = LoadAsync(refreshFeatured: true);
        else if (_content is not null && !_loading && App.Network.IsOnline) _ = LoadAsync(refreshFeatured: false, silent: true);
    }

    public override void Disappeared()
    {
        App.Network.PropertyChanged -= OnNetworkChanged;
        App.Downloads.PropertyChanged -= OnDownloadsChanged;
        App.Servers.PropertyChanged -= OnServersChanged;
        _loadSource?.Cancel();
    }

    private void OnServersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var currentKey = CurrentServerKey();
        if (_loadedServerKey == currentKey) return;
        ResetForServerChange();
        if (App.Network.IsOnline) _ = LoadAsync();
    }

    private void ResetForServerChange()
    {
        _loadSource?.Cancel();
        _loading = false;
        _content = null;
        _error = null;
        _ambientTone = null;
        _genres.Clear();
        _genreErrors.Clear();
        _loadedServerKey = CurrentServerKey();
        Refresh();
    }

    private void OnNetworkChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NetworkStatus.IsOnline)) return;
        Refresh();
        if (App.Network.IsOnline && _content is null && !_loading) _ = LoadAsync();
    }

    private void OnDownloadsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _offline?.Update();

    /// <summary>离线首页：说明 + 已完成的下载（点按离线播放）。</summary>
    private ScrollViewer OfflineView()
    {
        _offline = new DownloadList(App, () => XamlRoot, completedOnly: true);
        var list = (FrameworkElement)_offline.Element;
        list.Margin = new Thickness(PageMargin, 0, PageMargin, 0);
        return Page(
            new InfoBar
            {
                Severity = InfoBarSeverity.Informational, IsOpen = true, IsClosable = false, Title = "当前没有网络连接",
                Message = "可以播放已下载的内容。", Margin = new Thickness(PageMargin, 0, PageMargin, 0)
            },
            list);
    }

    private async Task LoadAsync(bool refreshFeatured = true, bool silent = false)
    {
        if (App.ActiveClient is not { } client)
        {
            if (!silent)
            {
                _error = "无法连接当前服务器，请重新登录";
                Refresh();
            }
            return;
        }
        _loadSource?.Cancel();
        var source = _loadSource = new CancellationTokenSource();
        var expectedKey = CurrentServerKey();
        _loadedServerKey = expectedKey;
        _loading = true;
        if (!silent)
        {
            _error = null;
            Refresh();
        }
        try
        {
            var preservedFeatured = refreshFeatured ? null : _content?.Featured;
            var content = await HomeLoader.LoadAsync(client, source.Token, App.LibraryPreferences.MergeVersions, preservedFeatured);
            if (source.IsCancellationRequested || CurrentServerKey() != expectedKey) return;
            _content = content;
            if (refreshFeatured)
            {
                _genres.Clear();
                _genreErrors.Clear();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (_loadSource == source) _loading = false;
        }
        Refresh();
        if (_category != HomeCategory.Home) _ = LoadGenresAsync(_category);
    }

    private async Task LoadGenresAsync(HomeCategory category)
    {
        if (_genres.ContainsKey(category) || App.ActiveClient is not { } client) return;
        _genreErrors.Remove(category);
        var (shelves, error) = await TryLoad(() => HomeLoader.LoadGenresAsync(category, client, mergeVersions: App.LibraryPreferences.MergeVersions));
        if (shelves is not null) _genres[category] = shelves;
        else if (error is not null) _genreErrors[category] = error;
        Refresh();
    }

    protected override UIElement Build()
    {
        _offline = null;
        if (!App.Network.IsOnline) return OfflineView();
        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingXS, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(Toolbar());
        if (_content is null)
        {
            stack.Children.Add(_error is { } error ? Failure(error, () => _ = LoadAsync()) : Loading());
        }
        else if (_category == HomeCategory.Home)
        {
            foreach (var section in HomeSections(_content)) stack.Children.Add(section);
        }
        else
        {
            foreach (var section in GenreSections(_category)) stack.Children.Add(section);
        }
        // 分类栏随内容自然滚动，取消顶部死板双栏割裂感；氛围光晕柔和铺满顶部背板。
        var scroller = new ScrollViewer { Content = stack };
        _ambientGlow = new Border
        {
            Height = 560,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };
        ApplyAmbientGlow();
        var root = new Grid { Children = { _ambientGlow, scroller } };
        root.ActualThemeChanged += (_, _) => ApplyAmbientGlow();
        return root;
    }

    /// <summary>页面顶部：Fluent 2 磨砂分段胶囊、线路菜单与刷新。</summary>
    private Grid Toolbar()
    {
        var bar = new VelaPillBar<HomeCategory>(
            Enum.GetValues<HomeCategory>().Select(category => (category, category.Title())),
            _category,
            category =>
            {
                _category = category;
                Refresh();
                if (category != HomeCategory.Home) _ = LoadGenresAsync(category);
            });

        var refresh = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = "刷新", IsEnabled = !_loading };
        refresh.Click += (_, _) => _ = LoadAsync();
        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = null };
        if (LineMenu() is { } lines) commands.PrimaryCommands.Add(lines);
        commands.PrimaryCommands.Add(refresh);

        var grid = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(commands, 1);
        grid.Children.Add(bar);
        grid.Children.Add(commands);
        return grid;
    }

    /// <summary>线路菜单：列出当前服务器的线路，选择即手动切换；只有一条线路时不显示。</summary>
    private AppBarButton? LineMenu()
    {
        if (App.Servers.ActiveServer is not { Lines.Count: > 1 } server) return null;
        var flyout = new MenuFlyout();
        foreach (var line in server.Lines)
        {
            var entry = new ToggleMenuFlyoutItem { Text = LineRouting.DisplayName(line), IsChecked = line.Id == server.ActiveLineId };
            entry.Click += (_, _) =>
            {
                App.LineRouter.SwitchManually(server.Id, line.Id);
                _ = LoadAsync();
            };
            flyout.Items.Add(entry);
        }
        return new AppBarButton
        {
            Icon = new FontIcon { Glyph = "" }, Label = LineRouting.DisplayName(server.ActiveLine), Flyout = flyout
        };
    }

    private IEnumerable<UIElement> HomeSections(HomeContent content)
    {
        var preferences = App.LibraryPreferences;
        if (content.IsEmpty)
        {
            yield return Message("", "这台服务器还没有内容", "添加媒体库并完成扫描后，内容会出现在这里。");
            yield break;
        }
        var featured = FeaturedForCategory(content.Featured, preferences.HideWatched);
        if (preferences.ShowHero && featured.Count > 0)
        {
            yield return new HeroCarousel(App, featured, Cards.OpenItem, PlayFeaturedAsync, SetAmbientTone);
        }
        else
        {
            SetAmbientTone(null);
        }
        foreach (var (name, reason) in content.Failures) yield return Warning($"{name}：{reason}");

        if (preferences.ShowMyMedia && content.Libraries.Count > 0)
        {
            yield return new MediaShelf(
                "媒体库", [.. content.Libraries.Select(library => Cards.Landscape(library, Cards.LandscapeWidth, subtitle: ""))], PageMargin);
        }
        if (preferences.ShowResume && content.Resume.Count > 0)
        {
            yield return new MediaShelf(
                "继续观看", [.. content.Resume.Select(item => Cards.Resume(item))], PageMargin,
                MediaShelf.ViewAllButton(content.ResumeTotal, () => Open(new ItemListScreen(HomeListRoute.Resume))));
        }
        if (preferences.ShowNextUp && content.NextUp.Count > 0)
        {
            yield return new MediaShelf(
                "接下来", [.. content.NextUp.Select(item => Cards.Resume(item))], PageMargin,
                MediaShelf.ViewAllButton(content.NextUpTotal, () => Open(new ItemListScreen(HomeListRoute.NextUp))));
        }
        foreach (var shelf in content.Shelves)
        {
            // 「隐藏已观看」只作用于最近添加等分区，继续观看不受影响。
            var items = preferences.HideWatched ? shelf.Items.Where(item => !item.IsPlayed).ToList() : shelf.Items;
            if (items.Count == 0) continue;
            var library = shelf.Library;
            yield return new MediaShelf(
                $"最近添加 · {library.Name}", [.. items.Select(item => Cards.Poster(item))], PageMargin,
                // 临时按添加日期进入，不覆盖该库记住的排序。
                MediaShelf.ViewAllButton(null, () => Open(new LibraryScreen(library, HomeLoader.ShelfQuery(library) is { SortBy: { } sort } ? new LibrarySort(sort, true) : null))));
        }
    }

    private IEnumerable<UIElement> GenreSections(HomeCategory category)
    {
        if (_genreErrors.TryGetValue(category, out var error))
        {
            yield return Failure(error, () => _ = LoadGenresAsync(category));
            yield break;
        }
        if (!_genres.TryGetValue(category, out var shelves))
        {
            yield return Loading();
            yield break;
        }
        if (shelves.Count == 0)
        {
            yield return Message("", "没有风格", $"这台服务器的{category.Title()}还没有风格信息。");
            yield break;
        }
        var type = category.ItemType()!;
        if (_content is { Featured.Count: > 0 } && App.LibraryPreferences.ShowHero)
        {
            var featured = FeaturedForCategory(_content.Featured, App.LibraryPreferences.HideWatched);
            if (featured.Count > 0) yield return new HeroCarousel(App, featured, Cards.OpenItem, PlayFeaturedAsync, SetAmbientTone);
        }
        foreach (var shelf in shelves)
        {
            var genre = shelf.Genre;
            var items = App.LibraryPreferences.HideWatched ? shelf.Items.Where(item => !item.IsPlayed).ToList() : shelf.Items;
            if (items.Count == 0) continue;
            yield return new MediaShelf(
                genre.Name, [.. items.Select(item => Cards.Poster(item))], PageMargin,
                MediaShelf.ViewAllButton(null, () => Open(new QueryGridScreen(
                    genre.Name, genre.ServerId,
                    new ItemQuery { IncludeItemTypes = [type], Recursive = true, GenreIds = [genre.Id] },
                    new LibrarySort(ItemSortField.DateCreated, true)))));
        }
    }

    /// <summary>分类下轮播只显示对应类型；没有对应类型时退回全部，避免展台消失。</summary>
    private IReadOnlyList<MediaItem> FeaturedForCategory(IReadOnlyList<MediaItem> featured, bool hideWatched)
    {
        var items = hideWatched ? featured.Where(item => !item.IsPlayed).ToList() : featured;
        var kind = _category switch
        {
            HomeCategory.Movies => MediaItemKind.Movie,
            HomeCategory.TvShows => MediaItemKind.Series,
            _ => (MediaItemKind?)null
        };
        if (kind is null) return items;
        var filtered = items.Where(item => item.Kind == kind).ToList();
        return filtered.Count > 0 ? filtered : items;
    }

    /// <summary>展台操作坞「立即播放」：电影直接起播；剧集自动解析下一集（失败或无下一集时退回首集 / 详情页）。</summary>
    private async Task PlayFeaturedAsync(MediaItem item)
    {
        if (!App.CanPlay) return;
        if (item.Kind.IsPlayable())
        {
            App.Play(PlaybackRequest.ForItem(item));
            return;
        }
        if (item.Kind == MediaItemKind.Series && App.Client(item.ServerId) is { } client)
        {
            try
            {
                var nextUp = await client.SeriesNextUpAsync(item.Id)
                    ?? (await client.EpisodesAsync(item.Id)).FirstOrDefault();
                if (nextUp is not null)
                {
                    App.Play(PlaybackRequest.ForItem(nextUp));
                    return;
                }
            }
            catch (ApiException)
            {
                // 解析失败时打开详情页，不静默吞错。
            }
        }
        Cards.OpenItem(item);
    }

    private void SetAmbientTone(Windows.UI.Color? tone)
    {
        _ambientTone = tone;
        ApplyAmbientGlow();
    }

    private void ApplyAmbientGlow()
    {
        if (_ambientGlow is null) return;
        if (_ambientTone is not { } tone)
        {
            _ambientGlow.Background = null;
            return;
        }
        var isLight = _ambientGlow.ActualTheme == ElementTheme.Light;
        _ambientGlow.Background = AmbientToneHelper.CreateGlowBrush(tone, isLight);
    }
}
