using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.Network;
using Vela.Player;

namespace Vela.App.Player;

/// <summary>
/// 一次播放会话的编排：选流（按内核能力请求服务器）→ 定内核 → 加载 → 音轨 / 字幕 → 上报、片段、下一集。
/// 与界面无关的判定都在 <see cref="PlaybackRules"/> / <see cref="PlaybackEngineChoice"/>；这里只负责把它们串起来。
/// 生命周期：随播放器窗口创建，<see cref="StartAsync"/> 起播，切集复用同一实例，<see cref="CloseAsync"/> 后不可再用。
/// 只在 UI 线程使用。
/// </summary>
public sealed partial class PlayerSession : ObservableObject
{
    /// <summary>关闭时等待「停止」上报送达的上限；超过后不再等待，避免服务器不可达时窗口关不掉。</summary>
    private static readonly TimeSpan StopReportTimeout = TimeSpan.FromSeconds(3);
    /// <summary>转码流里，定位目标超出已缓冲位置多少秒就改为重新选流（服务器不响应远处分片的请求，见 <see cref="HlsPlaylist"/>）。</summary>
    private const double TranscodeSeekReach = 15;
    /// <summary>取转码播放列表用。地址带 token，不得写入日志。</summary>
    private static readonly HttpClient PlaylistHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly AppModel _model;
    private readonly PlayerPreferences _preferences;
    private readonly TrackMemory _trackMemory;
    private readonly PlaybackSegmentProvider _segmentProvider = new(new CommunitySegmentsClient());
    private readonly AutoSkipState _autoSkip = new();
    private readonly DispatcherQueueTimer _ticker;
    private readonly ILogger _logger;

    private PlaybackRequest _request;
    private MediaServerClient? _client;
    private SavedServer? _server;
    private PlaybackReporter? _reporter;
    /// <summary>每次起播 / 重新选流 / 关闭时递增；异步步骤完成后据此丢弃过期结果。</summary>
    private int _generation;
    /// <summary>内核加载完成后还需应用音轨 / 字幕并发送 Start 上报。</summary>
    private bool _pendingApply;
    /// <summary>当前条目已定过音轨 / 字幕（重新选流时沿用，不再按偏好重选）。</summary>
    private bool _tracksChosen;
    /// <summary>当前条目已自动重试过一次；再失败就显示错误卡。</summary>
    private bool _retried;
    private bool _endHandled;
    /// <summary>当前条目改为「服务器转码为 4K」。</summary>
    private bool _downscaled;
    /// <summary>mpv 无法创建（缺少 libmpv 或初始化失败），本会话内只用系统内核。</summary>
    private bool _mpvUnavailable = !MpvEngine.IsAvailable;
    private bool _closed;
    /// <summary>会话关闭时取消后台 mpv 初始化，避免窗口已关仍泄漏原生句柄。</summary>
    private readonly CancellationTokenSource _sessionCts = new();
    private CancellationTokenSource? _itemCts;
    /// <summary>起播期间在后台线程与服务端请求并行预热的 mpv 内核。</summary>
    private Task<MpvEngine?>? _mpvWarmupTask;
    /// <summary>当前已挂载提前 EOF 监听的 mpv 实例。</summary>
    private MpvEngine? _hookedMpvEngine;
    /// <summary>当前条目的提前 EOF 自动重连计数与上次中断位置（秒）。</summary>
    private int _prematureEofRetries;
    private double _lastPrematureEofPosition;
    /// <summary>当前 <see cref="Episodes"/> 所属的剧集 id；同剧内切集时复用，避免重复向服务器全量拉取。</summary>
    private string? _episodesSeriesId;
    /// <summary>进行中的相邻剧集加载取消源；切集或关闭会话时取消。</summary>
    private CancellationTokenSource? _neighboursCts;
    /// <summary>多段文件的全部段 id（按顺序）；在段之间切换时保留，换到其他条目时清空。</summary>
    private IReadOnlyList<string> _partIds = [];
    /// <summary><see cref="_partIds"/> 第一段要播放的版本（见 <see cref="PlaybackOptions.PartsSourceId"/>）；与 <see cref="_partIds"/> 同时保留 / 清空。</summary>
    private string? _partsSourceId;
    /// <summary>
    /// 「预加载下一集」已取好的码流：所属条目、按哪个内核的能力选的流、选流时用的起播位置。
    /// 切到该条目且三者都与实际起播一致时直接使用，否则丢弃（见 <see cref="DiscardPreloaded"/>）。
    /// </summary>
    private (string ItemId, PlaybackEngineKind Engine, double Start, ResolvedStream Stream)? _preloaded;
    /// <summary>进行中的预加载；同一时刻至多一个。</summary>
    private Task? _preloadTask;
    /// <summary>上次发给 Trakt 的暂停状态；null 表示当前条目尚未 scrobble start（结束、切集、关闭时发 stop 并清空）。</summary>
    private bool? _traktPaused;
    /// <summary>单文件 ISO 镜像的本地回环 Range 代理；仅当前直放已拆包 ISO 时非 null。</summary>
    private IsoHttpProxy? _isoProxy;
    /// <summary>从 ISO 原盘播放列表解析出的主片时长（秒）；用于服务器未提供 RunTimeTicks 时补全总时长。</summary>
    private double? _isoResolvedDuration;

    public PlayerController Controller { get; }
    /// <summary>播放器窗口所在的显示器当前是否输出 HDR；创建 mpv 内核时读取。null 时按 SDR。</summary>
    private readonly Func<bool>? _isHdrDisplay;
    /// <summary>拖动 / 悬停进度时的预览帧调度器（优先服务器 Trickplay/BIF，回退本地 mpv 关键帧，支持 VR 展平）。</summary>
    public ScrubPreviewCoordinator Preview { get; }

    [ObservableProperty] public partial MediaItem? Item { get; private set; }
    /// <summary>当前码流；外部地址播放或尚未选流时为 null。</summary>
    [ObservableProperty] public partial ResolvedStream? Stream { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; }
    [ObservableProperty] public partial string? Subtitle { get; private set; }
    /// <summary>正在请求服务器（起播或重新选流）。</summary>
    [ObservableProperty] public partial bool IsPreparing { get; private set; }
    /// <summary>无法继续播放的原因；非 null 时界面显示错误卡。</summary>
    [ObservableProperty] public partial string? Error { get; private set; }
    /// <summary>当前音轨（<c>MediaStream.Index</c>）。</summary>
    [ObservableProperty] public partial int? AudioIndex { get; private set; }
    /// <summary>当前字幕（<c>MediaStream.Index</c>）；null 为关闭。</summary>
    [ObservableProperty] public partial int? SubtitleIndex { get; private set; }
    [ObservableProperty] public partial QualityOption Quality { get; private set; } = QualityOption.Original;
    [ObservableProperty] public partial AudioTranscodeMode AudioTranscodeMode { get; private set; } = AudioTranscodeMode.Auto;
    /// <summary>当前片源可选的串流画质档位：过滤高于片源高度的分辨率，始终保留「原画」与当前已选档位。</summary>
    public IReadOnlyList<QualityOption> AvailableQualityOptions =>
        QualityOption.ForStreaming(Stream?.MediaSource.VideoStream?.Height, Quality);
    [ObservableProperty] public partial MediaItem? NextItem { get; private set; }
    [ObservableProperty] public partial MediaItem? PreviousItem { get; private set; }
    /// <summary>当前条目所在剧集的全部单集（按播出顺序）；不是剧集或尚未取到时为空。</summary>
    [ObservableProperty] public partial IReadOnlyList<MediaItem> Episodes { get; private set; } = [];
    /// <summary>多段文件（CD1/CD2…）的全部段条目；不是分段影片时为空。</summary>
    [ObservableProperty] public partial IReadOnlyList<MediaItem> Parts { get; private set; } = [];
    /// <summary>当前加载的本地外挂字幕文件名；未加载时为 null。</summary>
    [ObservableProperty] public partial string? LocalSubtitleName { get; private set; }

