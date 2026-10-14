using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class CatalogServiceTests : TemporaryDirectoryTest
{
    private static FederatedSearchSource Source(string id, Func<HttpRequestMessage, (int Status, string Body)> route) => new(
        id, $"Server {id}",
        new MediaServerClient(id, new Uri($"https://{id}.test"), MediaServerKind.Jellyfin, "u", "tok", new ClientIdentity("PC", "dev", "1"),
            new HttpApiClient(new RouteHandler(route))));

    private static (int, string) Items(params string[] items) => (200, $$"""{"Items":[{{string.Join(',', items)}}],"TotalRecordCount":{{items.Length}}}""");

    [Fact]
    public async Task MatchKeepsOnlyVerifiedItemsActiveServerFirstAndReportsFailures()
    {
        // 服务器忽略了 AnyProviderIdEquals：返回的同名条目与剧集必须被逐条核对掉。
        var other = Source("a", _ => Items(
            """{"Id":"1","Name":"Dune","Type":"Movie","ProviderIds":{"Tmdb":"438631"}}""",
            """{"Id":"2","Name":"Dune","Type":"Movie","ProviderIds":{"Tmdb":"841"}}""",
            """{"Id":"3","Name":"Dune","Type":"Series","ProviderIds":{"Tmdb":"438631"}}"""));
        var active = Source("b", _ => Items("""{"Id":"9","Name":"沙丘","Type":"Movie","ProviderIds":{"Imdb":"TT1160419"}}"""));
        var broken = Source("c", _ => (500, "boom"));

        var result = await CatalogService.MatchAsync(
            new CatalogIdentity(CatalogMediaType.Movie, 438631, "tt1160419"), [other, broken, active], "b", TestContext.Current.CancellationToken);

        Assert.Equal(["b/9", "a/1"], result.Matches.Select(match => $"{match.ServerId}/{match.Item.Id}"));
        Assert.Equal("Server c", Assert.Single(result.Failures).ServerName);
    }

    [Fact]
    public async Task MatchSendsProviderQueryForSeries()
    {
        string? query = null;
        var source = Source("a", request =>
        {
            query = Uri.UnescapeDataString(request.RequestUri!.Query);
            return Items();
        });

        var result = await CatalogService.MatchAsync(new CatalogIdentity(CatalogMediaType.Tv, 1399), [source], null, TestContext.Current.CancellationToken);

        Assert.Empty(result.Matches);
        Assert.Empty(result.Failures);
        Assert.Contains("AnyProviderIdEquals=Tmdb.1399", query);
        Assert.Contains("IncludeItemTypes=Series", query);
    }

    [Fact]
    public async Task FederatedResumeMergesByLastPlayedAndSkipsFailures()
    {
        var a = Source("a", _ => Items("""{"Id":"1","Name":"Old","Type":"Movie","UserData":{"LastPlayedDate":"2026-01-01T00:00:00Z"}}"""));
        var b = Source("b", _ => Items("""{"Id":"2","Name":"New","Type":"Movie","UserData":{"LastPlayedDate":"2026-05-01T00:00:00Z"}}"""));
        var broken = Source("c", _ => (500, "boom"));

        var merged = await CatalogService.FederatedResumeAsync([a, broken, b], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["2", "1"], merged.Select(match => match.Item.Id));
    }

    [Fact]
    public void CredentialIsStoredTrimmedAndClearedWithBlank()
    {
        var store = new ProtectedDataStore(Path.Combine(Root, "credentials"), "test.connections");
        var service = new CatalogService(store);
        Assert.False(service.IsConfigured);

        service.SetCredential("  0123456789abcdef0123456789abcdef \n");
        Assert.True(service.IsConfigured);
        Assert.NotNull(service.Client);
        Assert.Equal("0123456789abcdef0123456789abcdef", new CatalogService(store).UserCredential);

        service.SetCredential(" ");
        Assert.Null(service.Client);
        Assert.False(new CatalogService(store).IsConfigured);
    }
}
