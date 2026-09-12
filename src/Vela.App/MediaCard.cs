using System.ComponentModel;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;

namespace Vela.App;

/// <summary>单页海报呈现状态，媒体身份保持原始领域对象；不保存令牌或跨页缓存。</summary>
/// <param name="item">当前账号内的媒体对象。</param>
/// <param name="source">不含凭据的账号显示名。</param>
/// <param name="landscape">整页是否为媒体库或单集横图；混合搜索结果必须为 false。</param>
/// <param name="album">整页是否为专辑方图，landscape 优先。</param>
/// <param name="preferBackdrop">优先使用服务端明确提供的背景图，缺少时使用主图。</param>
/// <param name="featured">是否请求精选区的大图；仅背景图允许 1600 像素。</param>
/// <param name="account">聚合结果所属固定账号；当前单服卡片可为 null。</param>
/// <param name="showSource">是否在卡片中显示来源，用于跨服结果。</param>
public sealed class MediaCard(MediaItem item, string source, bool landscape = false, bool album = false, bool preferBackdrop = false,
    bool featured = false, ServerAccount? account = null, bool showSource = false) : INotifyPropertyChanged
{
    /// <summary>本卡片对应的服务器条目，不能跨账号复用。</summary>
    public MediaItem Item { get; } = item;
    /// <summary>来源账号显示名，不包含地址或凭据。</summary>
    public string Source { get; } = source;
    /// <summary>该卡片的固定来源账号；不能用显示名或当前页面账号替代。</summary>
    public ServerAccount? Account { get; } = account;
    /// <summary>跨服卡片必须显示来源，单服卡片由页面标题统一说明。</summary>
    public Microsoft.UI.Xaml.Visibility SourceVisibility { get; } = showSource ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>人员角色等由服务端提供的专用副标题；null 使用常规元数据。</summary>
    public string? Subtitle { get; init; }
    /// <summary>缺少自身主图时使用已验证父系列的海报，不改变卡片导航身份。</summary>
    public MediaItem? ArtworkFallback { get; init; }
    /// <summary>最近添加的季/单集竖卡优先显示系列海报，导航仍指向原始条目。</summary>
    public bool PreferSeriesPoster { get; init; }
    private bool UsesSeriesPoster => PreferSeriesPoster && Item.Metadata.SeriesId is not null && Item.Metadata.SeriesPrimaryImageTag is not null;
    /// <summary>详情列表直接显示单集标题，避免每行重复剧名。</summary>
    public string EpisodeTitle => Item.Metadata.IndexNumber is { } index ? $"{index:00}  {Item.Name}" : Item.Name;
    /// <summary>单集的真实时长、首播日期和观看状态，缺失字段省略。</summary>
    public string EpisodeSummary => string.Join(" · ", new[]
    {
        Item.RunTimeTicks is > 0 ? $"{TimeSpan.FromTicks(Item.RunTimeTicks.Value).TotalMinutes:0} 分钟" : "",
        Item.Metadata.PremiereDate is { } date ? date.ToString("yyyy-MM-dd") : "",
        WatchState
    }.Where(value => value.Length > 0));
    public string Overview => string.IsNullOrWhiteSpace(Item.Overview) ? "暂无本集简介" : Item.Overview;
    /// <summary>海报下方的完整媒体标题。</summary>
    public string Name => Item.Type == "Season" && Item.Metadata.IndexNumber is { } seasonIndex ? SeasonLabel(seasonIndex)
        : Item.Type == "Episode" && Item.Metadata.SeriesName.Length > 0 ? Item.Metadata.SeriesName : Item.Name;
    /// <summary>本地化类型与服务端年份，未知年份不猜测。</summary>
    public string Metadata => Subtitle ?? (Item.Type == "Episode"
        ? $"{(Item.Metadata.ParentIndexNumber is { } season ? $"S{season}" : "")}{(Item.Metadata.IndexNumber is { } episode ? $"E{episode}" : "")} · {Item.Name}"
        : $"{TypeLabel(Item.Type)}{(Item.Year is { } year ? $" · {year}" : "")}");
    /// <summary>服务端已知观看状态；没有信息时不冒充未看。</summary>
    public string WatchState => Item.PositionTicks > 0 ? "观看中" : Item.Played == true ? "已看" : "";
    /// <summary>只显示服务端已知的观看徽章，未知状态不占位。</summary>
    public Microsoft.UI.Xaml.Visibility WatchVisibility => WatchState.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>是否使用明确存在的自身或父项背景。</summary>
    public bool UsesBackdrop { get; } = preferBackdrop && item.BackdropImageTag is not null && item.BackdropItemId is not null;
    /// <summary>图片归属条目；继承背景使用父项 ID。</summary>
    public string ArtworkId => UsesBackdrop ? Item.BackdropItemId! : UsesSeriesPoster ? Item.Metadata.SeriesId!
        : Item.PrimaryImageTag is null && ArtworkFallback?.PrimaryImageTag is not null ? ArtworkFallback.Id : Item.Id;
    /// <summary>服务端图片版本标签，无图时为 null。</summary>
    public string? ArtworkTag => UsesBackdrop ? Item.BackdropImageTag : UsesSeriesPoster ? Item.Metadata.SeriesPrimaryImageTag
        : Item.PrimaryImageTag ?? ArtworkFallback?.PrimaryImageTag;
    /// <summary>解码宽度上限，单位像素，避免原始大图占用过多内存。</summary>
    public int DecodeWidth => UsesBackdrop ? (featured ? 1600 : 640) : 480;
    /// <summary>观看进度百分比，限制在 0–100；时长未知时为 0。</summary>
    public double WatchProgress => Item.RunTimeTicks is > 0 ? Math.Clamp(100d * Item.PositionTicks / Item.RunTimeTicks.Value, 0, 100) : 0;
    /// <summary>仅有已知时长和正续播位置时显示进度，避免误导空状态。</summary>
    public Microsoft.UI.Xaml.Visibility ProgressVisibility => Item.RunTimeTicks is > 0 && Item.PositionTicks > 0
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>媒体库与单集用横卡；电影和剧集保持 2:3 海报比例，单位 DIP。</summary>
    public double CardWidth { get; init; } = landscape ? 260 : 160;
    /// <summary>海报高度，单位 DIP；专辑为正方形，媒体库与单集为 16:9。</summary>
    public double PosterHeight { get; init; } = landscape ? 146.25 : album ? 160 : 240;
    /// <summary>当前图片；尚未加载、缺图或失败时为 null。</summary>
    public BitmapImage? Poster { get; private set; }
    /// <summary>无图原因和读取状态，图片失败不能伪装成功。</summary>
    public string ImageStatus => _imageStatus ?? (ArtworkTag is not null ? "正在加载封面" : "暂无封面");
    private string? _imageStatus;
    /// <summary>图片状态变化时通知已绑定的原生控件。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>在 UI 线程更新封面与状态；不更改条目身份，不执行网络操作。</summary>
    /// <param name="poster">解码成功的图片；缺图或失败为 null。</param>
    /// <param name="status">可读加载状态；成功时为空字符串。</param>
    public void SetPoster(BitmapImage? poster, string status)
    {
        // 同一批结果更新后通知两项绑定，避免旧提示覆盖新海报。
        Poster = poster;
        _imageStatus = status;
        PropertyChanged?.Invoke(this, new(nameof(Poster)));
        PropertyChanged?.Invoke(this, new(nameof(ImageStatus)));
    }

    /// <summary>将已知服务端类型转为界面文案；未知类型保留原文。</summary>
    /// <param name="type">服务端媒体类型，不为 null。</param>
    /// <returns>中文类型名或未识别的原始类型。</returns>
    public static string TypeLabel(string type) => type switch
    {
        "Movie" => "电影", "Series" => "剧集", "Season" => "季", "Episode" => "单集",
        "CollectionFolder" => "媒体库", "Folder" => "文件夹", "Audio" => "音乐",
        "MusicAlbum" => "专辑", "MusicArtist" => "歌手", "Playlist" => "歌单", "AudioBook" => "有声书", "Book" => "书籍", "Video" => "视频", _ => type
    };

    /// <summary>将服务端季编号显示为本地化名称，0 保留特别篇语义。</summary>
    public static string SeasonLabel(int index) => index == 0 ? "特别篇" : $"第 {index} 季";
}
