using System.Globalization;
using System.Text.RegularExpressions;

namespace Vela.Player;

/// <summary>一条字幕，时间单位秒。</summary>
public sealed record SubtitleCue(double Start, double End, string Text);

/// <summary>
/// 精简的 WebVTT 解析器：只取时间与纯文本（SRT 结构相同，也由它解析）。
/// 服务器把 SRT / ASS 等转换为 WebVTT 时会保留少量标记（<c>&lt;i&gt;</c>、<c>&lt;c.xxx&gt;</c>、ASS 的 <c>{\an8}</c> 覆盖码），
/// 这里统一剥离；样式化渲染（ASS 特效）由 mpv 内核负责。
/// </summary>
public static partial class WebVttParser
{
    /// <summary>解析为按起点升序的字幕条目；无法识别的块跳过。</summary>
    public static IReadOnlyList<SubtitleCue> Parse(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var cues = new List<SubtitleCue>();
        foreach (var block in normalized.Split("\n\n"))
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var timingIndex = Array.FindIndex(lines, line => line.Contains("-->", StringComparison.Ordinal));
            if (timingIndex < 0) continue;
            var parts = lines[timingIndex].Split("-->");
            if (parts.Length != 2) continue;
            // 结束时间后可能跟着位置设置（`align:start line:0`），只取第一个词。
            var endField = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (Timestamp(parts[0]) is not { } start || Timestamp(endField) is not { } end || end <= start) continue;
            var body = string.Join('\n', lines.Skip(timingIndex + 1).Select(StripMarkup).Where(line => line.Length > 0));
            if (body.Length > 0) cues.Add(new SubtitleCue(start, end, body));
        }
        return [.. cues.OrderBy(cue => cue.Start)];
    }

    /// <summary>解析 <c>hh:mm:ss.mmm</c> 或 <c>mm:ss.mmm</c>（SRT 风格的逗号小数也接受）；格式不符为 null。</summary>
    internal static double? Timestamp(string raw)
    {
        var fields = raw.Trim().Replace(',', '.').Split(':');
        if (fields.Length is < 2 or > 3) return null;
        double seconds = 0;
        foreach (var field in fields)
        {
            if (!double.TryParse(field, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) return null;
            seconds = seconds * 60 + number;
        }
        return seconds;
    }

    [GeneratedRegex(@"<[^>]*>|\{\\[^}]*\}")]
    private static partial Regex Markup();

    internal static string StripMarkup(string line) => Markup().Replace(line, "")
        .Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&nbsp;", " ").Replace("\\N", "\n").Trim();
}

/// <summary>已加载的字幕轨，按时间查询当前应显示的文本。</summary>
/// <param name="cues">按起点升序。</param>
public sealed class SubtitleTrack(IReadOnlyList<SubtitleCue> cues)
{
    public IReadOnlyList<SubtitleCue> Cues { get; } = cues;

    /// <summary>字幕整体偏移（秒），正值表示字幕延后显示。</summary>
    public double Delay { get; set; }

    /// <summary><paramref name="time"/> 时刻应显示的文本（多条重叠时按起点顺序换行拼接）；没有时为 null。</summary>
    public string? TextAt(double time)
    {
        var position = time - Delay;
        // 二分查找第一个起点晚于 position 的条目。
        int low = 0, high = Cues.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Cues[middle].Start <= position) low = middle + 1;
            else high = middle;
        }
        var active = new List<string>();
        // 重叠的条目通常相邻；最多回看 8 条，避免长字幕文件中退化为线性扫描。
        for (var index = low - 1; index >= 0 && low - index <= 8; index--)
        {
            var cue = Cues[index];
            if (cue.Start <= position && position < cue.End) active.Insert(0, cue.Text);
        }
        return active.Count == 0 ? null : string.Join('\n', active);
    }
}

/// <summary>本地字幕文件解析（「添加本地字幕」）：按扩展名选择解析器。</summary>
public static class SubtitleFileParser
{
    public static IReadOnlyList<SubtitleCue> Parse(string text, string fileExtension) =>
        fileExtension.TrimStart('.').ToLowerInvariant() is "ass" or "ssa" ? AssParser.Parse(text) : WebVttParser.Parse(text);
}

/// <summary>精简的 ASS / SSA 解析器：只取 <c>[Events]</c> 中 Dialogue 的时间与纯文本，样式与特效全部丢弃。</summary>
public static class AssParser
{
    public static IReadOnlyList<SubtitleCue> Parse(string text)
    {
        // 缺少 Format 行时按 ASS v4+ 默认字段顺序。
        string[] format = ["layer", "start", "end", "style", "name", "marginl", "marginr", "marginv", "effect", "text"];
        var inEvents = false;
        var cues = new List<SubtitleCue>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                inEvents = line.Equals("[events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var colon = line.IndexOf(':');
            if (!inEvents || colon < 0) continue;
            var key = line[..colon].ToLowerInvariant();
            var body = line[(colon + 1)..];
            if (key == "format")
            {
                format = [.. body.Split(',').Select(field => field.Trim().ToLowerInvariant())];
                continue;
            }
            int startIndex = Array.IndexOf(format, "start"), endIndex = Array.IndexOf(format, "end"), textIndex = Array.IndexOf(format, "text");
            if (key != "dialogue" || startIndex < 0 || endIndex < 0 || textIndex < 0) continue;
            // Text 是最后一个字段，其中可能含逗号，因此只切分前 count - 1 个。
            var fields = body.Split(',', format.Length);
            if (fields.Length != format.Length) continue;
            if (WebVttParser.Timestamp(fields[startIndex]) is not { } start || WebVttParser.Timestamp(fields[endIndex]) is not { } end || end <= start) continue;
            var content = WebVttParser.StripMarkup(fields[textIndex].Replace("\\n", "\n").Replace("\\h", " "));
            var lines = content.Split('\n').Select(part => part.Trim()).Where(part => part.Length > 0).ToList();
            if (lines.Count > 0) cues.Add(new SubtitleCue(start, end, string.Join('\n', lines)));
        }
        return [.. cues.OrderBy(cue => cue.Start)];
    }
}
