using System.Runtime.InteropServices;
using Vela.Core;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Render;

namespace Vela.Player;

/// <summary>系统（Media Foundation）里是否装有对应的视频解码器，例如应用商店的「HEVC 视频扩展」「AV1 视频扩展」「VP9 视频扩展」。</summary>
public sealed record SystemDecoders(bool Hevc, bool Av1, bool Vp9 = false);

/// <summary>
/// GPU（Direct3D 11 Video Device / DXVA2）实际支持的硬件视频解码能力。
/// <paramref name="HardwareCodecs"/> 的键为服务端标准编码名（如 <c>h264</c>、<c>hevc</c>、<c>vp9</c>、<c>av1</c>），
/// 值为该硬件解码器支持的最大宽度（像素，如 4096 / 8192）。
/// </summary>
public sealed record GpuVideoDecoders(IReadOnlyDictionary<string, int> HardwareCodecs, bool SupportsHevc10Bit, bool SupportsVp910Bit)
{
    public bool Supports(string codec) => HardwareCodecs.ContainsKey(codec);
    public int? MaxWidth(string codec) => HardwareCodecs.TryGetValue(codec, out var width) ? width : null;
}

/// <summary>
/// 生成发给服务器的设备能力。按本机真实 GPU（D3D11 Video / DXVA2）、Media Foundation 与 CPU 算力实测，
/// 动态决定哪些编码可直连以及各编码直连分辨率上限，超出本机能力的流自动交由服务器转码。
/// </summary>
public static class PlaybackCapabilityProbe
{
    /// <summary>Media Foundation 的 <c>MFVideoFormat_AV1</c>（FourCC「AV01」）；<see cref="CodecSubtypes"/> 没有对应常量。</summary>
    private const string Av1Subtype = "{31305641-0000-0010-8000-00AA00389B71}";
    /// <summary>Media Foundation 的 <c>MFVideoFormat_VP90</c>（FourCC「VP90」）。</summary>
    private const string Vp9Subtype = "{30395056-0000-0010-8000-00AA00389B71}";

    /// <summary>系统 Media Foundation 解码器探测结果；启动后由 <see cref="ProbeSystemDecodersAsync"/> 填写，之前为 null。</summary>
    public static SystemDecoders? Decoders { get; private set; }
    /// <summary>GPU（D3D11VA）硬件视频解码探测结果；启动后由 <see cref="ProbeSystemDecodersAsync"/> 异步探测，也可按需同步兜底。</summary>
    public static GpuVideoDecoders? GpuDecoders { get; private set; }
    /// <summary>本机 CPU 软件解码性能档位。</summary>
    public static CpuDecodeTier CpuTier { get; } = DetectCpuTier();
    /// <summary>默认音频渲染端点的声道数（经 WinRT AudioGraph / WASAPI 读取）；未探测或失败时为 null。</summary>
    public static int? MaxAudioChannels { get; private set; }
    /// <summary>默认音频渲染端点的采样率（Hz）。</summary>
    public static int? AudioSampleRate { get; private set; }

    /// <summary>供 mpv <c>hwdec-codecs</c> 使用的 GPU 实测硬解编码列表；探测不可用时回退 <c>all</c>。</summary>
    public static string GpuHwdecCodecs
    {
        get
        {
            var gpu = GpuDecoders;
            if (gpu is null || gpu.HardwareCodecs.Count == 0) return "all";
            return string.Join(',', gpu.HardwareCodecs.Keys);
        }
    }

