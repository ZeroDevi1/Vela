namespace Vela.Domain;

/// <summary>与 Android TranscodeProfiles 对应的下载档位；码率单位 bit/s，高度单位像素，均为空表示原文件。</summary>
public sealed record DownloadQualityProfile(int? Bitrate, int? Height)
{
    public string Label => Bitrate is { } bitrate ? $"{bitrate / 1_000_000d:0.#} Mbps" : "原文件（全部轨道）";

    public static IReadOnlyList<DownloadQualityProfile> Available(MediaVersion source)
    {
        var height = source.Streams.FirstOrDefault(x => x.Type == "Video")?.Height;
        var profiles = new List<DownloadQualityProfile> { new(null, null) };
        foreach (var (resolution, rates) in new (int, double[])[]
        {
            (2160, [200, 160, 140, 120, 100, 80, 60, 40]),
            (1080, [60, 50, 40, 30, 25, 15, 12, 10, 8, 6, 5, 4]),
            (720, [4, 3, 2, 1.5, 1]), (480, [3, 2, 1]), (360, [1])
        })
        {
            if (height is > 0 && resolution > height) continue;
            foreach (var rate in rates)
            {
                var bitrate = (int)(rate * 1_000_000);
                if (source.BitRate is > 0 && bitrate > source.BitRate) continue;
                profiles.Add(new(bitrate, resolution));
            }
        }
        return profiles.AsReadOnly();
    }

    /// <summary>展示估算量，不替代 HTTP 实际大小；与 Android 一致加入 192 kbps 音频预算并以已知原文件大小封顶。</summary>
    public long? EstimateBytes(MediaVersion source, long? runtimeTicks)
    {
        if (Bitrate is null) return source.Size;
        var runtime = source.RunTimeTicks ?? runtimeTicks;
        if (runtime is null or <= 0) return null;
        var video = source.BitRate is > 0 ? Math.Min(Bitrate.Value, source.BitRate.Value) : Bitrate.Value;
        var estimate = (decimal)runtime.Value / 10_000_000 * (video + 192_000) / 8;
        if (source.Size is > 0) estimate = Math.Min(estimate, source.Size.Value);
        return estimate <= long.MaxValue ? (long)estimate : null;
    }
}
