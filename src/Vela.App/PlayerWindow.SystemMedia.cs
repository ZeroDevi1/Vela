using Windows.Media;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前窗口的系统媒体控制；初始化失败或关闭后为空，不拥有额外播放引擎。</summary>
    private SystemMediaTransportControls? _systemMedia;
    /// <summary>上次向系统提交时间轴的时间，限制为每秒一次；切换媒体时重置。</summary>
    private DateTimeOffset _systemTimelineAt;
    /// <summary>已同步元数据的媒体 ID；切歌后重新提交标题与音乐信息。</summary>
    private string? _systemMediaItemId;

    /// <summary>绑定窗口 HWND 的系统控制并订阅事件；失败显示警告，保留应用内播放能力。</summary>
    private void InitializeSystemMedia()
    {
        try
        {
            _systemMedia = SystemMediaTransportControlsInterop.GetForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            _systemMedia.ButtonPressed += SystemButtonPressed;
            _systemMedia.PlaybackPositionChangeRequested += SystemPositionRequested;
            UpdateSystemMedia();
        }
        catch (Exception error) { SystemMediaFailed(error); }
    }

    /// <summary>同步真实加载、暂停、结束、队列边界与时间轴；互操作失败仅禁用系统集成并明确提示。</summary>
    private void UpdateSystemMedia()
    {
        UpdateDisplayRequest(!_closed && _loaded && !_switchingEpisode && !_focusSuspended && PlaybackFocus.Owns(this)
            && _item.Type is not ("Audio" or "AudioBook") && !_paused && _player?.GetText("eof-reached") == "no");
        if (_systemMedia is not { } controls) return;
        try
        {
            // 切换期间不能让排队的媒体键操作旧条目。
            var ownsFocus = PlaybackFocus.Owns(this) && !_focusSuspended;
            var ready = ownsFocus && _loaded && !_closed && !_switchingEpisode && _player is not null;
            controls.IsEnabled = !_closed && ownsFocus;
            controls.IsPlayEnabled = controls.IsPauseEnabled = ready;
            controls.IsNextEnabled = ready && !_qualityDialogOpen && !_playbackSettingsBusy && NextEpisodeButton.IsEnabled;
            controls.IsPreviousEnabled = ready && !_qualityDialogOpen && !_playbackSettingsBusy && _audioQueue is not null && (_positionTicks > TimeSpan.FromSeconds(3).Ticks || _audioQueue.Adjacent(-1) is not null);
            controls.PlaybackStatus = !ready ? MediaPlaybackStatus.Closed : _player!.GetText("eof-reached") == "yes"
                ? MediaPlaybackStatus.Stopped : _paused ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;
            if (_systemMediaItemId != _item.Id)
            {
                var display = controls.DisplayUpdater;
                display.ClearAll();
                var music = _item.Type is "Audio" or "AudioBook";
                display.Type = music ? MediaPlaybackType.Music : MediaPlaybackType.Video;
                if (music)
                {
                    display.MusicProperties.Title = _item.Name;
                    display.MusicProperties.Artist = string.Join(" / ", _item.Metadata.Artists);
                    display.MusicProperties.AlbumTitle = _item.Metadata.Album;
                }
                else display.VideoProperties.Title = _item.Name;
                display.Update();
                _systemMediaItemId = _item.Id;
                _systemTimelineAt = default;
            }
            if (DateTimeOffset.UtcNow - _systemTimelineAt < TimeSpan.FromSeconds(1)) return;
            // 未知时长或不可定位媒体使用零定位范围，不能发布上一首的时间轴。
            var duration = ready && Position.IsEnabled ? TimeSpan.FromSeconds(Position.Maximum) : TimeSpan.Zero;
            controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, EndTime = duration, MaxSeekTime = duration,
                Position = TimeSpan.FromTicks(Math.Clamp(_positionTicks, 0, duration.Ticks))
            });
            _systemTimelineAt = DateTimeOffset.UtcNow;
        }
        catch (Exception error) { SystemMediaFailed(error); }
    }

    /// <summary>将系统线程的媒体键交给 UI 线程；关闭后不再操作播放器。</summary>
    /// <param name="sender">触发事件的系统会话。</param>
    /// <param name="args">请求的媒体按钮。</param>
    private void SystemButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        var item = _item;
        var focusRevision = Volatile.Read(ref _focusRevision);
        DispatcherQueue.TryEnqueue(() => { if (focusRevision == _focusRevision && ReferenceEquals(item, _item) && ReferenceEquals(sender, _systemMedia)) HandleSystemButton(button); });
    }

    /// <summary>执行明确播放/暂停或串行切歌；未加载、切集中及关闭时丢弃请求，错误沿用播放失败处理。</summary>
    /// <param name="button">系统请求的按钮；未启用的按钮不执行。</param>
    private async void HandleSystemButton(SystemMediaTransportControlsButton button)
    {
        if (_closed || !_loaded || _switchingEpisode || _player is null || _focusSuspended || !PlaybackFocus.Owns(this)) return;
        // 设置预览/保存持有当前会话；暂停仍可用，但不能借媒体键切换或重建引擎。
        if ((_qualityDialogOpen || _playbackSettingsBusy) && button is SystemMediaTransportControlsButton.Next or SystemMediaTransportControlsButton.Previous) return;
        try
        {
            if (button is SystemMediaTransportControlsButton.Play or SystemMediaTransportControlsButton.Pause)
            {
                SetPaused(button == SystemMediaTransportControlsButton.Pause);
            }
            else if (button == SystemMediaTransportControlsButton.Next && NextEpisodeButton.IsEnabled)
            {
                _transitionTask = AdvanceEpisodeAsync();
                await _transitionTask;
            }
            else if (button == SystemMediaTransportControlsButton.Previous)
            {
                await PlayPreviousTrackAsync();
            }
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>将系统定位请求转交 UI 线程，并检查当前媒体是否仍允许定位。</summary>
    /// <param name="sender">请求所属系统会话。</param>
    /// <param name="args">目标时间，限制在当前媒体有效时长内。</param>
    private void SystemPositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var position = args.RequestedPlaybackPosition;
        var item = _item;
        var focusRevision = Volatile.Read(ref _focusRevision);
        DispatcherQueue.TryEnqueue(() =>
        {
            // 在回到 UI 线程之前若发生切歌，丢弃属于旧曲目的定位请求。
            if (focusRevision != _focusRevision || _focusSuspended || !PlaybackFocus.Owns(this) || !ReferenceEquals(item, _item) || !ReferenceEquals(sender, _systemMedia) || _closed || !_loaded || _switchingEpisode || _player is null || !Position.IsEnabled) return;
            try
            {
                _seekTimer.Stop();
                SeekTo(Math.Clamp(position.TotalSeconds, 0, Position.Maximum));
            }
            catch (Exception error) { ShowFailure(error); }
        });
    }

    /// <summary>解除事件并禁用系统会话；清理错误显式报告，不阻断原生播放器的独立资源释放。</summary>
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
        catch (Exception error) { ReportingFailed?.Invoke($"系统媒体控制释放失败（{error.GetType().Name}）。"); }
    }

    /// <summary>禁用不可用的系统控制并展示脱敏警告，不把互操作失败伪装成成功。</summary>
    /// <param name="error">互操作异常，只展示类型，避免泄露媒体信息。</param>
    private void SystemMediaFailed(Exception error)
    {
        ReleaseSystemMedia();
        ShowQueueStatus($"系统媒体控制不可用（{error.GetType().Name}），请使用播放窗口控制。", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }
}
