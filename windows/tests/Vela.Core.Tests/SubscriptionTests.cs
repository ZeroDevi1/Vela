using Vela.Core;

namespace Vela.Core.Tests;

public class CalendarRulesTests
{
    /// <summary>2026-10-05 是周一。</summary>
    private static readonly DateOnly Monday = new(2026, 10, 5);

    [Fact]
    public void BangumiWeekdayMapsWithinNextSevenDays()
    {
        Assert.Equal(Monday, CalendarRules.NextDate(1, Monday));
        Assert.Equal(Monday.AddDays(6), CalendarRules.NextDate(7, Monday));
        Assert.Null(CalendarRules.NextDate(0, Monday));
    }

    [Fact]
    public void ParsesDayAndWindow()
    {
        var day = Assert.NotNull(CalendarRules.Day("2026-10-01T00:00:00"));
        Assert.True(CalendarRules.IsInWindow(day, Monday));
        var old = Assert.NotNull(CalendarRules.Day("2026-09-20"));
        Assert.False(CalendarRules.IsInWindow(old, Monday));
        Assert.Null(CalendarRules.Day("2026"));
    }

    [Fact]
    public void SubscriptionTypeAndCatalog()
    {
        Assert.Equal(CatalogMediaType.Tv, SubscriptionRecord.MediaTypeFromMoviePilot("电视剧"));
        Assert.Null(SubscriptionRecord.MediaTypeFromMoviePilot("其他"));
        var record = new SubscriptionRecord { Id = 3, Name = "剧", MediaType = CatalogMediaType.Tv, Season = 2, TmdbId = 99, Year = "2024", State = "R" };
        Assert.Equal("tv/99", record.CatalogTitle?.Id);
        Assert.Equal("订阅中", record.StateText);
        Assert.Null(new SubscriptionRecord { Id = 4, Name = "x" }.CatalogTitle);
    }

    [Fact]
    public void EpisodeLabel()
    {
        var entry = new CalendarEntry { Id = "a", Title = "T", Date = Monday, Season = 1, Episode = 5, EpisodeName = "名" };
        Assert.Equal("S01E05 · 名", entry.EpisodeLabel);
    }
}

public class TraktScrobbleTests
{
    private static MediaItem Item(string id, MediaItemKind kind, Dictionary<string, string> ids) =>
        new() { Id = id, ServerId = "s", Name = "N", Kind = kind, ProviderIds = ids };

    [Fact]
    public void MovieUsesTmdbAndImdb()
    {
        var item = Item("1", MediaItemKind.Movie, new() { ["tmdb"] = "10", ["imdb"] = "tt1", ["douban"] = "x" });
        var ids = TraktScrobble.Body(item)!["movie"]["ids"];
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "10", ["imdb"] = "tt1" }, ids);
    }

    [Fact]
    public void EpisodeUsesOwnIdsAndSkipsWhenMissing()
    {
        var ids = TraktScrobble.Body(Item("2", MediaItemKind.Episode, new() { ["tvdb"] = "99" }))!["episode"]["ids"];
        Assert.Equal(new Dictionary<string, string> { ["tvdb"] = "99" }, ids);
        Assert.Null(TraktScrobble.Body(Item("3", MediaItemKind.Episode, [])));
    }

    [Fact]
    public void ProgressClamps()
    {
        Assert.Equal(50, TraktScrobble.Progress(50, 100));
        Assert.Equal(100, TraktScrobble.Progress(150, 100));
        Assert.Equal(0, TraktScrobble.Progress(5, 0));
    }
}
