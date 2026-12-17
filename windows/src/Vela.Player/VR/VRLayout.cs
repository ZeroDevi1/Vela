using System.Globalization;
using System.Reflection;

namespace Vela.Player;

public enum VRProjectionKind
{
    /// <summary>180° 等距柱状。</summary>
    HalfEquirect,
    /// <summary>360° 等距柱状。</summary>
    Equirect,
    Fisheye
}

public enum VRStereo { SideBySide, TopBottom, Mono }

/// <summary>
/// VR 片源排布。「VR 转平面」把 180 / 360 / 鱼眼画面按视角反投影成普通 2D 画面（取左眼 / 上眼），而非头显双目输出。
/// </summary>
/// <param name="InputFov">源画面视场角（度）：180 / 360，鱼眼为 190 / 200 / 220。</param>
public readonly record struct VRLayout(VRProjectionKind Projection, VRStereo Stereo, int InputFov)
{
    /// <summary>菜单中的名称，例如「180° 左右」「鱼眼 200° 左右」。</summary>
    public string DisplayName
    {
        get
        {
            var stereo = Stereo switch { VRStereo.SideBySide => "左右", VRStereo.TopBottom => "上下", _ => "单眼" };
            return Projection switch
            {
                VRProjectionKind.HalfEquirect => $"180° {stereo}",
                VRProjectionKind.Equirect => $"360° {stereo}",
                _ => $"鱼眼 {InputFov}° {stereo}"
            };
        }
    }

    /// <summary>视角水平转动的上限（度）；360° 全景为 180，表示水平方向循环、不设边界。</summary>
    public double YawLimit => Projection == VRProjectionKind.Equirect ? 180 : 90;
}

/// <summary>输出视场角参数（度）。默认 100° 接近头显观感；缩放在最小（拉近）与最大（看全景）之间调整。取值与 macOS 版一致。</summary>
public static class VRViewport
{
    public const double DefaultOutputFov = 100;
    public const double MinOutputFov = 50;
    public const double MaxOutputFov = 150;
}

/// <summary>VR 转平面的视角。</summary>
/// <param name="Yaw">水平转角（度），正值向右看。</param>
/// <param name="Pitch">俯仰角（度），正值向上看。</param>
/// <param name="OutputFov">输出视场角（度）。</param>
public readonly record struct VRViewState(double Yaw = 0, double Pitch = 0, double OutputFov = VRViewport.DefaultOutputFov)
{
    public VRViewState() : this(0, 0, VRViewport.DefaultOutputFov) { }

    /// <summary>拖动：按视场角换算像素到角度，拖动距离等于画面长边时转过一个视场角。</summary>
    /// <param name="deltaX">指针水平位移（DIP，向右为正）。画面跟手移动，相当于视线向反方向转。</param>
    /// <param name="deltaY">指针垂直位移（DIP，向下为正）。</param>
    public VRViewState Drag(double deltaX, double deltaY, double viewWidth, double viewHeight, VRLayout layout)
    {
        var degreesPerPoint = OutputFov / Math.Max(Math.Max(viewWidth, viewHeight), 1);
        return Rotate(-deltaX * degreesPerPoint, deltaY * degreesPerPoint, layout);
    }

    /// <summary>按角度增量转动视角（度，正值向右 / 向上），受排布的水平上限与 ±90° 俯仰限制。</summary>
    public VRViewState Rotate(double deltaYaw, double deltaPitch, VRLayout layout) =>
        this with { Yaw = Clamp(Yaw + deltaYaw, layout.YawLimit), Pitch = Clamp(Pitch + deltaPitch, 90) };

    /// <summary>缩放：<paramref name="scale"/> 大于 1 放大（视场角变小）；不大于 0 时不变。</summary>
    public VRViewState Zoom(double scale) =>
        scale > 0 ? this with { OutputFov = Math.Clamp(OutputFov / scale, VRViewport.MinOutputFov, VRViewport.MaxOutputFov) } : this;

    private static double Clamp(double value, double limit)
    {
        // 360° 全景水平方向循环，不设边界。
        if (limit < 180) return Math.Clamp(value, -limit, limit);
        var wrapped = value % 360;
        if (wrapped > 180) wrapped -= 360;
        if (wrapped < -180) wrapped += 360;
        return wrapped;
    }
}

