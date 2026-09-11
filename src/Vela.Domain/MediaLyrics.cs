namespace Vela.Domain;

/// <summary>一行服务端歌词；没有时间戳时仅参与全文显示。</summary>
/// <param name="Text">歌词原文，可为空以表达间奏。</param>
/// <param name="StartTicks">非负的 100ns 时间戳；无同步时间为 null。</param>
public sealed record LyricLine(string Text, long? StartTicks);

/// <summary>保留全文并构造同步时间线；同时间的翻译与原文一起显示。</summary>
public sealed class MediaLyrics
{
    /// <summary>按开始时间排序且合并同时间行的只读时间线。</summary>
    private readonly LyricLine[] _timed;
    /// <summary>按服务端原顺序显示的全文，无歌词时为空字符串。</summary>
    public string FullText { get; }

    /// <summary>复制歌词并准备同步索引；负时间戳仍保留原文，但不参与同步。</summary>
    /// <param name="lines">已解析的服务端歌词行，不允许 null。</param>
    public MediaLyrics(IEnumerable<LyricLine> lines)
    {
        var snapshot = lines.ToArray();
        FullText = string.Join(Environment.NewLine, snapshot.Select(line => line.Text));
        // 先排除无效时间，再合并原文与翻译，避免同时间行相互覆盖。
        _timed = snapshot.Where(line => line.StartTicks is >= 0)
            .GroupBy(line => line.StartTicks!.Value).OrderBy(group => group.Key)
            .Select(group => new LyricLine(string.Join(Environment.NewLine, group.Select(line => line.Text)), group.Key)).ToArray();
    }

    /// <summary>按实际媒体时间查找当前歌词；回退或跨行 seek 不依赖之前的播放状态。</summary>
    /// <param name="positionTicks">当前媒体位置，100ns ticks；负数视为尚未开始。</param>
    /// <returns>最近已开始的一组歌词；首句前或无同步歌词时为空。</returns>
    public string At(long positionTicks)
    {
        // 二分定位最后一个不晚于媒体时钟的时间点，避免每次 UI 轮询遍历全文。
        var low = 0;
        var high = _timed.Length - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (_timed[middle].StartTicks <= positionTicks) low = middle + 1;
            else high = middle - 1;
        }
        return high < 0 ? "" : _timed[high].Text;
    }
}
