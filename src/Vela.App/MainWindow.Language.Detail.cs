namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] DetailLanguageKeys = ["DetailUnfavorite", "DetailFavorite", "DetailMarkUnplayed", "DetailMarkPlayed", "DetailSelectSeason", "DetailBrowseEpisodes", "DetailNoResume", "DetailPlayAll", "DetailResume", "DetailPlay", "DetailNoOverview", "DetailFavorited", "DetailPlayed", "DetailCredits", "DetailRelated", "DetailNoRelated", "DetailSeasons", "DetailTracks", "DetailPlaylistItems", "DetailEpisodes", "DetailNoContent", "DetailEpisodeCount", "DetailLastPosition", "DetailRead", "DetailMore", "DetailDownload", "DetailAddPlaylist", "DetailAddCollection", "DetailRefresh", "DetailWriteMismatch", "DetailRefreshFailed", "DetailWriteUnconfirmed"];
    private void ApplyDetailLanguage(IReadOnlyDictionary<string, string> text)
    {
        ReadButton.Content = text["DetailRead"];
        DetailMoreButton.Content = text["DetailMore"];
        DetailDownloadButton.Content = text["DetailDownload"];
        DetailPlaylistButton.Content = text["DetailAddPlaylist"];
        DetailCollectionButton.Content = text["DetailAddCollection"];
        DetailRefreshButton.Content = text["DetailRefresh"];
    }
}