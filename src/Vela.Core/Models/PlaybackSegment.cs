namespace Vela.Core;

public enum PlaybackSegmentKind
{
    Intro,
    /// <summary>片尾 / 演职员表；到达时提示播放下一集。</summary>
    Outro,
    Recap,
    Preview
}

/// <summary>片头 / 片尾等可跳过区段，时间单位为秒。</summary>
/// <param name="End">片尾标记常常没有结束时间，此时为 null，表示一直到片子结束。</param>
public sealed record PlaybackSegment(PlaybackSegmentKind Kind, double Start, double? End)
{
    /// <summary>服务器区段优先；社区来源只补充服务器没有的类型。结果按起点升序。</summary>
    public static IReadOnlyList<PlaybackSegment> Merging(IReadOnlyList<PlaybackSegment> server, IReadOnlyList<PlaybackSegment> community)
    {
        var kinds = server.Select(segment => segment.Kind).ToHashSet();
        return [.. server.Concat(community.Where(segment => !kinds.Contains(segment.Kind))).OrderBy(segment => segment.Start)];
    }

    /// <summary><paramref name="time"/> 是否落在区段内。区段起点前 0.5 秒也算，抵消 0.25 秒进度刷新的延迟。</summary>
    /// <param name="duration">总时长（秒）；未知时传 0，开放区段视为无上界。</param>
    public bool Contains(double time, double duration)
    {
        var upper = End ?? (duration > 0 ? duration : double.MaxValue);
        return time >= Start - 0.5 && time < upper;
    }
}

/// <summary>章节标记类型。Emby 用 <c>MarkerType</c> 标记片头 / 片尾起止点。</summary>
public enum MediaChapterMarker { Chapter, IntroStart, IntroEnd, CreditsStart }

/// <summary>章节。</summary>
/// <param name="Start">起点，单位秒。</param>
/// <param name="ImageTag">章节缩略图 tag；服务器未生成章节图片时为 null。</param>
public sealed record MediaChapter(string? Name, double Start, MediaChapterMarker Marker, string? ImageTag = null)
{
    /// <summary>从 Emby 章节标记推导片头 / 片尾区段；缺少配对的起止点时不生成片头区段。</summary>
    public static IReadOnlyList<PlaybackSegment> Segments(IReadOnlyList<MediaChapter> chapters)
    {
        var result = new List<PlaybackSegment>();
        if (chapters.FirstOrDefault(chapter => chapter.Marker == MediaChapterMarker.IntroStart) is { } start
            && chapters.FirstOrDefault(chapter => chapter.Marker == MediaChapterMarker.IntroEnd && chapter.Start > start.Start) is { } end)
        {
            result.Add(new PlaybackSegment(PlaybackSegmentKind.Intro, start.Start, end.Start));
        }
        if (chapters.FirstOrDefault(chapter => chapter.Marker == MediaChapterMarker.CreditsStart) is { } credits)
        {
            result.Add(new PlaybackSegment(PlaybackSegmentKind.Outro, credits.Start, null));
        }
        return result;
    }
}
