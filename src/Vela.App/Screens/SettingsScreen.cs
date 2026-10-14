using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Player;

namespace Vela.App;

/// <summary>
/// 设置页（应用内页面，从侧边栏页脚或 Ctrl+, 进入）：外观、首页与详情页、海报、播放、播放器界面、键盘与鼠标、音频与字幕、连接、关于。
/// 每项修改即时写入偏好；主题立即生效，界面偏好在相关页面下次建立时生效，播放偏好的生效时机见 <see cref="PlayerPreferences"/>。
/// 只列出已被界面或播放器读取的偏好；下载、本机能力等分组随对应功能加入。
/// </summary>
internal sealed class SettingsScreen : Screen
{
    public override string Title => "设置";

    protected override UIElement Build()
    {
        _builtConnections = ConnectionState;
        var library = App.LibraryPreferences;
        var player = App.PlayerPreferences;
        return Page(
            Group("外观",
                Card("", "应用主题", "播放器窗口始终为深色。", Choice(
                    [(ElementTheme.Default, "跟随系统"), (ElementTheme.Light, "浅色"), (ElementTheme.Dark, "深色")],
                    App.Theme, value => App.Theme = value, "应用主题"))),
            Group("首页与详情页",
                Card("", "首页轮播", "在首页顶部展示精选内容。", Toggle(library.ShowHero, value => library.ShowHero = value, "首页轮播")),
                Card("", "轮播样式", null, Choice(Titled<ArtworkStyle>(value => value.Title()), library.HeroStyle, value => library.HeroStyle = value, "轮播样式")),
                Card("", "轮播大小", null, Choice(Titled<HeroSize>(value => value.Title()), library.HeroSize, value => library.HeroSize = value, "轮播大小")),
                Card("", "详情页头图", null, Choice(
                    Titled<ArtworkStyle>(value => value.Title()), library.DetailHeaderStyle, value => library.DetailHeaderStyle = value, "详情页头图"))),
            Group("海报",
                Card("", "标题对齐", null, Choice(
                    Titled<TitleAlignment>(value => value.Title()), library.TitleAlignment, value => library.TitleAlignment = value, "标题对齐")),
                Card("", "显示评分", null, Toggle(library.ShowRating, value => library.ShowRating = value, "显示评分")),
                Card("", "显示已看标记", null, Toggle(library.ShowPlayedMark, value => library.ShowPlayedMark = value, "显示已看标记")),
                Card("", "显示未看集数", null, Toggle(library.ShowUnplayedCount, value => library.ShowUnplayedCount = value, "显示未看集数"))),
            Group("播放",
                Card("", "播放内核", "下次起播时生效。", Choice(
                    Titled<PlaybackEngineMode>(value => value.Title()), player.EngineMode, value => player.EngineMode = value, "播放内核")),
                Card("", "mpv 解码方式", "下次起播时生效；系统内核由系统决定。", Choice(
                    Titled<DecodeMode>(value => value.Title()), player.DecodeMode, value => player.DecodeMode = value, "mpv 解码方式")),
                Card("\uE7F4", "mpv 渲染器", "高质量支持杜比视界色彩映射与 HDR 输出；兼容的 GPU 负担更轻。下次起播时生效。", Choice(
                    Titled<MpvRenderer>(value => value.Title()), player.Renderer, value => player.Renderer = value, "mpv 渲染器")),
                Card("\uE706", "HDR 输出", "仅 mpv 高质量渲染器。需要在 Windows 显示设置中开启「使用 HDR」。下次起播时生效。", Choice(
                    Titled<HdrOutputMode>(value => value.Title()), player.HdrOutput, value => player.HdrOutput = value, "HDR 输出")),
                Card("", "从上次进度继续", "关闭后总是从头播放。", Toggle(player.ResumePlayback, value => player.ResumePlayback = value, "从上次进度继续")),
                Card("", "自动播放下一集", "一集结束后倒计时播放下一集。", Toggle(player.AutoPlayNext, value => player.AutoPlayNext = value, "自动播放下一集")),
                Card("", "自动跳过片头", "关闭时只显示「跳过片头」按钮。", Toggle(player.AutoSkipIntro, value => player.AutoSkipIntro = value, "自动跳过片头")),
                Card("", "跳过前先提示", "提示期间可以取消。", Toggle(player.HintBeforeSkip, value => player.HintBeforeSkip = value, "跳过前先提示")),
                Card("", "快退", null, Choice(
                    PlayerPreferences.SeekIntervals.Select(seconds => (seconds, $"{seconds} 秒")), player.SeekBackwardSeconds,
                    value => player.SeekBackwardSeconds = value, "快退")),
                Card("", "快进", null, Choice(
                    PlayerPreferences.SeekIntervals.Select(seconds => (seconds, $"{seconds} 秒")), player.SeekForwardSeconds,
                    value => player.SeekForwardSeconds = value, "快进")),
                Card("", "精准定位", "跳转到确切的帧；关闭时跳到最近的关键帧，远程片源更快。", Toggle(
                    player.PreciseSeek, value => player.PreciseSeek = value, "精准定位")),
                Card("", "预加载下一集", "进度超过该比例时让服务器提前准备下一集，切集更快。", Choice(
                    PlayerPreferences.PreloadOptions.Select(percent => (percent, percent == 0 ? "禁用" : $"{percent}%")), player.PreloadNextPercent,
                    value => player.PreloadNextPercent = value, "预加载下一集"))),
            Group("播放器界面",
                Card("", "控制栏自动隐藏", "指针移出播放器窗口时 1 秒后隐藏。", Choice(
                    PlayerPreferences.AutoHideOptions.Select(seconds => (seconds, seconds == 0 ? "不自动隐藏" : $"{seconds} 秒")), player.AutoHideSeconds,
                    value => player.AutoHideSeconds = value, "控制栏自动隐藏")),
                Card("", "进度条右侧的时间", null, Choice(
                    Titled<ProgressTimeMode>(value => value.Title()), player.ProgressTimeMode, value => player.ProgressTimeMode = value, "进度条右侧的时间")),
                Card("", "拖动进度时的预览", "直接播放时在本地抽取画面；服务器转码的码流暂不支持。", Choice(
                    Titled<ScrubPreviewMode>(value => value.Title()), player.ScrubPreview, value => player.ScrubPreview = value, "拖动进度时的预览")),
                Section("", "OSD 信息显示", "播放时在画面左上角显示的信息。",
                    Row(null, "系统时间", null, Toggle(player.OsdClock, value => player.OsdClock = value, "OSD 系统时间")),
                    Row(null, "帧率", null, Toggle(player.OsdFrameRate, value => player.OsdFrameRate = value, "OSD 帧率")),
                    Row(null, "网速", "整台设备的下行速率。", Toggle(player.OsdNetworkSpeed, value => player.OsdNetworkSpeed = value, "OSD 网速")),
                    Row(null, "倍速", null, Toggle(player.OsdPlaybackSpeed, value => player.OsdPlaybackSpeed = value, "OSD 倍速")),
                    Row(null, "播放时间", null, Toggle(player.OsdPlaybackTime, value => player.OsdPlaybackTime = value, "OSD 播放时间")),
                    Row(null, "CPU 占用", "Vela 进程，多核下可超过 100%。", Toggle(player.OsdCpuUsage, value => player.OsdCpuUsage = value, "OSD CPU 占用")),
                    Row(null, "电量", null, Toggle(player.OsdBattery, value => player.OsdBattery = value, "OSD 电量")),
                    Row(null, "文字背景", null, Toggle(player.OsdTextBackground, value => player.OsdTextBackground = value, "OSD 文字背景")),
                    Row(null, "文字大小", null, Choice(
                        Titled<OsdTextSize>(value => value.Title()), player.OsdTextSize, value => player.OsdTextSize = value, "OSD 文字大小")),
                    Row(null, "贴近窗口边缘", null, Toggle(player.OsdHugEdges, value => player.OsdHugEdges = value, "OSD 贴近窗口边缘"))),
                Section("", "控制栏按钮", "选择播放器里显示哪些按钮与菜单项。",
                    Row(null, "播放 / 暂停", null, Toggle(player.ButtonPlayPause, value => player.ButtonPlayPause = value, "按钮 播放 / 暂停")),
                    Row(null, "快退 / 快进", null, Toggle(player.ButtonSeek, value => player.ButtonSeek = value, "按钮 快退 / 快进")),
                    Row(null, "上一集 / 下一集", null, Toggle(player.ButtonSwitchMedia, value => player.ButtonSwitchMedia = value, "按钮 上一集 / 下一集")),
                    Row(null, "倍速", null, Toggle(player.ButtonSpeed, value => player.ButtonSpeed = value, "按钮 倍速")),
                    Row(null, "章节", "「更多」菜单。", Toggle(player.ButtonChapters, value => player.ButtonChapters = value, "按钮 章节")),
                    Row(null, "截图", "「更多」菜单。", Toggle(player.ButtonScreenshot, value => player.ButtonScreenshot = value, "按钮 截图")),
                    Row(null, "旋转", "「更多」菜单。", Toggle(player.ButtonRotate, value => player.ButtonRotate = value, "按钮 旋转")),
                    Row(null, "小窗与画中画", "「更多」菜单。", Toggle(
                        player.ButtonPictureInPicture, value => player.ButtonPictureInPicture = value, "按钮 小窗与画中画")))),
            Group("键盘与鼠标",
                Card("", "左键单击", null, MouseAction(player.LeftClickAction, value => player.LeftClickAction = value, "左键单击")),
                Card("", "左键双击", null, MouseAction(player.LeftDoubleClickAction, value => player.LeftDoubleClickAction = value, "左键双击")),
                Card("", "右键单击", null, MouseAction(player.RightClickAction, value => player.RightClickAction = value, "右键单击")),
                Card("", "右键双击", null, MouseAction(player.RightDoubleClickAction, value => player.RightDoubleClickAction = value, "右键双击")),
                Card("", "长按 ← 的倍速", "松开恢复；短按仍为快退。", Choice(
                    PlayerPreferences.KeyHoldSpeedOptions.Select(rate => (rate, $"{rate:0.##}×")), player.KeyHoldLeftSpeed,
                    value => player.KeyHoldLeftSpeed = value, "长按 ← 的倍速")),
                Card("", "长按 → 的倍速", "松开恢复；短按仍为快进。", Choice(
                    PlayerPreferences.KeyHoldSpeedOptions.Select(rate => (rate, $"{rate:0.##}×")), player.KeyHoldRightSpeed,
                    value => player.KeyHoldRightSpeed = value, "长按 → 的倍速")),
                Card("", "数字键切换倍速", "0 为 0.5×，1–4 为对应倍速。", Toggle(
                    player.DigitKeysSetSpeed, value => player.DigitKeysSetSpeed = value, "数字键切换倍速"))),
            Group("音频与字幕",
                Card("", "记住音轨", "记住在某部作品中手动选择的音轨语言。", Toggle(
                    player.RememberAudioTrack, value => player.RememberAudioTrack = value, "记住音轨")),
                Card("", "首选音轨语言", null, Language(player.PreferredAudioLanguage, value => player.PreferredAudioLanguage = value, "首选音轨语言")),
                Card("", "杜比全景声直通", "关闭后服务器把 E-AC3 转为 AC3 / AAC。下次起播时生效。", Toggle(
                    player.EnableAtmos, value => player.EnableAtmos = value, "杜比全景声直通")),
                Card("", "多声道原样输出", "关闭后服务器下混为立体声。下次起播时生效。", Toggle(
                    player.NativeAudio, value => player.NativeAudio = value, "多声道原样输出")),
                Card("\uE7F5", "音频直通", "仅 mpv：杜比 / DTS 音轨原样送给功放或回音壁解码。没有接收器时开启会没有声音。下次起播时生效。", Toggle(
                    player.AudioPassthrough, value => player.AudioPassthrough = value, "音频直通")),
                Card("", "记住字幕", "记住在某部作品中手动选择的字幕语言或关闭状态。", Toggle(
                    player.RememberSubtitle, value => player.RememberSubtitle = value, "记住字幕")),
                Card("", "首选字幕语言", "字号与位置在播放器的字幕菜单里调整。", Language(
                    player.PreferredSubtitleLanguage, value => player.PreferredSubtitleLanguage = value, "首选字幕语言"))),
            Group("本机能力", Capabilities()),
            Group("连接",
                Card("", "TMDB", App.Catalog.IsConfigured ? "已配置。发现页、获奖作品与目录详情使用它。" : "未配置：发现页与获奖作品不可用。",
                    ConnectionButton(() => ConnectionDialogs.EditTmdbAsync(App, XamlRoot!))),
                Card("", "MoviePilot", App.Subscriptions.IsConnected ? $"已连接 {App.Subscriptions.Url}" : "订阅与订阅日历；未连接时日历显示 Bangumi 放送。",
                    OpenButton(() => new MoviePilotSettingsScreen())),
                Card("", "Seerr", App.Seerr.Connection(App.Servers.ActiveServer?.Id) is { } seerr
                        ? $"当前服务器已连接 {seerr.Url}"
                        : "每台媒体服务器单独连接；在发现页的作品详情中提交请求。",
                    OpenButton(() => new SeerrSettingsScreen())),
                Card("", "Trakt", App.Trakt.IsConnected ? "已连接，播放时同步观看记录。" : "播放时同步观看记录到 Trakt。",
                    OpenButton(() => new TraktSettingsScreen()))),
            Group("关于",
                Card("", "Vela", $"版本 {typeof(SettingsScreen).Assembly.GetName().Version?.ToString(3) ?? "未知"}", null),
                Shortcuts()));
    }

