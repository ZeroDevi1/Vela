using System.Text.Json;
using System.Text.Json.Nodes;
using Vela.Core;

namespace Vela.Network.Tests;

/// <summary>「为你推荐」分组标题 / 合并与 Wikidata 获奖作品解析。</summary>
public class DiscoverFeedTests
{
    private static MediaItem Item(string id) => new() { Id = id, ServerId = "s", Name = id, Kind = MediaItemKind.Movie };

    [Fact]
    public void RecommendationTitlesAndMerge()
    {
        var a = new MediaRecommendation("SimilarToRecentlyPlayed", "盗梦空间", [Item("1"), Item("2")]);
        var b = new MediaRecommendation("SimilarToRecentlyPlayed", "盗梦空间", [Item("2"), Item("3")]);
        var c = new MediaRecommendation("HasLikedActor", "  ", [Item("4")]);
        Assert.Equal("因为你看过《盗梦空间》", a.Title);
        Assert.Equal("诺兰 执导", new MediaRecommendation("HasLikedDirector", "诺兰", []).Title);
        var merged = MediaRecommendation.Merged([a, b, c]);
        Assert.Single(merged);
        Assert.Equal(["1", "2", "3"], merged[0].Items.Select(item => item.Id));
    }

    [Fact]
    public void ParsesWikidataBindings()
    {
        var grouped = WikidataAwardsClient.Parse("""
            {"results":{"bindings":[
              {"cat":{"value":"http://www.wikidata.org/entity/Q102427"},"tmdb":{"value":"496243"},"type":{"value":"movie"},"year":{"value":"2019"}},
              {"cat":{"value":"http://www.wikidata.org/entity/Q102427"},"tmdb":{"value":"abc"},"type":{"value":"movie"}},
              {"cat":{"value":"http://www.wikidata.org/entity/Q1255198"},"tmdb":{"value":"1396"},"type":{"value":"tv"}}
            ]}}
            """u8);
        Assert.Equal([new AwardTitleRef(496243, CatalogMediaType.Movie, 2019)], grouped["Q102427"]);
        Assert.Equal(CatalogMediaType.Tv, grouped["Q1255198"][0].MediaType);
    }

    [Fact]
    public void AwardsCatalogHasElevenAwardsWithUniqueCategories()
    {
        Assert.Equal(11, AwardsCatalog.Awards.Count);
        var qids = AwardsCatalog.Awards.SelectMany(award => award.Categories).Select(category => category.Qid).ToList();
        Assert.Equal(qids.Count, qids.Distinct().Count());
    }
}

/// <summary>元数据编辑整份回写：只替换编辑字段，其余字段（演职员、外部 id 等）保持原样；识别结果原样提交。</summary>
public class MetadataEditTests
{
    [Fact]
    public void EditingKeepsUnrelatedFields()
    {
        var json = (JsonObject)JsonNode.Parse("""
            {"Name":"旧标题","ProductionYear":2001,"Genres":["剧情"],
             "Studios":[{"Name":"A","Id":"1"}],"People":[{"Name":"演员"}],"ProviderIds":{"Tmdb":"42"},
             "PremiereDate":"2001-05-01T00:00:00.0000000Z","Overview":"旧简介"}
            """)!;
        var metadata = EditableMetadata.FromJson(json);
        Assert.Equal("旧标题", metadata.Name);
        Assert.Equal(2001, metadata.ProductionYear);
        Assert.NotNull(metadata.PremiereDate);

        (metadata with { Name = "新标题", Genres = ["剧情", "科幻"], Studios = ["A", "B"], Overview = "" }).ApplyTo(json);
        Assert.Equal("新标题", json["Name"]!.GetValue<string>());
        Assert.Equal(["剧情", "科幻"], json["Genres"]!.AsArray().Select(genre => genre!.GetValue<string>()));
        Assert.Equal("1", json["Studios"]![0]!["Id"]!.GetValue<string>());
        Assert.Equal("B", json["Studios"]![1]!["Name"]!.GetValue<string>());
        Assert.Single(json["People"]!.AsArray());
        Assert.Equal("42", json["ProviderIds"]!["Tmdb"]!.GetValue<string>());
        Assert.False(json.ContainsKey("Overview"));
        Assert.Equal("2001-05-01T00:00:00Z", json["PremiereDate"]!.GetValue<string>());
    }

