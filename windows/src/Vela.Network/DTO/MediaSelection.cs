using Vela.Core;

namespace Vela.Network;

/// <summary>播放前的轨道 / 版本挑选规则（纯逻辑，便于单测）。</summary>
public static class MediaSelection
{
    /// <summary>语言代码归一：服务器可能给出 ISO 639-2 的 B / T 两种写法或 639-1 两字母码。空值为 null。</summary>
    public static string? NormalizedLanguage(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        var lower = code.ToLowerInvariant();
        return lower switch
        {
            "zho" or "chi" or "zh" or "chs" or "cht" or "cmn" or "zh-cn" or "zh-tw" or "zh-hans" or "zh-hant" => "chi",
            "yue" or "zh-hk" => "yue",
            "en" or "eng" => "eng",
            "ja" or "jpn" => "jpn",
            "ko" or "kor" => "kor",
            "fr" or "fre" or "fra" => "fre",
            "de" or "ger" or "deu" => "ger",
            "es" or "spa" => "spa",
            "ru" or "rus" => "rus",
            _ => lower
        };
    }

    /// <summary>第一条语言匹配的轨道；<paramref name="language"/> 为空时返回 null（交给服务器默认）。</summary>
    public static MediaStreamInfo? FirstStream(string? language, IEnumerable<MediaStreamInfo> streams)
    {
        if (NormalizedLanguage(language) is not { } target) return null;
        return streams.FirstOrDefault(stream => NormalizedLanguage(stream.Language) == target);
    }

    /// <summary>多版本条目未指定版本时按「视频首选版本」挑选：画质按分辨率（像素数）再按码率比较。并列时取靠前的版本。</summary>
    /// <returns>列表为空时为 null。</returns>
    public static MediaSourceInfo? PreferredSource(IReadOnlyList<MediaSourceInfo> sources, MediaVersionPreference preference)
    {
        if (sources.Count <= 1) return sources.FirstOrDefault();
        static long Pixels(MediaSourceInfo source) => (long)(source.VideoStream?.Width ?? 0) * (source.VideoStream?.Height ?? 0);
        static long Bitrate(MediaSourceInfo source) => source.Bitrate ?? 0;
        static (long, long) Quality(MediaSourceInfo source) => (Pixels(source), Bitrate(source));

        switch (preference)
        {
            case MediaVersionPreference.ServerDefault:
                return sources[0];
            case MediaVersionPreference.HighestQuality:
                return sources.MaxBy(Quality);
            case MediaVersionPreference.HighestBitrate:
                return sources.MaxBy(source => (Bitrate(source), Pixels(source)));
            case MediaVersionPreference.BestDynamicRange:
                return sources.MaxBy(source => ((long)RangeRank(source.VideoStream?.VideoRangeType), Pixels(source), Bitrate(source)));
            default:
                // 宽度留 10% 余量：2.39:1 电影的 1080p 版本宽 1920，部分编码为 1998 / 2048。
                var limit = (preference.TargetWidth() ?? 0) * 1.1;
                var fitting = sources.Where(source => (source.VideoStream?.Width ?? 0) <= limit).ToList();
                return fitting.Count > 0 ? fitting.MaxBy(Quality) : sources.MinBy(Quality);
        }
    }

    /// <summary>服务器 <c>VideoRangeType</c> 的优先级：杜比视界 &gt; HDR10+ &gt; HDR10 / HLG &gt; SDR / 未知。</summary>
    internal static int RangeRank(string? range)
    {
        if (range is null) return 0;
        if (range.StartsWith("DOVI", StringComparison.Ordinal)) return 3;
        if (range == "HDR10Plus") return 2;
        return range is "HDR10" or "HLG" ? 1 : 0;
    }
}
