using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace Vela.DesignSystem;

/// <summary>
/// 基于 WinUI 3 <see cref="Microsoft.UI.Composition"/> 的 GPU 合成弹簧与缓动动效：
/// 仅操作合成层的 <c>Scale</c> / <c>Opacity</c> / <c>Offset</c>，永不触发布局重算，
/// 同时自动尊重系统「减少动画」（<c>UISettings.AnimationsEnabled</c>）。
/// </summary>
public static class VelaMotion
{
    private static bool AnimationsEnabled
    {
        get
        {
            try { return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
            catch { return true; }
        }
    }

    /// <summary>以元素中心为锚点做 GPU 弹簧缩放（不改变布局尺寸，适合媒体卡片悬停与按钮按压）。</summary>
    public static void SpringScale(UIElement element, float targetScale, float dampingRatio = 0.72f, int periodMs = 46)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (element is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
        {
            visual.CenterPoint = new Vector3((float)(fe.ActualWidth / 2), (float)(fe.ActualHeight / 2), 0f);
        }
        var target = new Vector3(targetScale, targetScale, 1f);
        if (!AnimationsEnabled)
        {
            visual.Scale = target;
            return;
        }
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.FinalValue = target;
        spring.DampingRatio = dampingRatio;
        spring.Period = TimeSpan.FromMilliseconds(periodMs);
        visual.StartAnimation(nameof(Visual.Scale), spring);
    }

    /// <summary>为按钮挂接轻快的按压回弹（0.965 ↔ 1.0）。</summary>
    public static void AttachPressSpring(UIElement element)
    {
        element.PointerPressed += (_, _) => SpringScale(element, 0.965f, 0.8f, 32);
        element.PointerReleased += (_, _) => SpringScale(element, 1.0f, 0.68f, 44);
        element.PointerCanceled += (_, _) => SpringScale(element, 1.0f, 0.75f, 40);
        element.PointerCaptureLost += (_, _) => SpringScale(element, 1.0f, 0.75f, 40);
    }

    /// <summary>平滑淡入与轻位移入场（适合展台切页、浮层、播放器控制坞）。</summary>
    public static void FadeAndSlide(UIElement element, float targetOpacity, float fromOffsetY = 0f, float toOffsetY = 0f, int durationMs = 240)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        if (!AnimationsEnabled)
        {
            visual.Opacity = targetOpacity;
            visual.Properties.InsertVector3("Translation", new Vector3(0f, toOffsetY, 0f));
            return;
        }
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 0.9f), new Vector2(0.25f, 1.0f));

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, targetOpacity, ease);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(durationMs);
        visual.StartAnimation(nameof(Visual.Opacity), opacityAnim);

        if (Math.Abs(fromOffsetY - toOffsetY) > 0.1f)
        {
            var slideAnim = compositor.CreateVector3KeyFrameAnimation();
            slideAnim.InsertKeyFrame(0f, new Vector3(0f, fromOffsetY, 0f));
            slideAnim.InsertKeyFrame(1f, new Vector3(0f, toOffsetY, 0f), ease);
            slideAnim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Translation", slideAnim);
        }
    }

    /// <summary>横向轻滑淡入（适合影院展台切卡）。</summary>
    public static void SlideInHorizontal(UIElement element, float fromOffsetX, int durationMs = 340)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        if (!AnimationsEnabled)
        {
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 0.88f), new Vector2(0.24f, 1.0f));

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0.15f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

        var moveAnim = compositor.CreateVector3KeyFrameAnimation();
        moveAnim.InsertKeyFrame(0f, new Vector3(fromOffsetX, 0f, 0f));
        moveAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        moveAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

        visual.StartAnimation(nameof(Visual.Opacity), opacityAnim);
        visual.StartAnimation("Translation", moveAnim);
    }
}