    [Fact]
    public void ParsesRemoteSearchResults()
    {
        var results = MediaServerClient.ParseRemoteSearch(
            """[{"Name":"盗梦空间","ProductionYear":2010,"ProviderIds":{"Tmdb":"27205"},"SearchProviderName":"TheMovieDb","Extra":1}]"""u8.ToArray());
        Assert.Equal("盗梦空间", results[0].Name);
        Assert.Equal(2010, results[0].Year);
        Assert.Equal("27205", results[0].ProviderIds["Tmdb"]);
        Assert.Equal(1, JsonDocument.Parse(results[0].Raw).RootElement.GetProperty("Extra").GetInt32());
    }
}

/// <summary>社区片头 / 片尾标记：解析两个来源，只补充服务器没有的类型。</summary>
public class CommunitySegmentsTests
{
    [Fact]
    public void ParsesTheIntroDb()
    {
        var segments = CommunitySegmentsClient.ParseTheIntroDb(
            """{"tmdb_id":1,"intro":[{"start_ms":30000,"end_ms":90000}],"recap":[],"credits":[{"start_ms":2500000}],"preview":[{"start_ms":10,"end_ms":5}]}"""u8);
        Assert.Equal(
            [new PlaybackSegment(PlaybackSegmentKind.Intro, 30, 90), new PlaybackSegment(PlaybackSegmentKind.Outro, 2500, null)],
            segments);
    }

    [Fact]
    public void ParsesIntroDbRequiresBothEnds()
    {
        Assert.Equal(
            new PlaybackSegment(PlaybackSegmentKind.Intro, 1, 61),
            CommunitySegmentsClient.ParseIntroDb("""{"intro":{"start_ms":1000,"end_ms":61000}}"""u8));
        Assert.Null(CommunitySegmentsClient.ParseIntroDb("""{"intro":{"start_ms":1000}}"""u8));
    }

    [Fact]
    public void ServerSegmentsWin()
    {
        PlaybackSegment[] server = [new(PlaybackSegmentKind.Intro, 10, 70)];
        PlaybackSegment[] community = [new(PlaybackSegmentKind.Intro, 0, 60), new(PlaybackSegmentKind.Outro, 2400, null)];
        Assert.Equal(
            [new PlaybackSegment(PlaybackSegmentKind.Intro, 10, 70), new PlaybackSegment(PlaybackSegmentKind.Outro, 2400, null)],
            PlaybackSegment.Merging(server, community));
    }

    /// <summary>来源不可用时按「没有数据」处理，不抛出，也不影响播放。</summary>
    [Fact]
    public async Task UnavailableSourcesYieldNoSegments()
    {
        var client = new CommunitySegmentsClient(new HttpApiClient(new StubHandler("<html>", 503)));
        Assert.Empty(await client.SegmentsAsync("1", "tt1", 1, 1, TestContext.Current.CancellationToken));
    }
}

/// <summary>Seerr：地址规范化与会话 Cookie 提取。</summary>
public class SeerrClientTests
{
    [Fact]
    public void NormalizesBaseUrl()
    {
        Assert.Equal(new Uri("https://req.example.com"), new SeerrClient(" https://req.example.com/api/v1/ ").BaseUrl);
        Assert.Equal(SeerrErrorKind.InvalidUrl, Assert.Throws<SeerrException>(() => new SeerrClient("ftp://x")).Kind);
    }

    [Fact]
    public async Task SignInExtractsSessionCookie()
    {
        var handler = new StubHandler("{}", headers: new()
        {
            ["Set-Cookie"] = "connect.sid=s%3Aabc.def; Path=/; Expires=Wed, 01 Jan 2027 00:00:00 GMT; HttpOnly"
        });
        var cookie = await new SeerrClient("https://req.example.com", http: new HttpApiClient(handler))
            .SignInAsync("user", "pw", null, TestContext.Current.CancellationToken);
        Assert.Equal("connect.sid=s%3Aabc.def", cookie);
        Assert.Equal("/api/v1/auth/jellyfin", handler.LastUrl?.AbsolutePath);
    }

    [Fact]
    public async Task ExpiredSessionIsReported()
    {
        var client = new SeerrClient("https://req.example.com", "connect.sid=x", new HttpApiClient(new StubHandler("", 401)));
        var error = await Assert.ThrowsAsync<SeerrException>(() => client.CurrentUserAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SeerrErrorKind.SessionExpired, error.Kind);
    }
}

