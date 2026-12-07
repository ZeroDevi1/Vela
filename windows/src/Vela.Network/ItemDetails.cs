using Vela.Core;

namespace Vela.Network;

/// <summary>详情页所需的完整条目信息：在 <see cref="MediaItem"/> 之外补充演职员、制片公司、媒体源等只有单条目接口才返回的字段。</summary>
public sealed record ItemDetails
{
    /// <param name="Role">角色名（演员）或职务。</param>
    /// <param name="Type"><c>Actor</c> / <c>Director</c> / <c>Writer</c> / <c>Producer</c> / <c>GuestStar</c> 等。</param>
    public sealed record Person(string Id, string Name, string? Role, string? Type, string? PrimaryImageTag);

    /// <summary>带服务器 id 的名称（类型 / 制片公司）。id 为 null 时只能显示、不能跳转。</summary>
    public sealed record NamedId(string? Id, string Name);

    /// <summary>远程预告片（通常是 YouTube 链接），由刮削器提供，只能交给系统打开。</summary>
    public sealed record RemoteTrailer(string? Name, Uri Url);

    public required MediaItem Item { get; init; }
    public IReadOnlyList<Person> People { get; init; } = [];
    public IReadOnlyList<string> Studios { get; init; } = [];
    public IReadOnlyList<NamedId> StudioItems { get; init; } = [];
    public IReadOnlyList<NamedId> GenreItems { get; init; } = [];
    public IReadOnlyList<string> Taglines { get; init; } = [];
    public IReadOnlyList<MediaSourceInfo> MediaSources { get; init; } = [];
    /// <summary>服务器上的文件路径（管理员可见；普通用户可能为空）。</summary>
    public string? Path { get; init; }
    public DateTimeOffset? DateCreated { get; init; }
    /// <summary>剧集状态：<c>Continuing</c> / <c>Ended</c>。</summary>
    public string? SeriesStatus { get; init; }
    public DateTimeOffset? EndDate { get; init; }
    public IReadOnlyList<RemoteTrailer> RemoteTrailers { get; init; } = [];
    /// <summary>本地预告片数量；为 0 时不必请求 LocalTrailers 接口。</summary>
    public int LocalTrailerCount { get; init; }
    /// <summary>人物：出生地；作品：制作地区。</summary>
    public IReadOnlyList<string> ProductionLocations { get; init; } = [];
}

/// <summary>条目与其第一个媒体源（服务器未返回时为 null）。</summary>
public sealed record ItemWithMediaSource(MediaItem Item, MediaSourceInfo? Source);

/// <summary>媒体库内的风格 / 工作室（媒体库页的「风格」「工作室」分段）。</summary>
public enum ItemFacet { Genres, Studios }

internal static class ItemDetailsMapping
{
    public static ItemDetails ToDetails(this BaseItemDto dto, string serverId) => new()
    {
        Item = dto.ToMediaItem(serverId),
        People = [.. (dto.People ?? []).Select(person => new ItemDetails.Person(person.Id, person.Name, person.Role, person.Type, person.PrimaryImageTag))],
        Studios = [.. (dto.Studios ?? []).Select(studio => studio.Name)],
        StudioItems = [.. (dto.Studios ?? []).Select(studio => new ItemDetails.NamedId(studio.Id, studio.Name))],
        GenreItems = [.. (dto.GenreItems ?? []).Select(genre => new ItemDetails.NamedId(genre.Id, genre.Name))],
        Taglines = dto.Taglines ?? [],
        MediaSources = dto.MediaSources ?? [],
        Path = dto.Path,
        DateCreated = dto.DateCreated,
        SeriesStatus = dto.Status,
        EndDate = dto.EndDate,
        RemoteTrailers =
        [
            .. (dto.RemoteTrailers ?? [])
                .Select(trailer => Uri.TryCreate(trailer.Url, UriKind.Absolute, out var url) ? new ItemDetails.RemoteTrailer(trailer.Name, url) : null)
                .OfType<ItemDetails.RemoteTrailer>()
        ],
        LocalTrailerCount = dto.LocalTrailerCount ?? 0,
        ProductionLocations = dto.ProductionLocations ?? []
    };
}

