using System.Globalization;

namespace Vela.Domain;

/// <summary>源应用支持的手动 VR 投影配置。</summary>
/// <param name="Name">显示名称。</param>
/// <param name="Projection">0 半球等距柱状、1 全球等距柱状、2 鱼眼。</param>
/// <param name="Stereo">0 单目、1 左右、2 上下；双目模式使用左眼或上眼。</param>
/// <param name="InputFov">源视场角，单位度。</param>
public sealed record VrProjection(string Name, int Projection, int Stereo, int InputFov)
{
    /// <summary>与 JellyCine VrLayoutParser.manualOptions 一致的九种格式。</summary>
    public static IReadOnlyList<VrProjection> Presets { get; } = Array.AsReadOnly(new[]
    {
        new VrProjection("180° 左右", 0, 1, 180), new("180° 上下", 0, 2, 180), new("180° 单目", 0, 0, 180),
        new("360° 左右", 1, 1, 360), new("360° 上下", 1, 2, 360), new("360° 单目", 1, 0, 360),
        new("鱼眼 190° 左右", 2, 1, 190), new("鱼眼 200° 左右", 2, 1, 200), new("鱼眼 220° 左右", 2, 1, 220)
    });

    /// <summary>按源 shader 模板生成 MPV GPU hook，数值固定使用英文小数点。</summary>
    /// <param name="yaw">水平朝向，全球模式 ±180°，其他模式 ±90°。</param>
    /// <param name="pitch">垂直朝向，±90°。</param>
    /// <param name="outputFov">输出视场角，40–120°，源默认 90°。</param>
    /// <returns>可写入本地 GLSL 文件的完整 shader；非法配置和非有限值直接失败。</returns>
    public string CreateShader(double yaw, double pitch, double outputFov)
    {
        var yawLimit = Projection == 1 ? 180 : 90;
        if (!Presets.Contains(this) || !double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(outputFov) ||
            Math.Abs(yaw) > yawLimit || Math.Abs(pitch) > 90 || outputFov is < 40 or > 120)
            throw new ArgumentOutOfRangeException(nameof(outputFov), "VR 参数超出源投影范围。");
        // 直接复用源 GLSL 算法，避免 Windows 与 Android 使用不同的投影数学。
        using var stream = typeof(VrProjection).Assembly.GetManifestResourceStream("Vela.Domain.Shaders.vr_flatten.glsl")
            ?? throw new InvalidOperationException("缺少 VR shader 资源。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("__YAW__", yaw.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("__PITCH__", pitch.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("__D_FOV__", outputFov.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("__ID_FOV__", InputFov.ToString(CultureInfo.InvariantCulture) + ".0")
            .Replace("__PROJ_MODE__", Projection.ToString(CultureInfo.InvariantCulture) + ".0")
            .Replace("__STEREO_MODE__", Stereo.ToString(CultureInfo.InvariantCulture) + ".0");
    }
}
