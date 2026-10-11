using System.Text;
using System.Text.Json;
using Vela.Core;

namespace Vela.Network.Tests;

public class ServerDiscoveryTests
{
    private static string[] Candidates(string input) => [.. ServerDiscovery.Candidates(input).Select(url => url.OriginalString)];

    [Fact]
    public void WanAddressTriesHttpsFirstAndAddsEmbyVariant()
    {
        Assert.Equal(
            ["https://media.example.com", "https://media.example.com/emby", "http://media.example.com", "http://media.example.com/emby"],
            Candidates("media.example.com/"));
    }

    [Fact]
    public void LanAddressTriesHttpFirst()
    {
        Assert.Equal("http://192.168.1.5:8096", Candidates("192.168.1.5:8096")[0]);
    }

    [Fact]
    public void ExplicitSchemeAndEmbySuffixAreKept()
    {
        Assert.Equal(["https://host/emby"], Candidates("https://host/emby"));
    }

    [Fact]
    public void DetectsKind()
    {
        var info = ServerJson.Decode<PublicSystemInfo>("""{"ServerName":"x","ProductName":"Emby Server","Version":"4.8.0","Id":"1"}"""u8);
        Assert.Equal(MediaServerKind.Emby, ServerDiscovery.DetectKind(info, null));
        Assert.Equal(MediaServerKind.Jellyfin, ServerDiscovery.DetectKind(info, "Jellyfin Server/10.10"));
    }
}

public class AuthorizationHeaderTests
{
    private static readonly ClientIdentity Identity = new("PC", "dev-1", "1.0");

    [Fact]
    public void JellyfinSchemeWithToken()
    {
        var header = new AuthorizationHeader(MediaServerKind.Jellyfin, Identity, "tok");
        Assert.Equal("""MediaBrowser Client="Vela", Device="PC", DeviceId="dev-1", Version="1.0", Token="tok" """.TrimEnd(), header.Value);
        Assert.Equal("tok", header.Headers["X-Emby-Token"]);
    }

    [Fact]
    public void EmbySchemeWithoutToken()
    {
        var header = new AuthorizationHeader(MediaServerKind.Emby, Identity);
        Assert.StartsWith("Emby ", header.Value);
        Assert.DoesNotContain("Token=", header.Value);
        Assert.False(header.Headers.ContainsKey("X-Emby-Token"));
    }

    /// <summary>设备名含引号或非 ASCII 字符时做百分号编码，头的值保持纯 ASCII。</summary>
    [Fact]
    public void EscapesNonAsciiDeviceName()
    {
        var header = new AuthorizationHeader(MediaServerKind.Jellyfin, Identity with { DeviceName = "书房\"PC\"" });
        Assert.Contains("Device=\"%E4%B9%A6%E6%88%BF%22PC%22\"", header.Value);
    }
}

public class HttpApiClientTests
{
    private static MediaServerClient EmbyClient() => new(
        "s", new Uri("https://host/emby"), MediaServerKind.Emby, "u", "tok", new ClientIdentity("d", "id", "1"));

    [Fact]
    public void KeepsBasePathPrefix()
    {
        var url = HttpApiClient.MakeUrl(new Uri("https://host/jellyfin/"), "/Users/1/Views", [new QueryItem("Limit", "5")]);
        Assert.Equal("https://host/jellyfin/Users/1/Views?Limit=5", url.AbsoluteUri);
    }

    [Fact]
    public void ParsesServerDatesWithSevenFractionDigits()
    {
        Assert.NotNull(ServerDate.Parse("2024-05-01T12:34:56.1234567Z"));
        Assert.NotNull(ServerDate.Parse("2024-05-01T12:34:56Z"));
        // 未带时区的按 UTC。
        Assert.Equal(TimeSpan.Zero, ServerDate.Parse("2024-05-01T12:34:56.1234567")!.Value.Offset);
        Assert.Equal(12, ServerDate.Parse("2024-05-01T12:34:56")!.Value.Hour);
    }

    [Fact]
    public void AbsoluteTranscodeUrlAddsTokenOnce()
    {
        var client = EmbyClient();
        Assert.Equal(
            "https://host/emby/videos/1/master.m3u8?MediaSourceId=1&api_key=tok",
            client.AbsoluteUrl("/videos/1/master.m3u8?MediaSourceId=1").AbsoluteUri);
        Assert.Equal(
            "https://host/emby/videos/1/master.m3u8?api_key=old",
            client.AbsoluteUrl("/videos/1/master.m3u8?api_key=old").AbsoluteUri);
    }

