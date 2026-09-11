namespace Vela.DiscordProbe;

/// <summary>单次媒体会话的存在状态输入；不包含服务器、账号、媒体地址或凭据。</summary>
public sealed record DiscordPlayback
{
    /// <summary>待公开显示的影片/歌曲/频道标题，播放中必须非空。</summary>
    public required string Title { get; init; }
    /// <summary>剧集所属剧名；缺失时显示单集标题，与源项目规则一致。</summary>
    public string? SeriesName { get; init; }
    /// <summary>上层已格式化的季集标签，例如 S1:E2 - Title；只用于剧集。</summary>
    public string? SeasonEpisodeLabel { get; init; }
    /// <summary>可选发行年份；非剧集标题尾部显示，允许 1–9999。</summary>
    public int? Year { get; init; }
    /// <summary>对应源项目的四类媒体；音乐映射 Listening，其余映射 Watching。</summary>
    public DiscordMediaKind Kind { get; init; }
    /// <summary>真实播放器是否正在播放；暂停、停止、缓冲由上层使用实际状态表达。</summary>
    public bool IsPlaying { get; init; }
    /// <summary>当前播放位置，单位毫秒，必须非负，用于恢复播放时计算起始时间。</summary>
    public long PositionMilliseconds { get; init; }
    /// <summary>公开图片地址，仅接受显式批准的 HTTPS origin；不接受媒体服务器鉴权图片。</summary>
    public Uri? PublicImage { get; init; }
}

/// <summary>与源 NowPlayingInfo.MediaType 一致的媒体分类。</summary>
public enum DiscordMediaKind
{
    /// <summary>电影，公开标题可包含年份。</summary>
    Movie,
    /// <summary>剧集，公开剧名和季集标签。</summary>
    Episode,
    /// <summary>音乐，使用 Listening 活动类型。</summary>
    Music,
    /// <summary>直播电视，使用 Watching 活动类型。</summary>
    LiveTv
}
