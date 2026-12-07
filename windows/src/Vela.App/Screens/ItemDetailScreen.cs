using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 条目详情：头图与主信息、操作（已看 / 收藏 / 更多）、剧集的季与单集、播放资源（版本、音轨、字幕）、章节、
/// 演职人员、媒体信息、剧照、预告片与花絮、导演作品、类似作品、分类胶囊与外部链接。
/// 主信息先加载，其余分区随同一次加载返回；剧集切换季时单独加载该季单集。
/// </summary>
internal sealed class ItemDetailScreen(MediaItem seed) : LoadedScreen<DetailContent>
{
    private DetailSelection _selection = new(null, null, null);
    private string? _seasonId;
    private IReadOnlyList<MediaItem>? _seasonEpisodes;
    private string? _seasonError;
    private int? _episodePage;
    /// <summary>已看 / 收藏 / 刷新元数据的结果提示；成功为说明，失败为原因。</summary>
    private (string Text, bool IsError)? _notice;
    /// <summary>已看 / 收藏在服务器确认后的本地状态（不做乐观更新）。</summary>
    private MediaItem? _item;
    /// <summary>所选版本的全部分段（第一段为版本所属条目）；不是分段影片或尚未加载时为空。</summary>
    private IReadOnlyList<MediaItem> _parts = [];
    /// <summary><see cref="_parts"/> 所属的版本（媒体源 id）；与当前选择不一致说明分段还没按新版本加载。</summary>
    private string? _partsSourceId;
    /// <summary>当前账号是服务器管理员：显示「管理元数据」。读取失败按非管理员处理。</summary>
    private bool _isAdmin;
    /// <summary>元数据管理改动过条目：回到本页时重新加载。</summary>
    private bool _stale;
    /// <summary>切季、换页、点赞/收藏触发重建时保留上次垂直滚动位置，避免画面跳回顶部。</summary>
    private double _savedScrollOffset;
    private Windows.UI.Color? _ambientTone;
    private Border? _ambientGlow;
    private bool _overviewExpanded;
    /// <summary>Emby BIF / 服务器预览回退的章节缩略图地址（按章节索引映射），避免章节未提取图片时全部空白。</summary>
    private IReadOnlyDictionary<int, Uri> _chapterFallbackUrls = new Dictionary<int, Uri>();

    public override string Title => (_item ?? seed).Name;

    public override void Appeared()
    {
        if (_stale)
        {
            _stale = false;
            _ = ReloadAsync();
            return;
        }
        base.Appeared();
    }

    /// <summary>加载完成后页面以头图开始，头图延伸到标题栏下方；加载中与失败状态没有头图，仍从标题栏下方开始。</summary>
    public override bool ExtendsUnderTitleBar => Value is not null;

    protected override MediaServerClient? Client => App.Client(seed.ServerId);

    private LibraryPreferences Preferences => App.LibraryPreferences;

    protected override async Task<DetailContent> LoadAsync(MediaServerClient client)
    {
        var content = await DetailLoader.LoadAsync(client, seed);
        if (!_isAdmin) _ = LoadAdminAsync(client);
        _item = content.Item;
        _selection = DetailSelection.Initial(content.SourceOptions, Preferences.PreferredVersion);
        _ = LoadPartsAsync(content);
        if (content.Item.Kind == MediaItemKind.Series && content.Seasons.Count > 0)
        {
            _seasonId ??= content.DefaultSeasonId;
            _ = LoadSeasonAsync(content);
        }
        else if (content.Item.Kind == MediaItemKind.Episode && content.Seasons.Count > 0)
        {
            _seasonId ??= content.Item.SeasonId
                ?? content.Seasons.FirstOrDefault(s => s.IndexNumber == content.Item.ParentIndexNumber)?.Id
                ?? content.Seasons[0].Id;
            _seasonEpisodes = content.SiblingEpisodes;
        }
        _ = LoadAmbientToneAsync(client, content.Item);
        if (content.Item.Chapters.Count > 1 && content.Item.Chapters.Any(c => string.IsNullOrEmpty(c.ImageTag)))
        {
            _ = LoadChapterFallbackThumbnailsAsync(client, content);
        }
        return content;
    }

