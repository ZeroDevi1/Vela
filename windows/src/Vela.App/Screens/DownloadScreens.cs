using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;
using Vela.Player;

namespace Vela.App;

/// <summary>下载相关的文字与共用计算。</summary>
internal static class DownloadText
{
    /// <summary>「1.2 GB」式的大小（1024 进制，与资源管理器一致）。</summary>
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string Status(DownloadRecord record) => record.State switch
    {
        DownloadState.Completed => "已下载",
        DownloadState.Failed => "失败，可重新下载",
        DownloadState.Paused => $"已暂停 {record.Progress:P0}",
        DownloadState.Queued => "排队中",
        _ => $"下载中 {record.Progress:P0}"
    };

    /// <summary>「预计 1.2 GB · 可用 300 GB · 下载后剩余 …」；超出可用空间时说明超出多少。</summary>
    public static string Space(long? required, long? available)
    {
        var parts = new List<string> { required is { } bytes ? $"预计大小 {Bytes(bytes)}" : "预计大小未知（服务器未提供文件大小或时长）" };
        if (available is { } free)
        {
            parts.Add($"可用空间 {Bytes(free)}");
            if (required is { } need) parts.Add(need > free ? $"超出 {Bytes(need - free)}，请清理空间后再试" : $"下载后剩余 {Bytes(free - need)}");
        }
        return string.Join(" · ", parts);
    }

    /// <summary>下载按 mpv 的能力选流：离线文件由 mpv 播放（与播放器的「自动」一致），音频偏好同播放设置。</summary>
    public static PlaybackCapabilities Capabilities(AppModel app) => PlaybackRules.EffectiveCapabilities(
        PlaybackCapabilityProbe.For(PlaybackEngineKind.Mpv, app.PlayerPreferences.Renderer),
        app.PlayerPreferences.NativeAudio,
        app.PlayerPreferences.EnableAtmos,
        audioTranscodeMode: app.PlayerPreferences.AudioTranscodeMode);

    /// <summary>记录的标题与副标题：单集为剧名 +「S01E05 · 集名」。</summary>
    public static (string Title, string? Subtitle) Titles(MediaItem item) =>
        (item.SeriesName ?? item.Name, item.EpisodeLabel is { } label ? $"{label} · {item.Name}" : null);

    /// <summary>选流并加入下载队列。</summary>
    /// <exception cref="ApiException">PlaybackInfo 请求失败。</exception>
    /// <exception cref="PlaybackResolveException">没有可下载的流。</exception>
    public static async Task EnqueueAsync(AppModel app, MediaServerClient client, MediaItem item, DownloadQuality quality, int? audioIndex)
    {
        var source = await PlaybackResolver.ResolveDownloadAsync(item, client, quality, Capabilities(app), DeviceProfileKind.Mpv, audioIndex);
        var (title, subtitle) = Titles(item);
        app.Downloads.Enqueue(item, title, subtitle, source, quality, app.ImageUrl(item, MediaImageKind.Primary, 300), audioIndex);
    }
}

/// <summary>下载选项对话框：单个条目（画质、转码时的音轨、预计大小）与整季批量下载。</summary>
internal static class DownloadDialogs
{
    private static ContentDialog Dialog(AppModel app, XamlRoot root, string title, UIElement content, string primary) => new()
    {
        XamlRoot = root, RequestedTheme = app.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        Title = title, Content = new ScrollViewer { Content = content, MaxHeight = 520 }, PrimaryButtonText = primary, CloseButtonText = "取消",
        DefaultButton = ContentDialogButton.Primary
    };

    private static TextBlock ErrorText() => new()
    {
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };

