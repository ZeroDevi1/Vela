using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>详情子区域结果，成功空页与失败分别展示。</summary>
    /// <param name="Page">成功页面，失败为 null。</param>
    /// <param name="Error">脱敏失败原因，成功为 null。</param>
    private sealed record DetailSection(MediaPage? Page, string? Error);
    /// <summary>详情页当前季的单集分页偏移，切换条目归零。</summary>
    private int _detailChildrenStart;
    /// <summary>详情页主体图片与人员卡片，翻页时与新子项一起保留图片加载。</summary>
    private MediaCard[] _detailFixedCards = [];
    /// <summary>按服务端标签构造的详情筛选入口。</summary>
    /// <param name="Value">实际标签或流派文本。</param>
    /// <param name="IsGenre">true 为流派，false 为标签。</param>
    private sealed record DetailFilter(string Value, bool IsGenre);

    /// <summary>读取完整详情及关联区域，跨账号候选数据准备好后才切换当前身份。</summary>
    /// <param name="itemId">所属账号的条目 ID。</param>
    /// <param name="account">固定来源账号。</param>
    /// <param name="token">离页或取消请求的信号。</param>
    /// <param name="childrenStart">子项页的零起点偏移；恢复历史或定位时保留，默认从首批开始。</param>
    /// <param name="replacement">自动重选已验证的候选客户端；读取成功后提交，失败释放。</param>
    /// <param name="expectedCatalog">从目录打开时重新校验的作品身份；不匹配时保持原页面。</param>
    /// <returns>详情原子提交后完成；主体失败保留原页，关联区域独立显示失败。</returns>
    private async Task OpenDetailAsync(string itemId, ServerAccount account, CancellationToken token, int childrenStart = 0,
        MediaServerClient? replacement = null, CatalogIdentity? expectedCatalog = null)
    {
        MediaServerClient? candidate = replacement;
        try
        {
            var client = replacement ?? _client;
            if (replacement is null && (_account?.Id != account.Id || client is null))
            {
                var connected = await new AccountRouteService(RequireStore()).ConnectAsync(account.Id, await RequireStore().ReadTokenAsync(account.Id), token);
                account = connected.Account;
                candidate = connected.Client;
                client = candidate;
            }
            else if (replacement is null) account = _account!;
            if (client is null) throw new InvalidOperationException("详情客户端尚未建立。");
            var detail = await client.GetItemAsync(account.UserId, itemId, token);
            if (detail.Id != itemId) throw new InvalidDataException("详情身份不一致。");
            if (expectedCatalog is not null && !expectedCatalog.Matches(detail)) throw new InvalidDataException("资源已不再匹配目录作品，请重新查找。");
            // 季/单集借用所属系列海报，但播放和导航身份仍是原条目；图片补充失败不阻断详情。
            MediaItem? seriesArtwork = null;
            if (detail.Type is "Season" or "Episode" && detail.Metadata.SeriesId is { } parentSeries)
            {
                try
                {
                    seriesArtwork = await client.GetItemAsync(account.UserId, parentSeries, token);
                    if (seriesArtwork.Id != parentSeries) throw new InvalidDataException("系列海报身份不一致。");
                }
                catch (HttpRequestException) { /* 继续使用当前条目已提供的封面，缺图状态由卡片明确展示。 */ }
            }
            // 主体身份固定后才读子项；推荐失败不能抹掉已经可用的简介和版本信息。
            var childrenTask = ReadDetailSectionAsync(() => ReadDetailChildrenAsync(client, account.UserId, detail, childrenStart, token));
            var partsTask = ReadPartsSectionAsync(client, account.UserId, detail, token);
            var relatedTask = ReadDetailSectionAsync(() => detail.Type == "Person"
                ? client.GetItemsAsync(account.UserId, new MediaQuery { PersonId = detail.Id, Recursive = true, Types = ["Movie", "Series"], Limit = 60 }, token)
                : detail.Type is "Movie" or "Series" ? client.GetSimilarAsync(account.UserId, detail.Id, token) : Task.FromResult(new MediaPage([], 0)));
            await Task.WhenAll(childrenTask, relatedTask, partsTask);
            token.ThrowIfCancellationRequested();
            if (candidate is not null)
            {
                CommitBrowsingRoute(account, candidate);
                // 聚合结果可直接切换详情身份，旧服务器的快捷库不能带入新会话。
                UpdateLibraryNavigation([]);
                ClearLibraryShelves();
                candidate = null;
            }
            RenderDetail(detail, childrenTask.Result, relatedTask.Result, seriesArtwork, childrenStart);
            RenderPartsSection(detail, account, partsTask.Result);
        }
        finally { candidate?.Dispose(); }
    }

    /// <summary>读取季、单集、专辑、歌手曲目或歌单；歌单保持服务端编排顺序，没有子列表的类型返回明确空页。</summary>
    /// <param name="client">固定详情客户端。</param>
    /// <param name="userId">与客户端匹配的用户。</param>
    /// <param name="detail">当前已确认身份的详情。</param>
    /// <param name="start">子项分页偏移，非负。</param>
    /// <param name="token">详情取消信号。</param>
    /// <returns>真实子项页，网络及格式错误向调用方传播。</returns>
    private static Task<MediaPage> ReadDetailChildrenAsync(MediaServerClient client, string userId, MediaItem detail, int start, CancellationToken token) => detail.Type switch
    {
        "Series" => client.GetSeasonsAsync(userId, detail.Id, token),
        "Season" when detail.Metadata.SeriesId is { } seriesId => client.GetEpisodesAsync(userId, seriesId, detail.Id, start, token),
        "Season" => client.GetItemsAsync(userId, new MediaQuery { ParentId = detail.Id, Start = start, Limit = 100, Sort = MediaSort.IndexNumber, Types = ["Episode"] }, token),
        "Episode" when detail.Metadata.SeriesId is { } seriesId && detail.Metadata.SeasonId is { } seasonId => client.GetEpisodesAsync(userId, seriesId, seasonId, start, token),
        "MusicAlbum" => client.GetItemsAsync(userId, new MediaQuery { ParentId = detail.Id, Start = start, Limit = 100, Sort = MediaSort.IndexNumber, Types = ["Audio"] }, token),
        "Playlist" => client.GetPlaylistItemsAsync(userId, detail.Id, start, token),
        "MusicArtist" => client.GetItemsAsync(userId, new MediaQuery { PersonId = detail.Id, Recursive = true, Start = start, Limit = 100, Types = ["Audio"] }, token),
        _ => Task.FromResult(new MediaPage([], 0))
    };

    /// <summary>隔离关联区域的读取错误；用户取消仍使整次页面切换失败。</summary>
    /// <param name="read">只读服务端查询。</param>
    /// <returns>成功页或明确错误文本；主动取消和程序错误继续传播。</returns>
    private static async Task<DetailSection> ReadDetailSectionAsync(Func<Task<MediaPage>> read)
    {
        try { return new(await read(), null); }
        catch (HttpRequestException error) { return new(null, error.StatusCode is { } code ? $"读取失败（HTTP {(int)code}），请刷新重试。" : "连接失败，请刷新重试。"); }
    }

    /// <summary>用真实详情替换页面，所有图片共用一个取消批次。</summary>
    /// <param name="detail">已读取的媒体详情。</param>
    /// <param name="children">季/单集/曲目区域结果。</param>
    /// <param name="related">类似作品或人物作品结果。</param>
    /// <param name="seriesArtwork">服务端明确关联的系列，仅用于海报与背景图回退。</param>
    /// <param name="childrenStart">已读取子项页的实际偏移。</param>
    private void RenderDetail(MediaItem detail, DetailSection children, DetailSection related, MediaItem? seriesArtwork = null, int childrenStart = 0)
    {
        _detailItem = detail;
        DetailActionStatus.Text = "";
        DetailPlaylistButton.IsEnabled = DetailCollectionButton.IsEnabled = true;
        DetailMoreButton.Visibility = detail.Type == "Person" ? Visibility.Collapsed : Visibility.Visible;
        DetailDownloadButton.Visibility = detail.Type is "Movie" or "Episode" or "Video" or "MusicVideo" or "Audio" or "AudioBook" or "Season" or "Series" ? Visibility.Visible : Visibility.Collapsed;
        DetailFavoriteButton.Content = detail.IsFavorite == true ? InterfaceText("DetailUnfavorite", "取消收藏") : InterfaceText("DetailFavorite", "收藏");
        DetailFavoriteButton.IsEnabled = detail.IsFavorite.HasValue;
        DetailPlayedButton.Content = detail.Played == true ? InterfaceText("DetailMarkUnplayed", "标记未看") : InterfaceText("DetailMarkPlayed", "标记已看");
        DetailPlayedButton.IsEnabled = detail.Played.HasValue;
        DetailPlayedButton.Visibility = detail.Type is "Movie" or "Series" or "Season" or "Episode" or "Video" or "Audio" or "AudioBook" ? Visibility.Visible : Visibility.Collapsed;
        _showingDetail = true;
        _detailChildrenStart = 0;
        ShowMediaPage();
        DetailView.Visibility = Visibility.Visible;
        PageHeading.Visibility = Visibility.Collapsed;
        QueryToolbar.Visibility = HomeView.Visibility = ItemsList.Visibility = EmptyLibrary.Visibility = Pagination.Visibility = AggregateStatus.Visibility = Visibility.Collapsed;
        PageTitle.Text = FormatInterfaceText("DetailTitleFormat", "{0}详情", DetailTypeLabel(detail.Type));
        SourceContext.Text = DetailSource.Text = $"{_account!.Kind} / {_account.DisplayName}";
        DetailName.Text = detail.Type == "Season" && detail.Metadata.SeriesName.Length > 0 ? detail.Metadata.SeriesName : detail.Name;
        DetailSeriesLink.Content = detail.Metadata.SeriesName;
        DetailSeriesLink.Visibility = detail.Type is "Season" or "Episode" && detail.Metadata.SeriesId is not null ? Visibility.Visible : Visibility.Collapsed;
        DetailSeasonLink.Content = detail.Metadata.ParentIndexNumber is { } parentSeason ? DetailSeasonLabel(parentSeason) : detail.Metadata.SeasonName;
        DetailSeasonLink.Visibility = detail.Type == "Episode" && detail.Metadata.SeasonId is not null && DetailSeasonLink.Content is string { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        DetailBrowseChildren.Visibility = detail.Type is "Series" or "Season" ? Visibility.Visible : Visibility.Collapsed;
        DetailBrowseChildren.Content = detail.Type == "Series" ? InterfaceText("DetailSelectSeason", "选择季") : InterfaceText("DetailBrowseEpisodes", "浏览剧集");
        DetailOriginalTitle.Text = detail.Metadata.OriginalTitle;
        DetailOriginalTitle.Visibility = detail.Metadata.OriginalTitle.Length > 0 && detail.Metadata.OriginalTitle != detail.Name ? Visibility.Visible : Visibility.Collapsed;
        var ordinal = detail.Type == "Season" && detail.Metadata.IndexNumber is { } seasonIndex ? DetailSeasonLabel(seasonIndex)
            : detail.Type == "Episode" && detail.Metadata.IndexNumber is { } episodeIndex ? $"{(detail.Metadata.ParentIndexNumber is { } parentIndex ? $"S{parentIndex}" : "")}E{episodeIndex}" : "";
        DetailMeta.Text = (ordinal.Length > 0 ? ordinal + " · " : "") + FormatDetailMeta(detail);
        DetailTagline.Text = string.Join("\n", detail.Metadata.Taglines);
        DetailTagline.Visibility = detail.Metadata.Taglines.Count > 0 && DetailTagline.Text != DetailName.Text ? Visibility.Visible : Visibility.Collapsed;
        DetailProgress.Text = detail.PositionTicks > 0 ? FormatInterfaceText("DetailLastPosition", "上次观看到 {0}", TimeSpan.FromTicks(detail.PositionTicks).ToString(@"h\:mm\:ss")) : InterfaceText("DetailNoResume", "尚无续播记录");
        PlayButton.Visibility = detail.Type is "Movie" or "Episode" or "Video" or "Audio" or "AudioBook" or "MusicAlbum" or "Playlist" ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Content = detail.Type is "MusicAlbum" or "Playlist" ? InterfaceText("DetailPlayAll", "播放全部") : detail.PositionTicks > 0 ? InterfaceText("DetailResume", "继续播放") : InterfaceText("DetailPlay", "播放");
        DetailProgress.Visibility = PlayButton.Visibility == Visibility.Visible && detail.PositionTicks > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReadButton.Visibility = detail.Type == "Book" ? Visibility.Visible : Visibility.Collapsed;
        VideoOutputOptions.Visibility = detail.Type is "Movie" or "Episode" or "Video" ? Visibility.Visible : Visibility.Collapsed;
        CompatibleAudioChoice.Visibility = detail.Type is "Audio" or "AudioBook" or "MusicAlbum" or "Playlist" ? Visibility.Visible : Visibility.Collapsed;
        CompatibleAudioChoice.IsChecked = false;
        DetailOverview.Text = string.IsNullOrWhiteSpace(detail.Overview) ? InterfaceText("DetailNoOverview", "暂无简介") : detail.Overview;
        DetailFullOverview.Text = DetailOverview.Text;
        DetailState.Text = string.Join(" · ", new[] { detail.IsFavorite == true ? InterfaceText("DetailFavorited", "已收藏") : "", detail.Played == true ? InterfaceText("DetailPlayed", "已看") : "" }.Where(value => value.Length > 0));
        DetailState.Visibility = DetailState.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailMetadataText.Text = FormatCatalogMetadata(detail);
        DetailMediaInfo.Text = FormatMediaInformation(detail.Metadata);
        DetailMediaInfoSection.Visibility = detail.Metadata.Versions.Count > 0 || detail.Metadata.Streams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailChaptersText.Text = string.Join("\n", detail.Metadata.Chapters.Select(chapter => $"{TimeSpan.FromTicks(chapter.StartTicks):h\\:mm\\:ss}  {chapter.Name}"));
        DetailChaptersSection.Visibility = detail.Metadata.Chapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailEpisodeSearch.Visibility = Visibility.Collapsed;
        DetailEpisodeSearch.Text = "";
        SearchBox.PlaceholderText = detail.Type is "Series" or "Season" ? InterfaceText("SearchEpisodes", "搜索此剧集中的单集") : InterfaceText("SearchServer", "搜索当前服务器");
        SearchBox.Text = "";
        DetailFilters.Children.Clear();
        foreach (var genre in detail.Metadata.Genres) AddDetailFilter(genre, true);
        foreach (var tag in detail.Metadata.Tags) AddDetailFilter(tag, false);
        // 单集优先使用自己的横向剧照；季/系列继续使用竖海报，避免把系列海报裁成剧照。
        var posterItem = detail.Type == "Episode" ? detail : detail.Type == "Season" && detail.PrimaryImageTag is not null ? detail
            : seriesArtwork?.PrimaryImageTag is not null ? seriesArtwork : detail;
        var poster = new MediaCard(posterItem, _account.DisplayName, landscape: detail.Type == "Episode",
            preferBackdrop: detail.Type == "Episode" && detail.PrimaryImageTag is null);
        DetailPosterPanel.DataContext = poster;
        DetailPosterPanel.Visibility = poster.ArtworkTag is not null ? Visibility.Visible : Visibility.Collapsed;
        var artwork = new MediaCard(detail.BackdropImageTag is not null ? detail : seriesArtwork ?? detail, _account.DisplayName, preferBackdrop: true, featured: true);
        DetailBackdropPanel.DataContext = artwork;
        DetailBackdropPanel.Visibility = artwork.UsesBackdrop ? Visibility.Visible : Visibility.Collapsed;
        // 人员身份来自 People，角色作为副标题；缺少人员 ID 时显示文本而不伪造链接。
        var people = detail.Metadata.People.Where(person => person.Id is not null).Select(person => new MediaCard(
            new MediaItem(person.Id!, person.Name, "Person", false, "", null, null, 0, null, null, person.PrimaryImageTag), _account.DisplayName)
            { Subtitle = person.Role.Length > 0 ? person.Role : person.Type }).ToArray();
        DetailPeople.ItemsSource = people;
        DetailPeopleSection.Visibility = people.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailRelatedTitle.Text = detail.Type == "Person" ? InterfaceText("DetailCredits", "参演与制作作品") : InterfaceText("DetailRelated", "类似作品");
        var relatedCards = (related.Page?.Items ?? []).Select(item => new MediaCard(item, _account.DisplayName)).ToArray();
        DetailRelated.ItemsSource = relatedCards;
        DetailRelatedStatus.Text = related.Error ?? (relatedCards.Length == 0 ? InterfaceText("DetailNoRelated", "暂无相关作品。") : "");
        DetailRelatedSection.Visibility = detail.Type is "Movie" or "Series" or "Person" ? Visibility.Visible : Visibility.Collapsed;
        DetailChildrenTitle.Text = detail.Type switch { "Series" => InterfaceText("DetailSeasons", "季"), "MusicAlbum" or "MusicArtist" => InterfaceText("DetailTracks", "曲目"), "Playlist" => InterfaceText("DetailPlaylistItems", "歌单内容"), _ => InterfaceText("DetailEpisodes", "剧集") };
        DetailChildrenSection.Visibility = detail.Type is "Series" or "Season" or "MusicAlbum" or "MusicArtist" or "Playlist" ||
            detail.Type == "Episode" && detail.Metadata.SeasonId is not null && detail.Metadata.SeriesId is not null ? Visibility.Visible : Visibility.Collapsed;
        _detailFixedCards = (artwork.UsesBackdrop ? new[] { poster, artwork } : [poster]).Concat(people).Concat(relatedCards).ToArray();
        RenderDetailChildren(children, childrenStart);
        UpdateDetailLayout();
        DetailView.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>追加真实流派/标签入口，点击后进入同账号递归筛选。</summary>
    /// <param name="value">服务端分类文本。</param>
    /// <param name="genre">是否为流派。</param>
    private void AddDetailFilter(string value, bool genre)
    {
        var button = new Button { Content = genre ? value : $"# {value}", Tag = new DetailFilter(value, genre), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += DetailFilterClicked;
        DetailFilters.Children.Add(button);
    }

    /// <summary>从详情标签打开对应全服结果，保留详情返回位置。</summary>
    /// <param name="sender">携带真实标签的按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void DetailFilterClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DetailFilter filter }) return;
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            await BrowseAsync(new(filter.Value, new() { Recursive = true, Genre = filter.IsGenre ? filter.Value : null, Tag = filter.IsGenre ? null : filter.Value }), token);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    /// <summary>详情中的剧集搜索复用全局搜索流程，保留系列或季范围。</summary>
    /// <param name="sender">详情单集搜索框。</param>
    /// <param name="args">用户提交的关键词。</param>
    private void DetailEpisodeSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => SearchSubmitted(sender, args);

    /// <summary>展示新单集页并重新建立图片批次，其他详情图片保持在同一批次中。</summary>
    /// <param name="section">成功页或明确错误。</param>
    /// <param name="start">实际页面偏移。</param>
    private void RenderDetailChildren(DetailSection section, int start)
    {
        var cards = (section.Page?.Items ?? []).Select(item => new MediaCard(item, _account!.DisplayName,
            landscape: item.Type == "Episode", preferBackdrop: item.Type == "Episode" && item.PrimaryImageTag is null)
            { ArtworkFallback = item.Type == "Season" && _detailItem?.Type == "Series" ? _detailItem : null }).ToArray();
        var episodes = _detailItem?.Type == "Season";
        DetailChildren.Visibility = episodes ? Visibility.Collapsed : Visibility.Visible;
        DetailEpisodes.Visibility = episodes ? Visibility.Visible : Visibility.Collapsed;
        DetailChildren.ItemsSource = episodes ? Array.Empty<MediaCard>() : cards;
        // 横向剧照与竖海报各按实际卡片高度留出标题空间，不保留一整排空白。
        DetailChildren.Height = cards.Length > 0 ? cards.Max(card => card.PosterHeight) + 68 : 284;
        _compactEpisodes = episodes && section.Page?.TotalCount > 100;
        DetailEpisodes.ItemsSource = episodes ? cards : Array.Empty<MediaCard>();
        EpisodeNumberInput.Text = "";
        DetailChildrenStatus.Text = section.Error ?? (cards.Length == 0 ? InterfaceText("DetailNoContent", "暂无内容。") : "");
        DetailChildrenStatus.Visibility = DetailChildrenStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _detailChildrenStart = start;
        var hasPrevious = start > 0;
        var hasNext = _detailItem?.Type != "Series" && section.Page is { } page && (page.TotalCount is { } total ? start + page.Items.Count < total : page.Items.Count == 100);
        DetailPreviousChildren.IsEnabled = hasPrevious;
        DetailNextChildren.IsEnabled = hasNext;
        DetailChildrenPage.Text = cards.Length > 0 ? FormatInterfaceText("ItemsRange", "显示第 {0}–{1} 项", start + 1, start + cards.Length) + (section.Page?.TotalCount is { } count ? FormatInterfaceText("AggregateTotal", " / 共 {0} 项", count) : "") : "";
        SyncEpisodeNavigation(section.Page, start, episodes);
        // 请求期间祖先导航被禁用，控件 IsEnabled 的有效值不能用于判断是否存在分页。
        DetailServerPager.Visibility = hasPrevious || hasNext ? Visibility.Visible : Visibility.Collapsed;
        if (episodes && section.Page?.TotalCount is { } episodeCount) DetailChildrenTitle.Text = FormatInterfaceText("DetailEpisodeCount", "剧集 · {0} 集", episodeCount);
        StartPosters(_detailFixedCards.Concat(cards).ToArray());
    }

    /// <summary>翻页读取单集、专辑或歌单；请求失败不推进当前偏移。</summary>
    /// <param name="sender">Tag 为 -1 或 1 的子项分页按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void DetailChildrenPageClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string direction } || _detailItem is not { } detail) return;
        await RunAsync(async token =>
        {
            var start = Math.Max(0, _detailChildrenStart + int.Parse(direction, CultureInfo.InvariantCulture) * 100);
            var page = await ReadDetailChildrenAsync(_client!, _account!.UserId, detail, start, token);
            token.ThrowIfCancellationRequested();
            RenderDetailChildren(new(page, null), start);
            ScrollToEpisodeRows();
        });
    }

    /// <summary>组合真实年份、时长、评分及分级，未知字段直接省略。</summary>
    /// <param name="item">已读取详情。</param>
    /// <returns>不含虚构评分的展示文本。</returns>
    private string FormatDetailMeta(MediaItem item)
    {
        var values = new List<string>();
        if (item.Type is not ("Season" or "Episode") || item.Metadata.IndexNumber is null) values.Add(DetailTypeLabel(item.Type));
        if (item.Year is { } year) values.Add(year.ToString(CultureInfo.InvariantCulture));
        if (item.RunTimeTicks is > 0) values.Add(FormatInterfaceText("DetailMinutes", "{0:0} 分钟", TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalMinutes));
        if (item.Metadata.CommunityRating is { } rating) values.Add(FormatInterfaceText("DetailRating", "评分 {0:0.0}", rating));
        if (item.Metadata.OfficialRating.Length > 0) values.Add(item.Metadata.OfficialRating);
        return string.Join(" · ", values);
    }

    /// <summary>组合服务端目录与人员元数据，缺失值不显示空标签。</summary>
    /// <param name="item">已读取的详情。</param>
    /// <returns>可选择复制的多行元数据，不含路径或凭据。</returns>
    private string FormatCatalogMetadata(MediaItem item)
    {
        var lines = new List<string>();
        if (item.Metadata.PremiereDate is { } date) lines.Add(FormatInterfaceText("DetailPremiere", "发行 / 首播：{0:yyyy-MM-dd}", date));
        if (item.Metadata.Studios.Count > 0) lines.Add(FormatInterfaceText("DetailStudios", "制作：{0}", string.Join(InterfaceText("DetailListSeparator", "、"), item.Metadata.Studios)));
        var crew = item.Metadata.People.Where(person => person.Type is "Director" or "Writer").Select(person => FormatInterfaceText("DetailCrew", "{0}（{1}）", person.Name,
            person.Type == "Director" ? InterfaceText("DetailDirector", "导演") : InterfaceText("DetailWriter", "编剧")));
        lines.AddRange(crew);
        if (item.Metadata.Artists.Count > 0) lines.Add(FormatInterfaceText("DetailArtists", "艺术家：{0}", string.Join(InterfaceText("DetailListSeparator", "、"), item.Metadata.Artists)));
        if (item.Metadata.Album.Length > 0) lines.Add(FormatInterfaceText("DetailAlbum", "专辑：{0}", item.Metadata.Album));
        if (item.Metadata.SeriesName.Length > 0) lines.Add(FormatInterfaceText("DetailSeries", "系列：{0}", item.Metadata.SeriesName));
        if (item.Metadata.Status.Length > 0) lines.Add(FormatInterfaceText("DetailStatus", "状态：{0}", item.Metadata.Status));
        lines.AddRange(item.Metadata.ProviderIds.Select(pair => FormatInterfaceText("AggregateSourceStatus", "{0}：{1}", pair.Key, pair.Value)));
        return string.Join("\n", lines);
    }

    /// <summary>格式化每个版本及其真实视频、音频、字幕技术信息。</summary>
    /// <param name="metadata">服务端返回的版本与轨道。</param>
    /// <returns>只读多行信息；源 HDR/DV 标签明确不代表输出状态。</returns>
    private string FormatMediaInformation(MediaMetadata metadata)
    {
        var text = new StringBuilder();
        foreach (var version in metadata.Versions)
        {
            text.AppendLine($"{version.Name} · {version.Container}");
            if (version.Size is { } bytes) text.AppendLine(FormatInterfaceText("DetailSize", "大小：{0:0.00} GiB", bytes / 1073741824d));
            if (version.BitRate is { } bitrate) text.AppendLine(FormatInterfaceText("DetailBitrate", "总码率：{0:0.00} Mb/s", bitrate / 1000000d));
            foreach (var stream in version.Streams) text.AppendLine(FormatStream(stream));
            text.AppendLine();
        }
        if (metadata.Versions.Count == 0)
            foreach (var stream in metadata.Streams) text.AppendLine(FormatStream(stream));
        return text.ToString().TrimEnd();
    }

    /// <summary>显示单个轨道的可用字段，所有单位明确。</summary>
    /// <param name="stream">真实轨道信息。</param>
    /// <returns>供媒体信息区域使用的单行文本。</returns>
    private string FormatStream(MediaStream stream)
    {
        var parts = new List<string> { stream.Type, stream.DisplayTitle.Length > 0 ? stream.DisplayTitle : stream.Codec };
        if (stream.Language.Length > 0) parts.Add(stream.Language);
        if (stream.Width is { } width && stream.Height is { } height) parts.Add($"{width}×{height}");
        if (stream.FrameRate is { } fps) parts.Add($"{fps:0.###} fps");
        if (stream.Channels is { } channels) parts.Add(FormatInterfaceText("DetailChannels", "{0} 声道", channels));
        if (stream.SampleRate is { } hz) parts.Add($"{hz} Hz");
        if (stream.BitDepth is { } depth) parts.Add($"{depth} bit");
        if (stream.BitRate is { } bitrate) parts.Add($"{bitrate / 1000d:0} kb/s");
        if (stream.VideoRange.Length > 0) parts.Add(FormatInterfaceText("DetailSourceFormat", "源格式 {0}", stream.VideoRange));
        if (stream.DolbyVisionProfile is { } profile) parts.Add($"Dolby Vision profile {profile}");
        if (stream.IsExternal == true) parts.Add(InterfaceText("DetailExternalTrack", "外部轨道"));
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }
}
