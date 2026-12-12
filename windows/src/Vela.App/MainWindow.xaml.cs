using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;

namespace Vela.App;

/// <summary>
/// 主窗口外壳：标题栏（返回、窗格开关、搜索、服务器菜单）、侧边栏（服务器、浏览标签）、每个标签各自的导航栈、
/// 没有服务器时的引导页、私密服务器门控与线路切换提示。导航快捷键挂在根元素上。只做展示与命令，数据来自 <see cref="AppModel"/>。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppModel _model;
    /// <summary>已访问标签的导航记录；未访问的标签不创建页面，避免启动时加载所有页面。</summary>
    private readonly Dictionary<AppTab, NavigationHistory> _histories = [];
    private readonly Dictionary<AppTab, NavigationViewItem> _tabItems = [];
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private AppTab _selectedTab = AppTab.Home;
    /// <summary>侧边栏数量请求的取消源；切换服务器或标签时取消上一次。</summary>
    private CancellationTokenSource? _countsSource;
    /// <summary>上一次同步时的当前服务器与线路标识，用于识别服务器或线路切换。</summary>
    private string? _lastServerSessionKey;
    /// <summary>搜索标签的根页面；首次搜索时创建。标题栏搜索框的输入转交给它。</summary>
    private SearchScreen? _searchScreen;
    /// <summary>上一次为服务器按钮登记的可点区域（物理像素）；未登记时为默认值。</summary>
    private Windows.Graphics.RectInt32 _serverButtonRegion;
    /// <summary>服务器按钮可点区域的核对已排入调度队列、尚未执行。</summary>
    private bool _serverButtonCheckQueued;
    /// <summary>侧边栏各服务器项的展开态元素与折叠态图标；随窗格开关动态切换，消除小方图割裂感。</summary>
    private readonly List<(NavigationViewItem Item, FrameworkElement ExpandedAvatar, TextBlock Subtitle, IconElement CompactIcon)> _serverRows = [];
    private readonly Dictionary<AppTab, int?> _tabBadgeCounts = [];
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private Windows.Graphics.RectInt32? _lastNormalBounds;

    public MainWindow(AppModel model)
    {
        _model = model;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // 标题栏含搜索框，用 48 DIP 的高标题栏，系统按钮随之同高。
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        _model.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);

        // 鼠标侧键：已处理的事件也要收到（卡片等控件会先处理按下）。
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), handledEventsToo: true);
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            if (_model.LineRouter.Notice is not null) _model.LineRouter.DismissNotice();
            else NoticeBar.IsOpen = false;
        };

        _model.Servers.PropertyChanged += (_, _) => SyncShell();
        _model.Privacy.PropertyChanged += (_, _) => SyncShell();
        _model.Network.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(NetworkStatus.IsOnline)) SyncOfflineShell();
        };
        _model.LineRouter.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(LineRouter.Notice)) ShowNotice(_model.LineRouter.Notice);
        };
        _model.NoticeRequested += ShowAppNotice;
        Activated += OnActivated;
        // Ctrl+,（VK_OEM_COMMA = 188，没有对应的 VirtualKey 名称，无法写在 XAML 里）。
        var settingsAccelerator = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = (Windows.System.VirtualKey)188 };
        settingsAccelerator.Invoked += (_, args) =>
        {
            SelectTab(AppTab.Settings);
            args.Handled = true;
        };
        Root.KeyboardAccelerators.Add(settingsAccelerator);
        _model.ThemeChanged += ApplyTheme;
        _model.AccentChanged += ApplyAccent;
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_model.FollowSystemAccent) ApplyAccent();
        });
        // 「跟随系统」时系统主题变化不经过 ApplyTheme。
        Root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        VelaBrandAccent.Apply(Application.Current.Resources, _model.FollowSystemAccent);
        ApplyTheme();
        // 窗格收起为图标栏时隐藏服务器项副标题与数字角标（避免图标栏角标压住图标）。
        Nav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) =>
        {
            UpdateServerSubtitles();
            UpdateTabBadgesVisibility();
        });
        AppWindow.Changed += (_, _) =>
        {
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
            {
                _lastNormalBounds = new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            }
        };
        Closed += (_, _) =>
        {
            _model.NoticeRequested -= ShowAppNotice;
            WindowBoundsStore.Save(AppWindow, _model.Preferences, "main", _lastNormalBounds);
            _countsSource?.Cancel();
        };
        // 任意布局变化后核对一次：TitleBar 控件重算可点区域时会丢掉这里追加的矩形。
        // 控件在同一轮布局事件里重设区域，先后顺序不定，所以排到本轮事件处理完之后再核对；已排队时不重复排。
        AppTitleBar.LayoutUpdated += (_, _) =>
        {
            if (_serverButtonCheckQueued) return;
            _serverButtonCheckQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _serverButtonCheckQueued = false;
                KeepServerButtonClickable();
            });
        };

        BuildSidebar();
        SyncShell();
        // 恢复上次窗口大小、位置与最大化状态；首次启动按舒适默认尺寸居中显示，不再强制全屏/最大化。
        WindowBoundsStore.Restore(AppWindow, _model.Preferences, "main", 1360, 840);
    }

    // 外壳状态

    /// <summary>服务器列表、当前服务器或解锁状态变化后，统一刷新引导页、侧边栏、门控与数量。</summary>
    private void SyncShell()
    {
        var servers = _model.Servers;
        var hasServers = servers.Servers.Count > 0;
        Onboarding.Visibility = hasServers ? Visibility.Collapsed : Visibility.Visible;
        Nav.Visibility = hasServers ? Visibility.Visible : Visibility.Collapsed;
        EditServerMenuItem.IsEnabled = hasServers;
        // 设置页在导航区里，引导页（没有服务器）时不可达。
        SettingsMenuItem.IsEnabled = hasServers;
        SearchBox.IsEnabled = hasServers && _model.Network.IsOnline;
        CompactSearchButton.IsEnabled = SearchBox.IsEnabled;
        // 当前服务器为私密时，标题栏服务器胶囊显示锁形；在线显示柔和绿点，离线显示琥珀色提示点。
        var isPrivate = servers.ActiveServer?.IsPrivate == true;
        ServerButtonIcon.Glyph = "\uE72E";
        ServerButtonIcon.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
        ServerOnlineDot.Visibility = isPrivate ? Visibility.Collapsed : Visibility.Visible;
        ServerOnlineDot.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            _model.Network.IsOnline
                ? Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xAF, 0x50)
                : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB7, 0x4D));
        ServerButtonLabel.Text = servers.ActiveServer?.DisplayName ?? "服务器";
        LockMenuItem.IsEnabled = _model.Privacy.UnlockedServerIds.Count > 0;
        PersistenceErrorText.Text = servers.PersistenceError is { } error ? $"服务器列表读取或保存失败：{error}" : "";
        PersistenceErrorText.Visibility = servers.PersistenceError is null ? Visibility.Collapsed : Visibility.Visible;

        // 切换服务器或线路后，依赖服务器内容的标签从根页面重新开始：旧服务器的页面、轮播与导航栈不带到新会话。
        var serverSessionKey = servers.ActiveServer is { } activeServer
            ? $"{activeServer.Id}|{activeServer.ActiveLineId}"
            : null;
        if (_lastServerSessionKey != serverSessionKey)
        {
            _lastServerSessionKey = serverSessionKey;
            foreach (var tab in _histories.Keys.Where(tab => tab.RequiresServerAccess()).ToList())
            {
                TabHost.Children.Remove(_histories[tab].Frame);
                _histories.Remove(tab);
            }
        }

        BuildSidebar();
        if (hasServers) ShowTab(_selectedTab);
        _ = RefreshCountsAsync();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        var active = args.WindowActivationState != WindowActivationState.Deactivated;
        PrivacyShade.Visibility = !active && _model.Servers.ActiveServer?.IsPrivate == true ? Visibility.Visible : Visibility.Collapsed;
        if (active) _model.LineRouter.AppDidBecomeActive();
    }

    /// <summary>
    /// 把应用主题应用到窗口内容与系统标题按钮。菜单与浮出控件跟随触发它的元素；
    /// <see cref="ContentDialog"/> 不在这棵树里，创建处须另行设置（见 <see cref="AppModel.Theme"/> 的各使用处）。
    /// </summary>
    private void ApplyTheme()
    {
        Root.RequestedTheme = _model.Theme;
        AppWindow.TitleBar.PreferredTheme = _model.Theme switch
        {
            ElementTheme.Light => Microsoft.UI.Windowing.TitleBarTheme.Light,
            ElementTheme.Dark => Microsoft.UI.Windowing.TitleBarTheme.Dark,
            _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode
        };
        ApplyCaptionColors();
    }

    /// <summary>切换品牌蓝 / 系统强调色并触发根元素重新解析主题画刷，无需重启立即生效。</summary>
    private void ApplyAccent()
    {
        VelaBrandAccent.Apply(Application.Current.Resources, _model.FollowSystemAccent);
        var target = _model.Theme;
        var flip = Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = flip;
        Root.RequestedTheme = target;
        ApplyCaptionColors();
    }

    /// <summary>断网时侧边栏收拢为「首页（离线）/ 下载 / 设置」，联网后自动恢复完整导航。</summary>
    private void SyncOfflineShell()
    {
        SearchBox.IsEnabled = _model.Servers.Servers.Count > 0 && _model.Network.IsOnline;
        CompactSearchButton.IsEnabled = SearchBox.IsEnabled;
        if (!_model.Network.IsOnline && _selectedTab is not (AppTab.Home or AppTab.Downloads or AppTab.Settings))
        {
            _selectedTab = AppTab.Home;
        }
        BuildSidebar();
        if (_model.Servers.Servers.Count > 0) ShowTab(_selectedTab);
    }

    /// <summary>
    /// 系统标题按钮的字形颜色按实际主题（「跟随系统」时为系统主题）设置。内容延伸进标题栏后，只设 <c>PreferredTheme</c>
    /// 不会改变按钮颜色（实测切到浅色后按钮仍是白色、看不见），须显式给出前景色。
    /// </summary>
    private void ApplyCaptionColors()
    {
        var titleBar = AppWindow.TitleBar;
        // 高对比主题：全部交还系统，按用户的高对比配色绘制。
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            titleBar.ButtonBackgroundColor = titleBar.ButtonInactiveBackgroundColor = null;
            titleBar.ButtonForegroundColor = titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = null;
            titleBar.ButtonHoverBackgroundColor = titleBar.ButtonPressedBackgroundColor = titleBar.ButtonInactiveForegroundColor = null;
            return;
        }
        var light = Root.ActualTheme == ElementTheme.Light;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        titleBar.ButtonHoverForegroundColor = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        titleBar.ButtonPressedForegroundColor = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        titleBar.ButtonHoverBackgroundColor = light ? Windows.UI.Color.FromArgb(0x18, 0, 0, 0) : Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonPressedBackgroundColor = light ? Windows.UI.Color.FromArgb(0x30, 0, 0, 0) : Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);
        titleBar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
    }

    /// <summary>内容区尺寸变化时更新版式分档；页面按它取边距与卡片尺寸。</summary>
    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _model.Layout = VelaLayoutExtensions.From(e.NewSize.Width, e.NewSize.Height);
        // TitleBar 的内容列按内容自身宽度居中，不会拉伸，搜索框宽度须显式给出。
        // 窄窗口（<= 640 DIP）将搜索框收拢为搜索图标按钮，避免挤压；宽窗口按剩余宽度弹性伸缩至上限 580 DIP。
        var compact = Root.ActualWidth <= 640;
        SearchBox.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactSearchButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        if (!compact) SearchBox.Width = Math.Clamp(Root.ActualWidth - 460, 180, 580);
    }

    private void ShowNotice(LineNotice? notice)
    {
        _noticeTimer.Stop();
        if (notice is null)
        {
            NoticeBar.IsOpen = false;
            return;
        }
        NoticeBar.Severity = notice.IsFailure ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        NoticeBar.Title = notice.IsFailure ? $"{notice.ServerName} 的所有线路都无法连接" : $"{notice.ServerName} 已切换到「{notice.LineName}」";
        NoticeBar.Message = notice.IsFailure ? $"将继续使用「{notice.LineName}」，网络恢复后自动重试" : notice.Reason.Text();
        NoticeBar.IsOpen = true;
        _noticeTimer.Start();
    }

    private void ShowAppNotice(string message, bool isError)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _noticeTimer.Stop();
            NoticeBar.Severity = isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
            NoticeBar.Title = isError ? "保存失败" : "图片已保存";
            NoticeBar.Message = message;
            NoticeBar.IsOpen = true;
            _noticeTimer.Start();
        });
    }

    private void OnNoticeClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        // 用户手动关闭时同步清除路由器里的提示；程序关闭（Notice 已为 null）时无需处理。
        if (args.Reason == InfoBarCloseReason.CloseButton) _model.LineRouter.DismissNotice();
    }

    // 侧边栏

    /// <summary>
    /// 导航区从窗口顶部开始，窗格里的项目须让出标题栏的高度。控件没有对应的属性或资源，
    /// 这里直接给模板里承载窗格内容的 <c>PaneContentGrid</c> 加上边距；找不到（模板改名）时直接抛出，避免项目悄悄压到标题栏下面。
    /// </summary>
    private void OnNavLoaded(object sender, RoutedEventArgs e)
    {
        var pane = Descendants(Nav).OfType<Grid>().First(grid => grid.Name == "PaneContentGrid");
        pane.Margin = new Thickness(pane.Margin.Left, VelaTheme.TitleBarHeight, pane.Margin.Right, pane.Margin.Bottom);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private void BuildSidebar()
    {
        var servers = _model.Servers;
        Nav.MenuItems.Clear();
        _tabItems.Clear();
        _serverRows.Clear();
        Nav.MenuItems.Add(new NavigationViewItemHeader { Content = "服务器" });
        foreach (var server in servers.Servers)
        {
            Nav.MenuItems.Add(ServerItem(server, server.Id == servers.ActiveServer?.Id));
        }

        Nav.MenuItems.Add(new NavigationViewItemHeader { Content = "浏览" });
        AppTab[] visibleTabs = _model.Network.IsOnline
            ? [AppTab.Home, AppTab.Media, AppTab.Favorites, AppTab.Discover, AppTab.Subscriptions, AppTab.Downloads]
            : [AppTab.Home, AppTab.Downloads];
        foreach (var tab in visibleTabs)
        {
            Nav.MenuItems.Add(TabItem(tab));
        }
        Nav.SelectedItem = NavItem(_selectedTab);
        UpdateServerSubtitles();
    }

    /// <summary>标签对应的侧边栏项：设置为控件自带的设置项；搜索没有侧边栏项（入口在标题栏），返回 null 即不选中任何项。</summary>
    private object? NavItem(AppTab tab) => tab == AppTab.Settings ? Nav.SettingsItem : _tabItems.GetValueOrDefault(tab);

    private void UpdateServerSubtitles()
    {
        var open = Nav.IsPaneOpen;
        foreach (var (item, avatar, subtitle, compactIcon) in _serverRows)
        {
            subtitle.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            avatar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            item.Icon = open ? null : compactIcon;
        }
    }

    private NavigationViewItem TabItem(AppTab tab)
    {
        var item = new NavigationViewItem { Content = tab.Title(), Icon = new FontIcon { Glyph = tab.Glyph() }, Tag = tab };
        _tabItems[tab] = item;
        return item;
    }

    /// <summary>服务器行：展开态呈现 28×28 圆形用户头像 + 活跃绿点，收起态回退至干净矢量图标；右键编辑或删除。</summary>
    private NavigationViewItem ServerItem(SavedServer server, bool isActive)
    {
        var subtitle = new TextBlock { Text = isActive ? "当前服务器" : server.Kind.DisplayName(), Style = VelaStyles.CaptionSecondary };
        var avatarHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        var avatarCircle = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isActive ? Windows.UI.Color.FromArgb(0x36, 0x21, 0x96, 0xF3) : Windows.UI.Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isActive ? Windows.UI.Color.FromArgb(0x88, 0x64, 0xB5, 0xF6) : Windows.UI.Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = server.IsPrivate ? "\uE72E" : "\uE977",
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        avatarHost.Children.Add(avatarCircle);
        if (isActive)
        {
            avatarHost.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(4.5),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    _model.Network.IsOnline
                        ? Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xAF, 0x50)
                        : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB7, 0x4D)),
                BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x0E, 0x16)),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            });
        }

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = server.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
                },
                subtitle
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { avatarHost, text } };
        var compactIcon = new FontIcon { Glyph = server.IsPrivate ? "\uE72E" : "\uE977" };
        var item = new NavigationViewItem
        {
            Content = row,
            Icon = Nav.IsPaneOpen ? null : compactIcon,
            SelectsOnInvoked = false,
            Tag = server
        };
        _serverRows.Add((item, avatarHost, subtitle, compactIcon));
        if (!server.IsPrivate && _model.Client(server.Id) is { } client) _ = ApplyServerAvatarAsync(avatarCircle, client.UserImageUrl);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            item, $"{server.DisplayName}，{(isActive ? "当前服务器" : "切换到该服务器")}{(server.IsPrivate ? "，私密" : "")}");

        var edit = new MenuFlyoutItem { Text = "编辑服务器…", Icon = new FontIcon { Glyph = "\uE70F" } };
        edit.Click += (_, _) => OpenServerEditor(server.Id);
        var remove = new MenuFlyoutItem { Text = "删除服务器…", Icon = new FontIcon { Glyph = "\uE74D" } };
        remove.Click += async (_, _) => await ServerEditPage.ConfirmRemoveAsync(_model, server, Root.XamlRoot);
        item.ContextFlyout = new MenuFlyout { Items = { edit, remove } };
        return item;
    }

    /// <summary>异步加载服务器用户头像为圆形裁切笔刷；无头像或离线时保留居中矢量图标。</summary>
    private async Task ApplyServerAvatarAsync(Border avatarCircle, Uri avatarUrl)
    {
        var path = await _model.Images.FileAsync(avatarUrl);
        if (path is null) return;
        avatarCircle.Background = new Microsoft.UI.Xaml.Media.ImageBrush
        {
            ImageSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)) { DecodePixelWidth = 64 },
            Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
        };
        avatarCircle.Child = null;
    }

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            SelectTab(AppTab.Settings);
            return;
        }
        switch ((args.InvokedItemContainer as NavigationViewItem)?.Tag)
        {
            case AppTab tab:
                SelectTab(tab);
                break;
            case SavedServer server:
                _model.Servers.Activate(server.Id);
                break;
            case "add-server":
                OnAddServer(sender, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>刷新侧边栏数量。私密服务器未解锁时不在侧边栏透露内容数量。</summary>
    private async Task RefreshCountsAsync()
    {
        _countsSource?.Cancel();
        var source = _countsSource = new CancellationTokenSource();
        var counts = new SidebarCounts();
        if (_model.IsActiveServerAccessible && _model.ActiveClient is { } client)
        {
            try
            {
                counts = await SidebarCounts.LoadAsync(client, source.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        if (source.IsCancellationRequested) return;
        SetBadge(AppTab.Home, counts.Resume);
        SetBadge(AppTab.Media, counts.Libraries);
        SetBadge(AppTab.Favorites, counts.Favorites);
    }

    /// <summary>数量只在大于 0 且侧边栏展开时显示（收起为图标栏时隐藏，避免角标压住图标）。</summary>
    private void SetBadge(AppTab tab, int? count)
    {
        _tabBadgeCounts[tab] = count;
        if (!_tabItems.TryGetValue(tab, out var item)) return;
        item.InfoBadge = Nav.IsPaneOpen && count is > 0 and var value
            ? new InfoBadge { Value = value, Style = (Style)Application.Current.Resources["InformationalValueInfoBadgeStyle"] }
            : null;
    }

    private void UpdateTabBadgesVisibility()
    {
        foreach (var (tab, count) in _tabBadgeCounts) SetBadge(tab, count);
    }

    // 标签与导航栈

    private PageContext Context(AppTab tab) => new(_model, _histories[tab], tab);

    private void SelectTab(AppTab tab)
    {
        if (_model.Servers.Servers.Count == 0) return;
        _selectedTab = tab;
        Nav.SelectedItem = NavItem(tab);
        ShowTab(tab);
        _ = RefreshCountsAsync();
    }

    /// <summary>显示指定标签：需要服务器内容的标签在私密服务器未解锁时只显示门控，不创建页面。</summary>
    private void ShowTab(AppTab tab)
    {
        var gated = tab.RequiresServerAccess() && !_model.IsActiveServerAccessible;
        PrivacyGate.Visibility = gated ? Visibility.Visible : Visibility.Collapsed;
        if (gated) UpdatePrivacyGate();
        else if (!_histories.ContainsKey(tab)) CreateTab(tab);

        foreach (var (key, history) in _histories)
        {
            history.Frame.Visibility = key == tab && !gated ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateNavigationCommands();
    }

    private void CreateTab(AppTab tab)
    {
        var frame = new Frame();
        frame.Navigated += (_, _) =>
        {
            // 内容区延伸到标题栏下方；ScreenPage 自行决定是否留白，其余页面一律从标题栏下方开始。
            if (frame.Content is FrameworkElement page and not ScreenPage) page.Margin = new Thickness(0, VelaTheme.TitleBarHeight, 0, 0);
            UpdateNavigationCommands();
        };
        _histories[tab] = new NavigationHistory(frame);
        TabHost.Children.Add(frame);
        Screen root = tab switch
        {
            AppTab.Home => new HomeScreen(),
            AppTab.Media => new MyMediaScreen(),
            AppTab.Favorites => new FavoritesScreen(),
            AppTab.Discover => new DiscoverScreen(),
            AppTab.Subscriptions => new SubscriptionsScreen(),
            AppTab.Downloads => new DownloadsScreen(),
            AppTab.Settings => new SettingsScreen(),
            AppTab.Search => _searchScreen = new SearchScreen
            {
                CompletionsChanged = completions =>
                {
                    SearchBox.ItemsSource = completions;
                    CompactSearchBox.ItemsSource = completions;
                }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(tab))
        };
        _histories[tab].Push(root, Context(tab));
    }

    private NavigationHistory? CurrentHistory =>
        PrivacyGate.Visibility == Visibility.Collapsed && _histories.TryGetValue(_selectedTab, out var history) ? history : null;

    private void UpdateNavigationCommands()
    {
        var history = CurrentHistory;
        AppTitleBar.IsBackButtonEnabled = history?.CanGoBack == true;
    }

    /// <summary>
    /// 把服务器按钮的矩形加入标题栏的可点（Passthrough）区域。
    /// TitleBar 控件只为 Content 里的控件登记可点区域，RightHeader 仍整体属于拖动区（Windows App SDK 2.4.0 实测：
    /// 按钮无悬停态、点按不响应）；控件自行处理 RightHeader 后可移除。
    /// </summary>
    private void KeepServerButtonClickable()
    {
        if (ServerButton.XamlRoot is not { } root || ServerButton.ActualWidth <= 0) return;
        var scale = root.RasterizationScale;
        var bounds = ServerButton.TransformToVisual(null)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, ServerButton.ActualWidth, ServerButton.ActualHeight));
        // 区域用物理像素表示。
        var rect = new Windows.Graphics.RectInt32(
            (int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));

        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        var current = source.GetRegionRects(NonClientRegionKind.Passthrough);
        // 已登记且位置未变时不重复设置；LayoutUpdated 触发频繁，这里是唯一的开销。
        if (current.Contains(rect)) return;
        // 去掉上一次登记的旧位置（窗口尺寸或 DPI 变化后按钮已移走），保留控件自己登记的矩形。
        source.SetRegionRects(NonClientRegionKind.Passthrough, [.. current.Where(other => other != _serverButtonRegion), rect]);
        _serverButtonRegion = rect;
    }

    private void OnBackRequested(TitleBar sender, object args) => CurrentHistory?.Back();
    private void OnPaneToggleRequested(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    /// <summary>单实例重定向或系统通知激活时拉起主窗口，并按需直达「下载」页。</summary>
    public void BringToFront(bool openDownloads)
    {
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter && presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        Activate();
        if (openDownloads && _model.Servers.Servers.Count > 0) SelectTab(AppTab.Downloads);
    }

    // 快捷键：Alt+← / → 返回前进，Ctrl+1–5 切换标签，Ctrl+F / Ctrl+E 聚焦搜索，Ctrl+Shift+S 显示或隐藏边栏。

    private void OnBackAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        CurrentHistory?.Back();
        args.Handled = true;
    }

    private void OnForwardAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        CurrentHistory?.Forward();
        args.Handled = true;
    }

    private void OnTabAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        AppTab? tab = sender.Key switch
        {
            Windows.System.VirtualKey.Number1 => AppTab.Home,
            Windows.System.VirtualKey.Number2 => AppTab.Media,
            Windows.System.VirtualKey.Number3 => AppTab.Favorites,
            Windows.System.VirtualKey.Number4 => AppTab.Discover,
            Windows.System.VirtualKey.Number5 => AppTab.Subscriptions,
            _ => null
        };
        // 没有服务器（引导页）时 SelectTab 不生效。
        if (tab is { } target) SelectTab(target);
        args.Handled = true;
    }

    private void OnSearchAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (CompactSearchButton.Visibility == Visibility.Visible)
        {
            if (CompactSearchButton.IsEnabled)
            {
                CompactSearchButton.Flyout?.ShowAt(CompactSearchButton);
                CompactSearchBox.Focus(FocusState.Keyboard);
            }
        }
        else if (SearchBox.IsEnabled)
        {
            SearchBox.Focus(FocusState.Keyboard);
        }
        args.Handled = true;
    }

    private void OnSidebarAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Nav.IsPaneOpen = !Nav.IsPaneOpen;
        args.Handled = true;
    }

    // 搜索

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // 选中联想项引起的文字变化由 QuerySubmitted 处理。
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) RunSearch(sender.Text, immediate: false);
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        RunSearch(args.ChosenSuggestion as string ?? args.QueryText, immediate: true);

    private void OnCompactSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var query = args.ChosenSuggestion as string ?? args.QueryText;
        SearchBox.Text = query;
        CompactSearchButton.Flyout?.Hide();
        RunSearch(query, immediate: true);
    }

    /// <summary>把标题栏的输入交给搜索页：输入时去抖搜索，回车立即搜索。不在搜索标签时先切换过去。</summary>
    /// <param name="immediate">回车提交为 true；此时即使关键词为空也进入搜索页（显示随机推荐）。</param>
    private void RunSearch(string text, bool immediate)
    {
        if (_selectedTab != AppTab.Search)
        {
            // 在别的页面清空搜索框不应把用户带离当前页面。
            if (!immediate && string.IsNullOrWhiteSpace(text)) return;
            SelectTab(AppTab.Search);
        }
        // 结果显示在搜索标签的根页面；此前从结果进入了详情等页面时先退回去。
        _histories.GetValueOrDefault(AppTab.Search)?.BackToRoot();
        _searchScreen?.Search(text, immediate);
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Root).Properties;
        if (properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed) CurrentHistory?.Back();
        else if (properties.PointerUpdateKind == PointerUpdateKind.XButton2Pressed) CurrentHistory?.Forward();
    }

    // 服务器

    private async void OnAddServer(object sender, RoutedEventArgs e) =>
        await new AddServerDialog(_model) { XamlRoot = Root.XamlRoot, RequestedTheme = _model.Theme }.ShowAsync();

    private void OnOpenSettings(object sender, RoutedEventArgs e) => SelectTab(AppTab.Settings);

    private void OnEditActiveServer(object sender, RoutedEventArgs e)
    {
        if (_model.Servers.ActiveServer is { } server) OpenServerEditor(server.Id);
    }

    /// <summary>在当前标签的导航栈里打开服务器编辑页；当前标签被私密门控挡住时改用「发现」标签（它不受门控）。</summary>
    private void OpenServerEditor(string serverId)
    {
        if (CurrentHistory is null) SelectTab(AppTab.Discover);
        if (CurrentHistory is { } history) history.Push<ServerEditPage>(Context(_selectedTab), serverId);
    }

    private void OnLockPrivate(object sender, RoutedEventArgs e) => _model.Privacy.LockAll();

    // 私密门控

    private void UpdatePrivacyGate()
    {
        var server = _model.Servers.ActiveServer;
        PrivacyGateDescription.Text = server is null ? "" : $"「{server.DisplayName}」需要验证身份后才能访问。解锁仅在本次运行期间有效。";
        PrivacyGateError.Text = _model.Privacy.LastError ?? "";
        PrivacyGateError.Visibility = _model.Privacy.LastError is null ? Visibility.Collapsed : Visibility.Visible;

        var others = _model.Servers.Servers.Where(other => !other.IsPrivate).ToList();
        SwitchServerButton.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var flyout = new MenuFlyout();
        foreach (var other in others)
        {
            var item = new MenuFlyoutItem { Text = other.DisplayName };
            item.Click += (_, _) => _model.Servers.Activate(other.Id);
            flyout.Items.Add(item);
        }
        SwitchServerButton.Flyout = flyout;
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        if (_model.Servers.ActiveServer is not { } server) return;
        UnlockButton.IsEnabled = false;
        try
        {
            // 成功时 PrivacyGuard 的属性变化会触发 SyncShell 创建页面；失败或取消时刷新错误说明。
            if (!await _model.Privacy.UnlockAsync(server.Id)) UpdatePrivacyGate();
        }
        finally
        {
            UnlockButton.IsEnabled = true;
        }
    }
}
