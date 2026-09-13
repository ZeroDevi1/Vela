namespace Vela.Domain;

/// <summary>将向上的垂直位移映射到数值增量；0.66 个视口高度覆盖完整范围。</summary>
public static class PlaybackSwipeValue
{
    public static double Target(double start, double deltaY, double height, double minimum, double maximum)
    {
        if (!double.IsFinite(start) || !double.IsFinite(deltaY) || !double.IsFinite(height) || height <= 0 ||
            !double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum || start < minimum || start > maximum)
            throw new ArgumentOutOfRangeException(nameof(start), "滑动参数无效。");
        var target = start - deltaY / height / 0.66 * (maximum - minimum);
        if (!double.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(deltaY));
        return Math.Clamp(target, minimum, maximum);
    }
}