    /// <summary>401 归为会话失效，其余非 2xx 带状态码与可读正文。</summary>
    [Fact]
    public async Task MapsStatusCodes()
    {
        var headers = new Dictionary<string, string>();
        var unauthorized = await Assert.ThrowsAsync<ApiException>(() =>
            new HttpApiClient(new StubHandler("", 401)).DataAsync(new ApiRequest("/x"), new Uri("https://host"), headers, TestContext.Current.CancellationToken));
        Assert.Equal(ApiErrorKind.Unauthorized, unauthorized.Kind);

        var forbidden = await Assert.ThrowsAsync<ApiException>(() =>
            new HttpApiClient(new StubHandler("账号已被禁用", 403)).DataAsync(new ApiRequest("/x"), new Uri("https://host"), headers, TestContext.Current.CancellationToken));
        Assert.Equal(403, forbidden.StatusCode);
        Assert.Equal("服务器拒绝访问（HTTP 403）：账号已被禁用", forbidden.Message);
    }

    /// <summary>登录接口的 401 是凭据错误，不是会话失效。</summary>
    [Fact]
    public async Task LoginUnauthorizedIsInvalidCredentials()
    {
        var error = await Assert.ThrowsAsync<ApiException>(() => MediaServerProbe.AuthenticateAsync(
            new Uri("https://host"), MediaServerKind.Jellyfin, "u", "p", new ClientIdentity("d", "id", "1"),
            new HttpApiClient(new StubHandler("", 401)), TestContext.Current.CancellationToken));
        Assert.Equal(ApiErrorKind.InvalidCredentials, error.Kind);
    }

    [Fact]
    public async Task ProbeLineChecksServerIdentity()
    {
        var http = new HttpApiClient(new StubHandler("""{"Id":"abc","ServerName":"Home"}"""));
        var token = TestContext.Current.CancellationToken;
        Assert.IsType<LineProbeResult.Reachable>(await MediaServerProbe.ProbeLineAsync(new Uri("http://192.168.1.2:8096"), "abc", http: http, cancellationToken: token));
        Assert.IsType<LineProbeResult.Mismatch>(await MediaServerProbe.ProbeLineAsync(new Uri("http://192.168.1.2:8096"), "other", http: http, cancellationToken: token));
        var down = new HttpApiClient(new StubHandler("", 502));
        Assert.IsType<LineProbeResult.Unreachable>(await MediaServerProbe.ProbeLineAsync(new Uri("http://192.168.1.2:8096"), "abc", http: down, cancellationToken: token));
    }
}

public class MappingTests
{
    [Fact]
    public void MapsEpisodeAndLowercasesProviderKeys()
    {
        var dto = ServerJson.Decode<BaseItemDto>("""
            {"Id":"e1","Name":"Pilot","Type":"Episode","IndexNumber":2,"ParentIndexNumber":1,
             "RunTimeTicks":36000000000,"ProviderIds":{"Tmdb":"42"},
             "UserData":{"PlaybackPositionTicks":9000000000,"Played":false}}
            """u8);
        var item = dto.ToMediaItem("s");
        Assert.Equal(MediaItemKind.Episode, item.Kind);
        Assert.Equal("S01E02", item.EpisodeLabel);
        Assert.Equal("42", item.ProviderIds["tmdb"]);
        Assert.Equal(0.25, item.PlayedFraction);
    }
}

public class LoginBodyTests
{
    /// <summary>回归：Emby 收到明文 <c>Password</c>（旧 SHA1 字段）会判定密码错误。</summary>
    [Fact]
    public void SendsOnlyUsernameAndPw()
    {
        var body = JsonSerializer.Deserialize<Dictionary<string, string>>(ApiRequest.Post("/x", new AuthenticateByNameBody("u", "p")).Body);
        Assert.Equal(new Dictionary<string, string> { ["Username"] = "u", ["Pw"] = "p" }, body);
    }
}

public class PlaybackBodyTests
{
    private static readonly PlaybackCapabilities Capabilities = new() { SupportsAV1 = false, SupportsDolbyVision = true, SupportsHDR10 = true };

