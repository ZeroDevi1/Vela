using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Player;
using Windows.System;

namespace Vela.App;

/// <summary>
/// 设置首页（应用内页面，按 specs/ia-and-settings.md §2 统一为 7/8 大分组）：
/// 服务器、播放（7 个固定子入口 + 本机能力摘要）、连接、存储、通用、隐私、关于。
/// 主导航已常驻露出「发现」「订阅」，因此不再重复显示「探索」分组。
/// </summary>
internal sealed class SettingsScreen : Screen
{
    private string? _builtState;
    private long? _cacheBytes;
    private bool _clearingCache;
    private bool _isAdmin;
    private string? _adminServerId;
    private double _savedScrollOffset;
    private TextBlock? _updateDescription;
    private Border? _updateActionHost;

    public override string Title => "设置";

    private string SnapshotState => string.Join('|',
        App.Servers.ActiveServer?.Id, App.Servers.Servers.Count, App.Privacy.UnlockedServerIds.Count,
        App.Downloads.Records.Count, App.Catalog.IsConfigured, App.Subscriptions.IsConnected, App.Subscriptions.Url,
        App.Seerr.Connection(App.Servers.ActiveServer?.Id)?.Url, App.Trakt.IsConnected);

    public override void Appeared()
    {
        App.UpdateChecker.StateChanged += OnUpdateStateChanged;
        if (_builtState is not null && _builtState != SnapshotState) Refresh();
        _ = LoadCacheUsageAsync();
        _ = LoadAdminAsync();
    }

    public override void Disappeared()
    {
        App.UpdateChecker.StateChanged -= OnUpdateStateChanged;
    }

    private void OnUpdateStateChanged()
    {
        // 就地刷新「检查更新」卡片的说明文字与按钮/进度条，绝不重建整页 ScrollViewer，避免页面跳回顶部。
        if (_updateDescription is not null && _updateActionHost is not null)
        {
            var (desc, control) = BuildUpdateControl(App.UpdateChecker.State);
            _updateDescription.Text = $"版本 {AppUpdateChecker.CurrentVersion} · {desc}";
            _updateActionHost.Child = control;
            return;
        }
        Refresh();
    }

    private async Task LoadCacheUsageAsync()
    {
        var bytes = await App.Images.DiskUsageAsync();
        if (_cacheBytes == bytes) return;
        _cacheBytes = bytes;
        Refresh();
    }

    private async Task LoadAdminAsync()
    {
        var active = App.Servers.ActiveServer;
        if (active is null || !App.IsActiveServerAccessible || App.ActiveClient is not { } client)
        {
            if (_isAdmin)
            {
                _isAdmin = false;
                _adminServerId = null;
                Refresh();
            }
            return;
        }
        if (_adminServerId == active.Id) return;
        _adminServerId = active.Id;
        try
        {
            var isAdmin = await client.IsAdministratorAsync();
            if (_adminServerId != active.Id) return;
            if (_isAdmin != isAdmin)
            {
                _isAdmin = isAdmin;
                Refresh();
            }
        }
        catch (Vela.Network.ApiException)
        {
            _isAdmin = false;
        }
    }

    protected override UIElement Build()
    {
        _builtState = SnapshotState;
        var scroller = Page(
            SettingsUi.Group(PageMargin, "服务器", BuildServerRows()),
            SettingsUi.Group(PageMargin, "播放", BuildPlaybackGroup()),
            SettingsUi.Group(PageMargin, "连接 / 外部服务", BuildConnectionRows()),
            SettingsUi.Group(PageMargin, "存储", BuildStorageRows()),
            SettingsUi.Group(PageMargin, "通用", BuildGeneralRows()),
            SettingsUi.Group(PageMargin, "隐私", BuildPrivacyRows()),
            SettingsUi.Group(PageMargin, "关于", BuildAboutRows()));
        scroller.ViewChanged += (_, _) => _savedScrollOffset = scroller.VerticalOffset;
        if (_savedScrollOffset > 1)
        {
            var restore = _savedScrollOffset;
            scroller.Loaded += (_, _) => scroller.ChangeView(null, restore, null, disableAnimation: true);
        }
        return scroller;
    }

