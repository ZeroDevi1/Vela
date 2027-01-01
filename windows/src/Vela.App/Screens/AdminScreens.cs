using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>写操作前的确认对话框。</summary>
internal static class Confirmation
{
    /// <param name="secondary">第二个确认选项（例如「替换全部」）；null 为只有一个。</param>
    /// <returns>选择了主按钮为 <see cref="ContentDialogResult.Primary"/>，第二个选项为 <see cref="ContentDialogResult.Secondary"/>，取消为 <see cref="ContentDialogResult.None"/>。</returns>
    public static async Task<ContentDialogResult> AskAsync(AppModel app, XamlRoot? root, string title, string? message, string primary, string? secondary = null)
    {
        if (root is null) return ContentDialogResult.None;
        return await new ContentDialog
        {
            XamlRoot = root, RequestedTheme = app.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = title, Content = message, PrimaryButtonText = primary, SecondaryButtonText = secondary ?? "", CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        }.ShowAsync();
    }
}

/// <summary>
/// 服务器管理（管理员账号）：系统信息、扫描全部媒体库、活动日志、活动会话、计划任务。
/// 写操作（执行任务、扫描）需确认；非管理员账号显示说明；私密服务器未解锁时不显示任何内容。
/// </summary>
internal sealed class ServerAdminScreen(string serverId) : FormScreen
{
    private bool? _isAdmin;
    private ServerSystemInfo? _info;
    private IReadOnlyList<ServerSession>? _sessions;
    private string? _sessionsError;
    private IReadOnlyList<ScheduledTask>? _tasks;
    private string? _tasksError;
    /// <summary>最近一次操作的结果（已开始执行 / 失败原因）。</summary>
    private string? _message;
    private bool _loading;

    public override string Title => "服务器管理";

    private MediaServerClient? Client => App.Client(serverId);

    private bool IsLocked => App.Servers.Servers.FirstOrDefault(server => server.Id == serverId) is { IsPrivate: true } && !App.Privacy.IsUnlocked(serverId);

    public override void Appeared()
    {
        if (_isAdmin is null && !_loading) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (IsLocked || Client is not { } client) return;
        _loading = true;
        try
        {
            if (_isAdmin is null)
            {
                try
                {
                    _isAdmin = await client.IsAdministratorAsync();
                }
                catch (ApiException)
                {
                    // 读取用户信息失败按非管理员处理：管理接口本来就会被拒绝。
                    _isAdmin = false;
                }
            }
            if (_isAdmin != true) return;
            var info = client.SystemInfoAsync();
            var sessions = client.ActiveSessionsAsync();
            var tasks = client.ScheduledTasksAsync();
            try
            {
                _info = await info;
            }
            catch (ApiException)
            {
                // 系统信息只用于展示，失败时各项显示「-」。
            }
            (_sessions, _sessionsError) = await Capture(sessions);
            (_tasks, _tasksError) = await Capture(tasks);
            _tasks = _tasks?.OrderBy(task => task.Category ?? "", StringComparer.CurrentCulture).ThenBy(task => task.Name, StringComparer.CurrentCulture).ToList();
        }
        finally
        {
            _loading = false;
            Refresh();
        }

        static async Task<(IReadOnlyList<T>? Value, string? Error)> Capture<T>(Task<IReadOnlyList<T>> task)
        {
            try
            {
                return (await task, null);
            }
            catch (ApiException error)
            {
                return (null, error.Message);
            }
        }
    }

    protected override UIElement Build()
    {
        if (IsLocked) return Page(Message("", "私密服务器已锁定", "解锁后才能查看管理信息。"));
        switch (_isAdmin)
        {
            case null:
                return Page(Loading());
            case false:
                return Page(Message("", "需要管理员账号", "当前账号不是服务器管理员，无法查看管理信息。"));
        }

        var refresh = new Button { Content = "刷新", IsEnabled = !_loading };
        refresh.Click += (_, _) => _ = LoadAsync();
        var scan = new Button { Content = "扫描全部媒体库" };
        scan.Click += async (_, _) =>
        {
            if (await Confirmation.AskAsync(App, XamlRoot, "扫描全部媒体库？", "服务器将重新扫描所有媒体库，媒体较多时会占用较多资源。", "开始扫描") != ContentDialogResult.Primary) return;
            await RunActionAsync(client => client.RefreshLibrariesAsync(), "已开始扫描媒体库", "扫描失败");
        };
        var log = new Button { Content = "活动日志" };
        log.Click += (_, _) => Open(new ActivityLogScreen(serverId));

        var system = Group("系统",
            _message is { } message ? new InfoBar { Severity = InfoBarSeverity.Informational, IsOpen = true, IsClosable = false, Message = message } : null,
            Info("名称", _info?.ServerName ?? "-"),
            Info("版本", _info?.Version ?? "-"),
            Info("系统", _info?.OperatingSystemDisplayName ?? _info?.OperatingSystem ?? "-"),
            _info?.LocalAddress is { } address ? Info("局域网地址", address) : null,
            _info?.HasPendingRestart == true ? Note("有待重启的更新") : null,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { scan, log, refresh } });

        var sessionRows = new List<UIElement?>();
        if (_sessionsError is { } sessionsError) sessionRows.Add(Note(sessionsError));
        else if (_sessions is { Count: 0 }) sessionRows.Add(Note("当前没有活动会话"));
        foreach (var session in _sessions ?? []) sessionRows.Add(SessionRow(session));

        var taskRows = new List<UIElement?>();
        if (_tasksError is { } tasksError) taskRows.Add(Note(tasksError));
        foreach (var task in _tasks ?? []) taskRows.Add(TaskRow(task));

