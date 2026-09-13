namespace Vela.Domain;

/// <summary>播放前选择的 Windows 色彩输出意图，不能替代实际显示器能力验证。</summary>
public enum VideoOutputMode
{
    /// <summary>由渲染器依据显示目标自动选择。</summary>
    Auto,
    /// <summary>把 HDR 内容映射到 BT.709 SDR。</summary>
    Sdr,
    /// <summary>请求 BT.2020 PQ 的 HDR10 输出，要求 Windows 和显示目标支持。</summary>
    Hdr10
}

/// <summary>视频色彩设置；选项在创建引擎前应用，当前播放期间保持不变。</summary>
/// <param name="Mode">目标输出模式。</param>
/// <param name="ToneMapping">固定白名单中的色调映射算法，默认 auto。</param>
/// <param name="OutputLevels">输出信号范围 auto/full/limited，默认 auto；不改变源内容的范围标记。</param>
public sealed record VideoOutputSettings(VideoOutputMode Mode = VideoOutputMode.Auto, string ToneMapping = "auto", string OutputLevels = "auto")
{
    /// <summary>当前 gpu-next 支持并在界面提供的算法列表。</summary>
    public static IReadOnlyList<string> ToneMappings { get; } = Array.AsReadOnly(new[] { "auto", "bt.2390", "bt.2446a", "spline", "mobius", "reinhard", "hable" });

    /// <summary>生成一组自洽的目标与交换链配置，非法模式、算法或输出范围直接拒绝。</summary>
    /// <returns>可信 MPV 启动选项；实际输出仍需读取 video-target-params 并验证显示设备。</returns>
    public IReadOnlyDictionary<string, string> CreateOptions()
    {
        if (!Enum.IsDefined(Mode) || !ToneMappings.Contains(ToneMapping) || OutputLevels is not ("auto" or "full" or "limited")) throw new ArgumentException("色彩输出设置无效。");
        // gpu-next 处理 DV 元数据的颜色重映射，不声称原生 DV 信号直通或 DV7 文件转换。
        return new Dictionary<string, string>
        {
            ["vo"] = "gpu-next", ["tone-mapping"] = ToneMapping, ["hdr-compute-peak"] = "auto",
            ["video-output-levels"] = OutputLevels,
            ["target-colorspace-hint"] = Mode == VideoOutputMode.Auto ? "auto" : "yes",
            ["target-trc"] = Mode switch { VideoOutputMode.Sdr => "srgb", VideoOutputMode.Hdr10 => "pq", _ => "auto" },
            ["target-prim"] = Mode switch { VideoOutputMode.Sdr => "bt.709", VideoOutputMode.Hdr10 => "bt.2020", _ => "auto" },
            ["d3d11-output-csp"] = Mode switch { VideoOutputMode.Sdr => "srgb", VideoOutputMode.Hdr10 => "pq", _ => "auto" }
        };
    }
}