    /// <summary>
    /// 单个条目的下载选项。原画下载服务器上的原文件（包含全部音轨），所以只有限定码率时才能选音轨。
    /// 该画质已有未失败的下载、或预计大小超过可用空间时不能开始。
    /// </summary>
    /// <param name="source">详情页当前选中的媒体源：用于估算大小与列出音轨；null 时只能按画质下载。</param>
    public static async Task ShowItemAsync(AppModel app, XamlRoot root, MediaItem item, MediaSourceInfo? source)
    {
        var records = app.Downloads.RecordsFor(item.ServerId, item.Id);
        var groups = TranscodeProfile.ResolutionGroups(source?.VideoStream?.Height, source?.Bitrate);
        var resolution = new ComboBox { Header = "清晰度", MinWidth = 260 };
        var originalStatus = records.FirstOrDefault(record => record.Quality == DownloadQuality.Original) is { } origRec
            ? $"（{DownloadText.Status(origRec)}）"
            : "";
        resolution.Items.Add($"原画（不转码）{originalStatus}");
        foreach (var group in groups)
        {
            resolution.Items.Add($"{group.Label}（{group.Profiles.Count} 档）");
        }
        resolution.SelectedIndex = 0;

        var bitratePicker = new ComboBox { Header = "码率", MinWidth = 260, Visibility = Visibility.Collapsed };
        var currentProfiles = new List<TranscodeProfile>();

        void PopulateBitrates()
        {
            currentProfiles.Clear();
            bitratePicker.Items.Clear();
            var groupIndex = resolution.SelectedIndex - 1;
            if (groupIndex < 0 || groupIndex >= groups.Count)
            {
                bitratePicker.Visibility = Visibility.Collapsed;
                return;
            }
            var group = groups[groupIndex];
            foreach (var profile in group.Profiles)
            {
                currentProfiles.Add(profile);
                var option = DownloadQuality.FromProfile(profile);
                var est = DownloadEstimate.Bytes(option, source?.Size, source?.Bitrate, source?.RunTimeTicks ?? item.RunTimeTicks);
                var estText = est is { } bytes ? $" · ~{DownloadText.Bytes(bytes)}" : "";
                var status = records.FirstOrDefault(record => record.Quality == option) is { } rec
                    ? $"（{DownloadText.Status(rec)}）"
                    : "";
                bitratePicker.Items.Add($"{profile.BitrateLabel}{estText}{status}");
            }
            bitratePicker.SelectedIndex = 0;
            bitratePicker.Visibility = Visibility.Visible;
        }

        var audioStreams = source?.AudioStreams ?? [];
        var audio = new ComboBox { Header = "音轨", MinWidth = 260 };
        audio.Items.Add("服务器默认");
        foreach (var stream in audioStreams) audio.Items.Add(stream.DisplayTitle ?? stream.Codec?.ToUpperInvariant() ?? $"音轨 {stream.Index}");
        audio.SelectedIndex = Math.Max(0, audioStreams.ToList().FindIndex(stream => stream.Index == source?.DefaultAudioStreamIndex) + 1);
        var audioNote = new TextBlock { Text = "限定分辨率或码率时由服务器转码，只保留所选音轨；原画下载包含全部音轨。", Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap };
        var space = new TextBlock { Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap };
        var error = ErrorText();
        var dialog = Dialog(app, root, $"下载「{DownloadText.Titles(item).Title}」",
            new StackPanel { Spacing = VelaTheme.SpacingM, MinWidth = 380, Children = { resolution, bitratePicker, audio, audioNote, space, error } }, "开始下载");

        DownloadQuality Quality()
        {
            var groupIndex = resolution.SelectedIndex - 1;
            if (groupIndex < 0 || currentProfiles.Count == 0) return DownloadQuality.Original;
            var profileIndex = Math.Clamp(bitratePicker.SelectedIndex, 0, currentProfiles.Count - 1);
            return DownloadQuality.FromProfile(currentProfiles[profileIndex]);
        }
        bool ChoosesAudio() => Quality().MaxBitrate() is not null && audioStreams.Count > 1;
        void Update()
        {
            var quality = Quality();
            var choosesAudio = ChoosesAudio();
            audio.Visibility = audioNote.Visibility = choosesAudio ? Visibility.Visible : Visibility.Collapsed;
            var estimate = DownloadEstimate.Bytes(quality, source?.Size, source?.Bitrate, source?.RunTimeTicks ?? item.RunTimeTicks);
            space.Text = DownloadText.Space(estimate, app.Downloads.AvailableBytes());
            var existing = records.FirstOrDefault(record => record.Quality == quality);
            dialog.IsPrimaryButtonEnabled = existing is null or { State: DownloadState.Failed } && !app.Downloads.ExceedsAvailable(estimate);
        }
        resolution.SelectionChanged += (_, _) => { PopulateBitrates(); Update(); };
        bitratePicker.SelectionChanged += (_, _) => Update();
        PopulateBitrates();
        Update();

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                if (app.Client(item.ServerId) is not { } client) throw new InvalidOperationException("服务器不可用");
                int? audioIndex = ChoosesAudio() && audio.SelectedIndex > 0 ? audioStreams[audio.SelectedIndex - 1].Index : null;
                await DownloadText.EnqueueAsync(app, client, item, Quality(), audioIndex);
            }
            catch (Exception failure) when (failure is ApiException or PlaybackResolveException or InvalidOperationException)
            {
                args.Cancel = true;
                error.Text = $"无法开始下载：{failure.Message}";
                error.Visibility = Visibility.Visible;
                dialog.IsPrimaryButtonEnabled = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// 整季（<paramref name="seasonId"/> 为 null 时全剧）批量下载：选择单集、画质与音轨语言，按预计大小检查可用空间后逐集选流入队
    /// （每集一次 PlaybackInfo，避免同时为整季启动转码）。默认选中未看过、未下载的单集。部分失败时对话框保持打开并列出原因。
    /// </summary>
    public static async Task ShowSeasonAsync(AppModel app, XamlRoot root, string serverId, string seriesId, string? seasonId, string title)
    {
        if (app.Client(serverId) is not { } client) return;
        IReadOnlyList<TranscodeResolutionGroup> groups = TranscodeProfile.ResolutionGroups();
        var currentProfiles = new List<TranscodeProfile>();
        var resolution = new ComboBox { Header = "清晰度", MinWidth = 220 };
        var bitrate = new ComboBox { Header = "码率", MinWidth = 220, Visibility = Visibility.Collapsed };
        var suppressingPicker = false;

        void PopulateResolutions(int? maxHeight, int? maxBitrate)
        {
            suppressingPicker = true;
            try
            {
                groups = TranscodeProfile.ResolutionGroups(maxHeight, maxBitrate);
                resolution.Items.Clear();
                resolution.Items.Add("原画（不转码）");
                foreach (var group in groups) resolution.Items.Add($"{group.Label}（{group.Profiles.Count} 档）");
                resolution.SelectedIndex = 0;
                currentProfiles.Clear();
                bitrate.Items.Clear();
                bitrate.Visibility = Visibility.Collapsed;
            }
            finally
            {
                suppressingPicker = false;
            }
        }

        void PopulateBitrates()
        {
            suppressingPicker = true;
            try
            {
                currentProfiles.Clear();
                bitrate.Items.Clear();
                var groupIndex = resolution.SelectedIndex - 1;
                if (groupIndex < 0 || groupIndex >= groups.Count)
                {
                    bitrate.Visibility = Visibility.Collapsed;
                    return;
                }
                foreach (var profile in groups[groupIndex].Profiles)
                {
                    currentProfiles.Add(profile);
                    bitrate.Items.Add(profile.BitrateLabel);
                }
                bitrate.SelectedIndex = 0;
                bitrate.Visibility = Visibility.Visible;
            }
            finally
            {
                suppressingPicker = false;
            }
        }

        PopulateResolutions(null, null);
        var language = new ComboBox { Header = "音轨语言", MinWidth = 220, Visibility = Visibility.Collapsed };
        var languageNote = new TextBlock
        {
            Text = "限定分辨率或码率时由服务器转码，只保留所选语言的音轨；没有该语言的单集使用服务器默认音轨。", Style = VelaStyles.CaptionSecondary,
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed
        };
        var toggleAll = new Button { Content = "全选", IsEnabled = false };
        var list = new StackPanel { Spacing = 2, Children = { new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left } } };
        var space = new TextBlock { Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap };
        var status = ErrorText();
        var dialog = Dialog(app, root, title, new StackPanel
        {
            Spacing = VelaTheme.SpacingM, MinWidth = 420,
            Children = { resolution, bitrate, language, languageNote, new StackPanel { Orientation = Orientation.Horizontal, Children = { toggleAll } }, list, space, status }
        }, "下载");
        dialog.IsPrimaryButtonEnabled = false;

        IReadOnlyList<ItemWithMediaSource> episodes = [];
        var boxes = new List<(ItemWithMediaSource Entry, CheckBox Box)>();
        List<string> languages = [];
        var working = false;

        DownloadQuality Quality()
        {
            var groupIndex = resolution.SelectedIndex - 1;
            if (groupIndex < 0 || currentProfiles.Count == 0) return DownloadQuality.Original;
            var profileIndex = Math.Clamp(bitrate.SelectedIndex, 0, currentProfiles.Count - 1);
            return DownloadQuality.FromProfile(currentProfiles[profileIndex]);
        }
        bool Downloaded(ItemWithMediaSource entry) =>
            app.Downloads.RecordsFor(serverId, entry.Item.Id).Any(record => record.Quality == Quality() && record.State != DownloadState.Failed);
        long? Estimate(ItemWithMediaSource entry) =>
            DownloadEstimate.Bytes(Quality(), entry.Source?.Size, entry.Source?.Bitrate, entry.Source?.RunTimeTicks ?? entry.Item.RunTimeTicks);

        void Update()
        {
            var limited = Quality().MaxBitrate() is not null;
            language.Visibility = languageNote.Visibility = limited && languages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var selectable = boxes.Where(entry => !Downloaded(entry.Entry)).ToList();
            foreach (var (entry, box) in boxes)
            {
                var downloaded = Downloaded(entry);
                box.IsEnabled = !downloaded && !working;
                if (downloaded) box.IsChecked = false;
                var label = string.Join(" · ", ((string?[])[entry.Item.EpisodeLabel, entry.Item.Name]).Where(part => !string.IsNullOrEmpty(part)));
                box.Content = $"{label}（{(downloaded ? "已下载 / 下载中" : Estimate(entry) is { } bytes ? DownloadText.Bytes(bytes) : "大小未知")}）";
            }
            var selected = boxes.Where(entry => entry.Box.IsChecked == true).ToList();
            toggleAll.Content = selected.Count == selectable.Count && selectable.Count > 0 ? "全不选" : "全选";
            toggleAll.IsEnabled = selectable.Count > 0 && !working;
            // 与 macOS / Android 一致：大小未知的单集按 0 计入合计。
            long? required = selected.Count == 0 ? null : selected.Sum(entry => Estimate(entry.Entry) ?? 0);
            space.Text = DownloadText.Space(required, app.Downloads.AvailableBytes());
            dialog.PrimaryButtonText = $"下载 {selected.Count} 集";
            dialog.IsPrimaryButtonEnabled = !working && selected.Count > 0 && !app.Downloads.ExceedsAvailable(required);
        }

        resolution.SelectionChanged += (_, _) => { if (suppressingPicker) return; PopulateBitrates(); Update(); };
        bitrate.SelectionChanged += (_, _) => { if (suppressingPicker) return; Update(); };
        toggleAll.Click += (_, _) =>
        {
            var selectable = boxes.Where(entry => !Downloaded(entry.Entry)).ToList();
            var selectAll = selectable.Any(entry => entry.Box.IsChecked != true);
            foreach (var (_, box) in selectable) box.IsChecked = selectAll;
            Update();
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            working = true;
            Update();
            var targets = boxes.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.Entry).ToList();
            var code = language.SelectedIndex > 0 ? languages[language.SelectedIndex - 1] : null;
            var failures = new List<string>();
            for (var index = 0; index < targets.Count; index++)
            {
                var entry = targets[index];
                status.Visibility = Visibility.Visible;
                status.Text = $"正在加入下载 {index + 1}/{targets.Count}…";
                // 按语言而不是序号选音轨：各集的音轨序号可能不同。
                int? audioIndex = Quality().MaxBitrate() is null || code is null
                    ? null
                    : entry.Source?.AudioStreams.FirstOrDefault(stream => stream.Language == code)?.Index;
                try
                {
                    await DownloadText.EnqueueAsync(app, client, entry.Item, Quality(), audioIndex);
                }
                catch (Exception failure) when (failure is ApiException or PlaybackResolveException)
                {
                    failures.Add($"{entry.Item.EpisodeLabel ?? entry.Item.Name}：{failure.Message}");
                }
            }
            working = false;
            if (failures.Count > 0)
            {
                args.Cancel = true;
                status.Text = "未能加入下载：\n" + string.Join("\n", failures);
            }
            Update();
            deferral.Complete();
        };