        return Page(system, Group("活动会话", [.. sessionRows]), Group("计划任务", [.. taskRows]));
    }

    private async Task RunActionAsync(Func<MediaServerClient, Task> action, string success, string failure)
    {
        if (Client is not { } client) return;
        try
        {
            await action(client);
            _message = success;
        }
        catch (ApiException error)
        {
            _message = $"{failure}：{error.Message}";
        }
        await LoadAsync();
    }

    private static StackPanel SessionRow(ServerSession session)
    {
        var panel = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
        var device = string.Join(" · ", ((string?[])[session.Client, session.DeviceName]).Where(part => !string.IsNullOrEmpty(part)));
        panel.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(device) ? session.UserName ?? "未知用户" : $"{session.UserName ?? "未知用户"}　{device}", Style = VelaStyles.BodyStrong, TextWrapping = TextWrapping.Wrap });
        if (session.NowPlaying is { } playing)
        {
            var name = string.Join(" · ", ((string?[])[playing.SeriesName, playing.Name]).Where(part => !string.IsNullOrEmpty(part)));
            panel.Children.Add(new TextBlock { Text = $"{(session.PlayState?.IsPaused == true ? "已暂停" : "正在播放")}：{name}", Style = VelaStyles.Body, TextWrapping = TextWrapping.Wrap });
            var parts = new List<string>();
            if (session.PlayState?.PlayMethod is { } method) parts.Add(method switch { "Transcode" => "转码", "DirectStream" => "直接串流", _ => "直接播放" });
            if (session.Transcoding is { } transcoding)
            {
                if (transcoding.IsVideoDirect == true) parts.Add("视频直通");
                else if (transcoding.VideoCodec is { } codec) parts.Add(codec.ToUpperInvariant());
                if (transcoding.Bitrate is { } bitrate) parts.Add($"{bitrate / 1_000_000.0:0.0} Mbps");
            }
            if (session.RemoteEndPoint is { } endpoint) parts.Add(endpoint);
            if (parts.Count > 0) panel.Children.Add(new TextBlock { Text = string.Join(" · ", parts), Style = VelaStyles.CaptionSecondary });
        }
        return panel;
    }

    /// <summary>一个计划任务：点按确认后立即执行；运行中显示进度且不可再次执行。</summary>
    private Button TaskRow(ScheduledTask task)
    {
        var parts = new List<string>();
        if (task.Category is { } category) parts.Add(category);
        if (task.LastResult is { } result)
        {
            if (result.Status is { } status) parts.Add(status == "Completed" ? "上次成功" : $"上次：{status}");
            if (result.EndTime is { } end) parts.Add(end.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }
        var running = task.State == "Running";
        var grid = new Grid { ColumnSpacing = VelaTheme.SpacingM };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new StackPanel
        {
            Children = { new TextBlock { Text = task.Name, Style = VelaStyles.Body }, VelaStyles.SingleLine(string.Join(" · ", parts), VelaStyles.CaptionSecondary) }
        });
        FrameworkElement state = running
            ? new ProgressBar { Value = task.Progress ?? 0, Maximum = 100, Width = 60, VerticalAlignment = VerticalAlignment.Center }
            : new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(state, 1);
        grid.Children.Add(state);
        var button = new Button
        {
            Content = grid, Style = VelaStyles.SubtleButton, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !running
        };
        AutomationProperties.SetName(button, running ? $"{task.Name}，运行中" : $"执行 {task.Name}");
        button.Click += async (_, _) =>
        {
            if (await Confirmation.AskAsync(App, XamlRoot, $"执行「{task.Name}」？", null, "立即执行") != ContentDialogResult.Primary) return;
            await RunActionAsync(client => client.RunScheduledTaskAsync(task.Id), $"已开始执行「{task.Name}」", "执行失败");
        };
        return button;
    }
}

/// <summary>服务器活动日志：时间倒序，滚动接近底部时继续加载。界面只建一次，翻页时追加行以保持滚动位置。</summary>
internal sealed class ActivityLogScreen(string serverId) : Screen
{
    private const int PageSize = 50;
    private const double PrefetchDistance = 600;

    private readonly List<ActivityLogEntry> _entries = [];
    /// <summary>服务器给出的总数；未给出时按本页是否满页推断。null 为尚未加载。</summary>
    private int? _total;
    private bool _loading;
    private string? _error;
    private StackPanel? _list;
    private StackPanel? _footer;
    private ScrollViewer? _scroller;

    public override string Title => "活动日志";

    private bool HasMore => _total is not { } total || _entries.Count < total;

    public override void Appeared()
    {
        if (_total is null && !_loading) _ = LoadMoreAsync();
    }

    private async Task LoadMoreAsync()
    {
        if (_loading || !HasMore || App.Client(serverId) is not { } client) return;
        _loading = true;
        _error = null;
        UpdateFooter();
        try
        {
            var page = await client.ActivityLogAsync(_entries.Count, PageSize);
            var known = _entries.Select(entry => entry.Id).ToHashSet();
            var added = page.Entries.Where(entry => known.Add(entry.Id)).ToList();
            _entries.AddRange(added);
            _total = page.Total ?? (page.Entries.Count == PageSize ? _entries.Count + 1 : _entries.Count);
            foreach (var entry in added) _list?.Children.Add(Row(entry));
        }
        catch (ApiException error)
        {
            _error = error.Message;
        }
        _loading = false;
        UpdateFooter();
        LoadMoreIfNearEnd();
    }