    /// <param name="isHdrDisplay">播放器窗口所在显示器当前是否输出 HDR；每次创建 mpv 内核时调用（窗口可能已移到别的显示器）。</param>
    public PlayerSession(AppModel model, PlaybackRequest request, Func<bool>? isHdrDisplay = null)
    {
        _model = model;
        _isHdrDisplay = isHdrDisplay;
        _request = request;
        _preferences = model.PlayerPreferences;
        Quality = QualityOption.FromProfile(_preferences.StreamingQuality);
        AudioTranscodeMode = _preferences.AudioTranscodeMode;
        _trackMemory = new TrackMemory(model.Preferences);
        _logger = model.LoggerFactory.CreateLogger<PlayerSession>();
        Title = request.Title;
        // 构造时使用轻量占位内核，不阻塞窗口首帧激活；真实 mpv 会话在 StartAsync 中于后台线程并行初始化。
        Controller = new PlayerController(new PendingPlaybackEngine(_mpvUnavailable ? PlaybackEngineKind.System : PlaybackEngineKind.Mpv), _preferences)
        {
            OnPlayNext = () => _ = PlayNextAsync(),
            OnPlayPrevious = () => _ = PlayPreviousAsync(),
            SeekInterceptor = InterceptSeek
        };
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        Preview = new ScrubPreviewCoordinator(
            action => dispatcher.TryEnqueue(() => action()),
            () => Controller.VrEnabled && Controller.EffectiveVrLayout is { } layout ? (layout, Controller.VrView) : null);
        _ticker = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _ticker.Interval = TimeSpan.FromSeconds(1);
        _ticker.Tick += (_, _) => CrashLog.Guard(Tick);
    }

    /// <summary>当前播放条目是否来自私密服务器。</summary>
    public bool IsPrivate =>
        _server?.IsPrivate == true ||
        (_request.ServerId is { } serverId && _model.Servers.Servers.FirstOrDefault(server => server.Id == serverId)?.IsPrivate == true);

    /// <summary>当前视频会话所属的私密服务器 ID；非私密服务器或外部地址为 null。</summary>
    public string? PrivateServerId => IsPrivate ? (_server?.Id ?? _request.ServerId) : null;

    /// <summary>mpv 是否可用（「切换内核」菜单据此决定是否显示 mpv）。</summary>
    public bool MpvAvailable => !_mpvUnavailable;

    /// <summary>是否有服务器条目（外部地址播放时没有音轨 / 字幕 / 画质选项）。</summary>
    public bool HasServerItem => _request.ItemId is not null;

    /// <summary>条目海报地址（系统「正在播放」与详情面板的缩略图）：剧集优先取所属剧集海报，其余回退主图与背景图。</summary>
    public Uri? PosterUrl(MediaItem item)
    {
        if (item.Kind == MediaItemKind.Episode && item.SeriesId is { Length: > 0 } seriesId && _client is { } client)
        {
            return client.PrimaryImageUrl(seriesId, 480);
        }
        return _model.ImageUrl(item, MediaImageKind.Primary, 480)
            ?? _model.ImageUrl(item, MediaImageKind.Backdrop, 480);
    }

    /// <summary>当前条目的作品 Logo 地址（剧集自动取剧集 Logo）；无 Logo 时为 null。</summary>
    public Uri? LogoUrl => Item is { } item && _client is { } client ? client.LogoUrl(item, 480) : null;

    /// <summary>章节缩略图地址；外部地址或无客户端时为 null。</summary>
    public Uri? ChapterImageUrl(int index, MediaChapter chapter) =>
        Item is { } item && _client is { } client ? client.ChapterImageUrl(item.Id, index, chapter, 320) : null;

    /// <summary>单集横版截图地址。</summary>
    public Uri? EpisodeImageUrl(MediaItem episode) =>
        _client is { } client
            ? client.ImageUrl(episode, MediaImageKind.Primary, 320) ?? client.ImageUrl(episode, MediaImageKind.Backdrop, 320)
            : null;

    // 起播

    /// <summary>起播当前请求。失败不抛出，原因写入 <see cref="Error"/>。</summary>
    public async Task StartAsync()
    {
        if (_closed) return;
        var generation = ++_generation;
        _itemCts?.Cancel();
        _itemCts?.Dispose();
        var token = (_itemCts = new CancellationTokenSource()).Token;
        CancelNeighboursLoad();
        Controller.Segments = [];
        _prematureEofRetries = 0;
        _lastPrematureEofPosition = 0;
        IsPreparing = true;
        Error = null;
        _ticker.Start();
        try
        {
            if (_request.Url is { } url)
            {
                IsoHttpProxy? pendingProxy = null;
                try
                {
                    var playbackUrl = url;
                    double expectedDuration = 0;
                    if (!_mpvUnavailable && IsIsoUrl(url))
                    {
                        pendingProxy = await IsoHttpProxy.TryOpenAsync(url, null, _sessionCts.Token);
                        if (generation != _generation || _closed) return;
                        if (pendingProxy is not null)
                        {
                            playbackUrl = pendingProxy.PlaybackUrl;
                            expectedDuration = pendingProxy.DurationSeconds ?? 0;
                        }
                    }
                    if (!await UseEngineAsync(_mpvUnavailable ? PlaybackEngineKind.System : PlaybackEngineKind.Mpv, generation)) return;
                    ReplaceIsoProxy(pendingProxy);
                    pendingProxy = null;
                    Controller.Load(new PlaybackSource
                    {
                        Url = playbackUrl, Title = _request.Title, ForwardBufferSeconds = _preferences.ForwardBufferSeconds, UsesDefaultSubtitle = true,
                        ExpectedDuration = expectedDuration,
                        // 外部地址没有服务器元数据，只按路径（文件名）识别 VR 排布。
                        VrLayout = VRLayoutParser.Parse(mediaSourcePath: url.AbsolutePath)
                    });
                    Preview.Configure(null, null, null, MpvEngine.IsAvailable ? playbackUrl : null, 0, _model.Network.IsMetered);
                    Controller.OnScrubPreview = Preview.Request;
                    return;
                }
                finally
                {
                    pendingProxy?.Dispose();
                }
            }
            // 在后台线程提前预热 mpv，与下方服务器 Item / PlaybackInfo 网络请求并行执行，消除点击播放卡顿。
            StartMpvWarmupIfNeeded();
            _server = _model.Servers.Servers.FirstOrDefault(server => server.Id == _request.ServerId);
            _client = _model.Client(_request.ServerId!);
            if (_server is null || _client is null) throw new InvalidOperationException("服务器不存在或尚未登录");
            // 重新取一次条目：列表里的续播位置可能已过期。
            var item = await _client.ItemAsync(_request.ItemId!, token);
            if (generation != _generation) return;
            Item = item;
            Title = item.Kind == MediaItemKind.Episode ? item.SeriesName ?? item.Name : item.Name;
            Subtitle = item.Kind == MediaItemKind.Episode ? string.Join(" · ", new[] { item.EpisodeLabel, item.Name }.Where(text => !string.IsNullOrEmpty(text))) : null;
            var options = _request.Options;
            if (options.PartIds is { } given && given.Contains(item.Id))
            {
                _partIds = given;
                _partsSourceId = options.PartsSourceId;
            }
            else if (!_partIds.Contains(item.Id))
            {
                _partIds = [];
                _partsSourceId = null;
            }
            var start = options.StartPosition ?? PlaybackRules.ResumePosition(item, _preferences.ResumePlayback && !options.StartFromBeginning);
            await ResolveAndLoadAsync(item, start, resetMetadata: true, generation);
            if (generation != _generation) return;
            _ = LoadSegmentsAsync(item, token);
            _ = LoadNeighboursAsync(item, generation);
        }
        catch (OperationCanceledException) when (_closed || generation != _generation)
        {
            // 窗口关闭中断了后台初始化，无需提示错误。
        }
        catch (Exception error) when (error is ApiException or PlaybackResolveException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            if (generation == _generation) Error = error.Message;
        }
        finally
        {
            if (generation == _generation) IsPreparing = false;
        }
    }

