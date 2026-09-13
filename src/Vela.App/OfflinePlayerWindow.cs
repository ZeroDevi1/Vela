using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Vela.Domain;
using Vela.Infrastructure;
using Vela.Playback;

namespace Vela.App;

/// <summary>已下载文件的独立播放器，无服务器客户端、认证信息或播放上报。</summary>
public sealed partial class OfflinePlayerWindow : Window
{
    private readonly DownloadTask _task;
    private readonly DownloadQueue _queue;
    private Task<bool> _positionSave = Task.FromResult(true);
    private DateTimeOffset _lastPositionSave;
    private bool _discardPositionOnClose;
    private readonly SwapChainPanel _video = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly UserControl _videoInput = new() { IsTabStop = true };
    private readonly InfoBar _status = new() { IsOpen = true, Message = "正在读取本地文件…" };
    private readonly Slider _position = new() { Minimum = 0, Maximum = 1, IsEnabled = false };
    private readonly TextBlock _clock = new() { Text = "0:00", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _pause = new() { Content = "暂停", IsEnabled = false };
    private readonly Button _rewind = new() { Content = "后退 10 秒", IsEnabled = false };
    private readonly Button _forward = new() { Content = "前进 10 秒", IsEnabled = false };
    private int _seekBackwardSeconds = 10, _seekForwardSeconds = 10;
    private readonly ComboBox _speedChoice;
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Value = 100, StepFrequency = 1, Width = 120, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private MpvSession? _player;
    private FileStream? _file;
    private nint _attached;
    private bool _closed, _syncing, _loaded;
    private bool _focusSuspended;
    private bool _failed;
    private bool _audioDeviceUnavailable;
    private VideoProcessingSettings _videoProcessing = new();
    private double? _lastKnownPosition;
    private bool _lastKnownEnded;
    private StackPanel? _transportControls;
    private DateTimeOffset _started;
    private Task _initialization = Task.CompletedTask;
    private bool _initializationStarted;
    private readonly Grid _root;

    public OfflinePlayerWindow(DownloadTask task, DownloadQueue queue)
    {
        _task = task;
        _queue = queue;
        Title = $"{task.Name} · 离线播放";
        _root = new Grid { RequestedTheme = ElementTheme.Dark, Background = new SolidColorBrush(Microsoft.UI.Colors.Black), RowSpacing = 8 };
        _root.RowDefinitions.Add(new());
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _videoInput.Content = _video;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_videoInput, "离线播放画面，空格暂停，方向键跳转，F 全屏");
        _videoInput.Tapped += (_, _) => { if (_controlsLocked) _unlockControls.Focus(FocusState.Pointer); else _videoInput.Focus(FocusState.Pointer); };
        _root.Children.Add(_videoInput);
        _root.Children.Add(_unlockControls);
        _unlockControls.Click += (_, _) => SetControlsLocked(false);
        _root.KeyDown += PlayerKeyDown;
        Grid.SetRow(_status, 1); _root.Children.Add(_status);
        _position.Margin = new Thickness(16, 0, 16, 0); Grid.SetRow(_position, 2); _root.Children.Add(_position);
        var controls = _transportControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(16, 0, 16, 12) };
        var mini = new Button { Content = "画中画 / 还原" };
        mini.Click += (_, _) => ToggleMiniPlayer();
        ToolTipService.SetToolTip(mini, "画中画（M）；Esc 返回普通窗口");
        controls.Children.Add(mini);
        controls.Children.Add(_pause);
        var controlLock = new Button { Content = "锁定控制" };
        controlLock.Click += (_, _) => SetControlsLocked(true);
        ToolTipService.SetToolTip(controlLock, "锁定控制（L）；L 或 Esc 解锁");
        controls.Children.Add(controlLock);
        controls.Children.Add(_rewind); controls.Children.Add(_forward);
        _rewind.Click += (_, _) => Execute(() => SeekRelative(-_seekBackwardSeconds));
        _forward.Click += (_, _) => Execute(() => SeekRelative(_seekForwardSeconds));
        var speed = _speedChoice = new ComboBox { ItemsSource = new[] { "0.5", "0.75", "1", "1.25", "1.5", "2", "3", "4" }, SelectedIndex = 2, Width = 85 };
        ToolTipService.SetToolTip(speed, "播放倍速");
        controls.Children.Add(speed);
        controls.Children.Add(new TextBlock { Text = "音量", VerticalAlignment = VerticalAlignment.Center });
        controls.Children.Add(_volume);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_volume, "播放器音量，百分比");
        ToolTipService.SetToolTip(_volume, "播放器音量（0–100%），不改变 Windows 系统音量");
        _volume.ValueChanged += (_, e) => Execute(() => _player!.Command("set", "volume", e.NewValue.ToString(CultureInfo.InvariantCulture)));
        var tracks = new Button { Content = "音轨 / 字幕" };
        tracks.Click += ShowTracks; controls.Children.Add(tracks);
        var chapters = new Button { Content = "章节" };
        chapters.Click += ChaptersClicked; controls.Children.Add(chapters);
        var audioOutput = new Button { Content = "音频输出" };
        audioOutput.Click += async (_, _) => await ShowAudioOutputAsync(); controls.Children.Add(audioOutput);
        var brightness = new Button { Content = "显示器亮度" };
        brightness.Click += MonitorBrightnessClicked; controls.Children.Add(brightness);
        var layout = new Button { Content = "画面大小", Visibility = task.MediaType is "Audio" or "AudioBook" ? Visibility.Collapsed : Visibility.Visible };
        layout.Click += VideoLayoutClicked; controls.Children.Add(layout);
        var full = new Button { Content = "全屏" };
        full.Click += (_, _) => ToggleFullscreen();
        ToolTipService.SetToolTip(full, "全屏（F）；Esc 返回窗口");
        controls.Children.Add(full); controls.Children.Add(_clock);
        var scroll = new ScrollViewer { Content = controls, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 3); _root.Children.Add(scroll);
        Content = _root;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 750));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        _pause.Click += (_, _) => TogglePause();
        ToolTipService.SetToolTip(_pause, "播放 / 暂停（空格）");
        ToolTipService.SetToolTip(_rewind, "后退（←）");
        ToolTipService.SetToolTip(_forward, "前进（→）");
        speed.SelectionChanged += (_, _) => Execute(() =>
        {
            _player!.Command("set", "speed", (string)speed.SelectedItem);
            if (_task.MediaType is not ("Audio" or "AudioBook"))
                foreach (var (name, value) in _videoProcessing.CreateMotionOptions(Convert.ToDouble(speed.SelectedItem, CultureInfo.InvariantCulture))) _player.Command("set", name, value);
        });
        _position.ValueChanged += (_, e) => { if (!_syncing && _loaded && !_controlsLocked) Execute(() => _player!.Command("seek", e.NewValue.ToString(CultureInfo.InvariantCulture), "absolute+exact")); };
        _video.SizeChanged += (_, _) => Execute(Resize);
        _video.CompositionScaleChanged += (_, _) => Execute(Resize);
        _root.Loaded += RootLoaded;
        _timer.Tick += (_, _) => Poll();
        AppWindow.Closing += Closing;
    }

    private async void RootLoaded(object sender, RoutedEventArgs args)
    {
        // Loaded 可重复触发；必须在赋值前拦截，不能用第二个任务覆盖关闭流程正在等待的任务。
        if (_closed || _initializationStarted) return;
        _initializationStarted = true;
        _initialization = InitializeAsync();
        await _initialization;
    }

    private async Task InitializeAsync()
    {
        try
        {
            _file = DownloadLocalFile.OpenRead(_task);
            AcquirePlaybackFocus();
            InitializeSystemMedia();
            var preferences = await new PlaybackPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "playback-cache.json")).LoadAsync();
            if (_closed) return;
            _seekBackwardSeconds = preferences.SeekBackwardSeconds;
            _seekForwardSeconds = preferences.SeekForwardSeconds;
            _rewind.Content = $"后退 {_seekBackwardSeconds} 秒";
            _forward.Content = $"前进 {_seekForwardSeconds} 秒";
            if (preferences.StartMaximized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.Maximize();
            var output = _task.MediaType is "Audio" or "AudioBook" ? null : (preferences.VideoOutput ?? new()).CreateOptions();
            var player = await Task.Run(() => new MpvSession(output, localFilesOnly: true));
            if (_closed) { player.Dispose(); return; }
            _player = player;
            _audioDeviceUnavailable = !PlayerAudioOutput.Apply(player, preferences.AudioDevice);
            if (_focusSuspended) player.Command("set", "pause", "yes");
            player.Command("set", "hwdec", preferences.HardwareDecoding);
            // 引擎创建前也允许选择倍速；起播读取最新选择，不能让界面与实际速度分离。
            var selectedSpeed = Convert.ToDouble(_speedChoice.SelectedItem, CultureInfo.InvariantCulture);
            player.Command("set", "speed", selectedSpeed.ToString(CultureInfo.InvariantCulture));
            // 与倍速一样，以引擎就绪时的控件值为准，保留初始化期间的用户调整。
            player.Command("set", "volume", _volume.Value.ToString(CultureInfo.InvariantCulture));
            _videoProcessing = preferences.VideoProcessing ?? new();
            foreach (var (name, value) in _videoProcessing.CreateOptions()) player.Command("set", name, value);
            if (_task.MediaType is not ("Audio" or "AudioBook"))
                foreach (var (name, value) in _videoProcessing.CreateMotionOptions(selectedSpeed)) player.Command("set", name, value);
            player.Command("set", "cache", "yes");
            player.Command("set", "cache-on-disk", "no");
            player.Command("set", "demuxer-max-bytes", (preferences.Mebibytes * 1024L * 1024).ToString(CultureInfo.InvariantCulture));
            player.Command("set", "demuxer-max-back-bytes", (preferences.Mebibytes * 1024L * 1024 / 4).ToString(CultureInfo.InvariantCulture));
            player.Command("set", "cache-secs", preferences.Seconds.ToString(CultureInfo.InvariantCulture));
            if (preferences.SubtitleStyle is { } subtitles)
                foreach (var (name, value) in subtitles) player.Command("set", name, value);
            Resize();
            _player.Command("loadfile", Path.GetFullPath(_task.CompletedPath));
            _started = DateTimeOffset.UtcNow; _timer.Start();
        }
        catch { Fail("无法打开本地下载。请检查文件、目录、播放偏好及播放组件。"); }
    }

    private void Poll()
    {
        Execute(() =>
        {
            for (var i = 0; i < 64; i++)
            {
                var id = _player!.PollEvent();
                if (id == 0) break;
                if (id == 8)
                {
                    _loaded = true; _pause.IsEnabled = true; _status.IsOpen = _systemMediaWarning || _audioDeviceUnavailable;
                    if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(_root.XamlRoot) is null) _videoInput.Focus(FocusState.Programmatic);
                    if (_audioDeviceUnavailable)
                    {
                        _status.Severity = InfoBarSeverity.Warning;
                        _status.Message = "保存的音频设备当前不可用，播放已暂停。请选择音频输出；直接继续将使用默认输出。";
                    }
                    if (_task.OfflinePositionTicks > 0)
                        _player.Command("seek", (_task.OfflinePositionTicks / (double)TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture), "absolute+exact");
                }
            }
            var swap = _player!.GetSwapChain();
            if (swap != 0 && swap != _attached) { MpvSession.Attach(_video, swap); _attached = swap; }
            if (!_loaded && DateTimeOffset.UtcNow - _started > TimeSpan.FromSeconds(30)) throw new TimeoutException();
            var observedPosition = _player.GetPosition();
            if (observedPosition is { } observed && double.IsFinite(observed) && observed >= 0) _lastKnownPosition = observed;
            _lastKnownEnded = _player.GetText("eof-reached") == "yes";
            var seconds = observedPosition ?? _lastKnownPosition ?? 0;
            var total = double.TryParse(_player.GetText("duration"), CultureInfo.InvariantCulture, out var duration) && double.IsFinite(duration) && duration > 0 ? duration : 0;
            _syncing = true;
            try { _position.Maximum = Math.Max(1, total); _position.Value = Math.Clamp(seconds, 0, _position.Maximum); }
            finally { _syncing = false; }
            _position.IsEnabled = _loaded && total > 0 && _player.GetText("seekable") == "yes";
            _rewind.IsEnabled = _forward.IsEnabled = _position.IsEnabled;
            if (_videoLayoutPending) ApplyVideoLayout();
            _pause.Content = _player.GetText("pause") == "yes" ? "播放" : "暂停";
            _clock.Text = $"{TimeSpan.FromSeconds(seconds):h\\:mm\\:ss} / {TimeSpan.FromSeconds(total):h\\:mm\\:ss}";
            UpdateSystemMedia();
            if (_loaded && _positionSave.IsCompleted && DateTimeOffset.UtcNow - _lastPositionSave >= TimeSpan.FromSeconds(5))
            {
                _lastPositionSave = DateTimeOffset.UtcNow;
                _positionSave = SavePositionAsync();
            }
        });
    }

    private async Task<bool> SavePositionAsync()
    {
        if (!_loaded) return true;
        try
        {
            var seconds = _player?.GetPosition() ?? _lastKnownPosition;
            if (seconds is null || !double.IsFinite(seconds.Value) || seconds < 0) return true;
            var ticks = checked((long)(seconds.Value * TimeSpan.TicksPerSecond));
            await _queue.SaveOfflinePositionAsync(_task.Id, ticks, _player is null ? _lastKnownEnded : _player.GetText("eof-reached") == "yes");
            return true;
        }
        catch
        {
            _status.IsOpen = true; _status.Severity = InfoBarSeverity.Warning;
            _status.Message = "本地观看进度保存失败，播放仍可继续。请检查下载记录是否存在及存储是否可写。";
            return false;
        }
    }

    private void Resize()
    {
        if (_video.ActualWidth <= 0 || _video.ActualHeight <= 0) return;
        _player!.Resize(Math.Max(1, (int)(_video.ActualWidth * _video.CompositionScaleX)), Math.Max(1, (int)(_video.ActualHeight * _video.CompositionScaleY)));
        if (_attached != 0) MpvSession.UpdateCompositionScale(_video, _attached);
        ApplyVideoLayout();
    }
    private void Execute(Action action)
    {
        if (_closed || _failed || _player is null) return;
        try { action(); } catch { Fail("本地播放操作失败。请重新打开文件或检查播放组件。"); }
    }
    private void Fail(string message)
    {
        _failed = true;
        if (_controlsLocked) SetControlsLocked(false);
        UpdateDisplayRequest(false);
        ReleaseSystemMedia();
        _timer.Stop();
        _pause.IsEnabled = _position.IsEnabled = false;
        if (_transportControls is { } controls)
            foreach (var control in controls.Children.OfType<Control>()) control.IsEnabled = false;
        var stopped = false;
        try { _player?.Command("set", "pause", "yes"); stopped = true; }
        catch
        {
            // 暂停失败时释放引擎；保留文件租约与最后有效位置，关闭仍可保存进度。
            try
            {
                if (_attached != 0) MpvSession.Attach(_video, 0);
                _attached = 0;
                _player?.Dispose(); _player = null;
                stopped = true;
            }
            catch { message += " 无法暂停或释放播放器，请再次关闭窗口。"; }
        }
        if (stopped) { _focusSuspended = true; PlaybackFocus.Release(this); }
        _status.IsOpen = true; _status.Severity = InfoBarSeverity.Error; _status.Message = message;
    }

    private async void Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        await TryCloseAsync();
    }

    /// <summary>先完成位置保存再释放播放器；保存失败首次保留窗口供用户重试或再次关闭。</summary>
    public async Task<bool> TryCloseAsync()
    {
        if (_closed) return false;
        try { _player?.Command("set", "pause", "yes"); }
        catch { Fail("无法暂停本地播放，窗口已保留，请再次关闭。"); return false; }
        PlaybackFocus.Release(this);
        _focusSuspended = true;
        _closed = true; _timer.Stop();
        _monitorBrightnessCancellation?.Cancel();
        _videoLayoutCancellation?.Cancel();
        UpdateSystemMedia();
        await _initialization;
        await _monitorBrightnessTask;
        await _videoLayoutTask;
        await _positionSave;
        if (!await SavePositionAsync() && !_discardPositionOnClose)
        {
            _discardPositionOnClose = true; _closed = false;
            if (!_failed) _timer.Start();
            _status.Message = "观看进度未保存。再次关闭将退出并保留上次成功保存的位置。";
            return false;
        }
        try
        {
            if (_attached != 0) MpvSession.Attach(_video, 0);
            _attached = 0; _player?.Dispose(); _player = null; _file?.Dispose(); _file = null;
        }
        catch { _closed = false; Fail("释放本地播放器失败，请再次关闭窗口。"); return false; }
        UpdateDisplayRequest(false);
        ReleaseSystemMedia();
        AppWindow.Closing -= Closing; Close();
        return true;
    }

    private void AcquirePlaybackFocus()
    {
        var retained = PlaybackFocus.Owns(this) && !_focusSuspended;
        PlaybackFocus.Acquire(this, () =>
        {
            _player?.Command("set", "pause", "yes");
            Interlocked.Increment(ref _focusRevision);
            _focusSuspended = true;
            UpdateSystemMedia();
        });
        if (!retained) Interlocked.Increment(ref _focusRevision);
        _focusSuspended = false;
        UpdateSystemMedia();
    }
}
