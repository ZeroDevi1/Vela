namespace Vela.Domain;

/// <summary>单个媒体会话的上报尝试顺序；调用方串行发送并独立暴露网络失败。</summary>
public sealed class PlaybackReportState
{
    /// <summary>已观察实际播放并提交开始事件，重播或新媒体时重置。</summary>
    private bool _started;
    /// <summary>当前播放区间已经提交停止事件，防止 EOF、切集和关闭重复提交。</summary>
    private bool _stopped;
    /// <summary>上次开始或进度提交时刻；强制更新设置为最小值。</summary>
    private DateTimeOffset _lastProgress;

    /// <summary>从实际媒体时钟选择下一事件；调用方必须等上一次网络任务完成后再调用。</summary>
    /// <param name="ended">引擎报告 EOF；不能使用估算时长代替。</param>
    /// <param name="now">本轮观察的 UTC 时间。</param>
    /// <returns>Playing、Progress、Stopped 或无需提交的 null；返回事件即记为已尝试，失败不得自动重发。</returns>
    public string? Observe(bool ended, DateTimeOffset now)
    {
        if (ended) return Stop() ? "Stopped" : null;
        // 从 EOF 向前 seek 后是一个新的播放区间，仍绑定同一媒体身份。
        if (_stopped) Reset();
        if (!_started)
        {
            _started = true;
            _lastProgress = now;
            return "Playing";
        }
        if (now - _lastProgress < TimeSpan.FromSeconds(5)) return null;
        _lastProgress = now;
        return "Progress";
    }

    /// <summary>为切集、自然结束或关闭登记唯一停止尝试。</summary>
    /// <returns>确实提交过开始且尚未停止时为 true；未起播或重复调用为 false。</returns>
    public bool Stop()
    {
        if (!_started || _stopped) return false;
        _stopped = true;
        return true;
    }

    /// <summary>暂停、seek 等状态改变后要求下一次实际时钟观察立即上报，不能越过未完成网络任务。</summary>
    public void RequestProgress() => _lastProgress = DateTimeOffset.MinValue;

    /// <summary>在上一媒体停止后重置为未起播状态；不能以此忽略未完成的旧网络任务。</summary>
    public void Reset()
    {
        _started = _stopped = false;
        _lastProgress = DateTimeOffset.MinValue;
    }
}