    protected override UIElement Build()
    {
        _list = new StackPanel { Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        foreach (var entry in _entries) _list.Children.Add(Row(entry));
        _footer = new StackPanel { Margin = new Thickness(PageMargin, VelaTheme.SpacingM, PageMargin, VelaTheme.SpacingXL) };
        _scroller = Page(_list, _footer);
        _scroller.ViewChanged += (_, _) => LoadMoreIfNearEnd();
        UpdateFooter();
        return _scroller;
    }

    private void UpdateFooter()
    {
        if (_footer is null) return;
        _footer.Children.Clear();
        if (_loading) _footer.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        else if (_error is { } error)
        {
            var retry = new Button { Content = "重试" };
            retry.Click += (_, _) => _ = LoadMoreAsync();
            _footer.Children.Add(new TextBlock { Text = error, Style = VelaStyles.BodySecondary, TextWrapping = TextWrapping.Wrap });
            _footer.Children.Add(retry);
        }
        else if (_entries.Count == 0 && _total is not null) _footer.Children.Add(new TextBlock { Text = "没有活动记录", Style = VelaStyles.BodySecondary });
    }

    private void LoadMoreIfNearEnd()
    {
        if (_scroller is { } scroller && _error is null && scroller.VerticalOffset >= scroller.ScrollableHeight - PrefetchDistance) _ = LoadMoreAsync();
    }

    private static Grid Row(ActivityLogEntry entry)
    {
        var (glyph, brush) = entry.Level switch
        {
            ActivityLogLevel.Error => ("", "SystemFillColorCriticalBrush"),
            ActivityLogLevel.Warning => ("", "SystemFillColorCautionBrush"),
            _ => ("", "TextFillColorSecondaryBrush")
        };
        var grid = new Grid { ColumnSpacing = VelaTheme.SpacingM };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = (Brush)Application.Current.Resources[brush], VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = entry.Name, Style = VelaStyles.Body, TextWrapping = TextWrapping.Wrap });
        // 时间与详情放在同一行：各占一行时时间离下一条更近，容易被看成下一条的标题。
        var caption = string.Join(" · ", ((string?[])
        [
            entry.Date?.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.InvariantCulture), entry.ShortOverview ?? entry.Overview
        ]).Where(part => !string.IsNullOrEmpty(part)));
        if (caption.Length > 0) text.Children.Add(new TextBlock { Text = caption, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap, MaxLines = 3 });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }
}

/// <summary>
/// 管理员的元数据管理：编辑基本信息、识别、图片、字幕。所有写操作提交到服务器后对所有客户端生效；
/// 有修改时调用 <paramref name="onChange"/>（详情页据此重新加载）。
/// </summary>
/// <param name="source">详情页当前选中的媒体源：字幕管理按它列出与删除外挂字幕。</param>
internal sealed class MetadataManagerScreen(MediaItem item, MediaSourceInfo? source, Action onChange) : Screen
{
    public override string Title => "管理元数据";

    protected override UIElement Build()
    {
        var list = new StackPanel { Spacing = VelaTheme.SpacingXS, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        list.Children.Add(new TextBlock { Text = item.Name, Style = VelaStyles.BodySecondary, Margin = new Thickness(0, 0, 0, VelaTheme.SpacingS) });
        void Add(string glyph, string title, Func<Screen> screen)
        {
            var button = new Button
            {
                Style = VelaStyles.SubtleButton, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(VelaTheme.SpacingM), Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM,
                    Children = { new FontIcon { Glyph = glyph, FontSize = 16 }, new TextBlock { Text = title } }
                }
            };
            AutomationProperties.SetName(button, title);
            button.Click += (_, _) => Open(screen());
            list.Children.Add(button);
        }
        Add("", "编辑元数据", () => new MetadataEditScreen(item, onChange));
        if (MediaServerClient.RemoteSearchType(item.Kind) is not null) Add("", "识别", () => new IdentifyScreen(item, onChange));
        Add("", "图片", () => new ImageManagerScreen(item, onChange));
        if (item.Kind.IsPlayable()) Add("", "字幕", () => new SubtitleManagerScreen(item, source, onChange));
        return Page(list);
    }
}

/// <summary>编辑基本信息；保存时服务器端只替换这些字段（见 <see cref="MediaServerClient.UpdateMetadataAsync"/>）。另可从元数据提供方刷新。</summary>
internal sealed class MetadataEditScreen(MediaItem item, Action onChange) : FormScreen
{
    private EditableMetadata? _metadata;
    private EditableMetadata? _original;
    private bool _loaded;
    private string? _notice;

    public override string Title => "编辑元数据";

    public override void Appeared()
    {
        if (!_loaded) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loaded = true;
        if (App.Client(item.ServerId) is not { } client) return;
        try
        {
            _metadata = _original = await client.EditableMetadataAsync(item.Id);
        }
        catch (ApiException error)
        {
            Error = $"读取失败：{error.Message}";
        }
        Refresh();
    }

    /// <summary>列表字段按内容比较（记录的默认相等只比较列表引用）。</summary>
    private static bool Same(EditableMetadata a, EditableMetadata b) =>
        a.Name == b.Name && a.OriginalTitle == b.OriginalTitle && a.SortName == b.SortName
        && a.Overview == b.Overview && a.ProductionYear == b.ProductionYear && a.PremiereDate == b.PremiereDate
        && a.OfficialRating == b.OfficialRating && a.CommunityRating == b.CommunityRating && a.LockData == b.LockData
        && a.Genres.SequenceEqual(b.Genres) && a.Tags.SequenceEqual(b.Tags) && a.Studios.SequenceEqual(b.Studios);

    /// <summary>不分组的数字格式，按 <paramref name="decimals"/> 位小数取整（年份 0 位，评分 1 位）。</summary>
    internal static Windows.Globalization.NumberFormatting.DecimalFormatter Formatter(int decimals) => new()
    {
        FractionDigits = 0, IsGrouped = false,
        NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder
        {
            Increment = Math.Pow(10, -decimals), RoundingAlgorithm = Windows.Globalization.NumberFormatting.RoundingAlgorithm.RoundHalfUp
        }
    };