        _ = LoadAsync();
        await dialog.ShowAsync();

        async Task LoadAsync()
        {
            try
            {
                episodes = await client.EpisodesWithMediaSourcesAsync(seriesId, seasonId);
            }
            catch (ApiException error)
            {
                list.Children.Clear();
                status.Text = $"单集加载失败：{error.Message}";
                status.Visibility = Visibility.Visible;
                return;
            }
            var maxSourceHeight = episodes.Select(entry => entry.Source?.VideoStream?.Height).Where(h => h is > 0).Max();
            var maxSourceBitrate = episodes.Select(entry => entry.Source?.Bitrate).Where(b => b is > 0).Max();
            PopulateResolutions(maxSourceHeight, maxSourceBitrate);
            list.Children.Clear();
            if (episodes.Count == 0) list.Children.Add(new TextBlock { Text = "没有单集", Style = VelaStyles.BodySecondary });
            foreach (var entry in episodes)
            {
                var box = new CheckBox { IsChecked = !entry.Item.IsPlayed && !Downloaded(entry) };
                box.Click += (_, _) => Update();
                boxes.Add((entry, box));
                list.Children.Add(box);
            }
            languages = [.. episodes.SelectMany(entry => entry.Source?.AudioStreams ?? []).Select(stream => stream.Language).OfType<string>().Distinct()];
            var names = PlayerPreferences.LanguageOptions;
            language.ItemsSource = new[] { "服务器默认" }.Concat(languages.Select(code => names.FirstOrDefault(option => option.Code == code).Title ?? code)).ToList();
            language.SelectedIndex = 0;
            Update();
        }
    }
}

