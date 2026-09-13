namespace Vela.Domain;

public static class PlaybackVideoLayout
{
    /// <summary>将窗口宽度比例转换为 MPV video-zoom 的 log2 值。尺寸为同一坐标系下的正数；
    /// displayWidth/Height 是宽高比校正后的图像尺寸，rotation 为顺时针角度。</summary>
    public static double WidthZoom(double viewportWidth, double viewportHeight, double displayWidth, double displayHeight,
        double rotation, double widthFraction)
    {
        if (new[] { viewportWidth, viewportHeight, displayWidth, displayHeight }.Any(value => !double.IsFinite(value) || value <= 0) ||
            !double.IsFinite(rotation) || !double.IsFinite(widthFraction) || widthFraction is < 0.5 or > 2)
            throw new ArgumentOutOfRangeException(nameof(widthFraction), "画面尺寸或宽度比例无效。");
        var radians = rotation % 360 * Math.PI / 180;
        var width = displayWidth * Math.Abs(Math.Cos(radians)) + displayHeight * Math.Abs(Math.Sin(radians));
        var height = displayWidth * Math.Abs(Math.Sin(radians)) + displayHeight * Math.Abs(Math.Cos(radians));
        var fitWidth = Math.Min(viewportWidth, viewportHeight * width / height);
        var zoom = Math.Log2(viewportWidth / fitWidth * widthFraction);
        if (!double.IsFinite(zoom) || zoom is < -20 or > 20) throw new InvalidDataException("画面比例超出引擎缩放范围。");
        return zoom;
    }
}
