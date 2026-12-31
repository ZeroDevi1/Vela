using System.Net;
using System.Text;
using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

/// <summary>按请求路径返回固定 JSON 的桩；记录请求过的路径。</summary>
internal sealed class RouteHandler(Func<HttpRequestMessage, (int Status, string Body)> route) : HttpMessageHandler
{
    public List<string> Paths { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Paths) Paths.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        var (status, body) = route(request);
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}

public class PlaybackResolverTests
{
    private static readonly PlaybackCapabilities Capabilities = new() { SupportsAV1 = false, SupportsDolbyVision = false, SupportsHDR10 = true };
    private static readonly MediaItem Item = new() { Id = "item1", ServerId = "s", Name = "M", Kind = MediaItemKind.Movie };
    private static readonly ServerLine Line = new("l", "", new Uri("https://host"));

    private static SavedServer Server(bool strmOriginal = true) =>
        new("srv", "Home", MediaServerKind.Jellyfin, "u", "1", [Line], preferStrmOriginalPath: strmOriginal);

    private static MediaServerClient Client(string sourceJson) => new(
        "s", Line.Url, MediaServerKind.Jellyfin, "u", "tok", new ClientIdentity("PC", "dev", "1"),
        new HttpApiClient(new RouteHandler(_ => (200, $$"""{"PlaySessionId":"ps","MediaSources":[{{sourceJson}}]}"""))));

    private static Task<ResolvedStream> Resolve(string sourceJson, SavedServer? server = null, int? burn = null) => PlaybackResolver.ResolveAsync(
        Item, server ?? Server(), Client(sourceJson), Capabilities, DeviceProfileKind.Mpv, burnSubtitleIndex: burn,
        cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task DirectPlaysWhenServerAllows()
    {
        var stream = await Resolve("""{"Id":"m1","Container":"mkv,webm","SupportsDirectPlay":true,"TranscodingUrl":"/videos/item1/master.m3u8"}""");
        Assert.Equal(StreamMethod.DirectPlay, stream.Method);
        Assert.Equal("/Videos/item1/stream.mkv", stream.Url.AbsolutePath);
        Assert.Contains("ApiKey=tok", stream.Url.Query);
        Assert.Contains("PlaySessionId=ps", stream.Url.Query);
        Assert.Equal("DirectPlay", stream.ReportPlayMethod);
        Assert.Equal(MediaSourceInfo.DefaultStrmUserAgent, stream.HttpHeaders["User-Agent"]);
        Assert.Empty(stream.TranscodeReasons);
    }

    [Fact]
    public async Task PlaybackInfoCacheReusesSameProfileDirectPlayAcrossStartTimeAndMediaSource()
    {
        var handler = new RouteHandler(_ => (200, """{"PlaySessionId":"ps","MediaSources":[{"Id":"m1","Protocol":"File","Path":"/mnt/CloudNAS/CloudDrive/115open/Video/a.mkv","Container":"mkv","SupportsDirectPlay":true,"MediaStreams":[{"Index":0,"Type":"Video","Codec":"hevc"}]}]}"""));
        var client = new MediaServerClient(
            "s", Line.Url, MediaServerKind.Emby, "u", "tok", new ClientIdentity("PC", "dev", "1"), new HttpApiClient(handler));
        var ct = TestContext.Current.CancellationToken;

        var first = await PlaybackResolver.ResolveAsync(Item, Server(), client, Capabilities, DeviceProfileKind.Mpv, cancellationToken: ct);
        var second = await PlaybackResolver.ResolveAsync(Item, Server(), client, Capabilities, DeviceProfileKind.Mpv, mediaSourceId: "m1", startTime: 120, cancellationToken: ct);

        Assert.Equal(StreamMethod.DirectPlay, first.Method);
        Assert.Equal(StreamMethod.DirectPlay, second.Method);
        Assert.Single(handler.Paths);
    }

    /// <summary>需要烧录图形字幕时即使服务器允许直放也走转码。</summary>
    [Fact]
    public async Task TranscodesWhenBurningSubtitleOrDirectPlayUnavailable()
    {
        var source = """{"Id":"m1","Container":"mkv","SupportsDirectPlay":true,"TranscodingUrl":"/videos/item1/master.m3u8?TranscodeReasons=ContainerNotSupported,AudioCodecNotSupported","MediaStreams":[{"Index":2,"Type":"Subtitle","Codec":"subrip"},{"Index":3,"Type":"Subtitle","Codec":"pgssub"},{"Index":4,"Type":"Subtitle","Codec":"ass"}]}""";
        var burned = await Resolve(source, burn: 3);
        Assert.Equal(StreamMethod.Transcode, burned.Method);
        Assert.Equal(3, burned.BurnedSubtitleIndex);
        Assert.Null(burned.ManifestSubtitleOrdinal(4));

        var remux = await Resolve(source.Replace("\"SupportsDirectPlay\":true", "\"SupportsDirectPlay\":false"));
        Assert.Equal(["ContainerNotSupported", "AudioCodecNotSupported"], remux.TranscodeReasons);
        Assert.False(PlaybackEngineChoice.ReencodesVideo(remux.TranscodeReasons));
        // 字幕组只含文本字幕：ass 是第二条文本字幕。
        Assert.Equal(1, remux.ManifestSubtitleOrdinal(4));
        Assert.Null(remux.ManifestSubtitleOrdinal(3));
        Assert.EndsWith("&EnableSubtitlesInManifest=true", remux.UrlWithSubtitlesInManifest.AbsoluteUri);

        var original = PlaybackResolver.OriginalFileStream(remux, Item, Client(source));
        Assert.Equal(StreamMethod.DirectPlay, original.Method);
        Assert.Equal("/Videos/item1/stream.mkv", original.Url.AbsolutePath);
    }

    [Fact]
    public async Task StrmPlaysOriginalAddressWhenPreferred()
    {
        var source = """{"Id":"m1","Protocol":"Http","Path":"https://cdn.example.com/a.mp4","SupportsDirectPlay":true}""";
        Assert.Equal("https://cdn.example.com/a.mp4", (await Resolve(source)).Url.AbsoluteUri);
        Assert.Equal("host", (await Resolve(source, Server(strmOriginal: false))).Url.Host);
    }

    /// <summary>原盘总是走服务器转封装；服务器不给转码地址时明确说明原因。</summary>
    [Fact]
    public async Task DiscImagesNeedServerRemux()
    {
        var disc = await Resolve("""{"Id":"m1","VideoType":"BluRay","SupportsDirectPlay":true,"TranscodingUrl":"/videos/item1/master.m3u8"}""");
        Assert.Equal(StreamMethod.Transcode, disc.Method);
        Assert.Throws<PlaybackResolveException>(() => PlaybackResolver.OriginalFileStream(disc, Item, Client("")));

        var error = await Assert.ThrowsAsync<PlaybackResolveException>(() => Resolve("""{"Id":"m1","IsoType":"Dvd","SupportsDirectPlay":true}"""));
        Assert.Equal(PlaybackResolveErrorKind.DiscNeedsServer, error.Kind);
        var unsupported = await Assert.ThrowsAsync<PlaybackResolveException>(() => Resolve("""{"Id":"m1","SupportsDirectPlay":false}"""));
        Assert.Equal(PlaybackResolveErrorKind.Unsupported, unsupported.Kind);
    }

    [Fact]
    public async Task DownloadPrefersOriginalFileWithinBitrateLimit()
    {
        var token = TestContext.Current.CancellationToken;
        var source = """{"Id":"m1","Container":"mkv","Bitrate":3000000,"SupportsDirectPlay":true,"TranscodingUrl":"/videos/item1/master.m3u8"}""";
        var original = await PlaybackResolver.ResolveDownloadAsync(Item, Client(source), DownloadQuality.Medium, Capabilities, DeviceProfileKind.Mpv, cancellationToken: token);
        Assert.False(original.IsHls);
        Assert.Equal("mkv", original.FileExtension);
        var transcoded = await PlaybackResolver.ResolveDownloadAsync(Item, Client(source), DownloadQuality.Low, Capabilities, DeviceProfileKind.Mpv, cancellationToken: token);
        Assert.True(transcoded.IsHls);
        Assert.Equal("ps", transcoded.PlaySessionId);
    }
}

public class PlaybackReporterTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly PlaybackReportState State = new("i", "m", "ps", 0, false, "Transcode", 1, null);

