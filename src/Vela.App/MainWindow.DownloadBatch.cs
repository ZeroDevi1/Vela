using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private async Task DownloadBatchAsync(MediaItem parent, ServerAccount account, CancellationToken token)
    {
        var items = new List<MediaItem>();
        var ids = new HashSet<string>();
        while (true)
        {
            var page = await _client!.GetItemsAsync(account.UserId, new MediaQuery { ParentId = parent.Id,
                Recursive = true, Types = ["Episode"], Sort = MediaSort.IndexNumber, Start = items.Count, Limit = 200 }, token);
            if (page.Items.Any(item => !ids.Add(item.Id))) throw new InvalidDataException(InterfaceText("BatchRepeatedPage", "剧集分页重复，请刷新后重试。"));
            items.AddRange(page.Items);
            if (page.TotalCount is { } total ? items.Count >= total : page.Items.Count < 200) break;
            if (page.Items.Count == 0) throw new InvalidDataException(InterfaceText("BatchIncompletePage", "剧集分页未返回完整列表。"));
        }
        if (items.Count == 0) throw new InvalidOperationException(InterfaceText("BatchNoEpisodes", "没有可下载的单集。"));
        var options = new List<MediaDownloadOptions>();
        foreach (var item in items) options.Add(await _client!.GetDownloadOptionsAsync(account.UserId, item.Id, token));
        var previous = await _downloads!.SnapshotAsync();
        var directory = _downloads.DownloadDirectory;
        var rows = new List<(MediaDownloadOptions Options, CheckBox Selected, ComboBox Version, ComboBox Audio)>();
        var quality = new ComboBox { Header = InterfaceText("BatchQuality", "批量画质"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var profile in options.SelectMany(x => x.Versions).SelectMany(x => DownloadQualityProfile.Available(x.Version)).Distinct())
            quality.Items.Add(new ComboBoxItem { Content = profile.Height is { } height ? $"{height}p · {profile.Label}" : InterfaceText("DownloadOriginalAllTracks", "原文件（全部轨道）"), Tag = profile });
        quality.SelectedIndex = 0;
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(quality); panel.Children.Add(summary);
        foreach (var option in options)
        {
            var available = option.Versions.Where(x => !x.IsInfinite && !x.RequiresOpening).Select(x => x.Version).ToArray();
            var check = new CheckBox { Content = option.Item.Name, IsChecked = option.CanDownload == true && available.Length > 0,
                IsEnabled = option.CanDownload == true && available.Length > 0 };
            var version = new ComboBox { Header = InterfaceText("BatchVersion", "版本"), ItemsSource = available, DisplayMemberPath = "Name", SelectedIndex = available.Length > 0 ? 0 : -1,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            var audio = new ComboBox { Header = InterfaceText("DownloadTranscodeAudio", "转换音轨"), DisplayMemberPath = "DisplayTitle", PlaceholderText = InterfaceText("DownloadDefaultAudio", "服务器默认音轨"),
                HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
            void Tracks()
            {
                audio.ItemsSource = (version.SelectedItem as MediaVersion)?.Streams.Where(x => x.Type == "Audio" && x.Index is not null).ToArray();
                audio.SelectedIndex = -1;
            }
            version.SelectionChanged += (_, _) => Tracks(); Tracks();
            panel.Children.Add(check); panel.Children.Add(version);
            panel.Children.Add(audio);
            if (!check.IsEnabled) panel.Children.Add(new TextBlock { Text = InterfaceText("BatchUnavailable", "无下载许可或无完整版本。"), Opacity = 0.7 });
            rows.Add((option, check, version, audio));
        }
        long? AvailableBytes() => DownloadSpace.AvailableBytes(directory);
        List<DownloadTask> Collect()
        {
            var profile = (quality.SelectedItem as ComboBoxItem)?.Tag as DownloadQualityProfile ?? throw new InvalidOperationException(InterfaceText("BatchChooseQuality", "请选择画质。"));
            var result = new List<DownloadTask>();
            foreach (var row in rows.Where(x => x.Selected.IsChecked == true))
            {
                if (row.Version.SelectedItem is not MediaVersion version) continue;
                if (!DownloadQualityProfile.Available(version).Contains(profile)) throw new InvalidOperationException(InterfaceText("BatchUnsupportedQuality", "部分版本不支持所选画质，请降低画质或调整单集选择。"));
                var item = row.Options.Item;
                var selection = new MediaDownloadSelection(item.Id, version.Id, profile.Bitrate, profile.Height,
                    profile.Bitrate is null ? null : (row.Audio.SelectedItem as MediaStream)?.Index);
                if (previous.Any(x => x.AccountId == account.Id && x.ServerId == account.ServerId && x.UserId == account.UserId && x.Selection == selection &&
                    x.State != DownloadTaskState.Cancelled)) continue;
                result.Add(new(Guid.NewGuid(), account.Id, account.ServerId, account.UserId, selection, item.Name, item.Type,
                    item.Overview, item.RunTimeTicks, directory, DateTimeOffset.UtcNow) { EstimatedBytes = profile.EstimateBytes(version, item.RunTimeTicks), VersionName = version.Name });
            }
            return result;
        }
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = FormatInterfaceText("BatchTitle", "批量下载 · {0}", parent.Name),
            Content = new ScrollViewer { Content = panel, MaxHeight = 480 }, PrimaryButtonText = InterfaceText("BatchEnqueue", "加入队列"), CloseButtonText = InterfaceText("Cancel", "取消") };
        void Update()
        {
            foreach (var row in rows) row.Audio.IsEnabled = ((quality.SelectedItem as ComboBoxItem)?.Tag as DownloadQualityProfile)?.Bitrate is not null;
            try
            {
                var tasks = Collect();
                var known = tasks.Sum(x => x.EstimatedBytes ?? 0);
                var unknown = tasks.Count(x => x.EstimatedBytes is null);
                var reserved = DownloadSpace.Estimate(directory, previous);
                var free = AvailableBytes();
                summary.Text = FormatInterfaceText("BatchEstimate", "新增 {0} 集 · 已知预计 {1:0.##} GiB · 大小未知 {2} 集", tasks.Count, known / 1073741824d, unknown) + "\n" +
                    (free is { } bytes ? FormatInterfaceText("BatchFreeSpace", "磁盘可用 {0:0.##} GiB", bytes / 1073741824d) : InterfaceText("BatchFreeUnknown", "磁盘可用容量未知")) + "\n" +
                    FormatInterfaceText("BatchReserved", "已有队列尚需约 {0:0.##} GiB，另有 {1} 个未知大小任务。", reserved.KnownRemainingBytes / 1073741824d, reserved.UnknownTasks) + "\n" +
                    InterfaceText("BatchDuplicateHint", "已有同版本任务会跳过；暂停或失败任务请在下载窗口继续/重试。");
                dialog.IsPrimaryButtonEnabled = tasks.Count > 0 && (free is null || checked(known + reserved.KnownRemainingBytes) <= free);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or OverflowException)
            { summary.Text = InterfaceText("BatchInvalidSelection", "无法加入当前选择，请检查画质是否适用于所有单集及下载目录是否可用。"); dialog.IsPrimaryButtonEnabled = false; }
        }
        foreach (var row in rows)
        {
            row.Selected.Checked += (_, _) => Update(); row.Selected.Unchecked += (_, _) => Update();
            row.Version.SelectionChanged += (_, _) => Update();
            row.Audio.SelectionChanged += (_, _) => Update();
        }
        quality.SelectionChanged += (_, _) => Update();
        Update();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        token.ThrowIfCancellationRequested();
        var selected = Collect();
        if (AvailableBytes() is { } availableBytes && selected.Sum(x => x.EstimatedBytes ?? 0) > availableBytes)
            throw new IOException(InterfaceText("BatchInsufficientSpace", "磁盘空间不足，请减少选择或更改下载目录。"));
        await _downloads.EnqueueAsync(selected); ShowDownloads();
    }
}
