namespace Vela.DiscordProbe;

/// <summary>已校验、可交给 Social SDK 的公开活动数据；不代表服务器已接受发布。</summary>
public sealed record DiscordPresence
{
    /// <summary>Discord 活动类型数值，2 为 Listening，3 为 Watching。</summary>
    public required int ActivityType { get; init; }
    /// <summary>影片标题及年份，或剧名；不包含账号和服务器标识。</summary>
    public required string Details { get; init; }
    /// <summary>剧集季集文本；其他媒体或少于两个字符时为空，与源 bridge 一致。</summary>
    public string? State { get; init; }
    /// <summary>公开图片 HTTPS 地址；没有批准图片时为空。</summary>
    public Uri? LargeImage { get; init; }
    /// <summary>图片提示文字，使用当前媒体标题。</summary>
    public required string LargeText { get; init; }
    /// <summary>由时钟减去位置计算的 Unix 毫秒，供 Social SDK ActivityTimestamps 使用。</summary>
    public required ulong StartTimestampMilliseconds { get; init; }
}