    /// <summary>心跳按 10 秒节流，暂停 / 继续立即发送，停止后不再发送，转码时结束服务器转码进程。</summary>
    [Fact]
    public async Task ThrottlesProgressAndStopsEncoding()
    {
        var handler = new RouteHandler(_ => (204, ""));
        var client = new MediaServerClient(
            "s", new Uri("https://host"), MediaServerKind.Jellyfin, "u", "tok", new ClientIdentity("PC", "dev", "1"), new HttpApiClient(handler));
        var time = new ManualTime();
        var sent = new List<(PlaybackReportEvent Event, double Position)>();
        var reporter = new PlaybackReporter(client, State, isTranscoding: true, time, (playbackEvent, state) =>
        {
            lock (sent) sent.Add((playbackEvent, state.Position));
            return Task.CompletedTask;
        });

        reporter.Tick(1, false);
        reporter.Start();
        reporter.Start();
        time.Now += TimeSpan.FromSeconds(5);
        reporter.Tick(5, false);
        time.Now += TimeSpan.FromSeconds(5);
        reporter.Tick(10, false);
        reporter.Tick(10.5, true);
        time.Now += TimeSpan.FromSeconds(30);
        reporter.Tick(10.5, true);
        reporter.Tick(11, false);
        reporter.Flush(120, 2, 3);
        await reporter.StopAsync(121);
        reporter.Tick(130, false);
        await reporter.StopAsync(140);

        Assert.Equal(
            [
                (PlaybackReportEvent.Start, 0), (PlaybackReportEvent.TimeUpdate, 10), (PlaybackReportEvent.Pause, 10.5),
                (PlaybackReportEvent.Unpause, 11), (PlaybackReportEvent.TimeUpdate, 120), (PlaybackReportEvent.Stopped, 121)
            ],
            sent);
        Assert.Equal(["DELETE /Videos/ActiveEncodings"], handler.Paths);
    }

