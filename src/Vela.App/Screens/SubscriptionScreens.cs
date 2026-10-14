using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>订阅页与「我的请求」共用的列表行：小海报 + 标题 + 副标题，可选右侧附件；有打开动作时整行可点。</summary>
internal static class ListRows
{
    public static UIElement Row(Uri? poster, string title, string? subtitle, Action? open, UIElement? accessory = null, string? caption = null, UIElement? extra = null)
    {
        var image = new RemoteImage("") { Source = poster, DecodePixelWidth = 96, Width = 48, Height = 72, CornerRadius = new CornerRadius(VelaTheme.ControlRadius) };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = VelaStyles.BodyStrong, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        if (!string.IsNullOrEmpty(subtitle)) text.Children.Add(VelaStyles.SingleLine(subtitle, VelaStyles.BodySecondary));
        if (!string.IsNullOrEmpty(caption)) text.Children.Add(VelaStyles.SingleLine(caption, VelaStyles.CaptionSecondary));
        if (extra is not null) text.Children.Add(extra);
        var grid = new Grid { ColumnSpacing = VelaTheme.SpacingM };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        grid.Children.Add(image);
        grid.Children.Add(text);
        if (accessory is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(element, 2);
            grid.Children.Add(element);
        }
        if (open is null) return new Border { Child = grid, Padding = new Thickness(VelaTheme.SpacingS) };
        var button = new Button
        {
            Content = grid, Style = VelaStyles.SubtleButton, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(VelaTheme.SpacingS)
        };
        AutomationProperties.SetName(button, subtitle is null ? title : $"{title}，{subtitle}");
        button.Click += (_, _) => open();
        return button;
    }

    /// <summary>状态胶囊（订阅状态、请求状态）。</summary>
    public static Border Chip(string text) => new()
    {
        Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorTertiaryBrush"],
        CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3),
        Child = new TextBlock { Text = text, Style = VelaStyles.Caption, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"] }
    };
}

/// <summary>
/// 订阅：日历（MoviePilot 订阅的播出 / 上映，或 Bangumi 公开放送）+ 我的订阅（MoviePilot，已连接时才有）。
/// 订阅列表每次从 MoviePilot 读取；连接状态变化时重新加载。
/// </summary>
internal sealed class SubscriptionsScreen : Screen
{
    private enum Mode { Calendar, Mine }

    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");

    private Mode _mode = Mode.Calendar;
    private CalendarFeed? _feed;
    private string? _feedError;
    private bool _feedLoading;
    private IReadOnlyList<SubscriptionRecord>? _records;
    private string? _recordsError;
    private bool _recordsLoading;
    /// <summary>取消订阅失败的原因；成功或重新加载后清除。</summary>
    private string? _actionError;
    /// <summary>已加载内容所对应的连接状态；变化后清空重载。</summary>
    private bool _loadedConnected;

    public override string Title => "订阅";

    private SubscriptionService Service => App.Subscriptions;

    /// <summary>未连接时只有日历。</summary>
    private Mode EffectiveMode => Service.IsConnected ? _mode : Mode.Calendar;

    public override void Appeared()
    {
        Service.PropertyChanged += OnServiceChanged;
        LoadIfNeeded();
    }

