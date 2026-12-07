using System.Text;
using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class MediaFormatTests
{
    private static MediaStreamInfo Stream(string fields) =>
        ServerJson.Decode<MediaStreamInfo>(Encoding.UTF8.GetBytes($$"""{"Index":0,{{fields}}}"""));

    private static MediaSourceInfo Source(string id, string fields) =>
        ServerJson.Decode<MediaSourceInfo>(Encoding.UTF8.GetBytes($$"""{"Id":"{{id}}",{{fields}}}"""));

    [Fact]
    public void NumbersAndDurations()
    {
        Assert.Equal("8.0 Mbps", MediaFormat.Bitrate(8_000_000));
        Assert.Equal("192 kbps", MediaFormat.Bitrate(192_000));
        Assert.Null(MediaFormat.Bitrate(0));
        Assert.Equal("2.3 GB", MediaFormat.Size(2_300_000_000));
        Assert.Equal("850 MB", MediaFormat.Size(850_000_000));
        Assert.Equal("1 小时 46 分钟", MediaFormat.Runtime(106 * 60 * Ticks.PerSecond));
        Assert.Equal("2 小时", MediaFormat.Runtime(120 * 60 * Ticks.PerSecond));
        Assert.Equal("46 分钟", MediaFormat.Runtime(46 * 60 * Ticks.PerSecond));
        Assert.Equal("1:02:03", MediaFormat.Timecode(3723));
        Assert.Equal("2:03", MediaFormat.Timecode(123));
    }

    /// <summary>动态范围推断兼容 Emby：没有 VideoRangeType 时看 ExtendedVideoType、传递函数与 VideoRange。</summary>
    [Fact]
    public void DynamicRangeFromJellyfinAndEmbyFields()
    {
        Assert.Equal("Dolby Vision", MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","VideoRangeType":"DOVIWithHDR10" """)));
        Assert.Equal("HDR10+", MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","VideoRangeType":"HDR10Plus" """)));
        Assert.Null(MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","VideoRangeType":"SDR","ColorTransfer":"smpte2084" """)));
        Assert.Equal("Dolby Vision", MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","ExtendedVideoType":"DolbyVision" """)));
        Assert.Equal("HLG", MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","ColorTransfer":"arib-std-b67" """)));
        Assert.Equal("HDR", MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","VideoRange":"HDR" """)));
        Assert.Null(MediaFormat.DynamicRangeLabel(Stream(""" "Type":"Video","VideoRange":"SDR" """)));
    }

    [Fact]
    public void SourceTitlesSummariesAndGrouping()
    {
        var hd = Source("hd", """ "Size":2300000000,"Bitrate":8000000,"MediaStreams":[{"Index":0,"Type":"Video","Codec":"h264","Width":1920,"Height":1080}] """);
        var uhd = Source("uhd", """ "Bitrate":40000000,"MediaStreams":[{"Index":0,"Type":"Video","Codec":"hevc","Width":3840,"Height":2160,"VideoRangeType":"HDR10"}] """);
        Assert.Equal("1080p H264", MediaFormat.SourceTitle(hd));
        Assert.Equal("HDR10", MediaFormat.SourceTitle(uhd));
        Assert.Equal("1080p H264 · 2.3 GB · 8.0 Mbps", MediaFormat.SourceSummary(hd));
        Assert.Equal("默认版本", MediaFormat.SourceTitle(Source("x", """ "Container":"mkv" """)));

        var item = new MediaItem { Id = "1", ServerId = "s", Name = "M", Kind = MediaItemKind.Movie };
        var groups = MediaFormat.GroupByResolution([new SourceOption(item, hd), new SourceOption(item, uhd)]);
        Assert.Equal(["4K", "1080p"], groups.Select(group => group.Title));
    }

    [Fact]
    public void StreamTextsAndRows()
    {
        var audio = Stream(""" "Type":"Audio","Language":"jpn","DisplayTitle":"Japanese AAC stereo (Default)","Codec":"aac","Channels":2,"SampleRate":48000,"IsDefault":true """);
        Assert.Equal(("日语", "AAC 立体声 · 48 kHz · 默认"), MediaFormat.StreamTexts(audio));
        // 没有语言标记的音轨：主标题用编码与声道的中文说法。
        var unknown = Stream(""" "Type":"Audio","DisplayTitle":"FLAC stereo (Default)","Codec":"flac","Channels":2,"IsDefault":true """);
        Assert.Equal(("FLAC 立体声", "默认"), MediaFormat.StreamTexts(unknown));
        var pgs = Stream(""" "Type":"Subtitle","Language":"xx","DisplayTitle":"Signs","Codec":"pgssub" """);
        Assert.Equal(("Signs", "PGS · 图形字幕"), MediaFormat.StreamTexts(pgs));
        // 中文描述性标题保留在副标题里；英文标题只是语言名，不重复。
        var bilingual = Stream(""" "Type":"Subtitle","Language":"chi","Title":"简日双语","Codec":"ass","IsExternal":true """);
        Assert.Equal(("简体中文", "简日双语 · ASS · 外挂"), MediaFormat.StreamTexts(bilingual));
        var english = Stream(""" "Type":"Subtitle","Language":"chi","Title":"Chinese Simplified","DisplayTitle":"Chinese Simplified (ASS)","Codec":"ass" """);
        Assert.Equal("ASS", MediaFormat.StreamTexts(english).Secondary);

        var rows = MediaFormat.StreamRows(Stream(""" "Type":"Video","Codec":"hevc","CodecTag":"hvc1","Width":3840,"Height":2160,"ColorTransfer":"smpte2084","IsDefault":true """));
        Assert.Contains(("编码", "hevc / hvc1"), rows);
        Assert.Contains(("分辨率", "3840x2160"), rows);
        Assert.Contains(("动态范围", "HDR10"), rows);
        Assert.Contains(("默认", "是"), rows);
        Assert.DoesNotContain(rows, row => row.Name == "帧率");
    }

    [Fact]
    public void LinksOnlyFromProviderIds()
    {
        var series = new MediaItem
        {
            Id = "1", ServerId = "s", Name = "S", Kind = MediaItemKind.Series,
            ProviderIds = new Dictionary<string, string> { ["tmdb"] = "42", ["imdb"] = "tt1", ["tvdb"] = "7" }
        };
        Assert.Equal(
            ["https://www.imdb.com/title/tt1/", "https://www.themoviedb.org/tv/42", "https://thetvdb.com/dereferrer/series/7"],
            ExternalLink.For(series).Select(link => link.Url.AbsoluteUri));
        // 单集的 TMDB id 不是剧集 id，不生成 TMDB 链接。
        Assert.DoesNotContain(ExternalLink.For(series with { Kind = MediaItemKind.Episode }), link => link.Name == "TMDB");
        Assert.Empty(ExternalLink.For(series with { ProviderIds = new Dictionary<string, string>() }));

        Assert.Equal("https://img.youtube.com/vi/abc123/hqdefault.jpg", MediaFormat.YouTubeThumbnail(new Uri("https://www.youtube.com/watch?t=1&v=abc123"))?.AbsoluteUri);
        Assert.Equal("https://img.youtube.com/vi/abc123/hqdefault.jpg", MediaFormat.YouTubeThumbnail(new Uri("https://youtu.be/abc123"))?.AbsoluteUri);
        Assert.Equal("https://img.youtube.com/vi/abc123/hqdefault.jpg", MediaFormat.YouTubeThumbnail(new Uri("https://www.youtube.com/embed/abc123"))?.AbsoluteUri);
        Assert.Null(MediaFormat.YouTubeThumbnail(new Uri("https://vimeo.com/1")));
    }
}