    private static JsonElement Encode<T>(T value) => JsonSerializer.SerializeToElement(value, ServerJson.Options);

    [Fact]
    public void PlaybackInfoDefaultsSubtitleToDisabled()
    {
        var body = Encode(new PlaybackInfoBody
        {
            UserId = "u", MaxStreamingBitrate = 1, StartTimeTicks = 0, DeviceProfile = DeviceProfile.MediaPlayer(Capabilities)
        });
        Assert.Equal(-1, body.GetProperty("SubtitleStreamIndex").GetInt32());
        Assert.False(body.TryGetProperty("AudioStreamIndex", out _));
        Assert.True(body.GetProperty("AllowVideoStreamCopy").GetBoolean());
    }

    /// <summary>「服务器转码为 4K」：宽度上限编码为必需的 CodecProfile 条件，服务器据此不直放并缩放转码。</summary>
    [Fact]
    public void MaxVideoWidthBecomesRequiredCodecCondition()
    {
        Assert.Equal(0, Encode(DeviceProfile.MediaPlayer(Capabilities)).GetProperty("CodecProfiles").GetArrayLength());

        var profile = Encode(DeviceProfile.MediaPlayer(Capabilities with { MaxVideoWidth = 3840 })).GetProperty("CodecProfiles")[0];
        var condition = profile.GetProperty("Conditions")[0];
        Assert.Equal("Video", profile.GetProperty("Type").GetString());
        Assert.Equal("Width", condition.GetProperty("Property").GetString());
        Assert.Equal("LessThanEqual", condition.GetProperty("Condition").GetString());
        Assert.Equal("3840", condition.GetProperty("Value").GetString());
        Assert.True(condition.GetProperty("IsRequired").GetBoolean());
    }

    /// <summary>mpv 直放 MKV，图形字幕声明为内核渲染（不触发服务器烧录）；系统内核只直放 MP4 系容器。</summary>
    [Fact]
    public void ProfilesDifferByEngine()
    {
        var mpv = DeviceProfile.Make(DeviceProfileKind.Mpv, Capabilities);
        Assert.Contains("mkv", mpv.DirectPlayProfiles[0].Container);
        Assert.Contains(new DeviceProfile.SubtitleProfile("pgs", "Embed"), mpv.SubtitleProfiles);
        var system = DeviceProfile.Make(DeviceProfileKind.MediaPlayer, Capabilities);
        Assert.Equal("mp4,m4v,mov", system.DirectPlayProfiles[0].Container);
        Assert.All(system.SubtitleProfiles, profile => Assert.Equal("External", profile.Method));
        Assert.Equal("hls", system.TranscodingProfiles[0].Protocol);
    }

    [Fact]
    public void ReportBodyUsesTicks()
    {
        var body = Encode(new PlaybackReportBody
        {
            ItemId = "i", MediaSourceId = "m", PlaySessionId = "p", PositionTicks = Ticks.FromSeconds(12.5),
            IsPaused = true, PlayMethod = "DirectPlay", AudioStreamIndex = 1, EventName = "pause"
        });
        Assert.Equal(125_000_000, body.GetProperty("PositionTicks").GetInt64());
        Assert.Equal("pause", body.GetProperty("EventName").GetString());
        Assert.False(body.TryGetProperty("SubtitleStreamIndex", out _));
        Assert.True(body.GetProperty("CanSeek").GetBoolean());
    }
}

public class DetailsDecodingTests
{
    private static ItemDetails Details(string json) => ServerJson.Decode<BaseItemDto>(Encoding.UTF8.GetBytes(json)).ToDetails("s");

    /// <summary>回归：Emby 的 Studios[].Id 为数字。</summary>
    [Fact]
    public void AcceptsNumericStudioIds()
    {
        var details = Details("""{"Id":"1","Name":"柯南","Type":"Series","Studios":[{"Name":"TMS","Id":12}],"People":[{"Id":"p","Name":"高山南","Role":"Conan","Type":"Actor"}]}""");
        Assert.Equal(["TMS"], details.Studios);
        Assert.Equal([new ItemDetails.NamedId("12", "TMS")], details.StudioItems);
        Assert.Equal("Conan", details.People[0].Role);
    }