    /// <summary>
    /// 当服务器未返回章节 ImageTag 时（常见于 Emby 5 分钟自动章节或未开启章节抽图），
    /// 异步尝试用 Emby BIF ThumbnailSet 为每一章匹配对应时间点的真实视频帧。
    /// </summary>
    private async Task LoadChapterFallbackThumbnailsAsync(MediaServerClient client, DetailContent content)
    {
        if (client.Kind != MediaServerKind.Emby) return;
        var item = content.Item;
        var source = SelectedSource(content);
        if (source is null) return;
        try
        {
            var targetId = source.Id.StartsWith("mediasource_", StringComparison.Ordinal)
                && long.TryParse(source.Id["mediasource_".Length..], out var num) && num > 0
                ? num.ToString()
                : item.Id;
            var thumbs = (await client.EmbySeekThumbnailsAsync(targetId)).OrderBy(t => t.PositionTicks).ToList();
            if (thumbs.Count == 0) return;
            var resolved = new Dictionary<int, Uri>();
            for (var index = 0; index < item.Chapters.Count; index++)
            {
                if (!string.IsNullOrEmpty(item.Chapters[index].ImageTag)) continue;
                var targetTicks = Ticks.FromSeconds(item.Chapters[index].Start);
                var nearest = thumbs.MinBy(t => Math.Abs(t.PositionTicks - targetTicks));
                if (nearest is not null) resolved[index] = client.EmbySeekThumbnailUrl(targetId, source.Id, nearest, 480);
            }
            if (resolved.Count > 0)
            {
                _chapterFallbackUrls = resolved;
                Refresh();
            }
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
        {
            // 服务器无 BIF 索引时静默保留默认章节地址 / 背景图回退。
        }
    }

    private async Task LoadAmbientToneAsync(MediaServerClient client, MediaItem item)
    {
        var url = client.ImageUrl(item, MediaImageKind.Backdrop, 200) ?? client.ImageUrl(item, MediaImageKind.Primary, 200);
        var tone = await AmbientToneHelper.ExtractAsync(App.Images, url);
        _ambientTone = tone;
        ApplyAmbientGlow();
    }

    private void ApplyAmbientGlow()
    {
        if (_ambientGlow is null) return;
        if (_ambientTone is not { } tone)
        {
            _ambientGlow.Background = null;
            return;
        }
        _ambientGlow.Background = AmbientToneHelper.CreateGlowBrush(tone, _ambientGlow.ActualTheme == ElementTheme.Light);
    }

    /// <summary>下载按钮的字形：已下载 / 下载中 / 已暂停 / 未下载。</summary>
    private string DownloadGlyph(MediaItem item)
    {
        var records = App.Downloads.RecordsFor(item.ServerId, item.Id);
        if (records.Any(record => record.State == DownloadState.Completed)) return "";
        if (records.Any(record => record.State is DownloadState.Downloading or DownloadState.Queued)) return "";
        if (records.Any(record => record.State == DownloadState.Paused)) return "";
        return "";
    }

    private async Task LoadAdminAsync(MediaServerClient client)
    {
        try
        {
            _isAdmin = await client.IsAdministratorAsync();
        }
        catch (ApiException)
        {
            // 见 _isAdmin：按非管理员处理，不显示入口。
            return;
        }
        if (_isAdmin) Refresh();
    }

    /// <summary>加载所选版本的分段：详情加载完选定默认版本、以及用户切换版本后各调用一次。返回前版本已被再次切换则丢弃结果。</summary>
    private async Task LoadPartsAsync(DetailContent content)
    {
        if (Client is not { } client || content.SourceOptions.FirstOrDefault(candidate => candidate.Id == _selection.SourceId) is not { } option) return;
        var sourceId = option.Id;
        if (_partsSourceId != sourceId)
        {
            _parts = [];
            _partsSourceId = sourceId;
        }
        var parts = await DetailLoader.LoadPartsAsync(client, option);
        if (_partsSourceId != sourceId) return;
        _parts = parts;
        Refresh();
    }

    /// <summary>分段的播放选项：第一段用所选版本，其余段是独立条目、用各自的默认源；播放器据全部段的 id 衔接上一段 / 下一段。</summary>
    private PlaybackOptions PartOptions(int index) => new()
    {
        MediaSourceId = index == 0 ? _partsSourceId : null, PartIds = [.. _parts.Select(part => part.Id)], PartsSourceId = _partsSourceId
    };

    /// <summary>加载所选季的单集（含三级容错，兼容 Emby 虚拟季与扁平目录）；返回前季已被再次切换则丢弃结果。</summary>
    private async Task LoadSeasonAsync(DetailContent content)
    {
        if (Client is not { } client || _seasonId is not { } seasonId) return;
        var seriesId = content.Item.Kind == MediaItemKind.Series ? content.Item.Id : content.Item.SeriesId;
        if (string.IsNullOrEmpty(seriesId)) return;
        var selectedSeason = content.Seasons.FirstOrDefault(season => season.Id == seasonId);
        _seasonEpisodes = null;
        _seasonError = null;
        _episodePage = null;
        var (episodes, error) = await TryLoad(() => DetailLoader.LoadEpisodesWithFallbackAsync(client, seriesId, seasonId, selectedSeason?.IndexNumber));
        if (_seasonId != seasonId) return;
        _seasonEpisodes = episodes;
        _seasonError = error;
        Refresh();
    }

    protected override UIElement BuildLoaded(DetailContent content)
    {
        var item = _item ?? content.Item;
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, 0, 0, VelaTheme.SpacingXL) };
        // 操作坞直接融入沉浸式头图底部，彻底消除头图与内容区之间的硬切割断层。
        var hero = Hero(content, item);
        stack.Children.Add(hero);
        if (_notice is { } notice)
        {
            stack.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Message = notice.Text, Margin = new Thickness(PageMargin, 0, PageMargin, 0),
                Severity = notice.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Success
            });
        }
        // 宽屏模式简介已融入双栏影院头图左列（与 macOS 一致），仅窄屏或超长展开时不再重复占屏。
        if (Layout == VelaLayout.Compact && !string.IsNullOrEmpty(item.Overview)) stack.Children.Add(Paragraph(item.Overview));
        foreach (var section in Sections(content, item)) stack.Children.Add(section);

        // 页面延伸到标题栏下方：头图滚走的过程中，标题栏下面逐渐垫上实色底，头图完全滚出后正文不会与标题栏内容重叠。
        var scroller = new ScrollViewer { Content = stack };
        _ambientGlow = new Border { Height = 640, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        ApplyAmbientGlow();
        var backdrop = new Border
        {
            Style = VelaStyles.TitleBarBackdrop, Height = VelaTheme.TitleBarHeight, VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0, IsHitTestVisible = false
        };
        scroller.ViewChanged += (_, _) =>
        {
            _savedScrollOffset = scroller.VerticalOffset;
            backdrop.Opacity = Math.Clamp(scroller.VerticalOffset / (hero.Height - VelaTheme.TitleBarHeight), 0, 1);
        };
        if (_savedScrollOffset > 1)
        {
            var restoreOffset = _savedScrollOffset;
            scroller.Loaded += (_, _) =>
            {
                scroller.ChangeView(null, restoreOffset, null, disableAnimation: true);
                backdrop.Opacity = Math.Clamp(restoreOffset / (hero.Height - VelaTheme.TitleBarHeight), 0, 1);
            };
        }
        var root = new Grid { Children = { _ambientGlow, scroller, backdrop } };
        root.ActualThemeChanged += (_, _) => ApplyAmbientGlow();
        return root;
    }

    private IEnumerable<UIElement> Sections(DetailContent content, MediaItem item)
    {
        if (Preferences.ShowEpisodeIndicator)
        {
            if (item.Kind == MediaItemKind.Series)
            {
                if (content.Seasons.Count > 0)
                {
                    foreach (var section in SeasonSections(content, currentEpisodeId: content.NextUp?.Id)) yield return section;
                }
                else if (content.SiblingEpisodes.Count > 0)
                {
                    foreach (var section in EpisodeSections("剧集", content.SiblingEpisodes, content.NextUp?.Id)) yield return section;
                }
            }
            else if (item.Kind == MediaItemKind.Season && content.SiblingEpisodes.Count > 0)
            {
                foreach (var section in EpisodeSections(string.IsNullOrEmpty(item.Name) ? "本季剧集" : item.Name, content.SiblingEpisodes, null)) yield return section;
            }
            else if (item.Kind == MediaItemKind.Episode)
            {
                if (content.Seasons.Count > 1)
                {
                    foreach (var section in SeasonSections(content, currentEpisodeId: item.Id)) yield return section;
                }
                else if (content.SiblingEpisodes.Count > 0)
                {
                    foreach (var section in EpisodeSections("本季剧集", content.SiblingEpisodes, item.Id)) yield return section;
                }
            }
        }
        if (item.Kind is MediaItemKind.BoxSet or MediaItemKind.Playlist && content.CollectionItems.Count > 0)
        {
            yield return SectionTitle($"包含内容（{content.CollectionItems.Count}）");
            var posterWidth = Layout.PosterWidth();
            var collectionGrid = new ItemsRepeater
            {
                ItemTemplate = new MediaCardFactory(),
                Margin = new Thickness(PageMargin, 0, PageMargin, 0),
                Layout = new UniformGridLayout
                {
                    MinItemWidth = posterWidth, MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                    ItemsJustification = UniformGridLayoutItemsJustification.Start
                },
                ItemsSource = content.CollectionItems.Select(entry => Cards.Poster(entry)).ToList()
            };
            CardSizing.FillGrid(collectionGrid, posterWidth);
            yield return collectionGrid;
        }
        if (item.Kind.IsPlayable() && content.SourceOptions.Count > 0) yield return Sources(content);
        if (_parts.Count > 1)
        {
            // 点任意一段从该段播放；播放器尚未接入时保持默认的「打开详情」。
            yield return new MediaShelf($"分段（{_parts.Count}）", [.. _parts.Select((part, index) =>
            {
                var card = Cards.Resume(part) with { Subtitle = $"第 {index + 1} 段" };
                return App.CanPlay ? card with { Open = () => App.Play(PlaybackRequest.ForItem(part, PartOptions(index))) } : card;
            })], PageMargin);
        }
        if (item.Chapters.Count > 1 && Client is { } client)
        {
            var backdropFallback = client.ImageUrl(item, MediaImageKind.Backdrop, 480);
            yield return new MediaShelf("章节", [.. item.Chapters.Select((chapter, index) => new MediaCardData
            {
                Title = string.IsNullOrEmpty(chapter.Name) ? $"章节 {index + 1}" : chapter.Name,
                Subtitle = MediaFormat.Timecode(chapter.Start),
                ImageUrl = !string.IsNullOrEmpty(chapter.ImageTag)
                    ? client.ChapterImageUrl(item.Id, index, chapter, 480)
                    : _chapterFallbackUrls.TryGetValue(index, out var bifUrl)
                        ? bifUrl
                        : client.ChapterImageUrl(item.Id, index, chapter, 480) ?? backdropFallback,
                FallbackImageUrl = backdropFallback,
                Shape = MediaCardShape.Landscape, Width = 220, PlaceholderGlyph = "\uE714",
                // 点按从该章节起播；播放器接入前不可点。
                Open = App.CanPlay ? () => Play(content, new PlaybackOptions { StartPosition = chapter.Start }) : null
            })], PageMargin);
        }
        if (Preferences.ShowCast && content.Details.People.Count > 0) yield return People(content.Details);
        if (Preferences.ShowMediaInfo && SelectedSource(content) is { } source) yield return MediaInfo(content.Details, source);
        if (item.BackdropImageTags.Count > 1 && Client is { } imageClient)
        {
            var fullUrls = imageClient.BackdropImageUrls(item, 1920).ToList();
            yield return new MediaShelf("剧照", [.. imageClient.BackdropImageUrls(item, 640).Select((url, index) => new MediaCardData
            {
                Title = "", ImageUrl = url, Shape = MediaCardShape.Landscape, Width = 300, PlaceholderGlyph = "\uE714",
                Open = () => _ = OpenStillLightboxAsync(fullUrls, index)
            })], PageMargin);
        }
        if (Trailers(content) is { } trailers) yield return trailers;
        if (content.SpecialFeatures.Count > 0)
        {
            yield return new MediaShelf("花絮", [.. content.SpecialFeatures.Select(feature => Cards.Resume(feature) with { Subtitle = MediaFormat.Runtime(feature.RunTimeTicks) })], PageMargin);
        }
        foreach (var works in content.DirectorWorks)
        {
            yield return new MediaShelf($"由 {works.Director.Name} 执导", [.. works.Items.Select(work => Cards.Poster(work))], PageMargin);
        }
        if (Preferences.ShowSimilar && content.Similar.Count > 0)
        {
            yield return new MediaShelf("类似作品", [.. content.Similar.Select(similar => Cards.Poster(similar))], PageMargin);
        }
        if (Chips(content.Details) is { } chips) yield return chips;
        if (Links(item) is { } links) yield return links;
    }

    // 头图与操作

    /// <summary>
    /// 沉浸式双栏影院头图（融合 Apple macOS `WideDetailHero` 与 Windows Fluent 2 磨砂美学）：
    /// 宽屏左列展示可点击剧名面包屑、Logo / 标题、元数据与可展开两行简介，右列展示带内嵌底部进度条的 46 DIP 主播放按钮与圆形磨砂操作坞；
    /// 窄屏优雅回退单列栈式排布。
    /// </summary>
    private Grid Hero(DetailContent content, MediaItem item)
    {
        var client = Client;
        var wide = Layout != VelaLayout.Compact;
        var height = Layout switch { VelaLayout.Compact => 330.0, VelaLayout.Regular => 440, _ => 500 } + VelaTheme.TitleBarHeight;
        var usePoster = Preferences.DetailHeaderStyle == ArtworkStyle.Poster;
        var image = new RemoteImage("\uE714")
        {
            Source = client is null ? null : (usePoster ? null : client.ImageUrl(item, MediaImageKind.Backdrop, 1920)) ?? client.ImageUrl(item, MediaImageKind.Primary, 800),
            DecodePixelWidth = 1920
        };

        // 底部平滑融合渐变：渐隐到与下方 VelaCanvasSurfaceBrush 完全一致的影院深色（深色 #0B0E16 / 浅色透明黑暗角），彻底消除横线断层。
        var scrim = new Border { IsHitTestVisible = false };
        void ApplyHeroScrim()
        {
            var isLight = scrim.ActualTheme == ElementTheme.Light;
            var baseColor = isLight ? Windows.UI.Color.FromArgb(255, 0x09, 0x0C, 0x14) : Windows.UI.Color.FromArgb(255, 0x0B, 0x0E, 0x16);
            scrim.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0.18),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, baseColor.R, baseColor.G, baseColor.B), Offset = 0.0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x52, baseColor.R, baseColor.G, baseColor.B), Offset = 0.50 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xD4, baseColor.R, baseColor.G, baseColor.B), Offset = 0.84 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(isLight ? (byte)0xEB : (byte)0xFF, baseColor.R, baseColor.G, baseColor.B), Offset = 1.0 }
                }
            };
        }
        ApplyHeroScrim();
        scrim.ActualThemeChanged += (_, _) => ApplyHeroScrim();

        var leftVignette = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.55),
                EndPoint = new Windows.Foundation.Point(0.62, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x8A, 0x06, 0x08, 0x0E), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0x06, 0x08, 0x0E), Offset = 1 }
                }
            }
        };

        var info = new StackPanel
        {
            Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom, RequestedTheme = ElementTheme.Dark
        };
        if (item.Kind is MediaItemKind.Episode or MediaItemKind.Season && item.SeriesName is { Length: > 0 } seriesName)
        {
            if (!string.IsNullOrEmpty(item.SeriesId))
            {
                var seriesLink = new Button
                {
                    Style = VelaStyles.SubtleButton,
                    Padding = new Thickness(8, 3, 10, 3),
                    Margin = new Thickness(-8, 0, 0, -2),
                    CornerRadius = new CornerRadius(8),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = seriesName, Style = VelaStyles.BodyStrong, Opacity = 0.9 },
                            new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center }
                        }
                    }
                };
                ToolTipService.SetToolTip(seriesLink, $"前往剧集「{seriesName}」");
                var targetSeries = new MediaItem
                {
                    Id = item.SeriesId,
                    ServerId = item.ServerId,
                    Name = seriesName,
                    Kind = MediaItemKind.Series
                };
                seriesLink.Click += (_, _) => Open(new ItemDetailScreen(targetSeries));
                info.Children.Add(seriesLink);
            }
            else
            {
                info.Children.Add(VelaStyles.SingleLine(seriesName, VelaStyles.BodySecondary));
            }
        }
        var logoUrl = client?.LogoUrl(item, 800);
        if (logoUrl is not null)
        {
            info.Children.Add(new RemoteImage("")
            {
                Source = logoUrl, Stretch = Stretch.Uniform, Height = wide ? 104 : 84, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent)
            });
        }
        var episodeHeading = item.Kind == MediaItemKind.Episode && item.IndexNumber is { } epNum
            ? string.Join(" · ", new[] { item.ParentIndexNumber is { } sNum ? $"第 {sNum} 季" : null, $"第 {epNum} 集", item.Name }.Where(s => !string.IsNullOrEmpty(s)))
            : item.EpisodeLabel is { } label ? $"{label} - {item.Name}" : item.Name;
        if (logoUrl is null || item.Kind is MediaItemKind.Episode or MediaItemKind.Season)
        {
            var title = new TextBlock
            {
                Text = episodeHeading,
                Style = logoUrl is null ? VelaStyles.Title : VelaStyles.Subtitle,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
            info.Children.Add(title);
        }

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (!wide && item.CommunityRating is > 0 and var compactRating)
        {
            metaRow.Children.Add(RatingBadge(compactRating));
        }
        var meta = MediaFormat.MetadataLine(content.Details);
        if (meta.Length > 0) metaRow.Children.Add(new TextBlock { Text = meta, Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.9 });
        if (!string.IsNullOrEmpty(item.OfficialRating))
        {
            metaRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 1, 7, 2),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = item.OfficialRating, Style = VelaStyles.Caption }
            });
        }
        if (metaRow.Children.Count > 0) info.Children.Add(metaRow);
        if (content.Details.Taglines.FirstOrDefault() is { Length: > 0 } tagline)
        {
            info.Children.Add(new TextBlock { Text = tagline, Style = VelaStyles.BodySecondary, FontStyle = Windows.UI.Text.FontStyle.Italic, Opacity = 0.82 });
        }
        if (wide && !string.IsNullOrWhiteSpace(item.Overview))
        {
            var overviewText = item.Overview.Trim();
            var overviewBlock = new TextBlock
            {
                Text = overviewText,
                Style = VelaStyles.Body,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF)),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = _overviewExpanded ? 8 : 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 22,
                MaxWidth = 640,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            info.Children.Add(overviewBlock);
            if (overviewText.Length > 72)
            {
                var expandBtn = new Button
                {
                    Style = VelaStyles.SubtleButton,
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(-6, -4, 0, 0),
                    Content = new TextBlock
                    {
                        Text = _overviewExpanded ? "收起简介" : "展开全部",
                        Style = VelaStyles.Caption,
                        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6))
                    }
                };
                expandBtn.Click += (_, _) =>
                {
                    _overviewExpanded = !_overviewExpanded;
                    Refresh();
                };
                info.Children.Add(expandBtn);
            }
        }

        UIElement overlayContent;
        if (wide)
        {
            var actionColumn = WideActionColumn(content, item);
            var columns = new Grid
            {
                ColumnSpacing = 36,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(PageMargin, 0, PageMargin, VelaTheme.SpacingXL),
                RequestedTheme = ElementTheme.Dark
            };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Layout == VelaLayout.Expanded ? 350 : 306) });
            Grid.SetColumn(info, 0);
            Grid.SetColumn(actionColumn, 1);
            columns.Children.Add(info);
            columns.Children.Add(actionColumn);
            overlayContent = columns;
        }
        else
        {
            var actions = Actions(content, item);
            actions.Margin = new Thickness(0, VelaTheme.SpacingS, 0, 0);
            info.Children.Add(actions);
            info.Margin = new Thickness(PageMargin, 0, PageMargin, VelaTheme.SpacingXL);
            overlayContent = info;
        }

        var bottomHairline = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF))
        };
        var titleBarScrim = new Border { Style = VelaStyles.TitleBarScrim, Height = VelaTheme.TitleBarHeight * 2, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        return new Grid { Height = height, Children = { image, leftVignette, scrim, titleBarScrim, overlayContent, bottomHairline } };
    }

    private static StackPanel RatingBadge(double rating) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new FontIcon { Glyph = "\uE735", FontSize = 12, Foreground = new SolidColorBrush(VelaTheme.RatingGold), VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = $"{rating:F1}", Style = VelaStyles.BodyStrong, VerticalAlignment = VerticalAlignment.Center }
        }
    };

    /// <summary>宽屏右列操作坞（对齐 macOS `wideActionColumn`）：46 DIP 满宽主播放按钮（内嵌底部进度条 + 百分比）+ 圆形磨砂操作按钮与右侧金星评分。</summary>
    private StackPanel WideActionColumn(DetailContent content, MediaItem item)
    {
        var column = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Bottom };
        if (App.CanPlay && PlayTarget(content) is { } target)
        {
            column.Children.Add(WidePlayButton(content, target));
        }

        var dockRow = new Grid { ColumnSpacing = 8 };
        dockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icons = ActionIconRow(content, item);
        dockRow.Children.Add(icons);

        if (item.CommunityRating is > 0 and var rating)
        {
            var badge = RatingBadge(rating);
            badge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(badge, 1);
            dockRow.Children.Add(badge);
        }
        column.Children.Add(dockRow);
        return column;
    }

    /// <summary>宽屏影院主播放按钮：46 DIP 高度，续播时底边内嵌 3.5px 进度条与右侧百分比，永不腰斩文字。</summary>
    private Button WidePlayButton(DetailContent content, MediaItem target)
    {
        var resuming = target.PlaybackPositionTicks is > 0 && target.PlayedFraction is > 0 and < 0.95;
        var fraction = resuming ? Math.Clamp(target.PlayedFraction!.Value, 0.02, 0.99) : (double?)null;
        var primaryText = resuming ? "继续播放" : "播放";
        var subParts = new List<string>();
        if (target.Kind == MediaItemKind.Episode && target.IndexNumber is { } ep)
        {
            subParts.Add(target.ParentIndexNumber is { } s ? $"第 {s} 季 · {ep} 集" : $"第 {ep} 集");
        }
        if (resuming) subParts.Add(MediaFormat.Timecode(Ticks.Seconds(target.PlaybackPositionTicks!.Value)));
        var subtitleText = subParts.Count > 0 ? string.Join("  ", subParts) : null;

        var labelStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        labelStack.Children.Add(new TextBlock
        {
            Text = primaryText,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (subtitleText is not null)
        {
            labelStack.Children.Add(new TextBlock
            {
                Text = subtitleText,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = "\uF5B0", FontSize = 14, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(labelStack, 1);
        row.Children.Add(icon);
        row.Children.Add(labelStack);
        if (fraction is { } pct)
        {
            var pctText = new TextBlock
            {
                Text = $"{Math.Round(pct * 100):0}%",
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pctText, 2);
            row.Children.Add(pctText);
        }

        var chrome = new Grid { Height = 46 };
        chrome.Children.Add(row);
        if (fraction is { } progress)
        {
            var track = new Grid
            {
                Height = 3.5,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x38, 0x00, 0x00, 0x00))
            };
            var fill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF))
            };
            track.Children.Add(fill);
            track.SizeChanged += (_, args) => fill.Width = Math.Max(8, args.NewSize.Width * progress);
            chrome.Children.Add(track);
        }

        var button = new Button
        {
            Style = VelaStyles.HeroPrimaryButton,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Content = chrome
        };
        AutomationProperties.SetName(button, PlayLabel(target));
        VelaMotion.AttachPressSpring(button);
        button.Click += (_, _) => Play(content, null, target);
        return button;
    }

    private FrameworkElement Actions(DetailContent content, MediaItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (App.CanPlay && PlayTarget(content) is { } target)
        {
            var play = new Button
            {
                Style = VelaStyles.HeroPrimaryButton,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon { Glyph = "\uF5B0", FontSize = 13 },
                        new TextBlock { Text = PlayLabel(target), Style = VelaStyles.BodyStrong }
                    }
                }
            };
            VelaMotion.AttachPressSpring(play);
            play.Click += (_, _) => Play(content, null, target);
            row.Children.Add(play);
        }
        row.Children.Add(ActionIconRow(content, item));
        return row;
    }

    private StackPanel ActionIconRow(DetailContent content, MediaItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (App.CanPlay && PlayTarget(content) is { } target && target.PlaybackPositionTicks is > 0 && target.PlayedFraction is < 0.95)
        {
            var restart = new Button
            {
                Content = new FontIcon { Glyph = "\uE7A7", FontSize = 15 },
                Style = VelaStyles.HeroCircleButton
            };
            AutomationProperties.SetName(restart, "从头播放");
            ToolTipService.SetToolTip(restart, "从头播放");
            VelaMotion.AttachPressSpring(restart);
            restart.Click += (_, _) => Play(content, new PlaybackOptions { StartFromBeginning = true }, target);
            row.Children.Add(restart);
        }
        var playedButton = ActionButton(item.IsPlayed ? "\uE73E" : "\uE739", item.IsPlayed ? "已看" : "标记为已看", async client =>
        {
            var targetPlayed = !item.IsPlayed;
            await client.SetPlayedAsync(item.Id, targetPlayed);
            _item = item with { IsPlayed = targetPlayed, PlaybackPositionTicks = targetPlayed ? 0 : item.PlaybackPositionTicks };
            return null;
        }, item.IsPlayed ? Windows.UI.Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6) : null);
        row.Children.Add(playedButton);

        var favButton = ActionButton(item.IsFavorite ? "\uEB52" : "\uEB51", item.IsFavorite ? "已收藏" : "收藏", async client =>
        {
            var targetFav = !item.IsFavorite;
            await client.SetFavoriteAsync(item.Id, targetFav);
            _item = item with { IsFavorite = targetFav };
            return null;
        }, item.IsFavorite ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x81) : null);
        row.Children.Add(favButton);
        row.Children.Add(ActionButton("\uE72C", "刷新元数据", async client =>
        {
            await client.RefreshMetadataAsync(item.Id);
            return "已提交刷新，服务器完成后重新打开本页即可看到更新";
        }));
        if (item.Kind.IsPlayable())
        {
            var download = new Button { Content = new FontIcon { Glyph = DownloadGlyph(item), FontSize = 15 }, Style = VelaStyles.HeroCircleButton };
            AutomationProperties.SetName(download, "下载");
            ToolTipService.SetToolTip(download, "下载");
            VelaMotion.AttachPressSpring(download);
            download.Click += async (_, _) =>
            {
                if (XamlRoot is not { } root) return;
                await DownloadDialogs.ShowItemAsync(App, root, item, SelectedSource(content));
                Refresh();
            };
            row.Children.Add(download);
        }
        if (_isAdmin)
        {
            var manage = new Button { Content = new FontIcon { Glyph = "\uE70F", FontSize = 15 }, Style = VelaStyles.HeroCircleButton };
            AutomationProperties.SetName(manage, "管理元数据");
            ToolTipService.SetToolTip(manage, "管理元数据");
            VelaMotion.AttachPressSpring(manage);
            manage.Click += (_, _) => Open(new MetadataManagerScreen(item, SelectedSource(content), () => _stale = true));
            row.Children.Add(manage);

            var delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 15, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x8A, 0x80)) },
                Style = VelaStyles.HeroCircleButton
            };
            AutomationProperties.SetName(delete, "删除条目");
            ToolTipService.SetToolTip(delete, "从服务器永久删除");
            VelaMotion.AttachPressSpring(delete);
            delete.Click += async (_, _) => await ConfirmAndDeleteAsync(item);
            row.Children.Add(delete);
        }
        return row;
    }

    private async Task ConfirmAndDeleteAsync(MediaItem item)
    {
        if (Client is not { } client || XamlRoot is not { } root) return;
        var result = await Confirmation.AskAsync(
            App, root, $"删除「{item.Name}」？",
            "该操作会从服务器永久删除此条目及其关联文件，无法撤销。", "永久删除");
        if (result != ContentDialogResult.Primary) return;
        try
        {
            await client.DeleteItemAsync(item.Id);
            Context.History.Back();
        }
        catch (ApiException error)
        {
            _notice = ($"删除失败：{error.Message}", true);
            Refresh();
        }
    }

    /// <summary>剧照全屏高清灯箱预览：支持上一张 / 下一张按钮与方向键翻页。</summary>
    private async Task OpenStillLightboxAsync(IReadOnlyList<Uri> urls, int initialIndex)
    {
        if (urls.Count == 0 || XamlRoot is not { } root) return;
        var index = Math.Clamp(initialIndex, 0, urls.Count - 1);
        var image = new RemoteImage("\uE714")
        {
            Source = urls[index],
            Stretch = Stretch.Uniform,
            DecodePixelWidth = 1920,
            MinWidth = 640,
            MaxWidth = 1040,
            MaxHeight = 585,
            CornerRadius = new CornerRadius(10)
        };
        var counter = new TextBlock { Style = VelaStyles.CaptionSecondary, VerticalAlignment = VerticalAlignment.Center };
        var prev = new Button { Content = new FontIcon { Glyph = "\uE76B", FontSize = 14 }, Style = VelaStyles.HeroCircleButton };
        var next = new Button { Content = new FontIcon { Glyph = "\uE76C", FontSize = 14 }, Style = VelaStyles.HeroCircleButton };

        void ShowAt(int target)
        {
            index = (target + urls.Count) % urls.Count;
            image.Source = urls[index];
            counter.Text = $"剧照 {index + 1} / {urls.Count}";
        }
        prev.Click += (_, _) => ShowAt(index - 1);
        next.Click += (_, _) => ShowAt(index + 1);
        ShowAt(index);

        var navRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { prev, counter, next }
        };
        var body = new StackPanel { Spacing = 12, Children = { image, navRow } };
        body.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Left) { ShowAt(index - 1); args.Handled = true; }
            else if (args.Key == Windows.System.VirtualKey.Right) { ShowAt(index + 1); args.Handled = true; }
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ElementTheme.Dark,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            CloseButtonText = "关闭",
            Content = body
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1120.0;
        await dialog.ShowAsync();
    }

    /// <summary>圆形磨砂图标按钮（悬停与按压带 GPU 弹簧反馈）。先请求服务器，成功后再更新界面。</summary>
    private Button ActionButton(string glyph, string text, Func<MediaServerClient, Task<string?>> action, Windows.UI.Color? activeTint = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 15 };
        if (activeTint is { } tint) icon.Foreground = new SolidColorBrush(tint);
        var button = new Button { Content = icon, Style = VelaStyles.HeroCircleButton };
        if (activeTint is { } borderTint)
        {
            button.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x88, borderTint.R, borderTint.G, borderTint.B));
        }
        AutomationProperties.SetName(button, text);
        ToolTipService.SetToolTip(button, text);
        VelaMotion.AttachPressSpring(button);
        button.Click += async (_, _) =>
        {
            if (Client is not { } client) return;
            button.IsEnabled = false;
            try
            {
                var message = await action(client);
                _notice = message is null ? null : (message, false);
            }
            catch (ApiException error)
            {
                _notice = (error.Kind == ApiErrorKind.Unauthorized || error.StatusCode == 403 ? "当前账号没有权限执行此操作" : error.Message, true);
            }
            Refresh();
        };
        return button;
    }

    // 播放

    private MediaSourceInfo? SelectedSource(DetailContent content) =>
        (content.SourceOptions.FirstOrDefault(option => option.Id == _selection.SourceId) ?? content.SourceOptions.FirstOrDefault())?.Source;

    /// <summary>播放按钮对应的条目：可播放条目为自身（选中合并条目的版本时为该条目），剧集为下一集（无下一集时自动回退首集未看/第一集）。</summary>
    private MediaItem? PlayTarget(DetailContent content)
    {
        var item = _item ?? content.Item;
        if (item.Kind.IsPlayable())
        {
            return content.SourceOptions.FirstOrDefault(option => option.Id == _selection.SourceId)?.Item is { } owner && owner.Id != item.Id ? owner : item;
        }
        if (item.Kind == MediaItemKind.Series)
        {
            return content.NextUp
                ?? _seasonEpisodes?.FirstOrDefault(episode => !episode.IsPlayed)
                ?? _seasonEpisodes?.FirstOrDefault()
                ?? content.SiblingEpisodes.FirstOrDefault(episode => !episode.IsPlayed)
                ?? content.SiblingEpisodes.FirstOrDefault();
        }
        if (item.Kind == MediaItemKind.Season)
        {
            return content.SiblingEpisodes.FirstOrDefault(episode => !episode.IsPlayed) ?? content.SiblingEpisodes.FirstOrDefault();
        }
        if (item.Kind is MediaItemKind.BoxSet or MediaItemKind.Playlist)
        {
            return content.CollectionItems.FirstOrDefault(entry => entry.Kind.IsPlayable());
        }
        return null;
    }

    /// <summary>「播放」；续播时为「继续播放 · 12:34」；剧集为「第 1 季 · 5 集」加位置。</summary>
    private static string PlayLabel(MediaItem target)
    {
        var parts = new List<string>();
        var resuming = target.PlaybackPositionTicks is > 0 && target.PlayedFraction is < 0.95;
        parts.Add(resuming ? "继续播放" : "播放");
        if (target.Kind == MediaItemKind.Episode && target.IndexNumber is { } episode)
        {
            parts.Add(target.ParentIndexNumber is { } season ? $"第 {season} 季 · {episode} 集" : $"{episode} 集");
        }
        if (resuming) parts.Add(MediaFormat.Timecode(Ticks.Seconds(target.PlaybackPositionTicks!.Value)));
        return string.Join(" · ", parts);
    }

    private void Play(DetailContent content, PlaybackOptions? overrides = null, MediaItem? target = null)
    {
        target ??= PlayTarget(content);
        if (target is null) return;
        var options = (overrides ?? new PlaybackOptions()) with
        {
            // 预选的版本 / 音轨 / 字幕只对本条目有效；剧集页播放下一集时使用服务器默认。
            MediaSourceId = target.Kind == (_item ?? content.Item).Kind ? _selection.SourceId : null,
            AudioStreamIndex = target.Kind == (_item ?? content.Item).Kind ? _selection.AudioIndex : null,
            SubtitleStreamIndex = target.Kind == (_item ?? content.Item).Kind ? _selection.SubtitleIndex : null,
            PartIds = _parts.Count > 1 ? [.. _parts.Select(part => part.Id)] : null,
            PartsSourceId = _parts.Count > 1 ? _partsSourceId : null
        };
        App.Play(PlaybackRequest.ForItem(target, options));
    }

    // 季与单集

    private IEnumerable<UIElement> SeasonSections(DetailContent content, string? currentEpisodeId)
    {
        var selected = content.Seasons.FirstOrDefault(season => season.Id == _seasonId) ?? content.Seasons[0];
        var seriesId = content.Item.Kind == MediaItemKind.Series ? content.Item.Id : content.Item.SeriesId ?? content.Item.Id;
        var seriesTitle = content.Item.Kind == MediaItemKind.Series ? content.Item.Name : content.Item.SeriesName ?? content.Item.Name;

        UIElement seasonHeader;
        if (content.Seasons.Count > 1)
        {
            var menu = new MenuFlyout();
            foreach (var season in content.Seasons)
            {
                var entry = new ToggleMenuFlyoutItem
                {
                    Text = season.UnplayedItemCount is > 0 and var unplayed ? $"{season.Name}（{unplayed} 集未看）" : season.Name,
                    IsChecked = season.Id == selected.Id
                };
                entry.Click += (_, _) =>
                {
                    if (_seasonId == season.Id) return;
                    _seasonId = season.Id;
                    Refresh();
                    _ = LoadSeasonAsync(content);
                };
                menu.Items.Add(entry);
            }
            var picker = new DropDownButton
            {
                Content = VelaStyles.SingleLine(selected.Name, VelaStyles.Subtitle),
                Flyout = menu,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 6, 10, 6),
                Background = (Brush)Application.Current.Resources["VelaCardSurfaceBrush"],
                BorderBrush = (Brush)Application.Current.Resources["VelaCardBorderBrush"],
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(picker, $"季：{selected.Name}");
            seasonHeader = picker;
        }
        else
        {
            seasonHeader = VelaStyles.SingleLine(string.IsNullOrEmpty(selected.Name) ? "剧集" : selected.Name, VelaStyles.Subtitle);
        }

        var downloadSeason = new Button
        {
            Style = VelaStyles.HeroCircleButton,
            Content = new FontIcon { Glyph = "\uE896", FontSize = 15 }
        };
        AutomationProperties.SetName(downloadSeason, "下载本季");
        ToolTipService.SetToolTip(downloadSeason, "下载本季");
        VelaMotion.AttachPressSpring(downloadSeason);
        downloadSeason.Click += async (_, _) =>
        {
            if (XamlRoot is not { } root) return;
            await DownloadDialogs.ShowSeasonAsync(App, root, content.Item.ServerId, seriesId, selected.Id, $"{seriesTitle} · {selected.Name}");
        };
        var headerRow = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(downloadSeason, 1);
        headerRow.Children.Add(seasonHeader);
        headerRow.Children.Add(downloadSeason);
        yield return headerRow;

        if (_seasonError is { } error) yield return Failure(error, () => _ = LoadSeasonAsync(content));
        else if (_seasonEpisodes is null) yield return Loading();
        else if (_seasonEpisodes.Count == 0) yield return Paragraph("这一季还没有单集。");
        else
        {
            foreach (var section in EpisodeSections(null, _seasonEpisodes, currentEpisodeId)) yield return section;
        }
    }

    /// <summary>单集网格；超过 30 集时按区间分段，默认定位到当前集 / 下一集所在的段。</summary>
    /// <param name="currentId">当前集（单集页）或下一集（剧集页），卡片上标出。</param>
    private IEnumerable<UIElement> EpisodeSections(string? title, IReadOnlyList<MediaItem> episodes, string? currentId)
    {
        if (title is not null) yield return SectionTitle(title);
        var pages = EpisodePaging.Count(episodes.Count);
        var page = Math.Clamp(_episodePage ?? EpisodePaging.InitialPage(episodes, currentId), 0, Math.Max(pages - 1, 0));
        if (pages > 1)
        {
            var bar = new VelaPillBar<int>(
                Enumerable.Range(0, pages).Select(index => (index, EpisodePaging.Label(episodes, index))),
                page,
                index =>
                {
                    _episodePage = index;
                    Refresh();
                });
            // 「→| 跳到最新一集」快捷按钮，对齐 Apple / specs 长篇剧集追更体验。
            var jumpLatest = new Button
            {
                Style = VelaStyles.SubtleButton,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = page < pages - 1,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children = { new FontIcon { Glyph = "\uE893", FontSize = 12 }, new TextBlock { Text = "最新一集", Style = VelaStyles.Caption } }
                }
            };
            AutomationProperties.SetName(jumpLatest, "跳到最新一集");
            jumpLatest.Click += (_, _) =>
            {
                _episodePage = pages - 1;
                Refresh();
            };

            var pagerRow = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
            pagerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pagerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(jumpLatest, 1);
            pagerRow.Children.Add(bar);
            pagerRow.Children.Add(jumpLatest);
            yield return pagerRow;
        }
        var width = Layout == VelaLayout.Compact ? 220.0 : 280;
        var visible = episodes.Take(EpisodePaging.Range(page, episodes.Count)).ToList();
        var grid = new ItemsRepeater
        {
            ItemTemplate = new MediaCardFactory(), Margin = new Thickness(PageMargin, 0, PageMargin, 0),
            Layout = new UniformGridLayout
            {
                MinItemWidth = width, MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                ItemsJustification = UniformGridLayoutItemsJustification.Start
            },
            ItemsSource = visible.Select(episode => Cards.Resume(episode, width) with
            {
                Title = episode.IndexNumber is { } number ? $"{number}. {episode.Name}" : episode.Name,
                Subtitle = MediaFormat.Runtime(episode.RunTimeTicks),
                Caption = episode.Id == currentId ? ((_item ?? seed).Kind == MediaItemKind.Episode ? "当前" : "下一集") : MediaPresentation.RemainingCaption(episode),
                IsPlayed = episode.IsPlayed
            }).ToList()
        };
        CardSizing.FillGrid(grid, width);
        yield return grid;
    }

    // 播放资源

    /// <summary>版本卡（按清晰度排序）+ 线路、音轨、字幕菜单。</summary>
    private StackPanel Sources(DetailContent content)
    {
        var panel = new StackPanel { Spacing = VelaTheme.SpacingM };
        panel.Children.Add(SectionTitle("播放资源"));
        var selected = SelectedSource(content);
        if (content.SourceOptions.Count > 1)
        {
            var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM, Padding = new Thickness(PageMargin, 0, PageMargin, 0) };
            foreach (var (groupTitle, options) in MediaFormat.GroupByResolution(content.SourceOptions))
            {
                foreach (var option in options) cards.Children.Add(SourceCard(content, option, groupTitle, option.Source.Id == selected?.Id));
            }
            panel.Children.Add(new HorizontalPager(cards));
        }
        else if (selected is not null)
        {
            panel.Children.Add(Paragraph(MediaFormat.SourceSummary(selected)));
        }
        if (selected is null) return panel;

        var menus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        if (App.Servers.Servers.FirstOrDefault(server => server.Id == seed.ServerId) is { Lines.Count: > 1 } server)
        {
            menus.Children.Add(Picker("线路", LineRouting.DisplayName(server.ActiveLine), server.Lines.Select(line =>
                (LineRouting.DisplayName(line), line.Url.Host, line.Id == server.ActiveLineId, (Action)(() => App.LineRouter.SwitchManually(server.Id, line.Id))))));
        }
        if (selected.AudioStreams.Count > 0)
        {
            var isMuted = _selection.AudioIndex == -1;
            var current = isMuted ? null : selected.AudioStreams.FirstOrDefault(stream => stream.Index == _selection.AudioIndex) ?? selected.AudioStreams[0];
            var entries = new List<(string, string, bool, Action)>
            {
                ("关闭（静音）", "静音起播", isMuted, () => _selection = _selection with { AudioIndex = -1 })
            };
            entries.AddRange(selected.AudioStreams.Select(stream =>
            {
                var (primary, secondary) = MediaFormat.StreamTexts(stream);
                return (primary, secondary, !isMuted && stream.Index == current?.Index, (Action)(() => _selection = _selection with { AudioIndex = stream.Index }));
            }));
            menus.Children.Add(Picker("音轨", isMuted ? "静音" : MediaFormat.StreamTexts(current!).Primary, entries));
        }
        if (selected.SubtitleStreams.Count > 0)
        {
            var current = selected.SubtitleStreams.FirstOrDefault(stream => stream.Index == _selection.SubtitleIndex);
            var entries = new List<(string, string, bool, Action)> { ("关闭", "", current is null, () => _selection = _selection with { SubtitleIndex = -1 }) };
            entries.AddRange(selected.SubtitleStreams.Select(stream =>
            {
                var (primary, secondary) = MediaFormat.StreamTexts(stream);
                return (primary, secondary, stream.Index == current?.Index, (Action)(() => _selection = _selection with { SubtitleIndex = stream.Index }));
            }));
            menus.Children.Add(Picker("字幕", current is null ? "关闭" : MediaFormat.StreamTexts(current).Primary, entries));
        }
        panel.Children.Add(menus);
        return panel;
    }

    /// <summary>资源卡：标题为动态范围（无标记时为分辨率 + 编码），下面是清晰度、大小、码率、来源服务器。</summary>
    private ToggleButton SourceCard(DetailContent content, SourceOption option, string resolution, bool isSelected)
    {
        var serverName = content.Alternates.Count > 0 || App.Servers.Servers.Count > 1
            ? App.Servers.Servers.FirstOrDefault(server => server.Id == option.Item.ServerId)?.DisplayName
            : null;
        var facts = string.Join(" · ", new[] { resolution, MediaFormat.Size(option.Source.Size), MediaFormat.Bitrate(option.Source.Bitrate) }.OfType<string>());
        var text = new StackPanel
        {
            Spacing = 4, Width = 260,
            Children =
            {
                VelaStyles.SingleLine(MediaFormat.SourceTitle(option.Source), VelaStyles.BodyStrong),
                VelaStyles.SingleLine(facts, VelaStyles.Caption)
            }
        };
        // 选中态的 ToggleButton 底色为强调色，前景由按钮决定；这里只用透明度区分主次，不指定次要色画刷。
        if (!string.IsNullOrEmpty(option.Source.Name)) text.Children.Add(Faded(VelaStyles.SingleLine(option.Source.Name, VelaStyles.Caption)));
        if (serverName is not null) text.Children.Add(Faded(VelaStyles.SingleLine(serverName, VelaStyles.Caption)));
        var card = new ToggleButton { Content = text, IsChecked = isSelected, Padding = new Thickness(16), HorizontalContentAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(card, $"{MediaFormat.SourceTitle(option.Source)}，{facts}{(isSelected ? "，已选中" : "")}");
        card.Click += (_, _) =>
        {
            // 换版本时音轨 / 字幕重置为该版本的服务器默认值。
            if (_selection.SourceId != option.Id)
            {
                _selection = DetailSelection.For(option.Source);
                _ = LoadPartsAsync(content);
            }
            Refresh();
        };
        return card;
    }

    private static TextBlock Faded(TextBlock text)
    {
        text.Opacity = 0.7;
        return text;
    }

    /// <summary>下拉选择：按钮显示「名称：当前值」，菜单项为主标题 + 副标题。选择后重建页面。</summary>
    private DropDownButton Picker(string name, string current, IEnumerable<(string Primary, string Secondary, bool IsSelected, Action Select)> entries)
    {
        var menu = new MenuFlyout();
        foreach (var (primary, secondary, isSelected, select) in entries)
        {
            var entry = new ToggleMenuFlyoutItem { Text = secondary.Length > 0 ? $"{primary}　{secondary}" : primary, IsChecked = isSelected };
            entry.Click += (_, _) =>
            {
                select();
                Refresh();
            };
            menu.Items.Add(entry);
        }
        var button = new DropDownButton
        {
            Content = $"{name}：{current}",
            Flyout = menu,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 7, 12, 7),
            Background = (Brush)Application.Current.Resources["VelaCardSurfaceBrush"],
            BorderBrush = (Brush)Application.Current.Resources["VelaCardBorderBrush"]
        };
        AutomationProperties.SetName(button, $"{name}：{current}");
        return button;
    }

    // 其他分区

    private TextBlock SectionTitle(string text)
    {
        var title = VelaStyles.SingleLine(text, VelaStyles.Subtitle);
        title.Margin = new Thickness(PageMargin, 0, PageMargin, 0);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return title;
    }

    private TextBlock Paragraph(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 780, LineHeight = 24, Opacity = 0.88,
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PageMargin, 0, PageMargin, 0), IsTextSelectionEnabled = true
    };

    /// <summary>演职人员：圆形头像（没有头像时显示姓名首字），导演 / 编剧在前；点按进入人物页。</summary>
    private StackPanel People(ItemDetails details)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM, Padding = new Thickness(PageMargin, 0, PageMargin, 0) };
        foreach (var person in MediaFormat.OrderedPeople(details.People))
        {
            var role = string.IsNullOrEmpty(person.Role) ? MediaFormat.PersonTypeName(person.Type) : person.Role;
            var picture = new PersonPicture { Width = 88, Height = 88, DisplayName = person.Name };
            if (Client?.PersonImageUrl(person, 200) is { } url) _ = LoadPortraitAsync(picture, url);
            var card = new Button
            {
                Style = VelaStyles.SubtleButton, Padding = new Thickness(VelaTheme.SpacingXS, VelaTheme.SpacingS, VelaTheme.SpacingXS, VelaTheme.SpacingS), Width = 112,
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        picture,
                        Centered(VelaStyles.SingleLine(person.Name, VelaStyles.BodyStrong)),
                        Centered(VelaStyles.SingleLine(role, VelaStyles.CaptionSecondary))
                    }
                }
            };
            AutomationProperties.SetName(card, $"{person.Name}，{role}");
            card.Click += (_, _) => Open(new PersonScreen(person, seed.ServerId));
            row.Children.Add(card);
        }
        return new StackPanel
        {
            Spacing = VelaTheme.SpacingS,
            Children =
            {
                SectionTitle("演职人员"),
                // 箭头对准头像中部，扣除头像下方两行文字的高度。
                new HorizontalPager(row, arrowBottomInset: 56)
            }
        };
    }

    private static TextBlock Centered(TextBlock text)
    {
        text.TextAlignment = TextAlignment.Center;
        return text;
    }

    /// <summary>头像经磁盘缓存加载；失败时保留姓名首字。</summary>
    internal static async Task LoadPortraitAsync(PersonPicture picture, Uri url)
    {
        if (RemoteImage.Loader is not { } loader || await loader(url) is not { } path) return;
        picture.ProfilePicture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 200 };
    }

    /// <summary>媒体信息：视频 / 音频 / 字幕三列，可折叠；末尾是文件路径、容器、大小与入库时间。</summary>
    private Expander MediaInfo(ItemDetails details, MediaSourceInfo source)
    {
        var columns = new Grid { ColumnSpacing = VelaTheme.SpacingXL, RowSpacing = VelaTheme.SpacingL };
        var wide = Layout.IsWide();
        (string Title, string Type)[] kinds = [("视频", "Video"), ("音频", "Audio"), ("字幕", "Subtitle")];
        for (var index = 0; index < kinds.Length; index++)
        {
            if (wide) columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            else columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var column = new StackPanel { Spacing = VelaTheme.SpacingM };
            column.Children.Add(new TextBlock { Text = kinds[index].Title, Style = VelaStyles.BodyStrong });
            foreach (var stream in source.MediaStreams.Where(stream => stream.Type == kinds[index].Type))
            {
                var rows = new StackPanel { Spacing = 2 };
                foreach (var (name, value) in MediaFormat.StreamRows(stream))
                {
                    rows.Children.Add(new TextBlock { Text = $"{name}：{value}", Style = VelaStyles.Caption, IsTextSelectionEnabled = true });
                }
                column.Children.Add(rows);
            }
            if (wide) Grid.SetColumn(column, index);
            else Grid.SetRow(column, index);
            columns.Children.Add(column);
        }
        var file = string.Join("\n", new[]
        {
            (details.Path ?? source.Path) is { Length: > 0 } path ? $"路径：{path}" : null,
            source.Container is { Length: > 0 } container ? $"容器：{container}" : null,
            MediaFormat.Size(source.Size) is { } size ? $"大小：{size}" : null,
            details.DateCreated is { } created ? $"入库时间：{created.LocalDateTime:yyyy-MM-dd HH:mm}" : null
        }.OfType<string>());
        var body = new StackPanel { Spacing = VelaTheme.SpacingL, Children = { columns } };
        if (file.Length > 0) body.Children.Add(new TextBlock { Text = file, Style = VelaStyles.CaptionSecondary, IsTextSelectionEnabled = true });
        return new Expander
        {
            Header = "媒体信息", Content = body, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(PageMargin, 0, PageMargin, 0)
        };
    }

    /// <summary>预告片：本地预告片直接播放（播放器接入前不可点）；远程预告片显示 YouTube 封面并交系统打开。</summary>
    private MediaShelf? Trailers(DetailContent content)
    {
        var cards = new List<MediaCardData>();
        cards.AddRange(content.Trailers.Select(trailer => Cards.Resume(trailer) with
        {
            Subtitle = MediaFormat.Runtime(trailer.RunTimeTicks),
            Open = App.CanPlay ? () => App.Play(PlaybackRequest.ForItem(trailer, new PlaybackOptions { StartFromBeginning = true })) : null
        }));
        cards.AddRange(content.Details.RemoteTrailers.Select(trailer => new MediaCardData
        {
            Title = trailer.Name ?? "预告片", Subtitle = trailer.Url.Host, ImageUrl = MediaFormat.YouTubeThumbnail(trailer.Url),
            Shape = MediaCardShape.Landscape, Width = Cards.LandscapeWidth, PlaceholderGlyph = "",
            Open = () => _ = Windows.System.Launcher.LaunchUriAsync(trailer.Url)
        }));
        return cards.Count == 0 ? null : new MediaShelf("预告片", cards, PageMargin);
    }

    /// <summary>类型 / 制片公司胶囊：带 id 的可点按进入同类条目网格，没有 id 的只显示名称。</summary>
    private StackPanel? Chips(ItemDetails details)
    {
        var panel = new StackPanel { Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        void AddRow(string title, IReadOnlyList<ItemDetails.NamedId> values, Func<string, ItemQuery> query)
        {
            if (values.Count == 0) return;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS };
            row.Children.Add(new TextBlock { Text = title, Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center, Width = 72 });
            foreach (var value in values)
            {
                var chip = new Button { Content = value.Name, IsEnabled = value.Id is not null };
                if (value.Id is { } id)
                {
                    chip.Click += (_, _) => Open(new QueryGridScreen(value.Name, seed.ServerId, query(id), new LibrarySort(ItemSortField.PremiereDate, true)));
                }
                row.Children.Add(chip);
            }
            panel.Children.Add(new HorizontalPager(row));
        }
        // Emby 不返回 GenreItems 时退回只有名称的类型列表。
        var genres = details.GenreItems.Count > 0 ? details.GenreItems : [.. details.Item.Genres.Select(genre => new ItemDetails.NamedId(null, genre))];
        AddRow("类型", genres, id => new ItemQuery { IncludeItemTypes = ["Movie", "Series"], Recursive = true, GenreIds = [id] });
        AddRow("制片公司", details.StudioItems, id => new ItemQuery { IncludeItemTypes = ["Movie", "Series"], Recursive = true, StudioIds = [id] });
        return panel.Children.Count == 0 ? null : panel;
    }

    private StackPanel? Links(MediaItem item)
    {
        var links = ExternalLink.For(item).Where(link => Preferences.ShowDoubanLink || link.Name != "豆瓣").ToList();
        if (links.Count == 0) return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin - 12, 0, PageMargin, 0) };
        foreach (var link in links) row.Children.Add(new HyperlinkButton { Content = link.Name, NavigateUri = link.Url });
        return row;
    }
}

