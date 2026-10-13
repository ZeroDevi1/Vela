using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Data;
using Vela.DesignSystem;

namespace Vela.App;

/// <summary>
/// 设置页（应用内页面，从侧边栏页脚或 Ctrl+, 进入）：外观、首页与详情页、海报、关于。
/// 每项修改即时写入偏好；界面偏好在相关页面下次建立时生效，主题立即生效。
/// 播放、字幕、下载等其余分组随设置功能（对齐计划 W7）加入。
/// </summary>
internal sealed class SettingsScreen : Screen
{
    public override string Title => "设置";

    protected override UIElement Build()
    {
        var library = App.LibraryPreferences;
        return Page(
            Group("外观",
                Card("", "应用主题", "播放器窗口始终为深色。", Choice(
                    [(ElementTheme.Default, "跟随系统"), (ElementTheme.Light, "浅色"), (ElementTheme.Dark, "深色")],
                    App.Theme, value => App.Theme = value, "应用主题"))),
            Group("首页与详情页",
                Card("", "首页轮播", "在首页顶部展示精选内容。", Toggle(library.ShowHero, value => library.ShowHero = value, "首页轮播")),
                Card("", "轮播样式", null, Choice(
                    Enum.GetValues<ArtworkStyle>().Select(value => (value, value.Title())), library.HeroStyle, value => library.HeroStyle = value, "轮播样式")),
                Card("", "轮播大小", null, Choice(
                    Enum.GetValues<HeroSize>().Select(value => (value, value.Title())), library.HeroSize, value => library.HeroSize = value, "轮播大小")),
                Card("", "详情页头图", null, Choice(
                    Enum.GetValues<ArtworkStyle>().Select(value => (value, value.Title())), library.DetailHeaderStyle,
                    value => library.DetailHeaderStyle = value, "详情页头图"))),
            Group("海报",
                Card("", "标题对齐", null, Choice(
                    Enum.GetValues<TitleAlignment>().Select(value => (value, value.Title())), library.TitleAlignment,
                    value => library.TitleAlignment = value, "标题对齐")),
                Card("", "显示评分", null, Toggle(library.ShowRating, value => library.ShowRating = value, "显示评分")),
                Card("", "显示已看标记", null, Toggle(library.ShowPlayedMark, value => library.ShowPlayedMark = value, "显示已看标记")),
                Card("", "显示未看集数", null, Toggle(library.ShowUnplayedCount, value => library.ShowUnplayedCount = value, "显示未看集数"))),
            Group("关于",
                Card("", "Vela", $"版本 {typeof(SettingsScreen).Assembly.GetName().Version?.ToString(3) ?? "未知"}", null),
                Shortcuts()));
    }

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

    private static Grid Row(string glyph, string title, string? description, FrameworkElement? control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = VelaStyles.Body });
        if (description is not null) text.Children.Add(new TextBlock { Text = description, Style = VelaStyles.CaptionSecondary });

        var row = new Grid { ColumnSpacing = VelaTheme.SpacingL };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            row.Children.Add(control);
        }
        return row;
    }

    /// <summary>下拉选择；选择后立即调用 <paramref name="set"/>。</summary>
    private static ComboBox Choice<T>(IEnumerable<(T Value, string Title)> options, T current, Action<T> set, string name) where T : struct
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
        return new Expander
        {
            Header = Row("", "键盘快捷键", null, null), Content = body, MinHeight = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }
}