    /// <summary>连接行右侧的「设置…」按钮：打开对话框，保存或清除后重建本页以更新状态说明。</summary>
    private Button ConnectionButton(Func<Task<bool>> edit)
    {
        var button = new Button { Content = "设置…" };
        button.Click += async (_, _) =>
        {
            if (XamlRoot is not null && await edit()) Refresh();
        };
        return button;
    }

    /// <summary>进入连接设置子页面的按钮；返回设置页时若连接状态有变化，本页重建以更新状态说明（见 <see cref="Appeared"/>）。</summary>
    private Button OpenButton(Func<Screen> screen)
    {
        var button = new Button { Content = "设置…" };
        button.Click += (_, _) => Open(screen());
        return button;
    }

    /// <summary>建立界面时各连接的状态；返回本页时状态变了才重建（重建会回到页面顶部）。</summary>
    private string? _builtConnections;

    private string ConnectionState => string.Join('|',
        App.Catalog.IsConfigured, App.Subscriptions.IsConnected, App.Subscriptions.Url,
        App.Seerr.Connection(App.Servers.ActiveServer?.Id)?.Url, App.Trakt.IsConnected);

    public override void Appeared()
    {
        if (_builtConnections is not null && _builtConnections != ConnectionState) Refresh();
    }

    /// <summary>本机能力：显示器 HDR 状态、系统解码器、mpv 是否可用。只读，进入设置页时读取（不随显示设置实时刷新）。</summary>
    private UIElement[] Capabilities()
    {
        static string Yes(bool? value, string yes, string no) => value is null ? "检测中…" : value.Value ? yes : no;
        var decoders = PlaybackCapabilityProbe.Decoders;
        var hdr = App.WindowHandle != 0 && PlaybackCapabilityProbe.IsHdrDisplay(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(App.WindowHandle));
        return
        [
            Card("\uE7F4", "显示器 HDR", hdr ? "已开启：mpv 高质量渲染器会输出 HDR 信号。" : "未开启：HDR 片源会色调映射为 SDR 显示。", null),
            Card("\uE8B2", "系统 HEVC 解码器", Yes(decoders?.Hevc, "已安装：系统内核可直接播放 HEVC。", "未安装：系统内核播放 HEVC 时由服务器转码（可在应用商店安装「HEVC 视频扩展」）。"), null),
            Card("\uE8B2", "系统 AV1 解码器", Yes(decoders?.Av1, "已安装：系统内核可直接播放 AV1。", "未安装：系统内核播放 AV1 时由服务器转码（可在应用商店安装「AV1 视频扩展」）。"), null),
            Card("\uE768", "mpv 内核", MpvEngine.IsAvailable ? "可用：直放各种容器与编码，支持 HDR 色调映射与杜比视界映射（高质量渲染器）。" : "缺少 libmpv，只能使用系统内核。", null)
        ];
    }

