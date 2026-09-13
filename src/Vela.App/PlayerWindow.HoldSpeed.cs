using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Vela.Playback;
using Vela.Domain;
using Windows.Foundation;
using Windows.System;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private readonly DispatcherTimer _holdSpeedTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private double _holdSpeed = 2;
    private MpvSession? _holdSpeedPlayer;
    private string? _speedBeforeHold;
    private uint? _holdPointer;
    private Point _holdOrigin;
    private bool _holdKey;
    private bool _holdPointerMoved;
    private MpvSession? _swipeSeekPlayer;
    private double? _swipeSeekTarget;
    private double _swipeSeekStart, _swipeSeekDuration, _swipeSeekWidth;
    private MpvSession? _swipeValuePlayer;
    private bool _swipeValueVolume;
    private double _swipeValueStart, _swipeValueHeight;

    private void InitializeHoldSpeed()
    {
        VideoInteraction.PointerPressed += HoldPointerPressed;
        VideoInteraction.PointerMoved += HoldPointerMoved;
        VideoInteraction.PointerReleased += HoldPointerReleased;
        VideoInteraction.PointerWheelChanged += VrPointerWheelChanged;
        VideoInteraction.PointerCanceled += (_, _) => EndHoldSpeed();
        VideoInteraction.PointerCaptureLost += (_, _) => EndHoldSpeed();
        VideoInteraction.LostFocus += (_, _) => EndHoldSpeed();
        Root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.H || !_holdKey) return;
            EndHoldSpeed();
            e.Handled = true;
        }), true);
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) EndHoldSpeed(); };
        _holdSpeedTimer.Tick += (_, _) => { _holdSpeedTimer.Stop(); BeginHoldSpeed(); };
    }

    private bool CanHoldSpeed() => !_closed && !_controlsLocked && _loaded && !_switchingEpisode && _player is not null &&
        _item.Type is not ("Audio" or "AudioBook") && !HasPlaybackPopup();

    private void HoldPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (TryPinchPressed(e)) return;
        if (!_playerGesturesEnabled || !CanHoldSpeed() || _holdPointer is not null || _holdKey || !e.GetCurrentPoint(VideoInteraction).Properties.IsLeftButtonPressed) return;
        VideoInteraction.Focus(FocusState.Pointer);
        if (!VideoInteraction.CapturePointer(e.Pointer)) { _pinchPoints.Remove(e.Pointer.PointerId); return; }
        _holdPointer = e.Pointer.PointerId;
        _holdPointerMoved = false;
        _holdOrigin = e.GetCurrentPoint(VideoInteraction).Position;
        _holdSpeedTimer.Start();
    }

    private void HoldPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (TryPinchMoved(e)) return;
        if (_holdPointer != e.Pointer.PointerId) return;
        try
        {
            if (!_playerGesturesEnabled || !CanHoldSpeed()) { EndHoldSpeed(); return; }
            var point = e.GetCurrentPoint(VideoInteraction).Position;
            var dx = point.X - _holdOrigin.X;
            var dy = point.Y - _holdOrigin.Y;
            if (Math.Abs(dx) > 12 || Math.Abs(dy) > 12) _holdPointerMoved = true;
            if (_holdSpeedPlayer is not null)
            {
                if (Math.Abs(dx) > 12 || Math.Abs(dy) > 12) EndHoldSpeed();
                return;
            }
            if (TryVrDragMoved(dx, dy)) { e.Handled = true; return; }
            if (_swipeValuePlayer is not null)
            {
                if (!ReferenceEquals(_swipeValuePlayer, _player)) { EndHoldSpeed(); return; }
                ApplySwipeValue(dy);
                e.Handled = true;
                return;
            }
            if (_swipeSeekPlayer is null)
            {
                if (Math.Abs(dy) > 12 && Math.Abs(dy) >= Math.Abs(dx))
                {
                    _holdSpeedTimer.Stop();
                    if (!_volumeBrightnessGesturesEnabled) { EndHoldSpeed(); return; }
                    _swipeValueVolume = _holdOrigin.X > VideoInteraction.ActualWidth / 2;
                    var property = _swipeValueVolume ? "volume" : "brightness";
                    if (!double.TryParse(_player!.GetText(property), CultureInfo.InvariantCulture, out _swipeValueStart) || !double.IsFinite(_swipeValueStart))
                        throw new InvalidDataException("无法读取滑动调整的初始值。");
                    _swipeValueHeight = VideoInteraction.ActualHeight;
                    _swipeValuePlayer = _player;
                    ApplySwipeValue(dy);
                    e.Handled = true;
                    return;
                }
                if (Math.Abs(dx) <= 12) return;
                _holdSpeedTimer.Stop();
                if (!_progressSeekGestureEnabled || !_canSeek) { EndHoldSpeed(); return; }
                if (Math.Abs(dx) < 50 || Math.Abs(dx) <= Math.Abs(dy)) return;
                _swipeSeekStart = _player!.GetPosition() ?? throw new InvalidDataException("无法读取定位起点。");
                _swipeSeekDuration = double.TryParse(_player.GetText("duration"), CultureInfo.InvariantCulture, out var duration) && double.IsFinite(duration) && duration > 0 ? duration : 0;
                _swipeSeekWidth = VideoInteraction.ActualWidth;
                _swipeSeekPlayer = _player;
            }
            _swipeSeekTarget = PlaybackSwipeSeek.Target(_swipeSeekStart, _swipeSeekDuration, dx, _swipeSeekWidth);
            HoldSpeedStatus.Text = $"{FormatPlaybackTime(_swipeSeekTarget.Value)} · 松开定位";
            HoldSpeedStatus.Visibility = Visibility.Visible;
            e.Handled = true;
        }
        catch (Exception error) { EndHoldSpeed(); ShowFailure(error); }
    }

    private void HoldPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pinchPlayer is not null)
        {
            if (_pinchPoints.ContainsKey(e.Pointer.PointerId)) EndHoldSpeed();
            e.Handled = true;
            return;
        }
        _pinchPoints.Remove(e.Pointer.PointerId);
        if (_holdPointer != e.Pointer.PointerId) return;
        var target = ReferenceEquals(_swipeSeekPlayer, _player) ? _swipeSeekTarget : null;
        // 正常松手保留实时调整；其他结束路径恢复初值。
        if (ReferenceEquals(_swipeValuePlayer, _player) && _playerGesturesEnabled && _volumeBrightnessGesturesEnabled && CanHoldSpeed())
        {
            _swipeValuePlayer = null;
            e.Handled = true;
        }
        EndHoldSpeed();
        if (target is null || !_playerGesturesEnabled || !_progressSeekGestureEnabled || _controlsLocked) return;
        e.Handled = true;
        try { SeekTo(target.Value); }
        catch (Exception error) { ShowFailure(error); }
    }

    private void BeginHoldSpeed()
    {
        if (!_holdKey && (_holdPointer is null || _holdPointerMoved)) return;
        if (!CanHoldSpeed() || !_playerGesturesEnabled && !_holdKey || _holdSpeedPlayer is not null || _swipeSeekPlayer is not null || _swipeValuePlayer is not null || _pinchPlayer is not null) return;
        try
        {
            var player = _player!;
            if (player.GetText("pause") == "yes" || player.GetText("eof-reached") == "yes") return;
            var previous = player.GetText("speed");
            if (!double.TryParse(previous, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value <= 0)
                throw new InvalidDataException("无法读取原播放速度。");
            _holdSpeedPlayer = player;
            _speedBeforeHold = previous;
            player.Command("set", "speed", _holdSpeed.ToString(CultureInfo.InvariantCulture));
            HoldSpeedStatus.Text = $"{_holdSpeed:0.#}× · 松开恢复";
            HoldSpeedStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error) { EndHoldSpeed(restore: false); ShowFailure(error); }
    }

    private void EndHoldSpeed(bool restore = true, bool keepPinch = false)
    {
        _holdSpeedTimer.Stop();
        var valuePlayer = _swipeValuePlayer;
        _swipeValuePlayer = null;
        var player = _holdSpeedPlayer;
        var previous = _speedBeforeHold;
        _holdSpeedPlayer = null;
        _vrDragPlayer = null;
        _swipeSeekPlayer = null;
        _swipeSeekTarget = null;
        _speedBeforeHold = null;
        _holdPointer = null;
        _holdPointerMoved = false;
        _holdKey = false;
        HoldSpeedStatus.Visibility = Visibility.Collapsed;
        if (!keepPinch)
        {
            _pinchPlayer = null;
            _pinchPoints.Clear();
            VideoInteraction.ReleasePointerCaptures();
        }
        if (valuePlayer is not null && ReferenceEquals(valuePlayer, _player))
        {
            try { SetSwipeValue(valuePlayer, _swipeValueStart); }
            catch (Exception error) { ShowFailure(error); }
        }
        if (!restore || player is null || previous is null || !ReferenceEquals(player, _player)) return;
        try { player.Command("set", "speed", previous); }
        catch (Exception error) { ShowFailure(error); }
    }

    private void ApplySwipeValue(double deltaY)
    {
        var target = PlaybackSwipeValue.Target(_swipeValueStart, deltaY, _swipeValueHeight, _swipeValueVolume ? 0 : -100, 100);
        if (!_swipeValueVolume) target = Math.Round(target);
        SetSwipeValue(_swipeValuePlayer!, target);
        HoldSpeedStatus.Text = _swipeValueVolume ? $"音量 {target:0}%" : $"画面亮度 {target:0}";
        HoldSpeedStatus.Visibility = Visibility.Visible;
    }

    private void SetSwipeValue(MpvSession player, double value)
    {
        player.Command("set", _swipeValueVolume ? "volume" : "brightness", value.ToString(CultureInfo.InvariantCulture));
        if (_swipeValueVolume) Volume.Value = value;
        else _videoProcessing = _videoProcessing with { Brightness = (int)Math.Round(value) };
    }
}
