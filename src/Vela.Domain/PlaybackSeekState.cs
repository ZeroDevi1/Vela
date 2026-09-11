using System.Text.Json;

namespace Vela.Domain;

/// <summary>MPV 的全文件或缓存范围定位能力；缓存间隙不视为可定位，实际提交前应重新读取。</summary>
public sealed class PlaybackSeekState
{
    /// <summary>底层文件支持任意定位；仅缓存可定位时为 false。</summary>
    public bool FullSeek { get; }
    /// <summary>当前快照的缓存区间，单位秒；仅内部保存，允许重叠与无序。</summary>
    private readonly IReadOnlyList<(double Start, double End)> _ranges;
    /// <summary>是否存在任意定位能力，用于启用入口和上报；不表示所有目标都可定位。</summary>
    public bool Available => FullSeek || _ranges.Count > 0;

    /// <summary>保存已校验的引擎能力快照。</summary>
    /// <param name="fullSeek">是否支持底层文件定位。</param><param name="ranges">有限且有序起止的缓存区间。</param>
    private PlaybackSeekState(bool fullSeek, IReadOnlyList<(double Start, double End)> ranges)
    { FullSeek = fullSeek; _ranges = ranges; }

    /// <summary>解析 MPV demuxer-cache-state；全文件定位不依赖缓存，缺失缓存为无范围，损坏结构明确抛错。</summary>
    /// <param name="fullSeek">seekable 为 yes 且 partially-seekable 不是 yes 时为 true。</param>
    /// <param name="cacheJson">MPV 返回的缓存状态 JSON，尚不可用时为 null。</param>
    /// <returns>可判断精确目标的快照；格式与非有限/逆序区间错误向调用方传播。</returns>
    public static PlaybackSeekState Parse(bool fullSeek, string? cacheJson)
    {
        if (fullSeek || cacheJson is null) return new(fullSeek, []);
        using var json = JsonDocument.Parse(cacheJson);
        var ranges = new List<(double Start, double End)>();
        // 仅按官方 seekable-ranges 判断，不使用估算的 cache-end 或下载字节数扩大定位范围。
        if (!json.RootElement.TryGetProperty("seekable-ranges", out var entries)) return new(false, []);
        foreach (var entry in entries.EnumerateArray())
        {
            var start = entry.GetProperty("start").GetDouble();
            var end = entry.GetProperty("end").GetDouble();
            if (!double.IsFinite(start) || !double.IsFinite(end) || end < start) throw new InvalidDataException("MPV 缓存定位范围无效。");
            if (end > Math.Max(0, start)) ranges.Add((Math.Max(0, start), end));
        }
        return new(false, ranges);
    }

    /// <summary>判断非负有限目标是否落在全文件能力或任一真实缓存区间内；不会跨越缓存间隙。</summary>
    /// <param name="seconds">目标播放位置，单位秒；非法数值返回 false。</param>
    /// <returns>当前快照允许定位时 true；缓存可能变化，提交前需刷新。</returns>
    public bool Allows(double seconds) => double.IsFinite(seconds) && seconds >= 0 &&
        (FullSeek || _ranges.Any(range => seconds >= range.Start && seconds <= range.End));
}