    /// <summary>选流、定内核并交给内核加载。调用方负责异常处理与过期检查。</summary>
    /// <param name="forceEngine">用户在「切换内核」或失败重试时指定的内核；null 按偏好。</param>
    private async Task ResolveAndLoadAsync(MediaItem item, double start, bool resetMetadata, int generation, PlaybackEngineKind? forceEngine = null)
    {
        var client = _client!;
        var token = _itemCts?.Token ?? _sessionCts.Token;
        var options = _request.Options;
        var mode = forceEngine switch
        {
            PlaybackEngineKind.Mpv => PlaybackEngineMode.Mpv,
            PlaybackEngineKind.System => PlaybackEngineMode.System,
            _ => _preferences.EngineMode
        };
        if (_mpvUnavailable) mode = PlaybackEngineMode.System;

        Task<ResolvedStream> Resolve(PlaybackEngineKind kind, int? audio = null, int? burn = null, bool allowIsoDirect = true) => PlaybackResolver.ResolveAsync(
            item, _server!, client,
            EffectiveCapabilitiesFor(kind, includeDownscale: true),
            kind == PlaybackEngineKind.Mpv ? DeviceProfileKind.Mpv : DeviceProfileKind.MediaPlayer,
            // 从其他段回到第一段时沿用详情页选中的版本，否则会按「视频首选版本」换到别的版本（例如没有分段的平面版）。
            options.MediaSourceId ?? (_partIds.Count > 0 && _partIds[0] == item.Id ? _partsSourceId : null),
            _model.LibraryPreferences.PreferredVersion, start, audio, burn,
            cancellationToken: token, allowIsoDirect: allowIsoDirect);

        // 1. 按请求内核的能力选流；单文件 ISO 先尝试本地拆包主片由 mpv 直放，失败或非 ISO 原盘再回退系统内核 / 服务器转码。
        var requested = PlaybackEngineChoice.RequestedEngine(mode);
        ResolvedStream stream;
        var fromPreload = false;
        // 预加载过的下一集：服务器已打开文件 / 开始转码，直接使用。只在默认选项、同一内核、同一起播位置、未降分辨率时才等价。
        if (_preloaded is { } ready && ready.ItemId == item.Id && ready.Engine == requested && Math.Abs(ready.Start - start) < 1
            && options == new PlaybackOptions() && forceEngine is null && !_downscaled)
        {
            stream = ready.Stream;
            _preloaded = null;
            fromPreload = true;
        }
        else
        {
            DiscardPreloaded();
            stream = await Resolve(requested);
        }
        if (generation != _generation) return;

        IsoHttpProxy? pendingIsoProxy = null;
        var isoUnwrapped = false;
        try
        {
            if (stream.IsIsoDirectCandidate)
            {
                var canUnwrapWithMpv = !_mpvUnavailable
                    && forceEngine != PlaybackEngineKind.System
                    && (mode != PlaybackEngineMode.System || stream.IsoFallbackTranscodingUrl is null);
                if (canUnwrapWithMpv)
                {
                    pendingIsoProxy = await IsoHttpProxy.TryOpenAsync(stream.Url, stream.HttpHeaders, token);
                    if (generation != _generation || _closed) return;
                }
                if (pendingIsoProxy is not null)
                {
                    isoUnwrapped = true;
                    requested = PlaybackEngineKind.Mpv;
                    stream = stream with
                    {
                        Url = pendingIsoProxy.PlaybackUrl,
                        Method = StreamMethod.DirectPlay,
                        HttpHeaders = new Dictionary<string, string>(),
                        IsIsoDirectCandidate = false
                    };
                }
                else if (stream.IsoFallbackTranscodingUrl is { } fallback)
                {
                    stream = stream with
                    {
                        Url = fallback,
                        Method = StreamMethod.Transcode,
                        HttpHeaders = new Dictionary<string, string>(),
                        IsIsoDirectCandidate = false
                    };
                }
                else
                {
                    throw new PlaybackResolveException(PlaybackResolveErrorKind.DiscNeedsServer);
                }
            }

            var source = stream.MediaSource;
            var limitation = PlaybackEngineChoice.MpvLimitationFor(
                new PlaybackEngineChoice.SourceTraits(!isoUnwrapped && source.IsDiscImage, source.VideoStream?.DolbyVisionProfile));
            if (PlaybackEngineChoice.SwitchesToSystemForLimitation(mode, requested, limitation))
            {
                requested = PlaybackEngineKind.System;
                if (fromPreload) StopEncoding(stream);
                fromPreload = false;
                stream = await Resolve(requested, allowIsoDirect: false);
                if (generation != _generation) return;
                source = stream.MediaSource;
            }

            // 2. 定音轨与字幕：同一条目重新选流时沿用当前选择；AudioStreamIndex == -1 表示详情页预选了「关闭（静音）」。
            int? subtitle, audio;
            var preselectedMuted = !_tracksChosen && options.AudioStreamIndex == -1;
            if (_tracksChosen)
            {
                (subtitle, audio) = (SubtitleIndex, AudioIndex);
            }
            else
            {
                // 图形字幕只有 mpv 直放时能由内核渲染，其余情况要服务器烧录。
                var graphicNeedsBurnIn = requested == PlaybackEngineKind.System || stream.Method == StreamMethod.Transcode;
                subtitle = PlaybackRules.InitialSubtitle(
                    source, options.SubtitleStreamIndex,
                    _preferences.RememberSubtitle ? _trackMemory.SubtitleLanguage(item) : null, _preferences.PreferredSubtitleLanguage,
                    candidate => graphicNeedsBurnIn && !candidate.IsTextSubtitle);
                var defaultAudio = source.DefaultAudioStreamIndex ?? source.AudioStreams.FirstOrDefault()?.Index;
                var requestedAudio = options.AudioStreamIndex is >= 0 ? options.AudioStreamIndex : null;
                audio = requestedAudio ?? PlaybackRules.PreferredAudio(
                    source, defaultAudio, _preferences.RememberAudioTrack ? _trackMemory.AudioLanguage(item) : null, _preferences.PreferredAudioLanguage)
                    ?? defaultAudio;
            }
            var subtitleStream = source.SubtitleStreams.FirstOrDefault(candidate => candidate.Index == subtitle);

            // 3. 转码流（及系统内核）里的图形字幕要服务器烧录，非默认音轨也要写进转码请求。
            var burn = subtitleStream is { IsTextSubtitle: false } && (requested == PlaybackEngineKind.System || stream.Method == StreamMethod.Transcode)
                ? subtitle
                : null;
            var transcodeAudio = stream.Method == StreamMethod.Transcode && audio != source.DefaultAudioStreamIndex ? audio : null;
            if (burn is not null || transcodeAudio is not null)
            {
                // 预加载的码流没带这些参数，要换一路：先结束它的转码。
                if (fromPreload) StopEncoding(stream);
                stream = await Resolve(requested, transcodeAudio, burn, allowIsoDirect: false);
                if (generation != _generation) return;
                source = stream.MediaSource;
            }
            var actual = requested;
            var directPlay = stream.Method == StreamMethod.DirectPlay;

            // 4. 先结束旧码流的上报（服务器随之结束旧转码进程）：若晚于新码流起播才送达，服务器可能把新转码一并结束。
            if (_reporter is { } previousReporter)
            {
                _reporter = null;
                await Task.WhenAny(previousReporter.StopAsync(Controller.Engine.CurrentTime), Task.Delay(StopReportTimeout));
                if (generation != _generation) return;
            }

            // 5. 转码流：把播放列表裁到起播点，播放器要的第一片就是服务器正在转码的那一片。
            var playlist = stream.Method == StreamMethod.Transcode ? await TrimmedPlaylistAsync(stream.Url, start) : null;
            if (generation != _generation) return;

            // 6. 换上内核并加载；外挂字幕与应用绘制的字幕等内核就绪后在 Tick 中应用。
            // mpv / 系统内核在 302 跳转时无法按响应头改写 User-Agent；对直放流先做单跳探测，
            // 仅当服务端返回 X-Redirect-User-Agent（如 CloudDrive2 115 CDN 直链）时直接把目标地址与覆写头交给内核。
            var effectiveUrl = stream.Url;
            IReadOnlyDictionary<string, string> effectiveHeaders = stream.HttpHeaders;
            if (directPlay && !isoUnwrapped)
            {
                var probed = await DirectRedirectCache.ProbeDirectRedirectAsync(stream.Url, stream.HttpHeaders, token);
                if (generation != _generation) return;
                if (probed is { OverrideUserAgent.Length: > 0 })
                {
                    effectiveUrl = probed.TargetUrl;
                    effectiveHeaders = probed.Headers;
                }
            }
            if (!await UseEngineAsync(actual, generation)) return;
            ReplaceIsoProxy(pendingIsoProxy);
            pendingIsoProxy = null;
            if (preselectedMuted) Controller.Engine.SetMuted(true);
            Stream = stream;
            AudioIndex = audio;
            SubtitleIndex = subtitle;
            _tracksChosen = true;
            _pendingApply = true;
            _endHandled = false;
            Controller.Load(
                new PlaybackSource
                {
                    Url = effectiveUrl, Title = Title, Subtitle = Subtitle, StartTime = start, ForwardBufferSeconds = _preferences.ForwardBufferSeconds,
                    HttpHeaders = effectiveHeaders,
                    Bitrate = source.Bitrate,
                    ExpectedDuration = _isoResolvedDuration ?? (item.RunTimeTicks is > 0 ? Ticks.Seconds(item.RunTimeTicks.Value) : 0),
                    VrLayout = VRLayoutParser.Parse(
                        source.Path, item.Path, item.Name, source.Name, item.Tags, item.Video3DFormat, source.VideoStream?.Width, source.VideoStream?.Height),
                    HlsPlaylist = playlist?.Text, TimeOffset = playlist?.Offset ?? 0,
                    // 服务器的默认音轨（Emby 会记住上次选择）不一定是文件里标记的默认轨，直放时须明确告诉内核。
                    // 转码流里只有服务器选好的一条音轨，且不带字幕轨：序号只对直放有意义。
                    AudioOrdinal = directPlay && audio is { } audioIndex ? PlaybackRules.EmbeddedOrdinal(source.AudioStreams, audioIndex) : null,
                    SubtitleOrdinal = directPlay && subtitleStream is { IsExternal: not true }
                        ? PlaybackRules.EmbeddedOrdinal(source.SubtitleStreams, subtitleStream.Index)
                        : null
                },
                resetMetadata);
            // 优先走服务器 Trickplay / Emby BIF（转码流同样支持），无索引时自动回退本地 mpv 关键帧抽帧并温和预热章节节点。
            Preview.Configure(
                client, item.Id, source, directPlay && MpvEngine.IsAvailable ? effectiveUrl : null, start, _model.Network.IsMetered,
                directFallbackHeaders: effectiveHeaders,
                priorityNodes: item.Chapters.Select(c => c.Start).ToList());
            Controller.OnScrubPreview = Preview.Request;
            if (limitation is { } known && (actual == PlaybackEngineKind.Mpv || known.PrefersSystem())) Controller.ShowMessage(known.Message());

            _reporter = new PlaybackReporter(
                client,
                new PlaybackReportState(item.Id, source.Id, stream.PlaySessionId, start, false, stream.ReportPlayMethod, audio, subtitle),
                stream.Method == StreamMethod.Transcode,
                onFailure: (name, reason) => _logger.LogWarning("播放上报 {Event} 失败：{Reason}", name, reason));
        }
        finally
        {
            pendingIsoProxy?.Dispose();
        }
    }