    private static IReadOnlyList<string> SplitList(string text) =>
        [.. text.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    protected override UIElement Build()
    {
        if (_metadata is not { } metadata) return Page(Error is { } error ? Message("", "无法编辑", error) : Loading());

        var save = new Button { Content = "保存", Style = VelaStyles.AccentButton };
        void Update() => save.IsEnabled = !Busy && _metadata is { } current && _original is { } original && !Same(current, original);
        void Set(Func<EditableMetadata, EditableMetadata> change)
        {
            if (_metadata is { } current) _metadata = change(current);
        }
        Update();
        save.Click += (_, _) => _ = RunAsync(async () =>
        {
            if (App.Client(item.ServerId) is not { } client || _metadata is not { } current ||
                _original is not { } original || Same(current, original)) return;
            await client.UpdateMetadataAsync(item.Id, current);
            _original = current;
            _notice = "已保存";
            onChange();
        });

        NumberBox Number(string header, double? value, Action<double?> set, int decimals)
        {
            var box = new NumberBox
            {
                Header = header, Value = value ?? double.NaN, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
                NumberFormatter = Formatter(decimals)
            };
            box.ValueChanged += (_, args) =>
            {
                set(double.IsNaN(args.NewValue) ? null : args.NewValue);
                Update();
            };
            return box;
        }

        var overview = new TextBox
        {
            Header = "简介", Text = metadata.Overview, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 320
        };
        overview.TextChanged += (_, _) =>
        {
            Set(current => current with { Overview = overview.Text });
            Update();
        };
        var locked = new ToggleSwitch { Header = "锁定元数据", IsOn = metadata.LockData };
        locked.Toggled += (_, _) =>
        {
            Set(current => current with { LockData = locked.IsOn });
            Update();
        };
        var refresh = new Button { Content = "从元数据提供方刷新…" };
        refresh.Click += async (_, _) =>
        {
            var choice = await Confirmation.AskAsync(App, XamlRoot, "刷新元数据", "「替换全部」会覆盖未锁定的字段与现有图片。", "补充缺失的元数据", "替换全部元数据与图片");
            if (choice == ContentDialogResult.None) return;
            await RunAsync(async () =>
            {
                if (App.Client(item.ServerId) is not { } client) return;
                await client.RefreshMetadataAsync(item.Id, replaceAll: choice == ContentDialogResult.Secondary);
                _notice = "已提交刷新，服务器完成后重新打开详情页即可看到更新";
                onChange();
            });
        };

        return Page(
            Group("基本信息",
                Field("标题", "", metadata.Name, value => Set(current => current with { Name = value }), Update),
                Field("原标题", "", metadata.OriginalTitle, value => Set(current => current with { OriginalTitle = value }), Update),
                Field("排序标题", "", metadata.SortName, value => Set(current => current with { SortName = value }), Update),
                Number("年份", metadata.ProductionYear, value => Set(current => current with { ProductionYear = value is { } year ? (int)year : null }), 0),
                Field("分级", "", metadata.OfficialRating, value => Set(current => current with { OfficialRating = value }), Update),
                Number("评分", metadata.CommunityRating, value => Set(current => current with { CommunityRating = value }), 1),
                overview),
            Group("分类",
                Field("类型", "多个值用逗号分隔", string.Join(", ", metadata.Genres), value => Set(current => current with { Genres = SplitList(value) }), Update),
                Field("标签", "多个值用逗号分隔", string.Join(", ", metadata.Tags), value => Set(current => current with { Tags = SplitList(value) }), Update),
                Field("制片公司", "多个值用逗号分隔", string.Join(", ", metadata.Studios), value => Set(current => current with { Studios = SplitList(value) }), Update),
                locked,
                Note("锁定后服务器刷新元数据时不会覆盖这里的修改。")),
            Group("操作",
                _notice is { } notice ? new InfoBar { Severity = InfoBarSeverity.Success, IsOpen = true, IsClosable = false, Message = notice } : null,
                ErrorText(),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { Submit(save), refresh } }));
    }
}

/// <summary>识别：按名称 / 年份 / 外部 id 搜索元数据提供方的候选，确认后应用，服务器随即按新的外部 id 刷新元数据。</summary>
internal sealed class IdentifyScreen(MediaItem item, Action onChange) : FormScreen
{
    private string _name = item.Name;
    private double? _year = item.ProductionYear;
    private string _tmdbId = item.ProviderIds.GetValueOrDefault("tmdb") ?? "";
    private string _imdbId = item.ProviderIds.GetValueOrDefault("imdb") ?? "";
    private bool _replaceImages = true;
    private IReadOnlyList<RemoteMetadataResult>? _results;

    public override string Title => "识别";

    protected override UIElement Build()
    {
        var search = new Button { Content = "搜索", Style = VelaStyles.AccentButton };
        void Update() => search.IsEnabled = !Busy && (_name.Trim().Length > 0 || _tmdbId.Trim().Length > 0 || _imdbId.Trim().Length > 0);
        Update();
        search.Click += (_, _) => _ = RunAsync(async () =>
        {
            if (App.Client(item.ServerId) is not { } client) return;
            var ids = new Dictionary<string, string>();
            if (_tmdbId.Trim().Length > 0) ids["Tmdb"] = _tmdbId.Trim();
            if (_imdbId.Trim().Length > 0) ids["Imdb"] = _imdbId.Trim();
            _results = await client.RemoteMetadataSearchAsync(item.Id, item.Kind, _name.Trim(), _year is { } year ? (int)year : null, ids);
        });
        var year = new NumberBox
        {
            Header = "年份", Value = _year ?? double.NaN, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            NumberFormatter = MetadataEditScreen.Formatter(0)
        };
        year.ValueChanged += (_, args) => _year = double.IsNaN(args.NewValue) ? null : args.NewValue;
        var replace = new ToggleSwitch { Header = "替换现有图片", IsOn = _replaceImages };
        replace.Toggled += (_, _) => _replaceImages = replace.IsOn;

        var rows = new List<UIElement?>();
        if (_results is { Count: 0 }) rows.Add(Note("没有找到匹配的条目"));
        foreach (var result in _results ?? [])
        {
            var name = string.Join(" · ", ((string?[])[result.Name, result.Year?.ToString(CultureInfo.InvariantCulture)]).Where(part => part is not null));
            rows.Add(ListRows.Row(result.ImageUrl, name, result.ProviderName, () => _ = ApplyAsync(result), caption: result.Overview));
        }
        return Page(
            Group("搜索",
                Field("名称", "", _name, value => _name = value, Update),
                year,
                Field("TMDB ID", "", _tmdbId, value => _tmdbId = value, Update),
                Field("IMDb ID", "", _imdbId, value => _imdbId = value, Update),
                Note("按名称与年份搜索，或填写外部 ID 精确匹配。"),
                replace,
                ErrorText(),
                Submit(search)),
            rows.Count > 0 ? Group("搜索结果", [.. rows]) : null);
    }

