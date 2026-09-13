using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;
using Vela.Playback;

namespace Vela.App;

/// <summary>固定账号的连续播放窗口；同账号视频线路变化可重建会话，不能更换用户或媒体版本。</summary>
public sealed partial class PlayerWindow : Window
{
    /// <summary>本窗口独占客户端，关闭时释放。</summary>
    private MediaServerClient _client;
    private readonly Guid _accountId;
    /// <summary>窗口固定的本地账号，用于移除账号时结束匹配播放；不随浏览页切换。</summary>
    public Guid AccountId => _accountId;
    private readonly AccountStore _accountStore;
    /// <summary>已明确选择的条目，包含初始续播位置。</summary>
    private MediaItem _item;
    /// <summary>启动前已完成的服务端协商。</summary>
    private PlaybackOffer _offer;
    /// <summary>用户明确选定的媒体版本。</summary>
    private PlaybackSource _source;
    /// <summary>本窗口固定的用户 ID，连续切集不读取主窗口的当前账号。</summary>
    private readonly string _userId;
    private readonly TrackPreferencesStore _trackPreferences;
    /// <summary>本窗口固定的色彩输出配置，切换曲目或单集时沿用。</summary>
    private readonly VideoOutputSettings _videoOutput;
    /// <summary>原生会话，初始化前和关闭后为 null；仅由 UI 线程串行操作。</summary>
    private MpvSession? _player;
    /// <summary>借用的交换链指针，解绑后为零。</summary>
    private nint _attached;
    /// <summary>UI 线程非阻塞事件轮询器。</summary>
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    /// <summary>窗口关闭标志，用于拦截初始化完成后的迟到回调。</summary>
    private bool _closed;
    /// <summary>资源与最终上报已经处理，允许第二次 Close 真正关闭窗口。</summary>
    private bool _canClose;
    /// <summary>起播解析的取消源，关闭窗口时取消网络准备。</summary>
    private readonly CancellationTokenSource _lifetime = new();
    /// <summary>本窗口的暂停意图。</summary>
    private bool _paused;
    /// <summary>提交 loadfile 的时间，用于显示等待时长及限制整个起播过程。</summary>
    private DateTimeOffset _startedAt;
    /// <summary>慢速媒体的起播总预算，单位秒；原生加载错误仍立即报告，不自动重复请求。</summary>
    private const int StartupTimeoutSeconds = 90;
    /// <summary>是否收到 MPV file-loaded 事件。</summary>
    private bool _loaded;
    /// <summary>当前引擎报告的定位能力；尚未加载、切换或释放时为 false，不由媒体扩展名猜测。</summary>
    private bool _canSeek;
    /// <summary>当前起播任务；关闭流程必须等待它归还原生句柄，防止初始化和销毁竞态。</summary>
    private Task _initializationTask = Task.CompletedTask;
    /// <summary>串行的上报链，防止 Progress 越过 Playing 或 Stopped。</summary>
    private Task _reportTask = Task.CompletedTask;
    /// <summary>当前媒体上报尝试状态，统一处理 EOF、切集和关闭的去重。</summary>
    private readonly PlaybackReportState _reportState = new();
    /// <summary>最后实际读取的播放位置，100ns ticks；关闭后用于最终上报。</summary>
    private long _positionTicks;
    /// <summary>上报错误消息，由主界面接收以在播放窗口关闭后仍可见。</summary>
    public event Action<string>? ReportingFailed;

