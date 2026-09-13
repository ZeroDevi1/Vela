using Microsoft.UI.Xaml;
using Vela.Domain;
using Vela.Playback;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private MpvSession? _vrDragPlayer;
    private double _vrDragYaw, _vrDragPitch, _vrDragWidth, _vrDragHeight;

    private bool TryVrDragMoved(double dx, double dy)
    {
        if (_vrDragPlayer is null)
        {
            if (!IsVrActive || _swipeSeekPlayer is not null || _swipeValuePlayer is not null) return false;
            if (Math.Abs(dx) <= 12 && Math.Abs(dy) <= 12) return false;
            var width = VideoInteraction.ActualWidth;
            var edge = _holdOrigin.X < width * 0.18 || _holdOrigin.X > width * 0.82;
            if (edge && Math.Abs(dy) >= Math.Abs(dx)) return false;
            _holdSpeedTimer.Stop();
            var view = RequestedVrView;
            _vrDragYaw = view.Yaw; _vrDragPitch = view.Pitch;
            _vrDragWidth = width; _vrDragHeight = VideoInteraction.ActualHeight;
            _vrDragPlayer = _player;
        }
        if (!IsVrActive || !ReferenceEquals(_vrDragPlayer, _player) || !_vrTask.IsCompleted && !_vrViewUpdating)
        { EndHoldSpeed(); return true; }
        var (yaw, pitch) = VrViewInput.Drag(_vrDragYaw, _vrDragPitch, dx, dy, _vrDragWidth, _vrDragHeight, _vrProjection!.Projection == 1 ? 180 : 90);
        QueueVrView(RequestedVrView with { Yaw = yaw, Pitch = pitch });
        if (_vrDragPlayer is null) return true;
        HoldSpeedStatus.Text = $"水平 {yaw:0.#}° · 垂直 {pitch:0.#}°";
        HoldSpeedStatus.Visibility = Visibility.Visible;
        return true;
    }
}
