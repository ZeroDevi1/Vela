namespace Vela.Domain;

/// <summary>固定版本的下载选择；原质量保留全部轨道，音轨选择仅作用于转换版本。</summary>
public sealed record MediaDownloadSelection(string ItemId, string MediaSourceId, int? VideoBitrate = null, int? MaxHeight = null, int? AudioStreamIndex = null)
{
    public bool IsOriginal => VideoBitrate is null && MaxHeight is null;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ItemId) || string.IsNullOrWhiteSpace(MediaSourceId) ||
            VideoBitrate is <= 0 or > int.MaxValue - 192_000 || MaxHeight is <= 0 || (VideoBitrate is null) != (MaxHeight is null) || AudioStreamIndex is < 0)
            throw new ArgumentException("下载版本、码率、高度或音轨选择无效。");
        if (IsOriginal && AudioStreamIndex is not null) throw new ArgumentException("原文件下载保留全部轨道，不能指定单个音轨。");
    }
}

/// <summary>无路径/凭据的下载版本；估算大小独立于实际 HTTP 总大小。</summary>
public sealed record MediaDownloadVersion(MediaVersion Version, bool RequiresOpening, bool IsInfinite, bool IsLocalFile);

/// <summary>固定用户的下载选项；权限缺失保持 null，只有明确 true 才能开始下载。</summary>
public sealed record MediaDownloadOptions(MediaItem Item, bool? CanDownload, IReadOnlyList<MediaDownloadVersion> Versions);
