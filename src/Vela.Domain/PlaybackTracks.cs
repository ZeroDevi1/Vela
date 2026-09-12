using System.Text.RegularExpressions;

namespace Vela.Domain;

/// <summary>服务器原始音频/字幕轨道；Index 仅在当前媒体源内有效，与 MPV ID 分开。</summary>
public sealed record PlaybackTrack(int Index, string Type, string Name, string? Language, string? Title,
    string? Codec, int? Channels, bool Forced, bool External)
{
    /// <summary>服务器交付方式，例如 Embed、External、Encode；用于区分已烧录字幕。</summary>
    public string? DeliveryMethod { get; init; }
    public TrackFingerprint Fingerprint => new(NormalizeLanguage(Language), Normalize(Title),
        Normalize(Codec).Replace("_", "").Replace("-", ""), Type == "Audio" ? Channels : null, Type == "Subtitle" && Forced);

    private static string Normalize(string? value) => Regex.Replace(value?.Trim().ToLowerInvariant() ?? "", @"\s+", " ");
    private static string NormalizeLanguage(string? value) => Normalize(value) switch
    {
        "und" or "unknown" => "", "zh" or "chi" or "zho" => "zh", "en" or "eng" => "en",
        "ja" or "jpn" => "ja", "ko" or "kor" => "ko", "fr" or "fre" or "fra" => "fr",
        "de" or "ger" or "deu" => "de", var language => language
    };
}

/// <summary>跨集匹配的语义特征，不保存轨道索引或地址。</summary>
public sealed record TrackFingerprint(string Language, string Title, string Codec, int? Channels, bool Forced);

/// <summary>固定版本的明确轨道请求；null 使用服务端选择，字幕 -1 明确关闭，音频必须非负。</summary>
public sealed record PlaybackTrackSelection(string MediaSourceId, int? AudioIndex = null, int? SubtitleIndex = null);

/// <summary>一次明确选择的原始索引及特征；字幕 -1 不包含特征。</summary>
public sealed record RememberedTrack(int Index, TrackFingerprint? Fingerprint);

public static class PlaybackTrackMatching
{
    /// <summary>同文件优先校验原索引和完整特征；跨集按特征评分，仅唯一最高匹配生效，歧义保持未知。</summary>
    public static int? Match(IReadOnlyList<PlaybackTrack> tracks, string type, RememberedTrack? remembered, bool sameSource)
    {
        if (remembered is null) return null;
        if (remembered.Index == -1) return type == "Subtitle" ? -1 : null;
        if (remembered.Fingerprint is not { } expected) return null;
        var candidates = tracks.Where(track => track.Type == type).ToArray();
        if (sameSource)
        {
            var exact = candidates.Where(track => track.Index == remembered.Index && track.Fingerprint == expected).ToArray();
            if (exact.Length == 1) return exact[0].Index;
        }
        var scored = candidates.Select(track => (track.Index, Score: Score(track.Fingerprint, expected))).Where(entry => entry.Score > 0).ToArray();
        if (scored.Length == 0) return null;
        var maximum = scored.Max(value => value.Score);
        var best = scored.Where(entry => entry.Score == maximum).ToArray();
        return best.Length == 1 ? best[0].Index : null;
    }

    private static int Score(TrackFingerprint actual, TrackFingerprint expected)
    {
        var title = expected.Title.Length > 0 && actual.Title == expected.Title;
        var language = expected.Language.Length > 0 && actual.Language == expected.Language;
        if (!title && !language) return 0;
        return (title ? 100 : 0) + (language ? 20 : 0) + (actual.Forced == expected.Forced ? 8 : 0) +
            (expected.Codec.Length > 0 && actual.Codec == expected.Codec ? 4 : 0) +
            (expected.Channels.HasValue && actual.Channels == expected.Channels ? 2 : 0);
    }
}
