using Microsoft.UI.Dispatching;
using Vela.Core;
using Vela.Player;
using Windows.Media;
using Windows.Storage.Streams;
using Windows.System.Display;

namespace Vela.App.Player;

/// <summary>
/// 系统媒体控制（SMTC：媒体键、音量浮层与锁屏上的「正在播放」）与播放期间防止熄屏 / 休眠。
/// 两个内核共用：SMTC 取自一个不播放任何内容的 <see cref="Windows.Media.Playback.MediaPlayer"/>
/// （未打包的桌面应用拿不到按窗口的 SMTC 实例，这是受支持的获取方式）。
/// 生命周期：随播放器窗口创建，窗口关闭时 <see cref="Dispose"/>。只在 UI 线程使用，系统回调经调度器回到 UI 线程。
/// </summary>
internal sealed class NowPlaying : IDisposable
{
    private readonly PlayerSession _session;
    private readonly DispatcherQueue _dispatcher;
    private readonly Windows.Media.Playback.MediaPlayer _carrier = new();
    private readonly SystemMediaTransportControls _controls;
    private readonly DisplayRequest _display = new();
    /// <summary>当前是否持有防熄屏请求（请求与释放须成对）。</summary>
    private bool _displayActive;
    /// <summary>已写入系统的条目标识与状态，避免每次刷新都重复更新。</summary>
    private (string Title, string? Subtitle, MediaPlaybackStatus Status, bool HasPrevious, bool HasNext)? _published;
    private bool _disposed;

    public NowPlaying(PlayerSession session, DispatcherQueue dispatcher)
    {
        _session = session;
        _dispatcher = dispatcher;
        _carrier.CommandManager.IsEnabled = false;
        _controls = _carrier.SystemMediaTransportControls;
        _controls.ButtonPressed += OnButtonPressed;
        if (_session.IsPrivate)
        {
            ClearSmtc();
        }
        else
        {
            _controls.IsEnabled = true;
            _controls.IsPlayEnabled = true;
            _controls.IsPauseEnabled = true;
        }
    }

    /// <summary>按会话当前状态同步；状态未变化时不做任何事。可高频调用。</summary>
    public void Update()
    {
        if (_disposed) return;
        var controller = _session.Controller;
        var status = controller.Engine.Status.Kind switch
        {
            PlaybackStatusKind.Playing or PlaybackStatusKind.Buffering => MediaPlaybackStatus.Playing,
            PlaybackStatusKind.Paused => MediaPlaybackStatus.Paused,
            PlaybackStatusKind.Loading => MediaPlaybackStatus.Changing,
            _ => MediaPlaybackStatus.Stopped
        };
        SetDisplayActive(status == MediaPlaybackStatus.Playing);

        if (_session.IsPrivate)
        {
            if (_published is not null || _controls.IsEnabled)
            {
                _published = null;
                ClearSmtc();
            }
            return;
        }

        if (!_controls.IsEnabled)
        {
            _controls.IsEnabled = true;
            _controls.IsPlayEnabled = true;
            _controls.IsPauseEnabled = true;
        }

        var snapshot = (_session.Title, _session.Subtitle, status, _session.PreviousItem is not null, _session.NextItem is not null);
        if (snapshot == _published) return;
        var titleChanged = _published is not { } previous || previous.Title != snapshot.Title || previous.Subtitle != snapshot.Subtitle;
        _published = snapshot;
        _controls.PlaybackStatus = status;
        _controls.IsPreviousEnabled = snapshot.Item4;
        _controls.IsNextEnabled = snapshot.Item5;
        if (!titleChanged) return;
        var updater = _controls.DisplayUpdater;
        updater.Type = MediaPlaybackType.Video;
        updater.VideoProperties.Title = _session.Title;
        updater.VideoProperties.Subtitle = _session.Subtitle ?? "";
        updater.Thumbnail = _session.Item is { } item && _session.PosterUrl(item) is { } poster ? RandomAccessStreamReference.CreateFromUri(poster) : null;
        updater.Update();
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed) return;
            var controller = _session.Controller;
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play:
                    controller.Engine.Play();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    controller.Engine.Pause();
                    break;
                case SystemMediaTransportControlsButton.Next:
                    _ = _session.PlayNextAsync();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    _ = _session.PlayPreviousAsync();
                    break;
            }
        });
    }

    private void SetDisplayActive(bool active)
    {
        if (active == _displayActive) return;
        _displayActive = active;
        if (active) _display.RequestActive();
        else _display.RequestRelease();
    }

    private void ClearSmtc()
    {
        _controls.DisplayUpdater.ClearAll();
        _controls.DisplayUpdater.Update();
        _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
        _controls.IsEnabled = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SetDisplayActive(false);
        _controls.ButtonPressed -= OnButtonPressed;
        ClearSmtc();
        _carrier.Dispose();
    }
}