    /// <summary>详情页类型胶囊靠 GenreItems 的 id 跳转：Jellyfin 为字符串、Emby 为数字；缺少时为空，胶囊只显示名称。</summary>
    [Fact]
    public void DecodesGenreItemIds()
    {
        Assert.Equal(
            [new ItemDetails.NamedId("g1", "动作")],
            Details("""{"Id":"1","Name":"A","Type":"Movie","Genres":["动作"],"GenreItems":[{"Name":"动作","Id":"g1"}]}""").GenreItems);
        Assert.Equal(
            [new ItemDetails.NamedId("345", "喜剧")],
            Details("""{"Id":"2","Name":"B","Type":"Series","Genres":["喜剧"],"GenreItems":[{"Name":"喜剧","Id":345}]}""").GenreItems);
        Assert.Empty(Details("""{"Id":"3","Name":"C","Type":"Movie","Genres":["剧情"]}""").GenreItems);
    }
}

public class MediaSelectionTests
{
    private static MediaSourceInfo Source(string id, int width, int height, int bitrate, string range = "SDR", params string[] audio)
    {
        var streams = new List<string> { $$"""{"Type":"Video","Index":0,"Width":{{width}},"Height":{{height}},"VideoRangeType":"{{range}}"}""" };
        streams.AddRange(audio.Select((language, index) => $$"""{"Type":"Audio","Index":{{index + 1}},"Language":"{{language}}"}"""));
        return ServerJson.Decode<MediaSourceInfo>(Encoding.UTF8.GetBytes(
            $$"""{"Id":"{{id}}","Bitrate":{{bitrate}},"MediaStreams":[{{string.Join(',', streams)}}]}"""));
    }

    [Fact]
    public void LanguageCodesAreNormalized()
    {
        Assert.Equal("chi", MediaSelection.NormalizedLanguage("zho"));
        Assert.Equal("chi", MediaSelection.NormalizedLanguage("zh-Hans"));
        Assert.Equal("eng", MediaSelection.NormalizedLanguage("en"));
        Assert.Null(MediaSelection.NormalizedLanguage(""));
    }

    [Fact]
    public void MatchesFirstStreamInPreferredLanguage()
    {
        var streams = Source("a", 1920, 1080, 1, "SDR", "eng", "zho", "chi").AudioStreams;
        Assert.Equal(2, MediaSelection.FirstStream("chi", streams)?.Index);
        Assert.Null(MediaSelection.FirstStream("", streams));
        Assert.Null(MediaSelection.FirstStream("jpn", streams));
    }

    [Fact]
    public void VersionPreference()
    {
        var hd = Source("hd", 1920, 1080, 8_000_000);
        var uhd = Source("uhd", 3840, 2160, 40_000_000);
        Assert.Equal("hd", MediaSelection.PreferredSource([hd, uhd], MediaVersionPreference.ServerDefault)?.Id);
        Assert.Equal("uhd", MediaSelection.PreferredSource([hd, uhd], MediaVersionPreference.HighestQuality)?.Id);
        Assert.Equal("uhd", MediaSelection.PreferredSource([uhd, hd], MediaVersionPreference.HighestBitrate)?.Id);
    }

    [Fact]
    public void VersionPreferenceByTierAndRange()
    {
        var sd = Source("720", 1280, 720, 3_000_000);
        var hd = Source("1080", 1920, 800, 8_000_000);
        var uhd = Source("4k", 3840, 2160, 40_000_000);
        var dv = Source("dv", 1920, 1080, 6_000_000, "DOVIWithHDR10");
        Assert.Equal("1080", MediaSelection.PreferredSource([uhd, hd, sd], MediaVersionPreference.FullHD1080)?.Id);
        Assert.Equal("720", MediaSelection.PreferredSource([uhd, hd, sd], MediaVersionPreference.HD720)?.Id);
        Assert.Equal("1080", MediaSelection.PreferredSource([sd, hd], MediaVersionPreference.Uhd4K)?.Id);
        // 没有不超过目标的版本时取最小的一个。
        Assert.Equal("1080", MediaSelection.PreferredSource([uhd, hd], MediaVersionPreference.HD720)?.Id);
        Assert.Equal("dv", MediaSelection.PreferredSource([uhd, dv], MediaVersionPreference.BestDynamicRange)?.Id);
        Assert.Equal(MediaVersionPreference.HD720, MediaVersionPreferenceExtensions.Stored("lowestBitrate"));
        Assert.Equal(MediaVersionPreference.HighestQuality, MediaVersionPreferenceExtensions.Stored("highestQuality"));
    }
}

