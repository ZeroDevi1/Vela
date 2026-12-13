using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 应用级依赖的组合根：进程内唯一，由 <see cref="App"/> 在启动时创建并通过构造函数下发给窗口与页面。
/// 页面不自行创建服务单例。须在界面线程创建与使用（<see cref="ServerStore"/> 的约束）。
/// </summary>
public sealed class AppModel : IDisposable
{
    private readonly IHost _host;
    /// <summary>服务器 id → (线路地址, client)。线路切换后地址变化，缓存随之失效。</summary>
    private readonly Dictionary<string, (Uri BaseUrl, MediaServerClient Client)> _clientCache = [];

    public ServerStore Servers { get; }
    public ServerLoginService Login { get; }
    /// <summary>多线路自动路由。</summary>
    public LineRouter LineRouter { get; }
    public NetworkStatus Network { get; }
    public PrivacyGuard Privacy { get; }
    public ILoggerFactory LoggerFactory { get; }
    /// <summary>「媒体库配置」偏好。</summary>
    public LibraryPreferences LibraryPreferences { get; }
    public ImageCache Images { get; }
    /// <summary>偏好设置的键值存储。</summary>
    public PreferencesStore Preferences { get; }
    /// <summary>播放偏好；播放器与设置页共用同一实例，修改即时生效。</summary>
    public Vela.Player.PlayerPreferences PlayerPreferences { get; }
    public FederatedSearchService Search { get; } = new();
    /// <summary>发现 / 目录：TMDB 凭据与跨服务器匹配。</summary>
    public CatalogService Catalog { get; }
    /// <summary>获奖作品查询；进程内共用以复用其结果缓存（Wikidata 公共服务有频率限制）。</summary>
    public WikidataAwardsClient Awards { get; } = new();
    /// <summary>MoviePilot 订阅与日历。</summary>
    public SubscriptionService Subscriptions { get; }
    /// <summary>各媒体服务器的 Seerr 连接。</summary>
    public SeerrService Seerr { get; }
    public TraktService Trakt { get; }
    /// <summary>离线下载；进行中的下载随进程结束而中断，下次启动时续跑。</summary>
    public DownloadManager Downloads { get; }

