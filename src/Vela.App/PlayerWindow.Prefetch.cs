using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;
using Vela.Playback;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private sealed record PreparedEpisode(MediaServerClient Client, PlaybackOffer Offer, PlaybackSource Source, Uri Uri, MpvSession Player, string HardwareDecoding)
    {
        public bool EncodingStarted { get; set; }
    }
    private PreparedEpisode? _preparedEpisode;
    private CancellationTokenSource? _prefetchCancellation;
    private Task _prefetchTask = Task.CompletedTask;
    private Task _prefetchReleaseTask = Task.CompletedTask;
    private string? _prefetchAttemptItem;
    private bool _prefetchEnabled = true;

    /// <summary>仅在当前媒体至少缓存 30 秒且不在缓冲时启动一次预加载；条件不足时留待后续缓存轮询，不发网络请求。</summary>
    private void BeginNextEpisodePrefetch()
    {
        if (_closed || !_loaded || _switchingEpisode || !_prefetchEnabled || _preparedEpisode is not null || !_prefetchTask.IsCompleted || !_prefetchReleaseTask.IsCompleted ||
            _item.Type != "Episode" || string.IsNullOrWhiteSpace(_item.Metadata.SeriesId) || _prefetchAttemptItem == _item.Id) return;
        // file-loaded 只表示容器已打开，不能证明续播定位完成或当前集的带宽充足。
        if (_player is null || _player.GetText("paused-for-cache") == "yes" ||
            !double.TryParse(_player.GetText("demuxer-cache-duration"), CultureInfo.InvariantCulture, out var bufferedSeconds) ||
            !double.IsFinite(bufferedSeconds) || bufferedSeconds < 30) return;
        _prefetchAttemptItem = _item.Id;
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _prefetchTask = PrepareNextEpisodeAsync(_prefetchCancellation.Token);
    }

    private async Task PrepareNextEpisodeAsync(CancellationToken cancellationToken)
    {
        PreparedEpisode? pending = null;
        var client = _client;
        var current = _item;
        var video = _offer.VideoRequest;
        var hardwareDecoding = _hardwareDecoding;
        try
        {
            var next = await client.GetFollowingEpisodeAsync(_userId, current, cancellationToken);
            if (next is null) return;
            var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "downloads");
            if (System.IO.File.Exists(System.IO.Path.Combine(downloads, "downloads.db")))
            {
                var tasks = await new DownloadTaskStore(downloads).ListAsync();
                foreach (var task in tasks.Where(task => task.AccountId == _accountId && task.UserId == _userId &&
                    task.Selection.ItemId == next.Id && task.State == DownloadTaskState.Completed))
                {
                    using var local = DownloadLocalFile.OpenRead(task);
                    return;
                }
            }
            var offer = await client.GetPlaybackOfferAsync(_userId, next.Id, cancellationToken, false, video);
            // 尚无用户选择时不猜测多版本；常规切集仍显示版本选择。
            if (offer.Sources.Count != 1) return;
            var source = offer.Sources[0];
            var recall = await _trackPreferences.RecallAsync(next.Id, source, next.Metadata.SeriesId, cancellationToken);
            if (recall.Selection.AudioIndex is not null || recall.Selection.SubtitleIndex is not null)
            {
                offer = await client.GetPlaybackOfferAsync(_userId, next.Id, cancellationToken, false, video, recall.Selection);
                source = offer.Sources.Single(candidate => candidate.Id == source.Id);
            }
            var uri = await client.ResolvePlaybackStreamAsync(offer, source, false, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var player = await Task.Run(() => new MpvSession(_videoOutput.CreateOptions()));
            pending = new(client, offer, source, uri, player, hardwareDecoding);
            cancellationToken.ThrowIfCancellationRequested();
            player.Command("set", "hwdec", hardwareDecoding);
            foreach (var (name, value) in _videoProcessing.CreateOptions()) player.Command("set", name, value);
            player.Command("set", "pause", "yes");
            player.Command("set", "cache", "yes");
            player.Command("set", "cache-on-disk", "no");
            var bitrate = next.Metadata.Versions.FirstOrDefault(version => version.Id == source.Id)?.BitRate;
            var budget = PlaybackPrefetchBudget.Calculate(_cacheMiB, _cacheSeconds,
                bitrate is > 0 ? (int)Math.Min(bitrate.Value, int.MaxValue) : null, video.MaxBitrate);
            player.Command("set", "demuxer-max-bytes", budget.ToString(CultureInfo.InvariantCulture));
            player.Command("set", "demuxer-max-back-bytes", "0");
            player.Command("set", "cache-secs", Math.Min(45, _cacheSeconds).ToString(CultureInfo.InvariantCulture));
            pending.EncodingStarted = client.GetPlaybackMethod(offer, source) != PlaybackMethod.DirectPlay;
            player.Command("loadfile", uri.AbsoluteUri);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var count = 0; count < 64; count++)
                {
                    var id = player.PollEvent();
                    if (id == 0) break;
                    if (id != 8) continue;
                    _preparedEpisode = pending;
                    pending = null;
                    return;
                }
                await Task.Delay(50, cancellationToken);
            }
            throw new TimeoutException("下一集预加载超时。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowQueueStatus($"下一集预加载未完成（{error.GetType().Name}），切集时将正常加载。", InfoBarSeverity.Warning);
        }
        finally { if (pending is not null) await ReleasePreparedEpisodeAsync(pending); }
    }

    private async Task DrainPrefetchAsync(bool discard)
    {
        _prefetchCancellation?.Cancel();
        await _prefetchTask;
        if (!discard) return;
        ReleaseCachedPrefetch();
        await _prefetchReleaseTask;
    }

    // 缓存设置、错误处理和关闭可能在 await 处交错；已摘下的会话仍须由统一清理链持有。
    private void ReleaseCachedPrefetch()
    {
        var prepared = _preparedEpisode;
        _preparedEpisode = null;
        if (prepared is not null) _prefetchReleaseTask = ReleaseAfterPreviousAsync(_prefetchReleaseTask, prepared);
    }

    private async Task ReleaseAfterPreviousAsync(Task previous, PreparedEpisode prepared)
    {
        await previous;
        await ReleasePreparedEpisodeAsync(prepared);
    }

    private bool PreparedEpisodeIsHealthy()
    {
        if (_preparedEpisode is not { } prepared) return false;
        try
        {
            // file-loaded 后仍可能发生解码或取流失败；在停止当前媒体前消费迟到事件。
            for (var count = 0; count < 64; count++)
            {
                var id = prepared.Player.PollEvent();
                if (id == 0) return prepared.Player.GetText("idle-active") != "yes" && prepared.Player.GetText("eof-reached") != "yes";
                if (id is 1 or 7) return false;
            }
            return false;
        }
        catch (Exception error)
        {
            ShowQueueStatus($"下一集预加载已失效（{error.GetType().Name}），将正常加载。", InfoBarSeverity.Warning);
            return false;
        }
    }

    private bool PreparedEpisodeMatches(MediaServerClient client, PlaybackOffer offer, PlaybackSource source) =>
        _preparedEpisode is { } prepared && ReferenceEquals(prepared.Client, client) &&
        prepared.HardwareDecoding == _hardwareDecoding && prepared.Offer.ItemId == offer.ItemId && prepared.Source.Id == source.Id &&
        prepared.Offer.VideoRequest == offer.VideoRequest && prepared.Offer.TrackSelection == offer.TrackSelection &&
        prepared.Offer.CompatibleAudio == offer.CompatibleAudio &&
        prepared.Source.UseOriginalFile == source.UseOriginalFile && prepared.Source.IsStrm == source.IsStrm &&
        prepared.Source.RemoteUri == source.RemoteUri &&
        prepared.Source.DefaultAudioStreamIndex == source.DefaultAudioStreamIndex &&
        prepared.Source.DefaultSubtitleStreamIndex == source.DefaultSubtitleStreamIndex &&
        prepared.Source.Tracks.SequenceEqual(source.Tracks) &&
        client.GetPlaybackMethod(prepared.Offer, prepared.Source) == client.GetPlaybackMethod(offer, source) &&
        PreparedEpisodeIsHealthy();

    private async Task ReleasePreparedEpisodeAsync(PreparedEpisode prepared)
    {
        try { await Task.Run(prepared.Player.Dispose); }
        catch (Exception error) { ReportingFailed?.Invoke($"预加载播放器释放失败（{error.GetType().Name}）。"); }
        finally
        {
            try { if (prepared.EncodingStarted) await prepared.Client.StopEncodingAsync(prepared.Offer, prepared.Source, CancellationToken.None); }
            catch (Exception error) { ReportingFailed?.Invoke($"下一集预加载编码停止失败（{error.GetType().Name}）。"); }
        }
    }
}
