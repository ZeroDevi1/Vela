using Microsoft.UI.Xaml;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前版本已解析的标记区间；时长变化后重算。</summary>
    private IReadOnlyList<PlaybackMarker> _segments = [];
    /// <summary>最近构建标记时采用的实际时长；未知为 null。</summary>
    private long? _segmentDuration;
    /// <summary>首次读取标记已完成，区分无标记和未读取。</summary>
    private bool _segmentsInitialized;
    /// <summary>按钮当前对应的片段；不在有效区间内为 null。</summary>
    private PlaybackMarker? _activeSegment;

    /// <summary>随真实播放时钟显示片头片尾入口；不会自动改变播放位置。</summary>
    /// <param name="durationTicks">MPV 当前版本报告的时长，未知为 null。</param>
    private void UpdateSkipSegment(long? durationTicks)
    {
        if (!_segmentsInitialized || _segmentDuration != durationTicks)
        {
            _segments = PlaybackMarkers.Build(_item.Metadata.Chapters, durationTicks);
            _segmentDuration = durationTicks;
            _segmentsInitialized = true;
        }
        _activeSegment = _segments.FirstOrDefault(segment => _positionTicks >= segment.StartTicks && _positionTicks < segment.EndTicks);
        SkipSegmentButton.Visibility = _activeSegment is null ? Visibility.Collapsed : Visibility.Visible;
        if (_activeSegment is { } current) SkipSegmentButton.Content = $"跳过{current.Name}";
    }

    /// <summary>跳到按钮所示片段的结束位置；点击时再验证实际时钟仍处于区间内。</summary>
    /// <param name="sender">片头或片尾跳过按钮。</param>
    /// <param name="e">用户点击事件。</param>
    private void SkipSegmentClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _player is null || _activeSegment is not { } segment) return;
        try
        {
            var seconds = _player.GetPosition();
            if (seconds is null || seconds * 10_000_000 < segment.StartTicks || seconds * 10_000_000 >= segment.EndTicks) return;
            SeekTo(segment.EndTicks / 10_000_000d);
        }
        catch (Exception error) { ShowFailure(error); }
    }
}
