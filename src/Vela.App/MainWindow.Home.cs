using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>当前账号拥有明确背景图的精选，最多五项，切换页面时重建。</summary>
    private MediaCard[] _featuredCards = [];
    /// <summary>当前精选的零起点索引，集合为空时固定为零。</summary>
    private int _featuredIndex;

    /// <summary>单个首页分区的数据与可重试错误；失败不能伪装为空库。</summary>
    private sealed record ShelfFailure(string Key, string InitialText, int? HttpStatus = null);
    private sealed record ShelfResult(IReadOnlyList<MediaItem> Items, ShelfFailure? Error);
    private sealed record LibraryShelf(MediaItem Library, ShelfResult Result);
    private sealed record HomeResult(ShelfResult Resume, ShelfResult NextUp, LibraryShelf[] Latest);

    private static async Task<ShelfResult> ReadShelfAsync(Func<Task<MediaPage>> read, CancellationToken token)
    {
        try { return new((await read()).Items, null); }
        catch (HttpRequestException error)
        {
            return new([], error.StatusCode is { } code
                ? new("HomeHttpError", "加载失败（HTTP {0}），请点击刷新重试。", (int)code)
                : new("HomeNetworkError", "网络连接失败，请点击刷新重试。"));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new([], new("HomeTimeoutError", "加载超时，请点击刷新重试。"));
        }
    }

    /// <summary>用固定账号读取首页；各库保留服务端 Latest 分组，最多同时读取四个库。</summary>
    private static async Task<HomeResult> ReadHomeAsync(MediaServerClient client, string userId, IReadOnlyList<MediaItem> libraries, CancellationToken token)
    {
        using var slots = new SemaphoreSlim(4);
        var resume = ReadShelfAsync(() => client.GetHomeShelfAsync(userId, true, token), token);
        var nextUp = ReadShelfAsync(() => client.GetNextUpAsync(userId, token), token);
        var latest = libraries.Select(async library =>
        {
            await slots.WaitAsync(token);
            try { return new LibraryShelf(library, await ReadShelfAsync(() => client.GetLatestItemsAsync(userId, library.Id, token), token)); }
            finally { slots.Release(); }
        }).ToArray();
        await Task.WhenAll(latest.Cast<Task>().Append(resume).Append(nextUp));
        return new(await resume, await nextUp, latest.Select(task => task.Result).ToArray());
    }

    /// <summary>候选账号成功提交后一次更新所有分区；图片共享一个取消批次。</summary>
    private void ShowHome(IReadOnlyList<MediaItem> libraries, HomeResult shelves)
    {
        var offset = _homeOffset;
        UpdateLibraryNavigation(libraries);
        // 媒体库入口使用 200 × 112.5 DIP 横图，与继续观看的横卡保持相近的视觉权重。
        var libraryCards = libraries.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true)
            { CardWidth = 200, PosterHeight = 112.5 }).ToArray();
        var resumeCards = shelves.Resume.Items.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true)).ToArray();
        var nextUpCards = shelves.NextUp.Items.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true)).ToArray();
        HomeLibraries.ItemsSource = libraryCards;
        HomeResume.ItemsSource = resumeCards;
        HomeNextUp.ItemsSource = nextUpCards;
        ClearLibraryShelves();
        SetShelfState(HomeLibraries, HomeLibrariesStatus, libraries.Count, null, "HomeNoLibraries", "当前账号没有可见媒体库。");
        SetShelfState(HomeResume, HomeResumeStatus, resumeCards.Length, shelves.Resume.Error, "HomeNoResume", "暂无未看完的视频。");
        SetShelfState(HomeNextUp, HomeNextUpStatus, nextUpCards.Length, shelves.NextUp.Error, "HomeNoNextUp", "暂无接下来观看的剧集。");
        var latestCards = shelves.Latest.SelectMany(AddLibraryShelf).ToArray();
        _featuredCards = shelves.Latest.SelectMany(shelf => shelf.Result.Items).Concat(shelves.Resume.Items)
            .Where(item => item.BackdropImageTag is not null && item.BackdropItemId is not null)
            .DistinctBy(item => item.Id).Take(5)
            .Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true, featured: true)).ToArray();
        _featuredIndex = 0;
        ShowFeatured();
        _homeCachedCards = libraryCards.Concat(resumeCards).Concat(latestCards).Concat(nextUpCards).Concat(_featuredCards).ToArray();
        _homeCacheAccount = shelves.Resume.Error is null && shelves.NextUp.Error is null && shelves.Latest.All(shelf => shelf.Result.Error is null)
            ? _account : null;
        _homeCachedAt = DateTimeOffset.UtcNow;
        StartPosters(_homeCachedCards);
        ShowHomePage();
        HomeView.UpdateLayout();
        HomeView.ChangeView(null, offset, null, disableAnimation: true);
    }

    private void ShowHomePage()
    {
        ShowMediaPage();
        PageHeading.Visibility = Visibility.Collapsed;
        HomeSource.Text = $"{_account!.Kind} / {_account.DisplayName}";
        _location = new(InterfaceText("NavHome", "首页"), new(), BrowsePage.Home);
        QueryToolbar.Visibility = AggregateStatus.Visibility = Visibility.Collapsed;
        _showingDetail = false;
        _detailItem = null;
        PageTitle.Text = InterfaceText("NavHome", "首页");
        SearchBox.Text = "";
        SearchBox.PlaceholderText = InterfaceText("SearchServer", "搜索当前服务器");
        ItemsList.Visibility = DetailView.Visibility = EmptyLibrary.Visibility = Pagination.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        LibraryView.IsBackEnabled = _history.Count > 0;
        SelectCurrentAccount();
    }

    /// <summary>控制首页分区空态与错误，不为空分区保留整排空白卡片。</summary>
    /// <param name="list">分区的水平列表。</param>
    /// <param name="status">分区状态文本。</param>
    /// <param name="count">成功返回的条目数。</param>
    /// <param name="error">脱敏错误，成功为 null。</param>
    /// <param name="emptyText">成功但零条目的文案。</param>
    /// <param name="emptyKey">空态的语言资源键。</param>
    private void SetShelfState(ListView list, TextBlock status, int count, ShelfFailure? error, string emptyKey, string emptyText)
    {
        list.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RegisterHomeLanguageUpdate(() =>
        {
            status.Text = error is { } failure
                ? failure.HttpStatus is { } code ? FormatInterfaceText(failure.Key, failure.InitialText, code) : InterfaceText(failure.Key, failure.InitialText)
                : count == 0 ? InterfaceText(emptyKey, emptyText) : "";
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    /// <summary>绑定当前精选与手动分页；关闭偏好或没有背景图时隐藏整区。</summary>
    private void ShowFeatured()
    {
        FeaturedPanel.Visibility = _preferences.ShowFeatured && _featuredCards.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FeaturedPanel.DataContext = _featuredCards.Length == 0 ? null : _featuredCards[_featuredIndex];
        FeaturedPosition.Text = _featuredCards.Length == 0 ? "" : $"{_featuredIndex + 1} / {_featuredCards.Length}";
        PreviousFeatured.IsEnabled = NextFeatured.IsEnabled = _featuredCards.Length > 1;
    }

    /// <summary>手动显示上一项，首项循环到末项，不自动播放轮播动画。</summary>
    /// <param name="sender">上一项按钮。</param>
    /// <param name="e">点击事件。</param>
    private void PreviousFeaturedClicked(object sender, RoutedEventArgs e)
    {
        if (_featuredCards.Length == 0) return;
        _featuredIndex = (_featuredIndex + _featuredCards.Length - 1) % _featuredCards.Length;
        ShowFeatured();
    }

    /// <summary>手动显示下一项，末项循环到首项。</summary>
    /// <param name="sender">下一项按钮。</param>
    /// <param name="e">点击事件。</param>
    private void NextFeaturedClicked(object sender, RoutedEventArgs e)
    {
        if (_featuredCards.Length == 0) return;
        _featuredIndex = (_featuredIndex + 1) % _featuredCards.Length;
        ShowFeatured();
    }

    /// <summary>打开当前精选的真实条目，使用与媒体卡片相同的导航流程。</summary>
    /// <param name="sender">精选详情按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void FeaturedOpenClicked(object sender, RoutedEventArgs e)
    {
        if (_featuredCards.Length == 0) return;
        var item = _featuredCards[_featuredIndex].Item;
        await RunAsync(token => OpenMediaAsync(item, token));
    }

    /// <summary>打开完整接下来观看分页，保留首页返回入口。</summary>
    /// <param name="sender">接下来观看的查看全部按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void NextUpAllClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            await BrowseAsync(new(InterfaceText("HomeNextUp", "接下来观看"), new() { Limit = 30 }, BrowsePage.NextUp), token);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    private async void ResumeAllClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            await BrowseAsync(new(InterfaceText("HomeResume", "继续观看"), new() { Limit = 30 }, BrowsePage.Resume), token);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    /// <summary>刷新当前列表、首页或完整详情；失败保留已有内容。</summary>
    /// <param name="sender">刷新按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void RefreshPageClicked(object sender, RoutedEventArgs e)
    {
        DetailMoreFlyout.Hide();
        InvalidateHomeCache();
        await RunAsync(token => _showingDetail && _detailItem is { } detail ? OpenDetailAsync(detail.Id, _account!, token, _detailChildrenStart) : BrowseAsync(_location, token));
    }
}
