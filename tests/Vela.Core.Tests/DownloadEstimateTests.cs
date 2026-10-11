using Vela.Core;

namespace Vela.Core.Tests;

/// <summary>下载前的占用空间估算：原文件按大小，转码按码率 × 时长。</summary>
public class DownloadEstimateTests
{
    private const long Hour = 3600 * Ticks.PerSecond;

    [Fact]
    public void OriginalUsesFileSize()
    {
        Assert.Equal(5_000_000_000, DownloadEstimate.Bytes(DownloadQuality.Original, 5_000_000_000, 20_000_000, Hour));
        Assert.Null(DownloadEstimate.Bytes(DownloadQuality.Original, null, null, Hour));
    }

    [Fact]
    public void LimitedQualityEstimatesFromBitrateAndDuration()
    {
        // (4 Mbps + 192 kbps) × 3600 s / 8
        Assert.Equal(1_886_400_000, DownloadEstimate.Bytes(DownloadQuality.Medium, 9_000_000_000, 20_000_000, Hour));
        // 原码率低于上限：下载原文件。
        Assert.Equal(1_000_000_000, DownloadEstimate.Bytes(DownloadQuality.High, 1_000_000_000, 2_000_000, Hour));
        Assert.Null(DownloadEstimate.Bytes(DownloadQuality.Low, null, null, null));
    }
}

public class DownloadTests
{
    [Fact]
    public void IdsAndBitrates()
    {
        var record = DownloadRecord.Create("s", "i", "T", null, null, DownloadQuality.Medium, isHLS: true);
        Assert.Equal("s/i/medium", record.Id);
        Assert.Equal(DownloadState.Queued, record.State);
        Assert.Null(DownloadQuality.Original.MaxBitrate());
        Assert.Equal(1_500_000, DownloadQuality.Low.MaxBitrate());
    }
}