    private async Task ApplyAsync(RemoteMetadataResult result)
    {
        var message = $"服务器会按新的外部 ID 重新获取元数据{(_replaceImages ? "并替换图片" : "")}。";
        if (await Confirmation.AskAsync(App, XamlRoot, $"将「{item.Name}」识别为「{result.Name}」？", message, "应用") != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            if (App.Client(item.ServerId) is not { } client) return;
            await client.ApplyRemoteMetadataAsync(item.Id, result, _replaceImages);
            onChange();
            Context.History.Back();
        });
    }
}

/// <summary>图片管理：按类型列出现有图片（支持删除与多图重排），并可从元数据提供方单张或批量下载图片。</summary>
internal sealed class ImageManagerScreen(MediaItem item, Action onChange) : FormScreen
{
    /// <summary>可替换的图片类型（与 macOS / Android 相同）。</summary>
    internal static readonly (string Type, string Title)[] Types =
        [("Primary", "海报"), ("Backdrop", "背景"), ("Screenshot", "剧照"), ("Logo", "标志"), ("Thumb", "缩略图"), ("Banner", "横幅")];

    private IReadOnlyList<ItemImageInfo>? _images;
    private bool _stale = true;
    /// <summary>每次刷新递增，附带到预览 URL 以绕过缓存，保证重排/替换后立即看到新顺序。</summary>
    private long _revision;

    public override string Title => "图片";

    private static bool IsMultiImage(string type) => type is "Backdrop" or "Screenshot";

    public override void Appeared()
    {
        // 从选图页返回时也重新读取。
        if (_stale) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _stale = false;
        if (App.Client(item.ServerId) is not { } client) return;
        try
        {
            _images = await client.ItemImagesAsync(item.Id);
            _revision++;
            Error = null;
        }
        catch (ApiException error)
        {
            Error = $"读取失败：{error.Message}";
        }
        Refresh();
    }

    protected override UIElement Build()
    {
        if (_images is not { } images) return Page(Error is { } error ? Message("", "无法读取图片", error) : Loading());
        var client = App.Client(item.ServerId);
        var showScreenshots = client?.Kind == MediaServerKind.Emby || images.Any(image => image.Type == "Screenshot");
        var availableTypes = Types.Where(entry => entry.Type != "Screenshot" || showScreenshots).ToList();
        var topActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
        var searchAll = new Button { Content = "搜索图片" };
        searchAll.Click += (_, _) =>
        {
            _stale = true;
            Open(new RemoteImagePickerScreen(item, availableTypes, "Primary", onChange, startBatchMode: false));
        };
        var batchEntry = new Button { Content = "批量下载图片", Style = VelaStyles.AccentButton };
        batchEntry.Click += (_, _) =>
        {
            _stale = true;
            Open(new RemoteImagePickerScreen(item, availableTypes, "Primary", onChange, startBatchMode: true));
        };
        topActions.Children.Add(searchAll);
        topActions.Children.Add(batchEntry);

        var groups = new List<UIElement?>
        {
            ErrorText(),
            Group("远程图源", topActions, new TextBlock
            {
                Text = "批量下载支持跨类型勾选海报、背景、标志、缩略图等远程图片并一次性下载到服务器。",
                Style = VelaStyles.CaptionSecondary,
                TextWrapping = TextWrapping.Wrap
            })
        };
        var cacheBust = _revision.ToString();
        foreach (var (type, title) in availableTypes)
        {
            var multi = IsMultiImage(type);
            var current = images
                .Where(image => image.Type == type)
                .OrderBy(image => image.Index ?? int.MaxValue)
                .ToList();
            var groupIndexes = current.Select((img, idx) => img.Index ?? idx).ToList();
            var rows = new List<UIElement?>();
            for (var position = 0; position < current.Count; position++)
            {
                var image = current[position];
                var currentIndex = groupIndexes[position];
                var preview = new RemoteImage("")
                {
                    Source = client?.ImageUrl(item.Id, image, 300, cacheBust),
                    SaveSource = client?.ImageUrl(item.Id, image, 2560, cacheBust),
                    SaveName = $"{item.Name}_{title}",
                    DecodePixelWidth = 300, Width = 120, Height = 70, Stretch = Stretch.Uniform
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
                row.Children.Add(preview);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                if (multi)
                {
                    var orderText = position == 0 && type == "Backdrop" ? $"第 {position + 1} 张 · 首图" : $"第 {position + 1} 张";
                    info.Children.Add(new TextBlock { Text = orderText, Style = VelaStyles.BodyStrong });
                }
                if (image.Width is { } width && image.Height is { } height)
                {
                    info.Children.Add(new TextBlock { Text = $"{width}×{height}", Style = VelaStyles.CaptionSecondary });
                }
                row.Children.Add(info);

                if (multi && current.Count > 1)
                {
                    if (position > 0)
                    {
                        var firstTarget = groupIndexes[0];
                        row.Children.Add(MoveButton("", "设为首图", () => MoveAsync(client, type, currentIndex, firstTarget)));
                        var prevTarget = groupIndexes[position - 1];
                        row.Children.Add(MoveButton("", "上移", () => MoveAsync(client, type, currentIndex, prevTarget)));
                    }
                    if (position + 1 < current.Count)
                    {
                        var nextTarget = groupIndexes[position + 1];
                        row.Children.Add(MoveButton("", "下移", () => MoveAsync(client, type, currentIndex, nextTarget)));
                    }
                }

                var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Style = VelaStyles.IconButton };
                AutomationProperties.SetName(delete, $"删除这张{title}");
                ToolTipService.SetToolTip(delete, "删除");
                delete.Click += async (_, _) =>
                {
                    if (await Confirmation.AskAsync(App, XamlRoot, "删除这张图片？", null, "删除") != ContentDialogResult.Primary) return;
                    await RunAsync(async () =>
                    {
                        if (client is null) return;
                        await client.DeleteImageAsync(item.Id, image.Type, multi ? image.Index : null);
                        onChange();
                        _stale = true;
                        await LoadAsync();
                    });
                };
                row.Children.Add(delete);
                rows.Add(row);
            }
            var label = current.Count == 0 ? $"选择{title}" : multi ? $"搜索 / 批量添加{title}" : $"更换{title}";
            var pick = new Button { Content = label };
            pick.Click += (_, _) =>
            {
                _stale = true;
                Open(new RemoteImagePickerScreen(item, availableTypes, type, onChange));
            };
            rows.Add(pick);
            groups.Add(Group(title, [.. rows]));
        }
        return Page([.. groups]);
    }

