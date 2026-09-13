namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] DetailMetadataLanguageKeys = ["DetailTitleFormat", "DetailMinutes", "DetailRating", "DetailPremiere", "DetailStudios", "DetailListSeparator", "DetailCrew", "DetailDirector", "DetailWriter", "DetailArtists", "DetailAlbum", "DetailSeries", "DetailStatus", "DetailSize", "DetailBitrate", "DetailChannels", "DetailSourceFormat", "DetailExternalTrack", "DetailSpecials", "DetailSeasonNumber", "DetailTypeMovie 电影 Movie", "DetailTypeSeries 剧集 Series", "DetailTypeSeason 季 Season", "DetailTypeEpisode 单集 Episode", "DetailTypeCollectionFolder 媒体库 Library", "DetailTypeFolder 文件夹 Folder", "DetailTypeAudio 音乐 Music", "DetailTypeMusicAlbum 专辑 Album", "DetailTypeMusicArtist 歌手 Artist", "DetailTypePlaylist 歌单 Playlist", "DetailTypeAudioBook 有声书 Audiobook", "DetailTypeBook 书籍 Book", "DetailTypeVideo 视频 Video", "DetailTypePerson 人物 Person"];
    private static readonly HashSet<string> DetailMediaTypes = ["Movie", "Series", "Season", "Episode", "CollectionFolder", "Folder", "Audio", "MusicAlbum", "MusicArtist", "Playlist", "AudioBook", "Book", "Video", "Person"];

    private string DetailTypeLabel(string type) => DetailMediaTypes.Contains(type)
        ? InterfaceText("DetailType" + type, MediaCard.TypeLabel(type)) : type;

    private string DetailSeasonLabel(int index) => index == 0 ? InterfaceText("DetailSpecials", "特别篇")
        : FormatInterfaceText("DetailSeasonNumber", "第 {0} 季", index);
}