    public override void Disappeared() => Service.PropertyChanged -= OnServiceChanged;

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SubscriptionService.IsConnected) or nameof(SubscriptionService.AllowsRemoval)) LoadIfNeeded();
    }

    private void LoadIfNeeded()
    {
        if (_loadedConnected != Service.IsConnected)
        {
            _loadedConnected = Service.IsConnected;
            _feed = null;
            _records = null;
        }
        Refresh();
        if (EffectiveMode == Mode.Calendar && _feed is null && !_feedLoading) _ = LoadCalendarAsync();
        if (EffectiveMode == Mode.Mine && _records is null && !_recordsLoading) _ = LoadRecordsAsync();
    }

    private async Task LoadCalendarAsync()
    {
        _feedLoading = true;
        _feedError = null;
        Refresh();
        try
        {
            _feed = await Service.CalendarAsync();
        }
        catch (ApiException error)
        {
            _feedError = error.Message;
        }
        _feedLoading = false;
        Refresh();
    }

    private async Task LoadRecordsAsync()
    {
        _recordsLoading = true;
        _recordsError = null;
        Refresh();
        try
        {
            _records = await Service.SubscriptionsAsync();
            _actionError = null;
        }
        catch (Exception error) when (error is MoviePilotException or ApiException)
        {
            _recordsError = error.Message;
        }
        _recordsLoading = false;
        Refresh();
    }

    protected override UIElement Build()
    {
        var content = new StackPanel { Spacing = VelaTheme.SpacingS, Padding = new Thickness(PageMargin, VelaTheme.SpacingS, PageMargin, VelaTheme.SpacingXL) };
        foreach (var element in EffectiveMode == Mode.Calendar ? CalendarContent() : MineContent()) content.Children.Add(element);
        var scroller = new ScrollViewer { Content = content };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroller, 1);
        root.Children.Add(Toolbar());
        root.Children.Add(scroller);
        return root;
    }

    private Grid Toolbar()
    {
        var grid = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (Service.IsConnected)
        {
            // SelectorBar 的项自带 12 的左内边距，向左收回与页面边距对齐（同首页）。
            var bar = new SelectorBar { Margin = new Thickness(-12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (var (mode, title) in ((Mode, string)[])[(Mode.Calendar, "日历"), (Mode.Mine, "我的订阅")])
            {
                bar.Items.Add(new SelectorBarItem { Text = title, Tag = mode, IsSelected = mode == _mode });
            }
            bar.SelectionChanged += (sender, args) =>
            {
                if (sender.SelectedItem?.Tag is not Mode mode || mode == _mode) return;
                _mode = mode;
                LoadIfNeeded();
            };
            grid.Children.Add(bar);
        }
        else
        {
            grid.Children.Add(new TextBlock { Text = "日历", Style = VelaStyles.Subtitle, VerticalAlignment = VerticalAlignment.Center });
        }

        var connection = new AppBarButton
        {
            Icon = new FontIcon { Glyph = "" }, Label = Service.IsConnected ? "MoviePilot" : "连接 MoviePilot"
        };
        connection.Click += (_, _) => Open(new MoviePilotSettingsScreen());
        var refresh = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = "刷新", IsEnabled = !_feedLoading && !_recordsLoading };
        refresh.Click += (_, _) => _ = EffectiveMode == Mode.Calendar ? LoadCalendarAsync() : LoadRecordsAsync();
        var commands = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = null, PrimaryCommands = { connection, refresh }
        };
        Grid.SetColumn(commands, 1);
        grid.Children.Add(commands);
        return grid;
    }

    // 日历

    private IEnumerable<UIElement> CalendarContent()
    {
        if (_feed is not { } feed)
        {
            yield return _feedError is { } error ? Failure(error, () => _ = LoadCalendarAsync()) : Loading();
            yield break;
        }
        if (feed.Warning is { } warning) yield return new InfoBar { Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false, Message = warning };
        if (feed.Entries.Count == 0) yield return Message("", "近期没有播出");
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var group in feed.Entries.GroupBy(entry => entry.Date).OrderBy(group => group.Key))
        {
            var heading = new TextBlock { Text = DayTitle(group.Key, today), Style = VelaStyles.Subtitle, Margin = new Thickness(0, VelaTheme.SpacingM, 0, 0) };
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            yield return heading;
            foreach (var entry in group)
            {
                var subtitle = entry.EpisodeLabel ?? (entry.OriginalTitle is { } original && original != entry.Title ? original : null);
                yield return ListRows.Row(entry.PosterUrl, entry.Title, subtitle, OpenAction(entry));
            }
        }
        yield return new TextBlock
        {
            Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, VelaTheme.SpacingL, 0, 0),
            Text = feed.Source == "Bangumi"
                ? "数据来自 Bangumi 公开放送表（本周每日放送，不含集数）。连接 MoviePilot 后显示你的订阅。"
                : $"数据来自 MoviePilot 订阅，显示过去 {CalendarRules.PastDays} 天至未来 {CalendarRules.FutureDays} 天。"
        };
    }

    /// <summary>有 TMDB 身份的进入目录详情；Bangumi 条目交系统浏览器打开条目页；都没有时不可点。</summary>
    private Action? OpenAction(CalendarEntry entry)
    {
        if (entry.Catalog is { } catalog) return () => Open(new CatalogDetailScreen(catalog));
        if (entry.SourceUrl is { } url) return () => _ = Windows.System.Launcher.LaunchUriAsync(url);
        return null;
    }

    /// <summary>「今天 · 星期三」「10月20日 星期二」。</summary>
    private static string DayTitle(DateOnly date, DateOnly today)
    {
        var weekday = date.ToString("dddd", Chinese);
        var offset = date.DayNumber - today.DayNumber;
        return offset switch
        {
            0 => $"今天 · {weekday}",
            1 => $"明天 · {weekday}",
            -1 => $"昨天 · {weekday}",
            _ => date.ToString("M月d日 dddd", Chinese)
        };
    }

    // 我的订阅

    private IEnumerable<UIElement> MineContent()
    {
        if (_records is not { } records)
        {
            yield return _recordsError is { } error ? Failure(error, () => _ = LoadRecordsAsync()) : Loading();
            yield break;
        }
        if (_actionError is { } action) yield return new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = true, IsClosable = false, Message = action };
        if (records.Count == 0) yield return Message("", "还没有订阅", "在发现页的作品详情中点「订阅」添加。");
        foreach (var record in records)
        {
            var accessory = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
            if (record.StateText.Length > 0) accessory.Children.Add(ListRows.Chip(record.StateText));
            if (Service.AllowsRemoval)
            {
                var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Style = VelaStyles.IconButton };
                var name = $"取消订阅「{record.Name}」";
                AutomationProperties.SetName(remove, name);
                ToolTipService.SetToolTip(remove, name);
                remove.Click += (_, _) => _ = ConfirmRemoveAsync(record);
                accessory.Children.Add(remove);
            }
            var catalog = record.CatalogTitle;
            yield return ListRows.Row(record.PosterUrl, record.Name, Detail(record), catalog is null ? null : () => Open(new CatalogDetailScreen(catalog)), accessory);
        }
    }

    private static string Detail(SubscriptionRecord record)
    {
        var parts = new List<string> { record.MediaType == CatalogMediaType.Movie ? "电影" : "剧集" };
        if (record.Season is { } season) parts.Add($"第 {season} 季");
        if (record.Year is { } year) parts.Add(year);
        if (record.TotalEpisodes is { } total)
        {
            var lack = record.LackEpisodes ?? 0;
            parts.Add(lack > 0 ? $"缺 {lack} / {total} 集" : $"共 {total} 集");
        }
        return string.Join(" · ", parts);
    }

    private async Task ConfirmRemoveAsync(SubscriptionRecord record)
    {
        if (XamlRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = App.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = $"取消订阅「{record.Name}」？", Content = "将同时删除 MoviePilot 上的这条订阅。",
            PrimaryButtonText = "取消订阅", CloseButtonText = "保留", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await Service.RemoveAsync(record);
            _actionError = null;
            await LoadRecordsAsync();
        }
        catch (Exception error) when (error is MoviePilotException or ApiException)
        {
            _actionError = error.Message;
            Refresh();
        }
    }
}