    private UIElement[] BuildServerRows()
    {
        var rows = new List<UIElement>();
        var activeId = App.Servers.ActiveServer?.Id;
        foreach (var server in App.Servers.Servers)
        {
            var isActive = server.Id == activeId;
            var subtitle = string.Join(" · ", new[]
            {
                isActive ? "当前服务器" : server.Kind.DisplayName(),
                LineRouting.DisplayName(server.ActiveLine),
                server.IsPrivate ? (App.Privacy.IsUnlocked(server.Id) ? "私密（已解锁）" : "私密") : null
            }.Where(part => !string.IsNullOrEmpty(part)));

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
            if (!isActive)
            {
                var activate = new Button { Content = "切换" };
                activate.Click += (_, _) =>
                {
                    App.Servers.Activate(server.Id);
                    Refresh();
                };
                actions.Children.Add(activate);
            }
            var edit = new Button { Content = "编辑" };
            var serverId = server.Id;
            edit.Click += (_, _) => Context.History.Push<ServerEditPage>(Context, serverId);
            actions.Children.Add(edit);

            rows.Add(SettingsUi.Card(server.IsPrivate ? "\uE72E" : "\uE977", server.DisplayName, subtitle, actions));
        }

        var add = new Button { Content = "添加服务器…", Style = VelaStyles.AccentButton };
        add.Click += async (_, _) =>
        {
            if (XamlRoot is null) return;
            await new AddServerDialog(App) { XamlRoot = XamlRoot, RequestedTheme = App.Theme }.ShowAsync();
            Refresh();
        };
        rows.Add(SettingsUi.Card("\uE710", "添加服务器", null, add));

        if (_isAdmin && App.Servers.ActiveServer is { } adminServer)
        {
            rows.Add(SettingsUi.NavCard("\uE7EF", "服务器管理", adminServer.DisplayName,
                () => Open(new ServerAdminScreen(adminServer.Id))));
        }
        return [.. rows];
    }

    private UIElement[] BuildPlaybackGroup()
    {
        var decoders = PlaybackCapabilityProbe.Decoders;
        var hdr = App.WindowHandle != 0 && PlaybackCapabilityProbe.IsHdrDisplay(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(App.WindowHandle));
        var engineSummary = MpvEngine.IsAvailable ? "mpv 可用" : "仅系统内核";
        var hdrSummary = hdr ? "HDR" : "SDR";
        var audioSummary = PlaybackCapabilityProbe.MaxAudioChannels is { } ch ? $"{ch} 声道" : "默认音频";

        return
        [
            SettingsUi.Section("\uE7F4", "本机播放能力", $"{engineSummary} · {hdrSummary} · {audioSummary}",
                SettingsUi.Row(null, "mpv 内核", MpvEngine.IsAvailable ? "可用" : "缺少 libmpv-2.dll", null),
                SettingsUi.Row(null, "GPU / CPU 解码能力", PlaybackCapabilityProbe.HardwareDecodeSummary(), null),
                SettingsUi.Row(null, "显示器 HDR", hdr ? "已开启" : "SDR", null),
                SettingsUi.Row(null, "系统 HEVC / AV1 解码器", decoders is null ? "检测中…" : $"HEVC {(decoders.Hevc ? "已安装" : "未安装")} · AV1 {(decoders.Av1 ? "已安装" : "未安装")}", null),
                SettingsUi.Row(null, "默认音频端点", PlaybackCapabilityProbe.AudioEndpointSummary(), null)),
            // 按 specs/ia-and-settings.md §2.3 固定顺序排列 7 个子入口：
            SettingsUi.NavCard("\uE768", "播放设置", null, () => Open(new PlaybackSettingsScreen())),
            SettingsUi.NavCard("\uE714", "视频设置", null, () => Open(new VideoSettingsScreen())),
            SettingsUi.NavCard("\uE8D6", "音频设置", null, () => Open(new AudioSettingsScreen())),
            SettingsUi.NavCard("\uED1E", "字幕设置", null, () => Open(new SubtitleSettingsScreen())),
            SettingsUi.NavCard("\uE962", "键鼠与触控手势", null, () => Open(new InputSettingsScreen())),
            SettingsUi.NavCard("\uE771", "界面偏好", null, () => Open(new InterfaceSettingsScreen())),
            SettingsUi.NavCard("\uE8A9", "媒体库配置", null, () => Open(new LibrarySettingsScreen()))
        ];
    }

