using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;

namespace Vela.App;

/// <summary>目录搜索的展示对象，刻意不拥有服务器条目 ID，不能直接送入播放或服务器路由。</summary>
public sealed class ExternalSearchCard
{
    public CatalogTitle? Catalog { get; }
    public DoubanTitle? Douban { get; }
    public Uri? ConnectionUri { get; }
    public string? ConnectionUser { get; }
    public string Source => Catalog is not null ? "TMDB · 目录资料" : "豆瓣 · 经 MoviePilot 提供";
    public string Name => Catalog?.Name ?? Douban!.Title;
    public string Metadata => Catalog?.Summary ?? Douban!.Summary;
    public double CardWidth => 160;
    public double PosterHeight => 240;
    public BitmapImage? Poster { get; }
    public string ImageStatus => Poster is null ? "暂无封面" : "目录封面";
    public string WatchState => "";
    public double WatchProgress => 0;
    public Visibility WatchVisibility => Visibility.Collapsed;
    public Visibility ProgressVisibility => Visibility.Collapsed;
    public Visibility SourceVisibility => Visibility.Visible;
    public ExternalSearchCard(CatalogTitle title) { Catalog = title; Poster = title.Poster is { } uri ? new BitmapImage(uri) : null; }
    public ExternalSearchCard(DoubanTitle title, Uri connectionUri, string connectionUser)
    { Douban = title; ConnectionUri = connectionUri; ConnectionUser = connectionUser; }
}
