using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;
using Windows.UI;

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

    public override string Title => (_item ?? seed).Name;

    protected override MediaServerClient? Client => App.Client(seed.ServerId);

    private LibraryPreferences Preferences => App.LibraryPreferences;

    protected override async Task<DetailContent> LoadAsync(MediaServerClient client)
    {
        var content = await DetailLoader.LoadAsync(client, seed);
        _item = content.Item;
        _selection = DetailSelection.Initial(content.SourceOptions, Preferences.PreferredVersion);
        if (content.Item.Kind == MediaItemKind.Series)
        {
            _seasonId ??= content.DefaultSeasonId;
            _ = LoadSeasonAsync(content);
        }
        return content;
    }

    /// <summary>加载所选季的单集；返回前季已被再次切换则丢弃结果。</summary>
    private async Task LoadSeasonAsync(DetailContent content)
    {
        if (Client is not { } client || _seasonId is not { } seasonId) return;
        _seasonEpisodes = null;
        _seasonError = null;
        _episodePage = null;
        var (episodes, error) = await TryLoad(() => client.EpisodesAsync(content.Item.Id, seasonId));
        if (_seasonId != seasonId) return;
        _seasonEpisodes = episodes;
        _seasonError = error;
        Refresh();
    }

    protected override UIElement BuildLoaded(DetailContent content)
    {
        var item = _item ?? content.Item;
        var stack = new StackPanel { Spacing = VelaTheme.SpacingXL, Padding = new Thickness(0, 0, 0, VelaTheme.SpacingXL) };
        stack.Children.Add(Hero(content, item));
        stack.Children.Add(Actions(content, item));
        if (_notice is { } notice)
        {
            stack.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Message = notice.Text, Margin = new Thickness(PageMargin, 0, PageMargin, 0),
                Severity = notice.IsError ? InfoBarSeverity.Error : InfoBarSeverity.Success
            });
        }
        if (!string.IsNullOrEmpty(item.Overview)) stack.Children.Add(Paragraph(item.Overview));
        foreach (var section in Sections(content, item)) stack.Children.Add(section);
        return new ScrollViewer { Content = stack };
    }

    private IEnumerable<UIElement> Sections(DetailContent content, MediaItem item)
    {
        if (item.Kind == MediaItemKind.Series && Preferences.ShowEpisodeIndicator && content.Seasons.Count > 0)
        {
            foreach (var section in SeasonSections(content)) yield return section;
        }
        if (item.Kind == MediaItemKind.Episode && Preferences.ShowEpisodeIndicator && content.SiblingEpisodes.Count > 1)
        {
            foreach (var section in EpisodeSections("本季", content.SiblingEpisodes, item.Id)) yield return section;
        }
        if (item.Kind.IsPlayable() && content.SourceOptions.Count > 0) yield return Sources(content);
        if (content.Parts.Count > 1)
        {
            yield return new MediaShelf(
                "附加片段", [.. content.Parts.Select((part, index) => Cards.Resume(part) with { Subtitle = $"第 {index + 1} 段" })], PageMargin);
        }
        if (item.Chapters.Count > 1 && Client is { } client)
        {
            yield return new MediaShelf("章节", [.. item.Chapters.Select((chapter, index) => new MediaCardData
            {
                Title = string.IsNullOrEmpty(chapter.Name) ? $"章节 {index + 1}" : chapter.Name,
                Subtitle = MediaFormat.Timecode(chapter.Start),
                ImageUrl = client.ChapterImageUrl(item.Id, index, chapter, 480),
                Shape = MediaCardShape.Landscape, Width = 220, PlaceholderGlyph = "",
                // 点按从该章节起播；播放器接入前不可点。
                Open = App.CanPlay ? () => Play(content, new PlaybackOptions { StartPosition = chapter.Start }) : null
            })], PageMargin);
        }
        if (Preferences.ShowCast && content.Details.People.Count > 0) yield return People(content.Details);
        if (Preferences.ShowMediaInfo && SelectedSource(content) is { } source) yield return MediaInfo(content.Details, source);
        if (item.BackdropImageTags.Count > 1 && Client is { } imageClient)
        {
            yield return new MediaShelf("剧照", [.. imageClient.BackdropImageUrls(item, 640).Select((url, index) => new MediaCardData
            {
                Title = "", ImageUrl = url, Shape = MediaCardShape.Landscape, Width = 300, PlaceholderGlyph = ""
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

    /// <summary>头图：背景图铺满并向下渐隐，左下为 Logo（没有时为标题）与「日期 · 类型 · 时长 · 连载状态」。</summary>
    private Grid Hero(DetailContent content, MediaItem item)
    {
        var client = Client;
        var height = Layout switch { VelaLayout.Compact => 260.0, VelaLayout.Regular => 380, _ => 480 };
        var usePoster = Preferences.DetailHeaderStyle == ArtworkStyle.Poster;
        var image = new RemoteImage("")
        {
            Source = client is null ? null : (usePoster ? null : client.ImageUrl(item, MediaImageKind.Backdrop, 1920)) ?? client.ImageUrl(item, MediaImageKind.Primary, 800),
            DecodePixelWidth = 1920
        };
        var scrim = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.3), EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xE0, 0, 0, 0), Offset = 1 }
                }
            }
        };
        var white = new SolidColorBrush(Colors.White);
        var info = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(PageMargin, 0, PageMargin, VelaTheme.SpacingL) };
        if (item.Kind is MediaItemKind.Episode or MediaItemKind.Season && item.SeriesName is { } seriesName)
        {
            info.Children.Add(new TextBlock { Text = seriesName, Foreground = white, Opacity = 0.85 });
        }
        if (client?.LogoUrl(item, 600) is { } logo)
        {
            info.Children.Add(new RemoteImage("")
            {
                Source = logo, Stretch = Stretch.Uniform, Height = 96, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent)
            });
        }
        var title = new TextBlock
        {
            Text = item.EpisodeLabel is { } label ? $"{label} - {item.Name}" : item.Name, Foreground = white, FontWeight = FontWeights.Bold,
            FontSize = client?.LogoUrl(item, 600) is null ? 32 : 18, TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        info.Children.Add(title);
        var meta = MediaFormat.MetadataLine(content.Details);
        if (meta.Length > 0) info.Children.Add(new TextBlock { Text = meta, Foreground = white, Opacity = 0.85, TextWrapping = TextWrapping.Wrap });
        if (content.Details.Taglines.FirstOrDefault() is { Length: > 0 } tagline)
        {
            info.Children.Add(new TextBlock { Text = tagline, Foreground = white, Opacity = 0.7, FontStyle = Windows.UI.Text.FontStyle.Italic });
        }
        return new Grid { Height = height, Children = { image, scrim, info } };
    }

    private StackPanel Actions(DetailContent content, MediaItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        if (App.CanPlay && PlayTarget(content) is { } target)
        {
            var play = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"], Content = PlayLabel(target) };
            play.Click += (_, _) => Play(content, null, target);
            row.Children.Add(play);
        }
        row.Children.Add(ActionButton(item.IsPlayed ? "" : "", item.IsPlayed ? "已看" : "标记为已看", async client =>
        {
            var target = !item.IsPlayed;
            await client.SetPlayedAsync(item.Id, target);
            _item = item with { IsPlayed = target, PlaybackPositionTicks = target ? 0 : item.PlaybackPositionTicks };
            return null;
        }));
        row.Children.Add(ActionButton(item.IsFavorite ? "" : "", item.IsFavorite ? "已收藏" : "收藏", async client =>
        {
            var target = !item.IsFavorite;
            await client.SetFavoriteAsync(item.Id, target);
            _item = item with { IsFavorite = target };
            return null;
        }));
        // 服务器在后台刷新，完成时间不确定：只提示已提交，不等待结果。
        row.Children.Add(ActionButton("", "刷新元数据", async client =>
        {
            await client.RefreshMetadataAsync(item.Id);
            return "已提交刷新，服务器完成后重新打开本页即可看到更新";
        }));
        if (item.CommunityRating is > 0 and var rating)
        {
            row.Children.Add(new TextBlock { Text = $"★ {rating:F1}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold });
        }
        if (!string.IsNullOrEmpty(item.OfficialRating))
        {
            row.Children.Add(new TextBlock { Text = item.OfficialRating, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        }
        return row;
    }

    /// <summary>先请求服务器，成功后再更新界面；失败时显示原因，状态不变。</summary>
    private Button ActionButton(string glyph, string text, Func<MediaServerClient, Task<string?>> action)
    {
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } }
            }
        };
        AutomationProperties.SetName(button, text);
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

    /// <summary>播放按钮对应的条目：可播放条目为自身（选中合并条目的版本时为该条目），剧集为下一集；都没有时为 null。</summary>
    private MediaItem? PlayTarget(DetailContent content)
    {
        var item = _item ?? content.Item;
        if (item.Kind.IsPlayable())
        {
            return content.SourceOptions.FirstOrDefault(option => option.Id == _selection.SourceId)?.Item is { } owner && owner.Id != item.Id ? owner : item;
        }
        return item.Kind == MediaItemKind.Series ? content.NextUp : null;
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
            PartIds = content.Parts.Count > 1 ? [.. content.Parts.Select(part => part.Id)] : null
        };
        App.Play(PlaybackRequest.ForItem(target, options));
    }

    // 季与单集

    private IEnumerable<UIElement> SeasonSections(DetailContent content)
    {
        var selected = content.Seasons.FirstOrDefault(season => season.Id == _seasonId) ?? content.Seasons[0];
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
            Content = new TextBlock { Text = selected.Name, FontSize = 20, FontWeight = FontWeights.SemiBold }, Flyout = menu,
            Margin = new Thickness(PageMargin, 0, PageMargin, 0), HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(picker, $"季：{selected.Name}");
        yield return picker;

        if (_seasonError is { } error) yield return Failure(error, () => _ = LoadSeasonAsync(content));
        else if (_seasonEpisodes is null) yield return Loading();
        else if (_seasonEpisodes.Count == 0) yield return Paragraph("这一季还没有单集。");
        else
        {
            foreach (var section in EpisodeSections(null, _seasonEpisodes, content.NextUp?.Id)) yield return section;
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
            var bar = new SelectorBar { Margin = new Thickness(PageMargin - 12, 0, PageMargin, 0) };
            for (var index = 0; index < pages; index++)
            {
                bar.Items.Add(new SelectorBarItem { Text = EpisodePaging.Label(episodes, index), Tag = index, IsSelected = index == page });
            }
            bar.SelectionChanged += (sender, args) =>
            {
                if (sender.SelectedItem?.Tag is not int index || index == page) return;
                _episodePage = index;
                Refresh();
            };
            yield return bar;
        }
        var width = Layout == VelaLayout.Compact ? 220.0 : 280;
        var visible = episodes.Take(EpisodePaging.Range(page, episodes.Count)).ToList();
        yield return new ItemsRepeater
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
                Caption = episode.Id == currentId ? (title is null ? "下一集" : "当前") : MediaPresentation.RemainingCaption(episode),
                IsPlayed = episode.IsPlayed
            }).ToList()
        };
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
            var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM };
            foreach (var (groupTitle, options) in MediaFormat.GroupByResolution(content.SourceOptions))
            {
                foreach (var option in options) cards.Children.Add(SourceCard(content, option, groupTitle, option.Source.Id == selected?.Id));
            }
            panel.Children.Add(new ScrollViewer
            {
                Content = cards, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(PageMargin, 0, PageMargin, 8)
            });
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
            var current = selected.AudioStreams.FirstOrDefault(stream => stream.Index == _selection.AudioIndex) ?? selected.AudioStreams[0];
            menus.Children.Add(Picker("音轨", MediaFormat.StreamTexts(current).Primary, selected.AudioStreams.Select(stream =>
            {
                var (primary, secondary) = MediaFormat.StreamTexts(stream);
                return (primary, secondary, stream.Index == current.Index, (Action)(() => _selection = _selection with { AudioIndex = stream.Index }));
            })));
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
                new TextBlock { Text = MediaFormat.SourceTitle(option.Source), FontSize = 18, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = facts, Opacity = 0.8 }
            }
        };
        if (!string.IsNullOrEmpty(option.Source.Name)) text.Children.Add(new TextBlock { Text = option.Source.Name, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        if (serverName is not null) text.Children.Add(new TextBlock { Text = serverName, Opacity = 0.6 });
        var card = new ToggleButton { Content = text, IsChecked = isSelected, Padding = new Thickness(16), HorizontalContentAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(card, $"{MediaFormat.SourceTitle(option.Source)}，{facts}{(isSelected ? "，已选中" : "")}");
        card.Click += (_, _) =>
        {
            // 换版本时音轨 / 字幕重置为该版本的服务器默认值。
            if (_selection.SourceId != option.Id) _selection = DetailSelection.For(option.Source);
            Refresh();
        };
        return card;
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
        var button = new DropDownButton { Content = $"{name}：{current}", Flyout = menu };
        AutomationProperties.SetName(button, $"{name}：{current}");
        return button;
    }

    // 其他分区

    private TextBlock SectionTitle(string text)
    {
        var title = new TextBlock { Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return title;
    }

    private TextBlock Paragraph(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(PageMargin, 0, PageMargin, 0), IsTextSelectionEnabled = true
    };

    /// <summary>演职人员：圆形头像（没有头像时显示姓名首字），导演 / 编剧在前；点按进入人物页。</summary>
    private StackPanel People(ItemDetails details)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM, Padding = new Thickness(PageMargin, 0, PageMargin, 8) };
        foreach (var person in MediaFormat.OrderedPeople(details.People))
        {
            var role = string.IsNullOrEmpty(person.Role) ? MediaFormat.PersonTypeName(person.Type) : person.Role;
            var picture = new PersonPicture { Width = 88, Height = 88, DisplayName = person.Name };
            if (Client?.PersonImageUrl(person, 200) is { } url) _ = LoadPortraitAsync(picture, url);
            var card = new Button
            {
                Padding = new Thickness(4), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), Width = 112,
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        picture,
                        new TextBlock { Text = person.Name, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = role, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Opacity = 0.65 }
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
                new ScrollViewer
                {
                    Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollMode = ScrollMode.Disabled
                }
            }
        };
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
            column.Children.Add(new TextBlock { Text = kinds[index].Title, FontWeight = FontWeights.SemiBold });
            foreach (var stream in source.MediaStreams.Where(stream => stream.Type == kinds[index].Type))
            {
                var rows = new StackPanel { Spacing = 2 };
                foreach (var (name, value) in MediaFormat.StreamRows(stream))
                {
                    rows.Children.Add(new TextBlock { Text = $"{name}：{value}", TextWrapping = TextWrapping.Wrap, FontSize = 13, IsTextSelectionEnabled = true });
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
        if (file.Length > 0) body.Children.Add(new TextBlock { Text = file, TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.8, IsTextSelectionEnabled = true });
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
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Width = 72 });
            foreach (var value in values)
            {
                var chip = new Button { Content = value.Name, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 4, 12, 4), IsEnabled = value.Id is not null };
                if (value.Id is { } id)
                {
                    chip.Click += (_, _) => Open(new QueryGridScreen(value.Name, seed.ServerId, query(id), new LibrarySort(ItemSortField.PremiereDate, true)));
                }
                row.Children.Add(chip);
            }
            panel.Children.Add(new ScrollViewer
            {
                Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled
            });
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
        facts.Children.Add(new TextBlock { Text = person.Name, FontSize = 28, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (content.LifeText(DateOnly.FromDateTime(DateTime.Today)) is { } life) facts.Children.Add(new TextBlock { Text = life, Opacity = 0.8 });
        if (content.Details.ProductionLocations.FirstOrDefault() is { Length: > 0 } place) facts.Children.Add(new TextBlock { Text = place, Opacity = 0.8 });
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
            : new ItemsRepeater
            {
                ItemTemplate = new MediaCardFactory(), Margin = new Thickness(PageMargin, 0, PageMargin, 0),
                Layout = new UniformGridLayout
                {
                    MinItemWidth = Layout.PosterWidth(), MinColumnSpacing = VelaTheme.SpacingM, MinRowSpacing = VelaTheme.SpacingL,
                    ItemsJustification = UniformGridLayoutItemsJustification.Start
                },
                ItemsSource = works.Select(work => Cards.Poster(work)).ToList()
            });
        return new ScrollViewer { Content = sections };
    }
}
