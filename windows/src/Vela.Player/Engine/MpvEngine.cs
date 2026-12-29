using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;

namespace Vela.Player;

/// <summary>mpv 内核的可调选项，来自播放偏好。</summary>
/// <param name="HardwareDecoding">硬解（D3D11VA，失败时 mpv 自动回退软解）；false 为始终软解。</param>
/// <param name="SoftwareDecodeThreads">软解线程数；0 为自动。</param>
/// <param name="Renderer">视频渲染器。</param>
/// <param name="HdrOutput">让交换链输出 HDR（显示器已开启 HDR 时由调用方传 true）；只在高质量渲染器下有效。</param>
/// <param name="AudioPassthrough">杜比 / DTS 音频原样直通给接收器。</param>
public sealed record MpvEngineOptions(
    bool HardwareDecoding = true, int SoftwareDecodeThreads = 0, MpvRenderer Renderer = MpvRenderer.HighQuality, bool HdrOutput = false,
    bool AudioPassthrough = false);

/// <summary>
/// libmpv 内核：直放原文件（MKV 等任意容器）、自己渲染内嵌 / 外挂字幕、D3D11 composition 输出到 <see cref="SwapChainPanel"/>。
/// 生命周期：构造即创建 mpv 实例与画面面板；<see cref="Stop"/> 解绑交换链并销毁实例，之后不可再用。
/// 只能在创建它的 UI 线程访问（mpv 调用均为同步的短调用，状态靠 250 ms 定时器轮询）。
/// </summary>
public sealed class MpvEngine : ObservableObject, ISubtitleRendering, IVideoDecodeDiagnosing, IBrightnessAdjustable, IVrFlattening
{
    /// <summary>常规状态轮询间隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    /// <summary>跳转与预缓冲期间的快轮询间隔，确保跑道蓄满后第一时间零延迟恢复。</summary>
    private static readonly TimeSpan FastPollInterval = TimeSpan.FromMilliseconds(80);
    /// <summary>窗口连续缩放时的防抖间隔：拖动期间只靠 DWM 矩阵瞬时缩放，停稳 90 ms 后再一次性重建 D3D11 缓冲区。</summary>
    private static readonly TimeSpan ResizeDebounceInterval = TimeSpan.FromMilliseconds(90);
    /// <summary>提交新尺寸后复核交换链真实缓冲区尺寸的短间隔，确保 mpv VO 线程完成 ResizeBuffers 后第一时间切回 1:1 清晰矩阵。</summary>
    private static readonly TimeSpan TransformSyncInterval = TimeSpan.FromMilliseconds(35);
    /// <summary>起播后多久仍没有视频输出才判定「有声无画」（秒，经验值：硬解回退软解通常在 1 秒内完成）。</summary>
    private const double DecodeIssueGrace = 3;

    private readonly MpvSession _session;
    private readonly MpvEngineOptions _options;
    private readonly WeakNetworkBufferPolicy _bufferPolicy = new();
    private readonly SwapChainPanel _panel = new();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    private readonly DispatcherQueueTimer _resizeTimer;
    private readonly DispatcherQueueTimer _transformSyncTimer;
    /// <summary>当前绑定到面板的交换链（mpv 借用指针）；0 为未绑定。VO 重建后指针会变，轮询时重新绑定。</summary>
    private nint _attachedSwapChain;
    /// <summary>最近一次已提交给 mpv 的合成缓冲区物理像素尺寸（与 MpvSession 初始 640×360 一致）。</summary>
    private int _committedWidth = 640;
    private int _committedHeight = 360;
    /// <summary>是否已完成首次有效尺寸提交；首次布局直接同步提交，避免起播首帧糊在 640×360。</summary>
    private bool _hasInitialResize;
    /// <summary>最近一次成功应用到交换链的 DWM 矩阵缩放系数，用于去重避免冗余 COM 调用。</summary>
    private (nint SwapChain, float ScaleX, float ScaleY) _lastAppliedTransform;
    /// <summary>提交新尺寸后等待 mpv VO 完成缓冲区重建的剩余复核次数。</summary>
    private int _transformSyncRetries;
    /// <summary>最近一次应用给 mpv 的画面变换，用于按需增量下发。</summary>
    private VideoTransform? _appliedVideoTransform;
    /// <summary>最近一次构建 VR 着色器时的画面宽高比，尺寸微调且比例不变时不重复编译着色器。</summary>
    private double _lastVrAspect;
    /// <summary>已发出 loadfile 且尚未收到「文件已加载」。</summary>
    private bool _loading;
    /// <summary>当前文件已加载（可读取时长、轨道）。</summary>
    private bool _loaded;
    private string? _failure;
    private bool _stopped;
    /// <summary>当前媒体使用的临时播放列表文件；没有时为 null。</summary>
    private string? _playlistFile;
    private readonly List<string> _stalePlaylistFiles = [];
    /// <summary>当前媒体时间轴 0 点对应的影片位置（秒），见 <see cref="PlaybackSource.TimeOffset"/>。</summary>
    private double _offset;
    /// <summary>当前片源是否为网络流；仅网络流启用弱网防锯齿蓄水与跳转预缓冲策略。</summary>
    private bool _isNetworkStream;
    /// <summary>片源预期总时长（秒，来自服务端元数据）；用于识别网络流提前 EOF。</summary>
    private double _expectedDuration;
    /// <summary>当前片源是否已发出提前 EOF 中断通知，避免每轮轮询重复触发重连。</summary>
    private bool _prematureEofNotified;
    /// <summary>保留事件委托引用，以便 <see cref="Stop"/> 时完整解绑防止内存滞留。</summary>
    private readonly SizeChangedEventHandler _onPanelSizeChanged;
    private readonly Windows.Foundation.TypedEventHandler<SwapChainPanel, object> _onPanelScaleChanged;

    /// <summary>网络流在远未到达片尾时提前遇到 EOF（如服务端转码中止或连接断流）时在 UI 线程触发，参数为当前播放位置（秒）。</summary>
    public event Action<double>? PrematureEof;
    /// <summary>用户当前的播放意图（Play 为 true，Pause 为 false），与跳转预缓冲内部暂停隔离。</summary>
    private bool _wantsPlay = true;
    /// <summary>是否由跳转预缓冲门控临时暂停了 mpv；蓄够安全跑道后自动恢复。</summary>
    private bool _internalPrebufferPause;
    /// <summary>是否已顺利进入过播放态（区分起播缓冲与中途卡顿）。</summary>
    private bool _hasPlayedOnce;
    /// <summary>最近一次手动定位的时间戳；定位后 3 秒内的缓冲不计为弱网中途卡顿。</summary>
    private DateTime _lastUserSeekAt;
    /// <summary>本次跳转预缓冲的开始时间与目标跑道时长（秒）。</summary>
    private DateTime _seekPrebufferStartedAt;
    private double _seekPrebufferTargetSeconds = 2.0;
    private double _seekTarget;
    /// <summary>慢变属性（分辨率 / 时长 / 轨道）降频轮询计数，仅作观测前兜底。</summary>
    private int _pollCounter;
    /// <summary>上一轮是否处于 <c>paused-for-cache</c>，用于捕获缓冲停顿上升沿。</summary>
    private bool _wasCachePaused;
    /// <summary>交换链是否待复核（首帧、VO 重建或尺寸变化时置 true，稳态播放跳过高频 COM 查询）。</summary>
    private bool _swapChainDirty = true;

    // mpv_observe_property 事件驱动状态缓存：消除 Poll() 期间每帧 10+ 次同步 mpv_get_property 核心锁争用。
    private const ulong ObsTimePos = 1;
    private const ulong ObsDuration = 2;
    private const ulong ObsCacheTime = 3;
    private const ulong ObsCacheDuration = 4;
    private const ulong ObsCacheSpeed = 5;
    private const ulong ObsSeeking = 6;
    private const ulong ObsEofReached = 7;
    private const ulong ObsPause = 8;
    private const ulong ObsPausedForCache = 9;
    private const ulong ObsSpeed = 10;
    private const ulong ObsMute = 11;
    private const ulong ObsDWidth = 12;
    private const ulong ObsDHeight = 13;
    private const ulong ObsSid = 14;
    private const ulong ObsSubVisibility = 15;
    private const ulong ObsVoConfigured = 16;
    private const ulong ObsVideoTrackId = 17;
    private const ulong ObsFileCacheBytes = 18;
    private long _diskBudgetBytes;
    private double? _fileCacheBytes;

