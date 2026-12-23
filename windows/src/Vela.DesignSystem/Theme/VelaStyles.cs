using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Vela.DesignSystem;

/// <summary>
/// 代码构建界面时取用的样式。样式本身定义在应用的 <c>App.xaml</c>（Vela 自有）或系统资源中，内部用 <c>{ThemeResource}</c>，
/// 因此套用后随元素所在子树的主题、系统强调色与高对比自动变化。不要在静态字段里缓存从资源取出的画刷：那样只会得到取出时的主题值。
/// 只在界面线程、应用资源加载完成后使用。
/// </summary>
public static class VelaStyles
{
    // 系统字体阶梯：Caption 12 / Body 14 / Subtitle 20 / Title 28。这些样式默认换行，单行文字须另设 NoWrap。
    public static Style Caption => Get("CaptionTextBlockStyle");
    public static Style Body => Get("BodyTextBlockStyle");
    public static Style BodyStrong => Get("BodyStrongTextBlockStyle");
    public static Style Subtitle => Get("SubtitleTextBlockStyle");
    public static Style Title => Get("TitleTextBlockStyle");
    /// <summary>次要说明文字（12）。</summary>
    public static Style CaptionSecondary => Get("VelaCaptionSecondaryTextStyle");
    /// <summary>次要正文（14）。</summary>
    public static Style BodySecondary => Get("VelaBodySecondaryTextStyle");

    public static Style AccentButton => Get("AccentButtonStyle");
    /// <summary>透明底按钮。</summary>
    public static Style SubtleButton => Get("VelaSubtleButtonStyle");
    /// <summary>32 DIP 图标按钮。</summary>
    public static Style IconButton => Get("VelaIconButtonStyle");
    /// <summary>播放器控制层的 38 DIP 圆形图标按钮。</summary>
    public static Style PlayerIconButton => Get("VelaPlayerIconButtonStyle");
    /// <summary>播放器 Fluent 胶囊内的 34 DIP 紧凑图标按钮。</summary>
    public static Style PlayerCapsuleItemButton => Get("VelaPlayerCapsuleItemButtonStyle");
    /// <summary>播放器顶栏无边框原生标题栏按钮（与系统三键协调对齐）。</summary>
    public static Style PlayerTitleBarButton => Get("VelaPlayerTitleBarButtonStyle");
    /// <summary>播放器 Fluent 2 Acrylic 轻透胶囊容器。</summary>
    public static Style PlayerCapsule => Get("VelaPlayerCapsuleStyle");
    /// <summary>播放器锚定 Popover 的 Fluent 2 深色影院 Presenter 样式。</summary>
    public static Style PlayerFlyoutPresenter => Get("VelaPlayerFlyoutPresenterStyle");
    /// <summary>图片 / 视频上的磨砂浮层按钮。</summary>
    public static Style OverlayButton => Get("VelaOverlayButtonStyle");
    /// <summary>影院展台与详情页品牌蓝胶囊主按钮。</summary>
    public static Style HeroPrimaryButton => Get("VelaHeroPrimaryButtonStyle");
    /// <summary>影院展台操作坞次级玻璃态胶囊按钮。</summary>
    public static Style StageGlassButton => Get("VelaStageGlassButtonStyle");
    /// <summary>详情页 40×40 圆形磨砂图标按钮。</summary>
    public static Style HeroCircleButton => Get("VelaHeroCircleButtonStyle");

    public static Style ImagePlaceholder => Get("VelaImagePlaceholderStyle");
    public static Style ProgressTrack => Get("VelaProgressTrackStyle");
    public static Style ProgressFill => Get("VelaProgressFillStyle");
    public static Style ImageBadge => Get("VelaImageBadgeStyle");
    public static Style ImageHoverStroke => Get("VelaImageHoverStrokeStyle");
    /// <summary>首页影院展台主画框描边。</summary>
    public static Style StageFrameBorder => Get("VelaStageFrameBorderStyle");
    public static Style OverlayCard => Get("VelaOverlayCardStyle");
    public static Style BufferBar => Get("VelaBufferBarStyle");
    /// <summary>设置页的一行卡片。</summary>
    public static Style SettingsCard => Get("VelaSettingsCardStyle");
    /// <summary>延伸到标题栏下方的头图顶部的渐隐遮罩，颜色随主题，保证标题栏文字与按钮可读。</summary>
    public static Style TitleBarScrim => Get("VelaTitleBarScrimStyle");
    /// <summary>垫在标题栏下面的实色底，用于内容会滚到标题栏下方的页面。</summary>
    public static Style TitleBarBackdrop => Get("VelaTitleBarBackdropStyle");

    /// <summary>按键名取样式；键不存在说明 <c>App.xaml</c> 与本类不同步，直接抛出而不是静默降级。</summary>
    private static Style Get(string key) => (Style)Application.Current.Resources[key];

    /// <summary>单行、超出截断的文字。</summary>
    public static TextBlock SingleLine(string text, Style style) => new()
    {
        Text = text, Style = style, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis
    };

    /// <summary>
    /// 图片上自上而下加深的黑色渐隐遮罩，用于在头图 / 轮播底部压文字。遮罩与应用主题无关，取值为常量；
    /// 压在其上的文字所在子树须设 <c>RequestedTheme = Dark</c>。
    /// </summary>
    /// <param name="start">渐隐开始的纵向位置，0...1。</param>
    /// <param name="endAlpha">底部的不透明度，0...255。</param>
    public static Brush BottomScrim(double start, byte endAlpha) => new LinearGradientBrush
    {
        StartPoint = new Windows.Foundation.Point(0, start), EndPoint = new Windows.Foundation.Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 },
            new GradientStop { Color = Color.FromArgb(endAlpha, 0, 0, 0), Offset = 1 }
        }
    };
}