    private Button MoveButton(string glyph, string label, Func<Task> action)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = VelaStyles.IconButton };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => _ = action();
        return button;
    }

    private Task MoveAsync(MediaServerClient? client, string type, int fromIndex, int toIndex) =>
        RunAsync(async () =>
        {
            if (client is null || fromIndex == toIndex) return;
            await client.MoveImageAsync(item.Id, type, fromIndex, toIndex);
            onChange();
            _stale = true;
            await LoadAsync();
        });
}

/// <summary>从元数据提供方选择图片；支持自由切换图片类型，并在批量模式下跨类型勾选后一次性下载到服务器。</summary>
internal sealed class RemoteImagePickerScreen(
    MediaItem item,
    IReadOnlyList<(string Type, string Title)> availableTypes,
    string initialType,
    Action onApplied,
    bool startBatchMode = false) : FormScreen
{
    private sealed record BatchTarget(string Type, string Title, RemoteImageInfo Image)
    {
        public string Key => $"{Type}|{Image.Url}";
    }

    private string _type = initialType;
    private IReadOnlyList<RemoteImageInfo>? _images;
    private bool _allLanguages;
    private bool _loading;
    /// <summary>正在应用的图片地址；期间不能再选。</summary>
    private string? _applying;
    private bool _batchMode = startBatchMode;
    private readonly List<BatchTarget> _selectedTargets = [];
    private readonly HashSet<string> _downloadedKeys = [];
    private (int Current, int Total)? _batchProgress;
    private string? _notice;

    private string CurrentTitle => availableTypes.FirstOrDefault(entry => entry.Type == _type).Title ?? _type;
    private static bool IsMultiImage(string type) => type is "Backdrop" or "Screenshot";
    private bool AllowMultiple => IsMultiImage(_type);
    private bool IsMutating => _applying is not null || _batchProgress is not null;
    private CancellationTokenSource? _imageQuery;

    public override string Title => _batchMode ? "批量下载图片" : $"选择{CurrentTitle}";

    public override void Appeared()
    {
        if (_images is null && !_loading) _ = LoadAsync();
    }

    public override void Disappeared()
    {
        _imageQuery?.Cancel();
        _loading = false;
    }

    private async Task LoadAsync()
    {
        if (App.Client(item.ServerId) is not { } client) return;
        _imageQuery?.Cancel();
        using var query = _imageQuery = new CancellationTokenSource();
        _loading = true;
        _images = null;
        Error = null;
        _notice = null;
        Refresh();
        try
        {
            var images = await client.RemoteImagesAsync(item.Id, _type, _allLanguages, query.Token);
            if (!query.IsCancellationRequested) _images = images;
        }
        catch (OperationCanceledException) when (query.IsCancellationRequested) { }
        catch (ApiException error)
        {
            if (!query.IsCancellationRequested) Error = error.Message;
        }
        finally
        {
            if (ReferenceEquals(_imageQuery, query))
            {
                _imageQuery = null;
                _loading = false;
                if (!query.IsCancellationRequested) Refresh();
            }
        }
    }

    protected override UIElement Build()
    {
        var typePicker = new ComboBox
        {
            Header = "图片类型",
            MinWidth = 140,
            IsEnabled = !_loading && !IsMutating,
            ItemsSource = availableTypes.Select(entry => entry.Title).ToList(),
            SelectedIndex = Math.Max(0, availableTypes.ToList().FindIndex(entry => entry.Type == _type))
        };
        typePicker.SelectionChanged += (_, _) =>
        {
            if (typePicker.SelectedIndex < 0 || typePicker.SelectedIndex >= availableTypes.Count) return;
            var next = availableTypes[typePicker.SelectedIndex].Type;
            if (next == _type) return;
            _type = next;
            _ = LoadAsync();
        };

        var languages = new ToggleSwitch { Header = "显示全部语言", IsOn = _allLanguages, IsEnabled = !_loading && !IsMutating };
        languages.Toggled += (_, _) =>
        {
            _allLanguages = languages.IsOn;
            _ = LoadAsync();
        };

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM };
        controls.Children.Add(typePicker);
        controls.Children.Add(languages);

        var batchToggle = new Button
        {
            Content = _batchMode ? "取消选择" : "批量选择",
            IsEnabled = !IsMutating,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        batchToggle.Click += (_, _) =>
        {
            _batchMode = !_batchMode;
            if (!_batchMode) _selectedTargets.Clear();
            Refresh();
        };
        controls.Children.Add(batchToggle);

        if (_batchMode || _selectedTargets.Count > 0)
        {
            if (AllowMultiple && _images is { Count: > 0 } loadedImages)
            {
                var selectAll = new Button
                {
                    Content = "全选",
                    IsEnabled = !IsMutating,
                    VerticalAlignment = VerticalAlignment.Bottom
                };
                selectAll.Click += (_, _) =>
                {
                    var currentTitle = CurrentTitle;
                    var candidates = loadedImages.Where(img => !_downloadedKeys.Contains($"{_type}|{img.Url}")).ToList();
                    var pool = candidates.Count > 0 ? candidates : loadedImages.ToList();
                    foreach (var img in pool)
                    {
                        var key = $"{_type}|{img.Url}";
                        if (_selectedTargets.All(t => t.Key != key)) _selectedTargets.Add(new BatchTarget(_type, currentTitle, img));
                    }
                    Refresh();
                };
                controls.Children.Add(selectAll);
            }

            if (_selectedTargets.Count > 0)
            {
                var clearBtn = new Button
                {
                    Content = "清空",
                    IsEnabled = !IsMutating,
                    VerticalAlignment = VerticalAlignment.Bottom
                };
                clearBtn.Click += (_, _) =>
                {
                    _selectedTargets.Clear();
                    Refresh();
                };
                controls.Children.Add(clearBtn);
            }

            var selectedCount = _selectedTargets.Count;
            var batchDownload = new Button
            {
                Content = _batchProgress is { } progress
                    ? $"正在下载 {progress.Current} / {progress.Total}…"
                    : $"批量下载 ({selectedCount})",
                Style = VelaStyles.AccentButton,
                IsEnabled = !IsMutating && selectedCount > 0,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            batchDownload.Click += (_, _) => _ = BatchApplyAsync();
            controls.Children.Add(batchDownload);
        }

        UIElement? singleHint = _batchMode && !AllowMultiple
            ? new TextBlock
            {
                Text = $"单图类型（{CurrentTitle}）每种最多选 1 张；可切换其他类型继续勾选后统一批量下载。",
                Style = VelaStyles.CaptionSecondary,
                TextWrapping = TextWrapping.Wrap
            }
            : null;

        UIElement? noticeBar = _notice is { } notice
            ? new InfoBar { Severity = InfoBarSeverity.Success, IsOpen = true, IsClosable = false, Message = notice }
            : null;

        UIElement content;
        if (_images is not { } images) content = Error is { } error ? Message("", "加载失败", error) : Loading();
        else if (images.Count == 0) content = Message("", "没有可用的图片");
        else
        {
            var title = CurrentTitle;
            var poster = _type == "Primary";
            var width = poster ? 120.0 : 200;
            var sameTypeSelections = _selectedTargets.Where(target => target.Type == _type).ToList();
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = width + VelaTheme.SpacingM, ItemHeight = (poster ? width * 1.5 : width * 9 / 16) + 40 };
            foreach (var image in images)
            {
                var key = $"{_type}|{image.Url}";
                var picture = new RemoteImage("")
                {
                    Source = Uri.TryCreate(image.ThumbnailUrl ?? image.Url, UriKind.Absolute, out var url) ? url : null,
                    SaveSource = Uri.TryCreate(image.Url, UriKind.Absolute, out var fullUrl) ? fullUrl : null,
                    SaveName = $"{item.Name}_{title}",
                    DecodePixelWidth = (int)width * 2,
                    Width = width, Height = poster ? width * 1.5 : width * 9 / 16, CornerRadius = new CornerRadius(VelaTheme.ControlRadius)
                };
                var selectedIdx = _batchMode ? sameTypeSelections.FindIndex(target => target.Key == key) : -1;
                var isSelected = selectedIdx >= 0;
                var isDownloaded = _downloadedKeys.Contains(key);

                var thumbFrame = new Grid { Width = width, Height = poster ? width * 1.5 : width * 9 / 16 };
                thumbFrame.Children.Add(picture);
                if (isSelected || isDownloaded)
                {
                    thumbFrame.Children.Add(new Border
                    {
                        BorderThickness = new Thickness(2),
                        CornerRadius = new CornerRadius(VelaTheme.ControlRadius),
                        BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                        IsHitTestVisible = false
                    });
                }
                if (_batchMode)
                {
                    UIElement? badgeChild = null;
                    if (isSelected)
                    {
                        badgeChild = AllowMultiple
                            ? new TextBlock
                            {
                                Text = (selectedIdx + 1).ToString(),
                                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                                FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                            }
                            : new FontIcon { Glyph = "", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
                    }
                    var badge = new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(6),
                        Background = isSelected
                            ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                            : new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0x00, 0x00, 0x00)),
                        BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
                        BorderThickness = new Thickness(isSelected ? 0 : 1.5),
                        Child = badgeChild
                    };
                    thumbFrame.Children.Add(badge);
                }
                if (isDownloaded)
                {
                    thumbFrame.Children.Add(new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(6),
                        Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                        Child = new FontIcon { Glyph = "", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }
                    });
                }

                var caption = string.Join(" · ", ((string?[])[image.ProviderName, image.Language, image.Width is { } pixels ? $"{pixels}px" : null]).Where(part => part is not null));
                var button = new Button
                {
                    Style = VelaStyles.SubtleButton, Padding = new Thickness(0), IsEnabled = !IsMutating,
                    Content = new StackPanel { Spacing = 4, Children = { thumbFrame, VelaStyles.SingleLine(caption, VelaStyles.CaptionSecondary) } }
                };
                AutomationProperties.SetName(button, _batchMode ? $"选择这张{title}：{caption}" : $"使用这张{title}：{caption}");
                button.Click += (_, _) =>
                {
                    if (_batchMode)
                    {
                        var existing = _selectedTargets.FindIndex(target => target.Key == key);
                        if (existing >= 0)
                        {
                            _selectedTargets.RemoveAt(existing);
                        }
                        else
                        {
                            if (!AllowMultiple) _selectedTargets.RemoveAll(target => target.Type == _type);
                            _selectedTargets.Add(new BatchTarget(_type, title, image));
                        }
                        Refresh();
                    }
                    else
                    {
                        _ = ApplyAsync(image);
                    }
                };
                grid.Children.Add(button);
            }
            content = grid;
        }
        return Page(Group(CurrentTitle, double.PositiveInfinity, controls, singleHint, noticeBar, ErrorText(), IsMutating ? new ProgressRing { IsActive = true, Width = 20, Height = 20 } : null, content));
    }

    private async Task ApplyAsync(RemoteImageInfo image)
    {
        if (IsMutating || App.Client(item.ServerId) is not { } client) return;
        var currentType = _type;
        var currentTitle = CurrentTitle;
        var multi = AllowMultiple;
        _applying = image.Url;
        Error = null;
        _notice = null;
        Refresh();
        try
        {
            await client.DownloadRemoteImageAsync(item.Id, currentType, image);
            onApplied();
            _downloadedKeys.Add($"{currentType}|{image.Url}");
            if (multi)
            {
                _notice = $"已添加一张{currentTitle}，可继续选择或返回调整顺序。";
            }
            else
            {
                Context.History.Back();
                return;
            }
        }
        catch (ApiException error)
        {
            Error = $"设置失败：{error.Message}";
        }
        _applying = null;
        Refresh();
    }

    private async Task BatchApplyAsync()
    {
        if (IsMutating || _selectedTargets.Count == 0 || App.Client(item.ServerId) is not { } client) return;
        var targets = _selectedTargets.ToList();

        Error = null;
        _notice = null;
        _batchProgress = (1, targets.Count);
        Refresh();

        var succeeded = 0;
        var failed = 0;
        string? lastError = null;
        for (var i = 0; i < targets.Count; i++)
        {
            _batchProgress = (i + 1, targets.Count);
            Refresh();
            var target = targets[i];
            try
            {
                await client.DownloadRemoteImageAsync(item.Id, target.Type, target.Image);
                succeeded++;
                _downloadedKeys.Add(target.Key);
                _selectedTargets.RemoveAll(entry => entry.Key == target.Key);
            }
            catch (ApiException error)
            {
                failed++;
                lastError = error.Message;
            }
        }

        _batchProgress = null;
        if (succeeded > 0) onApplied();
        if (succeeded > 0 && failed == 0)
        {
            _notice = $"已批量下载 {succeeded} 张图片，可继续选择或返回查看效果。";
        }
        else if (succeeded > 0 && failed > 0)
        {
            _notice = $"已下载 {succeeded} 张图片，{failed} 张失败（仍保留选中以便重试）。";
            if (lastError is not null) Error = $"部分下载失败：{lastError}";
        }
        else if (lastError is not null)
        {
            Error = $"批量下载失败：{lastError}";
        }
        Refresh();
    }
}

