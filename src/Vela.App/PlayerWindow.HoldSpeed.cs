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
    /// <summary>用户配置的 H 键临时倍速。</summary>
    private double _holdSpeed = 2;
    /// <summary>临时倍速所属引擎与进入之前的速度，避免切集后恢复到错误实例。</summary>
    private MpvSession? _holdSpeedPlayer;
    private string? _speedBeforeHold;
    /// <summary>当前全景鼠标拖动指针和按下位置（DIP）。</summary>
    private uint? _holdPointer;
    private Point _holdOrigin;
    /// <summary>H 键是否仍被按住，用于防止按键重复触发。</summary>
    private bool _holdKey;

    /// <summary>Windows 仅保留 H 键临时倍速和鼠标滚轮全景控制；全景画面保留鼠标拖动，不注册触屏手势。</summary>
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
    }

    /// <summary>确认视频引擎可接受鼠标视角或键盘临时倍速；浮层打开时暂停这些输入。</summary>
    /// <returns>引擎已加载且未切集、锁定或关闭时为 true。</returns>
    private bool CanHoldSpeed() => !_closed && !_controlsLocked && _loaded && !_switchingEpisode && _player is not null &&
        _item.Type is not ("Audio" or "AudioBook") && !HasPlaybackPopup();

    /// <summary>仅在全景模式捕获鼠标左键拖动；触摸与普通视频不触发长按或滑动。</summary>
    /// <param name="sender">视频输入层。</param>
    /// <param name="e">包含设备类型及按键状态的指针事件。</param>
    private void HoldPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !IsVrActive || !CanHoldSpeed()
            || _holdPointer is not null || _holdKey || !e.GetCurrentPoint(VideoInteraction).Properties.IsLeftButtonPressed) return;
        VideoInteraction.Focus(FocusState.Pointer);
        if (!VideoInteraction.CapturePointer(e.Pointer)) return;
        _holdPointer = e.Pointer.PointerId;
        _holdOrigin = e.GetCurrentPoint(VideoInteraction).Position;
    }

    /// <summary>拖动全景视角；不改变普通视频进度、音量、亮度或缩放。</summary>
    /// <param name="sender">视频输入层。</param>
    /// <param name="e">当前鼠标位置。</param>
    private void HoldPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_holdPointer != e.Pointer.PointerId) return;
        if (!IsVrActive || !CanHoldSpeed()) { EndHoldSpeed(); return; }
        try
        {
            // 相对按下点的 DIP 位移仅用于全景角度换算。
            var point = e.GetCurrentPoint(VideoInteraction).Position;
            e.Handled = TryVrDragMoved(point.X - _holdOrigin.X, point.Y - _holdOrigin.Y);
        }
        catch (Exception error) { EndHoldSpeed(); ShowFailure(error); }
    }

    /// <summary>松开鼠标后结束全景拖动并释放捕获。</summary>
    /// <param name="sender">视频输入层。</param>
    /// <param name="e">释放的鼠标指针。</param>
    private void HoldPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_holdPointer != e.Pointer.PointerId) return;
        EndHoldSpeed();
    }

    /// <summary>H 键按下后临时改变速度，保存原速度供松键或失焦恢复。</summary>
    private void BeginHoldSpeed()
    {
        if (!_holdKey || !CanHoldSpeed() || _holdSpeedPlayer is not null) return;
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

    /// <summary>恢复临时倍速并释放全景拖动；关闭、失焦、切集均可重复调用。</summary>
    /// <param name="restore">true 恢复仍属于当前引擎的速度；false 仅清理输入状态。</param>
    private void EndHoldSpeed(bool restore = true)
    {
        // 先清空捕获状态，避免释放指针引发的回调重复恢复。
        var player = _holdSpeedPlayer;
        var previous = _speedBeforeHold;
        _holdSpeedPlayer = null;
        _speedBeforeHold = null;
        _vrDragPlayer = null;
        _holdPointer = null;
        _holdKey = false;
        HoldSpeedStatus.Visibility = Visibility.Collapsed;
        VideoInteraction.ReleasePointerCaptures();
        if (!restore || player is null || previous is null || !ReferenceEquals(player, _player)) return;
        try { player.Command("set", "speed", previous); }
        catch (Exception error) { ShowFailure(error); }
    }
}