    private static IEnumerable<(T Value, string Title)> Titled<T>(Func<T, string> title) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => (value, title(value)));

    private static ComboBox MouseAction(MouseClickAction current, Action<MouseClickAction> set, string name) =>
        Choice(Titled<MouseClickAction>(value => value.Title()), current, set, name);

    private static ComboBox Language(string current, Action<string> set, string name) =>
        Choice(PlayerPreferences.LanguageOptions.Select(option => (option.Code, option.Title)), current, set, name);

    /// <summary>一个分组：小标题 + 若干行。</summary>
    private StackPanel Group(string title, params UIElement[] rows)
    {
        var heading = new TextBlock { Text = title, Style = VelaStyles.BodyStrong, Margin = new Thickness(0, 0, 0, VelaTheme.SpacingXS) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var group = new StackPanel { Spacing = VelaTheme.SpacingXS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        group.Children.Add(heading);
        foreach (var row in rows) group.Children.Add(row);
        return group;
    }

    /// <summary>一行设置：图标、标题与说明在左，控件在右。</summary>
    /// <param name="control">右侧的控件；null 为只读信息行。</param>
    private static Border Card(string glyph, string title, string? description, FrameworkElement? control) =>
        new() { Style = VelaStyles.SettingsCard, Child = Row(glyph, title, description, control) };

    /// <summary>可折叠的一组设置：标题行与 <see cref="Card"/> 相同，展开后是若干不带图标的行。</summary>
    private static Expander Section(string glyph, string title, string? description, params Grid[] rows)
    {
        var body = new StackPanel { Spacing = VelaTheme.SpacingM };
        foreach (var row in rows) body.Children.Add(row);
        var section = new Expander
        {
            Header = Row(glyph, title, description, null), Content = body, MinHeight = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        // 标题是一组元素，展开按钮本身没有可读名称，须另行给出。
        AutomationProperties.SetName(section, title);
        return section;
    }

    /// <param name="glyph">行首图标；null 为不带图标（折叠分组里的行）。</param>
    private static Grid Row(string? glyph, string title, string? description, FrameworkElement? control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = VelaStyles.Body });
        if (description is not null) text.Children.Add(new TextBlock { Text = description, Style = VelaStyles.CaptionSecondary });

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

    /// <summary>下拉选择；选择后立即调用 <paramref name="set"/>。当前值不在选项里（旧版本写入的值）时不选中任何项。</summary>
    private static ComboBox Choice<T>(IEnumerable<(T Value, string Title)> options, T current, Action<T> set, string name) where T : notnull
    {
        var items = options.ToList();
        var box = new ComboBox { MinWidth = 160, ItemsSource = items.Select(option => option.Title).ToList() };
        box.SelectedIndex = items.FindIndex(option => EqualityComparer<T>.Default.Equals(option.Value, current));
        AutomationProperties.SetName(box, name);
        // 在设置初始选中项之后再订阅，避免建立界面时回写偏好。
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) set(items[box.SelectedIndex].Value);
        };
        return box;
    }

    private static ToggleSwitch Toggle(bool current, Action<bool> set, string name)
    {
        // MinWidth 置 0 去掉开关默认的 154 占位，使其贴近行的右缘。
        var toggle = new ToggleSwitch { IsOn = current, MinWidth = 0 };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return toggle;
    }

    /// <summary>键盘快捷键一览（可折叠）。与主窗口根元素的快捷键、卡片与播放器的按键处理保持一致。</summary>
    private static Expander Shortcuts()
    {
        (string Keys, string Action)[] window =
        [
            ("Ctrl+1 – 5", "切换到首页、我的媒体、收藏、发现、订阅"),
            ("Ctrl+F / Ctrl+E", "搜索"),
            ("Ctrl+,", "设置"),
            ("Alt+← / Alt+→", "返回 / 前进（鼠标侧键同）"),
            ("Ctrl+Shift+S", "显示或隐藏侧边栏"),
            ("Enter", "打开选中的条目"),
            ("空格", "播放选中的条目"),
            ("Shift+F10 / 菜单键", "打开条目菜单")
        ];
        (string Keys, string Action)[] player =
        [
            ("空格", "播放 / 暂停"),
            ("← / →", "快退 / 快进"),
            ("Ctrl+← / Ctrl+→", "上一集 / 下一集"),
            ("M", "静音"),
            ("F", "全屏"),
            ("Ctrl+Shift+S", "截图"),
            ("Esc", "退出全屏或关闭播放器")
        ];

        var body = new StackPanel { Spacing = VelaTheme.SpacingL };
        foreach (var (title, rows) in ((string, (string Keys, string Action)[])[])[("主窗口", window), ("播放器", player)])
        {
            var table = new Grid { ColumnSpacing = VelaTheme.SpacingXL, RowSpacing = VelaTheme.SpacingS };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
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
            Header = Row("", "键盘快捷键", null, null), Content = body, MinHeight = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(shortcuts, "键盘快捷键");
        return shortcuts;
    }
}
