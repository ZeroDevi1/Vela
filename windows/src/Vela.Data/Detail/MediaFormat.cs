using System.Globalization;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>外部链接：只根据 provider id 生成，没有对应 id 时不显示。</summary>
public sealed record ExternalLink(string Name, Uri Url)
{
    public static IReadOnlyList<ExternalLink> For(MediaItem item)
    {
        var ids = item.ProviderIds;
        var links = new List<ExternalLink>();
        void Add(string name, string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var parsed)) links.Add(new ExternalLink(name, parsed));
        }
        if (ids.TryGetValue("douban", out var douban)) Add("豆瓣", $"https://movie.douban.com/subject/{douban}/");
        if (ids.TryGetValue("imdb", out var imdb)) Add("IMDb", $"https://www.imdb.com/title/{imdb}/");
        if (ids.TryGetValue("tmdb", out var tmdb))
        {
            // 单集的 TMDB id 不是剧集 id，无法直接构造页面地址。
            if (item.Kind == MediaItemKind.Movie) Add("TMDB", $"https://www.themoviedb.org/movie/{tmdb}");
            else if (item.Kind == MediaItemKind.Series) Add("TMDB", $"https://www.themoviedb.org/tv/{tmdb}");
        }
        if (ids.TryGetValue("tvdb", out var tvdb))
        {
            var segment = item.Kind switch
            {
                MediaItemKind.Series => "series",
                MediaItemKind.Episode => "episode",
                MediaItemKind.Movie => "movie",
                _ => null
            };
            if (segment is not null) Add("TheTVDB", $"https://thetvdb.com/dereferrer/{segment}/{tvdb}");
        }
        if (ids.TryGetValue("bangumi", out var bangumi)) Add("Bangumi", $"https://bgm.tv/subject/{bangumi}");
        return links;
    }
}

/// <summary>单集分段：每段 30 集。长篇动画常有数百集，按区间定位。</summary>
public static class EpisodePaging
{
    public const int PageSize = 30;

    public static int Count(int total) => (total + PageSize - 1) / PageSize;

    /// <summary>第 <paramref name="index"/> 段在列表中的下标范围（左闭右开）。</summary>
    public static Range Range(int index, int total)
    {
        var start = Math.Min(index * PageSize, total);
        return start..Math.Min(start + PageSize, total);
    }

    /// <summary>默认显示的段：<paramref name="currentId"/>（当前集 / 下一集）所在的段，否则第一个含未看单集的段，都没有时为第一段。</summary>
    public static int InitialPage(IReadOnlyList<MediaItem> episodes, string? currentId)
    {
        var index = currentId is null ? -1 : episodes.ToList().FindIndex(episode => episode.Id == currentId);
        if (index < 0) index = episodes.ToList().FindIndex(episode => !episode.IsPlayed);
        return index < 0 ? 0 : index / PageSize;
    }

    /// <summary>段的标签：该段首尾集号，例如「1–30」；缺少集号时按序号。</summary>
    public static string Label(IReadOnlyList<MediaItem> episodes, int index)
    {
        var range = Range(index, episodes.Count);
        if (range.Start.Value >= range.End.Value) return "";
        var first = episodes[range.Start.Value].IndexNumber ?? range.Start.Value + 1;
        var last = episodes[range.End.Value - 1].IndexNumber ?? range.End.Value;
        return first == last ? first.ToString(CultureInfo.InvariantCulture) : $"{first}–{last}";
    }
}

/// <summary>详情页数值与文字格式。</summary>
public static class MediaFormat
{
    public static string? Bitrate(int? bitsPerSecond)
    {
        if (bitsPerSecond is not { } value || value <= 0) return null;
        return value >= 1_000_000 ? string.Create(CultureInfo.InvariantCulture, $"{value / 1_000_000.0:F1} Mbps") : $"{value / 1000} kbps";
    }

