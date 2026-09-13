using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private Task _trackSaveTask = Task.CompletedTask;
    private PlaybackTrackSelection? _pendingTrackMemory;
    private string? _trackRestoreWarning;

    private async Task<(PlaybackOffer Offer, PlaybackSource Source)> RestoreRememberedTracksAsync(MediaItem item, PlaybackOffer offer, PlaybackSource source)
    {
        _trackRestoreWarning = null;
        try
        {
            var recall = await _trackPreferences.RecallAsync(item.Id, source, item.Type == "Episode" ? item.Metadata.SeriesId : null, _lifetime.Token);
            if (recall.Unmatched) _trackRestoreWarning = "部分记忆轨道在此版本中没有唯一匹配，已使用服务器默认选择。";
            if (recall.Selection.AudioIndex is null && recall.Selection.SubtitleIndex is null) return (offer, source);
            var selectedOffer = await _client.GetPlaybackOfferAsync(_userId, item.Id, _lifetime.Token, offer.CompatibleAudio, offer.VideoRequest, recall.Selection);
            var selectedSource = selectedOffer.Sources.Single(candidate => candidate.Id == source.Id);
            _client.GetPlaybackMethod(selectedOffer, selectedSource);
            return (selectedOffer, selectedSource);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            // 可选本地记忆不能阻止用户使用服务端默认轨道；失败明确可见，不覆盖损坏记录。
            _trackRestoreWarning = $"轨道记忆未能恢复（{error.GetType().Name}），本次使用服务器默认选择。";
            return (offer, source);
        }
    }

    private PlaybackTrackSelection CurrentSourceTracks()
    {
        if (!_loaded && _lastPlaybackTracks is { } previous && previous.ItemId == _item.Id && previous.Tracks.MediaSourceId == _source.Id)
            return previous.Tracks;
        if (_loaded && _player is not null && _client.GetPlaybackMethod(_offer, _source) == PlaybackMethod.DirectPlay)
            return new(_source.Id, SourceIndexForNativeTrack("audio", _player.GetText("aid")), SourceIndexForNativeTrack("sub", _player.GetText("sid")));
        return new(_source.Id, _offer.TrackSelection?.AudioIndex ?? _source.DefaultAudioStreamIndex,
            _offer.TrackSelection?.SubtitleIndex ?? _source.DefaultSubtitleStreamIndex);
    }

    private int? SourceIndexForNativeTrack(string type, string? id)
    {
        if (_player is null || id is null) return null;
        if (type == "sub" && id == "no") return -1;
        if (type == "sub")
        {
            var external = _externalSubtitleIds.Where(entry => entry.Value == id).ToArray();
            if (external.Length == 1) return external[0].Key;
        }
        var count = int.Parse(_player.GetText("track-list/count") ?? "0", CultureInfo.InvariantCulture);
        for (var index = 0; index < count; index++)
        {
            var prefix = $"track-list/{index}/";
            if (_player.GetText(prefix + "type") != type || _player.GetText(prefix + "id") != id || _player.GetText(prefix + "external") == "yes") continue;
            if (int.TryParse(_player.GetText(prefix + "ff-index"), CultureInfo.InvariantCulture, out var streamIndex) &&
                _source.Tracks.Count(track => track.Type == (type == "audio" ? "Audio" : "Subtitle") && track.Index == streamIndex) == 1)
                return streamIndex;
        }
        return null;
    }

    private void AddSourceTracks(MenuFlyout flyout)
    {
        var selected = CurrentSourceTracks();
        foreach (var type in new[] { "Audio", "Subtitle" })
        {
            var menu = new MenuFlyoutSubItem { Text = type == "Audio" ? "音轨" : "字幕" };
            void Add(string name, int index, bool current)
            {
                var choice = new ToggleMenuFlyoutItem { Text = name, IsChecked = current, Tag = (_offer.PlaySessionId, type, index) };
                choice.Click += SourceTrackSelected;
                menu.Items.Add(choice);
            }
            if (type == "Subtitle") Add("关闭字幕", -1, selected.SubtitleIndex == -1);
            foreach (var track in _source.Tracks.Where(track => track.Type == type))
                Add(track.Name + (track.External ? " · 外部" : ""), track.Index, track.Index == (type == "Audio" ? selected.AudioIndex : selected.SubtitleIndex));
            menu.IsEnabled = menu.Items.Count > 0;
            flyout.Items.Add(menu);
        }
        var reset = new MenuFlyoutItem { Text = "恢复默认并清除轨道记忆", Tag = _offer.PlaySessionId };
        ToolTipService.SetToolTip(reset, "清除当前版本及共用剧集偏好，其他单集的独立记忆保留");
        reset.Click += ResetTracksSelected;
        flyout.Items.Add(reset);
    }

    private async void ResetTracksSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || !Equals(((MenuFlyoutItem)sender).Tag, _offer.PlaySessionId)) return;
        _transitionTask = ResetDefaultTracksAsync();
        await _transitionTask;
    }

    private async Task ResetDefaultTracksAsync()
    {
        _switchingEpisode = true;
        UpdateQueueControls();
        try
        {
            await _trackSaveTask;
            await _trackPreferences.ResetAsync(_item.Id, _source.Id, _item.Type == "Episode" ? _item.Metadata.SeriesId : null, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            await AdvanceEpisodeAsync(reconfigure: new(_offer.VideoRequest, new(_source.Id)));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { ShowQueueStatus($"恢复默认轨道失败（{error.GetType().Name}），部分记忆可能已清除。", InfoBarSeverity.Warning); }
        finally { _switchingEpisode = false; if (!_closed) UpdateQueueControls(); }
    }

    private async void SourceTrackSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || _player is null) return;
        try
        {
            var (session, type, index) = ((string, string, int))((ToggleMenuFlyoutItem)sender).Tag;
            if (session != _offer.PlaySessionId) return;
            var change = new PlaybackTrackSelection(_source.Id, type == "Audio" ? index : null, type == "Subtitle" ? index : null);
            if (_client.GetPlaybackMethod(_offer, _source) != PlaybackMethod.DirectPlay)
            {
                var current = CurrentSourceTracks();
                var desired = current with { AudioIndex = change.AudioIndex ?? current.AudioIndex, SubtitleIndex = change.SubtitleIndex ?? current.SubtitleIndex };
                _transitionTask = AdvanceEpisodeAsync(reconfigure: new(_offer.VideoRequest, desired, change));
                await _transitionTask;
                return;
            }
            if (type == "Subtitle" && index == -1) _player.Command("set", "sid", "no");
            else if (type == "Subtitle" && _source.ExternalSubtitles.SingleOrDefault(subtitle => subtitle.Index == index) is { } external) LoadExternalSubtitle(external);
            else if (!SelectDemuxTrack(type == "Audio" ? "audio" : "sub", type == "Audio" ? "aid" : "sid", index))
            {
                ShowQueueStatus("此轨道无法与当前播放流唯一对应，请在“当前播放流”菜单中手动选择。", InfoBarSeverity.Warning);
                return;
            }
            _trackSaveTask = RememberSelectionAsync(_item, _source, change);
            await _trackSaveTask;
        }
        catch (Exception error) { ShowQueueStatus($"轨道切换失败（{error.GetType().Name}），未保存该选择。", InfoBarSeverity.Warning); }
    }

    private async Task RememberSelectionAsync(MediaItem item, PlaybackSource source, PlaybackTrackSelection selection)
    {
        try
        {
            await _trackPreferences.RememberAsync(item.Id, source, item.Type == "Episode" ? item.Metadata.SeriesId : null,
                selection.AudioIndex, selection.SubtitleIndex, CancellationToken.None);
        }
        catch (Exception error)
        {
            var message = $"轨道已切换，但本地记忆保存失败（{error.GetType().Name}）。";
            if (_item.Id == item.Id && _source.Id == source.Id) ShowQueueStatus(message, InfoBarSeverity.Warning);
            if (_closed) ReportingFailed?.Invoke(message);
        }
    }
}
