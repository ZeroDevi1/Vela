using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;
using Windows.UI;

namespace Vela.App;

/// <summary>
/// 媒体库页：全部 / 推荐 / 类型 / 文件夹 四个分段。「全部」带工具栏：已加载 / 总数、海报 / 横版样式、观看状态筛选、
/// 排序（再次选择当前排序切换方向，按库记住）。
/// </summary>
/// <param name="initialSort">本次进入临时使用的排序（如首页「最近添加 →」），不写回该库记住的排序；null 时使用记住的排序。</param>
internal sealed class LibraryScreen(MediaItem library, LibrarySort? initialSort = null) : Screen
{
    private LibraryTab? _tab;
    private LibrarySort? _sort;
    private bool? _played;
    private PagedItemList? _all;
    private IReadOnlyList<LibraryBrowse.RecommendationRow>? _recommendations;
    private IReadOnlyList<MediaItem>? _genres;
    private IReadOnlyList<MediaItem>? _folderItems;
    private string? _tabError;
    private TextBlock? _countText;
    private Border? _ambientGlow;
    private Color? _ambientTone;
    private bool _toneRequested;

    public override string Title => library.Name;

    /// <summary>「库里没有可播放条目」的占位（<see cref="Screen.TryLoad"/> 的结果不能为 null），只用于引用比较。</summary>
    private static readonly MediaItem NoShuffleItem = new() { Id = "", ServerId = "", Name = "", Kind = MediaItemKind.Folder };

    private MediaServerClient? Client => App.Client(library.ServerId);
    private LibraryPreferences Preferences => App.LibraryPreferences;
    private LibraryTab Tab => _tab ??= LibraryBrowse.InitialTab(library, Preferences.MixedContentView);
    private LibrarySort Sort => _sort ??= initialSort ?? LibrarySort.Load(Preferences.Store, library.Id);

    public override void Appeared()
    {
        _ = EnsureTabLoadedAsync();
        if (!_toneRequested)
        {
            _toneRequested = true;
            _ = LoadAmbientToneAsync();
        }
    }

    private async Task LoadAmbientToneAsync()
    {
        var url = Client?.ImageUrl(library, MediaImageKind.Primary, 200);
        if (url is null) return;
        _ambientTone = await AmbientToneHelper.ExtractAsync(App.Images, url);
        ApplyAmbientGlow();
    }

    private void ApplyAmbientGlow()
    {
        if (_ambientGlow is null) return;
        _ambientGlow.Background = _ambientTone is { } tone
            ? AmbientToneHelper.CreateGlowBrush(tone, _ambientGlow.ActualTheme == ElementTheme.Light)
            : null;
    }

    public override void Disappeared() => _all?.Cancel();

    /// <summary>按当前分段加载所需数据；已加载过的分段不重复请求。</summary>
    private async Task EnsureTabLoadedAsync()
    {
        if (Client is not { } client) return;
        switch (Tab)
        {
            case LibraryTab.All:
                if (_all is null) ResetAll();
                break;
            case LibraryTab.Recommended when _recommendations is null:
                _recommendations = await LibraryBrowse.RecommendationsAsync(client, library, mergeVersions: Preferences.MergeVersions);
                Refresh();
                break;
            case LibraryTab.Genres when _genres is null:
                (_genres, _tabError) = await TryLoad(() => client.FacetsAsync(ItemFacet.Genres, library.Id));
                Refresh();
                break;
            case LibraryTab.Folders when _folderItems is null:
                (_folderItems, _tabError) = await TryLoad(async () => (await client.ItemsAsync(LibraryBrowse.FolderQuery(library.Id))).Items);
                Refresh();
                break;
        }
    }

    /// <summary>排序、筛选或样式变化后，「全部」从第一页重新加载。</summary>
    private void ResetAll()
    {
        if (Client is not { } client) return;
        _all?.Cancel();
        _all = PagedItemList.ForQuery(client, LibraryBrowse.AllItemsQuery(library, Preferences.ShowCollections), Sort, _played, mergeVersions: Preferences.MergeVersions);
        _all.PropertyChanged += (_, _) => UpdateCount();
        _ = _all.ReloadAsync();
        Refresh();
    }

