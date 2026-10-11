namespace Vela.DesignSystem;

/// <summary>
/// 按内容区宽度分档的版式。页面边距、卡片宽度、头图高度都从这里取，避免各处散落「宽 ? a : b」。
/// 分档依据是页面实际可用宽度（侧边栏展开后的内容区），不是整窗宽度。单位为 DIP。
/// </summary>
public enum VelaLayout
{
    /// <summary>&lt; 700：窄窗口，保持竖排版式。</summary>
    Compact,
    /// <summary>700–1100：中等宽度的窗口。</summary>
    Regular,
    /// <summary>&gt; 1100：大窗口。</summary>
    Expanded
}

public static class VelaLayoutExtensions
{
    /// <summary>按内容区尺寸分档。高度不足 500 时放不下沉浸式头图与大卡片，仍按 <see cref="VelaLayout.Compact"/>。</summary>
    public static VelaLayout From(double width, double height) =>
        height < 500 || width < 700 ? VelaLayout.Compact
        : width < 1100 ? VelaLayout.Regular
        : VelaLayout.Expanded;

    /// <summary>是否使用宽屏版式（左信息 / 右操作列的头图、横向单集卡等）。</summary>
    public static bool IsWide(this VelaLayout layout) => layout >= VelaLayout.Regular;

    /// <summary>页面左右边距；所有横滑分区的首尾留白与之对齐。</summary>
    public static double PageMargin(this VelaLayout layout) => layout switch
    {
        VelaLayout.Compact => 16,
        VelaLayout.Regular => 32,
        _ => 50
    };

    /// <summary>一屏可见的 16:9 单集卡数量。</summary>
    public static int VisibleEpisodeCards(this VelaLayout layout) => layout switch
    {
        VelaLayout.Compact => 1,
        VelaLayout.Regular => 3,
        _ => 4
    };

    /// <summary>沉浸式头图占可视高度的比例：宽屏首屏几乎全是画面，窄窗口留出播放按钮与简介。</summary>
    public static double HeroHeightFraction(this VelaLayout layout) => layout switch
    {
        VelaLayout.Compact => 0.62,
        VelaLayout.Regular => 0.72,
        _ => 0.86
    };

    /// <summary>横版（16:9）卡片宽度：继续观看、发现页横卡等。</summary>
    public static double LandscapeCardWidth(this VelaLayout layout) => layout switch
    {
        VelaLayout.Compact => 260,
        VelaLayout.Regular => 320,
        _ => 360
    };

    public static double PosterWidth(this VelaLayout layout) => layout switch
    {
        VelaLayout.Compact => 116,
        VelaLayout.Regular => 150,
        _ => 170
    };
}
