using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>「由 X 执导」：一位导演的其他作品，不含本条目所属的作品。</summary>
public sealed record DirectorWorks(ItemDetails.Person Director, IReadOnlyList<MediaItem> Items);

/// <summary>一个可选版本：媒体源及其所属条目。合并条目的版本播放时要用所属条目的 id。</summary>
public sealed record SourceOption(MediaItem Item, MediaSourceInfo Source)
{
    public string Id => Source.Id;
}

/// <summary>详情页一次加载的结果。主信息之外的分区各自独立：单项失败只缺对应分区（为空）。</summary>
public sealed record DetailContent
{
    public required ItemDetails Details { get; init; }
    /// <summary>客户端合并进来的同一部电影的其他条目（见 <see cref="MediaItemMerger"/>），其媒体源作为额外版本供选择。</summary>
    public IReadOnlyList<ItemDetails> Alternates { get; init; } = [];
    public IReadOnlyList<MediaItem> Seasons { get; init; } = [];
    /// <summary>剧集的下一集（未看完的第一集）；全部看完或不是剧集时为 null。</summary>
    public MediaItem? NextUp { get; init; }
    /// <summary>单集所在季的全部单集（或无季目录剧集 / 季页的全部单集）。</summary>
    public IReadOnlyList<MediaItem> SiblingEpisodes { get; init; } = [];
    /// <summary>合集（BoxSet）或播放列表（Playlist）包含的子条目。</summary>
    public IReadOnlyList<MediaItem> CollectionItems { get; init; } = [];
    public IReadOnlyList<MediaItem> Similar { get; init; } = [];
    public IReadOnlyList<DirectorWorks> DirectorWorks { get; init; } = [];
    /// <summary>本地预告片。</summary>
    public IReadOnlyList<MediaItem> Trailers { get; init; } = [];
    /// <summary>花絮（幕后、删减片段等）。</summary>
    public IReadOnlyList<MediaItem> SpecialFeatures { get; init; } = [];
    public MediaItem Item => Details.Item;

    /// <summary>本条目的媒体源在前，合并条目的媒体源在后。</summary>
    public IReadOnlyList<SourceOption> SourceOptions =>
    [
        .. Details.MediaSources.Select(source => new SourceOption(Details.Item, source)),
        .. Alternates.SelectMany(alternate => alternate.MediaSources.Select(source => new SourceOption(alternate.Item, source)))
    ];

    /// <summary>剧集页默认显示的季：下一集所在季，否则第一个正片季（跳过季号 0 的「特别季」）；没有季时为 null。</summary>
    public string? DefaultSeasonId
    {
        get
        {
            if (NextUp?.SeasonId is { } id && Seasons.Any(season => season.Id == id)) return id;
            return (Seasons.FirstOrDefault(season => season.IndexNumber is > 0) ?? Seasons.FirstOrDefault())?.Id;
        }
    }
}

/// <summary>详情页的版本 / 音轨 / 字幕选择。</summary>
/// <param name="SubtitleIndex">-1 表示关闭。</param>
public sealed record DetailSelection(string? SourceId, int? AudioIndex, int? SubtitleIndex)
{
    /// <summary>选中某个版本时，音轨 / 字幕重置为该版本的服务器默认值（没有默认音轨时取第一条；没有默认字幕时关闭）。</summary>
    public static DetailSelection For(MediaSourceInfo? source) => source is null
        ? new DetailSelection(null, null, null)
        : new DetailSelection(
            source.Id,
            source.DefaultAudioStreamIndex ?? source.AudioStreams.FirstOrDefault()?.Index,
            source.DefaultSubtitleStreamIndex is >= 0 and var index ? index : -1);

    /// <summary>按「视频首选版本」在可选版本中挑出初始选择。</summary>
    public static DetailSelection Initial(IReadOnlyList<SourceOption> options, MediaVersionPreference preference) =>
        For(MediaSelection.PreferredSource([.. options.Select(option => option.Source)], preference));
}

