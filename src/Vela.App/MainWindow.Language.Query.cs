using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
namespace Vela.App;
public sealed partial class MainWindow
{
    private static readonly IReadOnlyDictionary<string, string> QueryTypeKeys = new Dictionary<string, string> { [""] = "QueryAllTypes", ["Movie,Series,Episode"] = "QueryVideos", ["Movie"] = "QueryMovies", ["Series"] = "QuerySeries", ["Episode"] = "QueryEpisodes", ["Audio"] = "QuerySongs", ["MusicAlbum"] = "QueryAlbums", ["MusicArtist"] = "QueryArtists", ["Book"] = "QueryBooks", ["AudioBook"] = "QueryAudiobooks" };
    private static readonly IReadOnlyDictionary<string, string> QuerySortKeys = new Dictionary<string, string> { ["SortName"] = "SortNameLabel", ["DateCreated"] = "SortAdded", ["PremiereDate"] = "SortReleased", ["ProductionYear"] = "SortYear", ["CommunityRating"] = "SortCommunity", ["CriticRating"] = "SortCritic", ["DatePlayed"] = "SortPlayed", ["PlayCount"] = "SortPlayCount", ["OfficialRating"] = "SortOfficial", ["Runtime"] = "SortRuntime", ["Random"] = "SortRandom", ["IndexNumber"] = "SortIndex" };
    private static readonly string[] QueryLanguageKeys = QueryTypeKeys.Values.Concat(QuerySortKeys.Values).Concat(new[] { "SortAscending", "SortDescending", "QueryFilters", "QueryTypeAccessibility", "QuerySortAccessibility", "FilterGenre", "FilterGenreHint", "FilterTag", "FilterTagHint", "FilterYear", "FilterAny", "FilterWatch", "FilterAll", "FilterPlayed", "FilterUnplayed", "FilterInProgress", "FilterAggregateHint", "FilterTmdb", "FilterDouban", "FilterSources", "FilterSelectAll", "FilterSelectNone", "FilterApply", "FilterReset", "FilterIntegerYear", "FilterGenreSummary", "FilterTagSummary", "FilterYearSummary" }).ToArray();
    private string QueryMediaTypeLabel(string type) => QueryTypeKeys.TryGetValue(type, out var key) ? InterfaceText(key, MediaCard.TypeLabel(type)) : MediaCard.TypeLabel(type);
    private void ApplyQueryLanguage(IReadOnlyDictionary<string, string> text)
    {
        var wasSyncing = _syncingQuery;
        _syncingQuery = true;
        try
        {
            foreach (var item in BrowseTypeChoice.Items.OfType<ComboBoxItem>())
                if (QueryTypeKeys.TryGetValue(item.Tag as string ?? "", out var key)) item.Content = text[key];
                else item.Content = string.Join(" / ", (item.Tag as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(QueryMediaTypeLabel));
            foreach (var item in SortChoice.Items.OfType<ComboBoxItem>())
                if (QuerySortKeys.TryGetValue(item.Tag as string ?? "", out var key)) item.Content = text[key];
            QueryFiltersButton.Content = text["QueryFilters"];
            SortDirectionButton.Content = text[_location.Query.Descending ? "SortDescending" : "SortAscending"];
            AutomationProperties.SetName(BrowseTypeChoice, text["QueryTypeAccessibility"]);
            AutomationProperties.SetName(SortChoice, text["QuerySortAccessibility"]);
        }
        finally { _syncingQuery = wasSyncing; }
    }
}