    /// <summary>主窗口内容区的版式分档，由主窗口随尺寸更新；变化时触发 <see cref="LayoutChanged"/>。</summary>
    public VelaLayout Layout
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            LayoutChanged?.Invoke();
        }
    } = VelaLayout.Regular;

    public event Action? LayoutChanged;

    /// <summary>
    /// 应用主题：<see cref="Microsoft.UI.Xaml.ElementTheme.Default"/> 为跟随系统。存为 <c>app.theme</c> = system / light / dark，
    /// 修改即时持久化并触发 <see cref="ThemeChanged"/>。播放器窗口不受影响（恒为深色）。
    /// </summary>
    public Microsoft.UI.Xaml.ElementTheme Theme
    {
        get => Preferences.GetString("app.theme") switch
        {
            "light" => Microsoft.UI.Xaml.ElementTheme.Light,
            "dark" => Microsoft.UI.Xaml.ElementTheme.Dark,
            _ => Microsoft.UI.Xaml.ElementTheme.Default
        };
        set
        {
            if (Theme == value) return;
            Preferences.Set("app.theme", value switch
            {
                Microsoft.UI.Xaml.ElementTheme.Light => "light",
                Microsoft.UI.Xaml.ElementTheme.Dark => "dark",
                _ => "system"
            });
            ThemeChanged?.Invoke();
        }
    }

    public event Action? ThemeChanged;

    /// <summary>
    /// 强调色来源：false 使用 Vela 品牌蓝（默认，保证跨端品牌识别）；true 跟随 Windows 系统个性化强调色。
    /// 存为 <c>app.accent.followSystem</c>，修改即时生效。
    /// </summary>
    public bool FollowSystemAccent
    {
        get => Preferences.Get("app.accent.followSystem", false);
        set
        {
            if (FollowSystemAccent == value) return;
            Preferences.Set("app.accent.followSystem", value);
            AccentChanged?.Invoke();
        }
    }

    public event Action? AccentChanged;

    /// <summary>网络请求超时选项（秒），对齐 specs/ia-and-settings.md §2.6。</summary>
    public static IReadOnlyList<int> TimeoutOptions { get; } = [15, 20, 30, 60, 120];

    /// <summary>全局网络请求超时（秒，默认 30）。修改后对所有新发出的接口请求立即生效。</summary>
    public int RequestTimeoutSeconds
    {
        get => Math.Clamp(Preferences.Get("app.network.requestTimeoutSeconds", 30), 5, 300);
        set
        {
            var clamped = Math.Clamp(value, 5, 300);
            Preferences.Set("app.network.requestTimeoutSeconds", clamped);
            HttpApiClient.DefaultTimeout = TimeSpan.FromSeconds(clamped);
        }
    }

    /// <summary>仅在非计费网络（如 Wi-Fi / 有线）下下载；开启后切到热点或计费连接时自动暂停新下载。</summary>
    public bool WifiOnlyDownloads
    {
        get => Preferences.Get("app.downloads.wifiOnly", false);
        set
        {
            if (WifiOnlyDownloads == value) return;
            Preferences.Set("app.downloads.wifiOnly", value);
            Downloads.SetMeteredBlocked(value && Network.IsMetered);
        }
    }

    /// <summary>应用内版本检查器（查询 GitHub Releases 的 <c>windows-v*</c> 发行版）。</summary>
    public AppUpdateChecker UpdateChecker { get; } = new();

    /// <summary>打开播放器的处理函数，由播放器模块在启动时设置；未设置时界面不显示播放入口。</summary>
    public Action<PlaybackRequest>? PlayHandler { get; set; }

    public bool CanPlay => PlayHandler is not null;

    /// <summary>发起播放；播放器尚未接入时不做任何事（界面此时不会显示播放入口）。</summary>
    public void Play(PlaybackRequest request) => PlayHandler?.Invoke(request);

    /// <summary>主窗口句柄，系统认证对话框挂在它上面；主窗口创建后由它设置，之前为 0。</summary>
    public nint WindowHandle { get; set; }

    /// <summary>应用级轻量提示事件（如图片保存结果），由主窗口展示数秒后自动收起。</summary>
    public event Action<string, bool>? NoticeRequested;

    public void ShowNotice(string message, bool isError = false) => NoticeRequested?.Invoke(message, isError);

    /// <summary>构建服务并读取已保存的服务器；首次运行时迁入重做前的账号。不访问网络。</summary>
    /// <exception cref="IOException">设备 id 无法写入数据目录。</exception>
    public AppModel()
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        void Dispatch(Action action) => dispatcher.TryEnqueue(() => action());

        // 空宿主：不读 appsettings / 环境变量，也不启用默认的控制台与 Windows 事件日志提供程序。
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.AddDebug();
        builder.Services.AddSingleton(_ =>
            DeviceIdentity.Current(new ProtectedDataStore(VelaPaths.Credentials, "app.vela.device")));
        builder.Services.AddSingleton(_ => new ProtectedDataStore(VelaPaths.Credentials));
        builder.Services.AddSingleton(services => new ServerStore(
            services.GetRequiredService<ClientIdentity>(), services.GetRequiredService<ProtectedDataStore>(), VelaPaths.Root));
        builder.Services.AddSingleton(services => new ServerLoginService(services.GetRequiredService<ClientIdentity>()));
        builder.Services.AddSingleton(services => new LineRouter(services.GetRequiredService<ServerStore>(), Dispatch));
        builder.Services.AddSingleton(_ => new NetworkStatus(Dispatch));
        builder.Services.AddSingleton<IDeviceAuthenticator>(_ => new WindowsDeviceAuthenticator(() => WindowHandle));
        builder.Services.AddSingleton<PrivacyGuard>();
        builder.Services.AddSingleton(_ => new PreferencesStore(Path.Combine(VelaPaths.Root, "preferences.json")));
        builder.Services.AddSingleton<LibraryPreferences>();
        builder.Services.AddSingleton(services => new ImageCache(
            Path.Combine(VelaPaths.Root, "cache", "images"), services.GetRequiredService<PreferencesStore>()));
        _host = builder.Build();

        LoggerFactory = _host.Services.GetRequiredService<ILoggerFactory>();
        Servers = _host.Services.GetRequiredService<ServerStore>();
        Login = _host.Services.GetRequiredService<ServerLoginService>();
        LineRouter = _host.Services.GetRequiredService<LineRouter>();
        Network = _host.Services.GetRequiredService<NetworkStatus>();
        Privacy = _host.Services.GetRequiredService<PrivacyGuard>();
        LibraryPreferences = _host.Services.GetRequiredService<LibraryPreferences>();
        Images = _host.Services.GetRequiredService<ImageCache>();
        Preferences = _host.Services.GetRequiredService<PreferencesStore>();
        PlayerPreferences = new Vela.Player.PlayerPreferences(Preferences);
        // 外部服务凭据与服务器 token 分开存放（不同的用途命名空间），互不可读。
        var connections = new ProtectedDataStore(VelaPaths.Credentials, "app.vela.connections");
        Catalog = new CatalogService(connections);
        Subscriptions = new SubscriptionService(Preferences, connections);
        Seerr = new SeerrService(Preferences, connections);
        var traktLogger = LoggerFactory.CreateLogger<TraktService>();
        HttpApiClient.DefaultTimeout = TimeSpan.FromSeconds(RequestTimeoutSeconds);
        Downloads = new DownloadManager(VelaPaths.Root, Client);
        Downloads.SetMeteredBlocked(WifiOnlyDownloads && Network.IsMetered);
        Trakt = new TraktService(Preferences, connections, reason => traktLogger.LogWarning("Trakt scrobble 失败：{Reason}", reason));

        // 图片控件经磁盘缓存取图并支持右键/长按保存到设备；海报角标与标题对齐跟随偏好。
        RemoteImage.Loader = Images.FileAsync;
        RemoteImage.CancellableLoader = Images.FileAsync;
        RemoteImage.SaveHandler = (url, name) => ImageSaver.SaveAsync(this, url, name);
        ApplyPosterOptions();
        LibraryPreferences.PropertyChanged += (_, _) => ApplyPosterOptions();
        // 统计图片磁盘缓存并按上限淘汰；之后写入时累计维护。
        _ = Images.TrimAsync();

        // 须在创建任何 client 之前设置，失败回调才会进入路由器。
        Servers.TransportFailureHandler = LineRouter.ReportTransportFailure;
        MigrateLegacyAccounts();

        // 启动时按当前网络评估一次线路，之后随网络变化评估。
        LineRouter.HandleAccessChange(Network.Access);
        // 须在设置传输失败回调与迁移账号之后：续跑会创建 client。
        Downloads.ResumeInterrupted();
        Network.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(NetworkStatus.Access)) LineRouter.HandleAccessChange(Network.Access);
            if (change.PropertyName == nameof(NetworkStatus.IsMetered)) Downloads.SetMeteredBlocked(WifiOnlyDownloads && Network.IsMetered);
        };
    }

    /// <summary>
    /// 返回服务器对应的 client，并按「服务器 + 当前线路」缓存，避免每次取图片地址都解密 token。
    /// 服务器不存在或 token 缺失时为 null。
    /// </summary>
    public MediaServerClient? Client(string serverId)
    {
        var server = Servers.Servers.FirstOrDefault(candidate => candidate.Id == serverId);
        if (server is null) return null;
        if (_clientCache.TryGetValue(serverId, out var cached) && cached.BaseUrl == server.BaseUrl) return cached.Client;
        try
        {
            var client = Servers.Client(server);
            _clientCache[serverId] = (server.BaseUrl, client);
            return client;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    public MediaServerClient? ActiveClient => Servers.ActiveServer is { } server ? Client(server.Id) : null;

    /// <summary>当前服务器是否可以展示内容：私密服务器必须在本进程内解锁过。没有服务器时为 false。</summary>
    public bool IsActiveServerAccessible =>
        Servers.ActiveServer is { } server && (!server.IsPrivate || Privacy.IsUnlocked(server.Id));

    public Uri? ImageUrl(MediaItem item, MediaImageKind kind, int maxWidth) =>
        Client(item.ServerId)?.ImageUrl(item, kind, maxWidth, LibraryPreferences.EmbyPosterEnhancer);

    /// <summary>
    /// 跨服务器聚合（搜索、目录匹配、聚合继续观看）的数据源。私密服务器无论是否解锁都不参与聚合，
    /// 只能切换为当前服务器后单独浏览，避免其内容混入公共结果。
    /// </summary>
    public IReadOnlyList<FederatedSearchSource> SearchableSources =>
    [
        .. Servers.Servers
            .Where(server => !server.IsPrivate)
            .Select(server => Client(server.Id) is { } client ? new FederatedSearchSource(server.Id, server.DisplayName, client) : null)
            .OfType<FederatedSearchSource>()
    ];

    private void ApplyPosterOptions()
    {
        PosterDisplayOptions.TitleCentered = LibraryPreferences.TitleAlignment == TitleAlignment.Center;
        PosterDisplayOptions.ShowRating = LibraryPreferences.ShowRating;
        PosterDisplayOptions.ShowPlayedMark = LibraryPreferences.ShowPlayedMark;
        PosterDisplayOptions.ShowUnplayedCount = LibraryPreferences.ShowUnplayedCount;
    }

    /// <summary>迁移结果只写日志（不含 token）；迁移失败的账号需要用户重新登录。</summary>
    private void MigrateLegacyAccounts()
    {
        if (LegacyAccountMigration.RunIfNeeded(Servers, VelaPaths.LegacyClient) is not { } result) return;
        var logger = LoggerFactory.CreateLogger<AppModel>();
        logger.LogInformation("已从旧账号库迁入 {Count} 个账号", result.Migrated);
        foreach (var failure in result.Failures) logger.LogWarning("旧账号未迁入：{Reason}", failure);
    }

    public void Dispose()
    {
        Network.Dispose();
        Downloads.Dispose();
        _host.Dispose();
    }
}
