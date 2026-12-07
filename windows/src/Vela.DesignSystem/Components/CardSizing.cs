using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Vela.DesignSystem;

/// <summary>
/// 卡片宽度随可用宽度变化的规则：网格的列填满整行，横向分区一屏放整数张并在末尾露出半张提示可滚动。
/// 调用方给出的卡片宽度只是目标值，实际宽度在其附近取整到能排满的数值。单位为 DIP。
/// </summary>
public static class CardSizing
{
    /// <summary>横向分区末尾露出的那张卡片的可见比例。</summary>
    private const double PeekFraction = 0.5;

    /// <summary>网格中每列的宽度：列数取放得下 <paramref name="target"/> 宽度的最大值，再把整行宽度均分给各列。</summary>
    /// <param name="available">网格可用宽度（不含页面边距）；不大于 0 时返回 <paramref name="target"/>。</param>
    /// <returns>向下取整的列宽，保证各列加间距不超过可用宽度。</returns>
    public static double FillWidth(double available, double target, double spacing)
    {
        if (available <= 0) return target;
        var columns = Math.Max(1, (int)((available + spacing) / (target + spacing)));
        return Math.Floor((available - (columns - 1) * spacing) / columns);
    }

    /// <summary>
    /// 横向分区中卡片的宽度：自左边距起到视口右缘，放下整数张卡片加半张。张数取使宽度最接近 <paramref name="target"/> 的值。
    /// 全部卡片按目标宽度就能放进左右边距之间时不需要滚动，直接用目标宽度。
    /// </summary>
    /// <param name="viewport">分区的可见宽度（含左右边距）；不大于 0 时返回 <paramref name="target"/>。</param>
    /// <param name="margin">页面左右边距；首张卡片与之对齐。</param>
    /// <param name="count">卡片总数。</param>
    public static double PeekWidth(double viewport, double margin, double target, double spacing, int count)
    {
        if (viewport <= 0) return target;
        if (count * target + (count - 1) * spacing <= viewport - 2 * margin) return target;
        var visible = viewport - margin;
        var whole = Math.Max(1, (int)Math.Round(visible / (target + spacing) - PeekFraction));
        return Math.Floor((visible - whole * spacing) / (whole + PeekFraction));
    }

    /// <summary>让使用 <see cref="UniformGridLayout"/> 的卡片网格按 <see cref="FillWidth"/> 填满自身宽度。</summary>
    /// <param name="target">目标卡片宽度；通常就是卡片数据里的宽度。</param>
    /// <returns><paramref name="repeater"/> 本身，便于在表达式中使用。</returns>
    public static ItemsRepeater FillGrid(ItemsRepeater repeater, double target)
    {
        var layout = (UniformGridLayout)repeater.Layout;
        Track(repeater, repeater, available =>
        {
            var width = FillWidth(available, target, layout.MinColumnSpacing);
            layout.MinItemWidth = width;
            return width;
        });
        return repeater;
    }

    /// <summary>
    /// 让 <paramref name="repeater"/> 里的 <see cref="MediaCard"/> 的宽度跟随 <paramref name="sizeSource"/> 的宽度变化：
    /// 宽度变化时更新已生成的卡片，之后生成或复用的卡片在就绪时取当前值。
    /// </summary>
    /// <param name="widthFor"><paramref name="sizeSource"/> 的实际宽度 → 卡片宽度。</param>
    public static void Track(ItemsRepeater repeater, FrameworkElement sizeSource, Func<double, double> widthFor)
    {
        double? current = null;
        sizeSource.SizeChanged += (_, e) =>
        {
            var width = widthFor(e.NewSize.Width);
            if (width == current) return;
            current = width;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(repeater); index++)
            {
                if (VisualTreeHelper.GetChild(repeater, index) is MediaCard card) card.WidthOverride = width;
            }
        };
        repeater.ElementPrepared += (_, args) =>
        {
            // 尚未量出宽度（首次布局之前）时保持数据里的目标宽度，但要清掉复用卡片带来的旧值。
            if (args.Element is MediaCard card) card.WidthOverride = current;
        };
    }
}