/// <summary>详情页数据加载。无状态。</summary>
public static class DetailLoader
{
    /// <summary>
    /// 加载条目详情及其分区。主信息失败时抛出；其余分区（季、下一集、同季单集、预告片、花絮、类似作品、导演作品）
    /// 并发加载，单个失败只缺对应分区。多段文件的分段属于具体版本，版本选定后由 <see cref="LoadPartsAsync"/> 另行加载。
    /// </summary>
    /// <param name="seed">进入详情页时手上的条目；其 <see cref="MediaItem.MergedItemIds"/> 决定是否加载合并条目的版本。</param>
    /// <exception cref="ApiException">主信息请求失败。</exception>
    public static async Task<DetailContent> LoadAsync(MediaServerClient client, MediaItem seed, CancellationToken cancellationToken = default)
    {
        var details = await client.ItemDetailsAsync(seed.Id, cancellationToken).ConfigureAwait(false);
        var item = details.Item;

        async Task<IReadOnlyList<MediaItem>> Items(Func<Task<IReadOnlyList<MediaItem>>> load)
        {
            try
            {
                return await load().ConfigureAwait(false);
            }
            catch (ApiException)
            {
                return [];
            }
        }
        static Task<IReadOnlyList<MediaItem>> Empty() => Task.FromResult<IReadOnlyList<MediaItem>>([]);
        async Task<T?> Optional<T>(Func<Task<T?>> load) where T : class
        {
            try
            {
                return await load().ConfigureAwait(false);
            }
            catch (ApiException)
            {
                return null;
            }
        }

        var alternates = Task.WhenAll(seed.MergedItemIds.Select(id => Optional<ItemDetails>(async () => await client.ItemDetailsAsync(id, cancellationToken).ConfigureAwait(false))));
        var isSeries = item.Kind == MediaItemKind.Series;
        var isSeason = item.Kind == MediaItemKind.Season;
        var isEpisode = item.Kind == MediaItemKind.Episode;
        var isCollection = item.Kind is MediaItemKind.BoxSet or MediaItemKind.Playlist;
        var seriesIdForSeasons = isSeries ? item.Id : (isEpisode || isSeason ? item.SeriesId : null);
        var seasons = seriesIdForSeasons is not null ? Items(() => client.SeasonsAsync(seriesIdForSeasons, cancellationToken)) : Empty();
        var nextUp = isSeries ? Optional(() => client.SeriesNextUpAsync(item.Id, cancellationToken)) : Task.FromResult<MediaItem?>(null);
        var siblings = isEpisode && item.SeriesId is { } epSeriesId
            ? Items(() => LoadEpisodesWithFallbackAsync(client, epSeriesId, item.SeasonId, item.ParentIndexNumber, cancellationToken))
            : isSeason
                ? Items(() => LoadEpisodesWithFallbackAsync(client, item.SeriesId ?? item.Id, item.Id, item.IndexNumber, cancellationToken))
                : Empty();
        var collectionItems = isCollection
            ? Items(async () => (await client.ItemsAsync(new ItemQuery { ParentId = item.Id, Limit = 200 }, cancellationToken).ConfigureAwait(false)).Items)
            : Empty();
        var isWork = item.Kind is MediaItemKind.Movie or MediaItemKind.Series;
        var trailers = isWork && details.LocalTrailerCount > 0 ? Items(() => client.LocalTrailersAsync(item.Id, cancellationToken)) : Empty();
        var features = isWork ? Items(() => client.SpecialFeaturesAsync(item.Id, cancellationToken)) : Empty();
        // 单集本身没有推荐数据，使用所属剧集的推荐。
        var ownWorkId = item.Kind == MediaItemKind.Episode ? item.SeriesId : item.Id;
        var similar = ownWorkId is null ? Empty() : Items(() => client.SimilarItemsAsync(ownWorkId, cancellationToken: cancellationToken));
        // 最多两位导演，各取其他作品。
        var directors = details.People.Where(person => person.Type == "Director").Take(2).ToList();
        var directorWorks = Task.WhenAll(directors.Select(director => Items(async () => (await client.ItemsAsync(
            new ItemQuery { IncludeItemTypes = ["Movie", "Series"], Recursive = true, Limit = 20, PersonIds = [director.Id] },
            cancellationToken).ConfigureAwait(false)).Items)));

        var works = await directorWorks.ConfigureAwait(false);
        var loadedSeasons = await seasons.ConfigureAwait(false);
        var loadedSiblings = await siblings.ConfigureAwait(false);
        // 扁平目录 / 虚拟季剧集：/Shows/{id}/Seasons 为空时直接拉取全剧单集，避免详情页完全不显示剧集。
        if (isSeries && loadedSeasons.Count == 0)
        {
            loadedSiblings = await Items(() => LoadEpisodesWithFallbackAsync(client, item.Id, null, null, cancellationToken)).ConfigureAwait(false);
        }
        return new DetailContent
        {
            Details = details,
            Alternates = [.. (await alternates.ConfigureAwait(false)).OfType<ItemDetails>()],
            Seasons = loadedSeasons,
            NextUp = await nextUp.ConfigureAwait(false),
            SiblingEpisodes = loadedSiblings,
            CollectionItems = await collectionItems.ConfigureAwait(false),
            Similar = await similar.ConfigureAwait(false),
            DirectorWorks =
            [
                .. directors.Zip(works)
                    .Select(pair => new DirectorWorks(pair.First, [.. pair.Second.Where(work => work.Id != ownWorkId)]))
                    .Where(entry => entry.Items.Count > 0)
            ],
            Trailers = await trailers.ConfigureAwait(false),
            SpecialFeatures = await features.ConfigureAwait(false)
        };
    }