/// <summary>
/// 下载列表：进度、失败原因、暂停 / 继续、删除；已完成的点按离线播放（交给播放器，按本地地址播放，不上报进度）。
/// 列表在记录变化时就地更新（只有记录或状态变化时才重建行），下载进度刷新不打断滚动与点击。
/// </summary>
internal sealed class DownloadList
{
    private readonly AppModel _app;
    private readonly Func<XamlRoot?> _root;
    /// <summary>只列出已完成的下载（离线首页）。</summary>
    private readonly bool _completedOnly;
    private readonly StackPanel _panel = new() { Spacing = VelaTheme.SpacingXS };
    private readonly Dictionary<string, (ProgressBar Progress, TextBlock Status)> _rows = [];
    /// <summary>上次建行时的「记录 id:状态」序列；不变时只更新进度。</summary>
    private string _signature = "";

    public DownloadList(AppModel app, Func<XamlRoot?> root, bool completedOnly)
    {
        _app = app;
        _root = root;
        _completedOnly = completedOnly;
        Rebuild();
    }

    public UIElement Element => _panel;

    private IEnumerable<DownloadRecord> Records => _app.Downloads.Records.Where(record => !_completedOnly || record.State == DownloadState.Completed);

    /// <summary>记录变化时由所在页面调用。</summary>
    public void Update()
    {
        var signature = string.Join('|', Records.Select(record => $"{record.Id}:{record.State}"));
        if (signature != _signature)
        {
            Rebuild();
            return;
        }
        foreach (var record in Records)
        {
            if (!_rows.TryGetValue(record.Id, out var row)) continue;
            row.Progress.Value = record.Progress;
            row.Status.Text = StatusLine(record);
        }
    }

