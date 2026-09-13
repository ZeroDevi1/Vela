using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Vela.Playback;
using Vela.Domain;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private readonly Dictionary<uint, Point> _pinchPoints = new();
    private MpvSession? _pinchPlayer;
    private double _pinchDistance;
    private bool _pinchVr;

    private bool TryPinchPressed(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) return false;
        if (_pinchPlayer is not null) { e.Handled = true; return true; }
        if (!_playerGesturesEnabled || !_zoomGestureEnabled && !IsVrActive || !CanHoldSpeed() || _holdKey) return false;
        _pinchPoints[e.Pointer.PointerId] = e.GetCurrentPoint(VideoInteraction).Position;
        if (_pinchPoints.Count < 2) return false;
        // 第二指接管时撤销单指预览/临时速度，保留第一指捕获，避免触发捕获丢失而中断双指操作。
        EndHoldSpeed(keepPinch: true);
        if (!VideoInteraction.CapturePointer(e.Pointer)) { EndHoldSpeed(); return true; }
        _pinchPlayer = _player;
        _pinchVr = IsVrActive;
        _pinchDistance = PinchDistance();
        e.Handled = true;
        return true;
    }

    private bool TryPinchMoved(PointerRoutedEventArgs e)
    {
        if (_pinchPoints.ContainsKey(e.Pointer.PointerId))
            _pinchPoints[e.Pointer.PointerId] = e.GetCurrentPoint(VideoInteraction).Position;
        if (_pinchPlayer is null) return false;
        e.Handled = true;
        if (!_playerGesturesEnabled || !_zoomGestureEnabled && !_pinchVr || !CanHoldSpeed() || !ReferenceEquals(_pinchPlayer, _player) || _pinchVr != IsVrActive)
        { EndHoldSpeed(); return true; }
        var distance = PinchDistance();
        if (!double.IsFinite(distance) || distance <= 0) return true;
        if (_pinchDistance <= 0) { _pinchDistance = distance; return true; }
        var scale = distance / _pinchDistance;
        if (!double.IsFinite(scale) || scale <= 0) { EndHoldSpeed(); return true; }
        if (Math.Abs(scale - 1) <= 0.01) return true;
        _pinchDistance = distance;
        if (_pinchVr)
        {
            if (!_vrTask.IsCompleted && !_vrViewUpdating) { EndHoldSpeed(); return true; }
            var fov = VrViewInput.PinchFov(RequestedVrView.Fov, scale);
            QueueVrFov(fov);
            if (_pinchPlayer is null) return true;
            HoldSpeedStatus.Text = $"视场角 {fov:0.#}°";
            HoldSpeedStatus.Visibility = Visibility.Visible;
            return true;
        }
        var next = scale > 1 ? VideoFit.Fill : VideoFit.Fit;
        if (_videoFit == next) return true;
        var previous = _videoFit;
        try
        {
            _videoFit = next;
            ApplyVideoLayout();
            HoldSpeedStatus.Text = next == VideoFit.Fill ? "裁切填充" : "完整适应";
            HoldSpeedStatus.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            _videoFit = previous;
            EndHoldSpeed();
            try { ApplyVideoLayout(); }
            catch (Exception restoreError) { ShowFailure(restoreError); return true; }
            ShowFailure(error);
        }
        return true;
    }

    private double PinchDistance()
    {
        var points = _pinchPoints.Values.ToArray();
        if (points.Length != 2) return 0;
        var dx = points[0].X - points[1].X;
        var dy = points[0].Y - points[1].Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
