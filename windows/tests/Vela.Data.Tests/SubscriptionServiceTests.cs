using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class SubscriptionServiceTests : TemporaryDirectoryTest
{
    private const string Subscriptions = """[{"id":7,"name":"沙丘","type":"电影","tmdbid":438631},{"id":8,"name":"三体","type":"电视剧","tmdbid":108545,"season":1}]""";

    private ProtectedDataStore Store => new(Path.Combine(Root, "credentials"), "test.connections");
    private PreferencesStore Preferences { get; }

    public SubscriptionServiceTests() => Preferences = new PreferencesStore(Path.Combine(Root, "preferences.json"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionService Service(RouteHandler handler) => new(Preferences, Store, new HttpApiClient(handler));

    [Fact]
    public async Task ConnectNormalizesUrlAndPersistsAcrossInstances()
    {
        var handler = new RouteHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/login/access-token" => (200, """{"access_token":"t1"}"""),
            _ => (200, "[]")
        });
        var service = Service(handler);

        await service.ConnectAsync("https://mp.test/api/v1/", " admin ", "pw", cancellationToken: Token);

        Assert.True(service.IsConnected);
        Assert.Equal("admin", service.Username);
        var reloaded = Service(handler);
        Assert.True(reloaded.IsConnected);
        Assert.Equal(service.Url, reloaded.Url);
        Assert.DoesNotContain("/api/v1", reloaded.Url);

        reloaded.Disconnect();
        Assert.False(Service(handler).IsConnected);
    }

    [Fact]
    public async Task ExpiredTokenIsRenewedOnceWithSavedPassword()
    {
        var logins = 0;
        var expired = false;
        var handler = new RouteHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/login/access-token") return (200, $$"""{"access_token":"t{{++logins}}"}""");
            // 连接时得到的 t1 之后过期，重新登录得到的 t2 有效。
            var token = request.Headers.Authorization?.Parameter;
            return !expired || token == "t2" ? (200, Subscriptions) : (401, "{}");
        });
        var service = Service(handler);
        await service.ConnectAsync("https://mp.test", "admin", "pw", cancellationToken: Token);
        expired = true;

        var records = await Service(handler).SubscriptionsAsync(Token);

        Assert.Equal(2, records.Count);
        Assert.Equal(2, logins);
    }

    [Fact]
    public async Task OtpConnectionDoesNotStorePasswordSoExpiryRequiresReconnect()
    {
        var expired = false;
        var handler = new RouteHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/login/access-token"
            ? (200, """{"access_token":"t1"}""")
            : expired ? (401, "{}") : (200, "[]"));
        var service = Service(handler);
        await service.ConnectAsync("https://mp.test", "admin", "pw", "123456", Token);
        expired = true;

        var error = await Assert.ThrowsAsync<MoviePilotException>(() => service.SubscriptionsAsync(Token));
        Assert.Equal(MoviePilotErrorKind.LoginRequired, error.Kind);
    }

    [Fact]
    public async Task UnsubscribeOnlyRemovesSingleExactMatch()
    {
        var deletes = new List<string>();
        var rows = Subscriptions;
        var handler = new RouteHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/login/access-token") return (200, """{"access_token":"t1"}""");
            if (request.Method == HttpMethod.Delete)
            {
                deletes.Add(request.RequestUri.AbsolutePath);
                return (200, """{"success":true}""");
            }
            return (200, rows);
        });
        var service = Service(handler);
        await service.ConnectAsync("https://mp.test", "admin", "pw", cancellationToken: Token);
        var series = new CatalogTitle { TmdbId = 108545, MediaType = CatalogMediaType.Tv, Title = "三体" };

        Assert.Equal([1], await service.SubscribedSeasonsAsync(series, Token));
        await service.SetSubscriptionAsync(series, 1, subscribed: false, Token);
        Assert.Equal(["/api/v1/subscribe/8"], deletes);

        // 服务端出现了重复的同季订阅：不猜删哪条。
        rows = """[{"id":8,"type":"电视剧","tmdbid":108545,"season":1},{"id":9,"type":"电视剧","tmdbid":108545,"season":1}]""";
        await Assert.ThrowsAsync<MoviePilotException>(() => service.SetSubscriptionAsync(series, 1, subscribed: false, Token));
        service.AllowsRemoval = false;
        await Assert.ThrowsAsync<MoviePilotException>(() => service.SetSubscriptionAsync(series, 1, subscribed: false, Token));
        Assert.Single(deletes);
    }

    [Fact]
    public async Task CalendarFallsBackToBangumiWhenMoviePilotFails()
    {
        var handler = new RouteHandler(request => request.RequestUri!.Host switch
        {
            "api.bgm.tv" => (200, """[{"weekday":{"id":3},"items":[{"id":42,"name":"Frieren","name_cn":"葬送的芙莉莲"}]}]"""),
            _ when request.RequestUri.AbsolutePath == "/api/v1/login/access-token" => (200, """{"access_token":"t1"}"""),
            _ => (500, "{}")
        });
        var service = Service(handler);
        // 连接时的确认请求也会失败，直接写入已连接状态的前提：先用可用的桩连接。
        await Service(new RouteHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/login/access-token"
            ? (200, """{"access_token":"t1"}""") : (200, "[]"))).ConnectAsync("https://mp.test", "admin", "pw", cancellationToken: Token);
        service = Service(handler);

        // 2026-10-14 为周三。
        var feed = await service.CalendarAsync(new DateOnly(2026, 10, 14), Token);

        Assert.Equal("Bangumi", feed.Source);
        Assert.NotNull(feed.Warning);
        var entry = Assert.Single(feed.Entries);
        Assert.Equal("葬送的芙莉莲", entry.Title);
        Assert.Equal(new DateOnly(2026, 10, 14), entry.Date);
    }

    [Fact]
    public async Task SeriesCalendarKeepsEpisodesInsideWindow()
    {
        var handler = new RouteHandler(_ => (200, """
            [{"episode_number":1,"name":"开端","air_date":"2026-09-01"},
             {"episode_number":2,"name":"相遇","air_date":"2026-10-10"},
             {"episode_number":3,"air_date":"2026-11-30"}]
            """));
        var record = new SubscriptionRecord { Id = 8, Name = "三体", MediaType = CatalogMediaType.Tv, TmdbId = 108545, Season = 1 };

        var entries = await SubscriptionService.Entries(
            record, new MoviePilotClient("https://mp.test", "t", new HttpApiClient(handler)), new DateOnly(2026, 10, 14), Token);

        var entry = Assert.Single(entries);
        Assert.Equal("S01E02 · 相遇", entry.EpisodeLabel);
    }
}

public class SeerrServiceTests : TemporaryDirectoryTest
{
    [Fact]
    public async Task ConnectionsSurviveReloadAndSharedSessionIsKept()
    {
        var preferencesPath = Path.Combine(Root, "preferences.json");
        var store = new ProtectedDataStore(Path.Combine(Root, "credentials"), "test.connections");
        var handler = new RouteHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/status" => (200, """{"version":"2.1.0"}"""),
            "/api/v1/auth/me" => (200, """{"id":3,"displayName":"me"}"""),
            _ => (200, "{}")
        });
        var http = new HttpApiClient(new CookieHandler(handler));
        var service = new SeerrService(new PreferencesStore(preferencesPath), store, http);

        await service.ConnectAsync("srv-a", "https://seerr.test/", "user", "pw", "http://media.test", TestContext.Current.CancellationToken);
        await service.ConnectAsync("srv-b", "https://seerr.test", "user", "pw", "http://media.test", TestContext.Current.CancellationToken);

        var reloaded = new SeerrService(new PreferencesStore(preferencesPath), store, http);
        Assert.Equal("2.1.0", reloaded.Connection("srv-a")?.Version);
        reloaded.Disconnect("srv-a");
        // 同一 Seerr 仍被 srv-b 使用：会话保留。
        Assert.NotNull(reloaded.Client("srv-b"));
        Assert.Null(reloaded.Client("srv-a"));
        Assert.Null(new SeerrService(new PreferencesStore(preferencesPath), store, http).Connection("srv-a"));
    }

    /// <summary>登录接口返回会话 Cookie。</summary>
    private sealed class CookieHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/v1/auth/", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
            {
                response.Headers.Add("Set-Cookie", "connect.sid=s%3Aabc; Path=/; HttpOnly");
            }
            return response;
        }
    }
}

public class TraktServiceTests : TemporaryDirectoryTest
{
    [Fact]
    public void StoredTokensMeanConnectedAndDisconnectClearsThem()
    {
        var store = new ProtectedDataStore(Path.Combine(Root, "credentials"), "test.connections");
        var preferences = new PreferencesStore(null);
        store.Set("trakt.tokens", System.Text.Json.JsonSerializer.Serialize(new TraktTokens("a", "r", DateTimeOffset.UtcNow.AddDays(1))));
        var service = new TraktService(preferences, store, _ => { });
        Assert.True(service.IsConnected);
        Assert.False(service.HasCredentials);

        service.SaveCredentials(" id ", " secret ");
        Assert.True(service.HasCredentials);
        Assert.Equal("id", new TraktService(preferences, store, _ => { }).ClientId);

        service.Disconnect();
        Assert.False(new TraktService(preferences, store, _ => { }).IsConnected);
    }

    [Fact]
    public void CorruptTokensAreTreatedAsDisconnected()
    {
        var store = new ProtectedDataStore(Path.Combine(Root, "credentials"), "test.connections");
        store.Set("trakt.tokens", "not json");
        Assert.False(new TraktService(new PreferencesStore(null), store, _ => { }).IsConnected);
    }
}
