using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SubscriptionCalendarWindow : Window
{
    private readonly MoviePilotConnectionStore _store;
    private SubscriptionCalendarFeed? _feed;
    private DateTimeOffset? _readAt;
    private DateOnly _selectedDay = DateOnly.FromDateTime(DateTime.Today);
    private CancellationTokenSource? _operation;
    private ContentDialog? _dialog;
    private bool _closed, _syncing, _stale, _userCancelled;
    public SubscriptionCalendarWindow(ElementTheme theme, MoviePilotConnectionStore store)
    {
        _store = store;
        InitializeComponent(); Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1120, 920));
        DateNotice.Text = $"播出日期按来源日历日显示，不推断具体时刻；今日以本机时区 {TimeZoneInfo.Local.DisplayName} 为准。排期不代表已下载或已入库。";
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); _dialog?.Hide(); };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e) { Root.Loaded -= WindowLoaded; await RefreshAsync(); }
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void CancelClicked(object sender, RoutedEventArgs e) { _userCancelled = true; _operation?.Cancel(); }
    private async Task RefreshAsync()
    {
        if (_closed || _operation is not null || _dialog is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2)); _operation = cancellation; _userCancelled = false;
        SetBusy(true); Status.IsOpen = false;
        try
        {
            var connection = await _store.LoadAsync(cancellation.Token);
            if (connection is not { Enabled: true })
            {
                _feed = null; Agenda.ItemsSource = null; Issues.ItemsSource = null; IssuesPanel.Visibility = Visibility.Collapsed;
                SourceLabel.Text = "MoviePilot · 未连接或已停用";
                AgendaCount.Text = "请先在“我的订阅”中登录并启用 MoviePilot。"; return;
            }
            using var client = new MoviePilotClient(connection);
            var records = await client.GetSubscriptionsAsync(cancellation.Token);
            var feed = await client.GetCalendarAsync(records, DateOnly.FromDateTime(DateTime.Today), cancellation.Token);
            var current = await _store.LoadAsync(cancellation.Token);
            if (current is not { Enabled: true } || current.ApiUri != connection.ApiUri || current.UserName != connection.UserName)
                throw new InvalidOperationException("连接已经变化。");
            cancellation.Token.ThrowIfCancellationRequested();
            _feed = feed; _readAt = DateTimeOffset.Now; _stale = false;
            DateNotice.Text = $"日历基准日 {feed.Today:yyyy-MM-dd}，以本机时区 {TimeZoneInfo.Local.DisplayName} 为准。播出日使用来源日期，不推断具体时刻，也不代表已下载或已入库。";
            SourceLabel.Text = $"MoviePilot · {connection.UserName} · {connection.ApiUri.AbsoluteUri}";
            _syncing = true;
            try
            {
                Calendar.MinDate = ToLocalDate(feed.Today.AddDays(-7)); Calendar.MaxDate = ToLocalDate(feed.Today.AddDays(30));
                if (_selectedDay < feed.Today.AddDays(-7) || _selectedDay > feed.Today.AddDays(30)) _selectedDay = feed.Today;
                Calendar.SelectedDates.Clear(); Calendar.SelectedDates.Add(ToLocalDate(_selectedDay));
            }
            finally { _syncing = false; }
            Issues.ItemsSource = feed.Issues;
            IssuesPanel.Visibility = feed.Issues.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            IssuesPanel.Header = $"未排期或读取失败的订阅（{feed.Issues.Count}）";
            if (feed.Issues.Any(issue => issue.Failed)) ShowStatus(feed.Issues.Count(issue => issue.Failed) == feed.SubscriptionCount
                ? "所有订阅排期读取失败。请展开问题列表查看并刷新重试。" : "部分订阅排期读取失败，当前议程可能不完整。可展开问题列表查看并刷新重试。", InfoBarSeverity.Warning);
            RenderAgenda();
        }
        catch (Exception error)
        {
            _stale = true;
            if (!_closed)
            {
                ShowStatus(error switch
                {
                    OperationCanceledException => _userCancelled ? "读取已取消，保留此前排期。" : "读取超时，保留此前排期。",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "MoviePilot 登录已失效，请重新登录。",
                    HttpRequestException => "无法读取 MoviePilot，保留此前排期。",
                    InvalidOperationException => "MoviePilot 连接已变化，请刷新。",
                    _ => $"排期读取失败（{error.GetType().Name}），保留此前结果。"
                }, InfoBarSeverity.Warning);
                RenderAgenda();
            }
        }
        finally { _operation = null; if (!_closed) SetBusy(false); }
    }
    private void FilterChanged(object sender, SelectionChangedEventArgs e) { if (!_syncing) RenderAgenda(); }
    private void DateSelected(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (_syncing || args.AddedDates.Count == 0) return;
        _selectedDay = DateOnly.FromDateTime(args.AddedDates[0].Date);
        RangeChoice.SelectedIndex = (int)SubscriptionCalendarRange.SelectedDay; RenderAgenda();
    }
    private void RenderAgenda()
    {
        if (_feed is null || Agenda is null || RangeChoice is null || WeekdayChoice is null) return;
        var rows = SubscriptionCalendarQuery.Apply(_feed, (SubscriptionCalendarRange)Math.Max(0, RangeChoice.SelectedIndex), _selectedDay,
            WeekdayChoice.SelectedIndex > 0 ? WeekdayChoice.SelectedIndex : null);
        Agenda.ItemsSource = rows;
        AgendaCount.Text = $"{rows.Count} 项议程 · {_feed.SubscriptionCount} 条订阅 · 读取于 {_readAt!.Value.LocalDateTime:MM-dd HH:mm:ss}"
            + (_stale ? " · 旧快照" : "") + (rows.Count == 0 ? " · 此筛选范围未取得可显示排期" : "");
    }
    private async void EntryClicked(object sender, ItemClickEventArgs e)
    {
        if (_closed || _operation is not null || _dialog is not null || e.ClickedItem is not SubscriptionCalendarEntry entry) return;
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = entry.Summary, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = "来源订阅编号：" + string.Join("、", entry.SubscriptionIds), TextWrapping = TextWrapping.Wrap });
        if (entry.EpisodeGroup.Length > 0) content.Children.Add(new TextBlock { Text = "自定义剧集组：" + entry.EpisodeGroup, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new HyperlinkButton { Content = "查看 TMDB 来源", NavigateUri = new($"https://www.themoviedb.org/{(entry.Catalog.MediaType == CatalogMediaType.Movie ? "movie" : "tv")}/{entry.Catalog.TmdbId}") });
        _dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = entry.Title, Content = content, CloseButtonText = "返回日历" };
        try { await _dialog.ShowAsync(); } finally { _dialog = null; }
    }
    private static DateTimeOffset ToLocalDate(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue));
    private void SetBusy(bool busy)
    {
        RefreshButton.IsEnabled = Calendar.IsEnabled = RangeChoice.IsEnabled = WeekdayChoice.IsEnabled = Agenda.IsEnabled = !busy;
        Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowStatus(string text, InfoBarSeverity severity) { Status.Message = text; Status.Severity = severity; Status.IsOpen = true; }
}