/// <summary>字幕管理：删除外挂字幕（内嵌字幕属于视频文件，不能删除）；在线搜索并让服务器下载字幕。</summary>
internal sealed class SubtitleManagerScreen(MediaItem item, MediaSourceInfo? source, Action onChange) : FormScreen
{
    /// <summary>常用字幕语言（ISO 639-2，与服务器字幕插件一致）。</summary>
    private static readonly (string Code, string Title)[] Languages =
        [("chi", "中文"), ("eng", "英语"), ("jpn", "日语"), ("kor", "韩语"), ("fre", "法语"), ("ger", "德语"), ("spa", "西班牙语")];

    private int _language;
    private IReadOnlyList<RemoteSubtitle>? _results;
    /// <summary>本页删除过的字幕（服务器刷新前媒体源里仍列着它们）。</summary>
    private readonly HashSet<int> _deleted = [];
    private string? _notice;
    private string? _downloading;

    public override string Title => "字幕";

    protected override UIElement Build()
    {
        var external = (source?.SubtitleStreams ?? []).Where(stream => stream.IsExternal == true && !_deleted.Contains(stream.Index)).ToList();
        var existing = new List<UIElement?>();
        if (external.Count == 0) existing.Add(Note("没有外挂字幕"));
        foreach (var stream in external)
        {
            var name = stream.DisplayTitle ?? stream.Title ?? $"字幕 {stream.Index}";
            var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Style = VelaStyles.IconButton };
            AutomationProperties.SetName(delete, $"删除字幕 {name}");
            delete.Click += async (_, _) =>
            {
                if (await Confirmation.AskAsync(App, XamlRoot, $"删除字幕「{name}」？", "将删除服务器上的字幕文件。", "删除") != ContentDialogResult.Primary) return;
                await RunAsync(async () =>
                {
                    if (App.Client(item.ServerId) is not { } client) return;
                    await client.DeleteSubtitleAsync(item.Id, source?.Id, stream.Index);
                    _deleted.Add(stream.Index);
                    _notice = "已删除字幕";
                    onChange();
                });
            };
            existing.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }, delete } });
        }
        existing.Add(Note("内嵌字幕属于视频文件，不能在这里删除。"));

        var language = new ComboBox { Header = "语言", ItemsSource = Languages.Select(option => option.Title).ToList(), SelectedIndex = _language, MinWidth = 160 };
        language.SelectionChanged += (_, _) => _language = Math.Max(0, language.SelectedIndex);
        var search = new Button { Content = "搜索", Style = VelaStyles.AccentButton, IsEnabled = !Busy };
        search.Click += (_, _) => _ = RunAsync(async () =>
        {
            if (App.Client(item.ServerId) is not { } client) return;
            _results = null;
            _results = await client.SearchRemoteSubtitlesAsync(item.Id, source?.Id, Languages[_language].Code);
        });
        var online = new List<UIElement?> { language, Submit(search) };
        if (_results is { Count: 0 }) online.Add(Note("没有找到字幕"));
        foreach (var subtitle in _results ?? [])
        {
            var details = string.Join(" · ", ((string?[])
            [
                subtitle.ProviderName, subtitle.Format, subtitle.IsHashMatch == true ? "哈希匹配" : null, subtitle.DownloadCount is { } count ? $"{count} 次下载" : null
            ]).Where(part => !string.IsNullOrEmpty(part)));
            var row = new Button
            {
                Style = VelaStyles.SubtleButton, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                IsEnabled = _downloading is null,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = subtitle.Name ?? subtitle.Id, TextWrapping = TextWrapping.Wrap, MaxLines = 2 },
                        new TextBlock { Text = _downloading == subtitle.Id ? "正在下载…" : details, Style = VelaStyles.CaptionSecondary }
                    }
                }
            };
            row.Click += (_, _) => _ = DownloadAsync(subtitle);
            online.Add(row);
        }

        return Page(
            _notice is { } notice ? Group("结果", new InfoBar { Severity = InfoBarSeverity.Informational, IsOpen = true, IsClosable = false, Message = notice }) : null,
            Group("外挂字幕", [.. existing]),
            Group("在线搜索", [ErrorText(), .. online]));
    }

    private async Task DownloadAsync(RemoteSubtitle subtitle)
    {
        _downloading = subtitle.Id;
        await RunAsync(async () =>
        {
            try
            {
                if (App.Client(item.ServerId) is not { } client) return;
                await client.DownloadRemoteSubtitleAsync(item.Id, subtitle.Id);
                _notice = $"已下载「{subtitle.Name ?? subtitle.Id}」，服务器刷新后出现在字幕列表中";
                onChange();
            }
            finally
            {
                _downloading = null;
            }
        });
    }
}
