using Vela.Core;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Render;

namespace Vela.Player;

/// <summary>系统（Media Foundation）里是否装有对应的视频解码器，例如应用商店的「HEVC 视频扩展」「AV1 视频扩展」。</summary>
public sealed record SystemDecoders(bool Hevc, bool Av1);

/// <summary>
/// 生成发给服务器的设备能力。声明「支持」而实际不支持会让服务器给出播不了的直放流，所以拿不准的一律按不支持处理，由服务器转码。
/// <list type="bullet">
/// <item>mpv：FFmpeg 解码全部常见编码（AV1 用 dav1d 软解兜底），HDR10 在 SDR 显示器上做色调映射；
/// 杜比视界 Profile 5 / 8 需要高质量渲染器（gpu-next / libplacebo）做色彩转换，兼容渲染器下不声明。</item>
/// <item>系统内核：HEVC / AV1 取决于系统是否装了对应解码器（<see cref="ProbeSystemDecodersAsync"/> 的结果，探测前按不支持）；
/// HDR 与杜比视界不声明（输出链路不受应用控制）。</item>
/// </list>
/// </summary>
public static class PlaybackCapabilityProbe
{
    /// <summary>Media Foundation 的 <c>MFVideoFormat_AV1</c>（FourCC「AV01」）；<see cref="CodecSubtypes"/> 没有对应常量。</summary>
    private const string Av1Subtype = "{31305641-0000-0010-8000-00AA00389B71}";

    /// <summary>系统解码器探测结果；启动后由 <see cref="ProbeSystemDecodersAsync"/> 填写，之前为 null。只在界面线程写入。</summary>
    public static SystemDecoders? Decoders { get; private set; }
    /// <summary>默认音频渲染端点的声道数（经 WinRT AudioGraph / WASAPI 读取）；未探测或失败时为 null。</summary>
    public static int? MaxAudioChannels { get; private set; }
    /// <summary>默认音频渲染端点的采样率（Hz）。</summary>
    public static int? AudioSampleRate { get; private set; }

    public static string AudioEndpointSummary() => MaxAudioChannels is { } channels
        ? $"{channels} 声道{(AudioSampleRate is { } hz ? $" · {hz / 1000.0:0.#} kHz" : "")}（杜比 / DTS 直通需在音频设置中手动开启并连接对应接收器）"
        : "默认音频输出（尚未检测到多声道信息；直通需连接支持的功放 / 回音壁）";

    public static PlaybackCapabilities For(PlaybackEngineKind kind, MpvRenderer renderer = MpvRenderer.HighQuality) => kind switch
    {
        PlaybackEngineKind.Mpv => new PlaybackCapabilities
        {
            SupportsAV1 = true, SupportsDolbyVision = renderer == MpvRenderer.HighQuality, SupportsHDR10 = true
        },
        _ => new PlaybackCapabilities
        {
            SupportsAV1 = Decoders?.Av1 == true, SupportsHEVC = Decoders?.Hevc == true, SupportsDolbyVision = false, SupportsHDR10 = false
        }
    };

    /// <summary>查询系统中的 HEVC / AV1 解码器并记下结果。查询失败时按未安装处理（系统内核改由服务器转码，仍可播放）。</summary>
    public static async Task<SystemDecoders> ProbeSystemDecodersAsync()
    {
        var query = new CodecQuery();
        async Task<bool> HasDecoder(string subtype)
        {
            try
            {
                return (await query.FindAllAsync(CodecKind.Video, CodecCategory.Decoder, subtype)).Count > 0;
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        Decoders = new SystemDecoders(await HasDecoder(CodecSubtypes.VideoFormatHevc), await HasDecoder(Av1Subtype));
        await ProbeAudioEndpointAsync();
        return Decoders;
    }

    /// <summary>查询 Windows 默认音频渲染端点的通道数与采样率，供设置页「本机能力」展示；失败静默回退。</summary>
    public static async Task ProbeAudioEndpointAsync()
    {
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Media);
            var created = await AudioGraph.CreateAsync(settings);
            if (created.Status != AudioGraphCreationStatus.Success || created.Graph is null) return;
            using var graph = created.Graph;
            var props = graph.EncodingProperties;
            if (props.ChannelCount > 0) MaxAudioChannels = (int)props.ChannelCount;
            if (props.SampleRate > 0) AudioSampleRate = (int)props.SampleRate;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // 无音频设备或服务不可用时保留 null。
        }
    }

    /// <summary>窗口所在的显示器当前是否以 HDR 输出（Windows 设置里「使用 HDR」已开启）。取不到时为 false。</summary>
    public static bool IsHdrDisplay(Microsoft.UI.WindowId window)
    {
        try
        {
            var info = Microsoft.Graphics.Display.DisplayInformation.CreateForWindowId(window).GetAdvancedColorInfo();
            return info.CurrentAdvancedColorKind == Microsoft.Graphics.Display.DisplayAdvancedColorKind.HighDynamicRange;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return false;
        }
    }
}