    private UIElement[] BuildConnectionRows()
    {
        var activeSeerr = App.Seerr.Connection(App.Servers.ActiveServer?.Id);
        return
        [
            ConnectionCard("\uE774", "TMDB", null,
                App.Catalog.IsConfigured ? "已配置" : "未配置", App.Catalog.IsConfigured,
                async () => { if (XamlRoot is not null && await ConnectionDialogs.EditTmdbAsync(App, XamlRoot)) Refresh(); }),
            ConnectionCard("\uE8A4", "MoviePilot", App.Subscriptions.IsConnected ? App.Subscriptions.Url : null,
                App.Subscriptions.IsConnected ? "已连接" : "未连接", App.Subscriptions.IsConnected,
                () => { Open(new MoviePilotSettingsScreen()); return Task.CompletedTask; }),
            ConnectionCard("\uE724", "Seerr", activeSeerr?.Url,
                activeSeerr is not null ? "已连接" : "未连接", activeSeerr is not null,
                () => { Open(new SeerrSettingsScreen()); return Task.CompletedTask; }),
            ConnectionCard("\uE895", "Trakt", null,
                App.Trakt.IsConnected ? "已连接" : "未连接", App.Trakt.IsConnected,
                () => { Open(new TraktSettingsScreen()); return Task.CompletedTask; })
        ];
    }