public class DetailLogicTests
{
    private static MediaItem Episode(int number, bool played = false) =>
        new() { Id = $"e{number}", ServerId = "s", Name = $"第 {number} 集", Kind = MediaItemKind.Episode, IndexNumber = number, IsPlayed = played };

    /// <summary>长篇剧集按 30 集分段，默认定位到下一集所在的段，否则第一个含未看单集的段。</summary>
    [Fact]
    public void EpisodePagingLocatesCurrentRange()
    {
        var episodes = Enumerable.Range(1, 95).Select(number => Episode(number, played: number <= 40)).ToList();
        Assert.Equal(4, EpisodePaging.Count(episodes.Count));
        Assert.Equal(60..90, EpisodePaging.Range(2, episodes.Count));
        Assert.Equal(90..95, EpisodePaging.Range(3, episodes.Count));
        Assert.Equal("91–95", EpisodePaging.Label(episodes, 3));
        Assert.Equal(2, EpisodePaging.InitialPage(episodes, "e75"));
        Assert.Equal(1, EpisodePaging.InitialPage(episodes, null));
        Assert.Equal(0, EpisodePaging.InitialPage([.. episodes.Select(episode => episode with { IsPlayed = true })], null));
    }

    [Fact]
    public void DefaultSeasonFollowsNextUpThenFirstRegularSeason()
    {
        MediaItem Season(string id, int number) => new() { Id = id, ServerId = "s", Name = id, Kind = MediaItemKind.Season, IndexNumber = number };
        var details = new ItemDetails { Item = new MediaItem { Id = "show", ServerId = "s", Name = "剧", Kind = MediaItemKind.Series } };
        var content = new DetailContent { Details = details, Seasons = [Season("specials", 0), Season("s1", 1), Season("s2", 2)] };
        Assert.Equal("s1", content.DefaultSeasonId);
        Assert.Equal("s2", (content with { NextUp = Episode(3) with { SeasonId = "s2" } }).DefaultSeasonId);
        // 下一集所在的季不在列表里（已被隐藏）时回到第一个正片季。
        Assert.Equal("s1", (content with { NextUp = Episode(3) with { SeasonId = "gone" } }).DefaultSeasonId);
        Assert.Null((content with { Seasons = [] }).DefaultSeasonId);
    }