    private void Rebuild()
    {
        _signature = string.Join('|', Records.Select(record => $"{record.Id}:{record.State}"));
        _panel.Children.Clear();
        _rows.Clear();
        var records = Records.ToList();
        if (records.Count == 0)
        {
            _panel.Children.Add(new TextBlock
            {
                Text = _completedOnly ? "还没有已下载的内容。" : "没有下载。在电影或单集详情页点「下载」，或在剧集页点「下载本季」批量下载。",
                Style = VelaStyles.BodySecondary, TextWrapping = TextWrapping.Wrap
            });
            return;
        }
        foreach (var record in records) _panel.Children.Add(Row(record));
    }

    private static string StatusLine(DownloadRecord record) => record.State switch
    {
        DownloadState.Completed => string.Join(" · ", ((string?[])[record.Quality.Title(), record.FileSize is { } size ? DownloadText.Bytes(size) : null]).OfType<string>()),
        DownloadState.Failed => record.ErrorMessage ?? "下载失败",
        _ => $"{record.Quality.Title()} · {DownloadText.Status(record)}"
    };

    private UIElement Row(DownloadRecord record)
    {
        var accessory = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingXS };
        Button Icon(string glyph, string name, Action click)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = VelaStyles.IconButton };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => click();
            return button;
        }
        switch (record.State)
        {
            case DownloadState.Downloading or DownloadState.Queued:
                accessory.Children.Add(Icon("", "暂停", () => _app.Downloads.Pause(record)));
                break;
            case DownloadState.Paused:
                accessory.Children.Add(Icon("", "继续", () => _app.Downloads.Resume(record)));
                break;
        }
        accessory.Children.Add(Icon("", $"删除「{record.Title}」", () => _ = ConfirmDeleteAsync(record)));

        var local = _app.Downloads.LocalPath(record);
        Action? play = local is null ? null : () => _app.Play(PlaybackRequest.ForUrl(
            new Uri(local), string.Join(" · ", ((string?[])[record.Title, record.Subtitle]).OfType<string>())));
        var status = new TextBlock { Text = StatusLine(record), Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        if (record.State == DownloadState.Failed) status.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        var progress = new ProgressBar
        {
            Maximum = 1, Value = record.Progress, Width = 240, HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = record.State is DownloadState.Downloading or DownloadState.Queued or DownloadState.Paused ? Visibility.Visible : Visibility.Collapsed,
            ShowPaused = record.State == DownloadState.Paused
        };
        _rows[record.Id] = (progress, status);
        var details = new StackPanel { Spacing = 4, Children = { status, progress } };
        return ListRows.Row(record.PosterUrl, record.Title, record.Subtitle, play, accessory, extra: details);
    }

    private async Task ConfirmDeleteAsync(DownloadRecord record)
    {
        if (await Confirmation.AskAsync(_app, _root(), $"删除「{record.Title}」？", "将删除本机上的下载文件，正在进行的下载会被取消。", "删除") == ContentDialogResult.Primary)
        {
            _app.Downloads.Delete(record);
        }
    }
}

