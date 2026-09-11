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

    /// <summary>首页读取类型，每种类型对应明确服务端语义。</summary>
    private enum HomeSection
    {
        /// <summary>继续观看。</summary>
        Resume,
        /// <summary>最近添加。</summary>
        Recent,
        /// <summary>接下来观看。</summary>
        NextUp,
        /// <summary>服务器推荐。</summary>
        Recommended
    }

    /// <summary>单个首页分区的读取结果；错误与成功空结果明确区分。</summary>
    /// <param name="Items">成功取得的条目，失败时为空。</param>
    /// <param name="Error">可读脱敏失败信息，成功时为 null。</param>
    private sealed record ShelfResult(IReadOnlyList<MediaItem> Items, string? Error);

    /// <summary>读取一个视频分区；允许其他分区成功，取消必须向调用方传播。</summary>
    /// <param name="client">固定账号客户端，不能在任务中重新读取当前全局账号。</param>
    /// <param name="userId">与客户端匹配的服务端用户。</param>
    /// <param name="section">明确选择的首页服务端分区。</param>
    /// <param name="token">页面操作取消信号。</param>
    /// <returns>内容或明确错误；取消及非网络异常继续抛出。</returns>
    private static async Task<ShelfResult> ReadShelfAsync(MediaServerClient client, string userId, HomeSection section, CancellationToken token)
    {
        try
        {
            var page = section switch
            {
                HomeSection.NextUp => await client.GetNextUpAsync(userId, token),
                HomeSection.Recommended => await client.GetRecommendationsAsync(userId, token),
                _ => await client.GetHomeShelfAsync(userId, section == HomeSection.Resume, token)
            };
            return new(page.Items, null);
        }
        catch (HttpRequestException error)
        {
            // 服务端可能只拒绝单一分区，保留其余内容并给出可重试状态，不伪装空库。
            return new([], error.StatusCode is { } code ? $"加载失败（HTTP {(int)code}），请点击刷新重试。" : "网络连接失败，请点击刷新重试。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new([], "加载超时，请点击刷新重试。");
        }
    }

    /// <summary>并行读取固定身份的四个首页分区；任一取消使整次页面提交取消。</summary>
    /// <param name="client">候选或当前账号客户端。</param>
    /// <param name="userId">固定用户 ID。</param>
    /// <param name="token">页面请求取消信号。</param>
    /// <returns>按继续观看、最近添加、接下来、推荐顺序排列的四个结果。</returns>
    private static Task<ShelfResult[]> ReadHomeAsync(MediaServerClient client, string userId, CancellationToken token) =>
        Task.WhenAll(ReadShelfAsync(client, userId, HomeSection.Resume, token), ReadShelfAsync(client, userId, HomeSection.Recent, token),
            ReadShelfAsync(client, userId, HomeSection.NextUp, token), ReadShelfAsync(client, userId, HomeSection.Recommended, token));

    /// <summary>一次性展示已完成的首页数据；只允许在候选账号提交成功后调用。</summary>
    /// <param name="libraries">当前服务器可见媒体库。</param>
    /// <param name="shelves">继续观看、最近添加、接下来与推荐的有序结果，必须正好四项。</param>
    private void ShowHome(IReadOnlyList<MediaItem> libraries, ShelfResult[] shelves)
    {
        // 每行保持固定尺寸；首页所有图片共用一个取消批次，避免后一个分区取消前一个。
        var libraryCards = libraries.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true)).ToArray();
        var resumeCards = shelves[0].Items.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true)).ToArray();
        var latestCards = shelves[1].Items.Select(item => new MediaCard(item, _account!.DisplayName)).ToArray();
        var nextUpCards = shelves[2].Items.Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true)).ToArray();
        var recommendedCards = shelves[3].Items.Select(item => new MediaCard(item, _account!.DisplayName)).ToArray();
        HomeNextUp.ItemsSource = nextUpCards;
        HomeRecommended.ItemsSource = recommendedCards;
        SetShelfState(HomeNextUp, HomeNextUpStatus, nextUpCards.Length, shelves[2].Error, "暂无接下来观看的剧集。");
        SetShelfState(HomeRecommended, HomeRecommendedStatus, recommendedCards.Length, shelves[3].Error, "服务器暂无推荐。");
        HomeLibraries.ItemsSource = libraryCards;
        HomeResume.ItemsSource = resumeCards;
        HomeLatest.ItemsSource = latestCards;
        SetShelfState(HomeLibraries, HomeLibrariesStatus, libraries.Count, null, "当前账号没有可见媒体库。");
        SetShelfState(HomeResume, HomeResumeStatus, resumeCards.Length, shelves[0].Error, "暂无未看完的视频。");
        SetShelfState(HomeLatest, HomeLatestStatus, latestCards.Length, shelves[1].Error, "暂无最近添加的视频。");
        _featuredCards = shelves[1].Items.Concat(shelves[0].Items)
            .Where(item => item.BackdropImageTag is not null && item.BackdropItemId is not null)
            .DistinctBy(item => item.Id).Take(5)
            .Select(item => new MediaCard(item, _account!.DisplayName, landscape: true, preferBackdrop: true, featured: true)).ToArray();
        _featuredIndex = 0;
        ShowFeatured();
        StartPosters(libraryCards.Concat(resumeCards).Concat(latestCards).Concat(nextUpCards).Concat(recommendedCards).Concat(_featuredCards).ToArray());
        ShowMediaPage();
        PageHeading.Visibility = Visibility.Collapsed;
        HomeSource.Text = $"{_account!.Kind} / {_account.DisplayName}";
        _location = new("首页", new(), BrowsePage.Home);
        QueryToolbar.Visibility = AggregateStatus.Visibility = Visibility.Collapsed;
        _showingDetail = false;
        _detailItem = null;
        PageTitle.Text = "首页";
        SearchBox.Text = "";
        SearchBox.PlaceholderText = "搜索当前服务器";
        ItemsList.Visibility = DetailView.Visibility = EmptyLibrary.Visibility = Pagination.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        LibraryView.IsBackEnabled = _history.Count > 0;
    }

    /// <summary>控制首页分区空态与错误，不为空分区保留整排空白卡片。</summary>
    /// <param name="list">分区的水平列表。</param>
    /// <param name="status">分区状态文本。</param>
    /// <param name="count">成功返回的条目数。</param>
    /// <param name="error">脱敏错误，成功为 null。</param>
    /// <param name="emptyText">成功但零条目的文案。</param>
    private static void SetShelfState(ListView list, TextBlock status, int count, string? error, string emptyText)
    {
        list.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        status.Text = error ?? (count == 0 ? emptyText : "");
        status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
            await BrowseAsync(new("接下来观看", new() { Limit = 30 }, BrowsePage.NextUp), token);
            _history.Push(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    /// <summary>刷新当前列表、首页或完整详情；失败保留已有内容。</summary>
    /// <param name="sender">刷新按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void RefreshPageClicked(object sender, RoutedEventArgs e) =>
        await RunAsync(token => _showingDetail && _detailItem is { } detail ? OpenDetailAsync(detail.Id, _account!, token) : BrowseAsync(_location, token));
}
