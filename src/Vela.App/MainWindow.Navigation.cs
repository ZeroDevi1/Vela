using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>页面查询类型；首页和接下来由专用服务器端点提供。</summary>
    private enum BrowsePage
    {
        /// <summary>当前账号首页。</summary>
        Home,
        /// <summary>当前账号媒体分页。</summary>
        Items,
        /// <summary>非私密账号聚合查询。</summary>
        Aggregate,
        /// <summary>服务器计算的接下来观看。</summary>
        NextUp,
        /// <summary>服务器计算的继续观看分页。</summary>
        Resume
    }

    /// <summary>一次完整的可恢复分页位置；排序、搜索、筛选和源选择不拆成额外可变状态。</summary>
    /// <param name="Title">页面显示标题。</param>
    /// <param name="Query">不可变服务器查询。</param>
    /// <param name="Page">页面类型。</param>
    /// <param name="Sources">聚合源 ID；null 为所有非私密源，空集合为无选择。</param>
    /// <param name="IncludeTmdb">聚合页默认启用 TMDB；其他页面忽略。</param>
    /// <param name="IncludeDouban">聚合页可选 MoviePilot 豆瓣来源；其他页面忽略。</param>
    private sealed record BrowseLocation(string Title, MediaQuery Query, BrowsePage Page = BrowsePage.Items, IReadOnlySet<Guid>? Sources = null,
        bool IncludeTmdb = true, bool IncludeDouban = false);

    /// <summary>跨详情、人物页和聚合结果的返回位置。</summary>
    /// <param name="Account">原页面固定账号；聚合页可为空。</param>
    /// <param name="Location">原列表全部查询条件。</param>
    /// <param name="Detail">原详情条目，列表页为 null。</param>
    /// <param name="ChildrenStart">详情子项的服务器分页偏移。</param>
    /// <param name="DetailOffset">详情滚动位置，单位 DIP。</param>
    /// <param name="EpisodeId">季列表的选中单集，恢复时优先加载其缩略图。</param>
    private sealed record NavigationEntry(ServerAccount? Account, BrowseLocation Location, MediaItem? Detail, int ChildrenStart = 0, double DetailOffset = 0, string? EpisodeId = null);

    /// <summary>当前列表条件，详情页保留其原始入口。</summary>
    private BrowseLocation _location = new("首页", new(), BrowsePage.Home);
    /// <summary>完整返回栈，允许人物、相关作品和季集详情多层导航。</summary>
    private readonly Stack<NavigationEntry> _history = new();
    /// <summary>打开设置之前的页面；设置不覆盖媒体返回栈。</summary>
    private NavigationEntry? _settingsReturn;

    /// <summary>捕获当前身份和页面，只保存不可变对象，不包含网络客户端或凭据。</summary>
    /// <returns>可用于成功导航后的返回栈。</returns>
    private NavigationEntry CaptureNavigation() => new(_account, _location, _showingDetail ? _detailItem : null, _detailChildrenStart, DetailView.VerticalOffset,
        _detailItem?.Type == "Season" ? (DetailEpisodes.SelectedItem as MediaCard)?.Item.Id : null);

    /// <summary>从常驻侧栏切换首页、收藏、聚合或账号，成功后清理该根入口的历史。</summary>
    /// <param name="sender">原生侧栏。</param>
    /// <param name="args">当前明确选择的入口。</param>
    private async void LibraryInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked) { ShowSettings(); return; }
        if (args.InvokedItemContainer?.Tag is MediaItem library)
        {
            await RunAsync(async token =>
            {
                await OpenMediaAsync(library, token, pushHistory: false);
                _history.Clear(); _forwardHistory.Clear();
                LibraryView.IsBackEnabled = false;
            });
            if (!_closed) SelectCurrentAccount();
            return;
        }
        if (args.InvokedItemContainer?.Tag is ServerAccount account)
        {
            await RunAsync(async token => await EnterAccountAsync(account, await RequireStore().ReadTokenAsync(account.Id), token));
            if (!_closed) SelectCurrentAccount();
            return;
        }
        if (args.InvokedItemContainer?.Tag is not string tag) return;
        if (tag == "downloads") { ShowDownloads(); return; }
        if (tag == "subscriptions") { MoviePilotClicked(sender, new RoutedEventArgs()); SelectCurrentAccount(); return; }
        if (tag == "catalog")
        {
            GetCatalogWindow().Activate();
            SelectCurrentAccount();
            return;
        }
        if (_account is null && tag != "aggregate") { ShowLanding(); return; }
        await RunAsync(async token =>
        {
            var location = tag switch
            {
                "aggregate" => new BrowseLocation("聚合搜索", new() { Recursive = true, Types = ["Movie", "Series", "Episode"] }, BrowsePage.Aggregate),
                "favorites" => new BrowseLocation("收藏", new() { Favorites = true, Recursive = true }),
                _ => new BrowseLocation("首页", new(), BrowsePage.Home)
            };
            await BrowseAsync(location, token);
            _history.Clear(); _forwardHistory.Clear();
            LibraryView.IsBackEnabled = false;
        });
    }

    /// <summary>打开所选卡片自己的账号和条目；聚合结果不能借用当前账号的同名 ID。</summary>
    /// <param name="sender">卡片列表。</param>
    /// <param name="e">所选卡片。</param>
    private async void MediaClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ExternalSearchCard external)
        {
            await OpenExternalSearchAsync(external); return;
        }
        if (e.ClickedItem is not MediaCard card) return;
        await RunAsync(token => OpenMediaAsync(card.Item, token, card.Account));
    }

    private Task<bool> OpenCatalogResourceAsync(Guid accountId, string itemId, CatalogIdentity? identity) =>
        OpenSourceResourceAsync(accountId, itemId, identity, false);

    private Task<bool> OpenSeerrResourceAsync(Guid accountId, string itemId, CatalogIdentity? identity) =>
        _seerrWindow?.AccountId == accountId ? OpenSourceResourceAsync(accountId, itemId, identity, true) : Task.FromResult(false);

    private async Task<bool> OpenSourceResourceAsync(Guid accountId, string itemId, CatalogIdentity? identity, bool explicitAccount)
    {
        if (_closed || _operation is not null || _loginDialogOpen || _showingSettings) return false;
        var opened = false;
        Activate();
        await RunAsync(async token =>
        {
            // 目录结果可能在账号移除、隐私设置或媒体元数据变化后才被点击，打开前重新核验。
            var account = await RequireStore().GetAsync(accountId);
            if (account.IsPrivate && !explicitAccount) throw new InvalidDataException("该账号已设为私密，请从账号入口打开。");
            var previous = CaptureNavigation();
            await OpenDetailAsync(itemId, account, token, expectedCatalog: identity);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
            SelectCurrentAccount();
            opened = true;
        });
        return opened;
    }

    /// <summary>统一打开媒体；普通文件夹进入列表，系列、季、人物、专辑保留完整详情。</summary>
    /// <param name="item">明确所选媒体。</param>
    /// <param name="token">本次请求取消信号。</param>
    /// <param name="source">聚合来源账号，null 表示当前账号。</param>
    /// <param name="pushHistory">新导航保存返回位置，恢复历史时为 false。</param>
    /// <returns>新页提交后完成；失败保持返回栈不变。</returns>
    private async Task OpenMediaAsync(MediaItem item, CancellationToken token, ServerAccount? source = null, bool pushHistory = true)
    {
        var previous = CaptureNavigation();
        if (item.Type is "CollectionFolder" or "Folder" or "BoxSet")
        {
            if (source is not null && source.Id != _account?.Id)
                await EnterAccountAsync(source, await RequireStore().ReadTokenAsync(source.Id), token, clearHistory: false);
            var query = item.Metadata.CollectionType == "music"
                ? new MediaQuery { ParentId = item.Id, Recursive = true, Types = ["MusicAlbum"] }
                : new MediaQuery { ParentId = item.Id };
            // 仅在重新进入媒体库时恢复排序；返回历史仍使用原始完整查询。
            if (_account is not null && _preferences.LibrarySorts.TryGetValue($"{_account.Id:N}/{item.Id}", out var savedSort))
                query = query with { Sort = savedSort.Sort, Descending = savedSort.Descending };
            await BrowseAsync(new(item.Name, query), token);
        }
        else await OpenDetailAsync(item.Id, source ?? _account ?? throw new InvalidOperationException("未选择来源账号。"), token);
        if (pushHistory) RememberNavigation(previous);
        LibraryView.IsBackEnabled = _history.Count > 0;
    }

    /// <summary>在当前列表或系列内搜索，保存完整返回位置；查询不修改全局账号。</summary>
    /// <param name="sender">标题栏搜索框。</param>
    /// <param name="args">用户提交的搜索词。</param>
    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            var location = _location with { Page = _location.Page == BrowsePage.Aggregate ? BrowsePage.Aggregate : BrowsePage.Items,
                Query = _location.Query with { Search = args.QueryText, Start = 0 } };
            if (_showingDetail && _detailItem is { Type: "Series" or "Season" } series)
                location = new($"{series.Name} · 单集搜索", new() { ParentId = series.Id, Types = ["Episode"], Recursive = true, Search = args.QueryText });
            await BrowseAsync(location, token);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    /// <summary>读取完整分页条件，成功后一次替换页面；聚合失败保留来源级状态。</summary>
    /// <param name="location">待进入的完整位置。</param>
    /// <param name="token">离页或取消信号。</param>
    /// <param name="replacement">自动重选已验证的候选线路；主体读取成功后才提交，调用方释放未提交客户端。</param>
    /// <returns>页面提交后完成；全局请求失败不推进偏移。</returns>
    private async Task BrowseAsync(BrowseLocation location, CancellationToken token,
        (ServerAccount Account, MediaServerClient Client)? replacement = null)
    {
        var client = replacement?.Client ?? _client;
        var account = replacement?.Account ?? _account;
        if (location.Page == BrowsePage.Home)
        {
            token.ThrowIfCancellationRequested();
            if (replacement is null && account is not null && TryRestoreHome(account)) return;
            var libraries = await client!.GetLibrariesAsync(account!.UserId, token);
            var shelves = await ReadHomeAsync(client, account.UserId, libraries.Items, token);
            token.ThrowIfCancellationRequested();
            if (replacement is { } homeRoute) CommitBrowsingRoute(homeRoute.Account, homeRoute.Client);
            ShowHome(libraries.Items, shelves);
            return;
        }
        if (location.Page == BrowsePage.Aggregate)
        {
            if (replacement is not null) throw new InvalidOperationException("聚合页面不能替换单服线路。");
            await BrowseAggregateAsync(location, token);
            return;
        }
        var page = location.Page switch
        {
            BrowsePage.NextUp => await client!.GetNextUpAsync(account!.UserId, token, start: location.Query.Start),
            BrowsePage.Resume => await client!.GetResumeItemsAsync(account!.UserId, location.Query.Start, location.Query.Limit, token),
            _ => await client!.GetItemsAsync(account!.UserId, location.Query, token)
        };
        token.ThrowIfCancellationRequested();
        if (replacement is { } route) CommitBrowsingRoute(route.Account, route.Client);
        PrepareListPage(location);
        SourceContext.Text = $"{_account!.Kind} / {_account.DisplayName}";
        ShowMediaCards(page.Items);
        AggregateStatus.Visibility = Visibility.Collapsed;
        SetPagination(page, location.Query);
        SelectCurrentAccount();
    }

    /// <summary>同步已成功读取的列表骨架，查询控件在专用同步锁下更新。</summary>
    /// <param name="location">实际展示的查询位置。</param>
    private void PrepareListPage(BrowseLocation location)
    {
        location = location.Page switch
        {
            BrowsePage.Resume => location with { Title = InterfaceText("HomeResume", "继续观看") },
            BrowsePage.NextUp => location with { Title = InterfaceText("HomeNextUp", "接下来观看") },
            BrowsePage.Aggregate => location with { Title = InterfaceText("NavAggregate", "聚合搜索") },
            _ => location
        };
        _location = location;
        _detailItem = null;
        _showingDetail = false;
        ShowMediaPage();
        PageHeading.Visibility = Pagination.Visibility = ItemsList.Visibility = Visibility.Visible;
        HomeView.Visibility = DetailView.Visibility = Visibility.Collapsed;
        PageTitle.Text = string.IsNullOrWhiteSpace(location.Query.Search) ? location.Title : $"{location.Title} · {location.Query.Search}";
        SearchBox.Text = location.Query.Search ?? "";
        SearchBox.PlaceholderText = location.Page == BrowsePage.Aggregate ? InterfaceText("SearchAggregate", "搜索所选服务器、TMDB、豆瓣") : location.Query.Favorites
            ? InterfaceText("SearchFavorites", "搜索当前账号收藏") : location.Query.ParentId is null ? InterfaceText("SearchServer", "搜索当前服务器") : FormatInterfaceText("SearchWithin", "搜索：{0}", location.Title);
        QueryToolbar.Visibility = location.Page is BrowsePage.NextUp or BrowsePage.Resume ? Visibility.Collapsed : Visibility.Visible;
        SyncQueryControls();
        LibraryView.SelectedItem = location.Page == BrowsePage.Aggregate ? AggregateNav : location.Query.Favorites ? FavoritesNav : HomeNav;
        LibraryView.IsBackEnabled = _history.Count > 0;
    }

    /// <summary>按实际页长和总数启用分页；未知总数不假定数据已结束。</summary>
    /// <param name="page">服务端已成功返回的页。</param>
    /// <param name="query">请求的偏移和页长。</param>
    private void SetPagination(MediaPage page, MediaQuery query)
    {
        PreviousPage.IsEnabled = query.Start > 0;
        NextPage.IsEnabled = page.TotalCount is { } total ? query.Start + page.Items.Count < total : page.Items.Count == query.Limit;
        PageCount.Text = page.Items.Count == 0 ? InterfaceText("NoMatchingMedia", "没有匹配的媒体") : FormatInterfaceText("ItemsRange", "第 {0}–{1} 项", query.Start + 1, query.Start + page.Items.Count)
            + (page.TotalCount is { } count ? FormatInterfaceText("ItemsTotal", " / 共 {0} 项", count) : "");
    }

    /// <summary>恢复设置入口或完整媒体历史，读回成功才弹栈。</summary>
    /// <param name="sender">侧栏。</param>
    /// <param name="args">返回事件。</param>
    private async void BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        await NavigateBackAsync();
    }

    /// <summary>执行返回；网络恢复成功后才移动历史，失败允许重试。</summary>
    /// <returns>返回操作结束后完成。</returns>
    private async Task NavigateBackAsync()
    {
        await RunAsync(async token =>
        {
            if (_showingSettings)
            {
                if (_settingsReturn is { } settings) await RestoreNavigationAsync(settings, token);
                else ShowLanding();
                _settingsReturn = null;
            }
            else if (_history.TryPeek(out var previous))
            {
                // 当前完整位置用于前进恢复；失败时两侧历史不动。
                var current = CaptureNavigation();
                await RestoreNavigationAsync(previous, token);
                _history.Pop();
                _forwardHistory.Push(current);
            }
            LibraryView.IsBackEnabled = _history.Count > 0;
        });
    }

    /// <summary>按历史来源恢复详情或列表，绝不把跨服条目 ID 交给当前错服客户端。</summary>
    /// <param name="entry">已记录的完整身份和页面。</param>
    /// <param name="token">恢复取消信号。</param>
    /// <returns>恢复成功后完成；失败不修改返回栈。</returns>
    private async Task RestoreNavigationAsync(NavigationEntry entry, CancellationToken token)
    {
        if (entry.Detail is { } detail)
        {
            await OpenDetailAsync(detail.Id, entry.Account ?? throw new InvalidOperationException("历史详情缺少账号。"), token, entry.ChildrenStart);
            if (entry.EpisodeId is { } episodeId) FocusEpisode(episodeId);
            DetailView.UpdateLayout();
            DetailView.ChangeView(null, entry.DetailOffset, null, disableAnimation: true);
            _location = entry.Location;
        }
        else if (entry.Location.Page == BrowsePage.Aggregate) await BrowseAsync(entry.Location, token);
        else if (entry.Account is { } account)
        {
            if (account.Id != _account?.Id)
                await EnterAccountAsync(account, await RequireStore().ReadTokenAsync(account.Id), token, clearHistory: false);
            await BrowseAsync(entry.Location, token);
        }
        else ShowLanding();
    }

    /// <summary>读取前一页，保留所有排序和筛选条件。</summary>
    /// <param name="sender">上一页按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void PreviousPageClicked(object sender, RoutedEventArgs e) => await RunAsync(token =>
        BrowseAsync(_location with { Query = _location.Query with { Start = Math.Max(0, _location.Query.Start - _location.Query.Limit) } }, token));

    /// <summary>读取后一页，成功后才推进偏移。</summary>
    /// <param name="sender">下一页按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void NextPageClicked(object sender, RoutedEventArgs e) => await RunAsync(token =>
        BrowseAsync(_location with { Query = _location.Query with { Start = _location.Query.Start + _location.Query.Limit } }, token));
}