/// <summary>人物页：头像、生卒与年龄、出生地、简介；本服务器作品网格（按上映倒序，可按电影 / 剧集筛选）。</summary>
internal sealed class PersonScreen(ItemDetails.Person person, string serverId) : LoadedScreen<PersonContent>
{
    /// <summary>null 为全部。</summary>
    private MediaItemKind? _filter;

    public override string Title => person.Name;

    protected override MediaServerClient? Client => App.Client(serverId);

    protected override Task<PersonContent> LoadAsync(MediaServerClient client) => DetailLoader.LoadPersonAsync(client, person.Id);

    protected override UIElement BuildLoaded(PersonContent content)
    {
        var picture = new PersonPicture { Width = 160, Height = 160, DisplayName = person.Name };
        if (Client?.PersonImageUrl(person with { PrimaryImageTag = content.Details.Item.ImageTags.GetValueOrDefault(MediaImageKind.Primary) ?? person.PrimaryImageTag }, 400) is { } url)
        {
            _ = ItemDetailScreen.LoadPortraitAsync(picture, url);
        }
        var facts = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = person.Name, Style = VelaStyles.Title };
        AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        facts.Children.Add(name);
        if (content.LifeText(DateOnly.FromDateTime(DateTime.Today)) is { } life) facts.Children.Add(new TextBlock { Text = life, Style = VelaStyles.BodySecondary });
        if (content.Details.ProductionLocations.FirstOrDefault() is { Length: > 0 } place) facts.Children.Add(new TextBlock { Text = place, Style = VelaStyles.BodySecondary });
        var header = new StackPanel
        {
            Orientation = Layout == VelaLayout.Compact ? Orientation.Vertical : Orientation.Horizontal, Spacing = VelaTheme.SpacingXL,
            Margin = new Thickness(PageMargin, VelaTheme.SpacingL, PageMargin, 0), Children = { picture, facts }
        };