    /// <summary>
    /// 剧集单集加载（三级容错）：
    /// 1. 优先 <c>/Shows/{seriesId}/Episodes?SeasonId=...</c>；
    /// 2. 虚拟季或 SeasonId 失配导致为空时，回退不带 SeasonId 的全剧列表并按季号/SeasonId 匹配（均不匹配则返回全剧）；
    /// 3. 仍为空时（混合库 / 扁平文件夹 / 特殊 Emby 目录）回退 <c>/Users/{userId}/Items?ParentId=...&amp;IncludeItemTypes=Episode&amp;Recursive=true</c>。
    /// </summary>
    public static async Task<IReadOnlyList<MediaItem>> LoadEpisodesWithFallbackAsync(
        MediaServerClient client, string seriesId, string? seasonId, int? seasonNumber = null, CancellationToken cancellationToken = default)
    {
        if (seasonId is not null)
        {
            try
            {
                var direct = await client.EpisodesAsync(seriesId, seasonId, cancellationToken).ConfigureAwait(false);
                if (direct.Count > 0) return direct;
            }
            catch (ApiException) { }
        }

        try
        {
            var all = await client.EpisodesAsync(seriesId, null, cancellationToken).ConfigureAwait(false);
            if (all.Count > 0)
            {
                if (seasonId is null && seasonNumber is null) return all;
                if (seasonId is not null)
                {
                    var bySeasonId = all.Where(e => e.SeasonId == seasonId).ToList();
                    if (bySeasonId.Count > 0) return bySeasonId;
                }
                if (seasonNumber is not null)
                {
                    var bySeasonNum = all.Where(e => e.ParentIndexNumber == seasonNumber).ToList();
                    if (bySeasonNum.Count > 0) return bySeasonNum;
                }
                return all;
            }
        }
        catch (ApiException) { }

        foreach (var parentId in new[] { seasonId, seriesId }.Where(id => !string.IsNullOrEmpty(id)).Distinct())
        {
            try
            {
                var page = await client.ItemsAsync(
                    new ItemQuery { ParentId = parentId, IncludeItemTypes = ["Episode"], Recursive = true, SortBy = ItemSortField.Name, Limit = 500 },
                    cancellationToken).ConfigureAwait(false);
                if (page.Items.Count > 0)
                {
                    return [.. page.Items.OrderBy(e => e.ParentIndexNumber ?? 0).ThenBy(e => e.IndexNumber ?? int.MaxValue).ThenBy(e => e.Name, StringComparer.Ordinal)];
                }
            }
            catch (ApiException) { }
        }
        return [];
    }

