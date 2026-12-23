using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;

namespace Vela.Player;

/// <summary>手势 / 快捷键过程中的居中提示。拖动进度不走 HUD，由 <see cref="PlayerController.ScrubTime"/> 驱动专门的预览指示。</summary>
public abstract record PlayerHud
{
    public sealed record Brightness(double Level) : PlayerHud;
    public sealed record Volume(double Level, bool Muted = false) : PlayerHud;
    public sealed record Speed(double Rate) : PlayerHud;
    public sealed record Skip(double Seconds) : PlayerHud;
    /// <summary>一次性操作反馈，例如切换画面比例。</summary>
    /// <param name="Glyph">Segoe Fluent Icons 字形。</param>
    public sealed record Message(string Text, string Glyph) : PlayerHud;
}

/// <summary>「下一集」提示卡的内容。</summary>
/// <param name="Countdown">剩余秒数；null 表示不自动播放，只显示按钮。</param>
/// <param name="Heading">卡片标题，例如「下一集」。</param>
public sealed record UpNextInfo(string Title, string? Subtitle, Uri? ImageUrl, int? Countdown = null, string Heading = "下一集");

/// <summary>
/// 播放界面的状态机：控制层显隐、手势反馈、锁定、倍速、画面比例、拖动进度与「下一集」提示。
/// 内核相关状态从 <see cref="Engine"/> 读取。只能在 UI 线程使用（延时回调依赖 UI 同步上下文回到该线程）。
/// 生命周期：随播放会话创建，<see cref="Shutdown"/> 后不再可用。
/// </summary>
public sealed partial class PlayerController(IPlaybackEngine engine, PlayerPreferences preferences) : ObservableObject
{
    public const string GlyphZoom = "";
    public const string GlyphRotate = "";
    public const string GlyphAspect = "";
    public const string GlyphInfo = "";

    /// <summary>当前内核。会话可在起播前或失败重试时替换（mpv ↔ 系统），画面元素按实例重建。</summary>
    [ObservableProperty] public partial IPlaybackEngine Engine { get; private set; } = engine;
    [ObservableProperty] public partial PlaybackSource? Source { get; private set; }
    public PlayerPreferences Preferences { get; } = preferences;

    [ObservableProperty] public partial bool ControlsVisible { get; private set; } = true;
    [ObservableProperty] public partial PlayerHud? Hud { get; private set; }
    [ObservableProperty] public partial bool IsLocked { get; set; }
    [ObservableProperty] public partial VideoGravity Gravity { get; private set; }
    /// <summary>画面顺时针旋转的 90° 次数（0...3），用于方向标记错误的片源。</summary>
    [ObservableProperty] public partial int QuarterTurns { get; private set; }
    /// <summary>画面缩放倍率（1 为原始大小）。</summary>
    [ObservableProperty] public partial double ZoomScale { get; private set; } = 1;
    /// <summary>缩放后的平移量，以画面宽 / 高为 1 的比例。</summary>
    public (double X, double Y) ZoomOffset { get; private set; }

    /// <summary>片头 / 片尾区段（按起点排序）。</summary>
    [ObservableProperty] public partial IReadOnlyList<PlaybackSegment> Segments { get; set; } = [];
    /// <summary>由应用绘制的文本字幕；null 表示关闭，或字幕由内核渲染 / 已由服务器烧录进画面。</summary>
    [ObservableProperty] public partial SubtitleTrack? SubtitleTrack { get; set; }
    /// <summary>「下一集」提示；非 null 时显示卡片。</summary>
    [ObservableProperty] public partial UpNextInfo? UpNext { get; private set; }
    /// <summary>拖动进度时的预览位置（秒）；非 null 时进度条显示预览值，松手才执行跳转。</summary>
    [ObservableProperty] public partial double? ScrubTime { get; private set; }
    /// <summary>本次拖动开始时的位置，用于显示偏移量。</summary>
    public double ScrubOrigin { get; private set; }

    /// <summary>用户点击「下一集」或倒计时结束时调用，由播放会话负责切换。</summary>
    public Action? OnPlayNext { get; set; }
    /// <summary>切换到上一集时调用。</summary>
    public Action? OnPlayPrevious { get; set; }
    /// <summary>请求关闭播放器时调用。</summary>
    public Action? OnRequestClose { get; set; }
    /// <summary>拖动进度时请求某一时刻的预览帧（秒）；由会话按播放方式提供。</summary>
    public Action<double>? OnScrubPreview { get; set; }
    /// <summary>
    /// 定位拦截：返回 true 表示会话已自行处理（如转码流定位到尚未转码的位置时重新选流），控制器不再让内核定位。
    /// </summary>
    public Func<double, bool>? SeekInterceptor { get; set; }

