namespace Vela.Domain;

/// <summary>画面水平滑动定位：全宽对应片长五分之一；未知时长按十分钟范围，目标不早于零。</summary>
public static class PlaybackSwipeSeek
{
    public static double Target(double startSeconds, double durationSeconds, double deltaX, double width)
    {
        if (!double.IsFinite(startSeconds) || startSeconds < 0 || !double.IsFinite(durationSeconds) || durationSeconds < 0 ||
            !double.IsFinite(deltaX) || !double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "滑动定位参数无效。");
        var range = durationSeconds > 0 ? durationSeconds / 5 : 600;
        var target = startSeconds + deltaX / width * range;
        if (!double.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(deltaX));
        return durationSeconds > 0 ? Math.Clamp(target, 0, durationSeconds) : Math.Max(0, target);
    }
}
