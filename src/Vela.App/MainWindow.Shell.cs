using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>侧栏账号节点，只移除动态项，保留首页、收藏和设置。</summary>
    private readonly List<NavigationViewItem> _accountNodes = [];
    /// <summary>设置页是否可见，决定搜索与返回行为。</summary>
    private bool _showingSettings;
    /// <summary>登录弹窗打开期间，错误在弹窗内部展示。</summary>
    private bool _loginDialogOpen;
    /// <summary>界面偏好独立存储，不包含任何账号或凭据。</summary>
    private readonly UiPreferencesStore _preferenceStore = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "ui-preferences.json"));
    /// <summary>最后成功读取或保存的偏好；初始为深色和显示精选。</summary>
    private UiPreferences _preferences = new();
    /// <summary>成功读取偏好后才允许修改，防止覆盖损坏配置。</summary>
    private bool _preferencesLoaded;
    /// <summary>代码同步控件时阻止设置事件重复保存。</summary>
    private bool _applyingPreferences;

    /// <summary>重建已存服务器节点；不自动请求网络或以显示名称合并身份。</summary>
    /// <param name="accounts">完整本地账号集合，可以为空。</param>
    private void UpdateAccounts(IReadOnlyList<ServerAccount> accounts)
    {
        // 同线路可同步新配置；地址不同必须等候选客户端成功提交，不能让 UI 身份先于连接改变。
        if (_account is { } active && accounts.FirstOrDefault(account => account.Id == active.Id) is { } latest && latest.BaseUri == active.BaseUri)
            _account = latest;
        foreach (var node in _accountNodes) LibraryView.MenuItems.Remove(node);
        _accountNodes.Clear();
        _accountLanguageUpdates.Clear();
        foreach (var account in accounts)
        {
            // 显示字段与固定账号对象分开，自动化名称不调用包含内部身份的 record.ToString。
            var labels = new StackPanel { Spacing = 2, Margin = new Thickness(0, 5, 8, 5) };
            labels.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(account.Note) ? account.ServerName : account.Note,
                TextTrimming = TextTrimming.CharacterEllipsis });
            var userLabel = new TextBlock { FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
            labels.Children.Add(userLabel);
            TextBlock? routeLabel = null;
            if (account.Lines.Count > 1)
            {
                routeLabel = new TextBlock { FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
                labels.Children.Add(routeLabel);
            }
            var menu = new MenuFlyout();
            var edit = new MenuFlyoutItem { Text = "编辑显示信息", Tag = account, Icon = new SymbolIcon(Symbol.Edit) };
            edit.Click += EditAccountClicked;
            var remove = new MenuFlyoutItem { Text = "移除本地账号", Tag = account, Icon = new SymbolIcon(Symbol.Delete) };
            remove.Click += RemoveAccountClicked;
            menu.Items.Add(edit);
            var routes = new MenuFlyoutItem { Text = "管理线路", Tag = account, Icon = new SymbolIcon(Symbol.Link) };
            routes.Click += ManageRoutesClicked;
            menu.Items.Add(routes);
            var libraries = new MenuFlyoutItem { Text = "管理媒体库显隐", Tag = account, Icon = new SymbolIcon(Symbol.Library) };
            libraries.Click += ManageLibrariesClicked;
            menu.Items.Add(libraries);
            var seerr = new MenuFlyoutItem { Text = "Seerr 连接", Tag = account, Icon = new SymbolIcon(Symbol.Link) };
            seerr.Click += SeerrClicked;
            menu.Items.Add(seerr);
            var administration = new MenuFlyoutItem { Text = "服务器信息、会话与日志", Tag = account, Icon = new SymbolIcon(Symbol.Setting) };
            administration.Click += AdministrationClicked;
            menu.Items.Add(administration);
            menu.Items.Add(remove);
            var node = new NavigationViewItem
            {
                Content = labels, Tag = account,
                Icon = new FontIcon { Glyph = "\uE968", FontSize = 20 },
                ContextFlyout = menu, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            void UpdateLanguage()
            {
                userLabel.Text = account.UserName + (account.IsPrivate ? " · " + InterfaceText("AccountPrivate", "私密") : "");
                if (routeLabel is not null)
                    routeLabel.Text = $"{account.Lines.FirstOrDefault(line => line.BaseUri == account.BaseUri)?.Name} · "
                        + (account.AutoRouteEnabled ? InterfaceText("AccountRouteAuto", "自动") : InterfaceText("AccountRouteFixed", "固定"));
                edit.Text = InterfaceText("AccountEdit", "编辑显示信息");
                remove.Text = InterfaceText("AccountRemoveLocal", "移除本地账号");
                routes.Text = InterfaceText("AccountRoutes", "管理线路");
                libraries.Text = InterfaceText("LibraryManage", "管理媒体库显隐");
                seerr.Text = InterfaceText("AccountSeerr", "Seerr 连接");
                administration.Text = InterfaceText("AccountAdministration", "服务器信息、会话与日志");
                ToolTipService.SetToolTip(node, FormatInterfaceText("AccountTooltip", "{0} · {1}\n{2} · 右键管理账号", account.ServerName, account.Kind, account.UserName));
                AutomationProperties.SetName(node, FormatInterfaceText("AccountAccessibility", "{0}，{1}，{2}", account.DisplayName, account.Kind, account.UserName));
            }
            _accountLanguageUpdates.Add(UpdateLanguage);
            UpdateLanguage();
            LibraryView.MenuItems.Add(node);
            _accountNodes.Add(node);
        }
        ConnectionHint.Text = accounts.Count == 0
            ? InterfaceText("ConnectionEmpty", "添加 Jellyfin 或 Emby 服务器，开始浏览你的电影、剧集与收藏。")
            : InterfaceText("ConnectionChoose", "从左侧选择一个服务器账号，或添加新的服务器。");
        SelectCurrentAccount();
    }

    /// <summary>侧栏选中实际页面，账号身份由服务器节点与页面来源显示。</summary>
    private void SelectCurrentAccount() => LibraryView.SelectedItem = _location.Page switch
    {
        BrowsePage.Home or BrowsePage.NextUp or BrowsePage.Resume => HomeNav,
        BrowsePage.Aggregate => AggregateNav,
        _ when _location.Query.Favorites => FavoritesNav,
        _ => MediaLibrariesNav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(node =>
            node.Tag is MediaItem library && library.Id == _location.Query.ParentId)
    };

    private void UpdateLibraryNavigation(IReadOnlyList<MediaItem> libraries)
    {
        MediaLibrariesNav.MenuItems.Clear();
        foreach (var library in libraries)
            MediaLibrariesNav.MenuItems.Add(new NavigationViewItem { Content = library.Name, Tag = library });
        MediaLibrariesNav.Visibility = libraries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>显示连接空态；保留侧栏账号，调用方负责释放旧会话。</summary>
    private void ShowLanding()
    {
        _showingSettings = false;
        BrowserContent.Visibility = SettingsView.Visibility = Visibility.Collapsed;
        ConnectionView.Visibility = Visibility.Visible;
        LibraryView.IsBackEnabled = false;
        SearchBox.IsEnabled = false;
        LibraryView.SelectedItem = HomeNav;
    }

    /// <summary>切入当前身份的媒体区；仅在成功取得页面数据后调用。</summary>
    private void ShowMediaPage()
    {
        _showingSettings = false;
        SettingsView.Visibility = ConnectionView.Visibility = Visibility.Collapsed;
        BrowserContent.Visibility = Visibility.Visible;
        SearchBox.IsEnabled = _operation is null && (_account is not null || _location.Page == BrowsePage.Aggregate);
    }

    /// <summary>打开本地设置，不请求服务器或丢弃已有媒体位置。</summary>
    private void ShowSettings()
    {
        if (!_showingSettings) _settingsReturn = CaptureNavigation();
        _showingSettings = true;
        ConnectionView.Visibility = BrowserContent.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
        SearchBox.IsEnabled = false;
        LibraryView.IsBackEnabled = true;
        ApplyInterfaceLanguage();
    }

    /// <summary>打开空白登录表单；关闭后清除密码，现有会话在候选验证成功前保持有效。</summary>
    /// <param name="sender">侧栏或空态添加按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void AddServerClicked(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _store is null || _loginDialogOpen) return;
        ServerAddress.Text = Username.Text = AccountNote.Text = Password.Password = "";
        ServerType.SelectedIndex = 0;
        LoginMethod.SelectedIndex = 0;
        UpdateLoginMethod();
        PrivateAccount.IsChecked = false;
        LoginStatus.IsOpen = false;
        LoginDialog.XamlRoot = Root.XamlRoot;
        LoginDialog.RequestedTheme = Root.ActualTheme;
        _loginDialogOpen = true;
        try { await LoginDialog.ShowAsync(); }
        finally { _loginDialogOpen = false; Password.Password = ""; ScheduleRouteCheck(); }
    }

    /// <summary>登录和本地保存完成后关闭弹窗，再验证并进入账号；失败保持可重试表单。</summary>
    /// <param name="sender">登录弹窗。</param>
    /// <param name="args">使用延迟完成阻止默认关闭，错误必须可见。</param>
    private async void LoginSubmitted(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        (ServerAccount Account, string Token)? saved = null;
        try
        {
            LoginStatus.IsOpen = false;
            await RunAsync(async token =>
            {
                var password = Password.Password;
                Password.Password = "";
                using var login = new MediaServerClient(ServerAddress.Text,
                    ServerType.SelectedIndex == 1 ? ServerKind.Emby : ServerKind.Jellyfin, Guid.NewGuid().ToString("N"));
                var identity = await login.GetIdentityAsync(token);
                var result = LoginMethod.SelectedIndex == 1
                    ? await PairQuickConnectAsync(login, identity, token)
                    : await login.LoginAsync(identity, Username.Text, password, AccountNote.Text, PrivateAccount.IsChecked == true, token);
                token.ThrowIfCancellationRequested();
                // 本地提交不能拆成可取消的半个身份；保存后浏览失败可从侧栏重试。
                await RequireStore().SaveNewAsync(result.Account, result.Token);
                UpdateAccounts(await RequireStore().ListAsync());
                saved = (result.Account, result.Token);
            });
        }
        finally
        {
            QuickConnectCode.Text = "";
            QuickConnectWait.Text = "";
            deferral.Complete();
        }
        if (saved is { } session)
        {
            // 先结束弹窗按钮的延迟，再关闭弹窗，后续浏览失败显示在主页面。
            _loginDialogOpen = false;
            LoginDialog.Hide();
            await RunAsync(token => EnterAccountAsync(session.Account, session.Token, token));
        }
    }

    /// <summary>关闭登录时取消尚未提交的网络操作，不撤回已保存账号。</summary>
    /// <param name="sender">登录弹窗。</param>
    /// <param name="args">取消按钮事件。</param>
    private void LoginCancelled(ContentDialog sender, ContentDialogButtonClickEventArgs args) => _operation?.Cancel();

    /// <summary>任何关闭路径都清空密码，防止控件继续持有明文。</summary>
    /// <param name="sender">登录弹窗。</param>
    /// <param name="args">关闭结果。</param>
    private void LoginClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        Password.Password = "";
        // Esc 等关闭路径也取消请求；成功提交由调用方先清除弹窗标记，不取消后续浏览。
        if (_loginDialogOpen) _operation?.Cancel();
    }

    /// <summary>只修改本地名称和私密标记；保存失败由状态栏展示，不更换服务器身份。</summary>
    /// <param name="sender">携带固定账号的菜单项。</param>
    /// <param name="e">菜单点击事件。</param>
    private async void EditAccountClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: ServerAccount account }) return;
        await RunAsync(async token =>
        {
            var name = new TextBox { Header = InterfaceText("AccountDisplayName", "显示名称"), Text = account.Note, MaxLength = 100 };
            var privacy = new CheckBox { Content = InterfaceText("PrivateAccount", "私密账号，不参与跨服聚合"), IsChecked = account.IsPrivate };
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(name);
            content.Children.Add(privacy);
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = InterfaceText("AccountEdit", "编辑显示信息"),
                Content = content, PrimaryButtonText = InterfaceText("AccountSave", "保存"), CloseButtonText = InterfaceText("Cancel", "取消"), DefaultButton = ContentDialogButton.Primary };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            var updated = await RequireStore().UpdatePresentationAsync(account.Id, name.Text, privacy.IsChecked == true);
            if (_account?.Id == updated.Id)
            {
                InvalidateHomeCache();
                _account = updated;
                SourceContext.Text = HomeSource.Text = $"{updated.Kind} / {updated.DisplayName}";
                DetailSource.Text = $"{updated.Kind} · {updated.DisplayName}";
            }
            UpdateAccounts(await RequireStore().ListAsync());
        });
    }

    /// <summary>确认后结束匹配账号的在线播放并删除本地账号及令牌；删除当前身份时释放浏览会话。</summary>
    /// <param name="sender">携带待删除账号的菜单项。</param>
    /// <param name="e">菜单点击事件。</param>
    private async void RemoveAccountClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: ServerAccount account }) return;
        await RunAsync(async token =>
        {
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = InterfaceText("AccountRemoveTitle", "移除本地账号？"),
                Content = FormatInterfaceText("AccountRemoveHint", "将结束该账号的在线播放并移除 {0} 的本地登录信息，不删除服务端账号或媒体。", account.DisplayName),
                PrimaryButtonText = InterfaceText("AccountRemove", "移除"), CloseButtonText = InterfaceText("Cancel", "取消"), DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            if (_seerrWindow?.AccountId == account.Id) await _seerrWindow.CloseForRemovalAsync();
            await new SeerrConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "seerr")).RemoveAsync(account.Id);
            // 先停止使用待移除身份的播放；最终上报和编码清理由播放器持有的独立客户端完成。
            if (_playerWindow?.AccountId == account.Id) _playerWindow.Close();
            await RequireStore().RemoveAsync(account.Id);
            if (_adminWindow?.AccountId == account.Id) _adminWindow.Close();
            if (_account?.Id == account.Id)
            {
                InvalidateHomeCache();
                _homeOffset = 0;
                CancelPosters();
                _client?.Dispose();
                _client = null;
                _account = null;
                _detailItem = null;
                _history.Clear(); _forwardHistory.Clear();
                _settingsReturn = null;
                _featuredCards = [];
                _detailFixedCards = [];
                FeaturedPanel.DataContext = DetailPosterPanel.DataContext = null;
                ItemsList.ItemsSource = HomeLibraries.ItemsSource = HomeResume.ItemsSource = null;
                HomeNextUp.ItemsSource = null;
                ClearLibraryShelves();
                UpdateLibraryNavigation([]);
                DetailPeople.ItemsSource = DetailRelated.ItemsSource = DetailChildren.ItemsSource = DetailEpisodes.ItemsSource = null;
                SearchBox.Text = "";
                ShowLanding();
            }
            UpdateAccounts(await RequireStore().ListAsync());
        });
    }

    /// <summary>应用最后成功保存的偏好并同步控件；不触发新的保存操作。</summary>
    private void ApplyPreferences()
    {
        _applyingPreferences = true;
        try
        {
            Root.RequestedTheme = _preferences.Theme switch { UiTheme.Dark => ElementTheme.Dark, UiTheme.Light => ElementTheme.Light, _ => ElementTheme.Default };
            ThemeChoice.SelectedIndex = (int)_preferences.Theme;
            FeaturedToggle.IsOn = _preferences.ShowFeatured;
            LanguageChoice.SelectedIndex = (int)_preferences.Language;
            ApplyInterfaceLanguage();
            ShowFeatured();
        }
        finally { _applyingPreferences = false; }
    }

    /// <summary>原子保存用户设置，成功才应用；失败恢复控件到上次有效值。</summary>
    /// <param name="value">完整候选设置。</param>
    /// <returns>保存成功或已显示失败后完成。</returns>
    private async Task SavePreferencesAsync(UiPreferences value)
    {
        await RunAsync(async token =>
        {
            token.ThrowIfCancellationRequested();
            await _preferenceStore.SaveAsync(value);
            _preferences = value;
        });
        if (!_closed) ApplyPreferences();
    }

    /// <summary>保存明确选中的主题；初始化或同步期间忽略事件。</summary>
    /// <param name="sender">主题下拉框。</param>
    /// <param name="e">选择变化。</param>
    private async void ThemeChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingPreferences || !_preferencesLoaded || ThemeChoice.SelectedIndex < 0) return;
        await SavePreferencesAsync(_preferences with { Theme = (UiTheme)ThemeChoice.SelectedIndex });
    }

    /// <summary>保存精选可见性，只改变本地首页显示。</summary>
    /// <param name="sender">精选开关。</param>
    /// <param name="e">开关变化。</param>
    private async void FeaturedToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_applyingPreferences || !_preferencesLoaded) return;
        await SavePreferencesAsync(_preferences with { ShowFeatured = FeaturedToggle.IsOn });
    }
}
