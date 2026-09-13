using System.Globalization;

namespace Vela.App;

/// <summary>在线属性与离线容器列表共用的轨道标签，不改变真实 MPV 轨道 ID。</summary>
internal static class PlayerTrackLabel
{
    internal static string Create(string id, Func<string, string?> read)
    {
        var labels = new List<string> { id };
        foreach (var key in new[] { "title", "lang", "codec" })
            if (read(key) is { } value && !string.IsNullOrWhiteSpace(value)) labels.Add(value);
        if (int.TryParse(read("audio-channels"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var channels) && channels > 0)
            labels.Add($"{channels} 声道");
        foreach (var (key, label) in new[] { ("default", "默认"), ("forced", "强制"), ("external", "外部") })
            if (read(key) is "yes" or "true") labels.Add(label);
        return string.Join(" · ", labels);
    }
}