    public static string AudioEndpointSummary() => MaxAudioChannels is { } channels
        ? $"{channels} 声道{(AudioSampleRate is { } hz ? $" · {hz / 1000.0:0.#} kHz" : "")}"
        : "默认音频输出";

    public static string HardwareDecodeSummary()
    {
        var cpuLabel = CpuTier switch
        {
            CpuDecodeTier.Strong => $"高性能 CPU（{Environment.ProcessorCount} 线程）",
            CpuDecodeTier.Standard => $"主流 CPU（{Environment.ProcessorCount} 线程）",
            _ => $"轻量 CPU（{Environment.ProcessorCount} 线程）"
        };
        if (GpuDecoders is null) return $"GPU 硬解检测中 · {cpuLabel}";
        if (GpuDecoders.HardwareCodecs.Count == 0) return $"未检测到 GPU 硬件视频解码器 · {cpuLabel}";
        var codecs = string.Join(" / ", GpuDecoders.HardwareCodecs
            .Select(kv => $"{kv.Key.ToUpperInvariant()}({(kv.Value >= 7680 ? "8K" : kv.Value >= 3840 ? "4K" : "1080p")})"));
        return $"GPU 硬解：{codecs} · {cpuLabel}";
    }

    public static PlaybackCapabilities For(PlaybackEngineKind kind, MpvRenderer renderer = MpvRenderer.HighQuality)
    {
        var gpu = GpuDecoders;
        if (kind == PlaybackEngineKind.Mpv)
        {
            var codecs = BuildMpvVideoCodecs(gpu, CpuTier);
            return new PlaybackCapabilities
            {
                SupportsHEVC = gpu?.Supports("hevc") ?? true,
                SupportsAV1 = gpu?.Supports("av1") ?? (CpuTier == CpuDecodeTier.Strong),
                SupportsDolbyVision = renderer == MpvRenderer.HighQuality,
                SupportsHDR10 = true,
                CpuTier = CpuTier,
                VideoCodecs = codecs
            };
        }

        var mfHevc = Decoders?.Hevc == true;
        var mfAv1 = Decoders?.Av1 == true;
        var systemCodecs = BuildSystemVideoCodecs(Decoders, gpu);
        return new PlaybackCapabilities
        {
            SupportsHEVC = mfHevc,
            SupportsAV1 = mfAv1,
            SupportsDolbyVision = false,
            SupportsHDR10 = false,
            CpuTier = CpuTier,
            VideoCodecs = systemCodecs
        };
    }

    /// <summary>
    /// 按 GPU 硬件解码与 CPU 软解档位动态生成 mpv 的直连视频编码表与单编码分辨率上限：
    /// 有 GPU 硬解时按 GPU 实测最大宽度直连；无 GPU 硬解时按 CPU 算力给出软解上限，弱 CPU 直接排除重编码以触发服务端转码。
    /// </summary>
    public static IReadOnlyList<VideoCodecCapability> BuildMpvVideoCodecs(GpuVideoDecoders? gpu, CpuDecodeTier cpuTier)
    {
        var list = new List<VideoCodecCapability>();

        void AddModern(string codec, int swStandardMaxWidth, int swStrongMaxWidth, bool hwSupports10Bit = true)
        {
            if (gpu?.MaxWidth(codec) is { } hwMaxWidth)
            {
                list.Add(new VideoCodecCapability(codec, HardwareAccelerated: true, MaxWidth: hwMaxWidth, Supports10Bit: hwSupports10Bit));
                return;
            }
            // 无 GPU 硬解：按 CPU 档位决定是否声明直连及分辨率上限（超限自动服务端转码）。
            int? swLimit = cpuTier switch
            {
                CpuDecodeTier.Weak => null,
                CpuDecodeTier.Standard => swStandardMaxWidth,
                CpuDecodeTier.Strong => swStrongMaxWidth,
                _ => swStandardMaxWidth
            };
            if (swLimit is { } limit)
            {
                list.Add(new VideoCodecCapability(codec, HardwareAccelerated: false, MaxWidth: limit));
            }
        }

        // H.264 始终可解码：优先取 GPU 实测宽度，无 GPU 时按 CPU 档位限制上限。
        var h264Hw = gpu?.MaxWidth("h264");
        list.Add(new VideoCodecCapability(
            "h264",
            HardwareAccelerated: h264Hw is not null,
            MaxWidth: h264Hw ?? (cpuTier == CpuDecodeTier.Weak ? 1920 : 4096)));

        // 若 GPU 尚未探测（null），先按保守策略保留 HEVC 4K 与 AV1 软解上限，避免起播探测竞态误伤常见片源。
        if (gpu is null)
        {
            list.Add(new VideoCodecCapability("hevc", HardwareAccelerated: true, MaxWidth: 4096));
            AddModern("vp9", swStandardMaxWidth: 1920, swStrongMaxWidth: 3840);
            AddModern("av1", swStandardMaxWidth: 1920, swStrongMaxWidth: 2560);
        }
        else
        {
            AddModern("hevc", swStandardMaxWidth: 1920, swStrongMaxWidth: 3840, hwSupports10Bit: gpu.SupportsHevc10Bit);
            AddModern("vp9", swStandardMaxWidth: 1920, swStrongMaxWidth: 3840, hwSupports10Bit: gpu.SupportsVp910Bit);
            AddModern("av1", swStandardMaxWidth: 1920, swStrongMaxWidth: 2560);
        }

        // 传统与专业编码：有 GPU 硬解则直连硬解，否则按 CPU 档位软解。
        foreach (var codec in new[] { "vc1", "mpeg2video", "vp8" })
        {
            if (gpu?.MaxWidth(codec) is { } hwMaxWidth)
            {
                list.Add(new VideoCodecCapability(codec, HardwareAccelerated: true, MaxWidth: hwMaxWidth));
            }
            else if (cpuTier != CpuDecodeTier.Weak || codec != "vc1")
            {
                list.Add(new VideoCodecCapability(codec, HardwareAccelerated: false, MaxWidth: cpuTier == CpuDecodeTier.Weak ? 1920 : 3840));
            }
        }

        var legacyLimit = cpuTier == CpuDecodeTier.Weak ? 1920 : 3840;
        foreach (var codec in new[] { "mpeg4", "mpeg1video", "mjpeg", "flv1", "msmpeg4v3", "msmpeg4v2", "wmv2", "wmv1", "rv40", "rv30", "h263", "dvvideo" })
        {
            list.Add(new VideoCodecCapability(codec, HardwareAccelerated: false, MaxWidth: legacyLimit));
        }

        if (cpuTier != CpuDecodeTier.Weak)
        {
            foreach (var codec in new[] { "wmv3", "theora", "prores" })
            {
                list.Add(new VideoCodecCapability(codec, HardwareAccelerated: false, MaxWidth: cpuTier == CpuDecodeTier.Strong ? 3840 : 1920));
            }
        }

        return list;
    }

    public static IReadOnlyList<VideoCodecCapability> BuildSystemVideoCodecs(SystemDecoders? mf, GpuVideoDecoders? gpu)
    {
        var list = new List<VideoCodecCapability>
        {
            new("h264", HardwareAccelerated: gpu?.Supports("h264") ?? true, MaxWidth: gpu?.MaxWidth("h264"))
        };
        if (mf?.Hevc == true)
        {
            list.Add(new("hevc", HardwareAccelerated: gpu?.Supports("hevc") ?? false, MaxWidth: gpu?.MaxWidth("hevc")));
        }
        if (mf?.Av1 == true)
        {
            list.Add(new("av1", HardwareAccelerated: gpu?.Supports("av1") ?? false, MaxWidth: gpu?.MaxWidth("av1")));
        }
        return list;
    }

    /// <summary>查询系统 Media Foundation 解码器、GPU（D3D11 Video）硬件解码档位与默认音频端点。</summary>
    public static async Task<SystemDecoders> ProbeSystemDecodersAsync()
    {
        var gpuTask = Task.Run(ProbeGpuVideoDecoders);
        var query = new CodecQuery();
        async Task<bool> HasDecoder(string subtype)
        {
            try
            {
                return (await query.FindAllAsync(CodecKind.Video, CodecCategory.Decoder, subtype)).Count > 0;
            }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        var hevc = await HasDecoder(CodecSubtypes.VideoFormatHevc);
        var av1 = await HasDecoder(Av1Subtype);
        var vp9 = await HasDecoder(Vp9Subtype);
        Decoders = new SystemDecoders(hevc, av1, vp9);
        GpuDecoders = await gpuTask;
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
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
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
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            return false;
        }
    }

    private static CpuDecodeTier DetectCpuTier()
    {
        var cores = Environment.ProcessorCount;
        var totalRamBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var lowRam = totalRamBytes is > 0 and < 4L * 1024 * 1024 * 1024;
        var ampleRam = totalRamBytes <= 0 || totalRamBytes >= 8L * 1024 * 1024 * 1024;
        if (cores <= 4 || lowRam) return CpuDecodeTier.Weak;
        if (cores >= 12 && ampleRam) return CpuDecodeTier.Strong;
        return CpuDecodeTier.Standard;
    }

    /// <summary>通过 D3D11 <c>ID3D11VideoDevice</c> 实测默认 GPU 的硬件解码 Profile 与最大解码分辨率。</summary>
    private static GpuVideoDecoders ProbeGpuVideoDecoders()
    {
        nint device = 0;
        nint context = 0;
        nint videoDevice = 0;
        try
        {
            // D3D_DRIVER_TYPE_HARDWARE = 1, D3D11_CREATE_DEVICE_VIDEO_SUPPORT = 0x800, D3D11_SDK_VERSION = 7。
            var hr = D3D11Native.CreateDevice(0, 1, 0, 0x800u, 0, 0, 7u, out device, out _, out context);
            if (hr < 0 || device == 0)
            {
                hr = D3D11Native.CreateDevice(0, 1, 0, 0u, 0, 0, 7u, out device, out _, out context);
                if (hr < 0 || device == 0) return new GpuVideoDecoders(new Dictionary<string, int>(StringComparer.Ordinal), false, false);
            }

            var iidVideoDevice = new Guid("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");
            if (Marshal.QueryInterface(device, in iidVideoDevice, out videoDevice) < 0 || videoDevice == 0)
            {
                return new GpuVideoDecoders(new Dictionary<string, int>(StringComparer.Ordinal), false, false);
            }

            var vtable = Marshal.ReadIntPtr(videoDevice);
            var getProfileCount = Marshal.GetDelegateForFunctionPointer<D3D11Native.GetVideoDecoderProfileCount>(Marshal.ReadIntPtr(vtable, 11 * nint.Size));
            var getProfile = Marshal.GetDelegateForFunctionPointer<D3D11Native.GetVideoDecoderProfile>(Marshal.ReadIntPtr(vtable, 12 * nint.Size));
            var getConfigCount = Marshal.GetDelegateForFunctionPointer<D3D11Native.GetVideoDecoderConfigCount>(Marshal.ReadIntPtr(vtable, 14 * nint.Size));

            var count = getProfileCount(videoDevice);
            var codecs = new Dictionary<string, int>(StringComparer.Ordinal);
            var hevc10 = false;
            var vp910 = false;

            for (uint i = 0; i < count; i++)
            {
                if (getProfile(videoDevice, i, out var guid) < 0) continue;
                var mapped = MapDecoderProfile(guid, out var is10Bit);
                if (mapped is null) continue;
                if (mapped == "hevc" && is10Bit) hevc10 = true;
                if (mapped == "vp9" && is10Bit) vp910 = true;

                var probedMax = ProbeProfileMaxWidth(videoDevice, getConfigCount, guid, mapped, is10Bit);
                if (!codecs.TryGetValue(mapped, out var existing) || probedMax > existing)
                {
                    codecs[mapped] = probedMax;
                }
            }
            return new GpuVideoDecoders(codecs, hevc10, vp910);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            return new GpuVideoDecoders(new Dictionary<string, int>(StringComparer.Ordinal), false, false);
        }
        finally
        {
            if (videoDevice != 0) Marshal.Release(videoDevice);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    private static int ProbeProfileMaxWidth(
        nint videoDevice, D3D11Native.GetVideoDecoderConfigCount getConfigCount, Guid profile, string codec, bool preferP010)
    {
        // DXGI_FORMAT_NV12 = 103, DXGI_FORMAT_P010 = 104。
        ReadOnlySpan<uint> formats = preferP010 ? [104u, 103u] : [103u, 104u];
        ReadOnlySpan<(uint SampleW, uint SampleH, int ReportedMaxWidth)> tiers =
        [
            (7680u, 4320u, 8192),
            (3840u, 2160u, 4096),
            (1920u, 1080u, 1920)
        ];
        foreach (var (w, h, reported) in tiers)
        {
            foreach (var format in formats)
            {
                var desc = new D3D11Native.VideoDecoderDesc { Guid = profile, SampleWidth = w, SampleHeight = h, OutputFormat = format };
                if (getConfigCount(videoDevice, in desc, out var cfgCount) >= 0 && cfgCount > 0)
                {
                    return reported;
                }
            }
        }
        return codec is "h264" or "hevc" or "vp9" or "av1" ? 4096 : 1920;
    }

    private static string? MapDecoderProfile(Guid profile, out bool is10Bit)
    {
        is10Bit = false;
        if (profile == D3D11Native.H264VldNoFgt || profile == D3D11Native.H264VldFgt || profile == D3D11Native.H264VldFmoAso) return "h264";
        if (profile == D3D11Native.HevcVldMain) return "hevc";
        if (profile == D3D11Native.HevcVldMain10) { is10Bit = true; return "hevc"; }
        if (profile == D3D11Native.Vp9VldProfile0) return "vp9";
        if (profile == D3D11Native.Vp9Vld10BitProfile2) { is10Bit = true; return "vp9"; }
        if (profile == D3D11Native.Av1VldProfile0 || profile == D3D11Native.Av1VldProfile1 || profile == D3D11Native.Av1VldProfile2)
        {
            is10Bit = true;
            return "av1";
        }
        if (profile == D3D11Native.Vc1Vld || profile == D3D11Native.Vc1D2010) return "vc1";
        if (profile == D3D11Native.Mpeg2Vld) return "mpeg2video";
        if (profile == D3D11Native.Vp8Vld) return "vp8";
        return null;
    }

    private static class D3D11Native
    {
        internal static readonly Guid H264VldNoFgt = new("1b81be68-a0c7-11d3-b984-00c04f2e73c5");
        internal static readonly Guid H264VldFgt = new("1b81be69-a0c7-11d3-b984-00c04f2e73c5");
        internal static readonly Guid H264VldFmoAso = new("d5f04ff9-3418-45d8-9561-32a76aae2ddd");
        internal static readonly Guid HevcVldMain = new("5b11d51b-2f4c-4452-bcc3-09f2a1160cc0");
        internal static readonly Guid HevcVldMain10 = new("107af0e0-ef1a-4d19-aba8-67a163073d13");
        internal static readonly Guid Vp9VldProfile0 = new("463707f8-a1d0-4585-876d-83aa6d60b89e");
        internal static readonly Guid Vp9Vld10BitProfile2 = new("a4c749ef-6ecf-48aa-8448-50a7a1165ff7");
        internal static readonly Guid Av1VldProfile0 = new("b8be4ccb-cf53-46ba-8d59-d6b8a6da5d2a");
        internal static readonly Guid Av1VldProfile1 = new("6936ff0f-45b1-4163-9cc1-646ef6946108");
        internal static readonly Guid Av1VldProfile2 = new("0c5f2aa1-e541-4089-bb7b-98110a19d7c8");
        internal static readonly Guid Vc1Vld = new("1b81bea3-a0c7-11d3-b984-00c04f2e73c5");
        internal static readonly Guid Vc1D2010 = new("1b81bea4-a0c7-11d3-b984-00c04f2e73c5");
        internal static readonly Guid Mpeg2Vld = new("ee27417f-5e28-4e65-beea-1d26b508adc9");
        internal static readonly Guid Vp8Vld = new("90b899ea-3a62-4705-88b3-8df04b2744e7");

        [StructLayout(LayoutKind.Sequential)]
        internal struct VideoDecoderDesc
        {
            public Guid Guid;
            public uint SampleWidth;
            public uint SampleHeight;
            public uint OutputFormat;
        }

        [DllImport("d3d11.dll", EntryPoint = "D3D11CreateDevice", CallingConvention = CallingConvention.StdCall)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CreateDevice(
            nint adapter,
            int driverType,
            nint software,
            uint flags,
            nint featureLevels,
            uint featureLevelCount,
            uint sdkVersion,
            out nint device,
            out int featureLevel,
            out nint immediateContext);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate uint GetVideoDecoderProfileCount(nint self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate int GetVideoDecoderProfile(nint self, uint index, out Guid profile);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate int GetVideoDecoderConfigCount(nint self, in VideoDecoderDesc desc, out uint count);
    }
}
