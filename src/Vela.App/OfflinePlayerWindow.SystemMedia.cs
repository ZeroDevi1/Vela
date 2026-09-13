using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Windows.Media;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private SystemMediaTransportControls? _systemMedia;
    private DateTimeOffset _systemTimelineAt;
    private long _focusRevision;
    private bool _systemMediaWarning;
    private readonly PlaybackDisplayRequest _displayRequest = new();

    private void UpdateDisplayRequest(bool active)
    {
        if (_displayRequest.Update(active) is not { } error) return;
        _status.IsOpen = true;
        _status.Severity = InfoBarSeverity.Warning;
        _status.Message = $"屏幕保持请求{(active ? "启用" : "释放")}失败（{error.GetType().Name}）。";
    }

    private void InitializeSystemMedia()
    {
        try
        {
            _systemMedia = SystemMediaTransportControlsInterop.GetForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            _systemMedia.ButtonPressed += SystemButtonPressed;
            _systemMedia.PlaybackPositionChangeRequested += SystemPositionRequested;
            var display = _systemMedia.DisplayUpdater;
            display.ClearAll();
            var music = _task.MediaType is "Audio" or "AudioBook";
            display.Type = music ? MediaPlaybackType.Music : MediaPlaybackType.Video;
            if (music) display.MusicProperties.Title = _task.Name;
            else display.VideoProperties.Title = _task.Name;
            display.Update();
            UpdateSystemMedia();
        }
        catch (Exception error) { SystemMediaFailed(error); }
    }

    private bool CanHandleSystemMedia => !_closed && !_failed && _loaded && _player is not null
        && !_focusSuspended && PlaybackFocus.Owns(this);

    private void UpdateSystemMedia()
    {
        UpdateDisplayRequest(CanHandleSystemMedia && _task.MediaType is not ("Audio" or "AudioBook")
            && !_lastKnownEnded && _player!.GetText("pause") == "no");
        if (_systemMedia is not { } controls) return;
        try
        {
            var ready = CanHandleSystemMedia;
            controls.IsEnabled = !_closed && !_failed && !_focusSuspended && PlaybackFocus.Owns(this);
            controls.IsPlayEnabled = controls.IsPauseEnabled = ready;
            controls.IsNextEnabled = controls.IsPreviousEnabled = false;
            controls.PlaybackStatus = !ready ? MediaPlaybackStatus.Closed : _lastKnownEnded
                ? MediaPlaybackStatus.Stopped : _player!.GetText("pause") == "yes"
                    ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;
            if (DateTimeOffset.UtcNow - _systemTimelineAt < TimeSpan.FromSeconds(1)) return;
            var duration = ready && _position.IsEnabled ? TimeSpan.FromSeconds(_position.Maximum) : TimeSpan.Zero;
            controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, EndTime = duration, MaxSeekTime = duration,
                Position = TimeSpan.FromSeconds(Math.Clamp(_lastKnownPosition ?? 0, 0, duration.TotalSeconds))
            });
            _systemTimelineAt = DateTimeOffset.UtcNow;
        }
        catch (Exception error) { SystemMediaFailed(error); }
    }

    private void SystemButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        var revision = Volatile.Read(ref _focusRevision);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (revision != _focusRevision || !ReferenceEquals(sender, _systemMedia) || !CanHandleSystemMedia) return;
            Execute(() =>
            {
                if (button == SystemMediaTransportControlsButton.Play)
                {
                    if (_player!.GetText("eof-reached") == "yes") _player.Command("seek", "0", "absolute+exact");
                    _player!.Command("set", "pause", "no");
                }
                else if (button == SystemMediaTransportControlsButton.Pause) _player!.Command("set", "pause", "yes");
                UpdateSystemMedia();
            });
        });
    }

    private void SystemPositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var requested = args.RequestedPlaybackPosition;
        var revision = Volatile.Read(ref _focusRevision);
        DispatcherQueue.TryEnqueue(() =>
        {
            // 焦点转出后再转回，也不能执行上一个所有权周期排队的定位。
            if (revision != _focusRevision || !ReferenceEquals(sender, _systemMedia) || !CanHandleSystemMedia || !_position.IsEnabled) return;
            Execute(() => _player!.Command("seek", Math.Clamp(requested.TotalSeconds, 0, _position.Maximum).ToString(CultureInfo.InvariantCulture), "absolute+exact"));
        });
    }

    private void ReleaseSystemMedia()
    {
        var controls = _systemMedia;
        _systemMedia = null;
        if (controls is null) return;
        try
        {
            controls.ButtonPressed -= SystemButtonPressed;
            controls.PlaybackPositionChangeRequested -= SystemPositionRequested;
            controls.IsEnabled = false;
            controls.DisplayUpdater.ClearAll();
            controls.DisplayUpdater.Update();
        }
        catch (Exception error) { ShowSystemMediaWarning(error); }
    }

    private void SystemMediaFailed(Exception error)
    {
        ReleaseSystemMedia();
        ShowSystemMediaWarning(error);
    }

    private void ShowSystemMediaWarning(Exception error)
    {
        if (_closed || _failed) return;
        _systemMediaWarning = true;
        _status.IsOpen = true;
        _status.Severity = InfoBarSeverity.Warning;
        _status.Message = $"系统媒体控制不可用（{error.GetType().Name}），请使用播放窗口控制。";
    }
}