public sealed partial class MediaServerClient
{
    /// <summary>单条目完整信息。显式请求 Fields：Emby 单条目接口默认不返回 People / MediaSources 等字段。</summary>
    public async Task<ItemDetails> ItemDetailsAsync(string id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<BaseItemDto>(
            $"/Users/{UserId}/Items/{id}",
            [Q("Fields", "People,Studios,Taglines,MediaSources,MediaStreams,Chapters,ProviderIds,Overview,Genres,DateCreated,Path,PremiereDate,ParentLogoItemId,ParentLogoImageTag,RemoteTrailers,LocalTrailerCount,ProductionLocations,EndDate,Tags,Video3DFormat,PartCount")],
            cancellationToken).ConfigureAwait(false);
        return dto.ToDetails(ServerId);
    }

    /// <summary>本地预告片，可直接播放的条目。</summary>
    public Task<IReadOnlyList<MediaItem>> LocalTrailersAsync(string itemId, CancellationToken cancellationToken = default) =>
        ExtrasAsync(itemId, "LocalTrailers", cancellationToken);

    /// <summary>花絮（幕后、删减片段等），可直接播放的条目。</summary>
    public Task<IReadOnlyList<MediaItem>> SpecialFeaturesAsync(string itemId, CancellationToken cancellationToken = default) =>
        ExtrasAsync(itemId, "SpecialFeatures", cancellationToken);

    /// <summary>
    /// 先用 <c>/Users/{userId}/Items/{id}/...</c> 路径：Emby 只支持此路径；Jellyfin 10.9 起改为
    /// <c>/Items/{id}/...?userId=</c>，旧路径在新版本可能 404，此时回退到新路径。
    /// </summary>
    private async Task<IReadOnlyList<MediaItem>> ExtrasAsync(string itemId, string extraKind, CancellationToken cancellationToken)
    {
        try
        {
            return Map(await GetAsync<List<BaseItemDto>>($"/Users/{UserId}/Items/{itemId}/{extraKind}", [], cancellationToken).ConfigureAwait(false));
        }
        catch (ApiException error) when (error.StatusCode == 404 && Kind == MediaServerKind.Jellyfin)
        {
            return Map(await GetAsync<List<BaseItemDto>>($"/Items/{itemId}/{extraKind}", [Q("userId", UserId)], cancellationToken).ConfigureAwait(false));
        }
    }

    /// <param name="parentId">限定媒体库；null 表示全部库（首页「电影」「剧集」分类按风格分区）。</param>
    /// <param name="includeItemTypes">只统计含这些类型条目的风格，例如 <c>Movie</c>；null 或空不限制。</param>
    public Task<IReadOnlyList<MediaItem>> FacetsAsync(
        ItemFacet facet, string? parentId, IReadOnlyList<string>? includeItemTypes = null, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem>
        {
            Q("UserId", UserId), Q("SortBy", "SortName"), Q("Recursive", "true"), Q("Fields", "PrimaryImageAspectRatio,ChildCount")
        };
        if (parentId is not null) query.Add(Q("ParentId", parentId));
        if (includeItemTypes is { Count: > 0 }) query.Add(Q("IncludeItemTypes", string.Join(',', includeItemTypes)));
        return ItemsAsync($"/{facet}", query, cancellationToken);
    }

    /// <summary>多段文件（CD1 / CD2 …）的附加段，不含主条目本身，按段顺序排列。</summary>
    public Task<IReadOnlyList<MediaItem>> AdditionalPartsAsync(string itemId, CancellationToken cancellationToken = default) =>
        ItemsAsync($"/Videos/{itemId}/AdditionalParts", [Q("UserId", UserId), Q("Fields", ListFields)], cancellationToken);

    public Task<IReadOnlyList<MediaItem>> SeasonsAsync(string seriesId, CancellationToken cancellationToken = default) =>
        ItemsAsync($"/Shows/{seriesId}/Seasons", [Q("UserId", UserId), Q("Fields", "ChildCount,PrimaryImageAspectRatio")], cancellationToken);

