namespace Vela.Domain;

/// <summary>视频缩放、去色带、平滑运动和动态峰值开关默认值对齐源播放器；画面亮度默认 0，不改变显示器配置。</summary>
public sealed record VideoProcessingSettings(string UpscaleFilter = "lanczos", string DownscaleFilter = "hermite", bool Deband = false, bool SmoothMotion = false,
    int Brightness = 0, bool DynamicPeak = true)
{
    /// <summary>拒绝白名单之外的引擎滤镜名称；无 IO，失败抛出 InvalidDataException。</summary>
    public void Validate()
    {
        if (Brightness is < -100 or > 100) throw new InvalidDataException("画面亮度超出允许范围。");
        if (UpscaleFilter is not ("bilinear" or "spline36" or "lanczos" or "ewa_lanczos") ||
            DownscaleFilter is not ("hermite" or "mitchell" or "catmull_rom" or "lanczos"))
            throw new InvalidDataException("视频缩放滤镜无效。");
    }

    /// <summary>校验后返回缩放、去色带、亮度与动态峰值参数；画面亮度为 -100～100，0 保持原画面；动态峰值开启映射 auto，由引擎按 GPU 能力启用。</summary>
    public IReadOnlyDictionary<string, string> CreateOptions()
    {
        Validate();
        return new Dictionary<string, string> { ["scale"] = UpscaleFilter, ["dscale"] = DownscaleFilter, ["deband"] = Deband ? "yes" : "no",
            ["brightness"] = Brightness.ToString(System.Globalization.CultureInfo.InvariantCulture), ["hdr-compute-peak"] = DynamicPeak ? "auto" : "no" };
    }

    /// <summary>常规倍速超过 1.01 时关闭插值并恢复音频同步；长按临时倍速不调用此方法。</summary>
    public IReadOnlyDictionary<string, string> CreateMotionOptions(double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentOutOfRangeException(nameof(speed));
        var enabled = SmoothMotion && speed <= 1.01;
        return new Dictionary<string, string> { ["interpolation"] = enabled ? "yes" : "no", ["video-sync"] = enabled ? "display-resample" : "audio" };
    }
}
