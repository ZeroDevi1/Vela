namespace Vela.Domain;

public static class VrViewInput
{
    /// <summary>从起手视角映射拖动位移；整屏宽/高对应 90°/60°，半球/鱼眼水平限 ±90°，全球 ±180°，俯仰限 ±85°。</summary>
    public static (double Yaw, double Pitch) Drag(double yaw, double pitch, double deltaX, double deltaY, double width, double height, double yawLimit)
    {
        if (new[] { yaw, pitch, deltaX, deltaY, width, height, yawLimit }.Any(value => !double.IsFinite(value)) ||
            width <= 0 || height <= 0 || yawLimit is not (90 or 180) || Math.Abs(yaw) > yawLimit || Math.Abs(pitch) > 90)
            throw new ArgumentOutOfRangeException(nameof(yaw));
        return (Math.Clamp(yaw + deltaX / width * 90, -yawLimit, yawLimit), Math.Clamp(pitch - deltaY / height * 60, -85, 85));
    }
    /// <summary>双指张开减小视场角；scale 为本次两指距离与前次距离之比，保持源端除法与 40–120° 限制。</summary>
    public static double PinchFov(double current, double scale)
    {
        if (!double.IsFinite(current) || current is < 40 or > 120 || !double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        return Math.Clamp(current / scale, 40, 120);
    }
    /// <summary>滚轮向上缩小视场角；120 单位为一格、每格 5°，保留高精度滚轮增量，范围 40–120°。</summary>
    public static double WheelFov(double current, int wheelDelta)
    {
        if (!double.IsFinite(current) || current is < 40 or > 120) throw new ArgumentOutOfRangeException(nameof(current));
        return Math.Clamp(current - wheelDelta / 120d * 5, 40, 120);
    }
}