    /// <summary>
    /// 批量下载用：某一季（<paramref name="seasonId"/> 为 null 时全剧）的单集及其第一个媒体源（文件大小、码率、音轨），
    /// 用于下载前估算占用空间与选择音轨。
    /// </summary>
    public async Task<IReadOnlyList<ItemWithMediaSource>> EpisodesWithMediaSourcesAsync(
        string seriesId, string? seasonId, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem> { Q("UserId", UserId), Q("Fields", "MediaSources,ParentBackdropItemId,ParentBackdropImageTags") };
        if (seasonId is not null) query.Add(Q("SeasonId", seasonId));
        var result = await GetAsync<QueryResult<BaseItemDto>>($"/Shows/{seriesId}/Episodes", query, cancellationToken).ConfigureAwait(false);
        return [.. result.Items.Select(dto => new ItemWithMediaSource(dto.ToMediaItem(ServerId), dto.MediaSources?.FirstOrDefault()))];
    }

    public Task<IReadOnlyList<MediaItem>> SimilarItemsAsync(string itemId, int limit = 20, CancellationToken cancellationToken = default) =>
        ItemsAsync($"/Items/{itemId}/Similar", [Q("UserId", UserId), Q("Limit", limit), Q("Fields", ListFields)], cancellationToken);

    /// <summary>剧集的「下一集」（未看完的第一集）；全部看完时返回 null。</summary>
    public async Task<MediaItem?> SeriesNextUpAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        var items = await ItemsAsync(
            "/Shows/NextUp",
            [Q("UserId", UserId), Q("SeriesId", seriesId), Q("Limit", 1), Q("Fields", ListFields), .. NextUpCompatibilityQuery],
            cancellationToken).ConfigureAwait(false);
        return items.FirstOrDefault();
    }

    public Task SetPlayedAsync(string itemId, bool played, CancellationToken cancellationToken = default) =>
        SendAsync(played ? HttpMethod.Post : HttpMethod.Delete, $"/Users/{UserId}/PlayedItems/{itemId}", [], cancellationToken);

    public Task SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken = default) =>
        SendAsync(favorite ? HttpMethod.Post : HttpMethod.Delete, $"/Users/{UserId}/FavoriteItems/{itemId}", [], cancellationToken);

    // 图片

    public Uri? PersonImageUrl(ItemDetails.Person person, int maxWidth) =>
        person.PrimaryImageTag is { } tag ? ImageUrl(person.Id, "Primary", tag, maxWidth) : null;

    /// <summary>条目自己的全部背景图（剧照），按服务器顺序；不回退到父级。用于详情页「剧照」分区。</summary>
    public IReadOnlyList<Uri> BackdropImageUrls(MediaItem item, int maxWidth) =>
        [.. item.BackdropImageTags.Select((tag, index) => ImageUrl(item.Id, $"Backdrop/{index}", tag, maxWidth))];

    public Uri? ChapterImageUrl(string itemId, int index, MediaChapter chapter, int maxWidth) =>
        !string.IsNullOrEmpty(chapter.ImageTag)
            ? ImageUrl(itemId, $"Chapter/{index}", chapter.ImageTag, maxWidth)
            : HttpApiClient.MakeUrl(BaseUrl, $"/Items/{itemId}/Images/Chapter/{index}", [Q("maxWidth", maxWidth), Q("quality", 90)]);

    /// <summary>只知道条目 id、没有图片 tag 时的主图地址（如单集所属剧集的海报）。服务器没有该图时返回 404，由图片组件显示占位。</summary>
    public Uri PrimaryImageUrl(string itemId, int maxWidth) =>
        HttpApiClient.MakeUrl(BaseUrl, $"/Items/{itemId}/Images/Primary", [Q("maxWidth", maxWidth), Q("quality", 90)]);

    /// <summary>条目自己的 Logo，没有时回退到剧的 Logo；都没有为 null。</summary>
    public Uri? LogoUrl(MediaItem item, int maxWidth)
    {
        if (item.ImageTags.TryGetValue(MediaImageKind.Logo, out var tag)) return ImageUrl(item.Id, "Logo", tag, maxWidth);
        return item.ParentLogoItemId is { } parent && item.ParentLogoImageTag is { } parentTag
            ? ImageUrl(parent, "Logo", parentTag, maxWidth)
            : null;
    }
}
