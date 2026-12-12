using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>把 <see cref="MediaItem"/> 变成卡片内容与交互（打开、右键菜单）。各页面共用，保证同一条目处处一致。</summary>
internal sealed class Cards(AppModel app, Action<Screen> open, Func<XamlRoot?> xamlRoot)
{
    private VelaLayout Layout => app.Layout;

    /// <summary>首页 / 列表中横版卡的宽度。</summary>
    public double LandscapeWidth => Layout == VelaLayout.Compact ? 190 : 280;

    /// <summary>竖版海报卡：标题 + 年份，带角标与进度。</summary>
    public MediaCardData Poster(MediaItem item, string? title = null, string? subtitle = null, bool useSubtitle = false) => new()
    {
        Title = title ?? item.Name,
        Subtitle = useSubtitle ? subtitle : subtitle ?? item.ProductionYear?.ToString(),
        ImageUrl = app.ImageUrl(item, MediaImageKind.Primary, 400),
        Progress = item.PlayedFraction,
        UnplayedText = PosterBadges.For(item).UnplayedText,
        IsPlayed = PosterBadges.For(item).IsPlayed,
        Rating = item.CommunityRating,
        VersionCount = item.VersionCount,
        Width = Layout.PosterWidth(),
        Open = () => OpenItem(item),
        Play = PlayAction(item),
        Menu = () => Menu(item)
    };

    /// <summary>可播放条目的播放动作；条目不可播放或播放器尚未接入时为 null（卡片不显示播放按钮）。</summary>
    private Action? PlayAction(MediaItem item) =>
        app.CanPlay && item.Kind.IsPlayable() ? () => app.Play(PlaybackRequest.ForItem(item)) : null;

    /// <summary>搜索结果与发现分页用的海报卡：标题为剧名（单集）或名称，副标题由调用方给出。</summary>
    public MediaCardData SeriesPoster(MediaItem item, string? subtitle) =>
        Poster(item, MediaPresentation.SeriesOrName(item), subtitle, useSubtitle: true);

    /// <summary>
    /// 继续观看 / 接下来 / 单集的横版卡，右上角显示剩余时长。
    /// 图片：「使用“集”图片」开启时单集用自己的截图，否则用剧集横版图（Thumb → Backdrop → Primary）。
    /// </summary>
    public MediaCardData Resume(MediaItem item, double? width = null)
    {
        var episodeImage = app.LibraryPreferences.UseEpisodeImages && item.Kind == MediaItemKind.Episode
            ? app.ImageUrl(item, MediaImageKind.Primary, 640)
            : null;
        return new MediaCardData
        {
            Title = MediaPresentation.SeriesOrName(item),
            Subtitle = MediaPresentation.EpisodeSubtitle(item),
            ImageUrl = episodeImage ?? LandscapeImage(item),
            Progress = item.PlayedFraction,
            Caption = MediaPresentation.RemainingCaption(item),
            Shape = MediaCardShape.Landscape,
            Width = width ?? LandscapeWidth,
            PlaceholderGlyph = "",
            Open = () => OpenItem(item),
            Play = PlayAction(item),
            AlwaysShowPlayButton = app.LibraryPreferences.ShowPlayButton,
            Menu = () => Menu(item)
        };
    }

    /// <summary>横版卡：标题 + 年份，图片取 Thumb → Backdrop → Primary。</summary>
    public MediaCardData Landscape(MediaItem item, double width, string? subtitle = null) => new()
    {
        Title = item.Name,
        Subtitle = subtitle ?? item.ProductionYear?.ToString(),
        ImageUrl = LandscapeImage(item),
        Progress = item.PlayedFraction,
        Shape = MediaCardShape.Landscape,
        Width = width,
        PlaceholderGlyph = "",
        Open = () => OpenItem(item),
        Menu = item.Kind is MediaItemKind.CollectionFolder or MediaItemKind.Folder ? null : () => Menu(item)
    };

    private Uri? LandscapeImage(MediaItem item) =>
        app.ImageUrl(item, MediaImageKind.Thumb, 640) ?? app.ImageUrl(item, MediaImageKind.Backdrop, 640) ?? app.ImageUrl(item, MediaImageKind.Primary, 640);

    /// <summary>打开条目：媒体库进入媒体库页，文件夹按目录浏览，其余进入详情。</summary>
    public void OpenItem(MediaItem item)
    {
        switch (item.Kind)
        {
            case MediaItemKind.CollectionFolder:
                open(new LibraryScreen(item));
                break;
            case MediaItemKind.Folder:
                open(new FolderScreen(item));
                break;
            case MediaItemKind.Person:
                open(new PersonScreen(new ItemDetails.Person(item.Id, item.Name, null, null, item.ImageTags.GetValueOrDefault(MediaImageKind.Primary)), item.ServerId));
                break;
            default:
                open(new ItemDetailScreen(item));
                break;
        }
    }

