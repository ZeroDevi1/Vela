using Vela.Core;

namespace Vela.Data;

/// <summary>详情页预先选择的版本 / 音轨 / 字幕与起播方式；各项为 null 表示使用服务器默认。</summary>
public sealed record PlaybackOptions
{
    public string? MediaSourceId { get; init; }
    public int? AudioStreamIndex { get; init; }
    /// <summary>-1 表示关闭字幕。</summary>
    public int? SubtitleStreamIndex { get; init; }
    /// <summary>忽略续播位置，从头播放。</summary>
    public bool StartFromBeginning { get; init; }
    /// <summary>多段文件（CD1 / CD2 …）全部段的条目 id（按顺序）；从任意一段起播时，播放器据此衔接上一段 / 下一段。</summary>
    public IReadOnlyList<string>? PartIds { get; init; }
    /// <summary>
    /// <see cref="PartIds"/> 第一段（主条目）要播放的版本（媒体源 id）。多版本条目的分段只属于其中一个版本，
    /// 播放中从其他段回到第一段时继续用它；null 表示按「视频首选版本」选择。
    /// </summary>
    public string? PartsSourceId { get; init; }
    /// <summary>指定起播位置（秒），例如从详情页章节卡进入；优先于续播位置与 <see cref="StartFromBeginning"/>。</summary>
    public double? StartPosition { get; init; }
}

/// <summary>一次播放请求：服务器上的条目，或直接播放的地址（调试 / 外部链接）。两者恰有一个非 null。</summary>
public sealed record PlaybackRequest
{
    public string? ServerId { get; private init; }
    public string? ItemId { get; private init; }
    public Uri? Url { get; private init; }
    public required string Title { get; init; }
    public PlaybackOptions Options { get; init; } = new();

    /// <summary>同一条目（或同一地址）的请求 id 相同，用于判断是否为正在播放的内容。</summary>
    public string Id => Url?.AbsoluteUri ?? $"{ServerId}/{ItemId}";

    public static PlaybackRequest ForItem(MediaItem item, PlaybackOptions? options = null) =>
        new() { ServerId = item.ServerId, ItemId = item.Id, Title = item.Name, Options = options ?? new() };

    public static PlaybackRequest ForUrl(Uri url, string? title = null) =>
        new() { Url = url, Title = title ?? url.Segments.LastOrDefault() ?? url.Host };
}
