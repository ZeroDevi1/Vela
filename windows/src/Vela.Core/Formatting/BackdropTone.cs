namespace Vela.Core;

/// <summary>
/// 由海报平均色推出详情页背景的深色调（取海报主色的低饱和深色渐变）。
/// 平均色直接当背景太亮、太艳，会压过白色文字；这里只保留色相，饱和度封顶、亮度压到固定的暗区间，
/// 保证任何海报下白字都清晰。接近灰色的海报（饱和度极低）不强行上色，返回 null，由调用方回退到纯黑背景。
/// </summary>
public static class BackdropTone
{
    /// <summary>色相 0–1，饱和度 0–1，亮度 0–1。</summary>
    public readonly record struct HSB(double Hue, double Saturation, double Brightness);

    /// <summary>背景渐变顶部的颜色亮度；底部由界面再压暗。经验值，与 macOS 版一致。</summary>
    internal const double Brightness = 0.28;
    /// <summary>饱和度上限。经验值，与 macOS 版一致。</summary>
    internal const double MaxSaturation = 0.5;
    /// <summary>平均色饱和度低于此值视为灰色海报。</summary>
    internal const double GrayThreshold = 0.08;

    /// <summary>参数为平均色的 sRGB 分量（0–1）。</summary>
    public static HSB? DarkTone(double red, double green, double blue)
    {
        var maxValue = Math.Max(red, Math.Max(green, blue));
        var minValue = Math.Min(red, Math.Min(green, blue));
        var delta = maxValue - minValue;
        if (maxValue <= 0 || delta / maxValue < GrayThreshold) return null;
        double hue;
        if (maxValue == red) hue = (green - blue) / delta % 6 / 6;
        else if (maxValue == green) hue = ((blue - red) / delta + 2) / 6;
        else hue = ((red - green) / delta + 4) / 6;
        return new HSB(hue < 0 ? hue + 1 : hue, Math.Min(delta / maxValue, MaxSaturation), Brightness);
    }
}
