using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class BangumiCalendarWindow : Window
{
    private readonly BangumiMappingStore _mappings = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "bangumi-mappings.json"));
    private readonly Func<CatalogIdentity, Task> _openCatalog;
    private BangumiCalendarFeed? _feed;
    private DateTimeOffset? _readAt;
    private CancellationTokenSource? _operation;
    private ContentDialog? _dialog;
    private bool _closed, _stale;
    public BangumiCalendarWindow(ElementTheme theme, Func<CatalogIdentity, Task> openCatalog)
    {
        _openCatalog = openCatalog;
        InitializeComponent(); Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(940, 850));
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); _dialog?.Hide(); };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e) { Root.Loaded -= WindowLoaded; await RunAsync(RefreshAsync); }
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RunAsync(RefreshAsync);
    private void CancelClicked(object sender, RoutedEventArgs e) { _operation?.Cancel(); _dialog?.Hide(); }
    private async Task RefreshAsync(CancellationToken token)
    {
        using var client = new BangumiCalendarClient();
        try { _feed = await client.GetAsync(DateOnly.FromDateTime(DateTime.Today), token); _readAt = DateTimeOffset.Now; _stale = false; }
        catch { _stale = true; Render(); throw; }
        Render();
        if (_feed.SkippedRows > 0) ShowStatus($"来源含 {_feed.SkippedRows} 条无效记录，已跳过，日历可能不完整。");
    }
    private void FilterChanged(object sender, SelectionChangedEventArgs e) => Render();
    private void Render()
    {
        if (_feed is null || Agenda is null || Weekday is null) return;
        var rows = _feed.Entries.Where(row => Weekday.SelectedIndex <= 0 || ((int)row.Date.DayOfWeek + 6) % 7 + 1 == Weekday.SelectedIndex).ToArray();
        Agenda.ItemsSource = rows;
        ReadNotice.Text = $"{rows.Length} 项 · 基准日 {_feed.Today:yyyy-MM-dd} · 本机时区 {TimeZoneInfo.Local.DisplayName} · 读取于 {_readAt:MM-dd HH:mm:ss}" + (_stale ? " · 旧快照" : "");
    }
    private async void EntryClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not BangumiCalendarEntry entry) return;
        await RunAsync(async token =>
        {
            var mapping = await _mappings.FindAsync(entry.SubjectId, token);
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = entry.OriginalTitle + "\n" + entry.Summary, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new HyperlinkButton { Content = "查看 Bangumi 条目", NavigateUri = entry.SourceUri });
            content.Children.Add(new TextBlock { Text = mapping is null ? "尚未关联 TMDB。可核对作品后手动关联，再查找片库资源或订阅。" : $"本机关联：{mapping.MediaType} / TMDB {mapping.TmdbId}。关联不代表已入库或已订阅。", TextWrapping = TextWrapping.Wrap });
            var remove = false;
            var dialog = new ContentDialog { Title = entry.Title, Content = content, PrimaryButtonText = mapping is null ? "" : "打开关联作品", SecondaryButtonText = mapping is null ? "关联 TMDB" : "更改关联", CloseButtonText = "返回" };
            if (mapping is not null)
            {
                var button = new Button { Content = "解除本机关联" }; button.Click += (_, _) => { remove = true; dialog.Hide(); }; content.Children.Add(button);
            }
            var choice = await ShowAsync(dialog, token);
            if (remove) { await _mappings.SetAsync(entry.SubjectId, null, token); ShowStatus("已解除本机关联，订阅与片库未修改。"); }
            else if (choice == ContentDialogResult.Primary && mapping is not null) await _openCatalog(mapping);
            else if (choice == ContentDialogResult.Secondary) await MapAsync(entry, mapping, token);
        });
    }
    private async Task MapAsync(BangumiCalendarEntry entry, CatalogIdentity? previous, CancellationToken token)
    {
        var credentialStore = new TmdbCredentialStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "tmdb.bin"));
        var credential = await credentialStore.LoadAsync(token);
        if (credential is null) { ShowStatus("请先在发现窗口配置 TMDB，再关联作品。公开日历仍可使用。"); return; }
        var type = new ComboBox { Header = "TMDB 作品类型", ItemsSource = new[] { "剧集", "电影" }, SelectedIndex = previous?.MediaType == CatalogMediaType.Movie ? 1 : 0 };
        var id = new TextBox { Header = "TMDB 编号", PlaceholderText = "从 TMDB 作品网址取得数字编号", Text = previous?.TmdbId.ToString() ?? "", MaxLength = 10 };
        var query = new TextBox { Header = "按名称搜索电影、剧集", Text = entry.Title.Length <= 200 ? entry.Title : entry.Title[..200], MaxLength = 200 };
        var form = new StackPanel { Spacing = 12 }; form.Children.Add(new TextBlock { Text = $"为「{entry.Title}」选择作品。季号和集数不会由此推断。", TextWrapping = TextWrapping.Wrap }); form.Children.Add(query); form.Children.Add(type); form.Children.Add(id);
        var method = await ShowAsync(new ContentDialog { Title = "手动关联 TMDB", Content = form, PrimaryButtonText = "搜索目录", SecondaryButtonText = "按类型和编号读取", CloseButtonText = "取消" }, token);
        if (method == ContentDialogResult.None) return;
        using var client = new TmdbCatalogClient(credential);
        CatalogTitle title;
        if (method == ContentDialogResult.Primary)
        {
            if (string.IsNullOrWhiteSpace(query.Text)) { ShowStatus("请输入搜索词。"); return; }
            var selected = await ChooseTitleAsync(client, query.Text.Trim(), token);
            if (selected is null) return;
            title = await client.GetDetailAsync(selected.MediaType, selected.TmdbId, token);
        }
        else
        {
            if (!int.TryParse(id.Text.Trim(), out var number) || number <= 0) { ShowStatus("请输入正整数 TMDB 编号。"); return; }
            title = await client.GetDetailAsync(type.SelectedIndex == 1 ? CatalogMediaType.Movie : CatalogMediaType.Tv, number, token);
        }
        var confirmation = new StackPanel { Spacing = 12 };
        confirmation.Children.Add(new TextBlock { Text = $"Bangumi：{entry.Title}\nTMDB：{title.Name}\n{title.Summary}\n\n{title.Overview}", TextWrapping = TextWrapping.Wrap });
        confirmation.Children.Add(new HyperlinkButton { Content = "核对 TMDB 来源", NavigateUri = title.Website });
        if (await ShowAsync(new ContentDialog { Title = "确认是同一作品", Content = new ScrollViewer { Content = confirmation, MaxHeight = 440 }, PrimaryButtonText = "保存本机关联", CloseButtonText = "取消" }, token) != ContentDialogResult.Primary) return;
        await _mappings.SetAsync(entry.SubjectId, new(title.MediaType, title.TmdbId), token);
        ShowStatus($"已关联到「{title.Name}」。再次打开条目可进入作品详情。");
    }
    private async Task<CatalogTitle?> ChooseTitleAsync(TmdbCatalogClient client, string query, CancellationToken token)
    {
        var pageNumber = 1;
        while (true)
        {
            var page = await client.SearchAsync(query, pageNumber, token);
            var content = new StackPanel { Spacing = 10 };
            CatalogTitle? selected = null;
            var dialog = new ContentDialog { Title = $"选择对应作品 · 第 {pageNumber} 页", Content = new ScrollViewer { Content = content, MaxHeight = 440 },
                PrimaryButtonText = pageNumber < page.TotalPages && page.Items.Count > 0 ? "下一页" : "", SecondaryButtonText = pageNumber > 1 ? "上一页" : "", CloseButtonText = "取消" };
            if (page.Items.Count == 0) content.Children.Add(new TextBlock { Text = "没有匹配结果，请返回更换搜索词或使用类型和编号。", TextWrapping = TextWrapping.Wrap });
            foreach (var title in page.Items)
            {
                var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new TextBlock { Text = title.Name + "\n" + title.Summary + $" · TMDB {title.TmdbId}", TextWrapping = TextWrapping.Wrap } };
                button.Click += (_, _) => { selected = title; dialog.Hide(); }; content.Children.Add(button);
            }
            var choice = await ShowAsync(dialog, token);
            if (selected is not null) return selected;
            if (choice == ContentDialogResult.Primary) pageNumber++;
            else if (choice == ContentDialogResult.Secondary) pageNumber--;
            else return null;
        }
    }
    private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); dialog.XamlRoot = Root.XamlRoot; dialog.RequestedTheme = Root.ActualTheme; _dialog = dialog;
        using var registration = token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
        try { var result = await dialog.ShowAsync(); token.ThrowIfCancellationRequested(); return result; }
        finally { _dialog = null; }
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_closed || _operation is not null) return;
        using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        RefreshButton.IsEnabled = Weekday.IsEnabled = Agenda.IsEnabled = false; Progress.Visibility = CancelButton.Visibility = Visibility.Visible; Status.IsOpen = false;
        try { await action(cancellation.Token); }
        catch (Exception error)
        {
            if (!_closed) ShowStatus(error switch
            {
                OperationCanceledException => cancellation.IsCancellationRequested ? "操作已取消。" : "请求超时，请重试。",
                HttpRequestException { StatusCode: { } code } => $"来源请求失败（HTTP {(int)code}），请检查配置或稍后重试。",
                HttpRequestException => "无法连接来源，请检查网络后重试。",
                InvalidOperationException => error.Message,
                _ => $"操作失败（{error.GetType().Name}）。已有结果和关联文件保留，请检查来源数据或本机文件。"
            });
        }
        finally { _operation = null; if (!_closed) { RefreshButton.IsEnabled = Weekday.IsEnabled = Agenda.IsEnabled = true; Progress.Visibility = CancelButton.Visibility = Visibility.Collapsed; } }
    }
    private void ShowStatus(string message) { Status.Message = message; Status.Severity = InfoBarSeverity.Informational; Status.IsOpen = true; }
}