    /// <summary>用户关闭过的「下一集」提示不再自动弹出，直到切换条目。</summary>
    private bool _upNextDismissed;
    private CancellationTokenSource? _upNextTimer;
    private CancellationTokenSource? _hideTimer;
    private CancellationTokenSource? _hudTimer;
    /// <summary>上次安排自动隐藏时的系统毫秒计数，用于节流高频 PointerMoved 避免重复分配计时器。</summary>
    private long _lastAutoHideScheduledTick;
    /// <summary>菜单等弹出层打开期间固定显示控制层（自动隐藏会连带关闭菜单）；计数成对增减。</summary>
    private int _pinCount;
    private double _rateBeforeHold = 1;
    private bool _holdingSpeed;

    public VideoTransform Transform => new(Gravity, QuarterTurns, ZoomScale, ZoomOffset.X, ZoomOffset.Y);

    // VR 转平面

    /// <summary>「VR 转平面」开启中（仅当有排布且内核支持时可开启）。</summary>
    [ObservableProperty] public partial bool VrEnabled { get; private set; }
    /// <summary>VR 视角；拖动 / 缩放时更新。</summary>
    public VRViewState VrView { get; private set; } = new();
    /// <summary>用户手动指定的排布；null 表示用自动识别的结果。换条目时清除。</summary>
    public VRLayout? VrLayoutOverride { get; private set; }
    /// <summary>实际使用的 VR 排布：手动选择优先，其次自动识别；都没有时为 null。</summary>
    public VRLayout? EffectiveVrLayout => VrLayoutOverride ?? Source?.VrLayout;
    /// <summary>当前内核能否做 VR 转平面。</summary>
    public bool SupportsVr => Engine is IVrFlattening;
    /// <summary>视角已变、尚未交给内核。拖动时事件很密，由界面按刷新节拍调用 <see cref="FlushVr"/> 合并应用。</summary>
    private bool _vrDirty;

    /// <summary>开关「VR 转平面」；每次开启从正前方、默认视场角开始。没有排布或内核不支持时只提示。</summary>
    public void ToggleVr()
    {
        if (EffectiveVrLayout is null) return;
        if (!VrEnabled && !EnsureVrSupported()) return;
        VrEnabled = !VrEnabled;
        VrView = new VRViewState();
        ApplyVr();
        ShowMessage(VrEnabled ? "VR 转平面：拖动/WASD 转视角，滚轮缩放，R 重置" : "已关闭 VR 转平面", seconds: 2.0);
    }

    /// <summary>手动指定 VR 排布并开启转平面。</summary>
    public void SelectVrLayout(VRLayout layout)
    {
        if (!EnsureVrSupported()) return;
        VrLayoutOverride = layout;
        VrView = new VRViewState();
        VrEnabled = true;
        ApplyVr();
        ShowMessage($"VR 转平面：{layout.DisplayName} · 拖动/WASD 转视角，滚轮缩放", seconds: 2.0);
    }

    /// <summary>关闭 VR 转平面并恢复原画面变换。</summary>
    public void DisableVr()
    {
        if (!VrEnabled) return;
        VrEnabled = false;
        VrView = new VRViewState();
        ApplyVr();
        ShowMessage("已关闭 VR 转平面", seconds: 1.5);
    }

    /// <summary>拖动转视角。</summary>
    /// <param name="deltaX">指针位移（DIP，向右为正）。</param>
    /// <param name="deltaY">指针位移（DIP，向下为正）。</param>
    public void DragVr(double deltaX, double deltaY, double viewWidth, double viewHeight)
    {
        if (!VrEnabled || EffectiveVrLayout is not { } layout) return;
        VrView = VrView.Drag(deltaX, deltaY, viewWidth, viewHeight, layout);
        _vrDirty = true;
    }

    /// <summary>按角度步进转动视角（键盘 WASD / IJKL）；正值向右 / 向上。</summary>
    public void RotateVr(double deltaYaw, double deltaPitch)
    {
        if (!VrEnabled || EffectiveVrLayout is not { } layout) return;
        VrView = VrView.Rotate(deltaYaw, deltaPitch, layout);
        _vrDirty = true;
    }

