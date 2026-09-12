using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private async void DoubanClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        try { await SearchDoubanAsync(token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            ShowStatus(error switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "搜索来源认证失效，请检查 MoviePilot 登录或 TMDB 凭据。",
                HttpRequestException { StatusCode: { } code } => $"豆瓣聚合或目录请求失败（HTTP {(int)code}），请检查服务版本与配置后重试。",
                HttpRequestException => "无法连接豆瓣聚合或目录服务，请检查网络后重试。",
                _ => $"豆瓣操作失败（{error.GetType().Name}），未自动关联作品。"
            }, InfoBarSeverity.Error);
        }
    });
    private async Task SearchDoubanAsync(CancellationToken token)
    {
        var store = new MoviePilotConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "moviepilot.bin"));
        var connection = await store.LoadAsync(token);
        if (connection is not { Enabled: true })
        {
            await DoubanDialogAsync(new ContentDialog { Title = "豆瓣需要 MoviePilot", Content = "请在“我的订阅”或“设置 → 连接服务”中登录并启用 MoviePilot。豆瓣搜索通过该服务聚合，不抓取豆瓣网页。", CloseButtonText = "返回" }, token); return;
        }
        var query = new TextBox { Header = "豆瓣搜索词", Text = SearchBox.Text ?? "", MaxLength = 200 };
        if (await DoubanDialogAsync(new ContentDialog { Title = "搜索豆瓣", Content = query, PrimaryButtonText = "搜索", CloseButtonText = "取消" }, token) != ContentDialogResult.Primary) return;
        if (string.IsNullOrWhiteSpace(query.Text)) { ShowStatus("请输入搜索词。", InfoBarSeverity.Warning); return; }
        using var client = new MoviePilotClient(connection);
        var pageNumber = 1;
        while (true)
        {
            var current = await store.LoadAsync(token);
            if (current is not { Enabled: true } || current.ApiUri != connection.ApiUri || current.UserName != connection.UserName)
            { ShowStatus("MoviePilot 连接已变化，请重新打开豆瓣搜索。", InfoBarSeverity.Warning); return; }
            var rows = await client.SearchDoubanAsync(query.Text, pageNumber, token);
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = $"豆瓣资料经 MoviePilot 提供\n{connection.UserName} · {connection.ApiUri.AbsoluteUri}", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
            DoubanTitle? selected = null;
            var dialog = new ContentDialog { Title = $"豆瓣搜索 · 第 {pageNumber} 页", Content = new ScrollViewer { Content = content, MaxHeight = 480 }, PrimaryButtonText = rows.Count == 30 && pageNumber < 500 ? "下一页" : "", SecondaryButtonText = pageNumber > 1 ? "上一页" : "", CloseButtonText = "返回目录" };
            if (rows.Count == 0) content.Children.Add(new TextBlock { Text = "本页没有结果。" });
            foreach (var row in rows)
            {
                var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new TextBlock { Text = row.Title + "\n" + row.Summary, TextWrapping = TextWrapping.Wrap } };
                button.Click += (_, _) => { selected = row; dialog.Hide(); }; content.Children.Add(button);
            }
            var result = await DoubanDialogAsync(dialog, token);
            if (selected is not null) { await ShowDoubanAsync(client, selected, token); continue; }
            if (result == ContentDialogResult.Primary) pageNumber++;
            else if (result == ContentDialogResult.Secondary) pageNumber--;
            else return;
        }
    }
    private async Task ShowDoubanAsync(MoviePilotClient client, DoubanTitle initial, CancellationToken token)
    {
        var source = initial;
        string? warning = null;
        if (source.TmdbId is null && source.ImdbId is null)
        {
            try { source = await client.GetDoubanAsync(source.Id, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { warning = "豆瓣详情补全失败，当前保留搜索资料。可查看来源、手动选择或返回重试。"; }
        }
        var content = new StackPanel { Spacing = 12 };
        if (warning is not null) content.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = source.Summary + "\n\n" + source.Overview, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new HyperlinkButton { Content = "查看豆瓣来源", NavigateUri = source.Website });
        content.Children.Add(new TextBlock { Text = "来源身份用于精确关联；资料和评分不代表已入库。手动选择仅用于本次打开。", TextWrapping = TextWrapping.Wrap });
        var result = await DoubanDialogAsync(new ContentDialog { Title = source.Title, Content = new ScrollViewer { Content = content, MaxHeight = 440 }, PrimaryButtonText = "按来源身份打开", SecondaryButtonText = "手动选择 TMDB", CloseButtonText = "返回结果" }, token);
        if (result == ContentDialogResult.None) return;
        if (_client is null) { ShowStatus("请先配置 TMDB，再打开关联目录作品。豆瓣资料仍可浏览。", InfoBarSeverity.Warning); return; }
        CatalogTitle? title = null;
        if (result == ContentDialogResult.Primary && source.MediaType is { } type)
        {
            if (source.TmdbId is { } id) title = await _client.GetDetailAsync(type, id, token);
            else if (source.ImdbId is { } imdb) title = await _client.FindByImdbAsync(type, imdb, token);
            if (title is not null && source.ImdbId is { } expected && title.ImdbId is { Length: > 0 } actual && expected != actual)
            { ShowStatus("来源 TMDB 与 IMDb 身份冲突，请核对来源并手动选择。", InfoBarSeverity.Warning); return; }
        }
        if (result == ContentDialogResult.Secondary) title = await ChooseDoubanCatalogAsync(source, token);
        if (title is null) { ShowStatus("未取得唯一对应作品；缺少身份、类型未知或有多个候选时不会按同名自动关联。可重新打开条目手动选择。", InfoBarSeverity.Informational); return; }
        await ShowTitleAsync(title, token, source);
    }
    private async Task<CatalogTitle?> ChooseDoubanCatalogAsync(DoubanTitle source, CancellationToken token)
    {
        var query = new TextBox { Header = "TMDB 搜索词", Text = source.Title.Length <= 200 ? source.Title : source.Title[..200], MaxLength = 200 };
        if (await DoubanDialogAsync(new ContentDialog { Title = "手动选择目录作品", Content = query, PrimaryButtonText = "搜索", CloseButtonText = "取消" }, token) != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(query.Text)) return null;
        var pageNumber = 1;
        while (true)
        {
            var page = await _client!.SearchAsync(query.Text, pageNumber, token);
            CatalogTitle? selected = null;
            var content = new StackPanel { Spacing = 10 };
            var dialog = new ContentDialog { Title = $"选择 TMDB · 第 {pageNumber} 页", Content = new ScrollViewer { Content = content, MaxHeight = 440 }, PrimaryButtonText = pageNumber < page.TotalPages && page.Items.Count > 0 ? "下一页" : "", SecondaryButtonText = pageNumber > 1 ? "上一页" : "", CloseButtonText = "取消" };
            if (page.Items.Count == 0) content.Children.Add(new TextBlock { Text = "没有结果，请返回更换搜索词。" });
            foreach (var item in page.Items)
            {
                var button = new Button { Content = new TextBlock { Text = item.Name + "\n" + item.Summary, TextWrapping = TextWrapping.Wrap } };
                button.Click += (_, _) => { selected = item; dialog.Hide(); }; content.Children.Add(button);
            }
            var choice = await DoubanDialogAsync(dialog, token);
            if (selected is not null)
            {
                var detail = await _client.GetDetailAsync(selected.MediaType, selected.TmdbId, token);
                var verify = new StackPanel { Spacing = 12 };
                verify.Children.Add(new TextBlock { Text = $"豆瓣：{source.Title}\nTMDB：{detail.Name}\n{detail.Summary}\n\n{detail.Overview}", TextWrapping = TextWrapping.Wrap });
                verify.Children.Add(new HyperlinkButton { Content = "核对 TMDB 来源", NavigateUri = detail.Website });
                if (await DoubanDialogAsync(new ContentDialog { Title = "确认是同一作品", Content = new ScrollViewer { Content = verify, MaxHeight = 440 }, PrimaryButtonText = "确认并打开", CloseButtonText = "返回选择" }, token) == ContentDialogResult.Primary) return detail;
                continue;
            }
            if (choice == ContentDialogResult.Primary) pageNumber++;
            else if (choice == ContentDialogResult.Secondary) pageNumber--;
            else return null;
        }
    }
    private Task<ContentDialogResult> DoubanDialogAsync(ContentDialog dialog, CancellationToken token)
    { dialog.XamlRoot = Root.XamlRoot; dialog.RequestedTheme = Root.ActualTheme; return ShowDetailDialogAsync(dialog, token); }
}