    private static Border ConnectionCard(string glyph, string title, string? description, string status, bool connected, Func<Task> open)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                connected ? "SystemFillColorSuccessBackgroundBrush" : "ControlFillColorSecondaryBrush"],
            Child = new TextBlock
            {
                Text = status,
                Style = VelaStyles.Caption,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                    connected ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush"]
            }
        };
        var button = new Button { Content = "设置…" };
        button.Click += async (_, _) => await open();
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { badge, button } };
        return SettingsUi.Card(glyph, title, description, right);
    }

    private UIElement[] BuildStorageRows()
    {
        var completed = App.Downloads.Records.Count(record => record.State == DownloadState.Completed);
        var total = App.Downloads.Records.Count;
        var downloadSubtitle = total == 0 ? "暂无离线下载条目。" : $"已下载 {completed} 项（共 {total} 项记录）。";

        var limitOptions = ImageCache.DiskLimitOptions.Select(bytes => (bytes, DownloadText.Bytes(bytes))).ToList();
        var clearButton = new Button { Content = _clearingCache ? "清理中…" : "清理缓存", IsEnabled = !_clearingCache };
        clearButton.Click += async (_, _) =>
        {
            _clearingCache = true;
            Refresh();
            await App.Images.RemoveAllAsync();
            RemoteImage.ClearMemory();
            _cacheBytes = await App.Images.DiskUsageAsync();
            _clearingCache = false;
            Refresh();
        };
        var cacheControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = VelaTheme.SpacingS,
            Children =
            {
                SettingsUi.Choice(limitOptions, App.Images.DiskLimit, value =>
                {
                    App.Images.DiskLimit = value;
                    _ = App.Images.TrimAsync();
                }, "图片缓存上限"),
                clearButton
            }
        };
        var usageText = _cacheBytes is { } used ? $"当前占用 {DownloadText.Bytes(used)}（上限 {DownloadText.Bytes(App.Images.DiskLimit)}）。" : "正在统计图片缓存占用…";

        return
        [
            SettingsUi.NavCard("\uE896", "离线下载", downloadSubtitle, () => Open(new DownloadsScreen())),
            SettingsUi.Card("\uE701", "仅非计费网络下载", null,
                SettingsUi.Toggle(App.WifiOnlyDownloads, value => App.WifiOnlyDownloads = value, "仅非计费网络下载")),
            SettingsUi.Card("\uEB9F", "图片缓存", usageText, cacheControls)
        ];
    }

    private UIElement[] BuildGeneralRows()
    {
        var timeoutOptions = AppModel.TimeoutOptions.Select(seconds => (seconds, $"{seconds} 秒")).ToList();
        return
        [
            SettingsUi.Card("\uE790", "外观主题", null, SettingsUi.Choice(
                [(ElementTheme.Default, "跟随系统"), (ElementTheme.Light, "浅色"), (ElementTheme.Dark, "深色")],
                App.Theme, value => App.Theme = value, "外观主题")),
            SettingsUi.Card("\uE771", "跟随系统强调色", null,
                SettingsUi.Toggle(App.FollowSystemAccent, value => App.FollowSystemAccent = value, "跟随系统强调色")),
            SettingsUi.Card("\uE823", "网络请求超时", null,
                SettingsUi.Choice(timeoutOptions, App.RequestTimeoutSeconds, value => App.RequestTimeoutSeconds = value, "网络请求超时")),
            SettingsUi.Card("\uF2B7", "应用语言", "简体中文", null)
        ];
    }

    private UIElement[] BuildPrivacyRows()
    {
        var unlocked = App.Privacy.UnlockedServerIds.Count;
        var lockButton = new Button { Content = "立即锁定", IsEnabled = unlocked > 0 };
        lockButton.Click += (_, _) =>
        {
            App.Privacy.LockAll();
            Refresh();
        };
        var desc = unlocked > 0
            ? $"已解锁 {unlocked} 台，锁定后需重新验证"
            : "已全部锁定";
        return [SettingsUi.Card("\uE72E", "私密服务器", desc, lockButton)];
    }

    private UIElement[] BuildAboutRows()
    {
        var state = App.UpdateChecker.State;
        var (desc, action) = BuildUpdateControl(state);
        _updateDescription = new TextBlock
        {
            Text = $"版本 {AppUpdateChecker.CurrentVersion} · {desc}",
            Style = VelaStyles.CaptionSecondary,
            TextWrapping = TextWrapping.Wrap
        };
        _updateActionHost = new Border { Child = action, VerticalAlignment = VerticalAlignment.Center };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Vela for Windows", Style = VelaStyles.Body });
        text.Children.Add(_updateDescription);
        var updateRow = new Grid { ColumnSpacing = VelaTheme.SpacingL };
        updateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        updateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        updateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        updateRow.Children.Add(new FontIcon { Glyph = "\uE946", FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(text, 1);
        updateRow.Children.Add(text);
        _updateActionHost.Margin = new Thickness(VelaTheme.SpacingL, 0, 0, 0);
        Grid.SetColumn(_updateActionHost, 2);
        updateRow.Children.Add(_updateActionHost);
        var updateCard = new Border { Style = VelaStyles.SettingsCard, Child = updateRow };

        var homepage = new Button { Content = "打开主页" };
        homepage.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri("https://github.com/ZeroDevi1/Vela"));
        return
        [
            updateCard,
            SettingsUi.Card("\uE774", "项目主页与开源协议", "ZeroDevi1/Vela · 遵循 GNU General Public License v3.0 (GPLv3)。", homepage),
            Shortcuts()
        ];
    }

    private (string Description, FrameworkElement Control) BuildUpdateControl(AppUpdateState state)
    {
        switch (state)
        {
            case AppUpdateState.Checking:
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                panel.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
                panel.Children.Add(new TextBlock { Text = "正在检查…", Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center });
                return ("正在查询 GitHub Releases (windows-v*)…", panel);
            case AppUpdateState.UpToDate upToDate:
                var recheck = new Button { Content = "重新检查" };
                recheck.Click += (_, _) => _ = App.UpdateChecker.CheckAsync();
                return ($"已是最新版本（{upToDate.Current}）。", recheck);
            case AppUpdateState.Available available:
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
                if (available.InstallerUrl is not null)
                {
                    var download = new Button { Content = $"下载并安装 {available.Latest}", Style = VelaStyles.AccentButton };
                    download.Click += (_, _) => _ = App.UpdateChecker.DownloadAndInstallAsync(available);
                    buttons.Children.Add(download);
                }
                var openRelease = new Button
                {
                    Content = available.InstallerUrl is not null ? "发行说明" : $"前往下载 {available.Latest}",
                    Style = available.InstallerUrl is not null ? null : VelaStyles.AccentButton
                };
                openRelease.Click += (_, _) => _ = Launcher.LaunchUriAsync(available.ReleaseUrl);
                buttons.Children.Add(openRelease);
                return ($"发现新版本 {available.Latest}。", buttons);
            case AppUpdateState.Downloading downloading:
                var downloadingPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
                downloadingPanel.Children.Add(new ProgressBar
                {
                    Width = 120, Minimum = 0, Maximum = 100, Value = Math.Round(downloading.Progress * 100),
                    IsIndeterminate = downloading.Progress <= 0, VerticalAlignment = VerticalAlignment.Center
                });
                downloadingPanel.Children.Add(new TextBlock
                {
                    Text = downloading.Progress > 0 ? $"{downloading.Progress * 100:0}%" : "连接中…",
                    Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center
                });
                return ($"正在下载 v{downloading.Latest} 安装包…", downloadingPanel);
            case AppUpdateState.Failed failed:
                var retry = new Button { Content = "重试" };
                retry.Click += (_, _) => _ = App.UpdateChecker.CheckAsync();
                return ($"检查失败：{failed.Message}", retry);
            default:
                var check = new Button { Content = "检查更新" };
                check.Click += (_, _) => _ = App.UpdateChecker.CheckAsync();
                return ("查询最新 Windows 发行版。", check);
        }
    }

    private static Expander Shortcuts()
    {
        (string Keys, string Action)[] window =
        [
            ("Ctrl+1 – 5", "切换到首页、我的媒体、收藏、发现、订阅"),
            ("Ctrl+F / Ctrl+E", "聚焦搜索"),
            ("Ctrl+,", "打开设置"),
            ("Alt+← / Alt+→", "返回 / 前进（鼠标侧键同）"),
            ("Ctrl+Shift+S", "显示或隐藏侧边栏"),
            ("Enter", "打开选中的条目"),
            ("空格", "播放选中的条目"),
            ("Shift+F10 / 菜单键", "打开条目菜单")
        ];
        (string Keys, string Action)[] player =
        [
            ("空格", "播放 / 暂停"),
            ("← / →", "短按快退 / 快进，长按临时倍速"),
            ("Ctrl+← / Ctrl+→", "上一集 / 下一集"),
            ("[ / ] / \\", "减慢 / 加快 / 恢复正常倍速"),
            ("M", "静音"),
            ("F / F11", "切换全屏"),
            ("Ctrl+Alt+T", "窗口置顶 / 取消置顶"),
            ("Ctrl+Alt+P", "置顶小窗（或由「更多」进入）"),
            ("Ctrl+Alt+Shift+P", "系统画中画 (CompactOverlay)"),
            ("Ctrl+Shift+S", "截图"),
            ("WASD / 滚轮 / R", "VR 转平面下旋转视角、缩放 FOV 与重置"),
            ("Esc", "关闭弹出面板、退出全屏或关闭播放器")
        ];

        var body = new StackPanel { Spacing = VelaTheme.SpacingL };
        foreach (var (title, rows) in ((string, (string Keys, string Action)[])[])[("主窗口", window), ("播放器", player)])
        {
            var table = new Grid { ColumnSpacing = VelaTheme.SpacingXL, RowSpacing = VelaTheme.SpacingS };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var index = 0; index < rows.Length; index++)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var keys = new TextBlock { Text = rows[index].Keys, Style = VelaStyles.BodyStrong };
                var action = new TextBlock { Text = rows[index].Action, Style = VelaStyles.BodySecondary };
                Grid.SetRow(keys, index);
                Grid.SetRow(action, index);
                Grid.SetColumn(action, 1);
                table.Children.Add(keys);
                table.Children.Add(action);
            }
            body.Children.Add(new StackPanel { Spacing = VelaTheme.SpacingS, Children = { new TextBlock { Text = title, Style = VelaStyles.CaptionSecondary }, table } });
        }
        var shortcuts = new Expander
        {
            Header = SettingsUi.Row("\uE765", "键盘快捷键一览", null, null),
            Content = body,
            MinHeight = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(shortcuts, "键盘快捷键一览");
        return shortcuts;
    }
}

