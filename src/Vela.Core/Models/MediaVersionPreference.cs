namespace Vela.Core;

/// <summary>「视频首选版本」：同一条目有多个版本（例如 4K 与 1080p）且未手动选择时使用哪一个。</summary>
public enum MediaVersionPreference
{
    /// <summary>服务器返回的第一个版本（服务器按其规则排序）。</summary>
    ServerDefault,
    /// <summary>分辨率最高，其次码率最高。</summary>
    HighestQuality,
    /// <summary>码率最高，其次分辨率最高。</summary>
    HighestBitrate,
    /// <summary>动态范围最好（杜比视界 &gt; HDR10+ &gt; HDR10 / HLG &gt; SDR），其次分辨率、码率。</summary>
    BestDynamicRange,
    /// <summary>不超过目标分辨率中最清晰的版本；都超过时取最小的一个。</summary>
    Uhd4K,
    FullHD1080,
    HD720
}

public static class MediaVersionPreferenceExtensions
{
    /// <summary>存储值，与 macOS 版的原始值一致（<c>highestQuality</c> 即「最佳分辨率」）。</summary>
    public static string StorageValue(this MediaVersionPreference preference) => preference switch
    {
        MediaVersionPreference.ServerDefault => "serverDefault",
        MediaVersionPreference.HighestQuality => "highestQuality",
        MediaVersionPreference.HighestBitrate => "highestBitrate",
        MediaVersionPreference.BestDynamicRange => "bestDynamicRange",
        MediaVersionPreference.Uhd4K => "uhd4K",
        MediaVersionPreference.FullHD1080 => "fullHD1080",
        MediaVersionPreference.HD720 => "hd720",
        _ => throw new ArgumentOutOfRangeException(nameof(preference))
    };

    public static string Title(this MediaVersionPreference preference) => preference switch
    {
        MediaVersionPreference.ServerDefault => "默认",
        MediaVersionPreference.HighestQuality => "最佳分辨率",
        MediaVersionPreference.HighestBitrate => "最佳码率",
        MediaVersionPreference.BestDynamicRange => "最佳动态范围",
        MediaVersionPreference.Uhd4K => "4K",
        MediaVersionPreference.FullHD1080 => "1080P",
        MediaVersionPreference.HD720 => "720P",
        _ => throw new ArgumentOutOfRangeException(nameof(preference))
    };

    /// <summary>目标分辨率档位的画面宽度（像素）；非分辨率档位为 null。</summary>
    public static int? TargetWidth(this MediaVersionPreference preference) => preference switch
    {
        MediaVersionPreference.Uhd4K => 3840,
        MediaVersionPreference.FullHD1080 => 1920,
        MediaVersionPreference.HD720 => 1280,
        _ => null
    };

    /// <summary>读取存储值；未知值为 null。兼容已移除的「最低码率」（<c>lowestBitrate</c> → 720P）。</summary>
    public static MediaVersionPreference? Stored(string? raw)
    {
        if (raw is null) return null;
        if (raw == "lowestBitrate") return MediaVersionPreference.HD720;
        foreach (var value in Enum.GetValues<MediaVersionPreference>())
        {
            if (value.StorageValue() == raw) return value;
        }
        return null;
    }
}
