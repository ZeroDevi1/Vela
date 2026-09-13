using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

/// <summary>原生账号与媒体浏览宿主；串行执行页面操作，离开页面时取消请求。</summary>
public sealed partial class MainWindow : Window
{
    /// <summary>本地账号存储；加载成功前为 null。</summary>
    private AccountStore? _store;
    /// <summary>当前账号的独占网络客户端；连接页为空。</summary>
    private MediaServerClient? _client;
    /// <summary>当前选定的独立账号，网络请求必须携带其 UserId。</summary>
    private ServerAccount? _account;
    /// <summary>当前 UI 操作取消源；非空同时代表正在执行操作。</summary>
    private CancellationTokenSource? _operation;
    /// <summary>窗口是否关闭；异步回调在此后不得更新控件。</summary>
    private bool _closed;
    /// <summary>是否正在显示条目详情。</summary>
    private bool _showingDetail;
    /// <summary>详情页当前媒体；切换账号或返回列表后清空。</summary>
    private MediaItem? _detailItem;
    /// <summary>保持当前播放窗口存活；其网络与账号身份独立于浏览页。</summary>
    private PlayerWindow? _playerWindow;
    private CatalogWindow? _catalogWindow;
    private MoviePilotWindow? _moviePilotWindow;

    /// <summary>加载原生窗口与关闭回调；不在构造期间读账号或请求网络。</summary>
    public MainWindow()
    {
        InitializeComponent();
        Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(NavigationPointerPressed), true);
        HomeView.ViewChanged += HomeViewChanged;
        DetailActionStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            DetailActionStatus.Visibility = string.IsNullOrEmpty(DetailActionStatus.Text) ? Visibility.Collapsed : Visibility.Visible);
        InitializeShelves();
        ToneMappingChoice.ItemsSource = VideoOutputSettings.ToneMappings;
        ToneMappingChoice.SelectedIndex = 0;
        // 原生窗口图标与 EXE 使用同一资源，路径按程序目录解析，避免依赖启动工作目录。
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Root.ActualThemeChanged += (_, _) => UpdateTitleBarTheme();
        UpdateTitleBarTheme();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 900));
        Closed += WindowClosed;
        AppWindow.Closing += MainClosing;
        InitializeRouteMonitoring();
    }

    /// <summary>首次加载时准备账号 schema 并列出保存账号；错误由统一状态栏显示。</summary>
    /// <param name="sender">根控件。</param>
    /// <param name="e">加载事件。</param>
    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= WindowLoaded;
        // AppWindow 接受物理像素，按当前显示器缩放换算 DIP，并限制在工作区内。
        var scale = Root.XamlRoot.RasterizationScale;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min((int)(1280 * scale), area.Width), Math.Min((int)(800 * scale), area.Height)));
        await RunAsync(async token =>
        {
            var store = new AccountStore(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client"));
            await store.InitializeAsync();
            var accounts = await store.ListAsync();
            token.ThrowIfCancellationRequested();
            _store = store;
            UpdateAccounts(accounts);
            ShowLanding();
            _preferences = await _preferenceStore.LoadAsync();
            token.ThrowIfCancellationRequested();
            _preferencesLoaded = true;
            ApplyPreferences();
            await InitializeDownloadsAsync();
            await LoadVideoOutputPreferencesAsync(token);
        });
    }

    /// <summary>以候选会话验证并加载媒体库，全部成功后才替换当前会话；失败释放候选客户端。</summary>
    /// <param name="account">待进入的固定账号。</param>
    /// <param name="accessToken">已解密令牌，不写控件。</param>
    /// <param name="token">取消当前操作。</param>
    /// <param name="clearHistory">普通账号切换清空历史，返回已记录页面时保留历史。</param>
    /// <returns>媒体库导航已显示；候选会话失败保留当前身份。</returns>
    private async Task EnterAccountAsync(ServerAccount account, string accessToken, CancellationToken token, bool clearHistory = true)
    {
        var connected = await new AccountRouteService(RequireStore()).ConnectAsync(account.Id, accessToken, token);
        account = connected.Account;
        var candidate = connected.Client;
        try
        {
            var libraries = await candidate.GetLibrariesAsync(account.UserId, token);
            var shelves = await ReadHomeAsync(candidate, account.UserId, libraries.Items, token);
            token.ThrowIfCancellationRequested();
            CommitBrowsingRoute(account, candidate);
            if (clearHistory) { _history.Clear(); _forwardHistory.Clear(); }
            _location = new("首页", new(), BrowsePage.Home);
            _showingDetail = false;
            SourceContext.Text = $"{account.Kind} / {account.DisplayName}";
            ShowHome(libraries.Items, shelves);
            LibraryView.IsBackEnabled = false;
            ConnectionView.Visibility = Visibility.Collapsed;
            SelectCurrentAccount();
            UpdateAccounts(await RequireStore().ListAsync());
        }
        catch
        {
            if (!ReferenceEquals(_client, candidate)) candidate.Dispose();
            throw;
        }
    }

    /// <summary>取消正在执行的网络操作；不撤回已完成的本地账号提交。</summary>
    /// <param name="sender">取消按钮。</param>
    /// <param name="e">点击事件。</param>
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();

    /// <summary>获取当前条目全部媒体版本，明确选源后启动独立身份播放窗口；取消选择不启动播放器。</summary>
    /// <param name="sender">详情页播放按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void PlayClicked(object sender, RoutedEventArgs e)
    {
        if (_detailItem is not { } item || _account is not { } account) return;
        var compatibleAudio = CompatibleAudioChoice.Visibility == Visibility.Visible && CompatibleAudioChoice.IsChecked == true;
        await RunAsync(token => PlayItemAsync(item, account, token, compatibleAudio));
    }

    private void UpdateTitleBarTheme()
    {
        // 扩展标题栏不会自动跟随页面主题，显式同步系统按钮的前景色。
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var foreground = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonHoverBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(255, 48, 48, 48) : Windows.UI.Color.FromArgb(255, 229, 229, 229);
        titleBar.ButtonPressedBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(255, 64, 64, 64) : Windows.UI.Color.FromArgb(255, 204, 204, 204);
    }

    /// <summary>以实际所选条目建立播放协商及独立窗口；详情与多 CD 选段共用此入口，不能将分段进度写到主影片。</summary>
    private async Task PlayItemAsync(MediaItem item, ServerAccount account, CancellationToken token, bool compatibleAudio = false)
    {
        if (await TryPlayOfflineAsync(item, account, token)) return;
        var bitrate = VideoBitrateChoice.SelectedItem is ComboBoxItem { Tag: string value } ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var videoRequest = item.Type is "Movie" or "Episode" or "Video"
            ? new VideoPlaybackRequest(bitrate > 0 ? bitrate : null, CompatibleVideoChoice.IsChecked == true) : null;
        AudioQueue? audioQueue = item.Type is "MusicAlbum" or "Playlist"
            ? await _client!.GetAudioQueueAsync(account.UserId, item, token) : null;
        var playbackItem = audioQueue is null ? item : await _client!.GetItemAsync(account.UserId, audioQueue.Items[0].Id, token);
        if (audioQueue is not null) playbackItem = playbackItem with { PositionTicks = 0 };
        if (compatibleAudio && playbackItem.Type is not ("Audio" or "AudioBook")) throw new InvalidDataException("兼容音频仅支持音频条目。");
        var offer = await _client!.GetPlaybackOfferAsync(account.UserId, playbackItem.Id, token, compatibleAudio, videoRequest);
        PlaybackSource? selected = offer.Sources.Count == 1 ? offer.Sources[0] : null;
        if (selected is null)
        {
            var choices = new ComboBox { ItemsSource = offer.Sources, DisplayMemberPath = "Name", PlaceholderText = "选择媒体版本", HorizontalAlignment = HorizontalAlignment.Stretch };
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "选择播放版本", Content = choices,
                PrimaryButtonText = "播放", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
            // 用户必须明确选择多版本中的一项；不以列表顺序替代播放意图。
            choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedItem is PlaybackSource;
            using var cancelDialog = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            selected = (PlaybackSource)choices.SelectedItem;
        }
        token.ThrowIfCancellationRequested();
        _client.GetPlaybackMethod(offer, selected);
        var accessToken = await RequireStore().ReadTokenAsync(account.Id);
        token.ThrowIfCancellationRequested();
        var playbackClient = new MediaServerClient(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, accessToken);
        try
        {
            var output = playbackItem.Type is "Movie" or "Episode" or "Video"
                ? ReadVideoOutputSelection() : new();
            var window = new PlayerWindow(playbackClient, playbackItem, offer, selected, account.UserId, account.Id, RequireStore(), audioQueue, output);
            window.RouteRecovered += recovered =>
            {
                if (!_closed && ReferenceEquals(_playerWindow, window) && _account?.Id == recovered.Id)
                    QueueRouteCheck(confirmedAddress: recovered.BaseUri);
            };
            window.ReportingFailed += message => { if (!_closed) ShowError(message); };
            window.Closed += (_, _) =>
            {
                InvalidateHomeCache();
                if (ReferenceEquals(_playerWindow, window)) _playerWindow = null;
            };
            InvalidateHomeCache();
            _playerWindow?.Close();
            _playerWindow = window;
            window.Activate();
        }
        catch { playbackClient.Dispose(); throw; }
    }

    /// <summary>串行执行 UI 用例并在边界显示脱敏失败；关闭后禁止更新控件。</summary>
    /// <param name="action">接受取消信号的操作；不能吞掉异常或写凭据到状态文本。</param>
    /// <param name="clearStatus">用户操作清除旧提示；后台选路在实际变化或失败前保留原提示。</param>
    /// <returns>操作成功、取消或已显示失败后完成，不伪造成功状态。</returns>
    private async Task RunAsync(Func<CancellationToken, Task> action, bool clearStatus = true)
    {
        if (_operation is not null || _closed) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        SetBusy(true);
        if (clearStatus) Status.IsOpen = false;
        var initialClient = _client;
        var readFailures = initialClient?.ReadConnectionFailures ?? 0;
        try { await action(cancellation.Token); }
        catch (OperationCanceledException)
        {
            if (!_closed) ShowError(cancellation.IsCancellationRequested ? InterfaceText("OperationCancelled", "操作已取消。") : InterfaceText("OperationTimeout", "连接超时，请重试。"));
        }
        catch (Exception error)
        {
            // 只记录异常类型和调用栈，不记录 Message、请求参数或异常 Data 中可能存在的凭据。
            var diagnosticDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
            var diagnosticFailure = "";
            try
            {
                System.IO.Directory.CreateDirectory(diagnosticDirectory);
                await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(diagnosticDirectory, "operation-error.log"),
                    $"{DateTimeOffset.UtcNow:O} {error.GetType().FullName}{Environment.NewLine}{error.StackTrace}");
            }
            catch (Exception diagnosticError) when (diagnosticError is System.IO.IOException or UnauthorizedAccessException)
            {
                // 日志不可写不能掩盖原始失败；把诊断自身的失败同时展示给用户。
                diagnosticFailure = InterfaceText("OperationLogFailed", " 诊断日志写入失败。");
            }
            // 不展示底层异常 Message：网络异常可能包含服务器 URL 或敏感查询。
            if (!_closed) ShowError((error switch
            {
                HttpRequestException request when request.StatusCode is { } code => FormatInterfaceText("OperationHttpError", "服务器请求失败（HTTP {0}），请检查账号或权限。", (int)code),
                HttpRequestException => InterfaceText("OperationConnectionFailed", "无法连接服务器，请检查地址、网络和 TLS 证书。"),
                ArgumentException => InterfaceText("OperationInvalidArguments", "操作参数或服务器数据无效，请检查当前请求。"),
                System.Security.Cryptography.CryptographicException => InterfaceText("OperationCredentialsFailed", "保存的凭据无法解密，请移除该本地账号后重新登录。"),
                System.IO.FileNotFoundException => InterfaceText("OperationCredentialsMissing", "本地凭据文件缺失，请重新登录。"),
                System.IO.InvalidDataException => InterfaceText("OperationInvalidData", "服务器返回数据或本地配置无效。请检查服务器类型、地址和本地配置。"),
                TimeoutException when _loginDialogOpen => InterfaceText("OperationPairExpired", "本次配对等待已结束或配对码已失效，请重新获取配对码。"),
                NotSupportedException when _loginDialogOpen => InterfaceText("OperationPairUnsupported", "该服务器未启用 Quick Connect，请使用用户名和密码登录。"),
                NotSupportedException => InterfaceText("OperationPlaybackUnsupported", "服务器未提供可用播放路径，或该条目需要尚未接入的直播打开流程；请检查播放权限与版本。"),
                _ => FormatInterfaceText("OperationFailed", "操作失败（{0}），未完成当前请求。", error.GetType().Name)
            }) + diagnosticFailure);
        }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                SetBusy(false);
                if (!cancellation.IsCancellationRequested && !_rerouting && ReferenceEquals(initialClient, _client) &&
                    initialClient is not null && initialClient.ReadConnectionFailures > readFailures)
                    QueueRouteCheck(failedAddress: initialClient.BaseUri);
                ScheduleRouteCheck();
            }
        }
    }

    /// <summary>同步忙碌状态；保留取消按钮可用，阻止重复登录及跨账号请求竞争。</summary>
    /// <param name="busy">是否有用例进行中。</param>
    private void SetBusy(bool busy)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        LoginDialog.IsPrimaryButtonEnabled = !busy && _store is not null;
        LoginProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AddServerButton.IsEnabled = !busy && _store is not null;
        ThemeChoice.IsEnabled = FeaturedToggle.IsEnabled = LanguageChoice.IsEnabled = !busy && _preferencesLoaded;
        SearchBox.IsEnabled = !busy && (_account is not null || _location.Page == BrowsePage.Aggregate) && !_showingSettings;
        AccountNote.IsEnabled = PrivateAccount.IsEnabled = !busy;
        ServerAddress.IsEnabled = ServerType.IsEnabled = Username.IsEnabled = Password.IsEnabled = !busy;
        LoginMethod.IsEnabled = !busy;
        LibraryView.IsEnabled = !busy;
    }

    /// <summary>显示已脱敏的失败文本，状态栏只表达当前操作结果。</summary>
    /// <param name="message">不得包含密码、token 或完整请求 URL。</param>
    private void ShowError(string message)
    {
        var bar = _loginDialogOpen ? LoginStatus : Status;
        bar.Severity = InfoBarSeverity.Error;
        bar.Message = message;
        bar.IsOpen = true;
    }

    /// <summary>获取初始化成功的存储，初始化失败时禁止继续登录保存。</summary>
    /// <returns>存储实例；不可用时抛明确错误。</returns>
    private AccountStore RequireStore() => _store ?? throw new InvalidOperationException("账号存储尚未初始化。");

    /// <summary>把服务端可空状态转换为显示文本，不把未知当否。</summary>
    /// <param name="value">服务器状态，null 表示未返回。</param>
    /// <returns>是、否或未知。</returns>
    private static string StateText(bool? value) => value is null ? "未知" : value.Value ? "是" : "否";

    /// <summary>关闭窗口先取消任务再释放网络；不删除已保存账号。</summary>
    /// <param name="sender">当前窗口。</param>
    /// <param name="args">关闭事件。</param>
    private void WindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _downloadNoticeClock.Stop();
        _downloadNotifications?.Dispose();
        StopRouteMonitoring();
        CancelPosters();
        _operation?.Cancel();
        _playerWindow?.Close();
        _client?.Dispose();
        _readerWindow?.Close();
        _catalogWindow?.Close();
        _moviePilotWindow?.Close();
        _seerrWindow?.Close();
        _traktWindow?.Close();
        _adminWindow?.Close();
        _downloadWindow?.Close();
    }
}