    [Fact]
    public void SelectionResetsToServerDefaults()
    {
        var source = ServerJson.Decode<MediaSourceInfo>("""
            {"Id":"a","DefaultAudioStreamIndex":2,"DefaultSubtitleStreamIndex":-1,
             "MediaStreams":[{"Index":1,"Type":"Audio"},{"Index":2,"Type":"Audio"},{"Index":3,"Type":"Subtitle"}]}
            """u8);
        Assert.Equal(new DetailSelection("a", 2, -1), DetailSelection.For(source));
        Assert.Equal(new DetailSelection("a", 1, 3), DetailSelection.For(source with { DefaultAudioStreamIndex = null, DefaultSubtitleStreamIndex = 3 }));
        Assert.Equal(new DetailSelection(null, null, null), DetailSelection.For(null));
    }

    /// <summary>分段按版本查询：Jellyfin 的其他版本用版本条目 id；主版本与 Emby 的媒体源只在主条目标了多段时按条目查询。</summary>
    [Fact]
    public void PartsAreQueriedByVersion()
    {
        var movie = new MediaItem { Id = "0123456789abcdef0123456789abcdef", ServerId = "s", Name = "片", Kind = MediaItemKind.Movie };
        const string otherVersion = "fedcba9876543210fedcba9876543210";
        // 主版本：段数在条目上，没有分段时不查询。
        Assert.Null(DetailLoader.PartsQueryItemId(movie, movie.Id));
        Assert.Equal(movie.Id, DetailLoader.PartsQueryItemId(movie with { PartCount = 2 }, movie.Id));
        // Jellyfin 的其他版本：段数未知，按版本条目查询。
        Assert.Equal(otherVersion, DetailLoader.PartsQueryItemId(movie, otherVersion));
        // Emby 的媒体源 id 不是条目 id。
        Assert.Null(DetailLoader.PartsQueryItemId(movie, "mediasource_42"));
        Assert.Equal(movie.Id, DetailLoader.PartsQueryItemId(movie with { PartCount = 3 }, "mediasource_42"));
    }

    [Fact]
    public void PersonLifeText()
    {
        var person = new MediaItem
        {
            Id = "p", ServerId = "s", Name = "某人", Kind = MediaItemKind.Person, PremiereDate = new DateTimeOffset(1970, 6, 15, 0, 0, 0, TimeSpan.Zero)
        };
        var alive = new PersonContent(new ItemDetails { Item = person }, []);
        Assert.Equal("1970-06-15（55 岁）", alive.LifeText(new DateOnly(2026, 6, 14)));
        Assert.Equal("1970-06-15（56 岁）", alive.LifeText(new DateOnly(2026, 6, 15)));
        var dead = alive with { Details = alive.Details with { EndDate = new DateTimeOffset(2020, 3, 4, 0, 0, 0, TimeSpan.Zero) } };
        Assert.Equal("1970-06-15 – 2020-03-04（49 岁）", dead.LifeText(new DateOnly(2026, 1, 1)));
        Assert.Null(new PersonContent(new ItemDetails { Item = person with { PremiereDate = null } }, []).LifeText(new DateOnly(2026, 1, 1)));
    }
}
