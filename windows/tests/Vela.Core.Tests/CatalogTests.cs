using Vela.Core;

namespace Vela.Core.Tests;

public class CatalogRequestTests
{
    /// <summary>2026-09。</summary>
    private static readonly DateTimeOffset Today = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000);

    [Fact]
    public void TrendingIgnoresFilter()
    {
        var request = CatalogRequest.Make(CatalogShelf.Day, new CatalogFilter(GenreId: 18), page: 2);
        Assert.Equal("trending/all/day", request.Path);
        Assert.Equal(new Dictionary<string, string> { ["page"] = "2" }, request.Parameters);
    }

    [Fact]
    public void ListShelfWithoutFilterUsesListEndpoint()
    {
        Assert.Equal("movie/top_rated", CatalogRequest.Make(CatalogShelf.TopMovies).Path);
    }

    [Fact]
    public void TopRatedWithGenreBecomesDiscoverByRating()
    {
        var request = CatalogRequest.Make(CatalogShelf.TopMovies, new CatalogFilter(GenreId: 18, Year: 2020));
        Assert.Equal("discover/movie", request.Path);
        Assert.Equal("vote_average.desc", request.Parameters["sort_by"]);
        Assert.Equal("300", request.Parameters["vote_count.gte"]);
        Assert.Equal("18", request.Parameters["with_genres"]);
        Assert.Equal("2020", request.Parameters["primary_release_year"]);
    }

    [Fact]
    public void AnimationKeepsGenreWhenFiltering()
    {
        var request = CatalogRequest.Make(CatalogShelf.AnimationTV, new CatalogFilter(GenreId: 10765, Sort: CatalogSort.Newest));
        Assert.Equal("discover/tv", request.Path);
        Assert.Equal("16,10765", request.Parameters["with_genres"]);
        Assert.Equal("first_air_date.desc", request.Parameters["sort_by"]);
    }

    [Fact]
    public void PageIsClamped()
    {
        Assert.Equal("500", CatalogRequest.Make(CatalogShelf.PopularTV, page: 900).Parameters["page"]);
        Assert.Equal("1", CatalogRequest.Make(CatalogShelf.PopularTV, page: 0).Parameters["page"]);
    }

    [Fact]
    public void RecentTopUsesRelativeDate()
    {
        var request = CatalogRequest.Make(CatalogShelf.RecentTop, today: Today);
        Assert.StartsWith("2023-", request.Parameters["primary_release_date.gte"]);
    }

    [Fact]
    public void TitleYearAndImage()
    {
        var title = new CatalogTitle { TmdbId = 1, MediaType = CatalogMediaType.Movie, Title = "A", PosterPath = "/p.jpg", Date = "2019-05-01" };
        Assert.Equal(2019, title.Year);
        Assert.Equal("https://image.tmdb.org/t/p/w342/p.jpg", CatalogImage.Url(title.PosterPath, CatalogImageSize.Poster)?.AbsoluteUri);
        Assert.Null(CatalogImage.Url(null, CatalogImageSize.Poster));
    }

    [Fact]
    public void EveryCategoryHasShelves()
    {
        foreach (var category in Enum.GetValues<CatalogCategory>())
        {
            Assert.NotEmpty(category.Shelves());
        }
    }
}

public class CatalogIdentityTests
{
    private static MediaItem Item(MediaItemKind kind, Dictionary<string, string> ids) =>
        new() { Id = "x", ServerId = "s", Name = "同名", Kind = kind, ProviderIds = ids };

    [Fact]
    public void MatchesByTmdbOrImdb()
    {
        var identity = new CatalogIdentity(CatalogMediaType.Movie, 42, "tt0042");
        Assert.True(identity.Matches(Item(MediaItemKind.Movie, new() { ["tmdb"] = "42" })));
        Assert.True(identity.Matches(Item(MediaItemKind.Movie, new() { ["imdb"] = "TT0042" })));
        Assert.Equal(["Tmdb.42", "Imdb.tt0042"], identity.ProviderQuery);
    }

    [Fact]
    public void RejectsWrongTypeOrMissingIds()
    {
        var identity = new CatalogIdentity(CatalogMediaType.Tv, 42);
        Assert.False(identity.Matches(Item(MediaItemKind.Movie, new() { ["tmdb"] = "42" })));
        Assert.False(identity.Matches(Item(MediaItemKind.Series, [])));
        Assert.False(identity.Matches(Item(MediaItemKind.Series, new() { ["tmdb"] = "43" })));
        Assert.True(identity.Matches(Item(MediaItemKind.Series, new() { ["tmdb"] = "42" })));
    }

    [Fact]
    public void EmptyImdbIsIgnored()
    {
        Assert.Equal(["Tmdb.1"], new CatalogIdentity(CatalogMediaType.Movie, 1, "").ProviderQuery);
    }
}