/// <summary>用固定响应替代网络，验证 TMDB 解码与鉴权方式。</summary>
public class TmdbClientTests
{
    private const string V3Key = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task DecodesMixedTrendingAndDropsPeople()
    {
        var handler = new StubHandler("""
            {"page":1,"total_pages":3,"results":[
              {"id":1,"media_type":"movie","title":"电影","release_date":"2024-01-02","poster_path":"/a.jpg","vote_average":7.5},
              {"id":2,"media_type":"tv","name":"剧集","first_air_date":"","vote_average":0},
              {"id":3,"media_type":"person","name":"某人"}
            ]}
            """);
        var page = await new TmdbClient(V3Key, new HttpApiClient(handler))
            .PageAsync(CatalogRequest.Make(CatalogShelf.Day), null, TestContext.Current.CancellationToken);
        Assert.Equal(["movie/1", "tv/2"], page.Results.Select(title => title.Id));
        Assert.Equal(2024, page.Results[0].Year);
        Assert.Null(page.Results[1].Date);
        Assert.Null(page.Results[1].VoteAverage);
        Assert.Equal(3, page.TotalPages);
        Assert.Equal("/3/trending/all/day", handler.LastUrl?.AbsolutePath);
        Assert.Contains("api_key=", handler.LastUrl?.Query);
        Assert.Contains("language=zh-CN", handler.LastUrl?.Query);
    }

    [Fact]
    public async Task TypedListGetsDefaultTypeAndBearerToken()
    {
        var handler = new StubHandler("""{"page":1,"total_pages":1,"results":[{"id":9,"name":"动画"}]}""");
        var token = new string('x', 60);
        var page = await new TmdbClient(token, new HttpApiClient(handler))
            .PageAsync(CatalogRequest.Make(CatalogShelf.AnimationTV), CatalogMediaType.Tv, TestContext.Current.CancellationToken);
        Assert.Equal(CatalogMediaType.Tv, page.Results[0].MediaType);
        Assert.Equal($"Bearer {token}", handler.LastAuthorization);
        Assert.DoesNotContain("api_key", handler.LastUrl?.Query);
    }

    [Fact]
    public async Task DetailReadsExternalIds()
    {
        var handler = new StubHandler("""
            {"id":5,"title":"T","genres":[{"id":18,"name":"剧情"}],"runtime":120,
             "external_ids":{"imdb_id":"tt0000005","tvdb_id":null},
             "credits":{"cast":[{"id":1,"name":"演员","character":"角色","profile_path":"/c.jpg"}]},
             "recommendations":{"results":[{"id":6,"title":"R"}]}}
            """);
        var detail = await new TmdbClient(V3Key, new HttpApiClient(handler))
            .DetailAsync(CatalogMediaType.Movie, 5, TestContext.Current.CancellationToken);
        Assert.Equal("tt0000005", detail.ImdbId);
        Assert.Equal("剧情", detail.Genres[0].Name);
        Assert.Equal("角色", detail.Cast[0].Character);
        Assert.Equal(CatalogMediaType.Movie, detail.Recommendations[0].MediaType);
    }

    [Fact]
    public async Task MissingKeyFailsFast()
    {
        var handler = new StubHandler("{}");
        var error = await Assert.ThrowsAsync<TmdbException>(() =>
            new TmdbClient("  ", new HttpApiClient(handler)).GenresAsync(CatalogMediaType.Movie, TestContext.Current.CancellationToken));
        Assert.Equal(TmdbErrorKind.MissingKey, error.Kind);
        Assert.Null(handler.LastUrl);
    }

    [Fact]
    public async Task InvalidKeyIsReported()
    {
        var error = await Assert.ThrowsAsync<TmdbException>(() =>
            new TmdbClient(V3Key, new HttpApiClient(new StubHandler("{}", 401))).GenresAsync(CatalogMediaType.Movie, TestContext.Current.CancellationToken));
        Assert.Equal(TmdbErrorKind.InvalidKey, error.Kind);
    }
}

