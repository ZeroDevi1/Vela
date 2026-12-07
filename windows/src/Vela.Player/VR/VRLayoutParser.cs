using System.Text.RegularExpressions;

namespace Vela.Player;

/// <summary>
/// 从文件名 / 路径 / 标签严格识别 VR 排布。规则与 macOS 版 <c>VRLayoutParser</c>（Vela-iOS <c>c64b4ae</c>）及 Android 版保持一致：
/// <list type="bullet">
/// <item>必须出现投影标记（独立的「VR」字样或 DMM 系 VR 番号按 180° 处理）；标题里单独的「180」（如《180 天》）不算。</item>
/// <item><c>video3DFormat</c> 只在已识别投影后补充立体排布。</item>
/// <item>已知视频尺寸时以宽高比为最终依据：VR 帧只可能是 1:2 / 1:1 / 2:1 / 4:1，
/// 名字带 VR 但比例为 16:9 的文件（已转平面）会被排除；缺少立体标记时按比例推断。</item>
/// </list>
/// </summary>
public static partial class VRLayoutParser
{
    /// <summary>宽高比与目标比例的相对误差上限；容纳 5760x2880、8192x4096 及少量裁边 / 非方像素。</summary>
    internal const double AspectTolerance = 0.06;

    [GeneratedRegex(@"(?:^|[_\-. ])(?:mkx220|fisheye220|f220)(?:$|[_\-. ])")]
    private static partial Regex Fisheye220();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:mkx200|fisheye200|f200|rf70)(?:$|[_\-. ])")]
    private static partial Regex Fisheye200();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:fisheye190|f190|fisheye|rf52)(?:$|[_\-. ])")]
    private static partial Regex Fisheye190();
    /// <summary>
    /// DMM 系 VR 番号：前缀含 vr（crvr / sivr / 3dsvr / urvrsp / vrkm ...）后跟编号。
    /// 前面允许数字，兼容 <c>1sivr00123</c>、<c>h_1155crvr00123</c> 这类内容 ID 写法。
    /// </summary>
    [GeneratedRegex(@"(?:^|[^a-z])[a-z]{0,5}vr[a-z]{0,3}[-_]?\d{2,}")]
    private static partial Regex JavStudio();
    /// <summary>独立的 VR 字样：<c>_VR_</c>、<c>【VR】</c>、<c>[8KVR]</c>；前后不能紧贴字母数字，避免误中普通单词。</summary>
    [GeneratedRegex(@"(?:^|[^a-z0-9])(?:\d{1,2}k)?vr(?:$|[^a-z0-9])")]
    private static partial Regex VrWord();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:vr180|180x180|hequirect)(?:$|[_\-. ])|[_\-.]180[_\-. ]")]
    private static partial Regex HalfEquirect();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:vr360|360x180|360x360|equirect)(?:$|[_\-. ])|[_\-.]360[_\-. ]")]
    private static partial Regex Equirect();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:sbs|3dh|lr)(?:$|[_\-. ])")]
    private static partial Regex StereoSbs();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:tb|ou|3dv)(?:$|[_\-. ])")]
    private static partial Regex StereoTb();
    [GeneratedRegex(@"(?:^|[_\-. ])(?:mono|2d)(?:$|[_\-. ])")]
    private static partial Regex StereoMono();
    [GeneratedRegex(@"\.[a-z0-9]{2,4}$")]
    private static partial Regex FileExtension();

    /// <summary>自动识别失败时供用户手动选择的排布。</summary>
    public static IReadOnlyList<VRLayout> ManualOptions { get; } =
    [
        new(VRProjectionKind.HalfEquirect, VRStereo.SideBySide, 180),
        new(VRProjectionKind.HalfEquirect, VRStereo.TopBottom, 180),
        new(VRProjectionKind.HalfEquirect, VRStereo.Mono, 180),
        new(VRProjectionKind.Equirect, VRStereo.SideBySide, 360),
        new(VRProjectionKind.Equirect, VRStereo.TopBottom, 360),
        new(VRProjectionKind.Equirect, VRStereo.Mono, 360),
        new(VRProjectionKind.Fisheye, VRStereo.SideBySide, 190),
        new(VRProjectionKind.Fisheye, VRStereo.SideBySide, 200),
        new(VRProjectionKind.Fisheye, VRStereo.SideBySide, 220)
    ];

    /// <summary>识别排布；各项输入都可缺省。不是 VR 片源（或尺寸表明已转成平面）时为 null。</summary>
    /// <param name="mediaSourcePath">媒体源的文件路径或地址，只取文件名部分。</param>
    /// <param name="video3DFormat">服务器的 <c>Video3DFormat</c> 字段。</param>
    public static VRLayout? Parse(
        string? mediaSourcePath = null, string? itemPath = null, string? itemName = null, string? mediaSourceName = null,
        IReadOnlyList<string>? tags = null, string? video3DFormat = null, int? videoWidth = null, int? videoHeight = null)
    {
        (VRProjectionKind Kind, int Fov)? projection = null;
        VRStereo? stereo = null;

        // 1. 文件名、条目名、媒体源名，按可信度从高到低。
        foreach (var text in (string?[])[FileName(mediaSourcePath), FileName(itemPath), itemName, mediaSourceName])
        {
            if (Normalize(text) is not { } normalized) continue;
            projection ??= ScanProjection(normalized);
            stereo ??= ScanStereo(normalized);
            if (projection is not null && stereo is not null) break;
        }

        // 2. 标签补充仍缺的部分。
        if (projection is null || stereo is null)
        {
            foreach (var tag in tags ?? [])
            {
                if (ScanTag(tag) is not var (tagProjection, tagStereo)) continue;
                projection ??= tagProjection;
                stereo ??= tagStereo;
                if (projection is not null && stereo is not null) break;
            }
        }

        if (projection is not var (kind, inputFov)) return null;
        var declared = stereo ?? StereoFromVideo3DFormat(video3DFormat);

        // 3. 尺寸校验与立体排布推断。
        VRStereo resolved;
        if (videoWidth is > 0 and var width && videoHeight is > 0 and var height)
        {
            var candidates = StereoCandidates(kind, (double)width / height);
            // 尺寸不可能是任何 VR 排布：名字带 VR 但已转成平面的片。
            if (candidates.Count == 0) return null;
            resolved = declared is { } wanted && candidates.Contains(wanted) ? wanted : candidates[0];
        }
        else
        {
            resolved = declared ?? VRStereo.SideBySide;
        }
        return new VRLayout(kind, resolved, inputFov);
    }

    private static (VRProjectionKind, int)? ScanProjection(string text)
    {
        if (Fisheye220().IsMatch(text)) return (VRProjectionKind.Fisheye, 220);
        if (Fisheye200().IsMatch(text)) return (VRProjectionKind.Fisheye, 200);
        if (Fisheye190().IsMatch(text)) return (VRProjectionKind.Fisheye, 190);
        if (HalfEquirect().IsMatch(text)) return (VRProjectionKind.HalfEquirect, 180);
        if (Equirect().IsMatch(text)) return (VRProjectionKind.Equirect, 360);
        // 排在明确的 180 / 360 标记之后：vr360 也符合番号的写法。
        // DMM 系 VR 番号发布为 180° 等距柱状 SBS；按鱼眼展开会让画面越往边缘越拉伸。
        if (JavStudio().IsMatch(text)) return (VRProjectionKind.HalfEquirect, 180);
        // 只写了「VR」时按最常见的 180° 处理；尺寸不符的平面片由宽高比校验排除。
        if (VrWord().IsMatch(text)) return (VRProjectionKind.HalfEquirect, 180);
        return null;
    }

    private static VRStereo? ScanStereo(string text)
    {
        if (StereoMono().IsMatch(text)) return VRStereo.Mono;
        if (StereoTb().IsMatch(text)) return VRStereo.TopBottom;
        if (StereoSbs().IsMatch(text)) return VRStereo.SideBySide;
        return null;
    }

    /// <summary>标签：整个标签恰为投影标记时直接采用，否则按文件名规则扫描。两者都识别不出时为 null。</summary>
    private static ((VRProjectionKind, int)? Projection, VRStereo? Stereo)? ScanTag(string raw)
    {
        var tag = raw.Trim().ToLowerInvariant();
        if (tag.Length == 0) return null;
        (VRProjectionKind, int)? exact = tag switch
        {
            "vr" or "vr180" or "180x180" or "hequirect" => (VRProjectionKind.HalfEquirect, 180),
            "vr360" or "360" or "equirect" => (VRProjectionKind.Equirect, 360),
            "mkx220" or "fisheye220" or "f220" => (VRProjectionKind.Fisheye, 220),
            "mkx200" or "fisheye200" or "f200" or "rf70" => (VRProjectionKind.Fisheye, 200),
            "fisheye190" or "f190" or "fisheye" or "rf52" => (VRProjectionKind.Fisheye, 190),
            _ => null
        };
        if (exact is not null) return (exact, ScanStereo($" {tag} "));
        if (Normalize(tag) is not { } normalized) return null;
        var projection = ScanProjection(normalized);
        var stereo = ScanStereo(normalized);
        return projection is null && stereo is null ? null : (projection, stereo);
    }

    /// <summary>
    /// 与宽高比吻合的排布，按常见程度排序；为空表示不是 VR 帧。
    /// 单眼画面：180° 等距柱状 / 鱼眼为 1:1，360° 等距柱状为 2:1；左右排布宽度翻倍，上下排布高度翻倍。
    /// </summary>
    private static List<VRStereo> StereoCandidates(VRProjectionKind projection, double aspect)
    {
        var eye = projection == VRProjectionKind.Equirect ? 2.0 : 1.0;
        (VRStereo Stereo, double Aspect)[] options = [(VRStereo.SideBySide, eye * 2), (VRStereo.Mono, eye), (VRStereo.TopBottom, eye / 2)];
        return [.. options.Where(option => Math.Abs(aspect / option.Aspect - 1) <= AspectTolerance).Select(option => option.Stereo)];
    }

    private static VRStereo? StereoFromVideo3DFormat(string? format) => format?.Trim().ToLowerInvariant() switch
    {
        "halfsidebyside" or "fullsidebyside" => VRStereo.SideBySide,
        "halftopandbottom" or "fulltopandbottom" => VRStereo.TopBottom,
        _ => null
    };

    /// <summary>路径或地址的文件名部分（去掉查询串，兼容 / 与 \ 两种分隔符）；空白输入为 null。</summary>
    private static string? FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var withoutQuery = path.Split('?', 2)[0];
        var name = withoutQuery.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? withoutQuery;
        return name.Length == 0 ? null : name;
    }

    /// <summary>小写、去掉扩展名，并在两端补空格，使「词首 / 词尾」与「分隔符之间」能用同一组模式匹配。</summary>
    private static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = (FileName(raw) ?? raw).ToLowerInvariant();
        return $" {FileExtension().Replace(name, " ")} ";
    }
}
