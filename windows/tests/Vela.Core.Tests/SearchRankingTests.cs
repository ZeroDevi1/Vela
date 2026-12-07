using Vela.Core;

namespace Vela.Core.Tests;

/// <summary>搜索相关度排序的匹配等级。</summary>
public class SearchRankingTests
{
    [Fact]
    public void MatchLevels()
    {
        Assert.Equal(SearchMatch.Exact, SearchRanking.Match("Spider-Man", "spiderman"));
        Assert.Equal(SearchMatch.Exact, SearchRanking.Match("流浪地球", "流浪地球"));
        Assert.Equal(SearchMatch.Phrase, SearchRanking.Match("流浪地球 2", "流浪地球"));
        Assert.Equal(SearchMatch.AllWords, SearchRanking.Match("The Dark Knight Rises", "knight dark"));
        Assert.Null(SearchRanking.Match("Breaking Bad", "zzz"));
    }

    [Fact]
    public void RankingDropsNonMatchesAndKeepsOrderWithinLevel()
    {
        string[] titles = ["Avatar: The Way of Water", "Avatar", "Titanic", "Avatar 3"];
        var ranked = SearchRanking.Rank(titles, "Avatar", title => [title]);
        Assert.Equal(["Avatar", "Avatar: The Way of Water", "Avatar 3"], ranked);
    }
}
