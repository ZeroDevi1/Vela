using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>文件载入后应用服务器默认轨道；转换流的索引已重排，音轨由服务器协商决定，不套用原文件索引。</summary>
    private void ApplyServerDefaultTracks()
    {
        if (_player is null) return;
        var warnings = new List<string>();
        if (_trackRestoreWarning is { } restoreWarning) warnings.Add(restoreWarning);
        try
        {
            var direct = _client.GetPlaybackMethod(_offer, _source) == PlaybackMethod.DirectPlay;
            var audioIndex = _offer.TrackSelection?.AudioIndex ?? _source.DefaultAudioStreamIndex;
            var subtitleIndex = _offer.TrackSelection?.SubtitleIndex ?? _source.DefaultSubtitleStreamIndex;
            if (direct && audioIndex is >= 0 && !SelectDemuxTrack("audio", "aid", audioIndex.Value))
                warnings.Add("服务器默认音轨未找到，请手动选择音轨。");
            if (subtitleIndex == -1) _player.Command("set", "sid", "no");
            else if (subtitleIndex is >= 0)
            {
                var index = subtitleIndex.Value;
                var external = _source.ExternalSubtitles.SingleOrDefault(subtitle => subtitle.Index == index);
                if (external is not null) LoadExternalSubtitle(external);
                else if (direct && !SelectDemuxTrack("sub", "sid", index))
                    warnings.Add("服务器默认字幕未找到，请手动选择字幕。");
                else if (!direct && !_source.Tracks.Any(track => track.Index == index && track.Type == "Subtitle" && track.DeliveryMethod == "Encode"))
                    warnings.Add("所选字幕没有返回可加载的独立轨道或烧录确认，请检查字幕菜单。");
            }
        }
        catch (Exception error)
        {
            // 轨道初始化失败不伪装为媒体加载失败，也不泄露字幕地址。
            warnings.Add($"默认轨道设置失败（{error.GetType().Name}），请手动选择。");
        }
        var remember = _pendingTrackMemory;
        _pendingTrackMemory = null;
        if (remember is not null && warnings.Count == 0) _trackSaveTask = RememberSelectionAsync(_item, _source, remember);
        if (warnings.Count > 0) ShowQueueStatus(string.Join(" ", warnings), InfoBarSeverity.Warning);
    }

    /// <summary>仅对未重封装的原文件，以 FFmpeg 流索引匹配 MPV 实际轨道 ID；缺失或重复时不猜测。</summary>
    private bool SelectDemuxTrack(string type, string property, int streamIndex)
    {
        if (_player is null) return false;
        var count = int.Parse(_player.GetText("track-list/count") ?? "0", CultureInfo.InvariantCulture);
        var matches = new List<string>();
        for (var index = 0; index < count; index++)
        {
            var prefix = $"track-list/{index}/";
            if (_player.GetText(prefix + "type") != type || _player.GetText(prefix + "external") == "yes") continue;
            if (int.TryParse(_player.GetText(prefix + "ff-index"), CultureInfo.InvariantCulture, out var ffIndex) && ffIndex == streamIndex &&
                _player.GetText(prefix + "id") is { } id) matches.Add(id);
        }
        if (matches.Count != 1) return false;
        _player.Command("set", property, matches[0]);
        return _player.GetText(property) == matches[0];
    }

    private void LoadExternalSubtitle(PlaybackSubtitle subtitle)
    {
        if (_player is null) return;
        if (_externalSubtitleIds.TryGetValue(subtitle.Index, out var existing))
        {
            _player.Command("set", "sid", existing);
            return;
        }
        var uri = _client.GetSubtitleUri(_offer, _source, subtitle);
        _player.Command("sub-add", uri.AbsoluteUri, "cached", subtitle.Name);
        var id = _player.GetText("sid");
        if (!int.TryParse(id, CultureInfo.InvariantCulture, out var selected) || selected <= 0)
            throw new InvalidDataException("外部字幕加载后没有可选轨道。");
        var count = int.Parse(_player.GetText("track-list/count") ?? "0", CultureInfo.InvariantCulture);
        if (!Enumerable.Range(0, count).Any(index => _player.GetText($"track-list/{index}/type") == "sub" &&
            _player.GetText($"track-list/{index}/id") == id && _player.GetText($"track-list/{index}/external-filename") == uri.AbsoluteUri))
            throw new InvalidDataException("外部字幕尚未成为当前选中轨道。");
        _externalSubtitleIds.Add(subtitle.Index, id!);
    }
}
