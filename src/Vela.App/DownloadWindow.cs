using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

/// <summary>离线可读的任务窗口；关闭窗口不停止后台任务，主应用退出负责等待清理。</summary>
public sealed class DownloadWindow : Window
{
    private readonly DownloadQueue _queue;
    private readonly Grid _root;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly InfoBar _status = new() { IsClosable = true };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<Guid, ListViewItem> _rows = [];
    private bool _refreshing, _closed, _busy, _closingWindow;
    private readonly Dictionary<Guid, OfflinePlayerWindow> _players = [];
    private UiText? _text;
    private readonly List<Action> _languageUpdates = [];
    private Action? _statusLanguageUpdate;

    private string Text(string key, string initial) => _text is null ? initial : _text.Text(key);
    private string Format(string key, string initial, params object[] arguments) => _text is null
        ? string.Format(System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), initial, arguments) : _text.Format(key, arguments);

    /// <summary>原位更新已有窗口和任务行；不改变选择、并发设置或后台队列。null 表示资源尚未加载，保留中文初始文字。</summary>
    public void ApplyLanguage(UiText? text)
    {
        if (_closed) return;
        _text = text;
        foreach (var update in _languageUpdates) update();
        foreach (var row in _rows.Values)
            if (row.Tag is DownloadTask task) RenderRow(row, task);
        _statusLanguageUpdate?.Invoke();
    }

    private void RegisterLanguage(Action update) { _languageUpdates.Add(update); update(); }

    public DownloadWindow(ElementTheme theme, DownloadQueue queue, UiText? text = null)
    {
        _queue = queue; _text = text;
        RegisterLanguage(() => Title = Text("DownloadsWindowTitle", "下载 · Vela"));
        _root = new Grid { RequestedTheme = theme, Padding = new Thickness(24), RowSpacing = 12,
            Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] };
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new());
        var heading = new StackPanel { Spacing = 8 };
        var title = new TextBlock { FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        RegisterLanguage(() => { title.Text = Text("NavDownloads", "下载"); hint.Text = Text("DownloadsWindowHint", "关闭此窗口仍继续下载；退出 Vela 保存任务，下次启动恢复。取消或删除仅清理本地下载。"); });
        heading.Children.Add(title); heading.Children.Add(hint);
        _root.Children.Add(heading);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        AddAction(actions, "DownloadsPause", "暂停", async task => await queue.StopAsync(task.Id, false));
        AddAction(actions, "DownloadsResume", "继续 / 重试", async task => await queue.ResumeAsync(task.Id));
        AddAction(actions, "DownloadsDelete", "取消 / 删除本地", DeleteAsync);
        AddAction(actions, "DownloadsRestart", "重新开始", RestartAsync);
        AddAction(actions, "DownloadOfflinePlay", "离线播放", task =>
        {
            PlayOffline(task);
            return Task.CompletedTask;
        });
        var concurrency = new ComboBox { Width = 160 };
        foreach (var count in Enumerable.Range(1, 10))
        {
            var option = new ComboBoxItem();
            RegisterLanguage(() => option.Content = Format("DownloadsConcurrencyCount", "并发 {0}", count));
            concurrency.Items.Add(option);
        }
        RegisterLanguage(() => concurrency.PlaceholderText = Text("DownloadsConcurrency", "并发"));
        concurrency.SelectedIndex = queue.Concurrency - 1;
        var savingConcurrency = false;
        concurrency.SelectionChanged += async (_, _) =>
        {
            if (savingConcurrency || concurrency.SelectedIndex < 0) return;
            savingConcurrency = true;
            concurrency.IsEnabled = false;
            try { await queue.SetConcurrencyAsync(concurrency.SelectedIndex + 1); }
            catch
            {
                concurrency.SelectedIndex = queue.Concurrency - 1;
                Fail("DownloadsConcurrencyFailed", "保存并发设置失败，请检查任务存储。已恢复当前生效设置。");
            }
            finally { savingConcurrency = false; concurrency.IsEnabled = true; }
        };
        actions.Children.Add(concurrency);
        var storage = new Button { Content = Text("DownloadsStorage", "保存位置") };
        RegisterLanguage(() => storage.Content = Text("DownloadsStorage", "保存位置"));
        storage.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var choice = new ComboBox { ItemsSource = new[] { Text("DownloadsAppStorage", "应用存储"), Text("DownloadsCustomStorage", "自选目录") }, SelectedIndex = queue.UsesAppStorage ? 0 : 1 };
                var content = new StackPanel { Spacing = 12 };
                content.Children.Add(choice);
                content.Children.Add(new TextBlock { Text = Format("DownloadsStorageHint", "当前：{0}\n仅影响新任务，已有文件不会移动。", queue.DownloadDirectory), TextWrapping = TextWrapping.Wrap });
                var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.ActualTheme, Title = Text("DownloadsStorageTitle", "下载保存位置"), Content = content,
                    PrimaryButtonText = Text("DownloadsConfirm", "确定"), CloseButtonText = Text("Cancel", "取消") };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                if (choice.SelectedIndex == 0) await queue.SetDirectoryAsync(null);
                else
                {
                    var picker = new Windows.Storage.Pickers.FolderPicker(); picker.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                    var folder = await picker.PickSingleFolderAsync();
                    if (folder is not null) await queue.SetDirectoryAsync(folder.Path);
                }
            }
            catch { Fail("DownloadsStorageFailed", "保存下载目录失败，原设置保留。"); }
            finally { _busy = false; }
        };
        actions.Children.Add(storage);
        var network = new Button { Content = Text("DownloadsNetwork", "网络") };
        RegisterLanguage(() => network.Content = Text("DownloadsNetwork", "网络"));
        network.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var wifi = new CheckBox { Content = Text("DownloadsWifiOnly", "仅使用可访问互联网的 Wi-Fi"), IsChecked = queue.NetworkPolicy.WifiOnly };
                var metered = new CheckBox { Content = Text("DownloadsMetered", "允许按流量计费的网络"), IsChecked = queue.NetworkPolicy.AllowMetered };
                var panel = new StackPanel { Spacing = 12 };
                panel.Children.Add(wifi); panel.Children.Add(metered);
                panel.Children.Add(new TextBlock { Text = Text("DownloadsNetworkHint", "设置用于新启动或重试的任务。传输期间网络不再符合要求时停止并保留分片，可切换网络后重试。"), TextWrapping = TextWrapping.Wrap });
                var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.ActualTheme, Title = Text("DownloadsNetworkTitle", "下载网络"), Content = panel,
                    PrimaryButtonText = Text("AccountSave", "保存"), CloseButtonText = Text("Cancel", "取消") };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    await queue.SetNetworkPolicyAsync(new(wifi.IsChecked == true, metered.IsChecked == true));
            }
            catch { Fail("DownloadsNetworkFailed", "网络设置保存失败，原设置保留。"); }
            finally { _busy = false; }
        };
        actions.Children.Add(network);
        var actionScroll = new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(actionScroll, 1); _root.Children.Add(actionScroll);
        Grid.SetRow(_status, 2); _root.Children.Add(_status);
        Grid.SetRow(_list, 3); _root.Children.Add(_list);
        Content = _root;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(880, 650));
        _root.Loaded += async (_, _) => { await RefreshAsync(); _timer.Start(); };
        _timer.Tick += async (_, _) => await RefreshAsync();
        AppWindow.Closing += Closing;
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    public async Task<bool> TryClosePlayersAsync()
    {
        foreach (var player in _players.Values.ToArray())
            if (!await player.TryCloseAsync()) return false;
        return true;
    }

    /// <summary>详情和下载列表共用本地播放入口；同一任务复用窗口。</summary>
    public void PlayOffline(DownloadTask task)
    {
        if (_closed || _closingWindow) throw new InvalidOperationException(Text("DownloadsWindowClosing", "下载窗口正在关闭，请稍后重试。"));
        if (task.State != DownloadTaskState.Completed) throw new InvalidOperationException(Text("DownloadsIncomplete", "下载尚未完成。"));
        if (_players.TryGetValue(task.Id, out var existing)) { existing.Activate(); return; }
        var player = new OfflinePlayerWindow(task, _queue);
        _players.Add(task.Id, player); player.Closed += (_, _) => _players.Remove(task.Id); player.Activate();
    }

    private async void Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (_closingWindow) return;
        _closingWindow = true;
        if (!await TryClosePlayersAsync()) { _closingWindow = false; return; }
        AppWindow.Closing -= Closing; Close();
    }

    private void AddAction(Panel panel, string key, string initial, Func<DownloadTask, Task> action)
    {
        var button = new Button();
        RegisterLanguage(() => button.Content = Text(key, initial));
        button.Click += async (_, _) =>
        {
            if (_busy || _list.SelectedItem is not ListViewItem { Tag: DownloadTask task }) return;
            _busy = true;
            try { await action(task); await RefreshAsync(); }
            catch { Fail("DownloadsActionFailed", "操作未完成。请确认任务状态、存储权限及可用空间；无法续传的任务需重新开始。"); }
            finally { _busy = false; }
        };
        panel.Children.Add(button);
    }

    private async Task RestartAsync(DownloadTask task)
    {
        if (task.State is DownloadTaskState.Completed or DownloadTaskState.Downloading or DownloadTaskState.Queued)
            throw new InvalidOperationException(Text("DownloadsPauseFirst", "请先暂停未完成任务。"));
        var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.ActualTheme, Title = Text("DownloadsRestartTitle", "重新开始下载？"),
            Content = Text("DownloadsRestartHint", "将创建独立的新任务并从头下载，旧分片保留，不会覆盖已有文件。"), PrimaryButtonText = Text("DownloadsRestart", "重新开始"), CloseButtonText = Text("Cancel", "取消") };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await _queue.StopAsync(task.Id, true);
        await _queue.EnqueueAsync(new[] { task with { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, Revision = 0,
            State = DownloadTaskState.Queued, DownloadedBytes = 0, TotalBytes = null, Error = null,
            OfflinePositionTicks = 0, OfflinePlayed = false } });
    }

    private async Task DeleteAsync(DownloadTask task)
    {
        var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.ActualTheme,
            Title = task.State == DownloadTaskState.Completed ? Text("DownloadsDeleteTitle", "删除本地下载？") : Text("DownloadsCancelDeleteTitle", "取消并删除本地下载？"),
            Content = Format("DownloadsDeleteHint", "{0}\n将清理此任务的本地文件与记录，服务器媒体不会被删除。", task.Name), PrimaryButtonText = Text("DownloadsDeleteLocal", "删除本地"), CloseButtonText = Text("DownloadsKeep", "保留") };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await _queue.DeleteAsync(task.Id);
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _closed) return;
        _refreshing = true;
        try
        {
            var tasks = await _queue.SnapshotAsync();
            if (_closed) return;
            foreach (var id in _rows.Keys.Except(tasks.Select(x => x.Id)).ToArray()) { _list.Items.Remove(_rows[id]); _rows.Remove(id); }
            foreach (var task in tasks)
            {
                if (!_rows.TryGetValue(task.Id, out var row))
                {
                    row = new ListViewItem { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    _rows.Add(task.Id, row); _list.Items.Add(row);
                }
                if (Equals(row.Tag, task)) continue;
                row.Tag = task;
                RenderRow(row, task);
            }
            // 自动刷新不能覆盖尚未关闭的操作错误。
            if (tasks.Count == 0 && (!_status.IsOpen || _status.Severity == InfoBarSeverity.Informational))
            { _status.Severity = InfoBarSeverity.Informational; _statusLanguageUpdate = () => _status.Message = Text("DownloadsEmpty", "暂无下载。打开媒体详情的“更多操作 → 下载”添加任务。"); _statusLanguageUpdate(); _status.IsOpen = true; }
            else if (_status.Severity == InfoBarSeverity.Informational) _status.IsOpen = false;
            if (_queue.Completion.IsFaulted) Fail("DownloadsSchedulerFailed", "下载调度器已停止。请检查磁盘空间与存储权限后重新打开应用。");
        }
        catch { Fail("DownloadsReadFailed", "读取下载任务失败，原记录已保留。"); }
        finally { _refreshing = false; }
    }

    private void Fail(string key, string initial)
    {
        _statusLanguageUpdate = () => _status.Message = Text(key, initial);
        _status.Severity = InfoBarSeverity.Error; _statusLanguageUpdate(); _status.IsOpen = true;
    }

    private void RenderRow(ListViewItem row, DownloadTask task)
    {
        var panel = new StackPanel { Spacing = 5, Margin = new Thickness(0, 8, 0, 8) };
        panel.Children.Add(new TextBlock { Text = task.Name, FontSize = 17, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = $"{StateText(task.State)} · {Size(task.DownloadedBytes)} / {(task.TotalBytes is { } total ? Size(total) : Text("DownloadsTotalUnknown", "总大小未知"))}" });
        panel.Children.Add(new TextBlock { Text = task.RootDirectory, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        if (task.Error is { } error) panel.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap });
        row.Content = panel;
    }
    private static string Size(long bytes) => $"{bytes / 1048576d:F1} MiB";
    private string StateText(DownloadTaskState state) => state switch
    {
        DownloadTaskState.Queued => Text("DownloadsQueued", "排队中"), DownloadTaskState.Downloading => Text("DownloadsDownloading", "下载中"), DownloadTaskState.Paused => Text("DownloadsPaused", "已暂停"),
        DownloadTaskState.Completed => Text("DownloadsCompleted", "已完成"), DownloadTaskState.Cancelled => Text("DownloadsCancelled", "已取消"), DownloadTaskState.RestartRequired => Text("DownloadsRestartRequired", "需要重新开始"), _ => Text("DownloadsFailed", "失败")
    };
}