    /// <summary>
    /// 查询某个版本的分段时应使用的条目 id；该版本不可能有分段时为 null（省一次请求）。
    /// 多版本条目的分段挂在具体版本上（如平面版 + 分 CD 的 VR 版），按主条目 id 查询只能得到主版本的分段。
    /// Jellyfin 的版本媒体源 id 就是该版本的条目 id（32 位十六进制）；Emby 的（<c>mediasource_N</c>）不是条目 id，只能按条目本身查询。
    /// 主版本的段数在条目的 <see cref="MediaItem.PartCount"/> 上；其他版本的段数只能查询得到。
    /// </summary>
    public static string? PartsQueryItemId(MediaItem owner, string sourceId)
    {
        var isVersionItem = sourceId != owner.Id && sourceId.Length == 32 && sourceId.All(Uri.IsHexDigit);
        if (isVersionItem) return sourceId;
        return owner.PartCount > 1 ? owner.Id : null;
    }

    /// <summary>加载所选版本的全部分段（版本所属条目在前）；不是分段影片或请求失败时为空。</summary>
    public static async Task<IReadOnlyList<MediaItem>> LoadPartsAsync(MediaServerClient client, SourceOption option, CancellationToken cancellationToken = default)
    {
        if (!option.Item.Kind.IsPlayable() || PartsQueryItemId(option.Item, option.Source.Id) is not { } itemId) return [];
        try
        {
            var additional = await client.AdditionalPartsAsync(itemId, cancellationToken).ConfigureAwait(false);
            return additional.Count == 0 ? [] : [option.Item, .. additional];
        }
        catch (ApiException)
        {
            return [];
        }
    }

    /// <summary>人物页：人物资料与其在本服务器上的作品（电影 / 剧集，按上映倒序）。</summary>
    /// <exception cref="ApiException">请求失败。</exception>
    public static async Task<PersonContent> LoadPersonAsync(MediaServerClient client, string personId, CancellationToken cancellationToken = default)
    {
        var detailsTask = client.ItemDetailsAsync(personId, cancellationToken);
        var worksTask = client.ItemsAsync(
            new ItemQuery
            {
                IncludeItemTypes = ["Movie", "Series"], Recursive = true, SortBy = ItemSortField.PremiereDate, SortDescending = true,
                Limit = 200, PersonIds = [personId]
            },
            cancellationToken);
        return new PersonContent(await detailsTask.ConfigureAwait(false), MediaItemMerger.Merge((await worksTask.ConfigureAwait(false)).Items));
    }
}

/// <summary>人物页数据。</summary>
public sealed record PersonContent(ItemDetails Details, IReadOnlyList<MediaItem> Works)
{
    /// <summary>「1970-01-02 – 2020-03-04（50 岁）」「1970-01-02（56 岁）」；没有出生日期时为 null。</summary>
    public string? LifeText(DateOnly today)
    {
        if (Details.Item.PremiereDate is not { } birth) return null;
        var born = DateOnly.FromDateTime(birth.UtcDateTime);
        DateOnly? died = Details.EndDate is { } end ? DateOnly.FromDateTime(end.UtcDateTime) : null;
        var until = died ?? today;
        var age = until.Year - born.Year - (until < born.AddYears(until.Year - born.Year) ? 1 : 0);
        return died is { } death ? $"{born:yyyy-MM-dd} – {death:yyyy-MM-dd}（{age} 岁）" : $"{born:yyyy-MM-dd}（{age} 岁）";
    }
}