/// <summary>「下载」标签：全部下载与「全部暂停 / 全部继续」。</summary>
internal sealed class DownloadsScreen : Screen
{
    private DownloadList? _list;
    private AppBarButton? _toggle;

    public override string Title => "下载";

    public override void Appeared()
    {
        App.Downloads.PropertyChanged += OnChanged;
        _list?.Update();
        UpdateToggle();
    }

    public override void Disappeared() => App.Downloads.PropertyChanged -= OnChanged;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadManager.IsMeteredBlocked))
        {
            Refresh();
            return;
        }
        _list?.Update();
        UpdateToggle();
    }

    private void UpdateToggle()
    {
        if (_toggle is null) return;
        var downloads = App.Downloads;
        _toggle.Visibility = downloads.HasActiveDownloads || downloads.HasPausedDownloads ? Visibility.Visible : Visibility.Collapsed;
        _toggle.Label = downloads.HasActiveDownloads ? "全部暂停" : "全部继续";
        _toggle.Icon = new FontIcon { Glyph = downloads.HasActiveDownloads ? "" : "" };
    }

    protected override UIElement Build()
    {
        _list = new DownloadList(App, () => XamlRoot, completedOnly: false);
        _toggle = new AppBarButton();
        _toggle.Click += (_, _) =>
        {
            if (App.Downloads.HasActiveDownloads) App.Downloads.PauseAll();
            else App.Downloads.ResumeAll();
        };
        UpdateToggle();
        var commands = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, Background = null, PrimaryCommands = { _toggle } };
        var header = new Grid { Margin = new Thickness(0, 0, PageMargin, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(commands, 1);
        header.Children.Add(Heading(Title));
        header.Children.Add(commands);

        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(header);
        if (App.Downloads.IsMeteredBlocked)
        {
            stack.Children.Add(new InfoBar
            {
                Severity = InfoBarSeverity.Informational,
                IsOpen = true,
                IsClosable = false,
                Title = "已暂停下载（计费网络）",
                Message = "已开启「仅 Wi-Fi / 非计费网络下载」，切回非计费网络后将自动继续。",
                Margin = new Thickness(PageMargin, 0, PageMargin, 0)
            });
        }
        if (App.Downloads.PersistenceError is { } error) stack.Children.Add(Warning(error));
        var list = _list.Element;
        ((FrameworkElement)list).Margin = new Thickness(PageMargin, 0, PageMargin, 0);
        stack.Children.Add(list);
        return new ScrollViewer { Content = stack };
    }
}
