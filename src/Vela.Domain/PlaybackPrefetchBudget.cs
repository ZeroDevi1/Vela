namespace Vela.Domain;

/// <summary>Android 下一集预取预算；只计算限制，不发起请求，也不代表缓存已被播放消费。</summary>
public static class PlaybackPrefetchBudget
{
    /// <summary>优先所选流码率，其次源码率，否则使用源默认 8 Mbps；最低 2 Mbps。
    /// 预取时长最多 45 秒、容量最多播放缓存的三分之一，最低 8 MiB。
    /// 容量参数单位 MiB，时间单位秒，码率单位 bit/s，返回字节。</summary>
    public static long Calculate(int cacheMebibytes, int cacheSeconds, int? sourceBitrate, int? streamingBitrate)
    {
        if (cacheMebibytes is < 50 or > 500) throw new ArgumentOutOfRangeException(nameof(cacheMebibytes));
        if (cacheSeconds is < 30 or > 900) throw new ArgumentOutOfRangeException(nameof(cacheSeconds));
        var bitrate = Math.Max(2_000_000L, streamingBitrate is > 0 ? streamingBitrate.Value : sourceBitrate is > 0 ? sourceBitrate.Value : 8_000_000);
        var desired = bitrate * Math.Min(cacheSeconds, 45) / 8;
        var capacity = cacheMebibytes * 1024L * 1024L / 3;
        return Math.Max(8L * 1024 * 1024, Math.Min(desired, capacity));
    }
}
