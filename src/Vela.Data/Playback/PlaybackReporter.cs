using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>
/// 播放状态上报的节流与生命周期管理。规则：
/// 起播发送 Start；之后每 <see cref="ProgressInterval"/> 发送 <c>timeupdate</c>，暂停 / 继续 / 拖动后立即发送；
/// 停止时发送 Stopped，转码时再结束服务器端转码进程。
/// 上报失败只通过 <paramref name="onFailure"/> 通知（记日志），不影响播放：服务器暂时不可达时下次心跳会带上最新位置。
/// 只在界面线程调用；网络请求在后台串行发送，保证 Start → Progress → Stopped 按顺序到达服务器。
/// </summary>
/// <param name="send">发送一次上报；默认调用 <see cref="MediaServerClient.ReportPlaybackAsync"/>（测试可替换）。</param>
/// <param name="onFailure">上报失败时回调（事件名、原因），可能在任意线程调用。</param>
public sealed class PlaybackReporter(
    MediaServerClient client, PlaybackReportState state, bool isTranscoding, TimeProvider? time = null,
    Func<PlaybackReportEvent, PlaybackReportState, Task>? send = null, Action<string, string>? onFailure = null)
{
    /// <summary>进度心跳间隔。与官方客户端一致，过于频繁会加重服务器数据库写入。</summary>
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<PlaybackReportEvent, PlaybackReportState, Task> _send = send ?? ((playbackEvent, snapshot) => client.ReportPlaybackAsync(playbackEvent, snapshot));
    private PlaybackReportState _state = state;
    private DateTimeOffset _lastProgressAt = DateTimeOffset.MinValue;
    private bool _started;
    private bool _stopped;
    /// <summary>串行发送链的末尾。</summary>
    private Task _chain = Task.CompletedTask;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _lastProgressAt = _time.GetUtcNow();
        Send(PlaybackReportEvent.Start, _state);
    }

    /// <summary>由播放循环约每秒调用一次；内部判断是否需要发送。</summary>
    /// <param name="position">当前位置（秒）。</param>
    public void Tick(double position, bool isPaused)
    {
        if (!_started || _stopped) return;
        var pauseChanged = isPaused != _state.IsPaused;
        _state = _state with { Position = position, IsPaused = isPaused };
        var now = _time.GetUtcNow();
        if (pauseChanged)
        {
            _lastProgressAt = now;
            Send(isPaused ? PlaybackReportEvent.Pause : PlaybackReportEvent.Unpause, _state);
        }
        else if (!isPaused && now - _lastProgressAt >= ProgressInterval)
        {
            _lastProgressAt = now;
            Send(PlaybackReportEvent.TimeUpdate, _state);
        }
    }

    /// <summary>拖动或切换轨道后立即同步位置。</summary>
    public void Flush(double position, int? audioStreamIndex, int? subtitleStreamIndex)
    {
        if (!_started || _stopped) return;
        _state = _state with { Position = position, AudioStreamIndex = audioStreamIndex, SubtitleStreamIndex = subtitleStreamIndex };
        _lastProgressAt = _time.GetUtcNow();
        Send(PlaybackReportEvent.TimeUpdate, _state);
    }

    /// <summary>结束上报：排在已有上报之后发送 Stopped，转码时再结束服务器端转码进程。重复调用无效。</summary>
    /// <returns>全部发送完成的任务；调用方关闭界面时通常不需要等待。</returns>
    public Task StopAsync(double position)
    {
        if (!_started || _stopped) return _chain;
        _stopped = true;
        _state = _state with { Position = position };
        Send(PlaybackReportEvent.Stopped, _state);
        if (isTranscoding && _state.PlaySessionId is { } session)
        {
            var previous = _chain;
            _chain = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    await client.StopActiveEncodingsAsync(session).ConfigureAwait(false);
                }
                catch (ApiException error)
                {
                    onFailure?.Invoke("StopEncoding", error.Message);
                }
            });
        }
        return _chain;
    }

    private void Send(PlaybackReportEvent playbackEvent, PlaybackReportState snapshot)
    {
        var previous = _chain;
        _chain = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try
            {
                await _send(playbackEvent, snapshot).ConfigureAwait(false);
            }
            catch (ApiException error)
            {
                onFailure?.Invoke(playbackEvent.ToString(), error.Message);
            }
        });
    }
}

/// <summary>片头 / 片尾区段来源：Jellyfin 优先 MediaSegments（10.10+），其余回退到章节标记（Emby <c>IntroStart</c> 等）。</summary>
public sealed class PlaybackSegmentProvider(CommunitySegmentsClient community)
{
    /// <summary>
    /// 拿不到任何区段时返回空列表，不视为错误：片段是锦上添花，不能阻断播放。
    /// 单集再用社区数据库（TheIntroDB / IntroDB）补充服务器没有的区段类型。
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<IReadOnlyList<PlaybackSegment>> SegmentsAsync(MediaItem item, MediaServerClient client, CancellationToken cancellationToken = default)
    {
        var server = await ServerSegmentsAsync(item, client, cancellationToken).ConfigureAwait(false);
        if (item is not { Kind: MediaItemKind.Episode, ParentIndexNumber: { } season, IndexNumber: { } episode }) return server;

        // 社区数据库按剧集的外部 id 查询；剧集信息取不到时退回单集自己的 id。
        MediaItem? series = null;
        if (item.SeriesId is { } seriesId)
        {
            try
            {
                series = await client.ItemAsync(seriesId, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiException)
            {
                // 剧集信息取不到：用单集自己的外部 id。
            }
        }
        string? Provider(string name) =>
            (series?.ProviderIds.GetValueOrDefault(name) ?? item.ProviderIds.GetValueOrDefault(name))?.Trim() is { Length: > 0 } value ? value : null;
        var tmdb = Provider("tmdb");
        var imdb = Provider("imdb");
        if (tmdb is null && imdb is null) return server;
        var extra = await community.SegmentsAsync(tmdb, imdb, season, episode, cancellationToken).ConfigureAwait(false);
        return PlaybackSegment.Merging(server, extra);
    }

    private static async Task<IReadOnlyList<PlaybackSegment>> ServerSegmentsAsync(MediaItem item, MediaServerClient client, CancellationToken cancellationToken)
    {
        if (client.Kind == MediaServerKind.Jellyfin)
        {
            try
            {
                var segments = await client.MediaSegmentsAsync(item.Id, cancellationToken).ConfigureAwait(false);
                if (segments.Count > 0) return [.. segments.OrderBy(segment => segment.Start)];
            }
            catch (ApiException)
            {
                // 旧版 Jellyfin 没有该接口：回退章节标记。
            }
        }
        return MediaChapter.Segments(item.Chapters);
    }
}