    private void UpdateCount()
    {
        if (_countText is not null && _all is not null) _countText.Text = _all.Total > 0 ? $"{_all.FetchedCount} / {_all.Total} 项" : "";
    }

    protected override UIElement Build()
    {
        if (Client is null) return Page(Message("", "无法连接该服务器"));
        var header = new StackPanel { Spacing = VelaTheme.SpacingM };
        header.Children.Add(Heading(Title));
        header.Children.Add(TabBar());

        UIElement body = Tab switch
        {
            LibraryTab.All when _all is not null => BuildAllGrid(header),
            LibraryTab.Recommended when _recommendations is not null => Scroll(header, _recommendations.Count == 0
                ? [Message("\uE734", "暂无推荐")]
                : _recommendations.Select(row => (UIElement)new MediaShelf(
                    row.Title, [.. row.Items.Select(item => row.Landscape ? Cards.Resume(item) : Cards.Poster(item))], PageMargin))),
            LibraryTab.Genres when _genres is not null => Scroll(header, [_genres.Count == 0 ? Message("\uE8EC", "没有风格") : GenreGrid(_genres)]),
            LibraryTab.Folders when _folderItems is not null => Scroll(header, [FolderScreen.Grid(_folderItems, Cards, PageMargin, Layout)]),
            _ => Scroll(header, [_tabError is { } error ? Failure(error, () => _ = EnsureTabLoadedAsync()) : Loading()])
        };
        _ambientGlow = new Border { Height = 360, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        ApplyAmbientGlow();
        var root = new Grid { Children = { _ambientGlow, body } };
        root.ActualThemeChanged += (_, _) => ApplyAmbientGlow();
        return root;
    }

    private UIElement BuildAllGrid(StackPanel header)
    {
        header.Children.Add(AllToolbar());
        var landscape = Preferences.ImageStyle == LibraryImageStyle.Landscape;
        var width = landscape ? Layout.LandscapeCardWidth() - 20 : Layout.PosterWidth();
        var emptyText = _played switch { true => "没有已看的条目", false => "没有未看的条目", _ => "没有内容" };
        return new PagedGrid(_all!, item => landscape ? Cards.Landscape(item, width) : Cards.Poster(item), width, PageMargin, header, emptyText).Element;
    }

    private static ScrollViewer Scroll(UIElement header, IEnumerable<UIElement> sections)
    {
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(header);
        foreach (var section in sections) stack.Children.Add(section);
        return new ScrollViewer { Content = stack };
    }

    private FrameworkElement TabBar() => new VelaPillBar<LibraryTab>(
        LibraryBrowse.Tabs(library).Select(entry => (entry.Tab, entry.Title)),
        Tab,
        tab =>
        {
            _tab = tab;
            _tabError = null;
            Refresh();
            _ = EnsureTabLoadedAsync();
        })
    {
        Margin = new Thickness(PageMargin, 0, PageMargin, 0)
    };

    /// <summary>「60 / 64 项 · 样式 · 筛选 · 排序」。随机播放随播放器（W5）加入。</summary>
    private Grid AllToolbar()
    {
        _countText = new TextBlock { Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center };
        UpdateCount();

        var landscape = Preferences.ImageStyle == LibraryImageStyle.Landscape;
        var style = new AppBarButton { Icon = new FontIcon { Glyph = landscape ? "" : "" }, Label = landscape ? "海报样式" : "横版样式" };
        style.Click += (_, _) =>
        {
            Preferences.ImageStyle = landscape ? LibraryImageStyle.Poster : LibraryImageStyle.Landscape;
            Refresh();
        };

        var filterMenu = new MenuFlyout();
        foreach (var (value, title) in ((bool?, string)[])[(null, "全部"), (false, "未看"), (true, "已看")])
        {
            var entry = new ToggleMenuFlyoutItem { Text = title, IsChecked = _played == value };
            entry.Click += (_, _) =>
            {
                _played = value;
                ResetAll();
            };
            filterMenu.Items.Add(entry);
        }
        var filter = new AppBarButton
        {
            Icon = new FontIcon { Glyph = "" }, Flyout = filterMenu,
            Label = _played switch { true => "已看", false => "未看", _ => "观看状态" }
        };

        var sortMenu = new MenuFlyout();
        foreach (var option in LibrarySort.Options(library.CollectionType))
        {
            var isCurrent = option.Field == Sort.Field;
            var entry = new MenuFlyoutItem
            {
                Text = option.Title,
                Icon = isCurrent && option.Field != ItemSortField.Random ? new FontIcon { Glyph = Sort.Descending ? "" : "" } : null
            };
            entry.Click += (_, _) =>
            {
                _sort = Sort.Selecting(option.Field);
                // 只在用户手动改排序时记住，临时传入的排序不覆盖已保存的偏好。
                _sort.Save(Preferences.Store, library.Id);
                ResetAll();
            };
            sortMenu.Items.Add(entry);
        }
        var sort = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = Sort.Label(library.CollectionType), Flyout = sortMenu };

        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = null };
        if (App.CanPlay && Client is { } client)
        {
            var shuffle = new AppBarButton { Icon = new FontIcon { Glyph = "\uE8B1" }, Label = "随机播放" };
            shuffle.Click += async (_, _) =>
            {
                shuffle.IsEnabled = false;
                var (item, error) = await TryLoad(async () => await LibraryBrowse.ShuffleAsync(client, library) ?? NoShuffleItem);
                shuffle.IsEnabled = true;
                if (item is not null && !ReferenceEquals(item, NoShuffleItem))
                {
                    App.Play(PlaybackRequest.ForItem(item, new PlaybackOptions { StartFromBeginning = true }));
                }
                else if (XamlRoot is { } root)
                {
                    await new ContentDialog
                    {
                        XamlRoot = root, RequestedTheme = App.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
                        Title = "无法随机播放", Content = error ?? "这个媒体库里没有可播放的条目。", CloseButtonText = "好"
                    }.ShowAsync();
                }
            };
            commands.PrimaryCommands.Add(shuffle);
        }
        commands.PrimaryCommands.Add(style);
        commands.PrimaryCommands.Add(filter);
        commands.PrimaryCommands.Add(sort);
        var grid = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(commands, 1);
        grid.Children.Add(_countText);
        grid.Children.Add(commands);
        return grid;
    }

    /// <summary>风格网格：有图片时显示图片，没有时用名称 + 渐变色块；点按进入该风格的条目网格。</summary>
    private UIElement GenreGrid(IReadOnlyList<MediaItem> genres)
    {
        var panel = new ItemsRepeater
        {
            Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = Layout == VelaLayout.Compact ? 150 : 200, MinItemHeight = 100, MinColumnSpacing = VelaTheme.SpacingM,
                MinRowSpacing = VelaTheme.SpacingM, ItemsStretch = UniformGridLayoutItemsStretch.Fill
            },
            ItemsSource = genres.Select(GenreTile).ToList()
        };
        return panel;
    }

    private Button GenreTile(MediaItem genre)
    {
        // 名称决定渐变色：按字符码累加，同一风格每次启动颜色固定。
        var hue = genre.Name.Aggregate(0, (sum, character) => (sum * 31 + character) % 360);
        var background = new Grid
        {
            CornerRadius = new CornerRadius(VelaTheme.CardRadius),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops = { new GradientStop { Color = Hsv(hue, 0.55, 0.75), Offset = 0 }, new GradientStop { Color = Hsv(hue, 0.7, 0.45), Offset = 1 } }
            }
        };
        if (App.ImageUrl(genre, MediaImageKind.Primary, 400) is { } image)
        {
            background.Children.Add(new RemoteImage("") { Source = image, DecodePixelWidth = 400, Background = new SolidColorBrush(Colors.Transparent) });
            background.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) });
        }
        // 名称压在渐变或图片遮罩上，固定取深色主题的前景色。
        var name = VelaStyles.SingleLine(genre.Name, VelaStyles.BodyStrong);
        name.Margin = new Thickness(VelaTheme.SpacingM);
        name.VerticalAlignment = VerticalAlignment.Bottom;
        name.RequestedTheme = ElementTheme.Dark;
        background.Children.Add(name);
        var tile = new Button
        {
            Content = background, Padding = new Thickness(0), BorderThickness = new Thickness(0), Height = 100,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, CornerRadius = new CornerRadius(VelaTheme.CardRadius)
        };
        AutomationProperties.SetName(tile, genre.Name);
        tile.Click += (_, _) => Open(new QueryGridScreen(
            genre.Name, library.ServerId, LibraryBrowse.FacetItemsQuery(library, ItemFacet.Genres, genre.Id), new LibrarySort(ItemSortField.PremiereDate, true)));
        return tile;
    }

    private static Color Hsv(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var sector = hue / 60;
        var second = chroma * (1 - Math.Abs(sector % 2 - 1));
        var (red, green, blue) = (int)sector switch
        {
            0 => (chroma, second, 0.0),
            1 => (second, chroma, 0.0),
            2 => (0.0, chroma, second),
            3 => (0.0, second, chroma),
            4 => (second, 0.0, chroma),
            _ => (chroma, 0.0, second)
        };
        var offset = value - chroma;
        return Color.FromArgb(0xFF, (byte)((red + offset) * 255), (byte)((green + offset) * 255), (byte)((blue + offset) * 255));
    }
}

