using System.Globalization;
using System.Text;

namespace Vela.Data;

/// <summary>裁剪后的媒体播放列表。</summary>
/// <param name="Text">可直接交给播放器的 m3u8 文本，其中的地址均为绝对地址。</param>
/// <param name="Offset">列表第一个分片在原时间轴上的起点（秒）：播放器内的时间加上它才是影片位置。</param>
public sealed record TrimmedPlaylist(string Text, double Offset);

/// <summary>
/// HLS 播放列表的最小处理：从主列表取媒体列表地址，以及把媒体列表裁剪成「从某一位置开始」。
/// 用途：Emby 的转码列表是整片时间轴，但服务器只从选流时给的起点开始转码，播放器请求远处（或开头）的分片会让转码进程反复重启甚至无响应。
/// 裁掉起点之前的分片后，播放器要的第一片就是服务器正在生成的那一片。只处理点播列表（带 <c>#EXT-X-ENDLIST</c>）。
/// </summary>
public static class HlsPlaylist
{
    /// <summary>主列表中第一条码流的媒体列表地址；传入的已是媒体列表（含 <c>#EXTINF</c>）或没有码流时为 null。</summary>
    public static Uri? FirstVariant(string master, Uri baseUrl)
    {
        var lines = Lines(master);
        if (lines.Any(line => line.StartsWith("#EXTINF", StringComparison.Ordinal))) return null;
        for (var index = 0; index < lines.Count - 1; index++)
        {
            if (!lines[index].StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) continue;
            var target = lines.Skip(index + 1).FirstOrDefault(line => line.Length > 0 && line[0] != '#');
            return target is null ? null : new Uri(baseUrl, target);
        }
        return null;
    }

    /// <summary>
    /// 去掉结束时间不晚于 <paramref name="start"/> 的分片，其余分片与初始化段（<c>#EXT-X-MAP</c>）的地址改为绝对地址。
    /// </summary>
    /// <param name="baseUrl">媒体列表自身的地址，用于解析相对地址。</param>
    /// <param name="start">期望的起播位置（秒）。</param>
    /// <returns>不是点播媒体列表、或起点之后没有分片时为 null（调用方改用原列表）。</returns>
    public static TrimmedPlaylist? Trim(string media, Uri baseUrl, double start)
    {
        var lines = Lines(media);
        if (!lines.Contains("#EXT-X-ENDLIST") || !lines.Any(line => line.StartsWith("#EXTINF", StringComparison.Ordinal))) return null;

        var output = new StringBuilder();
        // 分片前的标签（#EXTINF、#EXT-X-DISCONTINUITY 等）先攒着，确定该分片保留后再写出。
        var pending = new List<string>();
        var elapsed = 0.0;
        var duration = 0.0;
        double? offset = null;
        var inHeader = true;
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF", StringComparison.Ordinal))
            {
                inHeader = false;
                duration = ParseDuration(line);
                pending.Add(line);
            }
            else if (line[0] == '#')
            {
                if (line == "#EXT-X-ENDLIST") continue;
                var rewritten = RewriteUriAttribute(line, baseUrl);
                // 初始化段与密钥对后续所有分片生效，即使出现在被裁掉的分片之间也要保留。
                if (inHeader || line.StartsWith("#EXT-X-MAP", StringComparison.Ordinal) || line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal))
                {
                    output.Append(rewritten).Append('\n');
                }
                else
                {
                    pending.Add(rewritten);
                }
            }
            else
            {
                var end = elapsed + duration;
                if (end > start)
                {
                    offset ??= elapsed;
                    foreach (var tag in pending) output.Append(tag).Append('\n');
                    output.Append(new Uri(baseUrl, line).AbsoluteUri).Append('\n');
                }
                pending.Clear();
                elapsed = end;
                duration = 0;
            }
        }
        if (offset is null) return null;
        output.Append("#EXT-X-ENDLIST\n");
        return new TrimmedPlaylist(output.ToString(), offset.Value);
    }

    private static List<string> Lines(string text) => [.. text.Split('\n').Select(line => line.Trim())];

    /// <summary><c>#EXTINF:&lt;秒&gt;[,标题]</c> 的时长；格式不符按 0 处理。</summary>
    private static double ParseDuration(string line)
    {
        var value = line["#EXTINF:".Length..];
        var comma = value.IndexOf(',');
        if (comma >= 0) value = value[..comma];
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
    }

    /// <summary>把标签里 <c>URI="…"</c> 的相对地址改成绝对地址；没有该属性时原样返回。</summary>
    private static string RewriteUriAttribute(string line, Uri baseUrl)
    {
        const string marker = "URI=\"";
        var begin = line.IndexOf(marker, StringComparison.Ordinal);
        if (begin < 0) return line;
        begin += marker.Length;
        var end = line.IndexOf('"', begin);
        if (end < 0) return line;
        return line[..begin] + new Uri(baseUrl, line[begin..end]).AbsoluteUri + line[end..];
    }
}
