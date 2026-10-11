using Vela.Core;

namespace Vela.Core.Tests;

public class MediaItemMergerTests
{
    private static MediaItem Movie(string id, string? tmdb = null, string? imdb = null, bool played = false, string server = "s")
    {
        var ids = new Dictionary<string, string>();
        if (tmdb is not null) ids["tmdb"] = tmdb;
        if (imdb is not null) ids["imdb"] = imdb;
        return new MediaItem { Id = id, ServerId = server, Name = $"Movie {id}", Kind = MediaItemKind.Movie, IsPlayed = played, ProviderIds = ids };
    }

    [Fact]
    public void MergesSameTmdbKeepingFirstPosition()
    {
        var merged = MediaItemMerger.Merge([Movie("a", tmdb: "1"), Movie("b", tmdb: "2"), Movie("c", tmdb: "1", played: true)]);
        Assert.Equal(["a", "b"], merged.Select(item => item.Id));
        Assert.Equal(["c"], merged[0].MergedItemIds);
        Assert.Equal(2, merged[0].VersionCount);
        Assert.True(merged[0].IsPlayed);
    }

    [Fact]
    public void FallsBackToImdb()
    {
        Assert.Single(MediaItemMerger.Merge([Movie("a", imdb: "tt1"), Movie("b", imdb: "tt1")]));
    }

    [Fact]
    public void ItemsWithoutIdsAreKept()
    {
        Assert.Equal(2, MediaItemMerger.Merge([Movie("a"), Movie("b")]).Count);
    }

    [Fact]
    public void SeriesAreNeverMerged()
    {
        var ids = new Dictionary<string, string> { ["tmdb"] = "9" };
        var series = new MediaItem { Id = "x", ServerId = "s", Name = "S", Kind = MediaItemKind.Series, ProviderIds = ids };
        Assert.Equal(2, MediaItemMerger.Merge([series, series with { Id = "y" }]).Count);
    }

    [Fact]
    public void DifferentServersStaySeparate()
    {
        Assert.Equal(2, MediaItemMerger.Merge([Movie("a", tmdb: "1", server: "s1"), Movie("b", tmdb: "1", server: "s2")]).Count);
    }

    [Fact]
    public void DuplicatePagesAreIdempotent()
    {
        var once = MediaItemMerger.Merge([Movie("a", tmdb: "1"), Movie("c", tmdb: "1")]);
        var twice = MediaItemMerger.Merge([.. once, Movie("c", tmdb: "1")]);
        Assert.Equal(["c"], twice[0].MergedItemIds);
    }

    [Fact]
    public void ServerVersionsCount()
    {
        Assert.Equal(3, (Movie("a", tmdb: "1") with { MediaSourceCount = 3 }).VersionCount);
    }
}
