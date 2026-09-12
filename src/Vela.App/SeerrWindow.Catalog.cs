using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow
{
    private sealed record CatalogRequest(SeerrDiscovery Discovery = SeerrDiscovery.Trending, string? Search = null,
        SeerrTitle? Related = null, bool Similar = false, int Page = 1, SeerrBrand? Brand = null)
    {
        public string Label => Brand is { } brand ? $"{brand.Name} · {(brand.Kind == SeerrBrandKind.Studio ? "制作公司电影" : "电视网剧集")}" : Search is { } query ? $"搜索：{query}" : Related is { } title ? $"{title.Name} · {(Similar ? "相似作品" : "推荐作品")}" :
            Discovery switch { SeerrDiscovery.Trending => "趋势", SeerrDiscovery.PopularMovies => "热门电影", SeerrDiscovery.PopularSeries => "热门剧集", SeerrDiscovery.UpcomingMovies => "即将上映", _ => "即将播出" };
    }
    public sealed class TitleCard(SeerrTitle title)
    {
        public SeerrTitle Title { get; } = title;
        // 图片代理地址由客户端构造；图片不携带会话 Cookie 或媒体服务器认证。
        public BitmapImage? Poster { get; } = title.Poster is { } uri ? new BitmapImage(uri) : null;
    }
    private CatalogRequest _catalogRequest = new();
    private SeerrTitlePage? _catalogPage;
    private readonly Stack<CatalogRequest> _catalogHistory = new();
    private ContentDialog? _detailDialog;
    private bool _verified;

    private async Task ReadCatalogAsync(CatalogRequest request, CancellationToken token, bool remember = false)
    {
        if (!_verified || _connection is null) throw new InvalidOperationException("请先验证 Seerr 会话。");
        using var client = new SeerrClient(_connection);
        try
        {
            var page = request.Brand is { } brand ? await client.GetBrandTitlesAsync(brand.Kind, brand.Id, request.Page, token)
                : request.Related is { } related
                ? await client.GetRelatedAsync(related.MediaType, related.TmdbId, request.Similar, request.Page, token)
                : request.Search is { } search ? await client.SearchAsync(search, request.Page, token)
                : await client.GetDiscoveryAsync(request.Discovery, request.Page, token);
            token.ThrowIfCancellationRequested(); if (_closed) return;
            if (remember && _catalogPage is not null) _catalogHistory.Push(_catalogRequest);
            _catalogRequest = request; _catalogPage = page;
            CatalogList.ItemsSource = page.Items.Select(x => new TitleCard(x)).ToArray();
            CatalogLabel.Text = $"{request.Label} · 第 {page.Page} 页 / {(page.TotalPages?.ToString() ?? "总页数未知")} · {page.Items.Count} 部作品" +
                (page.Skipped > 0 ? $" · 跳过 {page.Skipped} 条非影视、重复或缺身份结果" : "") +
                (page.Items.Count == 0 ? "\n此页没有可显示的电影或剧集。" : "");
        }
        catch
        {
            if (!_closed) CatalogLabel.Text = _catalogPage is null ? "目录尚未加载成功，请重试。" : $"{_catalogRequest.Label} · 第 {_catalogPage.Page} 页为旧结果；本次加载未完成。";
            throw;
        }
    }
    private void ClearCatalog()
    {
        _catalogPage = null; _catalogRequest = new(); _catalogHistory.Clear(); CatalogList.ItemsSource = null;
        CatalogLabel.Text = "登录验证后可浏览 Seerr 目录。";
    }
    private async void DiscoverClicked(object sender, RoutedEventArgs e) => await RunAsync(token => ReadCatalogAsync(new((SeerrDiscovery)Discovery.SelectedIndex), token, true));
    private async void SearchClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CatalogSearch.Text))
        {
            Status.Message = "请输入要搜索的作品名称。"; Status.Severity = InfoBarSeverity.Informational; Status.IsOpen = true; return;
        }
        await RunAsync(token => ReadCatalogAsync(new(Search: CatalogSearch.Text), token, true));
    }
    private void CatalogSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true; SearchClicked(sender, new RoutedEventArgs());
    }
    private async void RefreshCatalogClicked(object sender, RoutedEventArgs e) => await RunAsync(token => ReadCatalogAsync(_catalogRequest, token));
    private async void PreviousClicked(object sender, RoutedEventArgs e)
    {
        if (_catalogRequest.Page > 1) await RunAsync(token => ReadCatalogAsync(_catalogRequest with { Page = _catalogRequest.Page - 1 }, token));
    }
    private async void NextClicked(object sender, RoutedEventArgs e)
    {
        if (_catalogPage?.HasNext == true) await RunAsync(token => ReadCatalogAsync(_catalogRequest with { Page = _catalogRequest.Page + 1 }, token));
    }
    private async void CatalogBackClicked(object sender, RoutedEventArgs e)
    {
        if (_catalogHistory.Count == 0) return;
        await RunAsync(async token => { await ReadCatalogAsync(_catalogHistory.Peek(), token); _catalogHistory.Pop(); });
    }
    private async void TitleClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not TitleCard card) return;
        await RunAsync(token => ShowTitleAsync(card.Title.MediaType, card.Title.TmdbId, token));
    }
    private async Task ShowTitleAsync(CatalogMediaType type, int tmdbId, CancellationToken token)
    {
            using var client = new SeerrClient(_connection ?? throw new InvalidOperationException());
            var detail = await client.GetTitleAsync(type, tmdbId, token);
            token.ThrowIfCancellationRequested();
            var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
            if (detail.Backdrop is { } backdrop) panel.Children.Add(new Image { Source = new BitmapImage(backdrop), Height = 190, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill });
            void Text(string value) { if (value.Length > 0) panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }); }
            Text(detail.Title.Summary); Text(detail.Title.Availability);
            Text("可用状态来自 Seerr，不代表此媒体账号已找到可播放资源。");
            Text(detail.OriginalName); Text(detail.Tagline); Text(detail.Title.Overview.Length > 0 ? detail.Title.Overview : "暂无简介。");
            Text(detail.RuntimeMinutes is { } minutes ? $"时长：{minutes} 分钟" : "时长未知");
            Text(string.Join(" · ", detail.Genres)); Text(string.Join(" · ", detail.Studios));
            foreach (var season in detail.Seasons) Text($"{(season.Number == 0 ? "特别篇" : $"第 {season.Number} 季")} · {(season.Episodes is { } count ? $"{count} 集" : "集数未知")}");
            if (detail.People.Count > 0) Text("演员与制作人员\n" + string.Join("\n", detail.People.Select(person => $"{person.Name} · {person.Role}")));
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = detail.Title.Name,
                Content = new ScrollViewer { Content = panel, MaxHeight = 530 }, PrimaryButtonText = "推荐作品", SecondaryButtonText = "相似作品", CloseButtonText = "返回", DefaultButton = ContentDialogButton.Close };
            var requestChosen = false;
            var resourceChosen = false;
            var resourceButton = new Button { Content = "查找此媒体账号的资源" };
            resourceButton.Click += (_, _) => { resourceChosen = true; dialog.Hide(); };
            panel.Children.Add(resourceButton);
            var requestButton = new Button { Content = "请求此作品" };
            requestButton.Click += (_, _) => { requestChosen = true; dialog.Hide(); };
            panel.Children.Add(requestButton);
            _detailDialog = dialog;
            using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            ContentDialogResult choice;
            try { choice = await dialog.ShowAsync(); } finally { _detailDialog = null; }
            token.ThrowIfCancellationRequested();
            if (requestChosen) { await RequestTitleAsync(detail.Title, token); return; }
            if (resourceChosen) { await FindLibraryResourceAsync(detail.Title, token); return; }
            if (choice != ContentDialogResult.None)
                await ReadCatalogAsync(new(Related: detail.Title, Similar: choice == ContentDialogResult.Secondary), token, true);
    }
}
