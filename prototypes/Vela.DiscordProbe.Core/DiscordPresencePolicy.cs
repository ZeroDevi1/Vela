namespace Vela.DiscordProbe;

/// <summary>Discord 发布前的媒体语义和公开信息边界；本类不连接网络或调用 SDK。</summary>
public static class DiscordPresencePolicy
{
    /// <summary>将源播放器语义映射为 Social SDK 活动，暂停/禁用/未授权时要求清除存在状态。</summary>
    /// <param name="playback">当前播放快照，null 表示没有媒体会话。</param>
    /// <param name="enabled">用户是否明确启用 Discord 播放状态。</param>
    /// <param name="authorized">当前 Discord 会话是否具有有效授权；不以 DLL 加载成功代替。</param>
    /// <param name="now">当前 UTC 时刻，测试与生产均由调用方明确提供。</param>
    /// <param name="approvedImageOrigins">允许公开图片的精确 HTTPS 根 origin；不得加入携凭据的媒体源。</param>
    /// <returns>非空为待发布活动；null 表示调用方应清除旧状态。非法输入抛异常，不发布部分数据。</returns>
    public static DiscordPresence? Create(DiscordPlayback? playback, bool enabled, bool authorized,
        DateTimeOffset now, IReadOnlySet<Uri> approvedImageOrigins)
    {
        // 用户开关和连接授权优先于媒体字段；退出播放时必须清除而非保留上一部影片。
        if (!enabled || !authorized || playback is null || !playback.IsPlaying) return null;
        if (string.IsNullOrWhiteSpace(playback.Title)) return null;
        if (!Enum.IsDefined(playback.Kind)) throw new ArgumentOutOfRangeException(nameof(playback), "未知 Discord 媒体分类。");
        if (playback.Year is < 1 or > 9999) throw new ArgumentOutOfRangeException(nameof(playback), "发行年份超出范围。");
        var currentMilliseconds = now.ToUnixTimeMilliseconds();
        if (playback.PositionMilliseconds < 0 || playback.PositionMilliseconds > currentMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(playback), "播放位置不能产生无效的 Unix 起始时间。");
        ValidateText(playback.Title);
        var details = playback.Kind == DiscordMediaKind.Episode
            ? playback.SeriesName ?? playback.Title
            : playback.Year is { } year ? FormattableString.Invariant($"{playback.Title} ({year})") : playback.Title;
        ValidateText(details);
        var state = playback.Kind == DiscordMediaKind.Episode && playback.SeasonEpisodeLabel?.Length >= 2
            ? playback.SeasonEpisodeLabel : null;
        if (state is not null) ValidateText(state);

        // 图片链接会交给 Discord 访问，禁止把媒体服务器 Token/私有地址从此边界带出去。
        if (playback.PublicImage is { } image)
        {
            if (!image.IsAbsoluteUri || image.Scheme != "https" || image.UserInfo.Length != 0
                || image.Query.Length != 0 || image.Fragment.Length != 0 || image.IsLoopback
                || !approvedImageOrigins.Contains(new Uri(image.GetLeftPart(UriPartial.Authority) + "/")))
                throw new ArgumentException("存在状态图片必须属于已批准的无凭据 HTTPS 公开来源。", nameof(playback));
        }
        return new DiscordPresence
        {
            ActivityType = playback.Kind == DiscordMediaKind.Music ? 2 : 3,
            Details = details, State = state, LargeImage = playback.PublicImage, LargeText = playback.Title,
            StartTimestampMilliseconds = checked((ulong)(currentMilliseconds - playback.PositionMilliseconds))
        };
    }

    /// <summary>检查公开文本是否含控制字符或空白，避免把非展示数据传给 SDK。</summary>
    /// <param name="text">影片、剧名或季集文本；不得为空或包含控制字符。</param>
    private static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
            throw new ArgumentException("Discord 展示文本为空或包含控制字符。", nameof(text));
    }
}
