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
    /// <summary>起播后多久仍没有视频输出才判定「有声无画」（秒，经验值：硬解回退软解通常在 1 秒内完成）。</summary>
    private const double DecodeIssueGrace = 3;

    private readonly MpvSession _session;
    private readonly MpvEngineOptions _options;
    private readonly WeakNetworkBufferPolicy _bufferPolicy = new();
    private readonly SwapChainPanel _panel = new();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    /// <summary>当前绑定到面板的交换链（mpv 借用指针）；0 为未绑定。VO 重建后指针会变，轮询时重新绑定。</summary>
    private nint _attachedSwapChain;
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
    /// <summary>慢变属性（分辨率 / 时长 / 轨道）降频轮询计数，减少 UI 线程与 mpv 核心锁争用。</summary>
    private int _pollCounter;
    /// <summary>上一轮是否处于 <c>paused-for-cache</c>，用于捕获缓冲停顿上升沿。</summary>
    private bool _wasCachePaused;

    /// <summary>应用目录下是否带有 libmpv；缺失时调用方改用系统内核并提示。</summary>
    public static bool IsAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));

    /// <exception cref="DllNotFoundException">应用目录缺少 libmpv。</exception>
    /// <exception cref="InvalidOperationException">mpv 初始化失败。</exception>
    public MpvEngine(MpvEngineOptions? options = null)
    {
        options ??= new MpvEngineOptions();
        _options = options;
        _session = CreateSession(options, out var fallback);
        RendererFallback = fallback;
        if (options.AudioPassthrough) _session.TrySetProperty("audio-spdif", "ac3,eac3,dts,dts-hd,truehd");
        _session.TrySetProperty("hwdec", options.HardwareDecoding ? "d3d11va,auto-safe" : "no");
        if (options.HardwareDecoding) _session.TrySetProperty("hwdec-codecs", "all");
        if (options.SoftwareDecodeThreads > 0) _session.TrySetProperty("vd-lavc-threads", Text(options.SoftwareDecodeThreads));
        _session.TrySetProperty("sub-scale", "1");

        _panel.SizeChanged += (_, _) => ResizeOutput();
        // 该事件可能在合成线程触发，回到 UI 线程再访问 mpv。
        _panel.CompositionScaleChanged += (_, _) => _dispatcher.TryEnqueue(() =>
        {
            if (_stopped) return;
            ResizeOutput();
            if (_attachedSwapChain != 0) MpvSession.UpdateCompositionScale(_panel, _attachedSwapChain);
        });
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = PollInterval;
        _timer.Tick += (_, _) => Poll();
    }

    public PlaybackEngineKind Kind => PlaybackEngineKind.Mpv;
    public FrameworkElement Surface => _panel;
    public bool PreciseSeeking { get; set; }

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
            if (!_stopped) _session.TrySetProperty("sub-delay", Text(value - _offset));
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
        if (options.Renderer == MpvRenderer.Compatible) return new MpvSession();
        var rendering = new Dictionary<string, string>
        {
            ["vo"] = "gpu-next,gpu",
            // 动态色调映射按需启用（auto）：有静/动态元数据时跳过逐帧直方图计算着色器，大幅释放 4K 60fps / HDR GPU 算力。
            ["hdr-compute-peak"] = "auto",
            ["target-colorspace-hint"] = options.HdrOutput ? "yes" : "no"
        };
        try
        {
            return new MpvSession(rendering);
        }
        catch (InvalidOperationException error)
        {
            fallback = error.Message;
            return new MpvSession();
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
        _wantsPlay = true;
        _internalPrebufferPause = false;
        _hasPlayedOnce = false;
        _wasCachePaused = false;
        _pollCounter = 0;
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
            _session.SetProperty("http-header-fields", string.Join(',', source.HttpHeaders.Select(header => $"{header.Key}: {header.Value}")));
            if (source.Url.IsFile)
            {
                // 本地文件零等待起播，同时保留 96 MiB 回看缓存让快退/快进瞬时响应。
                _session.TrySetProperty("cache", "yes");
                _session.TrySetProperty("cache-pause-initial", "no");
                _session.TrySetProperty("demuxer-readahead-secs", "30");
                _session.TrySetProperty("demuxer-max-bytes", "192MiB");
                _session.TrySetProperty("demuxer-max-back-bytes", "96MiB");
                _session.TrySetProperty("stream-lavf-o", "");
            }
            else
            {
                // 网络流启用大容量可跳转前向/后向内存缓存、HTTP Keep-Alive 复用与弱网自动重连。
                var ahead = source.ForwardBufferSeconds > 0 ? source.ForwardBufferSeconds : 90;
                var maxMiB = Math.Clamp(ahead * 5, 256, 640);
                var backMiB = Math.Clamp(maxMiB / 3, 96, 192);
                _bufferPolicy.Reset(baseRebufferSeconds: 1.5, maxBufferSeconds: ahead, bitrate: source.Bitrate, maxBufferBytes: (long)maxMiB * 1024 * 1024, isVr: source.VrLayout is not null);
                _session.TrySetProperty("cache", "yes");
                _session.TrySetProperty("demuxer-seekable-cache", "yes");
                _session.TrySetProperty("cache-pause-initial", "yes");
                _session.TrySetProperty("cache-pause-wait", Text(_bufferPolicy.CurrentRebufferSeconds));
                _session.TrySetProperty("cache-secs", Text(ahead));
                _session.TrySetProperty("demuxer-readahead-secs", Text(ahead));
                _session.TrySetProperty("demuxer-max-bytes", $"{maxMiB}MiB");
                _session.TrySetProperty("demuxer-max-back-bytes", $"{backMiB}MiB");
                _session.TrySetProperty("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=4,multiple_requests=1");
            }
            // VR 片源与高倍速关闭逐帧 HDR 峰值计算，把全部 GPU 算力留给高帧率反投影与解码输出。
            if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
            {
                _session.TrySetProperty("hdr-compute-peak", source.VrLayout is not null || Rate > 1.5 ? "no" : "auto");
            }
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
                _session.SetProperty("demuxer-lavf-o", "");
            }
            _session.Command("loadfile", location, "replace");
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
        if (_session.GetFlag("eof-reached") == true) TryCommandAsync("seek", "0", "absolute");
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
        if (hitRamCache || !_wantsPlay)
        {
            // 命中内存缓存或处于暂停态：零延迟直接异步跳转，绝不额外停顿。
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

        // 未命中内存缓存且处于网络流播放中：启动真·跳转预缓冲门控。
        // 先内部暂停（不改变用户播放意图），等目标落点拉取并蓄满安全跑道后再一次性平滑放行，彻底根治「跳完播 0.2s 就卡死」的锯齿卡顿。
        var remaining = Duration > 0 ? Math.Max(0, Duration - target) : 60.0;
        var baseRunway = _bufferPolicy.IsHeavyStream
            ? Math.Max(2.8, _bufferPolicy.CurrentRebufferSeconds)
            : Math.Max(2.0, _bufferPolicy.CurrentRebufferSeconds);
        _seekPrebufferTargetSeconds = Math.Clamp(baseRunway, 0.5, Math.Max(0.5, Math.Min(5.5, remaining - 0.8)));
        _seekPrebufferStartedAt = DateTime.UtcNow;
        _internalPrebufferPause = true;
        IsPrebufferingSeek = true;
        SeekPrebufferProgress = 0;
        _timer.Interval = FastPollInterval;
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
        _session.TrySetProperty("speed", Text(rate));
        // 高倍速播放或 VR 模式下关闭逐帧峰值计算，防止 4K HDR 2x~4x 掉帧；降回常速自动恢复 auto。
        if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
            _session.TrySetProperty("hdr-compute-peak", rate > 1.5 || _vr is not null ? "no" : "auto");
        Rate = rate;
    }

    public void SetMuted(bool muted)
    {
        if (_stopped) return;
        _session.TrySetProperty("mute", muted ? "yes" : "no");
        IsMuted = muted;
    }

    public void SetVolume(double volume)
    {
        if (_stopped) return;
        volume = Math.Clamp(volume, 0, 1);
        _session.TrySetProperty("volume", Text(volume * 100));
        Volume = volume;
    }

    /// <summary>当前交给 mpv 的 VR 着色器文件；未开启转平面时为 null。停止时删除。</summary>
    private string? _vrShaderPath;
    /// <summary>着色器文件名的序号：每次更新换一个文件名，否则 mpv 认为着色器列表没变、不重新加载。</summary>
    private int _vrShaderSerial;
    /// <summary>当前的 VR 排布与视角；显示区域的宽高比变化时据此重建着色器。未开启时为 null。</summary>
    private (VRLayout Layout, VRViewState View)? _vr;

    public void SetVrFlatten(VRLayout? layout, VRViewState view)
    {
        if (_stopped) return;
        var previous = _vrShaderPath;
        _vr = layout is { } wanted ? (wanted, view) : null;
        if (_options.Renderer == MpvRenderer.HighQuality && RendererFallback is null)
        {
            _session.TrySetProperty("hdr-compute-peak", _vr is not null || Rate > 1.5 ? "no" : "auto");
        }
        if (layout is not { } active)
        {
            if (previous is null) return;
            TryCommand("change-list", "glsl-shaders", "clr", "");
            _vrShaderPath = null;
            DeleteVrShader(previous);
            // 画面比例由调用方随后用 SetTransform 恢复。
            return;
        }
        var directory = Path.Combine(Path.GetTempPath(), "Vela");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"vr-{Environment.ProcessId}-{_vrShaderSerial++ % 2}.glsl");
        File.WriteAllText(path, VRShader.Build(active, view, _panel.ActualHeight > 0 ? _panel.ActualWidth / _panel.ActualHeight : 0));
        // 着色器按输出尺寸生成整幅画面，源的宽高比（左右排布为 2:1）不再有意义：关闭保持比例，铺满输出区域。
        _session.TrySetProperty("keepaspect", "no");
        TryCommand("change-list", "glsl-shaders", "set", path);
        _vrShaderPath = path;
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
        _session.TrySetProperty("keepaspect", transform.Gravity == VideoGravity.Stretch ? "no" : "yes");
        _session.TrySetProperty("panscan", transform.Gravity == VideoGravity.Fill ? "1" : "0");
        _session.TrySetProperty("video-rotate", Text(((transform.QuarterTurns % 4) + 4) % 4 * 90));
        // video-zoom 以 2 为底：1 表示放大一倍。
        _session.TrySetProperty("video-zoom", Text(Math.Log2(Math.Max(transform.Zoom, 0.01))));
        _session.TrySetProperty("video-pan-x", Text(transform.PanX));
        _session.TrySetProperty("video-pan-y", Text(transform.PanY));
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
            HasSubtitle = false;
            return true;
        }
        // 内嵌轨先于后来 sub-add 的外挂轨编号，所以内嵌序号 + 1 即 sid。
        if (!_loaded || index < 0 || index >= CountTracks("sub", embeddedOnly: true)) return false;
        HasSubtitle = _session.TrySetProperty("sid", Text(index + 1)) && _session.TrySetProperty("sub-visibility", "yes");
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
        // sub-pos：100 为画面底部，数值越小越靠上。
        _session.TrySetProperty("sub-pos", Text(Math.Clamp(100 - bottomOffset, 0, 100)));
    }

    public void SetBrightness(double level)
    {
        // mpv 的 brightness 为 -100...100；两端各留一半余量，避免画面全黑 / 全白。
        if (!_stopped) _session.TrySetProperty("brightness", Text((Math.Clamp(level, 0, 1) - 0.5) * 100));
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
        _timer.Stop();
        // 须先从面板解绑，再销毁 mpv：交换链归 mpv 所有。
        if (_attachedSwapChain != 0)
        {
            try { MpvSession.Attach(_panel, 0); }
            catch (System.Runtime.InteropServices.COMException) { }
            _attachedSwapChain = 0;
        }
        _session.Dispose();
        DeletePlaylistFile();
        if (_vrShaderPath is { } shader) DeleteVrShader(shader);
        _vrShaderPath = null;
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

    /// <summary>消费事件、同步交换链并刷新观察属性。</summary>
    private void Poll()
    {
        if (_stopped) return;
        // 消费事件、同步交换链并刷新观察属性；慢变属性降频读取，降低与 mpv 核心线程的锁争用。
        for (var count = 0; count < 32 && _session.NextEvent() is { } received; count++)
        {
            switch (received.Id)
            {
                case MpvEvent.FileLoaded:
                    _loading = false;
                    _loaded = true;
                    _pollCounter = 0;
                    break;
                case MpvEvent.PlaybackRestart:
                    // 跳转落帧或恢复播放：立即触发一次快状态同步。
                    _pollCounter = 0;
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
        SyncSwapChain();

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

        var rawPos = _session.GetDouble("time-pos");
        var cacheEnd = _session.GetDouble("demuxer-cache-time");
        var cacheDur = _session.GetDouble("demuxer-cache-duration") ?? 0;
        var seeking = _session.GetFlag("seeking") == true;
        var eof = _session.GetFlag("eof-reached") == true;
        var paused = _session.GetFlag("pause") == true;
        var cachePaused = _session.GetFlag("paused-for-cache") == true;

        // 慢变元数据（时长、分辨率、字幕与解码健康检查）每秒刷新一次，避免高频率争用 mpv 锁。
        var refreshSlow = (_pollCounter++ % (_timer.Interval == FastPollInterval ? 12 : 4)) == 0 || Duration <= 0;
        if (refreshSlow)
        {
            Duration = _session.GetDouble("duration") + _offset ?? Duration;
            Rate = _session.GetDouble("speed") ?? Rate;
            IsMuted = _session.GetFlag("mute") ?? IsMuted;
            VideoSize = ((int)(_session.GetDouble("dwidth") ?? 0), (int)(_session.GetDouble("dheight") ?? 0));
            HasSubtitle = _session.TryGetText("sid") is { } sid && sid != "no" && _session.GetFlag("sub-visibility") != false;
        }
        NetworkThroughput = _session.GetDouble("cache-speed") is { } bytesPerSecond ? bytesPerSecond * 8 : null;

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

            var ready = (landed && (ahead >= _seekPrebufferTargetSeconds || eof)) || elapsed >= 4.5;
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

        if (eof) Status = PlaybackStatusKind.Ended;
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
            var hasVideoTrack = _session.TryGetText("current-tracks/video/id") is not null;
            VideoDecodeIssue = hasVideoTrack && CurrentTime - _offset > DecodeIssueGrace && !paused && _session.GetFlag("vo-configured") == false
                ? "视频解码失败，只有声音。可在「更多」中换用系统内核，或改为服务器转码"
                : null;
        }
    }

    private void SyncSwapChain()
    {
        if (_stopped) return;
        nint current;
        try { current = _session.GetSwapChain(); }
        catch (MpvException) { return; }
        if (current == _attachedSwapChain) return;
        try
        {
            MpvSession.Attach(_panel, current);
            _attachedSwapChain = current;
            if (current != 0) ResizeOutput();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // 面板尚未挂载或窗口正在销毁，下轮轮询或退出时处理。
        }
    }

    /// <summary>把合成尺寸设为面板的物理像素大小；面板尚未布局时跳过。</summary>
    private void ResizeOutput()
    {
        if (_stopped) return;
        var width = (int)Math.Round(_panel.ActualWidth * _panel.CompositionScaleX);
        var height = (int)Math.Round(_panel.ActualHeight * _panel.CompositionScaleY);
        if (width <= 0 || height <= 0) return;
        try { _session.Resize(width, height); }
        catch (MpvException) { /* 输出尚未就绪；下次尺寸变化或绑定交换链时会重设。 */ }
        // VR 着色器里的宽高比来自显示区域，尺寸变了要重建。
        if (_vr is var (layout, view)) SetVrFlatten(layout, view);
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
}