/// <summary>按固定查询列出条目的分页网格（某个风格、某个工作室等）。</summary>
internal sealed class QueryGridScreen(string title, string serverId, ItemQuery template, LibrarySort sort) : Screen
{
    private PagedItemList? _list;

    public override string Title => title;

    public override void Appeared()
    {
        if (_list is { LoadedOnce: false, IsLoading: false }) _ = _list.ReloadAsync();
    }

    public override void Disappeared() => _list?.Cancel();

    protected override UIElement Build()
    {
        if (App.Client(serverId) is not { } client) return Page(Message("", "无法连接该服务器"));
        _list ??= PagedItemList.ForQuery(client, template, sort, played: null);
        return new PagedGrid(_list, item => Cards.Poster(item), Layout.PosterWidth(), PageMargin, Heading(Title)).Element;
    }
}

/// <summary>按服务器上的目录结构浏览：文件夹可继续进入，条目进入详情。</summary>
internal sealed class FolderScreen(MediaItem folder) : LoadedScreen<IReadOnlyList<MediaItem>>
{
    public override string Title => folder.Name;

    protected override MediaServerClient? Client => App.Client(folder.ServerId);

    protected override async Task<IReadOnlyList<MediaItem>> LoadAsync(MediaServerClient client) =>
        (await client.ItemsAsync(LibraryBrowse.FolderQuery(folder.Id))).Items;

    protected override UIElement BuildLoaded(IReadOnlyList<MediaItem> items) => RefreshablePage([Grid(items, Cards, PageMargin, Layout)]);

    /// <summary>文件夹内容网格；空文件夹显示说明。文件夹卡片的副标题为「N 项」。</summary>
    internal static UIElement Grid(IReadOnlyList<MediaItem> items, Cards cards, double margin, VelaLayout layout)
    {
        if (items.Count == 0) return Message("", "空文件夹");
        var grid = new ItemsRepeater
        {
            ItemTemplate = new MediaCardFactory(), Margin = new Thickness(margin, 0, margin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = layout.PosterWidth(), MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            },
            ItemsSource = items.Select(item => item.Kind is MediaItemKind.Folder or MediaItemKind.CollectionFolder
                ? cards.Poster(item, subtitle: item.ChildCount is { } count ? $"{count} 项" : "", useSubtitle: true) with { PlaceholderGlyph = "", Menu = null }
                : cards.Poster(item)).ToList()
        };
        CardSizing.FillGrid(grid, layout.PosterWidth());
        return grid;
    }
}