/// <summary>
/// mpv 的「VR 转平面」着色器（<c>VR/Shaders/vr_flatten.glsl</c>，源自 Android 版）：按排布与视角填入参数后的源码。
/// 模板以嵌入资源随程序集发布。
/// </summary>
public static class VRShader
{
    private static readonly Lazy<string> Template = new(() =>
    {
        var assembly = typeof(VRShader).Assembly;
        var name = assembly.GetManifestResourceNames().Single(candidate => candidate.EndsWith("vr_flatten.glsl", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    });

    /// <summary>填好参数的着色器源码。参数均为数值，按不变区域性格式化为 GLSL 浮点字面量。</summary>
    /// <param name="aspect">输出画面的宽高比（宽 / 高）；非正数或非有限值时按 16:9。</param>
    /// <param name="dynamicLook">
    /// true 时生成 <c>vo=gpu-next</c> 的 <c>//!PARAM ... DYNAMIC</c> 变体：视角与宽高比通过 <see cref="LookShaderOpts"/>
    /// 热更新 uniform，拖动与缩放全程零写盘、零着色器重编译；false 为 <c>vo=gpu</c> 烘焙 <c>#define</c> 变体。
    /// </param>
    public static string Build(VRLayout layout, VRViewState view, double aspect, bool dynamicLook = false)
    {
        aspect = SanitizeAspect(aspect);
        var fov = Math.Clamp(view.OutputFov, VRViewport.MinOutputFov, VRViewport.MaxOutputFov);
        var lookParams = dynamicLook
            ? DynamicParam("YAW", view.Yaw, -360, 360)
              + DynamicParam("PITCH", view.Pitch, -90, 90)
              + DynamicParam("D_FOV", fov, VRViewport.MinOutputFov, VRViewport.MaxOutputFov)
              + DynamicParam("ASPECT", aspect, 0.1, 10)
            : "";
        var lookDefines = dynamicLook
            ? ""
            : $"#define YAW {Number(view.Yaw)}\n#define PITCH {Number(view.Pitch)}\n#define D_FOV {Number(fov)}\n#define ASPECT {Number(aspect)}";

        return Template.Value
            .Replace("__LOOK_PARAMS__", lookParams)
            .Replace("__LOOK_DEFINES__", lookDefines)
            .Replace("__ID_FOV__", Number(layout.InputFov))
            .Replace("__PROJ_MODE__", Number(layout.Projection switch { VRProjectionKind.HalfEquirect => 0, VRProjectionKind.Equirect => 1, _ => 2 }))
            .Replace("__STEREO_MODE__", Number(layout.Stereo switch { VRStereo.Mono => 0, VRStereo.SideBySide => 1, _ => 2 }));
    }

    /// <summary>生成 <c>gpu-next</c> 动态参数的 <c>glsl-shader-opts</c> 文本；仅更新 GPU uniform，不触发着色器重编译。</summary>
    public static string LookShaderOpts(VRViewState view, double aspect)
    {
        var fov = Math.Clamp(view.OutputFov, VRViewport.MinOutputFov, VRViewport.MaxOutputFov);
        return $"YAW={Number(view.Yaw)},PITCH={Number(view.Pitch)},D_FOV={Number(fov)},ASPECT={Number(SanitizeAspect(aspect))}";
    }

    private static double SanitizeAspect(double aspect) => !double.IsFinite(aspect) || aspect <= 0 ? 16.0 / 9 : Math.Clamp(aspect, 0.1, 10);

    private static string Number(double value) => value.ToString("0.0###", CultureInfo.InvariantCulture);

    private static string DynamicParam(string name, double value, double min, double max) =>
        $"//!PARAM {name}\n//!TYPE DYNAMIC float\n//!MINIMUM {Number(min)}\n//!MAXIMUM {Number(max)}\n{Number(value)}\n";
}
