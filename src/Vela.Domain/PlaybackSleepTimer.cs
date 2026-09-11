namespace Vela.Domain;

/// <summary>播放窗口的一次性睡眠截止时间；暂停和切歌不改变期限，关闭窗口由调用方取消。</summary>
public sealed class PlaybackSleepTimer
{
    /// <summary>UTC 截止时刻；未设置、取消或已消费到期事件时为空，不跨窗口持久化。</summary>
    public DateTimeOffset? Deadline { get; private set; }

    /// <summary>从当前时刻重新设置源应用支持的期限；非法分钟数抛出异常且保留旧期限。</summary>
    /// <param name="minutes">15、30、60 分钟；null 表示取消。</param>
    /// <param name="now">当前绝对时间，用于计算期限；暂停期间仍按此时间推进。</param>
    public void Set(int? minutes, DateTimeOffset now)
    {
        if (minutes is not (null or 15 or 30 or 60)) throw new ArgumentOutOfRangeException(nameof(minutes));
        Deadline = minutes is { } value ? now.AddMinutes(value) : null;
    }

    /// <summary>消费一次到期事件；延迟唤醒也会到期，调用方负责暂停当前或随后加载的引擎。</summary>
    /// <param name="now">本次观察的绝对时间。</param>
    /// <returns>已到期且本次首次消费为 true；未设置或尚未到期为 false。</returns>
    public bool TakeExpired(DateTimeOffset now)
    {
        if (Deadline is not { } deadline || now < deadline) return false;
        Deadline = null;
        return true;
    }
}