    private double? _obsTimePos;
    private double? _obsDuration;
    private double? _obsCacheEnd;
    private double _obsCacheDur;
    private double? _obsCacheSpeed;
    private bool _obsSeeking;
    private bool _obsEof;
    private bool _obsPaused;
    private bool _obsCachePaused;
    private double? _obsSpeed;
    private bool? _obsMute;
    private int _obsDWidth;
    private int _obsDHeight;
    private string? _obsSid;
    private bool? _obsSubVis;
    private bool? _obsVoConfigured;
    private bool _obsHasVideoTrack;

    /// <summary>应用目录下是否带有 libmpv；缺失时调用方改用系统内核并提示。</summary>
    public static bool IsAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));

    /// <exception cref="DllNotFoundException">应用目录缺少 libmpv。</exception>
    /// <exception cref="InvalidOperationException">mpv 初始化失败。</exception>
    public MpvEngine(MpvEngineOptions? options = null)
        : this(CreateInitial(options))
    {
    }

    private MpvEngine((MpvEngineOptions Options, MpvSession Session, string? Fallback) init)
        : this(init.Options, init.Session, init.Fallback)
    {
    }

    private static (MpvEngineOptions Options, MpvSession Session, string? Fallback) CreateInitial(MpvEngineOptions? options)
    {
        var resolved = options ?? new MpvEngineOptions();
        var session = CreateSession(resolved, out var fallback);
        return (resolved, session, fallback);
    }

    /// <summary>
    /// 在后台线程初始化原生 libmpv 会话并在调用方（UI）线程组装 <see cref="MpvEngine"/>，
    /// 避免点击播放时 <c>mpv_initialize</c> 阻塞主窗口与播放器窗口首帧呈现。
    /// </summary>
    public static async Task<MpvEngine> CreateAsync(MpvEngineOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new MpvEngineOptions();
        var (session, fallback) = await Task.Run(() =>
        {
            var created = CreateSession(options, out var reason);
            return (created, reason);
        });
        if (cancellationToken.IsCancellationRequested)
        {
            session.DisposeInBackground();
            throw new OperationCanceledException(cancellationToken);
        }
        return new MpvEngine(options, session, fallback);
    }

    private MpvEngine(MpvEngineOptions options, MpvSession session, string? fallback)
    {
        _options = options;
        _session = session;
        RendererFallback = fallback;
        if (options.AudioPassthrough) _session.TrySetProperty("audio-spdif", "ac3,eac3,dts,dts-hd,truehd");
        _session.TrySetProperty("hwdec", options.HardwareDecoding ? "d3d11va,auto-safe" : "no");
        if (options.HardwareDecoding) _session.TrySetProperty("hwdec-codecs", PlaybackCapabilityProbe.GpuHwdecCodecs);
        if (options.SoftwareDecodeThreads > 0) _session.TrySetProperty("vd-lavc-threads", Text(options.SoftwareDecodeThreads));
        _session.TrySetProperty("sub-scale", "1");

        // 通过 mpv_observe_property 订阅核心播放状态，将高频同步锁查询转为纯内存事件消费。
        _session.ObserveProperty(ObsTimePos, "time-pos", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsDuration, "duration", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsCacheTime, "demuxer-cache-time", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsCacheDuration, "demuxer-cache-duration", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsCacheSpeed, "cache-speed", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsSeeking, "seeking", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsEofReached, "eof-reached", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsPause, "pause", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsPausedForCache, "paused-for-cache", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsSpeed, "speed", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsMute, "mute", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsDWidth, "dwidth", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsDHeight, "dheight", MpvEvent.FormatDouble);
        _session.ObserveProperty(ObsSid, "sid", MpvEvent.FormatString);
        _session.ObserveProperty(ObsSubVisibility, "sub-visibility", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsVoConfigured, "vo-configured", MpvEvent.FormatFlag);
        _session.ObserveProperty(ObsVideoTrackId, "current-tracks/video/id", MpvEvent.FormatString);

        if (_session.CanCacheOnDisk)
            _session.ObserveProperty(ObsFileCacheBytes, "demuxer-cache-state/file-cache-bytes", MpvEvent.FormatInt64);

        _resizeTimer = _dispatcher.CreateTimer();
        _resizeTimer.Interval = ResizeDebounceInterval;
        _resizeTimer.IsRepeating = false;
        _resizeTimer.Tick += (_, _) => CommitResize();

        _transformSyncTimer = _dispatcher.CreateTimer();
        _transformSyncTimer.Interval = TransformSyncInterval;
        _transformSyncTimer.IsRepeating = true;
        _transformSyncTimer.Tick += (_, _) =>
        {
            if (_stopped || _attachedSwapChain == 0)
            {
                _transformSyncTimer.Stop();
                return;
            }
            var matched = ApplySwapChainTransform();
            if (matched || --_transformSyncRetries <= 0) _transformSyncTimer.Stop();
        };

        _onPanelSizeChanged = (_, _) => OnSurfaceSizeChanged();
        _onPanelScaleChanged = (_, _) => _dispatcher.TryEnqueue(() =>
        {
            if (_stopped) return;
            OnSurfaceSizeChanged();
        });
        _panel.SizeChanged += _onPanelSizeChanged;
        // 该事件可能在合成线程触发，回到 UI 线程再访问 mpv。
        _panel.CompositionScaleChanged += _onPanelScaleChanged;
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = PollInterval;
        _timer.Tick += (_, _) => Poll();
    }

    public PlaybackEngineKind Kind => PlaybackEngineKind.Mpv;
    public FrameworkElement Surface => _panel;
    public bool PreciseSeeking { get; set; }
    public bool PrebufferSeeking { get; set; }

    public PlaybackStatus Status { get; private set => SetProperty(ref field, value); } = PlaybackStatus.Idle;
    public double CurrentTime { get; private set => SetProperty(ref field, value); }
    public double Duration { get; private set => SetProperty(ref field, value); }
    public double BufferedTime { get; private set => SetProperty(ref field, value); }
    public double Rate { get; private set => SetProperty(ref field, value); } = 1;
    public double? NetworkThroughput { get; private set => SetProperty(ref field, value); }
    public bool IsMuted { get; private set => SetProperty(ref field, value); }
    public double Volume { get; private set => SetProperty(ref field, value); } = 1;
    public (int Width, int Height) VideoSize { get; private set => SetProperty(ref field, value); }
    public string? VideoDecodeIssue { get; private set => SetProperty(ref field, value); }
    public bool HasSubtitle { get; private set => SetProperty(ref field, value); }
    public double? PendingSeekPosition { get; private set => SetProperty(ref field, value); }
    public bool IsPrebufferingSeek { get; private set => SetProperty(ref field, value); }
    public double SeekPrebufferProgress { get; private set => SetProperty(ref field, value); }

    public double PreciseCurrentTime => _stopped ? CurrentTime : PendingSeekPosition ?? (_session.GetDouble("time-pos") + _offset ?? CurrentTime);

    public double SubtitleDelay
    {
        // 字幕文件按影片位置计时，媒体时间轴有偏移时要让字幕提前同样的量；对外只暴露用户设定的部分。
        get => _stopped ? 0 : (_session.GetDouble("sub-delay") ?? -_offset) + _offset;
        set
        {
            if (_stopped) return;
            var target = value - _offset;
            if (!_session.TrySetPropertyDoubleAsync("sub-delay", target))
                _session.TrySetProperty("sub-delay", Text(target));
        }
    }

    /// <summary>mpv 以六位小数给出的浮点属性（亮度、峰值）去掉多余的零：10 以上取整，其余保留至多四位小数。其他文字原样返回。</summary>
    private static string? Tidy(string? text) =>
        text is not null && text.Contains('.') && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value >= 10 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.####", CultureInfo.InvariantCulture)
            : text;

    /// <summary>高质量渲染器初始化失败、已退回兼容渲染器的原因；没有退回时为 null。</summary>
    public string? RendererFallback { get; }

    /// <summary>
    /// 按选项创建会话。高质量渲染器写成 <c>gpu-next,gpu</c>：视频输出在加载第一个文件时才创建，gpu-next 不可用（显卡 / 驱动不支持）时
    /// mpv 按顺序退回 gpu，实际使用的渲染器见诊断里的「渲染器」。会话本身创建失败时同样退回默认会话并记下原因。
    /// HDR 输出：<c>target-colorspace-hint</c> 让交换链按片源标记 HDR，系统 HDR 关闭时不传，由 mpv 色调映射到 SDR。
    /// </summary>
    private static MpvSession CreateSession(MpvEngineOptions options, out string? fallback)
    {
        fallback = null;
        var hwdecCodecs = options.HardwareDecoding ? PlaybackCapabilityProbe.GpuHwdecCodecs : null;
        if (options.Renderer == MpvRenderer.Compatible) return new MpvSession(hwdecCodecs: hwdecCodecs);
        var rendering = new Dictionary<string, string>
        {
            ["vo"] = "gpu-next,gpu",
            // 动态色调映射按需启用（auto）：有静/动态元数据时跳过逐帧直方图计算着色器，大幅释放 4K 60fps / HDR GPU 算力。
            ["hdr-compute-peak"] = "auto",
            ["target-colorspace-hint"] = options.HdrOutput ? "yes" : "no"
        };
        try
        {
            return new MpvSession(rendering, hwdecCodecs: hwdecCodecs);
        }
        catch (InvalidOperationException error)
        {
            fallback = error.Message;
            return new MpvSession(hwdecCodecs: hwdecCodecs);
        }
    }

    public double? CurrentFrameRate() =>
        _stopped ? null : _session.GetDouble("estimated-vf-fps") ?? _session.GetDouble("container-fps");

    public IReadOnlyList<(string Name, string Value)> Diagnostics()
    {
        if (_stopped) return [];
        (string Name, string Property)[] items =
        [
            ("mpv", "mpv-version"), ("视频解码器", "video-codec"), ("硬件解码", "hwdec-current"), ("像素格式", "video-params/pixelformat"),
            ("片源色域", "video-params/primaries"), ("片源传递函数", "video-params/gamma"),
            ("输出色域", "video-target-params/primaries"), ("输出传递函数", "video-target-params/gamma"),
            ("音轨", "current-tracks/audio/lang"), ("字幕轨", "current-tracks/sub/lang"), ("字幕格式", "current-tracks/sub/codec"),
            ("音频解码器", "audio-codec-name"), ("音频输出格式", "audio-out-params/format"), ("音频输出声道", "audio-out-params/channels"),
            ("已预缓冲 (秒)", "demuxer-cache-duration"),
            ("丢帧（解码）", "decoder-frame-drop-count"), ("丢帧（输出）", "frame-drop-count"),
            // HDR 静态元数据（片源未标记时不显示）与输出峰值。
            ("渲染器", "current-vo"), ("HDR 最大亮度 (nit)", "video-params/max-luma"), ("HDR 最小亮度 (nit)", "video-params/min-luma"),
            ("MaxCLL (nit)", "video-params/max-cll"), ("MaxFALL (nit)", "video-params/max-fall"), ("输出峰值", "video-target-params/sig-peak")
        ];
        var lines = items
            .Select(item => (item.Name, Value: Tidy(_session.TryGetText(item.Property))))
            .Where(item => !string.IsNullOrEmpty(item.Value) && item.Value != "0")
            .ToList();
        if (_options.HardwareDecoding)
        {
            var hwCurrent = _session.TryGetText("hwdec-current");
            lines.Add(("解码管线", hwCurrent is { Length: > 0 } and not "no"
                ? $"零拷贝硬解 ({hwCurrent}) · 异步解码队列"
                : "多线程软解 · 异步解码队列"));
        }
        if (_isNetworkStream)
        {
            if (_fileCacheBytes is { } bytes)
                lines.Add(("临时磁盘缓存", $"{bytes / (1024 * 1024):0} MiB" + (_diskBudgetBytes == 0 ? "（已停止写入）" : "")));
            lines.Add(("缓冲恢复门槛", _bufferPolicy.IsElevated
                ? $"{_bufferPolicy.CurrentRebufferSeconds:0.#} 秒（弱网蓄水 · 近 3 分钟卡顿 {_bufferPolicy.RecentStallCount} 次）"
                : $"{_bufferPolicy.CurrentRebufferSeconds:0.#} 秒（标准）"));
            if (IsPrebufferingSeek) lines.Add(("跳转预缓冲", $"蓄水中 ({SeekPrebufferProgress * 100:0}%)"));
        }
        if (RendererFallback is { } reason) lines.Add(("渲染器回退", reason));
        return lines!;
    }

    public void Load(PlaybackSource source)
    {
        if (_stopped) return;
        _loading = true;
        _loaded = false;
        _failure = null;
        _offset = source.TimeOffset;
        _isNetworkStream = !source.Url.IsFile;
        _expectedDuration = source.ExpectedDuration;
        _prematureEofNotified = false;
        _wantsPlay = true;
        _internalPrebufferPause = false;
        _hasPlayedOnce = false;
        _wasCachePaused = false;
        _pollCounter = 0;
        _swapChainDirty = true;
        _obsTimePos = null;
        _obsDuration = null;
        _obsCacheEnd = null;
        _obsCacheDur = 0;
        _obsCacheSpeed = null;
        _fileCacheBytes = null;
        _diskBudgetBytes = 0;
        _obsSeeking = false;
        _obsEof = false;
        _obsPaused = false;
        _obsCachePaused = false;
        _obsDWidth = 0;
        _obsDHeight = 0;
        _obsVoConfigured = null;
        _obsHasVideoTrack = false;
        PendingSeekPosition = null;
        IsPrebufferingSeek = false;
        SeekPrebufferProgress = 0;
        _timer.Interval = PollInterval;
        VideoDecodeIssue = null;
        CurrentTime = source.StartTime;
        Duration = 0;
        BufferedTime = 0;
        try
        {
            // 起播位置与请求头是按文件生效的选项，须在 loadfile 之前设置。
            var start = source.StartTime - _offset;
            _session.SetProperty("start", start > 0 ? "+" + Text(start) : "none");
            _session.TrySetProperty("sub-delay", Text(-_offset));
            // User-Agent 优先走 mpv 专用 user-agent 属性，其余头走 http-header-fields，避免部分 CDN 收到重复 UA 或默认 lavf UA。
            var userAgent = source.HttpHeaders
                .FirstOrDefault(header => header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)).Value;
            _session.TrySetProperty("user-agent", userAgent ?? "");
            var extraHeaders = source.HttpHeaders
                .Where(header => !header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                .Select(header => $"{header.Key}: {header.Value}");
            _session.SetProperty("http-header-fields", string.Join(',', extraHeaders));
            if (source.Url.IsFile)
            {
                // 本地文件零等待起播，保留充裕前后向缓存保障快进快退瞬时响应。
                _session.TrySetProperty("cache", "yes");
                if (_session.CanCacheOnDisk) _session.TrySetProperty("cache-on-disk", "no");
                _session.TrySetProperty("cache-pause-initial", "no");
                _session.TrySetProperty("cache-secs", "60");
                _session.TrySetProperty("demuxer-readahead-secs", "60");
                _session.TrySetProperty("demuxer-max-bytes", "256MiB");
                _session.TrySetProperty("demuxer-max-back-bytes", "128MiB");
                _session.TrySetProperty("stream-lavf-o", "");
            }
            else
            {
                // 网络流启用充裕的可跳转前向/后向缓存与完整 HTTP 重连策略；
                // 不开启 multiple_requests=1，避免反代/媒体服务器/302 直链空闲断连后返回静默提前 EOF。
                var (ahead, maxMiB, backMiB, diskMiB) = ComputeNetworkCacheBudget(source, _session.DiskCacheDirectory);
                if (_session.CanCacheOnDisk && _session.TrySetProperty("cache-on-disk", diskMiB > 0 ? "yes" : "no"))
                    _diskBudgetBytes = diskMiB * 1024L * 1024L;
                _bufferPolicy.Reset(baseRebufferSeconds: 1.5, maxBufferSeconds: ahead, bitrate: source.Bitrate, maxBufferBytes: (long)maxMiB * 1024 * 1024, isVr: source.VrLayout is not null);
                _session.TrySetProperty("cache", "yes");
                _session.TrySetProperty("demuxer-seekable-cache", "yes");
                _session.TrySetProperty("cache-pause-initial", "yes");
                _session.TrySetProperty("cache-pause-wait", Text(_bufferPolicy.CurrentRebufferSeconds));
                _session.TrySetProperty("cache-secs", Text(ahead));
                _session.TrySetProperty("demuxer-readahead-secs", Text(ahead));
                _session.TrySetProperty("demuxer-max-bytes", $"{maxMiB}MiB");
                _session.TrySetProperty("demuxer-max-back-bytes", $"{backMiB}MiB");
                _session.TrySetProperty("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_on_http_error=4xx,5xx,reconnect_delay_max=8");
            }
            // 低端设备、大码率蓝光、VR 片源与高倍速切入轻量渲染与快速软解兜底，释放 GPU/CPU 算力防掉帧。
            var isWeakCpu = PlaybackCapabilityProbe.CpuTier == CpuDecodeTier.Weak;
            var isHeavyBluRay = (source.Bitrate ?? 0) >= 40_000_000;
            var fastRender = isWeakCpu || source.VrLayout is not null || Rate > 1.5
                || (isHeavyBluRay && PlaybackCapabilityProbe.CpuTier != CpuDecodeTier.Strong);
            if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
            {
                _session.TrySetProperty("hdr-compute-peak", fastRender ? "no" : "auto");
            }
            _session.TrySetProperty("dscale", fastRender ? "bilinear" : "mitchell");
            _session.TrySetProperty("vd-lavc-fast", (isWeakCpu || !_options.HardwareDecoding || isHeavyBluRay || Rate >= 1.5) ? "yes" : "no");
            _session.TrySetProperty("vd-lavc-skiploopfilter", (Rate >= 2.0 || (isWeakCpu && !_options.HardwareDecoding)) ? "nonkey" : "default");
            // 确保换片 / 预选静音时保留用户的静音与音量状态。
            _session.TrySetProperty("mute", IsMuted ? "yes" : "no");
            _session.TrySetProperty("volume", Text(Volume * 100));
            // 轨道选择也按文件生效：不指定时 mpv 会按文件里的默认标记自动开启字幕，与界面状态不一致。
            _session.SetProperty("aid", source.AudioOrdinal is { } audio ? Text(audio + 1) : "auto");
            _session.SetProperty("sid", source.SubtitleOrdinal is { } subtitle ? Text(subtitle + 1) : source.UsesDefaultSubtitle ? "auto" : "no");
            _session.SetProperty("pause", "no");
            DeletePlaylistFile();
            var location = source.Url.IsFile ? source.Url.LocalPath : source.Url.AbsoluteUri;
            if (source.HlsPlaylist is { } playlist)
            {
                // FFmpeg 只按 .m3u8 扩展名识别 HLS，所以落成临时文件；本地列表引用网络分片还须放开协议白名单。
                location = _playlistFile = WritePlaylistFile(playlist);
                _session.SetProperty("demuxer-lavf-o", "protocol_whitelist=[file,crypto,data,http,https,tcp,tls]");
            }
            else if (source.Url.IsFile && location.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                // 离线下载的本地 HLS 列表引用同目录分片，显式放开本地协议与扩展名限制。
                _session.SetProperty("demuxer-lavf-o", "protocol_whitelist=[file,crypto,data],allowed_extensions=ALL");
            }
            else
            {
                // 跳过损坏包并自动补全缺失 PTS，提升老旧 TS/M2TS/AVI/RMVB 等多封装格式的兼容性。
                _session.SetProperty("demuxer-lavf-o", "fflags=+discardcorrupt+genpts");
            }
            _session.CommandAsync("loadfile", location, "replace");
        }
        catch (MpvException error)
        {
            _loading = false;
            _failure = Describe(error.ErrorCode);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _loading = false;
            _failure = "无法写入临时播放列表：" + error.Message;
        }
        Status = _failure is null ? PlaybackStatusKind.Loading : PlaybackStatus.Failed(_failure);
        _timer.Start();
    }

    public void Play()
    {
        if (_stopped) return;
        _wantsPlay = true;
        _internalPrebufferPause = false;
        IsPrebufferingSeek = false;
        SeekPrebufferProgress = 0;
        // keep-open 下播完后停在最后一帧：再次播放从头开始。
        if (_obsEof || _session.GetFlag("eof-reached") == true)
        {
            _obsEof = false;
            TryCommandAsync("seek", "0", "absolute");
        }
        _obsPaused = false;
        if (!_session.TrySetPropertyFlagAsync("pause", false))
            _session.TrySetProperty("pause", "no");
        Poll();
    }

    public void Pause()
    {
        if (_stopped) return;
        _wantsPlay = false;
        _internalPrebufferPause = false;
        IsPrebufferingSeek = false;
        SeekPrebufferProgress = 0;
        _timer.Interval = PollInterval;
        _obsPaused = true;
        if (!_session.TrySetPropertyFlagAsync("pause", true))
            _session.TrySetProperty("pause", "yes");
        Poll();
    }

    public void Seek(double seconds)
    {
        if (_stopped || !_loaded) return;
        _lastUserSeekAt = DateTime.UtcNow;
        var target = Math.Max(_offset, Duration > 0 ? Math.Min(seconds, Duration) : seconds);
        var mediaTarget = Math.Max(0, target - _offset);
        var mode = PreciseSeeking ? "absolute+exact" : "absolute+keyframes";

        // 锁定 PendingSeekPosition，避免 mpv 异步跳转期间旧 time-pos 把进度条拉回，同时让连按快进/快退精准累加。
        PendingSeekPosition = target;
        CurrentTime = target;
        _seekTarget = target;

        var hitRamCache = !_isNetworkStream || IsTargetCachedInRam(mediaTarget);
        if (!PrebufferSeeking || hitRamCache || !_wantsPlay)
        {
            // 未开启「预缓冲切换」、命中缓存或处于暂停态：零延迟直接异步跳转，弱网下不额外干等。
            if (_internalPrebufferPause)
            {
                _internalPrebufferPause = false;
                if (_wantsPlay) _session.TrySetProperty("pause", "no");
            }
            IsPrebufferingSeek = false;
            SeekPrebufferProgress = 0;
            _timer.Interval = FastPollInterval;
            TryCommandAsync("seek", Text(mediaTarget), mode);
            return;
        }

        // 已开启「预缓冲切换」且未命中缓存：先内部暂停蓄足短跑道后再平滑放行，弱网下自动压缩跑道时长防久等。
        var remaining = Duration > 0 ? Math.Max(0, Duration - target) : 60.0;
        var isWeakLink = _bufferPolicy.IsElevated
            || (NetworkThroughput is > 0 and var bps && bps < _bufferPolicy.Bitrate * 0.75);
        var baseRunway = isWeakLink
            ? 1.8
            : (_bufferPolicy.IsHeavyStream
                ? Math.Max(2.5, _bufferPolicy.CurrentRebufferSeconds)
                : Math.Max(1.8, _bufferPolicy.CurrentRebufferSeconds));
        _seekPrebufferTargetSeconds = Math.Clamp(baseRunway, 0.5, Math.Max(0.5, Math.Min(isWeakLink ? 2.5 : 4.5, remaining - 0.8)));
        _seekPrebufferStartedAt = DateTime.UtcNow;
        _internalPrebufferPause = true;
        IsPrebufferingSeek = true;
        SeekPrebufferProgress = 0;
        _timer.Interval = FastPollInterval;
        _obsPaused = true;
        _session.TrySetProperty("pause", "yes");
        TryCommandAsync("seek", Text(mediaTarget), mode);
        Status = PlaybackStatusKind.Buffering;
    }

    /// <summary>检查目标媒体时间（秒）是否已在 mpv 可跳转内存缓存区间内；命中时零延迟瞬跳。</summary>
    private bool IsTargetCachedInRam(double mediaTarget)
    {
        // 读取 mpv demuxer-cache-state 的真实可跳转区间（通常 1–4 段），比盲猜偏移准确得多。
        var foundRange = false;
        for (var i = 0; i < 4; i++)
        {
            var start = _session.GetDouble($"demuxer-cache-state/seekable-ranges/{i}/start");
            var end = _session.GetDouble($"demuxer-cache-state/seekable-ranges/{i}/end");
            if (start is null || end is null) break;
            foundRange = true;
            if (mediaTarget >= start.Value + 0.15 && mediaTarget <= end.Value - 1.5) return true;
        }
        if (foundRange) return false;
        var rawPos = _session.GetDouble("time-pos");
        var rawEnd = _session.GetDouble("demuxer-cache-time");
        return rawPos is { } pos && rawEnd is { } bufEnd && mediaTarget >= pos - 25 && mediaTarget <= bufEnd - 1.5;
    }

    public void SetRate(double rate)
    {
        if (_stopped) return;
        if (!_session.TrySetPropertyDoubleAsync("speed", rate))
            _session.TrySetProperty("speed", Text(rate));
        // 高倍速播放、低端设备或 VR 模式下切入轻量渲染与软解跳过非关键环路滤波，防 4K HDR / 蓝光倍速掉帧。
        var isWeakCpu = PlaybackCapabilityProbe.CpuTier == CpuDecodeTier.Weak;
        var fast = isWeakCpu || rate > 1.5 || _vr is not null;
        if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
            _session.TrySetPropertyStringAsync("hdr-compute-peak", fast ? "no" : "auto");
        _session.TrySetPropertyStringAsync("vd-lavc-fast", (isWeakCpu || !_options.HardwareDecoding || rate >= 1.5) ? "yes" : "no");
        _session.TrySetPropertyStringAsync("vd-lavc-skiploopfilter", (rate >= 2.0 || (isWeakCpu && !_options.HardwareDecoding)) ? "nonkey" : "default");
        Rate = rate;
    }

    public void SetMuted(bool muted)
    {
        if (_stopped) return;
        if (!_session.TrySetPropertyFlagAsync("mute", muted))
            _session.TrySetProperty("mute", muted ? "yes" : "no");
        IsMuted = muted;
    }

    public void SetVolume(double volume)
    {
        if (_stopped) return;
        volume = Math.Clamp(volume, 0, 1);
        var mpvVolume = volume * 100;
        if (!_session.TrySetPropertyDoubleAsync("volume", mpvVolume))
            _session.TrySetProperty("volume", Text(mpvVolume));
        Volume = volume;
    }

    /// <summary>当前交给 mpv 的 VR 着色器文件；未开启转平面时为 null。停止时删除。</summary>
    private string? _vrShaderPath;
    /// <summary>着色器文件名的序号：兼容模式下每次更新换一个文件名，否则 mpv 认为着色器列表没变、不重新加载。</summary>
    private int _vrShaderSerial;
    /// <summary>当前的 VR 排布与视角；显示区域的宽高比变化时据此更新着色器参数。未开启时为 null。</summary>
    private (VRLayout Layout, VRViewState View)? _vr;
    /// <summary>当前已加载的 VR 着色器是否使用 gpu-next 动态 uniform（零写盘、零重编译）。</summary>
    private bool _vrDynamicLook;
    private VRLayout? _vrActiveLayout;
    private string? _lastVrShaderOpts;
    private string? _lastVrShaderSource;

    public void SetVrFlatten(VRLayout? layout, VRViewState view)
    {
        if (_stopped) return;
        var previous = _vrShaderPath;
        _vr = layout is { } wanted ? (wanted, view) : null;
        if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
        {
            _session.TrySetPropertyStringAsync("hdr-compute-peak", _vr is not null || Rate > 1.5 ? "no" : "auto");
        }
        if (layout is not { } active)
        {
            if (previous is null) return;
            TryCommand("change-list", "glsl-shaders", "clr", "");
            _session.TrySetPropertyStringAsync("glsl-shader-opts", "");
            _vrShaderPath = null;
            _vrActiveLayout = null;
            _vrDynamicLook = false;
            _lastVrShaderOpts = null;
            _lastVrShaderSource = null;
            DeleteVrShader(previous);
            // VR 期间曾覆盖 keepaspect，清除变换缓存以确保调用方随后恢复的 SetTransform 生效。
            _appliedVideoTransform = null;
            return;
        }
        var aspect = _panel.ActualHeight > 0 ? _panel.ActualWidth / _panel.ActualHeight : 0;
        var canDynamic = _options.Renderer == MpvRenderer.HighQuality
            && RendererFallback is null
            && !string.Equals(_session.TryGetText("current-vo"), "gpu", StringComparison.OrdinalIgnoreCase);

        // gpu-next 动态 uniform 快路径：同排布下拖动/缩放/调窗只异步更新 uniform，零写盘、零着色器重编译。
        if (canDynamic && _vrDynamicLook && _vrShaderPath is not null && _vrActiveLayout == active)
        {
            var opts = VRShader.LookShaderOpts(view, aspect);
            _lastVrAspect = aspect;
            if (opts == _lastVrShaderOpts) return;
            _lastVrShaderOpts = opts;
            if (!_session.TrySetPropertyStringAsync("glsl-shader-opts", opts))
                _session.TrySetProperty("glsl-shader-opts", opts);
            return;
        }

        var source = VRShader.Build(active, view, aspect, dynamicLook: canDynamic);
        if (!canDynamic && source == _lastVrShaderSource && _vrShaderPath is not null)
        {
            _lastVrAspect = aspect;
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), "Vela");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"vr-{Environment.ProcessId}-{_vrShaderSerial++ % 2}.glsl");
        _lastVrAspect = aspect;
        File.WriteAllText(path, source);
        if (canDynamic)
        {
            // 先写入初始 uniform 参数再装载着色器，确保首帧即按目标视角渲染。
            var opts = VRShader.LookShaderOpts(view, aspect);
            _lastVrShaderOpts = opts;
            _session.TrySetProperty("glsl-shader-opts", opts);
        }
        else
        {
            _lastVrShaderOpts = null;
        }
        // 着色器按输出尺寸生成整幅画面，源的宽高比（左右排布为 2:1）不再有意义：关闭保持比例，铺满输出区域。
        _session.TrySetProperty("keepaspect", "no");
        _appliedVideoTransform = null;
        TryCommand("change-list", "glsl-shaders", "set", path);
        _vrShaderPath = path;
        _vrActiveLayout = active;
        _vrDynamicLook = canDynamic;
        _lastVrShaderSource = source;
        if (previous is not null && previous != path) DeleteVrShader(previous);
    }

    private static void DeleteVrShader(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void SetTransform(VideoTransform transform)
    {
        if (_stopped) return;
        var prev = _appliedVideoTransform;
        if (prev.HasValue && prev.Value.Equals(transform)) return;
        if (!prev.HasValue || prev.Value.Gravity != transform.Gravity)
        {
            _session.TrySetProperty("keepaspect", transform.Gravity == VideoGravity.Stretch ? "no" : "yes");
            _session.TrySetProperty("panscan", transform.Gravity == VideoGravity.Fill ? "1" : "0");
        }
        if (!prev.HasValue || prev.Value.QuarterTurns != transform.QuarterTurns)
        {
            _session.TrySetProperty("video-rotate", Text(((transform.QuarterTurns % 4) + 4) % 4 * 90));
        }
        if (!prev.HasValue || Math.Abs(prev.Value.Zoom - transform.Zoom) > 1e-4)
        {
            // video-zoom 以 2 为底：1 表示放大一倍；异步下发避免双指/滚轮缩放阻塞 UI 线程。
            var logZoom = Math.Log2(Math.Max(transform.Zoom, 0.01));
            if (!_session.TrySetPropertyDoubleAsync("video-zoom", logZoom))
                _session.TrySetProperty("video-zoom", Text(logZoom));
        }
        if (!prev.HasValue || Math.Abs(prev.Value.PanX - transform.PanX) > 1e-4)
        {
            if (!_session.TrySetPropertyDoubleAsync("video-pan-x", transform.PanX))
                _session.TrySetProperty("video-pan-x", Text(transform.PanX));
        }
        if (!prev.HasValue || Math.Abs(prev.Value.PanY - transform.PanY) > 1e-4)
        {
            if (!_session.TrySetPropertyDoubleAsync("video-pan-y", transform.PanY))
                _session.TrySetProperty("video-pan-y", Text(transform.PanY));
        }
        _appliedVideoTransform = transform;
    }

    public bool SelectAudioTrack(int ordinal)
    {
        if (_stopped || !_loaded || ordinal < 0 || ordinal >= CountTracks("audio", embeddedOnly: false)) return false;
        // mpv 的轨道 id 在同类轨道内从 1 开始，按出现顺序编号。
        return _session.TrySetProperty("aid", Text(ordinal + 1));
    }

    public bool SelectEmbeddedSubtitle(int? ordinal)
    {
        if (_stopped) return false;
        if (ordinal is not { } index)
        {
            _session.TrySetProperty("sid", "no");
            _obsSid = "no";
            HasSubtitle = false;
            return true;
        }
        // 内嵌轨先于后来 sub-add 的外挂轨编号，所以内嵌序号 + 1 即 sid。
        if (!_loaded || index < 0 || index >= CountTracks("sub", embeddedOnly: true)) return false;
        var sid = Text(index + 1);
        HasSubtitle = _session.TrySetProperty("sid", sid) && _session.TrySetProperty("sub-visibility", "yes");
        if (HasSubtitle)
        {
            _obsSid = sid;
            _obsSubVis = true;
        }
        return HasSubtitle;
    }

    public bool LoadExternalSubtitle(Uri url, string? title, string? language)
    {
        if (_stopped || !_loaded) return false;
        var location = url.IsFile ? url.LocalPath : url.AbsoluteUri;
        string[] arguments = string.IsNullOrEmpty(language)
            ? ["sub-add", location, "select", title ?? ""]
            : ["sub-add", location, "select", title ?? "", language];
        HasSubtitle = TryCommand(arguments) && _session.TrySetProperty("sub-visibility", "yes");
        return HasSubtitle;
    }

    public void SetSubtitleStyle(double scale, double bottomOffset)
    {
        if (_stopped) return;
        _session.TrySetProperty("sub-scale", Text(scale));
        if (bottomOffset < 0)
        {
            // 负偏移表示用户希望把字幕压低或沉入底部黑边：启用边距渲染并允许 sub-pos 超过 100。
            _session.TrySetProperty("sub-use-margins", "yes");
            _session.TrySetProperty("sub-ass-force-margins", "yes");
            _session.TrySetProperty("image-subs-video-resolution", "no");
            _session.TrySetProperty("sub-pos", Text(Math.Clamp(100 - bottomOffset, 0, 150)));
        }
        else
        {
            _session.TrySetProperty("sub-use-margins", "no");
            _session.TrySetProperty("sub-ass-force-margins", "no");
            // sub-pos：100 为画面底部，数值越小越靠上。
            _session.TrySetProperty("sub-pos", Text(Math.Clamp(100 - bottomOffset, 0, 100)));
        }
    }

    public void SetBrightness(double level)
    {
        // mpv 的 brightness 为 -100...100；两端各留一半余量，避免画面全黑 / 全白。
        if (_stopped) return;
        var value = (Math.Clamp(level, 0, 1) - 0.5) * 100;
        if (!_session.TrySetPropertyDoubleAsync("brightness", value))
            _session.TrySetProperty("brightness", Text(value));
    }

    public Task<bool> CaptureFrameAsync(string path, double jpegQuality)
    {
        if (_stopped || !_loaded || VideoSize.Width == 0) return Task.FromResult(false);
        _session.TrySetProperty("screenshot-jpeg-quality", Text(Math.Round(Math.Clamp(jpegQuality, 0.1, 1) * 100)));
        // 「video」：不含字幕与 OSD 的原始画面。
        return Task.FromResult(TryCommand("screenshot-to-file", path, "video") && File.Exists(path));
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        PrematureEof = null;
        _timer.Stop();
        _resizeTimer.Stop();
        _transformSyncTimer.Stop();
        _panel.SizeChanged -= _onPanelSizeChanged;
        _panel.CompositionScaleChanged -= _onPanelScaleChanged;
        // 须先从面板解绑，再销毁 mpv：交换链归 mpv 所有。
        if (_attachedSwapChain != 0)
        {
            try { MpvSession.Attach(_panel, 0); }
            catch (System.Runtime.InteropServices.COMException) { }
            _attachedSwapChain = 0;
        }
        // 在后台线程销毁原生 mpv 会话，避免 UI 线程阻塞在网络/VO 退出上或与 XAML 合成器互等死锁。
        if (_playlistFile is { } currentPlaylist) _stalePlaylistFiles.Add(currentPlaylist);
        _playlistFile = null;
        var filesToDelete = _stalePlaylistFiles.ToList();
        _stalePlaylistFiles.Clear();
        if (_vrShaderPath is { } shader)
        {
            filesToDelete.Add(shader);
            _vrShaderPath = null;
        }
        _session.DisposeInBackground(() =>
        {
            foreach (var path in filesToDelete) DeleteVrShader(path);
        });
        Status = PlaybackStatus.Idle;
    }

    /// <summary>把裁剪后的播放列表写到临时目录；文件里的分片地址带 token，换片与停止时即删除。</summary>
    /// <exception cref="IOException">临时目录不可写。</exception>
    private static string WritePlaylistFile(string playlist)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Vela");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"hls-{Guid.NewGuid():N}.m3u8");
        File.WriteAllText(path, playlist);
        return path;
    }

    /// <summary>删除不再使用的临时播放列表。mpv 换片前仍占用旧文件，删不掉的留到下次（换片或停止后）再试。</summary>
    private void DeletePlaylistFile()
    {
        if (_playlistFile is { } current) _stalePlaylistFiles.Add(current);
        _playlistFile = null;
        _stalePlaylistFiles.RemoveAll(path =>
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
    }

    /// <summary>消费事件、按需同步交换链并从事件驱动缓存刷新状态（稳态播放零同步核心锁轮询）。</summary>
    private void Poll()
    {
        if (_stopped) return;
        for (var count = 0; count < 512 && _session.NextEvent() is { } received; count++)
        {
            switch (received.Id)
            {
                case MpvEvent.FileLoaded:
                    _loading = false;
                    _loaded = true;
                    _pollCounter = 0;
                    _swapChainDirty = true;
                    break;
                case MpvEvent.VideoReconfig:
                    _swapChainDirty = true;
                    break;
                case MpvEvent.PlaybackRestart:
                    // 跳转落帧或恢复播放：立即触发一次快状态同步。
                    _pollCounter = 0;
                    _swapChainDirty = true;
                    break;
                case MpvEvent.PropertyChange:
                    ApplyObservedProperty(received);
                    break;
                // 被新的 loadfile 替换（原因 2）不是失败；加载中收到的出错事件才属于当前文件。
                case MpvEvent.EndFile when received.EndFileReason == MpvEvent.ReasonError:
                    _loading = false;
                    _loaded = false;
                    IsPrebufferingSeek = false;
                    _internalPrebufferPause = false;
                    PendingSeekPosition = null;
                    _failure = Describe(received.Error);
                    break;
            }
        }
        if (_attachedSwapChain == 0 || _swapChainDirty || _transformSyncTimer.IsRunning)
        {
            SyncSwapChain();
        }

        if (_failure is not null)
        {
            Status = PlaybackStatus.Failed(_failure);
            return;
        }
        if (!_loaded)
        {
            Status = _loading ? PlaybackStatusKind.Loading : PlaybackStatusKind.Idle;
            return;
        }

        // 磁盘模式下 demuxer-max-bytes 只计算元数据。达到临时文件预算后只让新包进入有界内存队列。
        // 内核没有返回文件大小时也停止落盘，避免旧版本或不支持统计的流持续追加。
        if (_diskBudgetBytes > 0 && (_fileCacheBytes >= _diskBudgetBytes || (_fileCacheBytes is null && _pollCounter >= 4))
            && _session.TrySetProperty("cache-on-disk", "no"))
            _diskBudgetBytes = 0;

        var rawPos = _obsTimePos;
        var cacheEnd = _obsCacheEnd;
        var cacheDur = _obsCacheDur;
        var seeking = _obsSeeking;
        var eof = _obsEof;
        var paused = _obsPaused;
        var cachePaused = _obsCachePaused;

        // 慢变元数据直接由 mpv_observe_property 推送更新，零同步锁查询。
        var refreshSlow = (_pollCounter++ % (_timer.Interval == FastPollInterval ? 12 : 4)) == 0 || Duration <= 0;
        if (_obsDuration is { } obsDur) Duration = obsDur + _offset;
        if (_obsSpeed is { } obsSpd) Rate = obsSpd;
        if (_obsMute is { } obsMute) IsMuted = obsMute;
        if (_obsDWidth != VideoSize.Width || _obsDHeight != VideoSize.Height) VideoSize = (_obsDWidth, _obsDHeight);
        HasSubtitle = _obsSid is { } sid && sid != "no" && _obsSubVis != false;
        NetworkThroughput = _obsCacheSpeed is { } bytesPerSecond ? bytesPerSecond * 8 : null;

        // 1. 跳转预缓冲门控状态机：在目标落点蓄满安全跑道后自动放行，彻底消除跳完即卡顿。
        if (IsPrebufferingSeek)
        {
            var elapsed = (DateTime.UtcNow - _seekPrebufferStartedAt).TotalSeconds;
            var tolerance = PreciseSeeking ? 3.5 : 30.0;
            var posReached = rawPos is { } p && Math.Abs((p + _offset) - _seekTarget) <= tolerance;
            var landed = !seeking && (posReached || elapsed >= 1.2);
            var ahead = landed
                ? Math.Max(cacheDur, (cacheEnd is { } ce && rawPos is { } rp) ? Math.Max(0, ce - rp) : 0)
                : 0;
            SeekPrebufferProgress = landed
                ? Math.Clamp(ahead / Math.Max(0.5, _seekPrebufferTargetSeconds), 0, 1)
                : Math.Clamp(elapsed / 2.5 * 0.3, 0, 0.3);
            BufferedTime = Math.Max(_seekTarget, _seekTarget + ahead);

            var ready = (landed && (ahead >= _seekPrebufferTargetSeconds || eof)) || elapsed >= 3.5;
            if (ready)
            {
                IsPrebufferingSeek = false;
                SeekPrebufferProgress = 1;
                PendingSeekPosition = null;
                _internalPrebufferPause = false;
                _timer.Interval = PollInterval;
                if (rawPos is { } finalPos) CurrentTime = Math.Max(0, finalPos) + _offset;
                if (_wantsPlay)
                {
                    _obsPaused = false;
                    _session.TrySetProperty("pause", "no");
                    paused = false;
                }
            }
            else
            {
                CurrentTime = _seekTarget;
                Status = PlaybackStatusKind.Buffering;
                _wasCachePaused = cachePaused;
                return;
            }
        }
        else if (PendingSeekPosition is { } pending)
        {
            // 缓存命中跳转 / 暂停态跳转：等待 mpv 落点后再交还 time-pos，避免进度条抖动回弹。
            var sinceSeek = (DateTime.UtcNow - _lastUserSeekAt).TotalSeconds;
            var tolerance = PreciseSeeking ? 3.5 : 30.0;
            var landed = !seeking && ((rawPos is { } p && Math.Abs((p + _offset) - pending) <= tolerance) || sinceSeek >= 1.2);
            if (landed || sinceSeek >= 2.0)
            {
                PendingSeekPosition = null;
                _timer.Interval = PollInterval;
                if (rawPos is { } time) CurrentTime = Math.Max(0, time) + _offset;
            }
            else
            {
                CurrentTime = pending;
            }
            BufferedTime = cacheEnd + _offset ?? CurrentTime;
        }
        else
        {
            if (rawPos is { } time) CurrentTime = Math.Max(0, time) + _offset;
            BufferedTime = cacheEnd + _offset ?? CurrentTime;
        }

        var knownDuration = Math.Max(Duration, _expectedDuration);
        var isPrematureEof = eof && _isNetworkStream && knownDuration > 60 && CurrentTime < knownDuration - 15;
        if (isPrematureEof)
        {
            // 网络流远未到片尾就收到 eof-reached（常见于服务端转码中断、反代空闲超时或 302 链接过期）：
            // 不误判为正常播完，交由会话从当前位置自动重连恢复。
            Status = PlaybackStatusKind.Buffering;
            if (!_prematureEofNotified)
            {
                _prematureEofNotified = true;
                PrematureEof?.Invoke(CurrentTime);
            }
        }
        else if (eof) Status = PlaybackStatusKind.Ended;
        else if (paused && !_internalPrebufferPause) Status = PlaybackStatusKind.Paused;
        else if (cachePaused || seeking) Status = PlaybackStatusKind.Buffering;
        else
        {
            Status = PlaybackStatusKind.Playing;
            _hasPlayedOnce = true;
        }

        // 2. 弱网自适应防锯齿蓄水策略：仅统计起播后、非手动拖动引起的中途缓冲停顿。
        if (_isNetworkStream && !paused && !seeking)
        {
            var nowSec = Environment.TickCount64 / 1000.0;
            var recentSeek = (DateTime.UtcNow - _lastUserSeekAt).TotalSeconds < 3.5;
            if (cachePaused && !_wasCachePaused && _hasPlayedOnce && !recentSeek)
            {
                var nextWait = _bufferPolicy.RecordMidPlaybackStall(nowSec, NetworkThroughput);
                _session.TrySetProperty("cache-pause-wait", Text(nextWait));
            }
            else if (!cachePaused && Status.Kind == PlaybackStatusKind.Playing)
            {
                var ahead = Math.Max(0, BufferedTime - CurrentTime);
                if (_bufferPolicy.RecordSmoothPlayback(nowSec, ahead) is { } relaxed)
                {
                    _session.TrySetProperty("cache-pause-wait", Text(relaxed));
                }
            }
        }
        _wasCachePaused = cachePaused;

        // 选中了视频轨、已播放一段时间却始终没有配置好视频输出：解码器打不开该视频流。
        if (refreshSlow)
        {
            VideoDecodeIssue = _obsHasVideoTrack && CurrentTime - _offset > DecodeIssueGrace && !paused && _obsVoConfigured == false
                ? "视频解码失败，只有声音。可在「更多」中换用系统内核，或改为服务器转码"
                : null;
        }
    }

    private void ApplyObservedProperty(MpvEvent received)
    {
        var hasValue = received.PropertyFormat != MpvEvent.FormatNone;
        switch (received.ReplyUserdata)
        {
            case ObsTimePos:
                _obsTimePos = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : null;
                break;
            case ObsDuration:
                _obsDuration = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : null;
                break;
            case ObsCacheTime:
                _obsCacheEnd = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : null;
                break;
            case ObsCacheDuration:
                _obsCacheDur = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : 0;
                break;
            case ObsFileCacheBytes:
                _fileCacheBytes = hasValue ? received.DoubleValue : null;
                break;
            case ObsCacheSpeed:
                _obsCacheSpeed = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : null;
                break;
            case ObsSeeking:
                _obsSeeking = hasValue && received.BoolValue;
                break;
            case ObsEofReached:
                _obsEof = hasValue && received.BoolValue;
                break;
            case ObsPause:
                _obsPaused = hasValue && received.BoolValue;
                break;
            case ObsPausedForCache:
                _obsCachePaused = hasValue && received.BoolValue;
                break;
            case ObsSpeed:
                _obsSpeed = hasValue && double.IsFinite(received.DoubleValue) ? received.DoubleValue : null;
                break;
            case ObsMute:
                _obsMute = hasValue ? received.BoolValue : null;
                break;
            case ObsDWidth:
                _obsDWidth = hasValue && double.IsFinite(received.DoubleValue) ? (int)received.DoubleValue : 0;
                break;
            case ObsDHeight:
                _obsDHeight = hasValue && double.IsFinite(received.DoubleValue) ? (int)received.DoubleValue : 0;
                break;
            case ObsSid:
                _obsSid = hasValue ? received.StringValue : null;
                break;
            case ObsSubVisibility:
                _obsSubVis = hasValue ? received.BoolValue : null;
                break;
            case ObsVoConfigured:
                _obsVoConfigured = hasValue ? received.BoolValue : null;
                break;
            case ObsVideoTrackId:
                _obsHasVideoTrack = hasValue && !string.IsNullOrEmpty(received.StringValue);
                break;
        }
    }

    private void SyncSwapChain()
    {
        if (_stopped) return;
        nint current;
        try { current = _session.GetSwapChain(); }
        catch (MpvException) { return; }
        if (current == _attachedSwapChain)
        {
            if (current != 0 && !_resizeTimer.IsRunning && ApplySwapChainTransform())
            {
                _swapChainDirty = false;
            }
            return;
        }
        try
        {
            MpvSession.Attach(_panel, current);
            _attachedSwapChain = current;
            _lastAppliedTransform = default;
            if (current != 0)
            {
                if (_resizeTimer.IsRunning) ApplySwapChainTransform();
                else CommitResize();
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // 面板尚未挂载或窗口正在销毁，下轮轮询或退出时处理。
        }
    }

    /// <summary>
    /// 面板尺寸或 DPI 变化时：立即用 DWM 矩阵无阻塞缩放现有交换链填满新窗口（消除逐像素同步 ResizeBuffers 卡顿），
    /// 并通过 90 ms 防抖定时器合并连续拖动事件，在停稳后一次性通知 mpv 重建原生分辨率缓冲区。
    /// </summary>
    private void OnSurfaceSizeChanged()
    {
        if (_stopped) return;
        var panelW = _panel.ActualWidth;
        var panelH = _panel.ActualHeight;
        var scaleX = _panel.CompositionScaleX;
        var scaleY = _panel.CompositionScaleY;
        if (panelW <= 0 || panelH <= 0 || scaleX <= 0 || scaleY <= 0) return;

        var targetW = Math.Max(1, (int)Math.Round(panelW * scaleX));
        var targetH = Math.Max(1, (int)Math.Round(panelH * scaleY));

        if (!_hasInitialResize)
        {
            CommitResize();
            return;
        }

        if (targetW == _committedWidth && targetH == _committedHeight)
        {
            _resizeTimer.Stop();
            ApplySwapChainTransform();
            return;
        }

        ApplySwapChainTransform();
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    /// <summary>把合成缓冲区尺寸提交给 mpv，并启动短间隔复核以在 VO 完成重建后立即切回 1:1 缩放矩阵。</summary>
    private void CommitResize()
    {
        if (_stopped) return;
        _resizeTimer.Stop();
        var panelW = _panel.ActualWidth;
        var panelH = _panel.ActualHeight;
        var scaleX = _panel.CompositionScaleX;
        var scaleY = _panel.CompositionScaleY;
        if (panelW <= 0 || panelH <= 0 || scaleX <= 0 || scaleY <= 0) return;

        var width = Math.Max(1, (int)Math.Round(panelW * scaleX));
        var height = Math.Max(1, (int)Math.Round(panelH * scaleY));
        var changed = width != _committedWidth || height != _committedHeight || !_hasInitialResize;
        if (changed)
        {
            try
            {
                _session.Resize(width, height);
                _committedWidth = width;
                _committedHeight = height;
                _hasInitialResize = true;
            }
            catch (MpvException)
            {
                // 输出尚未就绪；下次尺寸变化或绑定交换链时会重设。
            }
        }

        var matched = ApplySwapChainTransform();
        if (!matched && _attachedSwapChain != 0)
        {
            _transformSyncRetries = 10;
            if (!_transformSyncTimer.IsRunning) _transformSyncTimer.Start();
        }
        else
        {
            _transformSyncTimer.Stop();
            if (_attachedSwapChain != 0) _swapChainDirty = false;
        }

        // VR 着色器里的宽高比来自显示区域；仅比例明显变化时才重建，避免同比例放大缩小反复重写着色器。
        if (_vr is var (layout, view))
        {
            var aspect = panelW / panelH;
            if (Math.Abs(aspect - _lastVrAspect) > 0.002) SetVrFlatten(layout, view);
        }
    }

    /// <summary>
    /// 按交换链当前真实缓冲区像素尺寸与面板 DIP 尺寸实时计算 DWM 合成矩阵；
    /// 返回 true 表示交换链实际尺寸已与目标物理像素尺寸一致（可停止跟进复核）。
    /// </summary>
    private bool ApplySwapChainTransform()
    {
        if (_stopped || _attachedSwapChain == 0) return true;
        var panelW = _panel.ActualWidth;
        var panelH = _panel.ActualHeight;
        var scaleX = _panel.CompositionScaleX;
        var scaleY = _panel.CompositionScaleY;
        if (panelW <= 0 || panelH <= 0 || !float.IsFinite(scaleX) || !float.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            return true;

        var targetW = Math.Max(1, (int)Math.Round(panelW * scaleX));
        var targetH = Math.Max(1, (int)Math.Round(panelH * scaleY));
        var hasActual = MpvSession.TryGetSwapChainSize(_attachedSwapChain, out var bufW, out var bufH);
        if (!hasActual)
        {
            bufW = _committedWidth;
            bufH = _committedHeight;
        }
        var sizeMatched = bufW == targetW && bufH == targetH;
        var matX = sizeMatched ? 1f / scaleX : (float)(panelW / Math.Max(1, bufW));
        var matY = sizeMatched ? 1f / scaleY : (float)(panelH / Math.Max(1, bufH));
        if (!float.IsFinite(matX) || !float.IsFinite(matY) || matX <= 0 || matY <= 0) return sizeMatched;

        if (_lastAppliedTransform.SwapChain == _attachedSwapChain
            && MathF.Abs(_lastAppliedTransform.ScaleX - matX) < 1e-4f
            && MathF.Abs(_lastAppliedTransform.ScaleY - matY) < 1e-4f)
        {
            return sizeMatched;
        }

        try
        {
            MpvSession.SetCompositionTransform(_attachedSwapChain, matX, matY);
            _lastAppliedTransform = (_attachedSwapChain, matX, matY);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // 交换链正在切换或释放，下轮同步处理。
        }
        return sizeMatched;
    }

    private int CountTracks(string type, bool embeddedOnly)
    {
        var total = (int)(_session.GetDouble("track-list/count") ?? 0);
        var count = 0;
        for (var index = 0; index < total; index++)
        {
            if (_session.TryGetText($"track-list/{index}/type") != type) continue;
            if (embeddedOnly && _session.GetFlag($"track-list/{index}/external") == true) continue;
            count++;
        }
        return count;
    }

    private bool TryCommand(params string[] arguments)
    {
        try
        {
            _session.Command(arguments);
            return true;
        }
        catch (MpvException)
        {
            return false;
        }
    }

    private bool TryCommandAsync(params string[] arguments)
    {
        try
        {
            _session.CommandAsync(arguments);
            return true;
        }
        catch (MpvException)
        {
            return false;
        }
    }

    /// <summary>mpv 错误码（libmpv <c>client.h</c> 的 <c>mpv_error</c>）的用户可读说明。</summary>
    private static string Describe(int code) => code switch
    {
        -13 => "无法打开媒体：网络不通或地址已失效",
        -14 => "音频输出初始化失败",
        -15 => "视频输出初始化失败",
        -16 => "媒体中没有可播放的音视频流",
        -17 => "无法识别的媒体格式",
        _ => $"播放失败（mpv 错误 {code}）"
    };

    private static string Text(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>磁盘写入量独立计量，内存限制从起播即生效，避免切换时按磁盘容量分配内存。</summary>
    private static (int AheadSeconds, int MaxMiB, int BackMiB, int DiskMiB) ComputeNetworkCacheBudget(
        PlaybackSource source, string? diskCacheDirectory)
    {
        var ahead = source.ForwardBufferSeconds switch
        {
            < 0 => 3600,
            0 => 600,
            var manual => manual
        };
        var bitrate = source.Bitrate is > 0 ? source.Bitrate.Value : 40_000_000;
        var estimatedMiB = (long)Math.Ceiling((double)ahead * bitrate / 8 / (1024 * 1024));
        var ramMiB = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
        var ramCapMiB = Math.Clamp(ramMiB / 16, 192, source.ForwardBufferSeconds < 0 ? 768 : 512);
        var maxMiB = (int)Math.Clamp(estimatedMiB, 128, ramCapMiB);
        var backMiB = maxMiB / 4;
        var diskMiB = 0;
        if (diskCacheDirectory is not null)
        {
            try
            {
                var root = Path.GetPathRoot(diskCacheDirectory);
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady)
                    {
                        var usableMiB = Math.Max(0L, drive.AvailableFreeSpace / (1024 * 1024) - 2048);
                        var diskCapMiB = Math.Min(usableMiB / 3, source.ForwardBufferSeconds == 0 ? 3072 : 4096);
                        if (diskCapMiB > maxMiB)
                            diskMiB = (int)Math.Min(estimatedMiB, diskCapMiB);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return (ahead, maxMiB, backMiB, diskMiB);
    }
}
