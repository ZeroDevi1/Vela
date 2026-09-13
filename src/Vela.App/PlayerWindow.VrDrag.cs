using Microsoft.UI.Xaml;
using Vela.Domain;
using Vela.Playback;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private MpvSession? _vrDragPlayer;
    private double _vrDragYaw, _vrDragPitch, _vrDragWidth, _vrDragHeight;

    /// <summary>将鼠标拖动换算为全景角度；普通视频不处理，失去引擎身份时结束拖动。</summary>
    /// <param name="dx">相对按下点的水平位移，单位 DIP。</param>
    /// <param name="dy">相对按下点的垂直位移，单位 DIP。</param>
    /// <returns>本次移动已由全景视角处理时为 true。</returns>
    private bool TryVrDragMoved(double dx, double dy)
    {
        if (_vrDragPlayer is null)
        {
            if (!IsVrActive) return false;
            if (Math.Abs(dx) <= 12 && Math.Abs(dy) <= 12) return false;
            var width = VideoInteraction.ActualWidth;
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