    /// <summary>绑定固定播放身份；构造成功后窗口负责释放客户端。</summary>
    /// <param name="client">已认证且仅供此窗口使用的客户端，禁止与浏览页共用生命周期。</param>
    /// <param name="item">电影、单集或音频；续播 ticks 必须来自本账号。</param>
    /// <param name="offer">该条目的播放协商结果。</param>
    /// <param name="source">用户从 offer 中明确选择的允许直放或转换的版本。</param>
    /// <param name="userId">与独占客户端匹配的固定用户身份。</param>
    /// <param name="accountId">本地账号 ID，用于隔离轨道偏好和核对线路切换，不能使用用户名替代。</param>
    /// <param name="accountStore">账号及线路事实源，用于视频加载失败后的有界恢复。</param>
    /// <param name="audioQueue">可选专辑或歌单完整队列；索引必须对应当前 item。</param>
    /// <param name="videoOutput">播放前选择的目标输出配置，null 使用自动模式。</param>
    public PlayerWindow(MediaServerClient client, MediaItem item, PlaybackOffer offer, PlaybackSource source, string userId, Guid accountId, AccountStore accountStore,
        AudioQueue? audioQueue = null, VideoOutputSettings? videoOutput = null)
    {
        _client = client;
        _accountId = accountId;
        _accountStore = accountStore;
        // 源音乐服务每次打开普通歌曲从零开始；有声书和视频保留本账号续播位置。
        _item = item.Type == "Audio" ? item with { PositionTicks = 0 } : item;
        _offer = offer;
        if (offer.CompatibleAudio && item.Type is not ("Audio" or "AudioBook")) throw new ArgumentException("兼容音频仅支持音频条目。", nameof(offer));
        _source = source;
        _userId = userId;
        _trackPreferences = new TrackPreferencesStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "track-preferences"), accountId);
        _videoOutput = videoOutput ?? new();
        _audioQueue = audioQueue;
        if (audioQueue is not null && audioQueue.Items[audioQueue.Index].Id != item.Id) throw new ArgumentException("音频队列位置与当前条目不一致。", nameof(audioQueue));
        InitializeComponent();
        InitializePlayerChrome();
        // 播放器是独立窗口，显式沿用主程序图标用于任务栏和窗口切换。
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        UpdateMediaTitle();
        LyricsButton.Visibility = item.Type is "Audio" or "AudioBook" ? Visibility.Visible : Visibility.Collapsed;
        SleepButton.Visibility = LyricsButton.Visibility;
        CompatibleAudioButton.Visibility = LyricsButton.Visibility;
        var videoVisibility = LyricsButton.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        FullscreenButton.Visibility = AdjustButton.Visibility = VrButton.Visibility = OutputButton.Visibility = VideoLayoutButton.Visibility = DecodingButton.Visibility = VideoProcessingButton.Visibility = videoVisibility;
        UpdateQueueControls();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 960));
        _timer.Tick += PollPlayback;
        _seekTimer.Tick += CommitSeek;
        _previewTimer.Tick += PreviewTimerTick;
        _sleepClock.Tick += SleepClockTick;
        VideoPanel.CompositionScaleChanged += CompositionScaleChanged;
        AppWindow.Closing += PlayerClosing;
    }

    /// <summary>后台初始化已有 MPV 组件，回到 UI 线程后绑定媒体和轮询；失败在窗口显示。</summary>
    /// <param name="sender">根布局。</param>
    /// <param name="e">首次加载事件。</param>
    private async void PlayerLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= PlayerLoaded;
        if (_closed || _playbackStarted) return;
        try { AcquirePlaybackFocus(); }
        catch (Exception error) { ShowFailure(error); return; }
        _playbackStarted = true;
        InitializeSystemMedia();
        _musicArtworkTask = UpdateMusicPresentationAsync();
        _initializationTask = InitializePlaybackAsync();
        await _initializationTask;
    }

    /// <summary>解析媒体地址并建立共享 MPV 会话；关闭中途完成时主动释放，所有失败显示在窗口。</summary>
    /// <returns>起播命令已提交或失败已显示后完成；关闭流程可安全等待。</returns>
    private async Task InitializePlaybackAsync(bool restoreTracks = true, PreparedEpisode? prepared = null)
    {
        try
        {
            if (!_playbackPreferencesLoaded)
            {
                var cache = await _playbackPreferences.LoadAsync();
                _cacheMiB = cache.Mebibytes; _cacheSeconds = cache.Seconds;
                _seekBackwardSeconds = cache.SeekBackwardSeconds; _seekForwardSeconds = cache.SeekForwardSeconds;
                _skipIntroEnabled = cache.SkipIntroEnabled; _chapterMarkersEnabled = cache.ChapterMarkersEnabled;
                _prefetchEnabled = cache.PrefetchNextEpisodeEnabled;
                _holdSpeed = cache.HoldPlaybackSpeed;
                _subtitleStyle = cache.SubtitleStyle;
                _hardwareDecoding = cache.HardwareDecoding;
                _videoProcessing = cache.VideoProcessing ?? new();
                _startMaximized = cache.StartMaximized;
                _audioDevice = cache.AudioDevice;
                if (!_closed && _startMaximized && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
                UpdateSeekLabels();
                _playbackPreferencesLoaded = true;
            }
            if (restoreTracks) (_offer, _source) = await RestoreRememberedTracksAsync(_item, _offer, _source);
            var uri = prepared?.Uri ?? await _client.ResolvePlaybackStreamAsync(_offer, _source, _item.Type is "Audio" or "AudioBook", _lifetime.Token);
            _playbackUri = uri;
            if (_closed) { if (prepared is not null) await ReleasePreparedEpisodeAsync(prepared); return; }
            var player = prepared?.Player ?? await Task.Run(() => new MpvSession(_videoOutput.CreateOptions()));
            if (_closed) { await Task.Run(player.Dispose); return; }
            _player = player;
            if (prepared?.EncodingStarted == true) _activeEncoding = (_offer, _source);
            _audioDeviceUnavailable = !PlayerAudioOutput.Apply(player, _audioDevice);
            if (prepared is null) player.Command("set", "hwdec", _hardwareDecoding);
            ApplyVideoProcessing();
            ApplyCacheSettings(_cacheMiB, _cacheSeconds);
            CacheStatus.Text = "等待缓存状态";
            // 睡眠计时可能在异步创建引擎期间到期；加载前设置 pause，避免新曲目短暂出声。
            _paused = _sleepPauseRequested || _resumePaused || _focusSuspended || _audioDeviceUnavailable;
            if (_paused) player.Command("set", "pause", "yes");
            ResizeVideo();
            // URL 只交给库函数，不经过命令行、shell 或日志；MPV 不加载用户脚本。
            if (_client.GetPlaybackMethod(_offer, _source) != PlaybackMethod.DirectPlay) _activeEncoding = (_offer, _source);
            if (prepared is null) player.Command("loadfile", uri.AbsoluteUri);
            else
            {
                OnMediaLoaded();
                player.Command("set", "pause", _paused ? "yes" : "no");
            }
            _startedAt = DateTimeOffset.UtcNow;
            _timer.Start();
        }
        catch (Exception error) { ShowFailure(error); }
    }

    private void OnMediaLoaded()
    {
        if (_player is null) return;
        _loaded = true;
        if (_item.PositionTicks > 0)
            _player.Command("seek", (_item.PositionTicks / 10_000_000d).ToString(CultureInfo.InvariantCulture), "absolute+exact");
        PauseButton.IsEnabled = true;
        TracksButton.IsEnabled = AdjustButton.IsEnabled = ChaptersButton.IsEnabled = true;
        ApplyPlaybackControls();
        ApplyVideoLayout();
        UpdateQueueControls();
        PlaybackStatus.IsOpen = false;
        if (_audioDeviceUnavailable) ShowQueueStatus(AudioDeviceUnavailableMessage, InfoBarSeverity.Warning);
        ApplyServerDefaultTracks();
        ApplySubtitleStyle();
        BeginNextEpisodePrefetch();
    }

    /// <summary>轮询 MPV 并绑定真实交换链，媒体加载后恢复进度；错误停止轮询但保留窗口信息。</summary>
    /// <param name="sender">UI 定时器。</param>
    /// <param name="e">Tick 事件。</param>
    private void PollPlayback(object? sender, object e)
    {
        if (_closed || _player is null) return;
        try
        {
            for (var count = 0; count < 64; count++)
            {
                var id = _player.PollEvent();
                if (id == 0) break;
                if (id == 8)
                {
                    OnMediaLoaded();
                }
                if (id == 17) ApplyVideoLayout();
            }
            if (_videoLayoutPending) ApplyVideoLayout();
            var swapChain = _player.GetSwapChain();
            if (swapChain != 0 && swapChain != _attached)
            {
                MpvSession.Attach(VideoPanel, swapChain);
                _attached = swapChain;
            }
            if (!_loaded)
            {
                // 连接和容器探测可能尚无可读位置，显示等待过程而不是把黑屏当作正在播放。
                var elapsedSeconds = (int)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds;
                if (elapsedSeconds >= StartupTimeoutSeconds) throw new TimeoutException("媒体起播超时。");
                PlaybackStatus.IsOpen = true;
                PlaybackStatus.Message = elapsedSeconds < 30 ? $"正在加载媒体… {elapsedSeconds} 秒"
                    : $"媒体响应较慢，仍在等待加载… {elapsedSeconds} / {StartupTimeoutSeconds} 秒";
            }
            if (_player.GetPosition() is { } seconds)
            {
                UpdateCacheStatus();
                var seekState = ReadSeekState();
                _canSeek = _loaded && seekState.Available;
                SeekAvailability.Text = seekState.FullSeek ? "" : _canSeek ? "可在已缓存区间内跳转" : "正在等待可定位数据";
                // 完整可定位时释放提示行高度，受限状态仍向用户说明可用范围。
                SeekAvailability.Visibility = seekState.FullSeek ? Visibility.Collapsed : Visibility.Visible;
                RewindButton.IsEnabled = ForwardButton.IsEnabled = _canSeek && !_switchingEpisode;
                _paused = _player.GetText("pause") == "yes";
                UpdatePauseAppearance(_player.GetText("eof-reached") == "yes", _paused);
                _positionTicks = checked((long)(Math.Max(0, seconds) * 10_000_000));
                var duration = _player.GetText("duration");
                if (double.TryParse(duration, CultureInfo.InvariantCulture, out var total) && total > 0)
                {
                    _syncingPosition = true;
                    try
                    {
                        Position.Maximum = total;
                        Position.IsEnabled = _canSeek && !_switchingEpisode;
                        if (!_seekTimer.IsEnabled) Position.Value = Math.Clamp(seconds, 0, total);
                    }
                    finally { _syncingPosition = false; }
                }
                else Position.IsEnabled = false;
                PositionText.Text = FormatPlaybackTime(seconds);
                DurationText.Text = double.IsFinite(total) && total > 0 ? FormatPlaybackTime(total) : "–:––";
                ObserveTrakt(seconds, total, _paused, _player.GetText("eof-reached") == "yes");
                if (LyricsPanel.Visibility == Visibility.Visible && _lyrics is not null) CurrentLyric.Text = _lyrics.At(_positionTicks);
                UpdateSkipSegment(double.IsFinite(total) && total > 0 ? checked((long)(total * 10_000_000)) : null);
                // 上一次上报完成后才能排入下一次；只使用实际媒体时钟，不把点击播放当作已播放。
                if (_loaded && _reportTask.IsCompleted)
                {
                    var eventName = _reportState.Observe(_player.GetText("eof-reached") == "yes", DateTimeOffset.UtcNow);
                    if (eventName is not null) _reportTask = ReportAsync(eventName, _positionTicks, _paused);
                }
                // 切集必须在本轮进度入队之后，避免同步完成的准备流程让旧 Progress 越过 Stopped。
                CheckEpisodeEnd();
            }
            if (_loaded && !_switchingEpisode) _lastPlaybackTracks = (_item.Id, CurrentSourceTracks());
            UpdateSystemMedia();
        }
        catch (Exception error)
        {
            ShowFailure(error);
            if (CanRecoverLoading(error) && _recoveryTask.IsCompleted) _recoveryTask = RecoverVideoLoadAsync();
        }
    }

    /// <summary>暂停、继续或重播当前版本，不切换客户端或媒体源；结束状态优先解释为重新播放。</summary>
    /// <param name="sender">暂停按钮。</param>
    /// <param name="e">点击事件。</param>
    private void PauseClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            SetPaused(_player?.GetText("eof-reached") != "yes" && !_paused);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>按保存的后退间隔跳转，未知位置时由 MPV 报错。</summary>
    /// <param name="sender">后退按钮。</param>
    /// <param name="e">点击事件。</param>
    private void RewindClicked(object sender, RoutedEventArgs e) => SeekRelative(-_seekBackwardSeconds);

    /// <summary>按保存的前进间隔跳转，超出时长由 MPV 限制。</summary>
    /// <param name="sender">前进按钮。</param>
    /// <param name="e">点击事件。</param>
    private void ForwardClicked(object sender, RoutedEventArgs e) => SeekRelative(_seekForwardSeconds);

    /// <summary>按秒数相对跳转；关闭、切换或引擎不可定位时不发命令，成功提交后请求进度上报。</summary>
    /// <param name="seconds">正数前进、负数后退，单位秒。</param>
    private void SeekRelative(int seconds)
    {
        if (!_loaded || _closed || _switchingEpisode || !_canSeek) return;
        try
        {
            if (_player?.GetPosition() is { } current) SeekTo(Math.Max(0, current + seconds));
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>使用 Windows presenter 切换全屏；关闭保持标准窗口行为。</summary>
    /// <param name="sender">全屏按钮。</param>
    /// <param name="e">点击事件。</param>
    private void FullscreenClicked(object sender, RoutedEventArgs e) => SetPlayerPresenter(
        AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);

    /// <summary>面板尺寸改变时同步真实像素尺寸。</summary>
    /// <param name="sender">视频面板。</param>
    /// <param name="e">尺寸变化。</param>
    private void VideoSizeChanged(object sender, SizeChangedEventArgs e)
    {
        try { ResizeVideo(); } catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>DPI 合成比例改变时同步逆缩放矩阵，避免裁切。</summary>
    /// <param name="sender">视频面板。</param>
    /// <param name="args">合成变化通知。</param>
    private void CompositionScaleChanged(SwapChainPanel sender, object args)
    {
        try { ResizeVideo(); } catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>复用已验证 MPV 缩放路径；布局未就绪时等待下一次尺寸事件。</summary>
    private void ResizeVideo()
    {
        if (_player is null || VideoPanel.ActualWidth <= 0 || VideoPanel.ActualHeight <= 0) return;
        // 全景鼠标拖动保存开始时的视口尺寸；缩放窗口后应重新按下鼠标。
        EndHoldSpeed();
        _player.Resize(Math.Max(1, (int)Math.Round(VideoPanel.ActualWidth * VideoPanel.CompositionScaleX)),
            Math.Max(1, (int)Math.Round(VideoPanel.ActualHeight * VideoPanel.CompositionScaleY)));
        if (_attached != 0) MpvSession.UpdateCompositionScale(VideoPanel, _attached);
        ApplyVideoLayout();
    }

    /// <summary>显示脱敏失败并停止定时器；不展示媒体 URL 或库函数原始错误正文。</summary>
    /// <param name="error">原始错误，只显示类型。</param>
    private void ShowFailure(Exception error)
    {
        EndHoldSpeed(restore: false);
        if (_controlsLocked) SetControlsLocked(false);
        StopSleepTimer();
        _timer.Stop();
        _seekTimer.Stop();
        if (_closed) return;
        _loaded = _canSeek = false;
        _prefetchCancellation?.Cancel();
        ReleaseCachedPrefetch();
        _traktTask = PauseFailedTraktAsync(_traktTask);
        RewindButton.IsEnabled = ForwardButton.IsEnabled = false;
        PauseButton.IsEnabled = Position.IsEnabled = TracksButton.IsEnabled = AdjustButton.IsEnabled = ChaptersButton.IsEnabled = false;
        SkipSegmentButton.Visibility = Visibility.Collapsed;
        UpdateQueueControls();
        PlaybackStatus.IsOpen = true;
        PlaybackStatus.Severity = InfoBarSeverity.Error;
        PlaybackStatus.IsClosable = false;
        var reason = error switch
        {
            MpvException { ErrorCode: -13 } => "媒体加载失败",
            MpvException { ErrorCode: -14 } => "音频输出初始化失败",
            MpvException { ErrorCode: -15 } => "视频输出初始化失败",
            MpvException { ErrorCode: -16 } => "没有可播放的音视频轨道",
            MpvException { ErrorCode: -17 } => "无法识别媒体格式",
            TimeoutException => $"媒体在 {StartupTimeoutSeconds} 秒内未完成加载，请检查媒体连接或尝试较低画质",
            _ => $"播放失败（{error.GetType().Name}）"
        };
        PlaybackStatus.Message = reason + "。请关闭播放窗口后重试。";
        // 失败后停止音视频推进，不能只停 UI 定时器而让媒体在后台继续播放。
        var player = _player;
        if (_attached != 0) { MpvSession.Attach(VideoPanel, 0); _attached = 0; }
        _player = null;
        UpdateSystemMedia();
        if (player is not null) _releaseTask = Task.Run(player.Dispose);
        if (_activeEncoding is not null) _encodingStopTask = StopActiveEncodingAsync(_releaseTask);
    }

    /// <summary>失败后启动的原生释放任务，关闭时必须等待。</summary>
    private Task _releaseTask = Task.CompletedTask;

    /// <summary>串行调用服务端上报；失败明确通知窗口与主界面，不把失败变成同步成功。</summary>
    /// <param name="eventName">Playing、Progress 或 Stopped。</param>
    /// <param name="ticks">实际播放位置，100ns ticks。</param>
    /// <param name="paused">提交时的暂停快照。</param>
    /// <returns>服务确认或已显示失败后完成；不会自动重试写操作。</returns>
    private async Task ReportAsync(string eventName, long ticks, bool paused)
    {
        try { await _client.ReportPlaybackAsync(_offer, _source, eventName, ticks, paused, _canSeek, CancellationToken.None); }
        catch (Exception error)
        {
            var message = $"播放进度同步失败（{error.GetType().Name}），服务器可能未保存当前位置。";
            if (!_closed)
            {
                PlaybackStatus.IsOpen = true;
                PlaybackStatus.Severity = InfoBarSeverity.Warning;
                PlaybackStatus.Message = message;
            }
            ReportingFailed?.Invoke(message);
            // 最后一个窗口正在关闭时仍保留可检查的失败记录；只写阶段和异常类型，不写账号、媒体或 URL。
            var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
            System.IO.Directory.CreateDirectory(directory);
            await System.IO.File.AppendAllTextAsync(System.IO.Path.Combine(directory, "playback-errors.log"),
                $"{DateTimeOffset.UtcNow:O} {eventName} {error.GetType().Name}{Environment.NewLine}");
        }
    }

    /// <summary>延迟原生窗口关闭，保证解绑、引擎销毁和最终进度上报完成后才退出最后一个窗口。</summary>
    /// <param name="sender">当前 AppWindow。</param>
    /// <param name="e">可取消的关闭事件；清理完成后的第二次关闭放行。</param>
    private async void PlayerClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_canClose) return;
        e.Cancel = true;
        if (_closed) return;
        _closed = true;
        UpdateDisplayRequest(false);
        try { _player?.Command("set", "pause", "yes"); PlaybackFocus.Release(this); }
        catch (Exception error) { ReportingFailed?.Invoke($"关闭前暂停播放失败（{error.GetType().Name}）。"); }
        EndHoldSpeed(restore: false);
        _chromeTimer.Stop();
        StopSleepTimer();
        ReleaseSystemMedia();
        _lifetime.Cancel();
        StopPreview();
        _timer.Stop();
        _seekTimer.Stop();
        VideoPanel.CompositionScaleChanged -= CompositionScaleChanged;
        try
        {
            if (_attached != 0) { MpvSession.Attach(VideoPanel, 0); _attached = 0; }
        }
        catch (Exception error)
        {
            ReportingFailed?.Invoke($"播放窗口解绑失败（{error.GetType().Name}）。");
        }
        finally
        {
            try
            {
                await _initializationTask;
                await _recoveryTask;
                await _routeTask;
                await _transitionTask;
                await _trackSaveTask;
                await _vrTask;
                await _monitorBrightnessTask;
                await _lyricsTask;
                await _musicArtworkTask;
                await _previewTask;
                var player = _player;
                _player = null;
                if (player is not null) await Task.Run(player.Dispose);
                await _releaseTask;
                await _reportTask;
                if (_reportState.Stop()) await ReportAsync("Stopped", _positionTicks, _paused);
                DeleteVrFiles();
            }
            catch (Exception error) { ReportingFailed?.Invoke($"播放资源释放失败（{error.GetType().Name}）。"); }
            finally
            {
                // 即使上面的进度或原生清理失败，也必须尝试停止已发起的服务器编码。
                await FinishTraktAsync();
                await _encodingStopTask;
                await StopActiveEncodingAsync(_releaseTask);
                await _prefetchReleaseTask;
                await DrainPrefetchAsync(discard: true);
                _prefetchCancellation?.Dispose();
                _client.Dispose();
                UpdateDisplayRequest(false);
                PlaybackFocus.Release(this);
                _lifetime.Dispose();
                _canClose = true;
                Close();
            }
        }
    }
}