        var sections = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, 0, 0, VelaTheme.SpacingXL) };
        sections.Children.Add(header);
        if (content.Details.Item.Overview is { Length: > 0 } overview)
        {
            sections.Children.Add(new TextBlock
            {
                Text = overview, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(PageMargin, 0, PageMargin, 0), IsTextSelectionEnabled = true
            });
        }

        var bar = new SelectorBar { Margin = new Thickness(PageMargin - 12, 0, PageMargin, 0) };
        foreach (var (kind, title) in ((MediaItemKind?, string)[])[(null, "全部"), (MediaItemKind.Movie, "电影"), (MediaItemKind.Series, "剧集")])
        {
            bar.Items.Add(new SelectorBarItem { Text = title, Tag = title, IsSelected = kind == _filter });
        }
        bar.SelectionChanged += (sender, args) =>
        {
            MediaItemKind? chosen = sender.SelectedItem?.Tag switch { "电影" => MediaItemKind.Movie, "剧集" => MediaItemKind.Series, _ => null };
            if (chosen == _filter) return;
            _filter = chosen;
            Refresh();
        };
        sections.Children.Add(bar);

        var works = content.Works.Where(work => _filter is null || work.Kind == _filter).ToList();
        sections.Children.Add(works.Count == 0
            ? Message("", "没有作品", "这台服务器上没有该人物参与的作品。")
            : CardSizing.FillGrid(new ItemsRepeater
            {
                ItemTemplate = new MediaCardFactory(), Margin = new Thickness(PageMargin, 0, PageMargin, 0),
                Layout = new UniformGridLayout
                {
                    MinItemWidth = Layout.PosterWidth(), MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                    ItemsJustification = UniformGridLayoutItemsJustification.Start
                },
                ItemsSource = works.Select(work => Cards.Poster(work)).ToList()
            }, Layout.PosterWidth()));
        return new ScrollViewer { Content = sections };
    }
}
