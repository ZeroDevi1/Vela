namespace Vela.Data.Tests;

public class HlsPlaylistTests
{
    private static readonly Uri Base = new("http://server:8096/emby/videos/1/main.m3u8?api_key=k&PlaySessionId=p");

    private const string Media = """
        #EXTM3U
        #EXT-X-PLAYLIST-TYPE:VOD
        #EXT-X-VERSION:7
        #EXT-X-TARGETDURATION:3
        #EXT-X-MEDIA-SEQUENCE:0
        #EXT-X-MAP:URI="hls1/main/init.mp4?api_key=k"
        #EXTINF:3.0000, nodesc
        hls1/main/0.m4s?api_key=k
        #EXTINF:3.0000, nodesc
        hls1/main/1.m4s?api_key=k
        #EXT-X-DISCONTINUITY
        #EXTINF:2.5000, nodesc
        hls1/main/2.m4s?api_key=k
        #EXTINF:1.5, nodesc
        http://cdn.example/3.m4s
        #EXT-X-ENDLIST
        """;

    [Fact]
    public void FirstVariantResolvesRelativeUrl()
    {
        const string master = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720
            main.m3u8?api_key=k&StartTimeTicks=0
            #EXT-X-STREAM-INF:BANDWIDTH=800000
            low.m3u8
            """;
        Assert.Equal(new Uri("http://server:8096/emby/videos/1/main.m3u8?api_key=k&StartTimeTicks=0"), HlsPlaylist.FirstVariant(master, Base));
        // 已是媒体列表，或没有码流。
        Assert.Null(HlsPlaylist.FirstVariant(Media, Base));
        Assert.Null(HlsPlaylist.FirstVariant("#EXTM3U\n", Base));
    }

    [Fact]
    public void TrimDropsSegmentsBeforeStartAndMakesUrlsAbsolute()
    {
        // 7 秒落在第三片（6–8.5 秒）内：前两片去掉，偏移 6 秒；被裁分片之间的初始化段保留，分片自己的标签跟随分片。
        var trimmed = Assert.IsType<TrimmedPlaylist>(HlsPlaylist.Trim(Media.Replace("\n", "\r\n"), Base, 7));
        Assert.Equal(6, trimmed.Offset);
        Assert.Equal(
            """
            #EXTM3U
            #EXT-X-PLAYLIST-TYPE:VOD
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:3
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-MAP:URI="http://server:8096/emby/videos/1/hls1/main/init.mp4?api_key=k"
            #EXT-X-DISCONTINUITY
            #EXTINF:2.5000, nodesc
            http://server:8096/emby/videos/1/hls1/main/2.m4s?api_key=k
            #EXTINF:1.5, nodesc
            http://cdn.example/3.m4s
            #EXT-X-ENDLIST

            """.Replace("\r\n", "\n"),
            trimmed.Text);
    }

    [Fact]
    public void TrimKeepsEverythingFromZeroAndRejectsUnusableInput()
    {
        var whole = Assert.IsType<TrimmedPlaylist>(HlsPlaylist.Trim(Media, Base, 0));
        Assert.Equal(0, whole.Offset);
        Assert.Contains("/hls1/main/0.m4s", whole.Text);
        // 刚好在分片边界：从下一片开始。
        Assert.Equal(3, HlsPlaylist.Trim(Media, Base, 3)!.Offset);
        // 起点在片尾之后、直播列表（没有 ENDLIST）、主列表：都不裁剪。
        Assert.Null(HlsPlaylist.Trim(Media, Base, 100));
        Assert.Null(HlsPlaylist.Trim(Media.Replace("#EXT-X-ENDLIST", ""), Base, 0));
        Assert.Null(HlsPlaylist.Trim("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nmain.m3u8\n#EXT-X-ENDLIST\n", Base, 0));
    }
}