    /// <summary>缩放视场角；<paramref name="scale"/> 大于 1 放大。</summary>
    public void ZoomVr(double scale, bool showHud = false)
    {
        if (!VrEnabled) return;
        VrView = VrView.Zoom(scale);
        _vrDirty = true;
        if (showHud) ShowMessage($"VR 视野 {VrView.OutputFov:0}°", GlyphZoom, seconds: 1.0);
    }

    /// <summary>直接设定输出视场角（度），供 VR 面板滑块实时调节。</summary>
    public void SetVrFov(double fov)
    {
        if (!VrEnabled) return;
        VrView = VrView with { OutputFov = Math.Clamp(fov, VRViewport.MinOutputFov, VRViewport.MaxOutputFov) };
        _vrDirty = true;
    }

    /// <summary>重置 VR 视角到正前方与默认视场角。</summary>
    public void ResetVrView()
    {
        if (!VrEnabled) return;
        VrView = new VRViewState();
        ApplyVr();
        ShowMessage("VR 视角已重置", GlyphZoom, seconds: 1.2);
    }

    /// <summary>把拖动 / 缩放累积的视角变化交给内核；没有变化时不做任何事。</summary>
    public void FlushVr()
    {
        if (_vrDirty) ApplyVr();
    }

    private bool EnsureVrSupported()
    {
        if (SupportsVr) return true;
        ShowMessage("当前内核不支持 VR 转平面，可在「更多 → 切换内核」换用 mpv", seconds: 3.5);
        return false;
    }

    /// <summary>把开关、排布与视角应用到内核；内核不支持时关闭。关闭后恢复原来的画面比例设置。</summary>
    private void ApplyVr()
    {
        _vrDirty = false;
        if (Engine is not IVrFlattening flattening)
        {
            VrEnabled = false;
            return;
        }
        var layout = VrEnabled ? EffectiveVrLayout : null;
        flattening.SetVrFlatten(layout, VrView);
        if (layout is null) Engine.SetTransform(Transform);
    }

    /// <summary>加载新条目。</summary>
    /// <param name="resetMetadata">false 时保留片段、字幕与画面变换（同一条目切换音轨 / 码流时使用）。</param>
    public void Load(PlaybackSource source, bool resetMetadata = true)
    {
        Source = source;
        if (resetMetadata)
        {
            ZoomScale = 1;
            ZoomOffset = default;
            Segments = [];
            SubtitleTrack = null;
            CancelUpNext();
            _upNextDismissed = false;
        }
        Engine.PreciseSeeking = Preferences.PreciseSeek;
        Engine.PrebufferSeeking = Preferences.PrebufferSeek;
        Engine.SetTransform(Transform);
        Engine.Load(source);
        if (resetMetadata)
        {
            // 新条目：识别为 VR 时默认转平面（与 macOS / Android 版一致），可在菜单中关闭或改选排布。
            VrLayoutOverride = null;
            VrView = new VRViewState();
            VrEnabled = source.VrLayout is not null && SupportsVr;
        }
        // 同一条目重新选流或换了内核后也要重新应用（新内核不支持时在这里关闭）。
        ApplyVr();
        ScheduleAutoHide();
    }

    /// <summary>替换内核：停止旧内核并保留倍速、静音与音量。调用方随后需重新 <see cref="Load"/>。</summary>
    public void ReplaceEngine(IPlaybackEngine replacement)
    {
        if (ReferenceEquals(replacement, Engine)) return;
        var (rate, muted, volume) = (Engine.Rate, Engine.IsMuted, Engine.Volume);
        Engine.Stop();
        replacement.SetRate(rate);
        replacement.SetMuted(muted);
        replacement.SetVolume(volume);
        Engine = replacement;
    }

    public void Shutdown()
    {
        CancelAndDispose(ref _hideTimer);
        CancelAndDispose(ref _hudTimer);
        CancelAndDispose(ref _upNextTimer);
        OnPlayNext = null;
        OnPlayPrevious = null;
        OnRequestClose = null;
        OnScrubPreview = null;
        SeekInterceptor = null;
        Engine.Stop();
    }

    /// <summary>跳到影片的某一位置（秒）；界面上所有定位都经过这里。</summary>
    public void Seek(double seconds)
    {
        Engine.PreciseSeeking = Preferences.PreciseSeek;
        Engine.PrebufferSeeking = Preferences.PrebufferSeek;
        if (SeekInterceptor?.Invoke(seconds) == true) return;
        Engine.Seek(seconds);
    }

