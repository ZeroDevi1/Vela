using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Vela.Core;

namespace Vela.Network;

/// <summary>
/// 可编辑的基本元数据。服务器的条目更新接口要求提交完整条目，
/// 所以编辑时读取原始 JSON、只替换这些字段后整份回写，其余字段（演职员、图片、外部 id 等）原样保留。
/// 字符串字段为空串表示清除。
/// </summary>
public sealed record EditableMetadata
{
    public string Name { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public string SortName { get; init; } = "";
    public string Overview { get; init; } = "";
    public int? ProductionYear { get; init; }
    public DateTimeOffset? PremiereDate { get; init; }
    public string OfficialRating { get; init; } = "";
    public double? CommunityRating { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Studios { get; init; } = [];
    /// <summary>锁定后服务器刷新元数据时不再覆盖。</summary>
    public bool LockData { get; init; }

    /// <summary>从条目的原始 JSON 读取；类型不符的字段按缺失处理。</summary>
    internal static EditableMetadata FromJson(JsonObject json) => new()
    {
        Name = Text(json, "Name") ?? "",
        OriginalTitle = Text(json, "OriginalTitle") ?? "",
        SortName = Text(json, "ForcedSortName") ?? Text(json, "SortName") ?? "",
        Overview = Text(json, "Overview") ?? "",
        ProductionYear = Value<int>(json, "ProductionYear"),
        PremiereDate = ServerDate.Parse(Text(json, "PremiereDate")),
        OfficialRating = Text(json, "OfficialRating") ?? "",
        CommunityRating = Value<double>(json, "CommunityRating"),
        Genres = Strings(json["Genres"]),
        Tags = Strings(json["Tags"]),
        Studios = [.. (json["Studios"] as JsonArray ?? []).OfType<JsonObject>().Select(studio => Text(studio, "Name")).OfType<string>()],
        LockData = Value<bool>(json, "LockData") ?? false
    };

    /// <summary>写回原始 JSON：只替换编辑过的字段，空值移除对应键。已有的工作室对象（含 id）按名称保留。</summary>
    internal void ApplyTo(JsonObject json)
    {
        static void Set(JsonObject target, string key, JsonNode? value)
        {
            if (value is null) target.Remove(key);
            else target[key] = value;
        }
        static JsonNode? NonEmpty(string text) => text.Length == 0 ? null : JsonValue.Create(text);

        json["Name"] = Name;
        Set(json, "OriginalTitle", NonEmpty(OriginalTitle));
        Set(json, "ForcedSortName", NonEmpty(SortName));
        Set(json, "Overview", NonEmpty(Overview));
        Set(json, "ProductionYear", ProductionYear is { } year ? JsonValue.Create(year) : null);
        Set(json, "PremiereDate", PremiereDate is { } date
            ? JsonValue.Create(date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
            : null);
        Set(json, "OfficialRating", NonEmpty(OfficialRating));
        Set(json, "CommunityRating", CommunityRating is { } rating ? JsonValue.Create(rating) : null);
        json["Genres"] = new JsonArray([.. Genres.Select(genre => (JsonNode?)JsonValue.Create(genre))]);
        json["Tags"] = new JsonArray([.. Tags.Select(tag => (JsonNode?)JsonValue.Create(tag))]);
        var existing = (json["Studios"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        json["Studios"] = new JsonArray(
        [
            .. Studios.Select(name => (JsonNode?)(existing.FirstOrDefault(studio => Text(studio, "Name") == name)?.DeepClone()
                ?? new JsonObject { ["Name"] = name }))
        ]);
        json["LockData"] = LockData;
    }

    private static string? Text(JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static T? Value<T>(JsonObject json, string key) where T : struct =>
        json[key] is JsonValue value && value.TryGetValue<T>(out var result) ? result : null;

    private static IReadOnlyList<string> Strings(JsonNode? node) =>
        [.. (node as JsonArray ?? []).Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).OfType<string>()];
}

/// <summary>识别（远程搜索）的一个候选。</summary>
public sealed record RemoteMetadataResult
{
    /// <summary>在搜索结果中的序号。</summary>
    public required int Id { get; init; }
    public required string Name { get; init; }
    public int? Year { get; init; }
    public string? Overview { get; init; }
    public Uri? ImageUrl { get; init; }
    public string? ProviderName { get; init; }
    /// <summary>键保持服务器给出的大小写（如 <c>Tmdb</c>），应用时原样提交。</summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>();
    /// <summary>服务器返回的原始对象（UTF-8 JSON），应用时原样提交。</summary>
    internal byte[] Raw { get; init; } = [];
}

/// <summary>条目上已有的一张图片。</summary>
public sealed record ItemImageInfo
{
    [JsonPropertyName("ImageType")]
    public required string Type { get; init; }
    [JsonPropertyName("ImageIndex")]
    public int? Index { get; init; }
    [JsonPropertyName("ImageTag")]
    public string? Tag { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }

    [JsonIgnore]
    public string Id => $"{Type}-{Index ?? 0}";
}

/// <summary>远程图片（元数据提供方给出的候选）。</summary>
public sealed record RemoteImageInfo
{
    public required string Url { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string? ProviderName { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Language { get; init; }
    public double? CommunityRating { get; init; }
}

internal sealed record RemoteImagesDto
{
    public List<RemoteImageInfo>? Images { get; init; }
}

public sealed partial class MediaServerClient
{
    // 编辑

    /// <summary>读取条目的原始 JSON（用于整份回写）。</summary>
    private async Task<JsonObject> ItemJsonAsync(string itemId, CancellationToken cancellationToken)
    {
        var response = await _http.DataAsync(new ApiRequest($"/Users/{UserId}/Items/{itemId}"), BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonNode.Parse(response.Data) as JsonObject ?? throw ApiException.Decoding("条目不是 JSON 对象");
        }
        catch (JsonException error)
        {
            throw ApiException.Decoding(error.Message, error);
        }
    }

    public async Task<EditableMetadata> EditableMetadataAsync(string itemId, CancellationToken cancellationToken = default) =>
        EditableMetadata.FromJson(await ItemJsonAsync(itemId, cancellationToken).ConfigureAwait(false));

    /// <summary>保存基本元数据：重新读取最新的条目 JSON，只替换编辑字段后提交，避免覆盖其他客户端在此期间的修改。</summary>
    public async Task UpdateMetadataAsync(string itemId, EditableMetadata metadata, CancellationToken cancellationToken = default)
    {
        var json = await ItemJsonAsync(itemId, cancellationToken).ConfigureAwait(false);
        metadata.ApplyTo(json);
        await _http.DataAsync(
            new ApiRequest($"/Items/{itemId}") { Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(json) },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 让服务器重新扫描文件并刷新元数据。需要管理员权限，否则服务器返回 401 / 403。
    /// <paramref name="replaceAll"/> 为 false 时只补缺；为 true 时替换全部元数据与图片（锁定字段除外）。
    /// </summary>
    public Task RefreshMetadataAsync(string itemId, bool replaceAll = false, CancellationToken cancellationToken = default)
    {
        var mode = replaceAll ? "FullRefresh" : "Default";
        var replace = replaceAll ? "true" : "false";
        return SendAsync(
            HttpMethod.Post, $"/Items/{itemId}/Refresh",
            [
                Q("Recursive", "true"), Q("MetadataRefreshMode", mode), Q("ImageRefreshMode", mode),
                Q("ReplaceAllMetadata", replace), Q("ReplaceAllImages", replace)
            ],
            cancellationToken);
    }

    // 识别

    /// <summary>远程搜索路径段：电影 <c>Movie</c>、剧集 <c>Series</c>、合集 <c>BoxSet</c>…；不支持识别的类型为 null。</summary>
    public static string? RemoteSearchType(MediaItemKind kind) => kind switch
    {
        MediaItemKind.Movie => "Movie",
        MediaItemKind.Series => "Series",
        MediaItemKind.BoxSet => "BoxSet",
        MediaItemKind.MusicVideo => "MusicVideo",
        MediaItemKind.Person => "Person",
        _ => null
    };

    /// <summary>用名称 / 年份 / 外部 id 向服务器的元数据提供方搜索候选。</summary>
    /// <returns>条目类型不支持识别时为空列表。</returns>
    public async Task<IReadOnlyList<RemoteMetadataResult>> RemoteMetadataSearchAsync(
        string itemId, MediaItemKind kind, string name, int? year, IReadOnlyDictionary<string, string> providerIds,
        CancellationToken cancellationToken = default)
    {
        if (RemoteSearchType(kind) is not { } type) return [];
        var info = new JsonObject { ["Name"] = name };
        if (year is { } value) info["Year"] = value;
        var ids = new JsonObject();
        foreach (var (key, id) in providerIds)
        {
            if (id.Length > 0) ids[key] = id;
        }
        if (ids.Count > 0) info["ProviderIds"] = ids;
        var body = new JsonObject { ["ItemId"] = itemId, ["SearchInfo"] = info };
        var response = await _http.DataAsync(
            new ApiRequest($"/Items/RemoteSearch/{type}")
            {
                Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(body), Timeout = TimeSpan.FromSeconds(60)
            },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        return ParseRemoteSearch(response.Data);
    }

    /// <exception cref="ApiException">正文不是合法 JSON。</exception>
    internal static IReadOnlyList<RemoteMetadataResult> ParseRemoteSearch(byte[] data)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(data);
        }
        catch (JsonException error)
        {
            throw ApiException.Decoding(error.Message, error);
        }
        var results = new List<RemoteMetadataResult>();
        foreach (var candidate in (root as JsonArray ?? []).OfType<JsonObject>())
        {
            string? Text(string key) => candidate[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            var providerIds = new Dictionary<string, string>();
            foreach (var (key, node) in candidate["ProviderIds"] as JsonObject ?? [])
            {
                if (node is JsonValue value && value.TryGetValue<string>(out var id)) providerIds[key] = id;
            }
            results.Add(new RemoteMetadataResult
            {
                Id = results.Count,
                Name = Text("Name") ?? "",
                Year = candidate["ProductionYear"] is JsonValue yearValue && yearValue.TryGetValue<int>(out var year) ? year : null,
                Overview = Text("Overview"),
                ImageUrl = Uri.TryCreate(Text("ImageUrl"), UriKind.Absolute, out var imageUrl) ? imageUrl : null,
                ProviderName = Text("SearchProviderName"),
                ProviderIds = providerIds,
                Raw = JsonSerializer.SerializeToUtf8Bytes(candidate)
            });
        }
        return results;
    }

    /// <summary>应用识别结果；服务器随即按新的外部 id 刷新元数据。</summary>
    public Task ApplyRemoteMetadataAsync(string itemId, RemoteMetadataResult result, bool replaceAllImages, CancellationToken cancellationToken = default) =>
        _http.DataAsync(
            new ApiRequest($"/Items/RemoteSearch/Apply/{itemId}")
            {
                Method = HttpMethod.Post, Query = [Q("ReplaceAllImages", replaceAllImages ? "true" : "false")],
                Body = result.Raw, Timeout = TimeSpan.FromSeconds(60)
            },
            BaseUrl, Headers, cancellationToken);

    // 图片

    public async Task<IReadOnlyList<ItemImageInfo>> ItemImagesAsync(string itemId, CancellationToken cancellationToken = default) =>
        await GetAsync<List<ItemImageInfo>>($"/Items/{itemId}/Images", [], cancellationToken).ConfigureAwait(false);

    /// <summary>远程候选图片；<paramref name="type"/> 为 <c>Primary</c> / <c>Backdrop</c> / <c>Logo</c> / <c>Thumb</c> 等。</summary>
    public async Task<IReadOnlyList<RemoteImageInfo>> RemoteImagesAsync(string itemId, string type, bool allLanguages, CancellationToken cancellationToken = default)
    {
        var result = await _http.DecodeAsync<RemoteImagesDto>(
            new ApiRequest($"/Items/{itemId}/RemoteImages")
            {
                Query = [Q("Type", type), Q("IncludeAllLanguages", allLanguages ? "true" : "false")], Timeout = TimeSpan.FromSeconds(60)
            },
            BaseUrl, Headers, cancellationToken).ConfigureAwait(false);
        return result.Images ?? [];
    }

    /// <summary>让服务器下载远程图片并设为该类型的图片（背景图 / 剧照为追加）。</summary>
    public Task DownloadRemoteImageAsync(string itemId, string type, RemoteImageInfo image, CancellationToken cancellationToken = default)
    {
        var query = new List<QueryItem> { Q("Type", type), Q("ImageUrl", image.Url) };
        if (image.ProviderName is not null) query.Add(Q("ProviderName", image.ProviderName));
        var body = Kind == MediaServerKind.Emby ? "{}"u8.ToArray() : null;
        return _http.DataAsync(
            new ApiRequest($"/Items/{itemId}/RemoteImages/Download") { Method = HttpMethod.Post, Query = query, Body = body, Timeout = TimeSpan.FromSeconds(90) },
            BaseUrl, Headers, cancellationToken);
    }

    /// <param name="index">多张同类图片（背景图 / 剧照）中的序号；null 为该类型的唯一一张。</param>
    public Task DeleteImageAsync(string itemId, string type, int? index, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, index is { } value ? $"/Items/{itemId}/Images/{type}/{value}" : $"/Items/{itemId}/Images/{type}", [], cancellationToken);

    /// <summary>调整同类型图片的服务器索引。</summary>
    public Task UpdateImageIndexAsync(string itemId, string type, int index, int newIndex, CancellationToken cancellationToken = default) =>
        _http.DataAsync(
            new ApiRequest($"/Items/{itemId}/Images/{type}/{index}/Index")
            {
                Method = HttpMethod.Post, Query = [Q("NewIndex", newIndex)]
            },
            BaseUrl, Headers, cancellationToken);

    /// <summary>将图片从 <paramref name="fromIndex"/> 移动到 <paramref name="toIndex"/>，逐步相邻交换以兼容 Jellyfin 与 Emby。</summary>
    public async Task MoveImageAsync(string itemId, string type, int fromIndex, int toIndex, CancellationToken cancellationToken = default)
    {
        if (fromIndex == toIndex) return;
        var step = toIndex > fromIndex ? 1 : -1;
        for (var current = fromIndex; current != toIndex; current += step)
        {
            await UpdateImageIndexAsync(itemId, type, current, current + step, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>管理员从服务器永久删除条目及其关联媒体文件。</summary>
    public Task DeleteItemAsync(string itemId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"/Items/{itemId}", [], cancellationToken);

    /// <summary>图片地址（带 tag 与可选刷新版本号以绕过缓存）。</summary>
    public Uri ImageUrl(string itemId, ItemImageInfo image, int maxWidth, string? cacheBust = null)
    {
        var path = $"/Items/{itemId}/Images/{image.Type}";
        if (image.Index is { } index && (image.Type == "Backdrop" || image.Type == "Screenshot")) path += $"/{index}";
        var query = new List<QueryItem> { Q("maxWidth", maxWidth) };
        if (image.Tag is not null) query.Add(Q("tag", image.Tag));
        if (!string.IsNullOrEmpty(cacheBust)) query.Add(Q("v", cacheBust));
        return HttpApiClient.MakeUrl(BaseUrl, path, query);
    }

    // 字幕

    /// <summary>删除外挂字幕（只能删除外挂字幕，内嵌字幕属于视频文件）。Emby 的路径带媒体源 id。</summary>
    public Task DeleteSubtitleAsync(string itemId, string? mediaSourceId, int streamIndex, CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Delete,
            Kind == MediaServerKind.Emby
                ? $"/Videos/{itemId}/{mediaSourceId ?? itemId}/Subtitles/{streamIndex}"
                : $"/Videos/{itemId}/Subtitles/{streamIndex}",
            [], cancellationToken);
}