/// <summary>当前用户在 Seerr 上的请求（新的在前），标题与海报经 TMDB 补全（未配置 TMDB 时只显示 id）。点按进入目录详情。</summary>
internal sealed class SeerrRequestsScreen : Screen
{
    private IReadOnlyList<(SeerrRequest Request, CatalogTitle? Title)>? _requests;
    private string? _error;
    private bool _loading;

    public override string Title => "我的请求";

    public override void Appeared()
    {
        if (_requests is null && !_loading) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (App.Seerr.Client(App.Servers.ActiveServer?.Id) is not { } client)
        {
            _error = "当前服务器未连接 Seerr";
            Refresh();
            return;
        }
        var tmdb = App.Catalog.Client;
        _loading = true;
        _error = null;
        Refresh();
        try
        {
            var user = await client.CurrentUserAsync();
            var list = await client.MyRequestsAsync(user.Id);
            var titles = await Task.WhenAll(list.Select(async request =>
            {
                if (tmdb is null || request.TmdbId is not { } id || request.MediaType is not { } type) return null;
                try
                {
                    return await tmdb.TitleAsync(type, id);
                }
                catch (Exception error) when (CatalogCards.IsRequestError(error))
                {
                    return null;
                }
            }));
            _requests = [.. list.Zip(titles)];
        }
        catch (Exception error) when (error is SeerrException or ApiException)
        {
            _error = error.Message;
        }
        _loading = false;
        Refresh();
    }

    protected override UIElement Build()
    {
        if (_requests is not { } requests) return Page(_error is { } error ? Failure(error, () => _ = LoadAsync()) : Loading());
        var list = new StackPanel { Spacing = VelaTheme.SpacingXS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        if (requests.Count == 0) list.Children.Add(Message("", "还没有请求"));
        foreach (var (request, title) in requests)
        {
            var name = title?.Title ?? $"TMDB {request.TmdbId?.ToString() ?? "-"}";
            var status = $"{request.RequestStatusTitle} · {request.MediaStatus.Title()}";
            var date = request.CreatedAt?.ToLocalTime().ToString("yyyy-MM-dd");
            list.Children.Add(ListRows.Row(
                CatalogImage.Url(title?.PosterPath, CatalogImageSize.Poster), name, status, title is null ? null : () => Open(new CatalogDetailScreen(title)), caption: date));
        }
        return Page(list);
    }
}