/// <summary>设置主页与 7 个子页共用的 WinUI 3 SettingsCard / Expander 构建辅助。</summary>
internal static class SettingsUi
{
    public static StackPanel Group(double margin, string title, params UIElement[] rows)
    {
        var heading = new TextBlock { Text = title, Style = VelaStyles.BodyStrong, Margin = new Thickness(0, 0, 0, VelaTheme.SpacingXS) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var group = new StackPanel { Spacing = VelaTheme.SpacingXS, Margin = new Thickness(margin, 0, margin, 0) };
        group.Children.Add(heading);
        foreach (var row in rows) group.Children.Add(row);
        return group;
    }

    public static Border Card(string glyph, string title, string? description, FrameworkElement? control) =>
        new() { Style = VelaStyles.SettingsCard, Child = Row(glyph, title, description, control) };

    /// <summary>可整行点击进入二级子页的 SettingsCard（带右侧 > 指示）。</summary>
    public static Button NavCard(string glyph, string title, string? description, Action open)
    {
        var chevron = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 12,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        var button = new Button
        {
            Style = VelaStyles.SubtleButton,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Content = Card(glyph, title, description, chevron)
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    public static Expander Section(string glyph, string title, string? description, params Grid[] rows)
    {
        var body = new StackPanel { Spacing = VelaTheme.SpacingM };
        foreach (var row in rows) body.Children.Add(row);
        var section = new Expander
        {
            Header = Row(glyph, title, description, null),
            Content = body,
            MinHeight = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(section, title);
        return section;
    }

    public static Grid Row(string? glyph, string title, string? description, FrameworkElement? control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = VelaStyles.Body });
        if (description is not null) text.Children.Add(new TextBlock { Text = description, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap });

        var row = new Grid { ColumnSpacing = glyph is null ? 0 : VelaTheme.SpacingL };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph is not null) row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(VelaTheme.SpacingL, 0, 0, 0);
            Grid.SetColumn(control, 2);
            row.Children.Add(control);
        }
        return row;
    }

    public static IEnumerable<(T Value, string Title)> Titled<T>(Func<T, string> title) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => (value, title(value)));

    public static ComboBox Choice<T>(IEnumerable<(T Value, string Title)> options, T current, Action<T> set, string name) where T : notnull
    {
        var items = options.ToList();
        var box = new ComboBox { MinWidth = 170, ItemsSource = items.Select(option => option.Title).ToList() };
        box.SelectedIndex = items.FindIndex(option => EqualityComparer<T>.Default.Equals(option.Value, current));
        AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) set(items[box.SelectedIndex].Value);
        };
        return box;
    }

    public static ToggleSwitch Toggle(bool current, Action<bool> set, string name)
    {
        var toggle = new ToggleSwitch { IsOn = current, MinWidth = 0 };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return toggle;
    }

    public static ComboBox Language(string current, Action<string> set, string name) =>
        Choice(PlayerPreferences.LanguageOptions.Select(option => (option.Code, option.Title)), current, set, name);
}
