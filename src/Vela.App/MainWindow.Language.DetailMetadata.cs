namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] DetailMetadataLanguageKeys = ["DetailTitleFormat", "DetailMinutes", "DetailRating", "DetailPremiere", "DetailStudios", "DetailListSeparator", "DetailCrew", "DetailDirector", "DetailWriter", "DetailArtists", "DetailAlbum", "DetailSeries", "DetailStatus", "DetailSize", "DetailBitrate", "DetailChannels", "DetailSourceFormat", "DetailExternalTrack", "DetailSpecials", "DetailSeasonNumber", "DetailTypeMovie", "DetailTypeSeries", "DetailTypeSeason", "DetailTypeEpisode", "DetailTypeCollectionFolder", "DetailTypeFolder", "DetailTypeAudio", "DetailTypeMusicAlbum", "DetailTypeMusicArtist", "DetailTypePlaylist", "DetailTypeAudioBook", "DetailTypeBook", "DetailTypeVideo", "DetailTypePerson"];
    private static readonly HashSet<string> DetailMediaTypes = ["Movie", "Series", "Season", "Episode", "CollectionFolder", "Folder", "Audio", "MusicAlbum", "MusicArtist", "Playlist", "AudioBook", "Book", "Video", "Person"];

    private string DetailTypeLabel(string type) => DetailMediaTypes.Contains(type)
        ? InterfaceText("DetailType" + type, MediaCard.TypeLabel(type)) : type;

    private string DetailSeasonLabel(int index) => index == 0 ? InterfaceText("DetailSpecials", "特别篇")
        : FormatInterfaceText("DetailSeasonNumber", "第 {0} 季", index);
}