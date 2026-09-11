namespace Vela.Domain;

/// <summary>音乐循环模式；单曲循环只作用于自然结束，不阻止手动切歌。</summary>
public enum AudioRepeat
{
    /// <summary>播放到队列末尾停止。</summary>
    Off,
    /// <summary>按当前播放顺序循环整个列表。</summary>
    All,
    /// <summary>自然结束后重播当前曲目。</summary>
    One
}

/// <summary>按列表位置识别曲目的音频队列；重复媒体 ID 保留为独立队列项。</summary>
public sealed class AudioQueue
{
    /// <summary>创建时的完整曲目顺序，不受后续服务端或 UI 列表修改影响。</summary>
    public IReadOnlyList<MediaItem> Items { get; }
    /// <summary>当前成功提交的曲目索引，零起点。</summary>
    public int Index { get; private set; }
    /// <summary>当前循环模式；只能通过校验方法修改。</summary>
    public AudioRepeat Repeat { get; private set; }
    /// <summary>是否使用随机播放顺序，原始曲目列表不改变。</summary>
    public bool Shuffled { get; private set; }
    /// <summary>实际播放顺序中的原始索引排列，每个队列位置恰好出现一次。</summary>
    private int[] _order;
    /// <summary>实际播放顺序的只读索引视图；切换随机模式后调用方应重新读取。</summary>
    public IReadOnlyList<int> Order => Array.AsReadOnly(_order);

    /// <summary>复制并校验音频队列；空队列、非音频项和无效索引直接拒绝。</summary>
    /// <param name="items">完整有序曲目，允许相同 ID 重复出现。</param>
    /// <param name="index">最初选中的列表位置。</param>
    public AudioQueue(IEnumerable<MediaItem> items, int index = 0)
    {
        var snapshot = items.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(item => item.Type is not ("Audio" or "AudioBook") || string.IsNullOrWhiteSpace(item.Id)))
            throw new ArgumentException("队列必须包含有效音频。", nameof(items));
        Items = Array.AsReadOnly(snapshot);
        _order = Enumerable.Range(0, snapshot.Length).ToArray();
        Commit(index);
    }

    /// <summary>查看相邻曲目而不修改当前索引，准备失败时可保持当前播放。</summary>
    /// <param name="direction">1 表示下一首，-1 表示上一首。</param>
    /// <returns>可切换的位置；不循环且到达边界时为 null。</returns>
    public int? Adjacent(int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        var next = Array.IndexOf(_order, Index) + direction;
        if (next >= 0 && next < Items.Count) return _order[next];
        return Repeat == AudioRepeat.All ? _order[(next + Items.Count) % Items.Count] : null;
    }

    /// <summary>决定自然结束后的曲目；单曲循环与用户手动下一首分开处理。</summary>
    /// <returns>下一次播放的原始队列索引，队列结束时为 null。</returns>
    public int? NextOnEnd() => Repeat == AudioRepeat.One ? Index : Adjacent(1);

    /// <summary>修改循环模式，不改变当前曲目和顺序。</summary>
    /// <param name="repeat">Off、All 或 One；其他值拒绝。</param>
    public void SetRepeat(AudioRepeat repeat)
    {
        if (!Enum.IsDefined(repeat)) throw new ArgumentOutOfRangeException(nameof(repeat));
        Repeat = repeat;
    }

    /// <summary>启用随机时保留当前曲目为首项并打乱其余位置；关闭时恢复原始顺序。</summary>
    /// <param name="enabled">是否使用随机顺序；重复设置同一状态不重新洗牌。</param>
    /// <param name="random">可选随机源，测试可提供固定种子；默认使用进程共享随机源。</param>
    public void SetShuffle(bool enabled, Random? random = null)
    {
        if (Shuffled == enabled) return;
        // 打乱位置而非媒体 ID，因此相同歌曲出现两次时仍会分别播放。
        var order = Enumerable.Range(0, Items.Count).Where(index => !enabled || index != Index).ToArray();
        if (enabled)
        {
            (random ?? Random.Shared).Shuffle(order);
            _order = [Index, .. order];
        }
        else _order = order;
        Shuffled = enabled;
    }

    /// <summary>媒体准备完成后提交队列位置，禁止使用媒体 ID 推测重复曲目的位置。</summary>
    /// <param name="index">已确认可播放的零基队列索引。</param>
    public void Commit(int index)
    {
        if (index < 0 || index >= Items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        Index = index;
    }
}