public class MoviePilotParsingTests
{
    private static SubscriptionRecord? Parse(string json) => MoviePilotClient.ParseSubscription(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void NormalizesBaseUrl()
    {
        Assert.Equal(new Uri("https://mp.example.com"), MoviePilotClient.Normalize("https://mp.example.com/api/v1/"));
        Assert.Null(MoviePilotClient.Normalize("ftp://mp.example.com"));
        Assert.Null(MoviePilotClient.Normalize("https://user:pw@mp.example.com"));
    }

    [Fact]
    public void ParsesMixedTypeSubscriptionRow()
    {
        var record = Parse("""{"id":"12","name":"剧","type":"电视剧","season":2,"tmdbid":"99","state":"R","total_episode":0}""");
        Assert.Equal(12, record?.Id);
        Assert.Equal(2, record?.Season);
        Assert.Equal(99, record?.TmdbId);
        Assert.Null(record?.TotalEpisodes);
        Assert.Null(Parse("""{"name":"无 id"}"""));
    }

    [Fact]
    public void MovieHasNoSeason()
    {
        var record = Parse("""{"id":1,"type":"电影","season":1,"tmdbid":5}""");
        Assert.Equal(CatalogMediaType.Movie, record?.MediaType);
        Assert.Null(record?.Season);
    }
}

public class MoviePilotLoginTests
{
    private static MoviePilotClient Client(StubHandler handler) => new("https://mp.example.com", http: new HttpApiClient(handler));

    /// <summary>后端开启二次验证时登录返回 401 +「需要二次验证」，不能误报成密码错误。</summary>
    [Fact]
    public async Task MfaRequiredIsNotReportedAsWrongPassword()
    {
        var handler = new StubHandler("""{"detail":"需要二次验证","mfa_methods":["otp"]}""", 401, new() { ["X-MFA-Required"] = "true" });
        var error = await Assert.ThrowsAsync<MoviePilotException>(() => Client(handler).LoginAsync("u", "p", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(MoviePilotErrorKind.MfaRequired, error.Kind);
    }

    [Fact]
    public async Task WrongPasswordUsesBackendDetail()
    {
        var handler = new StubHandler("""{"detail":"用户名或密码错误"}""", 401);
        var error = await Assert.ThrowsAsync<MoviePilotException>(() => Client(handler).LoginAsync("u", "p", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("用户名或密码错误", error.Message);
    }

    [Fact]
    public async Task LoginReturnsAccessToken()
    {
        var handler = new StubHandler("""{"access_token":"abc","token_type":"bearer"}""");
        Assert.Equal("abc", await Client(handler).LoginAsync("u", "p", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("/api/v1/login/access-token", handler.LastUrl?.AbsolutePath);
    }

    /// <summary>未登录时访问需要授权的接口直接失败，不发请求。</summary>
    [Fact]
    public async Task AuthorizedCallWithoutTokenFailsFast()
    {
        var handler = new StubHandler("[]");
        var error = await Assert.ThrowsAsync<MoviePilotException>(() => Client(handler).SubscriptionsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(MoviePilotErrorKind.LoginRequired, error.Kind);
        Assert.Null(handler.LastUrl);
    }

    [Fact]
    public void ErrorDetailReadsStringAndValidationList()
    {
        Assert.Equal("无权限", MoviePilotClient.ErrorDetail("""{"detail":"无权限"}"""u8));
        Assert.Equal("缺少 tmdbid；类型错误", MoviePilotClient.ErrorDetail("""{"detail":[{"msg":"缺少 tmdbid"},{"msg":"类型错误"}]}"""u8));
        Assert.Null(MoviePilotClient.ErrorDetail("<html>"u8));
    }
}

public class TraktClientTests
{
    /// <summary>设备码轮询用状态码表达进度：400 为等待确认，不是错误。</summary>
    [Theory]
    [InlineData(400, TraktErrorKind.Pending)]
    [InlineData(429, TraktErrorKind.SlowDown)]
    [InlineData(410, TraktErrorKind.Expired)]
    [InlineData(418, TraktErrorKind.Denied)]
    [InlineData(500, TraktErrorKind.Http)]
    public async Task PollMapsStatusCodes(int status, TraktErrorKind expected)
    {
        var client = new TraktClient("id", "secret", new HttpApiClient(new StubHandler("", status)));
        var error = await Assert.ThrowsAsync<TraktException>(() => client.PollTokenAsync("code", TestContext.Current.CancellationToken));
        Assert.Equal(expected, error.Kind);
    }

    [Fact]
    public async Task PollReturnsTokens()
    {
        var client = new TraktClient("id", "secret", new HttpApiClient(new StubHandler("""{"access_token":"a","refresh_token":"r","expires_in":3600}""")));
        var tokens = await client.PollTokenAsync("code", TestContext.Current.CancellationToken);
        Assert.Equal("a", tokens.AccessToken);
        Assert.False(tokens.IsExpired);
    }
}
