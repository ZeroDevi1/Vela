namespace Vela.Domain;

/// <summary>有明确起止位置的可跳过片段，所有时间采用 100ns ticks。</summary>
/// <param name="Name">向用户显示的片段类型。</param>
/// <param name="StartTicks">包含的起点。</param>
/// <param name="EndTicks">不包含的终点，也是跳转目标。</param>
public sealed record PlaybackMarker(string Name, long StartTicks, long EndTicks);

/// <summary>将服务端章节标记转换为片头片尾区间；普通章节标题不会触发跳过。</summary>
public static class PlaybackMarkers
{
    /// <summary>章节起点映射为进度条的 0–1 比例；去重排序，忽略负值和不在已知时长内的位置。未知时长返回空。</summary>
    public static IReadOnlyList<double> ChapterPositions(IReadOnlyList<MediaChapter> chapters, long? durationTicks)
    {
        if (durationTicks is null or <= 0) return [];
        return chapters.Select(chapter => chapter.StartTicks).Where(ticks => ticks >= 0 && ticks < durationTicks.Value)
            .Distinct().Order().Select(ticks => ticks / (double)durationTicks.Value).ToArray();
    }

    /// <summary>识别服务端 MarkerType 和源应用支持的标准标记名称，忽略无效区间。</summary>
    /// <param name="chapters">当前条目的章节，允许无序或重复；负位置不使用。</param>
    /// <param name="durationTicks">当前版本实际时长；未知为 null，片尾无终点时不能推断。</param>
    /// <returns>按起点排序的片段；终点不得越过已知时长，无证据时返回空集合。</returns>
    public static IReadOnlyList<PlaybackMarker> Build(IReadOnlyList<MediaChapter> chapters, long? durationTicks)
    {
        // 服务端类型优先于展示名；标准名称只作显式标记解释，不对任意文字做模糊匹配。
        var markers = chapters.Where(chapter => chapter.StartTicks >= 0)
            .OrderBy(chapter => chapter.StartTicks).Select(chapter => (chapter.StartTicks,
                Key: Normalize(string.IsNullOrWhiteSpace(chapter.MarkerType) ? chapter.Name : chapter.MarkerType))).ToArray();
        var result = new List<PlaybackMarker>();
        for (var index = 0; index < markers.Length; index++)
        {
            var marker = markers[index];
            var intro = marker.Key is "intro" or "introstart";
            var credits = marker.Key is "creditsstart" or "outrostart";
            if (!intro && !credits) continue;
            var following = markers.Skip(index + 1).Where(next => next.StartTicks > marker.StartTicks).ToArray();
            var explicitEnd = following.FirstOrDefault(next => intro ? next.Key == "introend" : next.Key is "creditsend" or "outroend");
            // 与源应用章节规则一致：Intro 无显式结束时用紧随其后的章节边界；片尾仅可用真实总时长。
            long? end = explicitEnd.Key is not null ? explicitEnd.StartTicks
                : intro ? following.Select(next => (long?)next.StartTicks).FirstOrDefault() : durationTicks;
            if (end is not { } target || target <= marker.StartTicks || durationTicks is { } duration && target > duration) continue;
            result.Add(new(intro ? "片头" : "片尾", marker.StartTicks, target));
        }
        return result.Distinct().ToArray();
    }

    /// <summary>按源应用规则规范化标准标记名称；不翻译或模糊匹配业务标题。</summary>
    /// <param name="value">服务端 MarkerType 或明确章节名。</param>
    /// <returns>去除空白、下划线、连字符的小写标记。</returns>
    private static string Normalize(string value) => new(value.ToLowerInvariant()
        .Where(character => !char.IsWhiteSpace(character) && character is not ('_' or '-')).ToArray());
}