    // 片段

    /// <summary>当前位置所在的可跳过片段（不含片尾：片尾由「下一集」提示处理）。</summary>
    public PlaybackSegment? ActiveSkippableSegment =>
        Segments.FirstOrDefault(segment => segment.Kind != PlaybackSegmentKind.Outro && segment.Contains(Engine.CurrentTime, Engine.Duration));

    /// <summary>跳到区段末尾；没有结束位置的区段不处理。</summary>
    public void Skip(PlaybackSegment segment)
    {
        if (segment.End is { } end) Seek(end);
    }

    // 下一集

    /// <summary>显示「下一集」提示。重复调用不会重置倒计时；用户关闭过后不再弹出。</summary>
    /// <param name="autoplayAfter">倒计时秒数；null 表示不自动播放。</param>
    public void PresentUpNext(UpNextInfo info, int? autoplayAfter)
    {
        if (UpNext is not null || _upNextDismissed) return;
        UpNext = info with { Countdown = autoplayAfter };
        if (autoplayAfter is not { } seconds) return;
        CancelAndDispose(ref _upNextTimer);
        _upNextTimer = new CancellationTokenSource();
        _ = CountDown(seconds, _upNextTimer.Token);
    }

    private async Task CountDown(int seconds, CancellationToken cancellation)
    {
        try
        {
            for (var remaining = seconds - 1; remaining >= 0; remaining--)
            {
                await Task.Delay(1000, cancellation);
                // 暂停时冻结倒计时，避免用户暂停查看片尾时被强制切走。
                while (!IsPlaying && Engine.Status.Kind != PlaybackStatusKind.Ended) await Task.Delay(300, cancellation);
                if (UpNext is { } current) UpNext = current with { Countdown = remaining };
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        PlayNextNow();
    }

    public void PlayNextNow()
    {
        CancelUpNext();
        OnPlayNext?.Invoke();
    }

    /// <summary>用户关闭提示：本条目内不再自动弹出。</summary>
    public void DismissUpNext()
    {
        CancelUpNext();
        _upNextDismissed = true;
    }

    private void CancelUpNext()
    {
        CancelAndDispose(ref _upNextTimer);
        UpNext = null;
    }

    // 控制层

    public void ToggleControls()
    {
        ControlsVisible = !ControlsVisible;
        if (ControlsVisible) ScheduleAutoHide();
    }

    /// <summary>弹出菜单打开 / 关闭时调用，成对使用。</summary>
    public void PinControls(bool pinned)
    {
        _pinCount = Math.Max(0, _pinCount + (pinned ? 1 : -1));
        if (_pinCount == 0) ScheduleAutoHide();
        else CancelAndDispose(ref _hideTimer);
    }

    /// <summary>用户与控制层交互（含移动鼠标）时调用，重新计时自动隐藏。</summary>
    public void TouchControls()
    {
        var wasVisible = ControlsVisible;
        ControlsVisible = true;
        var now = Environment.TickCount64;
        if (wasVisible && _hideTimer is not null && now - _lastAutoHideScheduledTick < 400) return;
        ScheduleAutoHide();
    }

    /// <summary>指针离开播放器窗口后控制层保留的秒数。桌面上指针移走即表示不再操作，不必等完整的自动隐藏时间。</summary>
    private const double PointerLeaveHideSeconds = 1;

    /// <summary>
    /// 指针离开播放器窗口时调用：<see cref="PointerLeaveHideSeconds"/> 秒后隐藏控制层（暂停、拖动或菜单打开时仍保持显示）。
    /// 自动隐藏被关闭（<c>AutoHideSeconds</c> 不大于 0）时不隐藏。
    /// </summary>
    public void PointerLeftWindow() => ScheduleAutoHide(Math.Min(Preferences.AutoHideSeconds, PointerLeaveHideSeconds));

    /// <param name="delay">隐藏前等待的秒数；null 用偏好里的自动隐藏时间，不大于 0 表示不隐藏。</param>
    private void ScheduleAutoHide(double? delay = null)
    {
        CancelAndDispose(ref _hideTimer);
        var seconds = delay ?? Preferences.AutoHideSeconds;
        if (seconds <= 0) return;
        _lastAutoHideScheduledTick = Environment.TickCount64;
        var cts = new CancellationTokenSource();
        _hideTimer = cts;
        _ = After(TimeSpan.FromSeconds(seconds), cts.Token, () =>
        {
            // 暂停或拖动时保持显示，方便用户继续操作。
            if (Engine.Status.Kind == PlaybackStatusKind.Playing && ScrubTime is null && _pinCount == 0) ControlsVisible = false;
        });
    }

    // 播放操作

    public bool IsPlaying => Engine.Status.Kind is PlaybackStatusKind.Playing or PlaybackStatusKind.Buffering;

    public void TogglePlayPause()
    {
        if (IsPlaying) Engine.Pause();
        else Engine.Play();
        TouchControls();
    }

    public void SkipBy(double seconds)
    {
        var anchor = Engine.PendingSeekPosition ?? Engine.CurrentTime;
        Seek(anchor + seconds);
        Flash(new PlayerHud.Skip(seconds));
    }

    public void SkipBackward() => SkipBy(-Preferences.SeekBackwardSeconds);
    public void SkipForward() => SkipBy(Preferences.SeekForwardSeconds);

    /// <summary>执行触屏单击 / 双击动作；<paramref name="zone"/> 决定快退快进的方向与倍速使用左 / 右半屏的设置。</summary>
    public void Perform(PlayerTapAction action, TapZone zone)
    {
        switch (action)
        {
            case PlayerTapAction.ToggleControls:
                ToggleControls();
                break;
            case PlayerTapAction.PlayPause:
                TogglePlayPause();
                break;
            case PlayerTapAction.Seek when zone == TapZone.Leading:
                SkipBackward();
                break;
            case PlayerTapAction.Seek when zone == TapZone.Trailing:
                SkipForward();
                break;
            case PlayerTapAction.Seek:
                TogglePlayPause();
                break;
            case PlayerTapAction.Speed:
                ToggleSpeedBoost(zone == TapZone.Leading);
                break;
        }
    }

    /// <summary>双击倍速：再次双击恢复原速。</summary>
    public void ToggleSpeedBoost(bool leading)
    {
        var boost = leading ? Preferences.LeadingSpeed : Preferences.TrailingSpeed;
        if (Engine.Rate == boost)
        {
            Engine.SetRate(_rateBeforeHold == boost ? 1 : _rateBeforeHold);
        }
        else
        {
            _rateBeforeHold = Engine.Rate;
            Engine.SetRate(boost);
        }
        Flash(new PlayerHud.Speed(Engine.Rate));
    }

    /// <summary>设定倍速（限制在 <see cref="PlayerPreferences.MinRate"/>…<see cref="PlayerPreferences.MaxRate"/>）并提示。</summary>
    public void SetRate(double rate)
    {
        Engine.SetRate(Math.Clamp(rate, PlayerPreferences.MinRate, PlayerPreferences.MaxRate));
        Flash(new PlayerHud.Speed(Engine.Rate));
    }

    /// <summary>按步长加减倍速（快捷键）。</summary>
    public void StepRate(int steps) => SetRate(Engine.Rate + steps * PlayerPreferences.RateStep);

    /// <summary>调整应用内音量（0...1）并提示；调高音量时取消静音。</summary>
    public void AdjustVolume(double delta)
    {
        Engine.SetVolume(Engine.Volume + delta);
        if (delta > 0 && Engine.IsMuted) Engine.SetMuted(false);
        Flash(new PlayerHud.Volume(Engine.Volume, Engine.IsMuted));
    }

    public void ToggleMute()
    {
        Engine.SetMuted(!Engine.IsMuted);
        Flash(new PlayerHud.Volume(Engine.Volume, Engine.IsMuted));
    }

    // 画面

    /// <summary>按增量缩放，限制在 <see cref="PlayerGestureModel.MinZoom"/>…<see cref="PlayerGestureModel.MaxZoom"/>。</summary>
    public void Zoom(double factor)
    {
        ZoomScale = Math.Clamp(ZoomScale * factor, PlayerGestureModel.MinZoom, PlayerGestureModel.MaxZoom);
        if (ZoomScale == 1) ZoomOffset = default;
        Engine.SetTransform(Transform);
    }

    /// <summary>缩放后移动画面；未缩放时不处理。</summary>
    public void Pan(double deltaX, double deltaY)
    {
        if (ZoomScale <= 1) return;
        ZoomOffset = (ZoomOffset.X + deltaX, ZoomOffset.Y + deltaY);
        Engine.SetTransform(Transform);
    }

    public void ResetZoom()
    {
        ZoomScale = 1;
        ZoomOffset = default;
        Engine.SetTransform(Transform);
        Flash(new PlayerHud.Message("画面已重置", GlyphZoom));
    }

    /// <summary>依次切换适应 → 填充 → 拉伸。</summary>
    public void CycleGravity()
    {
        Gravity = (VideoGravity)(((int)Gravity + 1) % 3);
        Engine.SetTransform(Transform);
        Flash(new PlayerHud.Message(Gravity.Title(), GlyphAspect));
    }

    /// <summary>画面顺时针旋转 90°。</summary>
    public void RotateClockwise()
    {
        QuarterTurns = (QuarterTurns + 1) % 4;
        Engine.SetTransform(Transform);
        Flash(new PlayerHud.Message(QuarterTurns == 0 ? "原始方向" : $"旋转 {QuarterTurns * 90}°", GlyphRotate));
    }

    /// <summary>应由应用绘制的字幕文字；字幕关闭或由内核渲染时为 null。</summary>
    public string? CurrentSubtitleText() => SubtitleTrack?.TextAt(Engine.PreciseCurrentTime);

    // 拖动进度

    /// <summary>开始拖动：同时显示控制层，预览帧与时间指示都挂在控制层上。</summary>
    public void BeginScrub()
    {
        ScrubOrigin = Engine.PendingSeekPosition ?? Engine.CurrentTime;
        ScrubTime = ScrubOrigin;
        ControlsVisible = true;
        CancelAndDispose(ref _hideTimer);
    }

    /// <summary>手势拖动：<paramref name="offset"/> 为相对起点的秒数。</summary>
    public void UpdateScrubOffset(double offset)
    {
        var upper = Engine.Duration > 0 ? Engine.Duration : double.MaxValue;
        UpdateScrub(Math.Clamp(ScrubOrigin + offset, 0, upper));
    }

    /// <summary>进度条直接拖动到绝对位置（秒）。</summary>
    public void UpdateScrub(double time)
    {
        if (ScrubTime is null) BeginScrub();
        ScrubTime = time;
        if (Preferences.ScrubPreview != ScrubPreviewMode.Off) OnScrubPreview?.Invoke(time);
    }

    /// <param name="commit">false 时放弃本次拖动，不跳转。</param>
    public void EndScrub(bool commit = true)
    {
        var target = ScrubTime;
        ScrubTime = null;
        ScheduleAutoHide();
        if (commit && target is { } time) Seek(time);
    }

    // 长按倍速

    /// <summary>以指定倍速临时播放（长按方向键 / 触屏长按），<see cref="EndHoldSpeed"/> 恢复原速。重复调用（按键连发）不改变记住的原速。</summary>
    public void BeginHoldSpeed(double rate)
    {
        if (!_holdingSpeed) _rateBeforeHold = Engine.Rate;
        _holdingSpeed = true;
        Engine.SetRate(rate);
        CancelAndDispose(ref _hudTimer);
        Hud = new PlayerHud.Speed(rate);
    }

    public void EndHoldSpeed()
    {
        if (!_holdingSpeed) return;
        _holdingSpeed = false;
        Engine.SetRate(_rateBeforeHold);
        Hud = null;
    }

    // 提示

    /// <summary>持续显示亮度 / 音量等级（拖动期间），结束时调用 <see cref="ClearHud"/>。</summary>
    public void ShowLevel(PlayerHud hud)
    {
        CancelAndDispose(ref _hudTimer);
        Hud = hud;
    }

    public void ClearHud(double afterSeconds = 0.6) => Flash(null, afterSeconds);

    /// <summary>短暂显示一条提示（如内核切换原因、截图完成）。</summary>
    public void ShowMessage(string text, string glyph = GlyphInfo, double seconds = 2.5) => Flash(new PlayerHud.Message(text, glyph), seconds);

    private void Flash(PlayerHud? value, double seconds = 0.7)
    {
        CancelAndDispose(ref _hudTimer);
        if (value is not null) Hud = value;
        var cts = new CancellationTokenSource();
        _hudTimer = cts;
        _ = After(TimeSpan.FromSeconds(seconds), cts.Token, () => Hud = null);
    }

    private static void CancelAndDispose(ref CancellationTokenSource? slot)
    {
        if (slot is not { } cts) return;
        slot = null;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    /// <summary>延时后在当前（UI）同步上下文执行；取消时不执行。</summary>
    private static async Task After(TimeSpan delay, CancellationToken cancellation, Action action)
    {
        try
        {
            await Task.Delay(delay, cancellation);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        action();
    }
}
