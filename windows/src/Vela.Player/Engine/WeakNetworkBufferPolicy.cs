namespace Vela.Player;

/// <summary>
/// 弱网自适应防锯齿蓄水缓冲策略（移植自 Apple <c>WeakNetworkBufferPolicy</c>）：
/// 正常网络保持 1.5–2 秒快速恢复；一旦网络流在播放中途（非起播、非手动拖动）反复触发缓冲停顿，
/// 按卡顿频次与实测带宽缺口动态拉高 mpv <c>cache-pause-wait</c>，一次性蓄足连续观看余量，
/// 避免高码率 / 4K / VR 视频陷入「播几秒卡几秒」的锯齿循环；持续流畅后逐步回落恢复响应速度。
/// </summary>
public sealed class WeakNetworkBufferPolicy
{
    private const double StallWindowSeconds = 180;
    private const double RelaxAfterSmoothSeconds = 90;
    private const double RelaxIntervalSeconds = 60;
    private const int DefaultAssumedBitrate = 25_000_000;

    private readonly List<double> _stallTimestamps = [];
    private double? _lastStallAt;
    private double? _lastRelaxAt;

    public double BaseRebufferSeconds { get; private set; } = 1.5;
    public double CurrentRebufferSeconds { get; private set; } = 1.5;
    public double MaxSafeRebufferSeconds { get; private set; } = 18;
    public int Bitrate { get; private set; } = DefaultAssumedBitrate;
    public bool IsHeavyStream { get; private set; }

    public int RecentStallCount => _stallTimestamps.Count;
    public bool IsElevated => CurrentRebufferSeconds > BaseRebufferSeconds + 0.5;

    public void Reset(double baseRebufferSeconds, double maxBufferSeconds, int? bitrate, long maxBufferBytes, bool isVr)
    {
        Bitrate = bitrate is > 0 ? bitrate.Value : DefaultAssumedBitrate;
        IsHeavyStream = Bitrate >= 40_000_000 || isVr;
        BaseRebufferSeconds = Math.Max(1.0, baseRebufferSeconds);
        CurrentRebufferSeconds = BaseRebufferSeconds;

        var hardCeiling = IsHeavyStream ? 18.0 : 12.0;
        var cap = maxBufferSeconds > 0 ? Math.Min(maxBufferSeconds, hardCeiling) : hardCeiling;
        if (maxBufferBytes > 0)
        {
            var bytesPerSecond = Math.Max(Bitrate, 1_000_000) / 8.0;
            var memorySafeSeconds = maxBufferBytes * 0.65 / bytesPerSecond;
            cap = Math.Min(cap, Math.Max(BaseRebufferSeconds, memorySafeSeconds));
        }
        MaxSafeRebufferSeconds = Math.Max(BaseRebufferSeconds, cap);
        _stallTimestamps.Clear();
        _lastStallAt = null;
        _lastRelaxAt = null;
    }

    /// <summary>播放中途发生缓冲停顿：返回更新后的目标恢复缓冲时长（秒）。</summary>
    public double RecordMidPlaybackStall(double nowSeconds, double? throughputBitsPerSecond)
    {
        _stallTimestamps.RemoveAll(t => nowSeconds - t > StallWindowSeconds);
        _stallTimestamps.Add(nowSeconds);
        _lastStallAt = nowSeconds;

        var count = _stallTimestamps.Count;
        double ladder = IsHeavyStream
            ? count switch { 1 => 5.0, 2 => 9.0, 3 => 13.0, _ => 18.0 }
            : Bitrate >= 15_000_000
                ? count switch { 1 => 4.0, 2 => 7.5, _ => 12.0 }
                : count switch { 1 => 3.5, 2 => 6.5, _ => 10.0 };

        var target = Math.Max(BaseRebufferSeconds, ladder);
        if (throughputBitsPerSecond is > 100_000 and var bps && bps < Bitrate * 0.85)
        {
            var deficitRatio = Bitrate / bps;
            var extra = Math.Clamp((deficitRatio - 1.0) * 1.5, 1.0, 3.0);
            target = Math.Max(target, ladder + extra);
        }

        CurrentRebufferSeconds = Math.Min(MaxSafeRebufferSeconds, Math.Max(CurrentRebufferSeconds, target));
        return CurrentRebufferSeconds;
    }

    /// <summary>持续流畅播放且缓冲充裕时逐步回落门槛，恢复快网下的快速响应。</summary>
    public double? RecordSmoothPlayback(double nowSeconds, double aheadSeconds)
    {
        if (!IsElevated || _lastStallAt is not { } lastStall || nowSeconds - lastStall < RelaxAfterSmoothSeconds) return null;
        if (_lastRelaxAt is { } lastRelax && nowSeconds - lastRelax < RelaxIntervalSeconds) return null;
        if (aheadSeconds < CurrentRebufferSeconds * 1.5) return null;

        var next = Math.Max(BaseRebufferSeconds, Math.Round(CurrentRebufferSeconds * 0.65));
        if (next >= CurrentRebufferSeconds - 0.5) return null;
        CurrentRebufferSeconds = next;
        _lastRelaxAt = nowSeconds;
        if (!IsElevated) _stallTimestamps.Clear();
        return next;
    }
}
