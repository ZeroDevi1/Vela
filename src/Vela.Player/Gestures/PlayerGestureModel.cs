namespace Vela.Player;

public enum TapZone { Leading, Center, Trailing }

public enum PanKind
{
    Seek,
    Brightness,
    Volume,
    /// <summary>中间区域竖直滑动切换上一集 / 下一集。</summary>
    SwitchMedia
}

/// <summary>
/// 播放器触屏手势的纯判定逻辑，与界面框架解耦以便单测。交互约定（具体动作可在「手势」设置中调整）：
/// 单击 / 双击按点击区域（两侧 / 中间）执行设置的动作；水平拖动调整进度（松手后才真正跳转）；
/// 竖直拖动左侧亮度、右侧音量，开启「中间切换媒体」时中间区域上滑下一集、下滑上一集；
/// 长按按左 / 右半屏的倍速临时加速，松手恢复。
/// </summary>
public static class PlayerGestureModel
{
    /// <summary>切换媒体需要的最小竖直位移（DIP），避免轻微滑动误触。</summary>
    public const double SwitchMediaDistance = 80;
    /// <summary>关闭「双指缩放画面」时，捏合超过该比例切换适应 / 填充。</summary>
    public const double PinchToggleThreshold = 0.12;
    /// <summary>画面缩放范围。</summary>
    public const double MinZoom = 1;
    public const double MaxZoom = 4;

    /// <summary>横屏两侧各占 22%，竖屏画面窄，两侧放宽到 40% 便于单手操作。</summary>
    public static TapZone TapZone(double x, double width, bool isLandscape)
    {
        if (width <= 0) return Player.TapZone.Center;
        var side = isLandscape ? 0.22 : 0.4;
        if (x < width * side) return Player.TapZone.Leading;
        return x >= width * (1 - side) ? Player.TapZone.Trailing : Player.TapZone.Center;
    }

    /// <summary>
    /// 根据首次超过阈值的位移方向决定本次拖动的含义，之后整个手势保持不变，避免中途从音量跳到进度。
    /// </summary>
    /// <param name="translationX">自手势开始的累计横向位移（DIP）。</param>
    /// <param name="startX">手势起点横坐标。</param>
    /// <param name="switchMediaZone">开启「中间切换媒体」时，中间三分之一的竖直滑动判为切换媒体；否则左右各半。</param>
    /// <param name="threshold">判定方向所需的最小位移（DIP）。</param>
    /// <returns>位移不足阈值时为 null，继续等待。</returns>
    public static PanKind? PanKind(
        double translationX, double translationY, double startX, double width, bool switchMediaZone = false, double threshold = 12)
    {
        var dx = Math.Abs(translationX);
        var dy = Math.Abs(translationY);
        if (Math.Max(dx, dy) < threshold) return null;
        if (dx > dy) return Player.PanKind.Seek;
        if (switchMediaZone && startX >= width / 3 && startX < width * 2 / 3) return Player.PanKind.SwitchMedia;
        return startX < width / 2 ? Player.PanKind.Brightness : Player.PanKind.Volume;
    }

    /// <summary>水平拖动的跳转量（秒）。整屏宽度对应总时长的 1/5，并限制在 1~10 分钟，长片与短片手感接近。</summary>
    public static double SeekOffset(double translationX, double width, double duration)
    {
        if (width <= 0) return 0;
        var fullRange = duration > 0 ? Math.Clamp(duration / 5, 60, 600) : 600;
        return translationX / width * fullRange;
    }

    /// <summary>竖直拖动的数值变化：向上为增加，整段视图高度对应 0→1。</summary>
    public static double LevelDelta(double translationY, double height) => height > 0 ? -translationY / height : 0;
}

/// <summary>
/// 滚轮 / 触控板横扫的快进快退累计：每累计满一个步长触发一次，方向反转时从零重新累计。
/// 鼠标滚轮每格即一步（<see cref="WheelNotch"/>）；精确触控板按位移累计，每 <see cref="TouchpadStep"/> 一步。
/// </summary>
public sealed class ScrollSeekAccumulator
{
    /// <summary>鼠标滚轮一格的增量（WHEEL_DELTA）。</summary>
    public const double WheelNotch = 120;
    /// <summary>触控板横扫多少位移触发一次。经验值，与 macOS 版每 60 pt 一次的手感对应。</summary>
    public const double TouchpadStep = 60;

    private double _accumulated;

    /// <summary>加入一次滚动增量，返回应触发的步数（正为快进，负为快退）。</summary>
    /// <param name="step">一步所需的累计量。</param>
    public int Add(double delta, double step)
    {
        if (step <= 0 || delta == 0) return 0;
        // 方向反转时丢弃反方向的残余，避免来回小幅滑动互相抵消后突然触发。
        if (Math.Sign(delta) != Math.Sign(_accumulated)) _accumulated = 0;
        _accumulated += delta;
        var steps = (int)(_accumulated / step);
        _accumulated -= steps * step;
        return steps;
    }

    public void Reset() => _accumulated = 0;
}
