using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;

namespace Vela.Data;

/// <summary>混合内容（未指定类型）媒体库默认打开的视图。</summary>
public enum MixedContentView { Folders, All }

public enum ArtworkStyle { Poster, Backdrop }

/// <summary>首页轮播高度。</summary>
public enum HeroSize { Large, Medium, Small }

public enum TitleAlignment { Leading, Center }

public static class LibraryPreferenceExtensions
{
    public static string Title(this MixedContentView value) => value == MixedContentView.Folders ? "文件夹" : "全部";
    public static string Title(this ArtworkStyle value) => value == ArtworkStyle.Poster ? "海报 (竖版)" : "背景图 (横版)";
    public static string Title(this TitleAlignment value) => value == TitleAlignment.Leading ? "左边" : "居中";

    public static string Title(this HeroSize value) => value switch
    {
        HeroSize.Large => "大号",
        HeroSize.Medium => "中等",
        _ => "小"
    };

    /// <summary>相对「大号」的高度比例。</summary>
    public static double Scale(this HeroSize value) => value switch
    {
        HeroSize.Large => 1,
        HeroSize.Medium => 0.85,
        _ => 0.7
    };
}

/// <summary>
/// 「媒体库配置」：首页、继续观看、列表、海报与详情页的显示偏好，修改即时持久化并通知界面。
/// 键名与 macOS 版一致（<c>library.*</c>）。只在界面线程使用。
/// </summary>
public sealed class LibraryPreferences(PreferencesStore store) : ObservableObject
{
    // 首页
    public bool ShowMyMedia { get => Flag("library.showMyMedia", true); set => Set("library.showMyMedia", value); }
    public bool ShowHero { get => Flag("library.showHero", true); set => Set("library.showHero", value); }
    /// <summary>轮播居中的条目自动静音播放服务器上的本地预告片（默认关闭，只在非按流量计费的网络下播放）。</summary>
    public bool AutoplayTrailers { get => Flag("library.autoplayTrailers", false); set => Set("library.autoplayTrailers", value); }
    /// <summary>首页「最近添加」等分区隐藏已看完的条目（继续观看不受影响）。</summary>
    public bool HideWatched { get => Flag("library.hideWatched", false); set => Set("library.hideWatched", value); }

    // 继续观看
    public bool ShowResume { get => Flag("library.showResume", true); set => Set("library.showResume", value); }
    public bool ShowNextUp { get => Flag("library.showNextUp", true); set => Set("library.showNextUp", value); }
    /// <summary>继续观看 / 接下来的卡片用单集截图；关闭时用剧集背景图。</summary>
    public bool UseEpisodeImages { get => Flag("library.useEpisodeImages", true); set => Set("library.useEpisodeImages", value); }
    /// <summary>继续观看卡片上显示播放按钮，点击直接续播（不进入详情页）。</summary>
    public bool ShowPlayButton { get => Flag("library.showPlayButton", false); set => Set("library.showPlayButton", value); }

    // 列表
    /// <summary>按 TMDB / IMDb 精确合并同一部电影的多个版本（默认开启，对齐 specs/ia-and-settings.md §3）。</summary>
    public bool MergeVersions { get => Flag("library.mergeVersions", true); set => Set("library.mergeVersions", value); }
    /// <summary>Emby 海报增强器（仅 Emby 服务器生效，关闭后请求原始海报）。</summary>
    public bool EmbyPosterEnhancer { get => Flag("library.embyPosterEnhancer", true); set => Set("library.embyPosterEnhancer", value); }
    /// <summary>媒体库列表中把属于合集的电影折叠为合集条目。</summary>
    public bool ShowCollections { get => Flag("library.showCollections", false); set => Set("library.showCollections", value); }

    public MixedContentView MixedContentView
    {
        get => Choice("library.mixedContentView", MixedContentView.Folders);
        set => SetChoice("library.mixedContentView", value);
    }

    public MediaVersionPreference PreferredVersion
    {
        get => MediaVersionPreferenceExtensions.Stored(store.GetString("library.preferredVersion")) ?? MediaVersionPreference.ServerDefault;
        set => Set("library.preferredVersion", value.StorageValue());
    }

    public ArtworkStyle HeroStyle { get => Choice("library.heroStyle", ArtworkStyle.Backdrop); set => SetChoice("library.heroStyle", value); }
    public HeroSize HeroSize { get => Choice("library.heroSize", HeroSize.Large); set => SetChoice("library.heroSize", value); }

    public ArtworkStyle DetailHeaderStyle
    {
        get => Choice("library.detailHeaderStyle", ArtworkStyle.Backdrop);
        set => SetChoice("library.detailHeaderStyle", value);
    }

    // 海报
    public TitleAlignment TitleAlignment
    {
        get => Choice("library.titleAlignment", TitleAlignment.Leading);
        set => SetChoice("library.titleAlignment", value);
    }

    public bool ShowRating { get => Flag("library.showRating", true); set => Set("library.showRating", value); }
    public bool ShowPlayedMark { get => Flag("library.showPlayedMark", true); set => Set("library.showPlayedMark", value); }
    public bool ShowUnplayedCount { get => Flag("library.showUnplayedCount", true); set => Set("library.showUnplayedCount", value); }

    // 详情页
    public bool ShowCast { get => Flag("library.detail.showCast", true); set => Set("library.detail.showCast", value); }
    /// <summary>剧集详情的季 / 集选择器。</summary>
    public bool ShowEpisodeIndicator { get => Flag("library.detail.showEpisodeIndicator", true); set => Set("library.detail.showEpisodeIndicator", value); }
    public bool ShowMediaInfo { get => Flag("library.detail.showMediaInfo", true); set => Set("library.detail.showMediaInfo", value); }
    public bool ShowDoubanLink { get => Flag("library.detail.showDoubanLink", true); set => Set("library.detail.showDoubanLink", value); }
    public bool ShowSimilar { get => Flag("library.detail.showSimilar", true); set => Set("library.detail.showSimilar", value); }

    /// <summary>媒体库网格的卡片样式（海报 / 横版），所有媒体库共用。</summary>
    public LibraryImageStyle ImageStyle { get => Choice("library.imageStyle", LibraryImageStyle.Poster); set => SetChoice("library.imageStyle", value); }

    /// <summary>底层存储；按媒体库记住的排序（<see cref="LibrarySort"/>）直接读写它。</summary>
    public PreferencesStore Store => store;

    private bool Flag(string key, bool fallback) => store.Get(key, fallback);

    /// <summary>枚举以首字母小写的成员名存储（<c>poster</c>、<c>leading</c>…），与 macOS 的原始值一致；未知值回到默认。</summary>
    private T Choice<T>(string key, T fallback) where T : struct, Enum =>
        store.GetString(key) is { Length: > 0 } raw && Enum.TryParse<T>(raw, ignoreCase: true, out var value) && Enum.IsDefined(value)
            ? value
            : fallback;

    private void SetChoice<T>(string key, T value, [CallerMemberName] string? property = null) where T : struct, Enum
    {
        var name = value.ToString();
        Set(key, char.ToLowerInvariant(name[0]) + name[1..], property);
    }

    private void Set<T>(string key, T value, [CallerMemberName] string? property = null)
    {
        store.Set(key, value);
        OnPropertyChanged(property);
    }
}
