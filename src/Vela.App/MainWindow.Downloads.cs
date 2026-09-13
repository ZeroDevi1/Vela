using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private DownloadQueue? _downloads;
    private DownloadWindow? _downloadWindow;
    private bool _closingDownloads;
    private readonly DispatcherTimer _downloadNoticeClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DownloadNotifications? _downloadNotifications;
    private sealed record DownloadResolution(string Label, IReadOnlyList<DownloadQualityProfile> Profiles);

    /// <summary>恢复下载队列并连接可选系统通知；通知组件错误由其独立日志记录。</summary>
    /// <returns>队列打开、通知尝试注册以及观察任务启动后完成。</returns>
    private async Task InitializeDownloadsAsync()
    {
        var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "downloads");
        var queue = await DownloadQueue.OpenAsync(directory, new MediaDownloadRunner(RequireStore(), new DownloadTaskStore(directory)).RunAsync);
        if (_closed) { await queue.DisposeAsync(); return; }
        _downloads = queue;
        _downloadNotifications = new DownloadNotifications(() => DispatcherQueue.TryEnqueue(() => { if (!_closed) { Activate(); ShowDownloads(); } }),
            () => _interfaceText);
        _downloadNotifications.Initialize();
        _downloadNoticeClock.Tick += (_, _) =>
        {
            if (_downloads is null || _closed) return;
            foreach (var task in _downloads.DrainNotifications()) _downloadNotifications.Show(task);
        };
        _downloadNoticeClock.Start();
        _ = ObserveDownloadsAsync(_downloads);
    }

    private async Task ObserveDownloadsAsync(DownloadQueue queue)
    {
        try { await queue.Completion; }
        catch { if (!_closed) ShowError(InterfaceText("DownloadSchedulerStopped", "下载调度已停止，任务记录已保留。请检查存储权限或磁盘空间后重新打开应用。")); }
    }

    private void ShowDownloads()
    {
        if (_downloads is null) { ShowError(InterfaceText("DownloadStoreNotReady", "下载任务存储尚未就绪。")); return; }
        if (_downloadWindow is null)
        {
            _downloadWindow = new DownloadWindow(Root.ActualTheme, _downloads, _interfaceText);
            _downloadWindow.Closed += (_, _) => _downloadWindow = null;
        }
        _downloadWindow.Activate();
    }

    /// <summary>在任何播放协商请求前查本账号的已完成下载；取消本地选择不启动在线播放，文件失败由离线播放器报告。</summary>
    private async Task<bool> TryPlayOfflineAsync(MediaItem item, ServerAccount account, CancellationToken token)
    {
        if (_downloads is null) return false;
        var matches = (await _downloads.SnapshotAsync()).Where(task => task.State == DownloadTaskState.Completed &&
            task.AccountId == account.Id && task.ServerId == account.ServerId && task.UserId == account.UserId &&
            task.Selection.ItemId == item.Id).ToArray();
        token.ThrowIfCancellationRequested();
        if (matches.Length == 0) return false;
        var selected = matches[0];
        if (matches.Length > 1)
        {
            var choices = new ComboBox { PlaceholderText = InterfaceText("DownloadChooseVersion", "选择已下载版本"), HorizontalAlignment = HorizontalAlignment.Stretch };
            for (var index = 0; index < matches.Length; index++)
            {
                var task = matches[index];
                var profile = task.Selection.IsOriginal ? InterfaceText("DownloadOriginal", "原文件") : $"{task.Selection.MaxHeight}p · {task.Selection.VideoBitrate / 1_000_000d:0.#} Mbps";
                var versionName = string.IsNullOrWhiteSpace(task.VersionName) ? FormatInterfaceText("DownloadLocalVersion", "本地版本 {0}", index + 1) : task.VersionName;
                choices.Items.Add(new ComboBoxItem { Tag = task, Content = $"{versionName} · {profile}" +
                    (task.Selection.AudioStreamIndex is { } audio ? " · " + FormatInterfaceText("DownloadAudioIndex", "音轨 {0}", audio) : "") });
            }
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
                Title = InterfaceText("DownloadChooseLocal", "选择本地下载"), Content = choices, PrimaryButtonText = InterfaceText("DownloadOfflinePlay", "离线播放"), SecondaryButtonText = InterfaceText("DownloadOnlinePlay", "在线播放"),
                CloseButtonText = InterfaceText("Cancel", "取消"), IsPrimaryButtonEnabled = false };
            choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedItem is ComboBoxItem;
            using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            var result = await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            if (result == ContentDialogResult.Secondary) return false;
            if (result != ContentDialogResult.Primary) return true;
            selected = (DownloadTask)((ComboBoxItem)choices.SelectedItem).Tag;
        }
        ShowDownloads();
        _downloadWindow!.PlayOffline(selected);
        return true;
    }

    private async void DownloadClicked(object sender, RoutedEventArgs e)
    {
        DetailMoreFlyout.Hide();
        if (_detailItem is not { } item || _account is not { } account || _downloads is null) return;
        await RunAsync(async token =>
        {
            if (item.Type is "Season" or "Series") { await DownloadBatchAsync(item, account, token); return; }
            var options = await _client!.GetDownloadOptionsAsync(account.UserId, item.Id, token);
            if (options.CanDownload != true) throw new InvalidOperationException(InterfaceText("DownloadNotAllowed", "服务器未允许下载此条目。"));
            var available = options.Versions.Where(x => !x.IsInfinite && !x.RequiresOpening).Select(x => x.Version).ToArray();
            if (available.Length == 0) throw new InvalidOperationException(InterfaceText("DownloadNoVersion", "没有可下载的完整媒体版本。"));
            var version = new ComboBox { Header = InterfaceText("DownloadMediaVersion", "媒体版本"), ItemsSource = available, DisplayMemberPath = "Name", SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            var resolution = new ComboBox { Header = InterfaceText("DownloadResolution", "分辨率"), DisplayMemberPath = "Label", HorizontalAlignment = HorizontalAlignment.Stretch };
            var quality = new ComboBox { Header = InterfaceText("DownloadBitrate", "码率"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var audio = new ComboBox { Header = InterfaceText("DownloadTranscodeAudio", "转换音轨"), DisplayMemberPath = "DisplayTitle", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };
            var estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
            void SyncEstimate()
            {
                if (quality.SelectedItem is not ComboBoxItem { Tag: DownloadQualityProfile profile } || version.SelectedItem is not MediaVersion source) return;
                audio.IsEnabled = profile.Bitrate is not null;
                estimate.Text = profile.EstimateBytes(source, item.RunTimeTicks) is { } bytes
                    ? FormatInterfaceText(profile.Bitrate is null ? "DownloadFileSize" : "DownloadEstimatedSize", "大小：{0:0.##} GiB", bytes / 1073741824d) : InterfaceText("DownloadUnknownSize", "大小未知，将显示实际下载进度。");
            }
            resolution.SelectionChanged += (_, _) =>
            {
                if (resolution.SelectedItem is not DownloadResolution group) return;
                quality.ItemsSource = group.Profiles.Select(profile => new ComboBoxItem { Tag = profile,
                    Content = profile.Bitrate is null ? InterfaceText("DownloadOriginalAllTracks", "原文件（全部轨道）") : profile.Label }).ToArray();
                quality.SelectedIndex = 0;
            };
            quality.SelectionChanged += (_, _) => SyncEstimate();
            void SyncTracks()
            {
                audio.ItemsSource = ((MediaVersion)version.SelectedItem).Streams.Where(x => x.Type == "Audio" && x.Index is not null).ToArray();
                audio.SelectedIndex = -1;
                audio.PlaceholderText = InterfaceText("DownloadDefaultAudio", "服务器默认音轨");
                var profiles = DownloadQualityProfile.Available((MediaVersion)version.SelectedItem);
                if (item.Type is "Audio" or "AudioBook") profiles = profiles.Take(1).ToArray();
                resolution.ItemsSource = profiles.GroupBy(x => x.Height).Select(group => new DownloadResolution(
                    group.Key is { } height ? height == 2160 ? "4K" : $"{height}p" : InterfaceText("DownloadOriginal", "原文件"), group.ToArray())).ToArray();
                resolution.SelectedIndex = 0;
                SyncEstimate();
            }
            version.SelectionChanged += (_, _) => SyncTracks();
            SyncTracks();
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(version); panel.Children.Add(resolution); panel.Children.Add(quality); panel.Children.Add(audio); panel.Children.Add(estimate);
            var directory = _downloads.DownloadDirectory;
            panel.Children.Add(new TextBlock { Text = FormatInterfaceText("DownloadDirectoryHint", "保存到：{0}\n可在下载窗口更改保存位置。转换文件中断后可能需要重新开始。", directory), TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = InterfaceText("DownloadMedia", "下载媒体"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 460 }, PrimaryButtonText = InterfaceText("DownloadEnqueue", "加入下载"), CloseButtonText = InterfaceText("Cancel", "取消") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            var selected = (MediaVersion)version.SelectedItem;
            var chosen = (DownloadQualityProfile)((ComboBoxItem)quality.SelectedItem).Tag;
            var bitrate = chosen.Bitrate;
            var height = chosen.Height;
            var selection = new MediaDownloadSelection(item.Id, selected.Id, bitrate, height,
                bitrate is null ? null : (audio.SelectedItem as MediaStream)?.Index);
            var task = new DownloadTask(Guid.NewGuid(), account.Id, account.ServerId, account.UserId, selection,
                item.Name, item.Type, item.Overview, item.RunTimeTicks, directory, DateTimeOffset.UtcNow)
                { EstimatedBytes = chosen.EstimateBytes(selected, item.RunTimeTicks), VersionName = selected.Name };
            await _downloads.EnqueueAsync(new[] { task });
            ShowDownloads();
        });
    }

    private async void MainClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_downloads is null) return;
        args.Cancel = true;
        if (_closingDownloads) return;
        _closingDownloads = true;
        _operation?.Cancel();
        if (_downloadWindow is { } downloads && !await downloads.TryClosePlayersAsync())
        {
            _closingDownloads = false;
            ShowError(InterfaceText("DownloadPlayersOpen", "离线播放器尚未关闭，请先处理播放器中的保存或关闭提示。"));
            return;
        }
        try { await _downloads.DisposeAsync(); }
        catch
        {
            // 保持窗口可见，让用户看到清理失败；再次关闭允许退出，磁盘任务留待下次恢复。
            _downloads = null; _closingDownloads = false;
            ShowError(InterfaceText("DownloadCleanupFailed", "下载停止或编码清理失败，任务已保留。可再次关闭应用；重新打开后检查下载状态。"));
            return;
        }
        _downloads = null;
        _downloadNoticeClock.Stop();
        _downloadNotifications?.Dispose();
        Close();
    }
}
