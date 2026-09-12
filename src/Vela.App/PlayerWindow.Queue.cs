using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Playback;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前切集任务，关闭窗口必须等待其取消及资源收尾。</summary>
    private Task _transitionTask = Task.CompletedTask;
    /// <summary>切集准备或提交中，阻止手动与自动切集重复执行。</summary>
    private bool _switchingEpisode;
    /// <summary>当前媒体的自然结束已处理，失败或取消后不会每 100 ms 自动重试。</summary>
    private bool _endHandled;
    /// <summary>服务器已确认当前是最后一集。</summary>
    private bool _lastEpisode;
    /// <summary>完整音频队列；视频或单独打开音频时为空。</summary>
    private readonly AudioQueue? _audioQueue;

    /// <summary>按系列或音频队列身份显示连续播放入口，准备期间禁用重复命令。</summary>
    private void UpdateQueueControls()
    {
        var available = _audioQueue is not null || _item.Type == "Episode" && !string.IsNullOrWhiteSpace(_item.Metadata.SeriesId);
        NextEpisodeButton.Visibility = AutoNext.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        var nextLabel = _audioQueue is null ? "下一集" : "下一首";
        ToolTipService.SetToolTip(NextEpisodeButton, nextLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NextEpisodeButton, nextLabel);
        NextEpisodeButton.IsEnabled = available && _loaded && !_switchingEpisode && (_audioQueue is null ? !_lastEpisode : _audioQueue.Adjacent(1) is not null);
        PreviousTrackButton.Visibility = QueueButton.Visibility = RepeatQueue.Visibility = ShuffleQueue.Visibility = _audioQueue is null ? Visibility.Collapsed : Visibility.Visible;
        PreviousTrackButton.IsEnabled = QueueButton.IsEnabled = _audioQueue is not null && _loaded && !_switchingEpisode;
        RepeatQueue.IsEnabled = ShuffleQueue.IsEnabled = !_switchingEpisode;
        LyricsButton.IsEnabled = !_switchingEpisode;
        CompatibleAudioButton.IsEnabled = !_switchingEpisode;
        CompatibleAudioButton.Content = _offer.CompatibleAudio ? "重试兼容音频" : "使用兼容音频重新播放";
        RewindButton.IsEnabled = ForwardButton.IsEnabled = _loaded && _canSeek && !_switchingEpisode && !_closed;
        UpdateSystemMedia();
    }

    /// <summary>通过引擎 eof-reached 判定结束，不用估算剩余时长触发提前切集。</summary>
    private void CheckEpisodeEnd()
    {
        if (!_loaded || _switchingEpisode || _sleepPauseRequested || _endHandled || _lastEpisode || AutoNext.IsChecked != true ||
            (_audioQueue is null && (_item.Type != "Episode" || string.IsNullOrWhiteSpace(_item.Metadata.SeriesId)))) return;
        if (_player?.GetText("eof-reached") != "yes") return;
        _endHandled = true;
        _transitionTask = AdvanceEpisodeAsync(_audioQueue?.NextOnEnd());
    }

    /// <summary>按当前固定账号查找并播放下一集，多版本仍需明确选择。</summary>
    /// <param name="sender">下一集按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void NextEpisodeClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || _lastEpisode) return;
        _transitionTask = AdvanceEpisodeAsync();
        await _transitionTask;
    }

    /// <summary>准备下一项或当前音频兼容重试，串行结束旧播放并创建新引擎；准备失败保留当前媒体并明确报错。</summary>
    /// <param name="queueIndex">音频队列中用户选择的索引；null 表示自动选择下一项，视频忽略此参数。</param>
    /// <param name="retryCompatibleAudio">明确重试当前音频的 MP3 转码，保留条目、版本和当前位置；false 按队列切换。</param>
    /// <returns>新加载命令提交、无下一集、取消或错误展示后完成；关闭流程等待此任务。</returns>
    private async Task AdvanceEpisodeAsync(int? queueIndex = null, bool retryCompatibleAudio = false)
    {
        _switchingEpisode = true;
        UpdateQueueControls();
        var committing = false;
        try
        {
            if (retryCompatibleAudio && _item.Type is not ("Audio" or "AudioBook")) throw new InvalidOperationException("兼容模式仅支持音频。");
            var targetIndex = retryCompatibleAudio ? _audioQueue?.Index : _audioQueue is null ? null : queueIndex ?? _audioQueue.Adjacent(1);
            var next = retryCompatibleAudio ? _item with { PositionTicks = _positionTicks }
                : _audioQueue is null ? await _client.GetFollowingEpisodeAsync(_userId, _item, _lifetime.Token)
                : targetIndex is { } index ? await _client.GetItemAsync(_userId, _audioQueue.Items[index].Id, _lifetime.Token) : null;
            if (next is null)
            {
                _lastEpisode = true;
                ShowQueueStatus(_audioQueue is null ? "已是本系列最后一集。" : "播放队列已结束。", InfoBarSeverity.Informational);
                return;
            }
            if (_audioQueue is not null && !retryCompatibleAudio)
            {
                if (next.Type is not ("Audio" or "AudioBook")) throw new InvalidDataException("队列曲目类型已改变。");
                // 歌单切歌和循环从曲目开头开始，不能沿用刚上报的末尾位置导致立即再次 EOF。
                next = next with { PositionTicks = 0 };
            }
            var offer = await _client.GetPlaybackOfferAsync(_userId, next.Id, _lifetime.Token, retryCompatibleAudio || _offer.CompatibleAudio);
            // 当前项兼容重试必须保持版本身份，源已消失时明确失败，不能默选另一版本。
            var source = retryCompatibleAudio ? offer.Sources.SingleOrDefault(candidate => candidate.Id == _source.Id)
                ?? throw new InvalidDataException("原音频版本已不可用。") : await ChooseNextSourceAsync(offer);
            if (source is null) return;
            _lifetime.Token.ThrowIfCancellationRequested();
            if ((offer.CompatibleAudio ? !source.CanTranscode : !source.CanDirectPlay && !source.IsStrm && source.RemoteUri is null) || source.RequiresOpening)
                throw new NotSupportedException("服务器未允许所选播放方式。");

            // 从此处开始停止旧时钟；所有旧上报必须结束，才能改变条目与版本身份。
            committing = true;
            StopPreview();
            _timer.Stop();
            _seekTimer.Stop();
            _player?.Command("set", "pause", "yes");
            if (_player?.GetPosition() is { } position) _positionTicks = checked((long)(Math.Max(0, position) * 10_000_000));
            if (retryCompatibleAudio) next = next with { PositionTicks = _positionTicks };
            await _reportTask;
            await _lyricsTask;
            await _musicArtworkTask;
            await _previewTask;
            if (_reportState.Stop()) await ReportAsync("Stopped", _positionTicks, true);
            if (_attached != 0) { MpvSession.Attach(VideoPanel, 0); _attached = 0; }
            var oldPlayer = _player;
            _player = null;
            if (oldPlayer is not null) await Task.Run(oldPlayer.Dispose);
            await _releaseTask;
            await _encodingStopTask;
            _encodingStopTask = StopActiveEncodingAsync(Task.CompletedTask);
            await _encodingStopTask;
            _lifetime.Token.ThrowIfCancellationRequested();

            // 轨道 ID、跳过区间和续播状态都属于单个文件，不能带入下一集。
            _item = next;
            if (targetIndex is { } committedIndex) _audioQueue!.Commit(committedIndex);
            _offer = offer;
            _source = source;
            _reportState.Reset();
            _loaded = _canSeek = _paused = _endHandled = _lastEpisode = _segmentsInitialized = false;
            _activeSegment = null;
            _externalSubtitleIds.Clear();
            _vrShader = null;
            // 歌词缓存也属于单曲，旧响应已等待结束；新曲目必须重新读取。
            _lyrics = null;
            _previewKey = null;
            _previewBytes = null;
            LyricsPanel.Visibility = Visibility.Collapsed;
            LyricsText.Text = CurrentLyric.Text = "";
            _positionTicks = next.PositionTicks;
            UpdateMediaTitle();
            _musicArtworkTask = UpdateMusicPresentationAsync();
            PauseButton.IsEnabled = Position.IsEnabled = TracksButton.IsEnabled = AdjustButton.IsEnabled = ChaptersButton.IsEnabled = false;
            SkipSegmentButton.Visibility = Visibility.Collapsed;
            ShowQueueStatus(_audioQueue is null ? "正在准备下一集…" : "正在准备曲目…", InfoBarSeverity.Informational);
            await InitializePlaybackAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            // 保留脱敏失败；不会静默跳过失败单集或换成其他版本。
            if (committing) ShowFailure(error);
            else ShowQueueStatus($"连续播放加载失败（{error.GetType().Name}）。", InfoBarSeverity.Error);
        }
        finally
        {
            _switchingEpisode = false;
            if (!_closed) UpdateQueueControls();
        }
    }

    /// <summary>下一集多版本选择；自动播放也不能默选列表首项，关闭时取消对话框。</summary>
    /// <param name="offer">下一集独立协商得到的全部版本。</param>
    /// <returns>唯一版本或用户所选版本；取消返回 null。</returns>
    private async Task<PlaybackSource?> ChooseNextSourceAsync(PlaybackOffer offer)
    {
        if (offer.Sources.Count == 1) return offer.Sources[0];
        var choices = new ComboBox { ItemsSource = offer.Sources, DisplayMemberPath = "Name", PlaceholderText = "选择媒体版本" };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "连续播放版本", Content = choices,
            PrimaryButtonText = "播放", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
        choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedItem is PlaybackSource;
        using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
        var result = await dialog.ShowAsync();
        _lifetime.Token.ThrowIfCancellationRequested();
        return result == ContentDialogResult.Primary ? (PlaybackSource)choices.SelectedItem : null;
    }

    /// <summary>显示切集阶段信息，关闭中的窗口不再接受迟到更新。</summary>
    /// <param name="message">不含地址或凭据的中文信息。</param>
    /// <param name="severity">成功空队列、加载中或失败的严重级别。</param>
    private void ShowQueueStatus(string message, InfoBarSeverity severity)
    {
        if (_closed) return;
        PlaybackStatus.IsOpen = true;
        PlaybackStatus.Message = message;
        PlaybackStatus.Severity = severity;
    }
}