public class RemoteSubtitleTests
{
    [Fact]
    public void DecodesServerSearchResult()
    {
        var results = ServerJson.Decode<List<RemoteSubtitle>>(
            """[{"Id":"opensubtitles_123","ProviderName":"Open Subtitles","Name":"Movie.2024.1080p","Format":"srt","DownloadCount":42,"IsHashMatch":true,"ThreeLetterISOLanguageName":"chi"}]"""u8);
        Assert.Equal("opensubtitles_123", results[0].Id);
        Assert.True(results[0].IsHashMatch);
        Assert.Equal("chi", results[0].Language);
    }
}

public class SubtitleDecodingTests
{
    /// <summary>服务器原样透传 GBK 编码的 SRT 时按 GB18030 解码，而不是 Latin-1 乱码。</summary>
    [Fact]
    public void DecodesGbkSubtitle()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.Equal("沈家灭门", MediaServerClient.DecodeSubtitleText(Encoding.GetEncoding("gb18030").GetBytes("沈家灭门")));
        Assert.Equal("字幕", MediaServerClient.DecodeSubtitleText(Encoding.UTF8.GetBytes("字幕")));
        Assert.Equal("字幕", MediaServerClient.DecodeSubtitleText([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("字幕")]));
    }

    /// <summary>原盘识别：Jellyfin 的 <c>VideoType</c> / <c>IsoType</c>，字段缺失时按容器与路径。</summary>
    [Fact]
    public void DetectsDiscImages()
    {
        static MediaSourceInfo Source(string fields) => ServerJson.Decode<MediaSourceInfo>(Encoding.UTF8.GetBytes($$"""{"Id":"a",{{fields}}}"""));
        Assert.True(Source("""  "VideoType":"BluRay","Container":"m2ts"  """).IsDiscImage);
        Assert.True(Source("""  "IsoType":"Dvd"  """).IsDiscImage);
        Assert.True(Source("""  "Container":"iso"  """).IsDiscImage);
        Assert.True(Source("""  "Path":"D:\\Movies\\Film\\BDMV"  """).IsDiscImage);
        Assert.True(Source("""  "Path":"/media/Film/BDMV/index.bdmv"  """).IsDiscImage);
        Assert.True(Source("""  "Path":"/media/Film.ISO"  """).IsDiscImage);
        Assert.False(Source("""  "VideoType":"VideoFile","Container":"mkv","Path":"/media/Film.mkv"  """).IsDiscImage);
    }

    /// <summary>杜比视界 Profile（Jellyfin <c>DvProfile</c>、Emby <c>ExtendedVideoSubType</c>）与全景声音轨识别。</summary>
    [Fact]
    public void ParsesDolbyVisionProfileAndAtmos()
    {
        static MediaStreamInfo Stream(string fields) =>
            ServerJson.Decode<MediaStreamInfo>(Encoding.UTF8.GetBytes($$"""{"Index":0,"Type":"Video",{{fields}}}"""));
        Assert.Equal(8, Stream("""  "DvProfile":8  """).DolbyVisionProfile);
        Assert.Equal(8, Stream("""  "ExtendedVideoSubType":"DoviProfile81"  """).DolbyVisionProfile);
        Assert.Equal(7, Stream("""  "ExtendedVideoSubType":"DoviProfile76"  """).DolbyVisionProfile);
        Assert.Equal(5, Stream("""  "ExtendedVideoSubType":"DoviProfile50"  """).DolbyVisionProfile);
        Assert.Null(Stream("""  "ExtendedVideoSubType":"None"  """).DolbyVisionProfile);
        Assert.True(Stream("""  "Profile":"Dolby Digital Plus + Dolby Atmos"  """).IsDolbyAtmos);
        Assert.True(Stream("""  "DisplayTitle":"English EAC3 5.1 Atmos"  """).IsDolbyAtmos);
        Assert.False(Stream("""  "Profile":"Dolby Digital Plus"  """).IsDolbyAtmos);
    }
}