    /// <summary>上报失败不抛出，只通知；后续上报照常发送。</summary>
    [Fact]
    public async Task FailuresAreReportedNotThrown()
    {
        var client = new MediaServerClient(
            "s", new Uri("https://host"), MediaServerKind.Emby, "u", "tok", new ClientIdentity("PC", "dev", "1"),
            new HttpApiClient(new RouteHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/Stopped") ? (204, "") : (500, "boom"))));
        var failures = new List<string>();
        var reporter = new PlaybackReporter(client, State with { PlayMethod = "DirectPlay" }, isTranscoding: false, onFailure: (name, _) =>
        {
            lock (failures) failures.Add(name);
        });
        reporter.Start();
        await reporter.StopAsync(5);
        Assert.Equal(["Start"], failures);
    }
}

public class PlaybackSegmentProviderTests
{
    /// <summary>Emby 没有 MediaSegments：用章节标记；单集再由社区数据补上服务器没有的类型。</summary>
    [Fact]
    public async Task EmbyChaptersPlusCommunityOutro()
    {
        var server = new RouteHandler(request => request.RequestUri!.AbsolutePath.Contains("/Items/show")
            ? (200, """{"Id":"show","Name":"剧","Type":"Series","ProviderIds":{"Tmdb":"99"}}""")
            : (404, ""));
        var client = new MediaServerClient(
            "s", new Uri("https://host"), MediaServerKind.Emby, "u", "tok", new ClientIdentity("PC", "dev", "1"), new HttpApiClient(server));
        var communityHandler = new RouteHandler(request => request.RequestUri!.Host == "api.theintrodb.org"
            ? (200, """{"intro":[{"start_ms":1000,"end_ms":61000}],"credits":[{"start_ms":1300000}]}""")
            : (404, ""));
        var provider = new PlaybackSegmentProvider(new CommunitySegmentsClient(new HttpApiClient(communityHandler)));
        var episode = new MediaItem
        {
            Id = "e", ServerId = "s", Name = "E", Kind = MediaItemKind.Episode, SeriesId = "show", ParentIndexNumber = 1, IndexNumber = 2,
            Chapters = [new MediaChapter(null, 30, MediaChapterMarker.IntroStart), new MediaChapter(null, 120, MediaChapterMarker.IntroEnd)]
        };

        var segments = await provider.SegmentsAsync(episode, client, TestContext.Current.CancellationToken);
        Assert.Equal(
            [new PlaybackSegment(PlaybackSegmentKind.Intro, 30, 120), new PlaybackSegment(PlaybackSegmentKind.Outro, 1300, null)],
            segments);
        // Emby 不请求 MediaSegments。
        Assert.DoesNotContain(server.Paths, path => path.Contains("MediaSegments"));

        // 电影不查社区数据。
        var movie = episode with { Kind = MediaItemKind.Movie };
        Assert.Single(await provider.SegmentsAsync(movie, client, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DirectRedirectCacheAppliesOverrideUaStripsCrossHostAuthAndNormalizesVolatileParams()
    {
        var orig1 = new Uri("http://nas.local:8096/Videos/112614/stream?static=true&PlaySessionId=s1&DeviceId=d1&api_key=k1");
        var orig2 = new Uri("http://nas.local:8096/Videos/112614/stream?static=true&PlaySessionId=s2&DeviceId=d2&api_key=k2");
        var cdn = new Uri("https://cdnfhnfile.115cdn.net/video/test.mp4?sig=abc");
        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0)",
            ["X-Emby-Token"] = "secret-token",
            ["Authorization"] = "MediaBrowser Token=secret",
            [DirectRedirectCache.AcceptRedirectUaHeader] = "1"
        };

        DirectRedirectCache.Invalidate(orig1, headers);
        DirectRedirectCache.Remember(orig1, headers, cdn, "CloudDrive2/1.2.6 (Linux-X64)");

        var hit = DirectRedirectCache.Lookup(orig2, headers);
        Assert.NotNull(hit);
        Assert.Equal(cdn, hit!.TargetUrl);
        Assert.Equal("CloudDrive2/1.2.6 (Linux-X64)", hit.OverrideUserAgent);
        Assert.Equal("CloudDrive2/1.2.6 (Linux-X64)", hit.Headers["User-Agent"]);
        Assert.False(hit.Headers.ContainsKey("X-Emby-Token"));
        Assert.False(hit.Headers.ContainsKey("Authorization"));
        Assert.False(hit.Headers.ContainsKey(DirectRedirectCache.AcceptRedirectUaHeader));

        DirectRedirectCache.Invalidate(orig2, headers);
        Assert.Null(DirectRedirectCache.Lookup(orig1, headers));
    }
}