    /// <summary>文件大小，按 1000 进位（与资源管理器之外的常见写法一致）：「2.3 GB」「850 MB」。</summary>
    public static string? Size(long? bytes)
    {
        if (bytes is not { } value || value <= 0) return null;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = value;
        var unit = 0;
        while (size >= 1000 && unit < units.Length - 1)
        {
            size /= 1000;
            unit++;
        }
        return size.ToString(unit >= 3 ? "F1" : "F0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>「1 小时 46 分钟」「46 分钟」；不足 1 分钟按 1 分钟。</summary>
    public static string? Runtime(long? ticks)
    {
        if (ticks is not { } value || value <= 0) return null;
        var minutes = Math.Max(1, (int)Math.Round(Ticks.Seconds(value) / 60, MidpointRounding.AwayFromZero));
        return minutes >= 60 ? (minutes % 60 == 0 ? $"{minutes / 60} 小时" : $"{minutes / 60} 小时 {minutes % 60} 分钟") : $"{minutes} 分钟";
    }

    /// <summary>位置的时间码：「1:02:03」「2:03」。</summary>
    public static string Timecode(double seconds)
    {
        var total = (int)Math.Max(0, seconds);
        return total >= 3600 ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }

    public static string? Resolution(MediaStreamInfo? stream) => stream?.Height switch
    {
        null or <= 0 => null,
        >= 2000 => "4K",
        >= 1000 => "1080p",
        >= 700 => "720p",
        var height => $"{height}p"
    };

    /// <summary>
    /// 动态范围标签。Jellyfin 的 <c>VideoRangeType</c> 优先；Emby 不返回它，按 <c>ExtendedVideoType</c>、
    /// 传递函数、<c>VideoRange</c> 依次推断。SDR 或无法判断时为 null。
    /// </summary>
    public static string? DynamicRangeLabel(MediaStreamInfo video)
    {
        if (video.VideoRangeType is { } range)
        {
            if (range.StartsWith("DOVI", StringComparison.Ordinal)) return "Dolby Vision";
            switch (range)
            {
                case "HDR10Plus": return "HDR10+";
                case "HDR10": return "HDR10";
                case "HLG": return "HLG";
                case "SDR": return null;
            }
        }
        switch (video.ExtendedVideoType?.ToLowerInvariant())
        {
            case "dolbyvision": return "Dolby Vision";
            case "hdr10plus": return "HDR10+";
            case "hdr10": return "HDR10";
            case "hyperloggamma": return "HLG";
        }
        switch (video.ColorTransfer?.ToLowerInvariant())
        {
            case "smpte2084": return "HDR10";
            case "arib-std-b67": return "HLG";
        }
        return string.Equals(video.VideoRange, "HDR", StringComparison.OrdinalIgnoreCase) ? "HDR" : null;
    }

    /// <summary>资源卡标题：动态范围；SDR 时为「分辨率 编码」；都没有时为版本名。</summary>
    public static string SourceTitle(MediaSourceInfo source)
    {
        var video = source.VideoStream;
        if (video is not null && DynamicRangeLabel(video) is { } range) return range;
        var head = string.Join(' ', new[] { Resolution(video), video?.Codec?.ToUpperInvariant() }.OfType<string>());
        return head.Length > 0 ? head : source.Name ?? "默认版本";
    }

    /// <summary>媒体源摘要，例如「1080p H264 · 2.3 GB · 8.0 Mbps」。</summary>
    public static string SourceSummary(MediaSourceInfo source)
    {
        var video = source.VideoStream;
        var range = video is null ? null : DynamicRangeLabel(video);
        var head = string.Join(' ', new[] { Resolution(video), video?.Codec?.ToUpperInvariant(), range }.OfType<string>());
        return string.Join(" · ", new[] { head.Length > 0 ? head : null, Size(source.Size), Bitrate(source.Bitrate) }.OfType<string>());
    }

    /// <summary>头图下方的一行：「2026-10-04 · 剧情, 家庭 · 46 分钟 · 连载中」。</summary>
    public static string MetadataLine(ItemDetails details)
    {
        var item = details.Item;
        var parts = new List<string>();
        if (item.PremiereDate is { } date) parts.Add(date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else if (item.ProductionYear is { } year) parts.Add(year.ToString(CultureInfo.InvariantCulture));
        if (item.Kind != MediaItemKind.Episode && item.Genres.Count > 0) parts.Add(string.Join(", ", item.Genres.Take(4)));
        if (Runtime(item.RunTimeTicks) is { } runtime) parts.Add(runtime);
        if (item.Kind == MediaItemKind.Series && details.SeriesStatus is { } status) parts.Add(status == "Ended" ? "已完结" : "连载中");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 音轨 / 字幕菜单项的两行文字，尽量用中文表达。
    /// 主标题：中文语言名；语言未知时用封装内的轨道标题或外挂字幕文件名，音轨再退到「编码 + 声道」（如「FLAC 立体声」），字幕退到服务器标题。
    /// 副标题：非纯语言名的轨道标题/外挂字幕文件名（如「简日双语」「Director's Commentary」）、
    /// 编码与声道 / 字幕格式、采样率与码率、默认 / 强制 / 外挂标记；图形字幕注明由谁渲染（<paramref name="imageSubtitleNote"/>）。
    /// </summary>
    public static (string Primary, string Secondary) StreamTexts(MediaStreamInfo stream, string imageSubtitleNote = "图形字幕")
    {
        var label = stream.TrackLabel ?? new TrackLabel($"轨道 {stream.Index}", null, [], []);
        var isAudio = stream.Type == "Audio";
        var technical = isAudio
            ? string.Join(" ", ((string?[])[CodecName(stream.Codec), ChannelName(stream.Channels)]).OfType<string>())
            : CodecName(stream.Codec) ?? "";
        var fileName = TrackLabelFormatter.ExternalFileName(
            stream.Path,
            stream.IsExternal == true || (stream.Type == "Subtitle" && TrackLabelFormatter.HasSubtitleExtension(stream.Path)));
        var title = string.IsNullOrWhiteSpace(stream.Title) ? fileName : stream.Title.Trim();
        var primary = label.LanguageName ?? title ?? (isAudio && technical.Length > 0 ? technical : label.Title);

        var secondary = new List<string>();
        if (title is not null
            && !string.Equals(title, primary, StringComparison.OrdinalIgnoreCase)
            && !TrackLabelFormatter.IsRedundantLanguageTitle(title, label.LanguageName))
        {
            secondary.Add(title);
        }
        if (technical.Length > 0 && technical != primary) secondary.Add(technical);
        foreach (var detail in label.Details)
        {
            if (!secondary.Contains(detail, StringComparer.OrdinalIgnoreCase)) secondary.Add(detail);
        }
        if (stream.Type == "Subtitle" && !stream.IsTextSubtitle) secondary.Add(imageSubtitleNote);
        secondary.AddRange(label.Flags.Select(TrackLabelFormatter.FlagTitle));
        return (primary, string.Join(" · ", secondary));
    }

    /// <summary>编码的常见写法（字幕格式按通行叫法，如 subrip → SRT）；未知编码转大写，缺失为 null。</summary>
    internal static string? CodecName(string? codec) => codec?.ToLowerInvariant() switch
    {
        null or "" => null,
        "subrip" or "srt" => "SRT",
        "ass" or "ssa" => "ASS",
        "webvtt" or "vtt" => "WebVTT",
        "mov_text" => "MP4 字幕",
        "pgssub" or "pgs" or "hdmv_pgs_subtitle" => "PGS",
        "dvdsub" or "dvd_subtitle" or "vobsub" => "VobSub",
        "dvbsub" or "dvb_subtitle" => "DVB",
        "eac3" => "E-AC3",
        "truehd" => "TrueHD",
        "dts" => "DTS",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        var other => other.ToUpperInvariant()
    };

    /// <summary>声道数的中文说法；未知为 null。</summary>
    internal static string? ChannelName(int? channels) => channels switch
    {
        null or <= 0 => null,
        1 => "单声道",
        2 => "立体声",
        6 => "5.1 声道",
        8 => "7.1 声道",
        var count => $"{count} 声道"
    };

    /// <summary>媒体信息中一条流的全部属性（名称、值），空值省略。</summary>
    public static IReadOnlyList<(string Name, string Value)> StreamRows(MediaStreamInfo stream)
    {
        static string? Flag(bool? value) => value is { } flag ? (flag ? "是" : "否") : null;
        var rows = new List<(string, string?)>
        {
            ("标题", stream.DisplayTitle),
            ("内嵌标题", stream.Title),
            ("文件名", TrackLabelFormatter.ExternalFileName(stream.Path, stream.IsExternal == true)),
            ("语言", stream.Language),
            ("编码", stream.Codec is null ? null : string.Join(" / ", new[] { stream.Codec, stream.CodecTag }.OfType<string>()))
        };
        switch (stream.Type)
        {
            case "Video":
                rows.AddRange(
                [
                    ("分辨率", stream is { Width: { } width, Height: { } height } ? $"{width}x{height}" : null),
                    ("帧率", stream.RealFrameRate?.ToString("F3", CultureInfo.InvariantCulture)),
                    ("码率", Bitrate(stream.BitRate)),
                    ("动态范围", DynamicRangeLabel(stream) ?? stream.VideoRangeType),
                    ("传递函数", stream.ColorTransfer),
                    ("配置", stream.Profile),
                    ("等级", stream.Level?.ToString("F1", CultureInfo.InvariantCulture)),
                    ("长宽比", stream.AspectRatio),
                    ("位深", stream.BitDepth?.ToString(CultureInfo.InvariantCulture)),
                    ("像素格式", stream.PixelFormat),
                    ("隔行", Flag(stream.IsInterlaced))
                ]);
                break;
            case "Audio":
                rows.AddRange(
                [
                    ("布局", stream.ChannelLayout),
                    ("声道", stream.Channels?.ToString(CultureInfo.InvariantCulture)),
                    ("码率", Bitrate(stream.BitRate)),
                    ("采样率", stream.SampleRate is { } rate ? $"{rate} Hz" : null)
                ]);
                break;
            default:
                rows.Add(("强制", Flag(stream.IsForced)));
                break;
        }
        rows.Add(("外部", Flag(stream.IsExternal)));
        rows.Add(("默认", Flag(stream.IsDefault)));
        return [.. rows.Where(row => !string.IsNullOrEmpty(row.Item2)).Select(row => (row.Item1, row.Item2!))];
    }

    public static string PersonTypeName(string? type) => type switch
    {
        "Actor" => "演员",
        "GuestStar" => "客串",
        "Director" => "导演",
        "Writer" => "编剧",
        "Producer" => "制片",
        "Composer" => "作曲",
        _ => type ?? ""
    };

    /// <summary>演职人员排序：导演、编剧在前，其余保持服务器顺序。</summary>
    public static IReadOnlyList<ItemDetails.Person> OrderedPeople(IEnumerable<ItemDetails.Person> people) =>
        [.. people.OrderBy(person => person.Type switch { "Director" => 0, "Writer" => 1, _ => 2 })];

    /// <summary>
    /// YouTube 预告片的封面图；其他站点没有可推导的封面，返回 null。
    /// 支持 <c>youtube.com/watch?v=</c>、<c>youtu.be/&lt;id&gt;</c>、<c>youtube.com/embed/&lt;id&gt;</c> 与 <c>shorts</c>。
    /// </summary>
    public static Uri? YouTubeThumbnail(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? id = null;
        if (host.EndsWith("youtu.be", StringComparison.Ordinal))
        {
            id = segments.FirstOrDefault();
        }
        else if (host.EndsWith("youtube.com", StringComparison.Ordinal))
        {
            id = segments is [("embed" or "shorts"), var value, ..]
                ? value
                : url.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).FirstOrDefault(pair => pair is ["v", _])?[1];
        }
        return string.IsNullOrEmpty(id) ? null : new Uri($"https://img.youtube.com/vi/{Uri.EscapeDataString(id)}/hqdefault.jpg");
    }

    /// <summary>版本按清晰度分组的组名（「4K」「1080p」…），无法判断时归入「其他」。组顺序由高到低。</summary>
    public static IReadOnlyList<(string Title, IReadOnlyList<SourceOption> Options)> GroupByResolution(IReadOnlyList<SourceOption> options) =>
    [
        .. options
            .GroupBy(option => Resolution(option.Source.VideoStream) ?? "其他")
            .OrderByDescending(group => group.Max(option => option.Source.VideoStream?.Height ?? 0))
            .Select(group => (group.Key, (IReadOnlyList<SourceOption>)[.. group]))
    ];
}