    /// <summary>
    /// 取转码流的媒体列表并裁到 <paramref name="start"/>。取不到或不是点播列表时为 null：照常播放原列表（从头或近处起播不受影响）。
    /// </summary>
    private async Task<TrimmedPlaylist?> TrimmedPlaylistAsync(Uri url, double start)
    {
        try
        {
            var text = await PlaylistHttp.GetStringAsync(url);
            var mediaUrl = url;
            if (HlsPlaylist.FirstVariant(text, url) is { } variant)
            {
                mediaUrl = variant;
                text = await PlaylistHttp.GetStringAsync(variant);
            }
            return HlsPlaylist.Trim(text, mediaUrl, start);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            _logger.LogWarning("转码播放列表读取失败，按原列表播放：{Reason}", error.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// 转码流的定位：目标早于当前列表起点，或远在已缓冲位置之后（服务器还没转码到），都改为从目标位置重新选流。
    /// </summary>
    private bool InterceptSeek(double target)
    {
        if (Stream?.Method != StreamMethod.Transcode || Item is null) return false;
        var engine = Controller.Engine;
        var offset = Controller.Source?.TimeOffset ?? 0;
        if (target >= offset && target <= Math.Max(engine.BufferedTime, engine.CurrentTime) + TranscodeSeekReach) return false;
        _ = RestartAsync(position: Math.Max(0, engine.Duration > 0 ? Math.Min(target, engine.Duration - 1) : target));
        return true;
    }

    /// <summary>在后台线程提前预热 mpv 实例，减少首次起播等待。</summary>
    private void StartMpvWarmupIfNeeded()
    {
        if (_closed || _mpvUnavailable || _mpvWarmupTask is not null || Controller.Engine is not PendingPlaybackEngine) return;
        if (_preferences.EngineMode == PlaybackEngineMode.System) return;
        _mpvWarmupTask = CreateMpvEngineAsync();
    }

    /// <summary>确保当前内核是 <paramref name="kind"/>；mpv 在后台线程创建，失败时回退系统内核。会话已过期或关闭返回 false。</summary>
    private async Task<bool> UseEngineAsync(PlaybackEngineKind kind, int generation)
    {
        if (Controller.Engine is not PendingPlaybackEngine && Controller.Engine.Kind == kind && Controller.Engine.Status.Kind != PlaybackStatusKind.Failed)
        {
            return true;
        }
        if (kind == PlaybackEngineKind.Mpv && !_mpvUnavailable)
        {
            var pending = _mpvWarmupTask;
            _mpvWarmupTask = null;
            var mpv = pending is not null ? await pending : await CreateMpvEngineAsync();
            if (generation != _generation || _closed)
            {
                mpv?.Stop();
                return false;
            }
            if (mpv is not null)
            {
                AttachEngine(mpv);
                return true;
            }
        }
        else
        {
            DiscardMpvWarmup();
        }
        if (generation != _generation || _closed) return false;
        AttachEngine(new MediaPlayerEngine());
        return true;
    }

    private async Task<MpvEngine?> CreateMpvEngineAsync()
    {
        try
        {
            // HDR 输出只在显示器当前已开启 HDR 时打开；否则 mpv 把 HDR 片源色调映射为 SDR。
            var hdrOutput = _preferences.HdrOutput == HdrOutputMode.Auto && _isHdrDisplay?.Invoke() == true;
            var options = new MpvEngineOptions(
                _preferences.DecodeMode == DecodeMode.Hardware, _preferences.SoftwareDecodeThreads, _preferences.Renderer, hdrOutput,
                _preferences.AudioPassthrough);
            return await MpvEngine.CreateAsync(options, _sessionCts.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error) when (error is DllNotFoundException or InvalidOperationException or EntryPointNotFoundException or BadImageFormatException)
        {
            _mpvUnavailable = true;
            _logger.LogError(error, "mpv 内核初始化失败，改用系统内核");
            return null;
        }
    }

    private void DiscardMpvWarmup()
    {
        if (_mpvWarmupTask is not { } task) return;
        _mpvWarmupTask = null;
        _ = StopWarmupAsync(task);

        static async Task StopWarmupAsync(Task<MpvEngine?> pending)
        {
            try
            {
                if (await pending is { } engine) engine.Stop();
            }
            catch (Exception) { }
        }
    }

    private void AttachEngine(IPlaybackEngine engine)
    {
        if (_hookedMpvEngine is not null)
        {
            _hookedMpvEngine.PrematureEof -= OnPrematureEof;
            _hookedMpvEngine = null;
        }
        Controller.ReplaceEngine(engine);
        if (engine is MpvEngine mpv)
        {
            _hookedMpvEngine = mpv;
            mpv.PrematureEof += OnPrematureEof;
        }
    }

    /// <summary>网络流中途提前 EOF 时的自动重连恢复；连续原地失败则报错，避免误判为正常播完。</summary>
    private void OnPrematureEof(double resumePosition)
    {
        if (_closed || IsPreparing) return;
        if (Item is null)
        {
            Error = $"媒体流在 {MediaFormat.Timecode(resumePosition)} 提前中断，请重试";
            return;
        }
        if (_prematureEofRetries >= 3 || (_prematureEofRetries > 0 && Math.Abs(resumePosition - _lastPrematureEofPosition) < 3.0))
        {
            Error = $"媒体流在 {MediaFormat.Timecode(resumePosition)} 提前中断，请点击重试或检查服务器与网络";
            return;
        }
        _prematureEofRetries++;
        _lastPrematureEofPosition = resumePosition;
        _logger.LogWarning("检测到网络流提前 EOF（位置 {Position:0.0}s），尝试第 {Attempt} 次自动重连", resumePosition, _prematureEofRetries);
        if (Stream is { Method: StreamMethod.DirectPlay } currentStream)
        {
            DirectRedirectCache.Invalidate(currentStream.Url, currentStream.HttpHeaders);
        }
        Controller.ShowMessage("媒体流意外中断，正在自动重连…", seconds: 2.5);
        _ = RestartAsync(engine: Controller.Engine.Kind, position: Math.Max(0, resumePosition - 1));
    }

    private async Task LoadSegmentsAsync(MediaItem item, CancellationToken token)
    {
        try
        {
            var segments = await _segmentProvider.SegmentsAsync(item, _client!, token);
            if (!token.IsCancellationRequested && Item?.Id == item.Id) Controller.Segments = segments;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 已切换条目或关闭播放器。
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
        {
            // 片段只是增强功能：取不到时没有「跳过片头」，不影响播放。
            _logger.LogInformation("片段信息不可用：{Reason}", error.Message);
        }
    }

    /// <summary>上一个 / 下一个条目：多段文件为相邻的段，剧集为上一集 / 下一集（按全剧播出顺序）。</summary>
    private async Task LoadNeighboursAsync(MediaItem item, int generation)
    {
        CancelNeighboursLoad();
        PreviousItem = null;
        NextItem = null;
        var partIndex = _partIds.ToList().IndexOf(item.Id);
        if (partIndex >= 0 && _partIds.Count > 1)
        {
            _episodesSeriesId = null;
            Episodes = [];
            var ids = _partIds;
            var client = _client!;
            var partToken = _itemCts?.Token ?? _sessionCts.Token;
            var known = new Dictionary<string, MediaItem>();
            foreach (var part in Parts)
            {
                if (part.ServerId == item.ServerId) known[part.Id] = part;
            }
            known[item.Id] = item;
            using var gate = new SemaphoreSlim(3);
            async Task<MediaItem?> PartAsync(string id)
            {
                if (known.TryGetValue(id, out var existing)) return existing;
                await gate.WaitAsync(partToken);
                try
                {
                    return await client.ItemAsync(id, partToken);
                }
                catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
                {
                    if (!partToken.IsCancellationRequested) _logger.LogInformation("分段信息不可用：{Reason}", error.Message);
                    return null;
                }
                finally { gate.Release(); }
            }
            try
            {
                var loaded = await Task.WhenAll(ids.Select(PartAsync));
                if (partToken.IsCancellationRequested || Item?.Id != item.Id) return;
                Parts = [.. loaded.OfType<MediaItem>()];
                PreviousItem = partIndex > 0 ? loaded[partIndex - 1] : null;
                NextItem = partIndex + 1 < loaded.Length ? loaded[partIndex + 1] : null;
            }
            catch (OperationCanceledException) when (partToken.IsCancellationRequested) { }
            return;
        }
        Parts = [];
        if (item.Kind != MediaItemKind.Episode || item.SeriesId is null)
        {
            _episodesSeriesId = null;
            Episodes = [];
            return;
        }
        // 同剧集内切集直接复用已加载的单集列表，避免长篇番剧每次切集重复全量拉取。
        if (_episodesSeriesId == item.SeriesId && Episodes.Count > 0 && UpdateEpisodeNeighbours(Episodes, item.Id))
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _neighboursCts = cts;
        var token = cts.Token;
        try
        {
            var episodes = await DetailLoader.LoadEpisodesWithFallbackAsync(_client!, item.SeriesId, null, cancellationToken: token);
            if (episodes.Count == 0 && item.SeasonId is not null)
            {
                episodes = await DetailLoader.LoadEpisodesWithFallbackAsync(_client!, item.SeriesId, item.SeasonId, item.ParentIndexNumber, token);
            }
            if (token.IsCancellationRequested || (generation != _generation && Item?.Id != item.Id)) return;
            _episodesSeriesId = item.SeriesId;
            Episodes = episodes;
            UpdateEpisodeNeighbours(episodes, item.Id);
        }
        catch (OperationCanceledException)
        {
            // 切集或关闭会话取消了在途加载。
        }
        catch (Exception error) when (error is ApiException or HttpRequestException)
        {
            _logger.LogInformation("剧集列表不可用，上一集 / 下一集不显示：{Reason}", error.Message);
        }
        finally
        {
            if (ReferenceEquals(_neighboursCts, cts)) _neighboursCts = null;
            cts.Dispose();
        }
    }

    private bool UpdateEpisodeNeighbours(IReadOnlyList<MediaItem> episodes, string itemId)
    {
        var index = -1;
        for (var i = 0; i < episodes.Count; i++)
        {
            if (episodes[i].Id == itemId)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return false;
        PreviousItem = index > 0 ? episodes[index - 1] : null;
        NextItem = index + 1 < episodes.Count ? episodes[index + 1] : null;
        return true;
    }

    private void CancelNeighboursLoad()
    {
        if (_neighboursCts is not { } cts) return;
        _neighboursCts = null;
        cts.Cancel();
    }

    // 播放循环

    private void Tick()
    {
        if (_closed) return;
        var engine = Controller.Engine;
        var status = engine.Status;
        if (status.Kind == PlaybackStatusKind.Failed)
        {
            HandleFailure(status.Error ?? "播放失败");
            return;
        }
        if (status.Kind is PlaybackStatusKind.Idle or PlaybackStatusKind.Loading) return;

        if (status.Kind == PlaybackStatusKind.Playing && _prematureEofRetries > 0 && engine.CurrentTime - _lastPrematureEofPosition >= 60)
        {
            _prematureEofRetries = 0;
        }

        if (_pendingApply)
        {
            _pendingApply = false;
            _ = ApplyTracksAsync();
            _reporter?.Start();
        }
        _reporter?.Tick(engine.CurrentTime, status.Kind == PlaybackStatusKind.Paused);
        // Trakt：开始播放后 start，暂停 / 继续时切换 pause / start，播完 stop。
        if (status.Kind is PlaybackStatusKind.Playing or PlaybackStatusKind.Paused)
        {
            var paused = status.Kind == PlaybackStatusKind.Paused;
            if (_traktPaused != paused)
            {
                _traktPaused = paused;
                TraktReport(paused ? TraktScrobbleAction.Pause : TraktScrobbleAction.Start);
            }
        }
        else if (status.Kind == PlaybackStatusKind.Ended)
        {
            TraktStop();
        }

        var (action, segment) = _autoSkip.Tick(Controller.ActiveSkippableSegment, _preferences.AutoSkipIntro, _preferences.HintBeforeSkip);
        if (action == AutoSkipState.Action.ShowHint) Controller.ShowMessage("即将跳过片头", seconds: AutoSkipState.HintDuration.TotalSeconds);
        else if (action == AutoSkipState.Action.Skip && segment is not null) Controller.Skip(segment);

        PreloadNextIfNeeded(engine.CurrentTime, engine.Duration);

        var ended = status.Kind == PlaybackStatusKind.Ended;
        if (NextItem is { } next)
        {
            if (PlaybackRules.ShouldPresentUpNext(engine.CurrentTime, engine.Duration, ended, Controller.Segments))
            {
                Controller.PresentUpNext(
                    new UpNextInfo(next.Name, next.EpisodeLabel, _model.ImageUrl(next, MediaImageKind.Primary, 320)),
                    _preferences.AutoPlayNext ? PlaybackRules.UpNextCountdown : null);
            }
        }
        else if (ended && !_endHandled)
        {
            // 没有下一集：播完即关闭播放器（关闭时发送 Stopped）。
            _endHandled = true;
            Controller.OnRequestClose?.Invoke();
        }
    }

    /// <summary>
    /// 「预加载下一集」：进度超过偏好里的阈值后请求下一集的播放信息，并预先请求一次码流地址，
    /// 让服务器提前打开文件 / 启动转码；切到下一集时直接使用。多段文件的段之间不预加载。
    /// </summary>
    private void PreloadNextIfNeeded(double position, double duration)
    {
        if (NextItem is not { } next || _partIds.Count > 1 || _preloadTask is not null || _preloaded?.ItemId == next.Id) return;
        if (duration <= 0 || _client is not { } client || _server is not { } server) return;
        var threshold = _preferences.PreloadNextPercent;
        if (threshold <= 0 || position / duration * 100 < threshold) return;

        var mode = _mpvUnavailable ? PlaybackEngineMode.System : _preferences.EngineMode;
        var kind = PlaybackEngineChoice.RequestedEngine(mode);
        var start = PlaybackRules.ResumePosition(next, _preferences.ResumePlayback);
        var capabilities = EffectiveCapabilitiesFor(kind, includeDownscale: false);
        var generation = _generation;
        _preloadTask = PreloadAsync();

        async Task PreloadAsync()
        {
            try
            {
                var stream = await PlaybackResolver.ResolveAsync(
                    next, server, client, capabilities, kind == PlaybackEngineKind.Mpv ? DeviceProfileKind.Mpv : DeviceProfileKind.MediaPlayer,
                    versionPreference: _model.LibraryPreferences.PreferredVersion, startTime: start);
                // 只取开头一小段：HLS 取主播放列表即触发转码；直放文件先走单跳 302 探测（携带 X-Accept-Redirect-UA: 1）
                // 预热服务端 302 缓存与本地 RedirectCache，再向目标地址取前 1 KB 预热连接。
                var warmUrl = stream.Url;
                IReadOnlyDictionary<string, string> warmHeaders = stream.HttpHeaders;
                if (stream.Method == StreamMethod.DirectPlay
                    && await DirectRedirectCache.ProbeDirectRedirectAsync(stream.Url, stream.HttpHeaders) is { } probed)
                {
                    warmUrl = probed.TargetUrl;
                    warmHeaders = probed.Headers;
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, warmUrl);
                foreach (var (headerName, headerValue) in warmHeaders)
                {
                    request.Headers.TryAddWithoutValidation(headerName, headerValue);
                }
                if (stream.Method == StreamMethod.DirectPlay)
                {
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1023);
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                }
                using var response = await PlaylistHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                if (generation != _generation || _closed || NextItem?.Id != next.Id)
                {
                    // 期间已换了条目：这路码流不会被用到。
                    StopEncoding(stream);
                    return;
                }
                _preloaded = (next.Id, kind, start, stream);
            }
            catch (Exception error) when (error is ApiException or PlaybackResolveException or HttpRequestException or TaskCanceledException)
            {
                // 预加载只是提速：失败时下一集照常按需选流。
                _logger.LogInformation("预加载下一集失败：{Reason}", error.GetType().Name);
            }
            finally
            {
                _preloadTask = null;
            }
        }
    }

    /// <summary>丢弃未使用的预加载码流，并通知服务器结束其转码。</summary>
    private void DiscardPreloaded()
    {
        if (_preloaded is not { } preloaded) return;
        _preloaded = null;
        StopEncoding(preloaded.Stream);
    }

    private void StopEncoding(ResolvedStream stream)
    {
        if (stream.Method != StreamMethod.Transcode || stream.PlaySessionId is not { } session || _client is not { } client) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await client.StopActiveEncodingsAsync(session);
            }
            catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
            {
                _logger.LogInformation("结束预加载的转码失败：{Reason}", error.GetType().Name);
            }
        });
    }

    /// <summary>首次失败自动重试一次：mpv 失败改用系统内核，转码流失败重新请求；再失败显示错误卡。</summary>
    private void HandleFailure(string reason)
    {
        if (Error is not null || IsPreparing) return;
        if (_retried || Item is null)
        {
            Error = reason;
            return;
        }
        _retried = true;
        if (Controller.Engine.Kind == PlaybackEngineKind.Mpv)
        {
            Controller.ShowMessage("mpv 播放失败，已改用系统内核");
            _ = RestartAsync(PlaybackEngineKind.System);
        }
        else if (Stream?.Method == StreamMethod.Transcode)
        {
            _ = RestartAsync();
        }
        else
        {
            Error = reason;
        }
    }

    /// <summary>内核就绪后应用字幕样式与起播时选定的字幕（内嵌音轨 / 字幕轨已随 <see cref="PlaybackSource"/> 交给内核）。</summary>
    private async Task ApplyTracksAsync()
    {
        if (Stream is not { } stream) return;
        ApplyDisplayPreferences();
        if (!await ApplySubtitleAsync(SubtitleIndex) && SubtitleIndex is not null) Controller.ShowMessage("字幕加载失败");
    }

    /// <summary>把字幕样式与独立亮度偏好应用到当前内核；偏好变化或换内核后调用。</summary>
    public void ApplyDisplayPreferences()
    {
        // 偏好里的底部距离以 DIP 计（0...200），mpv 的字幕位置以画面高度的百分比计：按 1000 DIP 高的画面折算。
        if (Controller.Engine is ISubtitleRendering renderer) renderer.SetSubtitleStyle(_preferences.SubtitleScale, _preferences.SubtitleBottomOffset / 10);
        if (Controller.Engine is IBrightnessAdjustable adjustable)
        {
            adjustable.SetBrightness(_preferences.IndependentBrightness ? _preferences.PlayerBrightness : 0.5);
        }
    }

    /// <summary>在当前码流上显示字幕（不重新选流）。</summary>
    /// <returns>当前码流上做不到（需要服务器烧录）或加载失败时为 false。</returns>
    private async Task<bool> ApplySubtitleAsync(int? index)
    {
        if (Stream is not { } stream || Item is not { } item) return index is null;
        var engine = Controller.Engine;
        var renderer = engine as ISubtitleRendering;
        Controller.SubtitleTrack = null;
        if (index is null)
        {
            renderer?.SelectEmbeddedSubtitle(null);
            return stream.BurnedSubtitleIndex is null;
        }
        if (stream.MediaSource.SubtitleStreams.FirstOrDefault(candidate => candidate.Index == index) is not { } subtitle) return false;
        if (stream.BurnedSubtitleIndex == index) return true;
        if (renderer is not null)
        {
            // mpv：直放时内嵌轨直接选；外挂轨、转码流（码流里没有字幕轨）或内嵌序号对不上时，加载服务器给的原始字幕文件。
            if (stream.Method == StreamMethod.DirectPlay && subtitle.IsExternal != true && PlaybackRules.EmbeddedOrdinal(stream.MediaSource.SubtitleStreams, subtitle.Index) is { } ordinal
                && renderer.SelectEmbeddedSubtitle(ordinal))
            {
                return true;
            }
            return subtitle.IsTextSubtitle && renderer.LoadExternalSubtitle(
                _client!.SubtitleStreamUrl(item.Id, stream.MediaSource.Id, subtitle.Index, subtitle.Codec), subtitle.DisplayTitle, subtitle.Language);
        }
        if (!subtitle.IsTextSubtitle || stream.BurnedSubtitleIndex is not null) return false;
        try
        {
            var generation = _generation;
            var text = await _client!.SubtitleTextAsync(item.Id, stream.MediaSource.Id, subtitle.Index, subtitle.Codec);
            if (generation != _generation || SubtitleIndex != index) return true;
            var cues = subtitle.Codec?.ToLowerInvariant() is "subrip" or "srt" ? SubtitleFileParser.Parse(text, ".srt") : WebVttParser.Parse(text);
            Controller.SubtitleTrack = new SubtitleTrack(cues);
            return true;
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("字幕加载失败：{Reason}", error.Message);
            return false;
        }
    }

    // 用户操作

    /// <summary>切换音轨：直放时在内核内切换，否则按该音轨重新选流并从当前位置继续。</summary>
    public async Task SelectAudioAsync(int index)
    {
        if (Stream is not { } stream || Item is not { } item || AudioIndex == index) return;
        var language = stream.MediaSource.AudioStreams.FirstOrDefault(candidate => candidate.Index == index)?.Language;
        if (_preferences.RememberAudioTrack) _trackMemory.RememberAudio(language, item);
        AudioIndex = index;
        if (stream.Method == StreamMethod.DirectPlay && PlaybackRules.EmbeddedOrdinal(stream.MediaSource.AudioStreams, index) is { } ordinal
            && Controller.Engine.SelectAudioTrack(ordinal))
        {
            _reporter?.Flush(Controller.Engine.CurrentTime, AudioIndex, SubtitleIndex);
            return;
        }
        await RestartAsync();
    }

    /// <summary>切换字幕（null 关闭）：当前码流上能显示就直接显示，否则（图形字幕需烧录、或要取消烧录）重新选流。</summary>
    public async Task SelectSubtitleAsync(int? index)
    {
        if (Stream is not { } stream || Item is not { } item || SubtitleIndex == index) return;
        if (_preferences.RememberSubtitle)
        {
            var language = index is null
                ? TrackMemory.SubtitleOff
                : stream.MediaSource.SubtitleStreams.FirstOrDefault(candidate => candidate.Index == index)?.Language;
            _trackMemory.RememberSubtitle(language, item);
        }
        SubtitleIndex = index;
        LocalSubtitleName = null;
        if (await ApplySubtitleAsync(index))
        {
            _reporter?.Flush(Controller.Engine.CurrentTime, AudioIndex, SubtitleIndex);
            return;
        }
        await RestartAsync();
    }

    /// <summary>导入本地外挂字幕（SRT / ASS / SSA / VTT）：mpv 直接挂载渲染，系统内核解码后由应用绘制。</summary>
    public async Task<bool> LoadLocalSubtitleAsync(string filePath)
    {
        if (_closed || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        var name = Path.GetFileName(filePath);
        if (Controller.Engine is ISubtitleRendering renderer)
        {
            if (renderer.LoadExternalSubtitle(new Uri(filePath), Path.GetFileNameWithoutExtension(filePath), null))
            {
                SubtitleIndex = null;
                LocalSubtitleName = name;
                Controller.SubtitleTrack = null;
                Controller.ShowMessage($"已加载本地字幕：{name}", seconds: 2);
                return true;
            }
            Controller.ShowMessage("无法加载该字幕文件", seconds: 2.5);
            return false;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(filePath);
            var text = MediaServerClient.DecodeSubtitleText(bytes);
            if (string.IsNullOrEmpty(text))
            {
                Controller.ShowMessage("无法识别字幕文件编码", seconds: 2.5);
                return false;
            }
            var cues = SubtitleFileParser.Parse(text, Path.GetExtension(filePath));
            if (cues.Count == 0)
            {
                Controller.ShowMessage("字幕文件中没有有效时间轴", seconds: 2.5);
                return false;
            }
            SubtitleIndex = null;
            LocalSubtitleName = name;
            Controller.SubtitleTrack = new SubtitleTrack(cues);
            Controller.ShowMessage($"已加载本地字幕：{name}", seconds: 2);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Controller.ShowMessage($"无法读取字幕：{error.Message}", seconds: 2.5);
            return false;
        }
    }

    /// <summary>将拖放到播放器窗口的本地视频文件直接载入当前会话播放。</summary>
    public async Task PlayLocalFileAsync(string filePath)
    {
        if (_closed || !File.Exists(filePath)) return;
        TraktStop();
        var reporter = _reporter;
        _reporter = null;
        if (reporter is not null) _ = reporter.StopAsync(Controller.Engine.CurrentTime);
        Controller.Engine.Pause();
        DisposeIsoProxy();
        Item = null;
        Stream = null;
        CancelNeighboursLoad();
        _episodesSeriesId = null;
        Episodes = [];
        Parts = [];
        PreviousItem = null;
        NextItem = null;
        AudioIndex = null;
        SubtitleIndex = null;
        LocalSubtitleName = null;
        Title = Path.GetFileNameWithoutExtension(filePath);
        Subtitle = "本地文件";
        _request = PlaybackRequest.ForUrl(new Uri(filePath), Title);
        await StartAsync();
    }

    // 在线字幕

    /// <summary>在线搜索字幕（由服务器的字幕插件完成），并记入「字幕搜索记录」。哈希精确匹配的排前面，其余按下载量。</summary>
    /// <param name="language">ISO 639-2 语言代码。</param>
    /// <exception cref="ApiException">搜索失败（403 多为账号没有字幕管理权限）。</exception>
    public async Task<IReadOnlyList<RemoteSubtitle>> SearchRemoteSubtitlesAsync(string language)
    {
        if (_client is not { } client || Item is not { } item) return [];
        _preferences.RememberSubtitleSearch(language);
        var results = await client.SearchRemoteSubtitlesAsync(item.Id, Stream?.MediaSource.Id, language);
        return [.. results.OrderByDescending(result => result.IsHashMatch == true).ThenByDescending(result => result.DownloadCount ?? 0)];
    }

    /// <summary>
    /// 让服务器下载字幕，等它出现在媒体流列表后直接选中（只更新字幕列表，不重新起播）。
    /// 服务器下载后要刷新条目才会列出新字幕：每 1.5 秒重新读取一次播放信息，最多 8 次（约 12 秒）。
    /// </summary>
    /// <returns>新字幕已选中为 true；超时仍未列出或期间换了条目为 false（字幕已保存在服务器上，重新打开播放器即可看到）。</returns>
    /// <exception cref="ApiException">下载或读取播放信息失败。</exception>
    public async Task<bool> DownloadRemoteSubtitleAsync(RemoteSubtitle subtitle)
    {
        if (_client is not { } client || Item is not { } item || Stream is not { } current) return false;
        var known = current.MediaSource.SubtitleStreams.Select(stream => stream.Index).ToHashSet();
        await client.DownloadRemoteSubtitleAsync(item.Id, subtitle.Id);
        var kind = Controller.Engine.Kind;
        var capabilities = EffectiveCapabilitiesFor(kind, includeDownscale: true);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            if (_closed || Item?.Id != item.Id) return false;
            var info = await client.PlaybackInfoAsync(
                item.Id, capabilities, kind == PlaybackEngineKind.Mpv ? DeviceProfileKind.Mpv : DeviceProfileKind.MediaPlayer, current.MediaSource.Id);
            if (info.MediaSources.FirstOrDefault(source => source.Id == current.MediaSource.Id) is not { } source
                || source.SubtitleStreams.FirstOrDefault(stream => !known.Contains(stream.Index)) is not { } added
                || Stream is not { } latest || latest.MediaSource.Id != source.Id)
            {
                continue;
            }
            Stream = latest with { MediaSource = source };
            await SelectSubtitleAsync(added.Index);
            return true;
        }
        return false;
    }

    /// <summary>组合设备实测能力、当前串流画质（分辨率 + 码率）、音频转码模式与 8K→4K 缩放限制。</summary>
    private PlaybackCapabilities EffectiveCapabilitiesFor(PlaybackEngineKind kind, bool includeDownscale)
    {
        int? widthCap = Quality.MaxWidth;
        if (includeDownscale && _downscaled)
        {
            widthCap = widthCap is { } current ? Math.Min(current, PlaybackRules.DownscaleWidth) : PlaybackRules.DownscaleWidth;
        }
        return PlaybackRules.EffectiveCapabilities(
            PlaybackCapabilityProbe.For(kind, _preferences.Renderer),
            _preferences.NativeAudio,
            _preferences.EnableAtmos,
            maxVideoWidth: widthCap,
            maxBitrate: Quality.Bitrate,
            maxVideoHeight: Quality.MaxHeight,
            audioTranscodeMode: AudioTranscodeMode);
    }

    /// <summary>设定「串流画质」，同步保存默认偏好并从当前位置重新选流。</summary>
    public Task SelectQualityAsync(QualityOption quality)
    {
        if (quality == Quality) return Task.CompletedTask;
        Quality = quality;
        _preferences.StreamingQuality = quality.Profile;
        DiscardPreloaded();
        return RestartAsync();
    }

    /// <summary>设定「音频转码模式」，同步保存偏好并从当前位置重新选流。</summary>
    public Task SelectAudioTranscodeModeAsync(AudioTranscodeMode mode)
    {
        if (mode == AudioTranscodeMode) return Task.CompletedTask;
        AudioTranscodeMode = mode;
        _preferences.AudioTranscodeMode = mode;
        DiscardPreloaded();
        return RestartAsync();
    }

    /// <summary>错误卡「服务器转码为 4K」：本机解码器打不开的超高分辨率片源。</summary>
    public Task RetryDownscaledAsync()
    {
        _downscaled = true;
        return RestartAsync();
    }

    /// <summary>从当前位置重新选流（重试、切换内核、切换画质等）。失败不抛出，原因写入 <see cref="Error"/>。</summary>
    /// <param name="engine">指定内核；null 按偏好。</param>
    /// <param name="position">从哪里继续（影片位置，秒）；null 为当前位置。</param>
    public async Task RestartAsync(PlaybackEngineKind? engine = null, double? position = null)
    {
        if (Item is not { } item || _closed) return;
        if (Stream is { Method: StreamMethod.DirectPlay } currentStream)
        {
            DirectRedirectCache.Invalidate(currentStream.Url, currentStream.HttpHeaders);
        }
        var generation = ++_generation;
        if (Error is not null) _prematureEofRetries = 0;
        position ??= Controller.Engine.CurrentTime;
        IsPreparing = true;
        Error = null;
        try
        {
            await ResolveAndLoadAsync(item, position.Value, resetMetadata: false, generation, engine);
        }
        catch (OperationCanceledException) when (_closed || generation != _generation)
        {
            // 窗口关闭中断了重试，无需展示错误。
        }
        catch (Exception error) when (error is ApiException or PlaybackResolveException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            if (generation == _generation) Error = error.Message;
        }
        finally
        {
            if (generation == _generation) IsPreparing = false;
        }
    }

    public Task PlayNextAsync() => NextItem is { } next ? SwitchToAsync(next) : Task.CompletedTask;

    public Task PlayPreviousAsync() => PreviousItem is { } previous ? SwitchToAsync(previous) : Task.CompletedTask;

    /// <summary>在同一窗口内换成另一个条目：结束当前条目的上报，按新条目重新起播。</summary>
    public async Task SwitchToAsync(MediaItem item, PlaybackOptions? options = null)
    {
        if (_closed) return;
        TraktStop();
        var reporter = _reporter;
        _reporter = null;
        if (reporter is not null) _ = reporter.StopAsync(Controller.Engine.CurrentTime);
        Controller.Engine.Pause();
        DisposeIsoProxy();
        _request = PlaybackRequest.ForItem(item, options);
        _tracksChosen = false;
        _retried = false;
        _downscaled = false;
        _pendingApply = false;
        _autoSkip.Reset();
        Stream = null;
        await StartAsync();
    }

    private void TraktReport(TraktScrobbleAction action)
    {
        if (Item is { } item) _model.Trakt.Scrobble(action, item, Controller.Engine.CurrentTime, Controller.Engine.Duration);
    }

    /// <summary>当前条目 start 过才发 stop，避免重复。</summary>
    private void TraktStop()
    {
        if (_traktPaused is null) return;
        TraktReport(TraktScrobbleAction.Stop);
        _traktPaused = null;
    }

    /// <summary>生成默认截图文件名，供自动保存或另存为对话框使用。</summary>
    public string DefaultScreenshotFileName()
    {
        var extension = _preferences.ScreenshotFormat == ScreenshotFormat.Png ? "png" : "jpg";
        var name = string.Concat(Title.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        return $"{name} {DateTime.Now:yyyyMMdd-HHmmss}.{extension}";
    }

    /// <summary>截图保存到「图片\Vela」或调用方指定的路径。</summary>
    /// <returns>保存的文件路径；内核无法提供画面或写入失败时为 null。</returns>
    public async Task<string?> CaptureScreenshotAsync(string? targetPath = null)
    {
        try
        {
            string path;
            if (!string.IsNullOrWhiteSpace(targetPath))
            {
                path = targetPath;
            }
            else
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Vela");
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, DefaultScreenshotFileName());
            }
            return await Controller.Engine.CaptureFrameAsync(path, _preferences.ScreenshotQuality) ? path : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("截图保存失败：{Reason}", error.Message);
            return null;
        }
    }

    /// <summary>结束会话：发送 Stopped（最多等待 <see cref="StopReportTimeout"/>）并释放内核。可重复调用。</summary>
    public async Task CloseAsync()
    {
        if (_closed) return;
        _closed = true;
        _generation++;
        _itemCts?.Cancel();
        _itemCts?.Dispose();
        _itemCts = null;
        try { _sessionCts.Cancel(); }
        catch (ObjectDisposedException) { }
        _sessionCts.Dispose();
        DiscardMpvWarmup();
        if (_hookedMpvEngine is not null)
        {
            _hookedMpvEngine.PrematureEof -= OnPrematureEof;
            _hookedMpvEngine = null;
        }
        CancelNeighboursLoad();
        _ticker.Stop();
        var position = Controller.Engine.CurrentTime;
        TraktStop();
        try { Controller.Shutdown(); }
        finally
        {
            Preview.Dispose();
            DisposeIsoProxy();
            DiscardPreloaded();
        }
        if (_reporter is { } reporter)
        {
            _reporter = null;
            await Task.WhenAny(reporter.StopAsync(position), Task.Delay(StopReportTimeout));
        }
    }

    private static bool IsIsoUrl(Uri url) =>
        Uri.UnescapeDataString(url.AbsolutePath).EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

    private void ReplaceIsoProxy(IsoHttpProxy? next)
    {
        var previous = _isoProxy;
        _isoProxy = next;
        _isoResolvedDuration = next?.DurationSeconds;
        if (!ReferenceEquals(previous, next)) previous?.Dispose();
    }

    private void DisposeIsoProxy() => ReplaceIsoProxy(null);

    /// <summary>起播初始化前的轻量占位内核：立即呈现窗口与加载态，待后台线程建好真实内核后无缝替换。</summary>
    private sealed class PendingPlaybackEngine(PlaybackEngineKind kind) : ObservableObject, IPlaybackEngine
    {
        public PlaybackEngineKind Kind { get; } = kind;
        public PlaybackStatus Status { get; private set => SetProperty(ref field, value); } = PlaybackStatusKind.Loading;
        public double CurrentTime => 0;
        public double Duration => 0;
        public double BufferedTime => 0;
        public double Rate { get; private set => SetProperty(ref field, value); } = 1;
        public double? NetworkThroughput => null;
        public bool IsMuted { get; private set => SetProperty(ref field, value); }
        public double Volume { get; private set => SetProperty(ref field, value); } = 1;
        public (int Width, int Height) VideoSize => (0, 0);
        public double PreciseCurrentTime => 0;
        public FrameworkElement Surface { get; } = new Border();
        public bool PreciseSeeking { get; set; }

        public double? CurrentFrameRate() => null;
        public IReadOnlyList<(string Name, string Value)> Diagnostics() => [];
        public void Load(PlaybackSource source) => Status = PlaybackStatusKind.Loading;
        public void Play() { }
        public void Pause() { }
        public void Seek(double seconds) { }
        public void SetRate(double rate) => Rate = rate;
        public void SetMuted(bool muted) => IsMuted = muted;
        public void SetVolume(double volume) => Volume = Math.Clamp(volume, 0, 1);
        public void SetTransform(VideoTransform transform) { }
        public bool SelectAudioTrack(int ordinal) => false;
        public Task<bool> CaptureFrameAsync(string path, double jpegQuality) => Task.FromResult(false);
        public void Stop() => Status = PlaybackStatus.Idle;
    }
}
