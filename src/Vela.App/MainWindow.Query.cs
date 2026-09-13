using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>同步排序和类型控件时防止事件重新发起请求。</summary>
    private bool _syncingQuery;

    /// <summary>反映最后成功读取的查询；失败后控件也恢复到这一事实源。</summary>
    private void SyncQueryControls()
    {
        _syncingQuery = true;
        try
        {
            SortChoice.SelectedItem = SortChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == _location.Query.Sort.ToString());
            var types = string.Join(',', _location.Query.Types);
            // 空 Tag 在 XAML 中可能为 null；组合类型以集合匹配，避免服务端顺序导致空白。
            var selectedType = BrowseTypeChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                _location.Query.Types.ToHashSet(StringComparer.Ordinal).SetEquals(
                    (item.Tag as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)));
            if (selectedType is null)
            {
                selectedType = new ComboBoxItem { Tag = types, Content = string.Join(" / ", _location.Query.Types.Select(QueryMediaTypeLabel)) };
                BrowseTypeChoice.Items.Add(selectedType);
            }
            BrowseTypeChoice.SelectedItem = selectedType;
            SortDirectionButton.Content = _location.Query.Descending ? InterfaceText("SortDescending", "降序 ↓") : InterfaceText("SortAscending", "升序 ↑");
            var descriptions = new List<string>();
            if (_location.Query.Genre is { Length: > 0 } genre) descriptions.Add(FormatInterfaceText("FilterGenreSummary", "类型：{0}", genre));
            if (_location.Query.Tag is { Length: > 0 } tag) descriptions.Add(FormatInterfaceText("FilterTagSummary", "标签：{0}", tag));
            if (_location.Query.Year is { } year) descriptions.Add(FormatInterfaceText("FilterYearSummary", "年份：{0}", year));
            if (_location.Query.Watch != MediaWatchFilter.All) descriptions.Add(_location.Query.Watch switch
            {
                MediaWatchFilter.Played => InterfaceText("FilterPlayed", "已看"), MediaWatchFilter.Unplayed => InterfaceText("FilterUnplayed", "未看"), _ => InterfaceText("FilterInProgress", "观看中")
            });
            FilterSummary.Text = string.Join(" · ", descriptions);
            FilterSummary.Visibility = descriptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncingQuery = false; }
    }

    /// <summary>更换全库排序并回到第一页，查询失败恢复原控件状态。</summary>
    /// <param name="sender">排序下拉框。</param>
    /// <param name="e">用户选择变化。</param>
    private async void SortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingQuery || SortChoice.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse<MediaSort>(tag, out var sort)) return;
        await RunAsync(token => ChangeLibrarySortAsync(_location.Query with { Sort = sort, Start = 0 }, token));
        if (!_closed) SyncQueryControls();
    }

    /// <summary>切换服务端升降序，保留搜索和全部筛选。</summary>
    /// <param name="sender">排序方向按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void SortDirectionClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(token => ChangeLibrarySortAsync(_location.Query with { Descending = !_location.Query.Descending, Start = 0 }, token));
        if (!_closed) SyncQueryControls();
    }

    /// <summary>查询成功后保存当前媒体库排序；磁盘失败明确上报，保留已加载页面。</summary>
    /// <param name="query">新排序与保留的筛选条件。</param>
    /// <param name="token">当前操作取消信号。</param>
    /// <returns>页面加载和偏好保存结束后完成。</returns>
    private async Task ChangeLibrarySortAsync(MediaQuery query, CancellationToken token)
    {
        await BrowseAsync(_location with { Query = query }, token);
        if (!_preferencesLoaded || _account is null || _location.Page != BrowsePage.Items || query.ParentId is not { } libraryId
            || !MediaLibrariesNav.MenuItems.OfType<NavigationViewItem>().Any(node => node.Tag is MediaItem library && library.Id == libraryId)) return;
        // 复制偏好后原子保存，写入失败不篡改内存中的持久配置。
        var sorts = new Dictionary<string, LibrarySortPreference>(_preferences.LibrarySorts)
        {
            [$"{_account.Id:N}/{libraryId}"] = new(query.Sort, query.Descending)
        };
        // 完整配置保留主题、语言和其他媒体库的选择。
        var preferences = _preferences with { LibrarySorts = sorts };
        await _preferenceStore.SaveAsync(preferences);
        _preferences = preferences;
    }

    /// <summary>切换媒体类型，作用于整个服务端结果集而非当前页。</summary>
    /// <param name="sender">类型下拉框。</param>
    /// <param name="e">选择变化。</param>
    private async void BrowseTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingQuery || BrowseTypeChoice.SelectedItem is not ComboBoxItem selected) return;
        var tag = selected.Tag as string ?? "";
        await RunAsync(token => BrowseAsync(_location with { Query = _location.Query with
        {
            Types = tag.Split(',', StringSplitOptions.RemoveEmptyEntries), Start = 0
        } }, token));
        if (!_closed) SyncQueryControls();
    }

    /// <summary>在单个原生弹窗编辑来源与筛选；取消不改变查询，确认后请求成功才更新页面。</summary>
    /// <param name="sender">筛选按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void FilterClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var genre = new TextBox { Header = InterfaceText("FilterGenre", "类型 / 流派"), Text = _location.Query.Genre ?? "", PlaceholderText = InterfaceText("FilterGenreHint", "例如：剧情（留空不限）") };
            var tag = new TextBox { Header = InterfaceText("FilterTag", "标签"), Text = _location.Query.Tag ?? "", PlaceholderText = InterfaceText("FilterTagHint", "服务器标签（留空不限）") };
            var year = new NumberBox { Header = InterfaceText("FilterYear", "年份"), Minimum = 1, Maximum = 9999, Value = _location.Query.Year ?? double.NaN, PlaceholderText = InterfaceText("FilterAny", "不限") };
            var watch = new ComboBox { Header = InterfaceText("FilterWatch", "观看状态"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var label in new[] { InterfaceText("FilterAll", "全部"), InterfaceText("FilterPlayed", "已看"), InterfaceText("FilterUnplayed", "未看"), InterfaceText("FilterInProgress", "观看中") }) watch.Items.Add(label);
            watch.SelectedIndex = (int)_location.Query.Watch;
            var panel = new StackPanel { Spacing = 14, MinWidth = 300 };
            if (_location.Page == BrowsePage.Aggregate)
                panel.Children.Add(new TextBlock { Text = InterfaceText("FilterAggregateHint", "以下排序、流派、标签、年份和观看状态仅应用于已保存服务器。TMDB/豆瓣按媒体类型筛选，保留来源排序。"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(genre);
            panel.Children.Add(tag);
            panel.Children.Add(year);
            panel.Children.Add(watch);
            var sourceChoices = new List<CheckBox>();
            var tmdbChoice = new CheckBox { Content = InterfaceText("FilterTmdb", "TMDB（在发现窗口配置）"), IsChecked = _location.IncludeTmdb };
            var doubanChoice = new CheckBox { Content = InterfaceText("FilterDouban", "豆瓣（需要启用 MoviePilot）"), IsChecked = _location.IncludeDouban };
            if (_location.Page == BrowsePage.Aggregate)
            {
                panel.Children.Add(new TextBlock { Text = InterfaceText("FilterSources", "搜索来源（私密账号不会参与）"), TextWrapping = TextWrapping.Wrap });
                foreach (var account in (await RequireStore().ListAsync()).Where(account => !account.IsPrivate))
                {
                    var choice = new CheckBox { Content = account.DisplayName, Tag = account.Id,
                        IsChecked = _location.Sources is null || _location.Sources.Contains(account.Id) };
                    sourceChoices.Add(choice);
                    panel.Children.Add(choice);
                }
                panel.Children.Add(tmdbChoice); panel.Children.Add(doubanChoice);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                var all = new Button { Content = InterfaceText("FilterSelectAll", "全选来源") }; var none = new Button { Content = InterfaceText("FilterSelectNone", "取消全选") };
                all.Click += (_, _) => { foreach (var choice in sourceChoices) choice.IsChecked = true; tmdbChoice.IsChecked = doubanChoice.IsChecked = true; };
                none.Click += (_, _) => { foreach (var choice in sourceChoices) choice.IsChecked = false; tmdbChoice.IsChecked = doubanChoice.IsChecked = false; };
                actions.Children.Add(all); actions.Children.Add(none); panel.Children.Add(actions);
            }
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = InterfaceText("QueryFilters", "来源与筛选"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 500, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = InterfaceText("FilterApply", "应用"), SecondaryButtonText = InterfaceText("FilterReset", "重置筛选"), CloseButtonText = InterfaceText("Cancel", "取消"), DefaultButton = ContentDialogButton.Primary };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) return;
            token.ThrowIfCancellationRequested();
            var reset = result == ContentDialogResult.Secondary;
            if (!reset && !double.IsNaN(year.Value) && (!double.IsFinite(year.Value) || year.Value != Math.Truncate(year.Value)))
                throw new ArgumentException(InterfaceText("FilterIntegerYear", "年份必须为整数。"));
            var query = _location.Query with
            {
                Genre = reset ? null : genre.Text.Trim(), Tag = reset ? null : tag.Text.Trim(),
                Year = reset || double.IsNaN(year.Value) ? null : checked((int)year.Value),
                Watch = reset ? MediaWatchFilter.All : (MediaWatchFilter)watch.SelectedIndex, Start = 0
            };
            var sources = reset || _location.Page != BrowsePage.Aggregate ? null : sourceChoices.Where(choice => choice.IsChecked == true)
                .Select(choice => (Guid)choice.Tag).ToHashSet();
            await BrowseAsync(_location with { Query = query, Sources = sources,
                IncludeTmdb = reset || tmdbChoice.IsChecked == true, IncludeDouban = !reset && doubanChoice.IsChecked == true }, token);
        });
    }

    /// <summary>显示聚合结果和每个源的真实状态；不修改当前单服会话。</summary>
    /// <param name="location">完整聚合查询和选择的来源。</param>
    /// <param name="token">取消整轮请求。</param>
    /// <returns>结果与来源状态显示后完成；无关键词时显示输入提示且不访问服务器。</returns>
    private async Task BrowseAggregateAsync(BrowseLocation location, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(location.Query.Search))
        {
            CancelPosters();
            PrepareListPage(location);
            ItemsList.ItemsSource = null;
            EmptyLibrary.Visibility = Visibility.Collapsed;
            AggregateStatus.Visibility = Visibility.Visible;
            AggregateStatus.Text = location.Sources is { Count: 0 } && !location.IncludeTmdb && !location.IncludeDouban
                ? InterfaceText("AggregateNoSources", "未选择搜索来源，请在来源与筛选中选择。")
                : InterfaceText("AggregateSearchHint", "输入关键词，在所选非私密服务器、TMDB 和豆瓣中搜索。默认选择所有非私密服务器与 TMDB；目录结果不代表已入库。");
            SourceContext.Text = InterfaceText("AggregateContext", "多源搜索 · 服务器与目录身份独立");
            PreviousPage.IsEnabled = NextPage.IsEnabled = false;
            PageCount.Text = "";
            return;
        }
        var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
        var service = new MultiSourceSearchService(new FederatedMediaService(RequireStore()),
            new TmdbCredentialStore(System.IO.Path.Combine(directory, "tmdb.bin")), new MoviePilotConnectionStore(System.IO.Path.Combine(directory, "moviepilot.bin")));
        var result = await service.SearchAsync(location.Query, location.Sources, location.IncludeTmdb, location.IncludeDouban, token);
        token.ThrowIfCancellationRequested();
        var cards = result.Library.Sources.SelectMany(source => source.Page?.Items.Select(item =>
            new MediaCard(item, source.Account.DisplayName, account: source.Account, showSource: true)) ?? []).ToArray();
        var external = new[] { result.Tmdb, result.Douban }.OfType<ExternalSearchPage>().ToArray();
        var externalCards = external.SelectMany(source => source.Catalog.Select(title => new ExternalSearchCard(title))
            .Concat(source.Douban.Select(title => new ExternalSearchCard(title, source.ConnectionUri!, source.ConnectionUser!)))).ToArray();
        var count = cards.Length + externalCards.Length;
        var sourceCount = result.Library.Sources.Count + external.Length + (result.LibraryError is null ? 0 : 1);
        PrepareListPage(location);
        SourceContext.Text = FormatInterfaceText("AggregateSourceCount", "多源搜索 · {0} 个来源 · 目录资料不代表已入库", sourceCount);
        ItemsList.ItemsSource = cards.Cast<object>().Concat(externalCards).ToArray();
        EmptyLibrary.Visibility = count == 0 && sourceCount > 0 && result.LibraryError is null && result.Library.Sources.All(source => source.Error is null) && external.All(source => source.Error is null)
            ? Visibility.Visible : Visibility.Collapsed;
        AggregateStatus.Visibility = Visibility.Visible;
        AggregateStatus.Text = sourceCount == 0 ? InterfaceText("AggregateNoSources", "未选择搜索来源，请在来源与筛选中选择。") : string.Join("\n",
            result.Library.Sources.Select(source => FormatInterfaceText("AggregateSourceStatus", "{0}：{1}", source.Account.DisplayName,
                LocalizeSearchFailure(source.Error, source.Failure) ?? FormatInterfaceText("AggregateItems", "本页 {0} 项", source.Page!.Items.Count)
                + (source.Page.TotalCount is { } total ? FormatInterfaceText("AggregateTotal", " / 共 {0} 项", total) : "")))
            .Concat(external.Select(source => FormatInterfaceText("AggregateSourceStatus", "{0}：{1}", source.Source,
                LocalizeSearchFailure(source.Error, source.Failure) ?? FormatInterfaceText("AggregateCatalogItems", "本页 {0} 项 / 类型筛选前 {1} 项", source.Catalog.Count + source.Douban.Count, source.RawCount))))
            .Concat(result.LibraryError is null ? [] : new[] { FormatInterfaceText("AggregateSourceStatus", "{0}：{1}", InterfaceText("AggregateSavedServers", "已保存服务器"), LocalizeSearchFailure(result.LibraryError, result.LibraryFailure)!) }))
            + "\n" + InterfaceText("AggregateFilterScope", "排序、流派、标签、年份与观看筛选仅作用于服务器；目录使用来源排序。");
        PreviousPage.IsEnabled = location.Query.Start > 0;
        NextPage.IsEnabled = result.Library.Sources.Any(source => source.Page is { } page && (page.TotalCount is { } total
            ? location.Query.Start + page.Items.Count < total : page.Items.Count == location.Query.Limit)) || external.Any(source => source.HasNext);
        PageCount.Text = FormatInterfaceText("AggregatePage", "各源第 {0} 页（来源页长各自独立） · 本页共 {1} 项", location.Query.Start / location.Query.Limit + 1, count);
        StartFederatedPosters(cards);
    }

    /// <summary>为聚合卡片按来源建立独占图片客户端；所有图片共享窗口并发上限。</summary>
    /// <param name="cards">必须携带来源账号的聚合卡片。</param>
    private async void StartFederatedPosters(IReadOnlyList<MediaCard> cards)
    {
        CancelPosters();
        var cancellation = new CancellationTokenSource();
        _posterRequests = cancellation;
        var token = cancellation.Token;
        await Task.WhenAll(cards.GroupBy(card => card.Account!).Select(group => LoadSourcePostersAsync(group.Key, group.ToArray(), token)));
    }

    /// <summary>读取一个来源的图片，离页取消，凭据读取失败逐卡显示错误。</summary>
    /// <param name="account">这些卡片的固定来源。</param>
    /// <param name="cards">同一账号下的卡片集合。</param>
    /// <param name="token">页面批次取消信号。</param>
    /// <returns>该来源全部卡片处理后完成；失败不清空聚合结果。</returns>
    private async Task LoadSourcePostersAsync(ServerAccount account, IReadOnlyList<MediaCard> cards, CancellationToken token)
    {
        try
        {
            var accessToken = await RequireStore().ReadTokenAsync(account.Id);
            token.ThrowIfCancellationRequested();
            using var client = new MediaServerClient(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, accessToken);
            await Task.WhenAll(cards.Select(card => LoadPosterAsync(card, client, token)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (token.IsCancellationRequested || _closed) return;
            foreach (var card in cards) card.SetPoster(null, InterfaceText("AggregatePosterFailed", "来源封面加载失败"));
        }
    }
}