    /// <summary>
    /// 条目菜单：播放、从头播放（可播放条目且播放器已接入时）、标记已看 / 未看、收藏、刷新元数据。
    /// 改动只写服务器，不就地修改卡片（各列表下次加载时更新）。
    /// </summary>
    public MenuFlyout Menu(MediaItem item)
    {
        var menu = new MenuFlyout();
        if (app.CanPlay && item.Kind.IsPlayable())
        {
            var play = new MenuFlyoutItem { Text = "播放", Icon = new FontIcon { Glyph = "\uF5B0" } };
            play.Click += (_, _) => app.Play(PlaybackRequest.ForItem(item));
            var restart = new MenuFlyoutItem { Text = "从头开始播放", Icon = new FontIcon { Glyph = "" } };
            restart.Click += (_, _) => app.Play(PlaybackRequest.ForItem(item, new PlaybackOptions { StartFromBeginning = true }));
            menu.Items.Add(play);
            menu.Items.Add(restart);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Add(menu, item.IsPlayed ? "标记为未看" : "标记为已看", item.IsPlayed ? "" : "",
            client => client.SetPlayedAsync(item.Id, !item.IsPlayed));
        Add(menu, item.IsFavorite ? "取消收藏" : "收藏", item.IsFavorite ? "" : "",
            client => client.SetFavoriteAsync(item.Id, !item.IsFavorite));
        menu.Items.Add(new MenuFlyoutSeparator());
        var coverUrl = app.ImageUrl(item, MediaImageKind.Primary, 2560)
            ?? app.ImageUrl(item, MediaImageKind.Backdrop, 2560)
            ?? app.ImageUrl(item, MediaImageKind.Thumb, 2560);
        if (coverUrl is not null)
        {
            menu.Items.Add(RemoteImage.CreateSaveMenuItem(coverUrl, item.Name, "保存封面图片…"));
        }
        Add(menu, "刷新元数据", "", client => client.RefreshMetadataAsync(item.Id));
        return menu;

        void Add(MenuFlyout target, string text, string glyph, Func<MediaServerClient, Task> action)
        {
            var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            entry.Click += async (_, _) => await RunAsync(item, action);
            target.Items.Add(entry);
        }
    }

    private async Task RunAsync(MediaItem item, Func<MediaServerClient, Task> action)
    {
        string? failure = null;
        if (app.Client(item.ServerId) is not { } client)
        {
            failure = "服务器不可用";
        }
        else
        {
            try
            {
                await action(client);
            }
            catch (ApiException error)
            {
                failure = error.Kind == ApiErrorKind.Unauthorized || error.StatusCode == 403 ? "当前账号没有权限执行此操作" : error.Message;
            }
        }
        if (failure is null || xamlRoot() is not { } root) return;
        await new ContentDialog
        {
            XamlRoot = root, RequestedTheme = app.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "操作失败", Content = failure, CloseButtonText = "好"
        }.ShowAsync();
    }
}

/// <summary>
/// 分页网格：自适应列数的卡片网格，接近末尾时提前加载下一页；底部显示加载中 / 失败 / 空状态。
/// 通过 <see cref="Element"/> 嵌入页面；<see cref="Header"/> 随内容滚动。
/// </summary>
internal sealed class PagedGrid
{
    /// <summary>距离底部多少像素时开始加载下一页，滚动到底前数据已就绪。</summary>
    private const double PrefetchDistance = 900;

    private readonly PagedItemList _list;
    private readonly Func<MediaItem, MediaCardData> _card;
    private readonly ItemsRepeater _repeater;
    private readonly StackPanel _footer = new() { Margin = new Thickness(0, 16, 0, 16) };
    private readonly string _emptyText;

    public ScrollViewer Element { get; }

    /// <param name="cardWidth">卡片的目标宽度，决定列数；实际宽度按可用宽度均分（<see cref="CardSizing.FillWidth"/>）。</param>
    /// <param name="header">网格之上、随内容滚动的部分；null 为没有。</param>
    public PagedGrid(PagedItemList list, Func<MediaItem, MediaCardData> card, double cardWidth, double margin, UIElement? header = null, string emptyText = "没有内容")
    {
        _list = list;
        _card = card;
        _emptyText = emptyText;
        _repeater = new ItemsRepeater
        {
            ItemTemplate = new MediaCardFactory(), Margin = new Thickness(margin, 0, margin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = cardWidth, MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            }
        };
        CardSizing.FillGrid(_repeater, cardWidth);
        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, 0) };
        if (header is not null) stack.Children.Add(header);
        stack.Children.Add(_repeater);
        stack.Children.Add(_footer);
        Element = new ScrollViewer { Content = stack };
        Element.ViewChanged += (_, _) => LoadMoreIfNearEnd();
        _list.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(PagedItemList.Items)) _repeater.ItemsSource = _list.Items.Select(_card).ToList();
            UpdateFooter();
            // 一页不足以填满视口时继续加载。
            if (change.PropertyName == nameof(PagedItemList.IsLoading) && !_list.IsLoading) LoadMoreIfNearEnd();
        };
        _repeater.ItemsSource = _list.Items.Select(_card).ToList();
        UpdateFooter();
    }

    private void LoadMoreIfNearEnd()
    {
        if (_list.Error is null && Element.VerticalOffset >= Element.ScrollableHeight - PrefetchDistance) _ = _list.LoadMoreAsync();
    }

    private void UpdateFooter()
    {
        _footer.Children.Clear();
        if (_list.IsLoading)
        {
            _footer.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }
        else if (_list.Error is { } error)
        {
            var retry = new Button { Content = "重试", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            retry.Click += (_, _) => _ = _list.LoadMoreAsync();
            _footer.Children.Add(new TextBlock { Text = error, Style = VelaStyles.BodySecondary, HorizontalAlignment = HorizontalAlignment.Center });
            _footer.Children.Add(retry);
        }
        else if (_list.LoadedOnce && _list.Items.Count == 0)
        {
            _footer.Children.Add(new TextBlock { Text = _emptyText, Style = VelaStyles.BodySecondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) });
        }
    }
}
