using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SubscriptionUpdatesWindow : Window
{
    private readonly MoviePilotConnectionStore _store;
    private readonly AccountStore _accounts;
    private readonly Func<Guid, string, CatalogIdentity?, Task<bool>> _openResource;
    private IReadOnlyList<SubscriptionUpdates>? _rows;
    private DateTimeOffset? _readAt;
    private CancellationTokenSource? _operation;
    private ContentDialog? _dialog;
    private bool _closed, _stale;
    public SubscriptionUpdatesWindow(ElementTheme theme, MoviePilotConnectionStore store, AccountStore accounts, Func<Guid, string, CatalogIdentity?, Task<bool>> openResource)
    {
        _store = store; _accounts = accounts; _openResource = openResource;
        InitializeComponent(); Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico")); AppWindow.Resize(new Windows.Graphics.SizeInt32(1040, 860));
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); _dialog?.Hide(); };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e) { Root.Loaded -= WindowLoaded; await RefreshAsync(); }
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private async Task RefreshAsync()
    {
        if (_closed || _operation is not null || _dialog is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3)); _operation = cancellation; var token = cancellation.Token;
        SetBusy(true); Status.IsOpen = false;
        try
        {
            var connection = await _store.LoadAsync(token);
            if (connection is not { Enabled: true })
            { _rows = null; Rows.ItemsSource = null; SourceLabel.Text = "MoviePilot 未连接或已停用"; CountLabel.Text = "请先在我的订阅中登录并启用连接。"; return; }
            using var client = new MoviePilotClient(connection);
            var records = await client.GetSubscriptionsAsync(token);
            var service = new SubscriptionUpdatesService(_accounts);
            using var gate = new SemaphoreSlim(2);
            var rows = await Task.WhenAll(records.Select(async record =>
            {
                await gate.WaitAsync(token);
                try { return await service.GetAsync(record, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { return SubscriptionUpdateSummary.Create(record, [], [], [$"片库检查失败（{error.GetType().Name}），请刷新重试。"], false); }
                finally { gate.Release(); }
            }));
            var current = await _store.LoadAsync(token);
            if (current is not { Enabled: true } || current.ApiUri != connection.ApiUri || current.UserName != connection.UserName)
                throw new InvalidOperationException("MoviePilot 连接已变化，请刷新。");
            token.ThrowIfCancellationRequested();
            _rows = rows; _readAt = DateTimeOffset.Now; _stale = false;
            SourceLabel.Text = $"MoviePilot · {connection.UserName} · {connection.ApiUri.AbsoluteUri}";
            Render();
        }
        catch (Exception error)
        {
            _stale = true;
            if (!_closed)
            {
                Status.Message = error switch { OperationCanceledException => "读取已取消或超时，保留旧快照。", InvalidOperationException => error.Message,
                    HttpRequestException => "MoviePilot 订阅读取失败，请检查登录与连接后刷新。", _ => $"读取失败（{error.GetType().Name}），保留旧快照。" };
                Status.Severity = InfoBarSeverity.Warning; Status.IsOpen = true; Render();
            }
        }
        finally { _operation = null; if (!_closed) SetBusy(false); }
    }
    private void FilterChanged(object sender, SelectionChangedEventArgs e) => Render();
    private void Render()
    {
        if (_rows is null || Rows is null || Filter is null) return;
        var rows = _rows.Where(row => Filter.SelectedIndex switch { 1 => row.Pending > 0, 2 => !row.ProgressKnown, _ => true }).ToArray();
        Rows.ItemsSource = rows;
        CountLabel.Text = $"显示 {rows.Length} / {_rows.Count} 条订阅 · {_rows.Count(row => !row.ProgressKnown)} 条未知或不完整 · 读取于 {_readAt:MM-dd HH:mm:ss}" + (_stale ? " · 旧快照" : "");
    }
    private async void RowClicked(object sender, ItemClickEventArgs e)
    {
        if (_closed || _operation is not null || _dialog is not null || e.ClickedItem is not SubscriptionUpdates row) return;
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = row.Record.Summary + "\n" + row.Summary, TextWrapping = TextWrapping.Wrap });
        if (_stale) content.Children.Add(new TextBlock { Text = "当前为旧快照，请刷新核对观看状态。", TextWrapping = TextWrapping.Wrap });
        foreach (var issue in row.Issues) content.Children.Add(new TextBlock { Text = issue, TextWrapping = TextWrapping.Wrap });
        if (row.ProgressKnown && row.Resources.Count == 0) content.Children.Add(new TextBlock { Text = "已检查的片库没有匹配资源。" });
        else if (row.ProgressKnown && row.Record.MediaType == CatalogMediaType.Tv && row.Episodes.Count == 0) content.Children.Add(new TextBlock { Text = "匹配系列尚未取得该季入库单集。" });
        SubscriptionResource? selected = null;
        _dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = row.Title,
            Content = new ScrollViewer { Content = content, MaxHeight = 540 }, CloseButtonText = "返回更新" };
        var dialog = _dialog;
        void AddResource(SubscriptionResource resource, string prefix)
        {
            var button = new Button { Content = new TextBlock { Text = prefix + resource.Account.DisplayName + " · " + resource.Item.Name, TextWrapping = TextWrapping.Wrap } };
            button.Click += (_, _) => { selected = resource; dialog.Hide(); }; content.Children.Add(button);
        }
        foreach (var resource in row.Resources) AddResource(resource, "打开片库详情 · ");
        if (row.Episodes.Any(episode => episode.Pending)) content.Children.Add(new TextBlock { Text = "已知待看资源（多集文件不推断分集时间，打开后核对详情）", TextWrapping = TextWrapping.Wrap });
        foreach (var episode in row.Episodes.Where(episode => episode.Pending))
            foreach (var resource in episode.Resources) AddResource(resource, $"第 {episode.Number} 集 · ");
        try
        {
            await dialog.ShowAsync();
            if (!_closed && selected is not null)
            {
                var opened = await _openResource(selected.Account.Id, selected.Item.Id, selected.Item.Type == "Episode" ? null : row.Record.Catalog);
                if (!opened) { Status.Message = "主窗口未能打开资源，请结束其他操作并检查原账号连接后重试。"; Status.Severity = InfoBarSeverity.Warning; Status.IsOpen = true; }
            }
        }
        catch (Exception) { if (!_closed) { Status.Message = "资源详情未能打开，请检查原账号连接后重试。"; Status.IsOpen = true; } }
        finally { _dialog = null; }
    }
    private void SetBusy(bool busy)
    { RefreshButton.IsEnabled = Filter.IsEnabled = Rows.IsEnabled = !busy; Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed; }
}
