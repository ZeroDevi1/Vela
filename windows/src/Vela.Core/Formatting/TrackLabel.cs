using System.Globalization;
using System.Text.RegularExpressions;

namespace Vela.Core;

public enum TrackFlag { Default, Forced, External }

public enum TrackKind { Audio, Subtitle }

/// <summary>
/// 音轨 / 字幕的展示信息：服务器原始标题 + 中文语言名 + 采样率 / 码率 + 默认 / 强制 / 外挂标记。
/// 详情页播放源卡片与播放器内面板共用，保证两处显示一致。
/// </summary>
/// <param name="Title">服务器给出的标题，去掉了与 <paramref name="Flags"/> 重复的「Default / Forced / External」后缀。</param>
/// <param name="LanguageName">中文语言名，例如「日语」「国语」「简体中文」；无法识别时为 null。</param>
/// <param name="Details">补充参数，例如「48 kHz」「192 kbps」。</param>
/// <param name="Flags">默认 / 强制 / 外挂标记。</param>
/// <param name="TrackTitle">未包含在 <paramref name="Title"/> 中的独立轨道名称或外挂字幕文件名。</param>
public sealed record TrackLabel(
    string Title,
    string? LanguageName,
    IReadOnlyList<string> Details,
    IReadOnlyList<TrackFlag> Flags,
    string? TrackTitle = null)
{
    /// <summary>第二行文字：语言名、独立轨道名、参数与标记，以「 · 」连接；全部为空时为 null。</summary>
    public string? DetailLine
    {
        get
        {
            var parts = new List<string>();
            if (LanguageName is not null) parts.Add(LanguageName);
            if (TrackTitle is not null) parts.Add(TrackTitle);
            parts.AddRange(Details);
            parts.AddRange(Flags.Select(TrackLabelFormatter.FlagTitle));
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }
}

/// <summary>构造 <see cref="TrackLabel"/> 所需的轨道属性，与网络层 DTO 解耦。</summary>
public sealed record TrackAttributes
{
    public required TrackKind Kind { get; init; }
    public required int Index { get; init; }
    /// <summary>ISO 639-1 / 639-2 语言代码，也可能是 <c>chs</c> / <c>zh-TW</c> 等非标准写法。</summary>
    public string? Language { get; init; }
    /// <summary>封装内的轨道标题（例如「简日双语」「Cantonese」）。</summary>
    public string? Title { get; init; }
    /// <summary>服务器拼好的展示标题（例如「Japanese - AC3 - Stereo - Default」）。</summary>
    public string? DisplayTitle { get; init; }
    public string? Codec { get; init; }
    public int? Channels { get; init; }
    public string? ChannelLayout { get; init; }
    /// <summary>采样率（Hz）。</summary>
    public int? SampleRate { get; init; }
    /// <summary>码率（bit/s）。</summary>
    public int? BitRate { get; init; }
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
    public bool IsExternal { get; init; }
    /// <summary>外挂字幕等流的文件路径，用于在标题缺失时回退为文件名。</summary>
    public string? Path { get; init; }
}

public static partial class TrackLabelFormatter
{
    public static string FlagTitle(TrackFlag flag) => flag switch
    {
        TrackFlag.Default => "默认",
        TrackFlag.Forced => "强制",
        TrackFlag.External => "外挂",
        _ => throw new ArgumentOutOfRangeException(nameof(flag))
    };

    public static TrackLabel Label(TrackAttributes track)
    {
        var fallback = track.Kind == TrackKind.Audio ? $"音轨 {track.Index}" : $"字幕 {track.Index}";
        var fileName = ExternalFileName(
            track.Path,
            track.IsExternal || (track.Kind == TrackKind.Subtitle && HasSubtitleExtension(track.Path)));
        var explicitName = NonEmptyTrimmed(track.Title) ?? fileName;
        var rawDisplay = NonEmptyTrimmed(track.DisplayTitle);
        var title = StripFlagSuffixes(rawDisplay ?? explicitName ?? NonEmptyTrimmed(track.Language) ?? fallback);

        var details = new List<string>();
        // Emby 对没有标题的字幕给出「(SUBRIP)」这类只有编码名的显示标题；有轨道名/文件名时优先用名称，否则改成常见写法（SRT）。
        if (track.Kind == TrackKind.Subtitle && SubtitleFormatName(title.Trim('(', ')', '[', ']', ' ')) is { } format)
        {
            if (explicitName is not null)
            {
                title = explicitName;
                if (!explicitName.Contains(format, StringComparison.OrdinalIgnoreCase))
                {
                    details.Add(format);
                }
            }
            else
            {
                title = format;
            }
        }

        if (track.Kind == TrackKind.Audio)
        {
            if (track.SampleRate is > 0 and var rate)
            {
                var khz = rate / 1000.0;
                details.Add(khz == Math.Round(khz) ? $"{(int)khz} kHz" : string.Create(CultureInfo.InvariantCulture, $"{khz:F1} kHz"));
            }
            if (track.BitRate is > 0 and var bitRate)
            {
                details.Add(bitRate >= 1_000_000
                    ? string.Create(CultureInfo.InvariantCulture, $"{bitRate / 1_000_000.0:F1} Mbps")
                    : $"{bitRate / 1000} kbps");
            }
        }

        var flags = new List<TrackFlag>();
        if (track.IsDefault) flags.Add(TrackFlag.Default);
        if (track.IsForced) flags.Add(TrackFlag.Forced);
        if (track.IsExternal) flags.Add(TrackFlag.External);

        string[] hints = [.. new[] { track.Title, track.DisplayTitle, fileName }.OfType<string>()];
        var languageName = LanguageName(track.Language, track.Kind, hints);
        var resolvedTitle = title.Length == 0 ? fallback : title;
        var extraTrackTitle = explicitName is not null
            && !resolvedTitle.Contains(explicitName, StringComparison.OrdinalIgnoreCase)
            && !IsRedundantLanguageTitle(explicitName, languageName)
            ? explicitName
            : null;
        return new TrackLabel(resolvedTitle, languageName, details, flags, extraTrackTitle);
    }

    /// <summary>提取外挂流路径的文件名（不含目录和扩展名）。</summary>
    public static string? ExternalFileName(string? path, bool isExternal)
    {
        if (!isExternal || NonEmptyTrimmed(path) is not { } raw) return null;
        var queryIndex = raw.IndexOfAny(['?', '#']);
        var cleaned = queryIndex >= 0 ? raw[..queryIndex] : raw;
        var slashIndex = cleaned.LastIndexOfAny(['/', '\\']);
        var lastName = (slashIndex >= 0 ? cleaned[(slashIndex + 1)..] : cleaned).Trim();
        if (lastName.Length == 0) return null;
        var dotIndex = lastName.LastIndexOf('.');
        var stem = dotIndex > 0 ? lastName[..dotIndex].Trim() : lastName;
        return stem.Length == 0 ? lastName : stem;
    }

    /// <summary>判断路径是否带有常见字幕扩展名。</summary>
    public static bool HasSubtitleExtension(string? path)
    {
        if (NonEmptyTrimmed(path) is not { } raw) return false;
        var queryIndex = raw.IndexOfAny(['?', '#']);
        var cleaned = queryIndex >= 0 ? raw[..queryIndex] : raw;
        var dotIndex = cleaned.LastIndexOf('.');
        if (dotIndex < 0 || dotIndex == cleaned.Length - 1) return false;
        return SubtitleExtensions.Contains(cleaned[(dotIndex + 1)..].ToLowerInvariant());
    }

    /// <summary>判断标题是否只是与 <paramref name="languageName"/> 重复的纯语言名称（如「Chinese Simplified」与「简体中文」）。</summary>
    public static bool IsRedundantLanguageTitle(string title, string? languageName)
    {
        if (languageName is null) return false;
        var normalized = title.Trim().ToLowerInvariant();
        if (normalized.Length == 0) return false;
        if (string.Equals(normalized, languageName, StringComparison.OrdinalIgnoreCase)) return true;
        return RedundantLanguageAliases.Contains(normalized);
    }

    private static string? NonEmptyTrimmed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    private static readonly HashSet<string> SubtitleExtensions =
        ["srt", "ass", "ssa", "vtt", "sup", "sub", "idx", "smi", "lrc", "ttml"];

    private static readonly HashSet<string> RedundantLanguageAliases =
    [
        "chinese", "chinese simplified", "chinese traditional", "simplified chinese", "traditional chinese",
        "mandarin", "cantonese", "english", "japanese", "korean", "french", "german", "spanish",
        "italian", "portuguese", "russian", "thai", "vietnamese", "indonesian", "malay", "arabic",
        "hindi", "dutch", "polish", "turkish", "swedish", "danish", "norwegian", "finnish",
        "ukrainian", "hebrew", "greek", "czech", "hungarian", "und", "unknown", "undefined"
    ];

    /// <summary>
    /// 中文语言名。中文音轨区分「国语 / 粤语」，中文字幕区分「简体 / 繁体」，依据语言代码与轨道标题中的关键词。
    /// </summary>
    /// <param name="hints">轨道标题等辅助文本，用于没有语言代码或需要细分中文的情况。</param>
    /// <returns>代码为空、<c>und</c> 或不在常见语言表内时为 null（不把代码原样当成名称）。</returns>
    public static string? LanguageName(string? code, TrackKind kind, params string[] hints)
    {
        var normalizedCode = code?.Trim().ToLowerInvariant() ?? "";
        var hintText = string.Join(' ', hints).ToLowerInvariant();

        if (IsChinese(normalizedCode, hintText)) return ChineseName(normalizedCode, hintText, kind);
        if (normalizedCode is "" or "und" or "unknown") return null;
        return LanguageNames.GetValueOrDefault(BaseCode(normalizedCode));
    }

    private static string BaseCode(string code) => code.Split('-', '_')[0];

    // 中文

    private static readonly HashSet<string> ChineseCodes = ["zh", "chi", "zho", "chs", "cht", "cmn", "yue", "cn", "hk", "tw"];

    private static bool IsChinese(string code, string hints)
    {
        if (ChineseCodes.Contains(BaseCode(code))) return true;
        // 部分外挂字幕没有语言代码，只能靠标题判断。
        if (code is not ("" or "und")) return false;
        return ContainsAny(hints, "chinese", "中文", "简", "繁", "国语", "粤语", "chs", "cht");
    }

    private static string ChineseName(string code, string hints, TrackKind kind)
    {
        if (kind == TrackKind.Audio)
        {
            return code.StartsWith("yue", StringComparison.Ordinal) || ContainsAny(hints, "cantonese", "粤语", "粵語", "粤配")
                ? "粤语"
                : "国语";
        }
        var traditional = code.StartsWith("cht", StringComparison.Ordinal) || ContainsAny(code, "hant", "-tw", "-hk", "-mo")
            || ContainsAny(hints, "traditional", "繁", "cht", "big5", "zh-hant", "zh-tw", "zh-hk");
        var simplified = code.StartsWith("chs", StringComparison.Ordinal) || ContainsAny(code, "hans", "-cn", "-sg")
            || ContainsAny(hints, "simplified", "简", "chs", "zh-hans", "zh-cn");
        // 同时出现时以代码为准；代码无法区分则视为简繁双语。
        if (simplified && !traditional) return "简体中文";
        if (traditional && !simplified) return "繁体中文";
        if (simplified && traditional)
        {
            if (code.StartsWith("chs", StringComparison.Ordinal) || code.Contains("hans", StringComparison.Ordinal)) return "简体中文";
            if (code.StartsWith("cht", StringComparison.Ordinal) || code.Contains("hant", StringComparison.Ordinal)) return "繁体中文";
            return "简繁中文";
        }
        return "中文";
    }

    private static bool ContainsAny(string text, params string[] keywords) =>
        keywords.Any(keyword => text.Contains(keyword, StringComparison.Ordinal));

    /// <summary>常见语言代码（ISO 639-1 与 639-2 的 B / T 代码）。表外语言不显示名称。</summary>
    private static readonly Dictionary<string, string> LanguageNames = new()
    {
        ["ja"] = "日语", ["jpn"] = "日语",
        ["en"] = "英语", ["eng"] = "英语",
        ["ko"] = "韩语", ["kor"] = "韩语",
        ["fr"] = "法语", ["fre"] = "法语", ["fra"] = "法语",
        ["de"] = "德语", ["ger"] = "德语", ["deu"] = "德语",
        ["es"] = "西班牙语", ["spa"] = "西班牙语",
        ["it"] = "意大利语", ["ita"] = "意大利语",
        ["pt"] = "葡萄牙语", ["por"] = "葡萄牙语",
        ["ru"] = "俄语", ["rus"] = "俄语",
        ["th"] = "泰语", ["tha"] = "泰语",
        ["vi"] = "越南语", ["vie"] = "越南语",
        ["id"] = "印尼语", ["ind"] = "印尼语",
        ["ms"] = "马来语", ["may"] = "马来语", ["msa"] = "马来语",
        ["ar"] = "阿拉伯语", ["ara"] = "阿拉伯语",
        ["hi"] = "印地语", ["hin"] = "印地语",
        ["nl"] = "荷兰语", ["dut"] = "荷兰语", ["nld"] = "荷兰语",
        ["pl"] = "波兰语", ["pol"] = "波兰语",
        ["tr"] = "土耳其语", ["tur"] = "土耳其语",
        ["sv"] = "瑞典语", ["swe"] = "瑞典语",
        ["da"] = "丹麦语", ["dan"] = "丹麦语",
        ["no"] = "挪威语", ["nor"] = "挪威语", ["nob"] = "挪威语",
        ["fi"] = "芬兰语", ["fin"] = "芬兰语",
        ["uk"] = "乌克兰语", ["ukr"] = "乌克兰语",
        ["he"] = "希伯来语", ["heb"] = "希伯来语",
        ["el"] = "希腊语", ["gre"] = "希腊语", ["ell"] = "希腊语",
        ["cs"] = "捷克语", ["cze"] = "捷克语", ["ces"] = "捷克语",
        ["hu"] = "匈牙利语", ["hun"] = "匈牙利语"
    };

    // 标题清理

    /// <summary>Jellyfin / Emby 的 DisplayTitle 会把默认 / 强制 / 外挂拼在末尾，与标记徽章重复，这里去掉。</summary>
    private static readonly string[] FlagSuffixes = ["default", "forced", "external", "默认", "强制", "外部", "外挂"];

    /// <summary>字幕编码名 → 常见写法；不是已知编码名时返回 null。</summary>
    internal static string? SubtitleFormatName(string codec) => codec.ToLowerInvariant() switch
    {
        "subrip" or "srt" => "SRT",
        "ass" => "ASS",
        "ssa" => "SSA",
        "webvtt" or "vtt" => "WebVTT",
        "pgssub" or "hdmv_pgs_subtitle" or "pgs" => "PGS",
        "dvdsub" or "dvd_subtitle" or "vobsub" => "VobSub",
        "mov_text" or "tx3g" => "MP4 文本",
        "ttml" => "TTML",
        _ => null
    };

    internal static string StripFlagSuffixes(string title)
    {
        var result = title.Trim();
        // 标记可以连续出现多个（「- Forced - External」），循环到不再变化为止。
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var suffix in FlagSuffixes)
            {
                foreach (var pattern in (string[])[$" - {suffix}", $" ({suffix})", $"({suffix})", $" [{suffix}]"])
                {
                    if (!result.EndsWith(pattern, StringComparison.OrdinalIgnoreCase)) continue;
                    result = result[..^pattern.Length].Trim();
                    changed = true;
                }
            }
        }
        return StripFlagWordsInParentheses(result);
    }

    [GeneratedRegex(@"\(([^()]*)\)")]
    private static partial Regex ParenthesizedGroup();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex RepeatedWhitespace();

    /// <summary>
    /// 处理标记夹在括号中间的写法，例如 Emby 中文界面的「Chinese Simplified (默认 ASS)」→「Chinese Simplified (ASS)」；
    /// 括号内只剩标记时整组去掉。
    /// </summary>
    internal static string StripFlagWordsInParentheses(string title)
    {
        var result = ParenthesizedGroup().Replace(title, match =>
        {
            var words = match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var kept = words.Where(word => !FlagSuffixes.Contains(word.ToLowerInvariant())).ToArray();
            if (kept.Length == words.Length) return match.Value;
            return kept.Length == 0 ? "" : $"({string.Join(' ', kept)})";
        });
        return RepeatedWhitespace().Replace(result, " ").Trim();
    }
}
