using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private readonly TraktConnectionService _trakt = new(new TraktConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "trakt.bin")));
    private TraktPlaybackSession? _traktSession;
    private TraktScrobbleMedia? _traktMedia;
    private bool _traktAttempted;
    private double _traktDuration;
    private Task _traktTask = Task.CompletedTask;

    private void ObserveTrakt(double seconds, double duration, bool paused, bool ended)
    {
        if (!_loaded || _switchingEpisode || _closed || _item.Type is not ("Movie" or "Episode")) return;
        var knownDuration = double.IsFinite(duration) && duration > 0;
        if (!knownDuration && DateTimeOffset.UtcNow - _startedAt < TimeSpan.FromSeconds(10)) return;
        if (knownDuration) _traktDuration = duration;
        if (_traktTask.IsCompleted) _traktTask = ReportTraktAsync(seconds, duration, paused, ended);
    }

    private async Task ReportTraktAsync(double seconds, double duration, bool paused, bool ended)
    {
        // 上报不阻塞 MPV 或媒体服务器心跳；整个请求链有界，关闭仍可等待一次最终状态。
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            if (!_traktAttempted)
            {
                _traktAttempted = true;
                _traktSession = await _trakt.CreatePlaybackSessionAsync(timeout.Token);
                if (_traktSession is null) return;
                _traktMedia = TraktScrobbleMedia.FromItem(_item);
                if (_traktMedia is null && _item.Type is "Movie" or "Episode")
                    throw new InvalidOperationException("缺少电影或单集自身的外部编号，未向 Trakt 上报。");
                if (!double.IsFinite(duration) || duration <= 0)
                    throw new InvalidOperationException("视频时长未知，未向 Trakt 上报；本条目不再自动重试。");
            }
            if (_traktSession is not null && _traktMedia is not null)
                await _traktSession.ObserveAsync(_traktMedia, seconds, duration, paused, ended, timeout.Token);
        }
        catch (Exception error)
        {
            _traktSession = null;
            var message = error is InvalidOperationException ? error.Message : $"Trakt 播放上报未完成（{error.GetType().Name}），本条目不再自动重试。";
            ReportingFailed?.Invoke(message);
            if (!_closed) ShowQueueStatus(message, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            try
            {
                var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
                System.IO.Directory.CreateDirectory(directory);
                await System.IO.File.AppendAllTextAsync(System.IO.Path.Combine(directory, "playback-errors.log"),
                    $"{DateTimeOffset.UtcNow:O} Trakt {error.GetType().Name}{Environment.NewLine}");
            }
            catch (Exception logError) when (logError is System.IO.IOException or UnauthorizedAccessException)
            { ReportingFailed?.Invoke("Trakt 上报失败，且本机错误日志无法保存。"); }
        }
    }

    private async Task PauseFailedTraktAsync(Task previous)
    {
        await previous;
        if (_traktAttempted && _traktDuration > 0)
            await ReportTraktAsync(_positionTicks / 10_000_000d, _traktDuration, true, false);
    }

    private async Task FinishTraktAsync(bool restarting = false)
    {
        await _traktTask;
        if (_traktAttempted && _traktDuration > 0)
            await ReportTraktAsync(_positionTicks / 10_000_000d, _traktDuration, true, !restarting);
        if (!restarting) { _traktSession = null; _traktMedia = null; _traktAttempted = false; _traktDuration = 0; }
    }
}
