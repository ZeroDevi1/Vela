using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class SeerrClient
{
    /// <summary>按制作公司或电视网的来源 ID 分页发现作品；不使用名称搜索代替分类条件。</summary>
    public Task<SeerrTitlePage> GetBrandTitlesAsync(SeerrBrandKind kind, int id, int page, CancellationToken token)
    {
        if (!Enum.IsDefined(kind) || id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        var path = kind == SeerrBrandKind.Studio ? "discover/movies/studio" : "discover/tv/network";
        return ReadTitlePageAsync($"{path}/{id.ToString(CultureInfo.InvariantCulture)}", page,
            kind == SeerrBrandKind.Studio ? CatalogMediaType.Movie : CatalogMediaType.Tv, token);
    }
    /// <summary>读取 Android 对应的五类发现分区，保持服务端地区、日期条件及排序；没有可用状态即为未知。</summary>
    public Task<SeerrTitlePage> GetDiscoveryAsync(SeerrDiscovery category, int page, CancellationToken token)
    {
        var (path, type) = category switch
        {
            SeerrDiscovery.Trending => ("discover/trending", (CatalogMediaType?)null),
            SeerrDiscovery.PopularMovies => ("discover/movies", CatalogMediaType.Movie),
            SeerrDiscovery.PopularSeries => ("discover/tv", CatalogMediaType.Tv),
            SeerrDiscovery.UpcomingMovies => ("discover/movies/upcoming", CatalogMediaType.Movie),
            SeerrDiscovery.UpcomingSeries => ("discover/tv/upcoming", CatalogMediaType.Tv),
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
        return ReadTitlePageAsync(path, page, type, token);
    }
    /// <summary>分页搜索电影与剧集；人物/合集及无身份条目计入跳过数，不改变服务端页码。</summary>
    public Task<SeerrTitlePage> SearchAsync(string query, int page, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (query.Length > 500) throw new ArgumentException("搜索内容过长。");
        return ReadTitlePageAsync($"search?query={Uri.EscapeDataString(query.Trim())}", page, null, token);
    }
    /// <summary>按原作品类型和 TMDB ID 查询推荐或相似作品；结果保持来源顺序。</summary>
    public Task<SeerrTitlePage> GetRelatedAsync(CatalogMediaType type, int tmdbId, bool similar, int page, CancellationToken token) =>
        ReadTitlePageAsync($"{TitlePath(type, tmdbId)}/{(similar ? "similar" : "recommendations")}", page, type, token);

    public async Task<SeerrTitleDetail> GetTitleAsync(CatalogMediaType type, int tmdbId, CancellationToken token)
    {
        RequireSession();
        using var json = await ReadAsync(TitlePath(type, tmdbId), token);
        var root = json.RootElement;
        var title = ReadTitle(root, type) ?? throw new InvalidDataException("Seerr 作品身份无效。");
        if (title.TmdbId != tmdbId || title.MediaType != type) throw new InvalidDataException("Seerr 返回了其他作品。");
        var runtime = Number(root, "runtime");
        if (runtime is null or 0 && root.TryGetProperty("episodeRunTime", out var runtimes) && runtimes.ValueKind == JsonValueKind.Array)
            runtime = runtimes.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var n) && n > 0).Select(x => (int?)x.GetInt32()).FirstOrDefault();
        var seasons = new List<SeerrSeason>();
        var info = OptionalObject(root, "mediaInfo");
        foreach (var season in Array(root, "seasons"))
        {
            if (Number(season, "seasonNumber") is not { } number) continue;
            var state = info is { } media ? Array(media, "seasons").FirstOrDefault(x => Number(x, "seasonNumber") == number) : default;
            seasons.Add(new(number, Number(season, "episodeCount"), state.ValueKind == JsonValueKind.Object ? Number(state, "status") : null));
        }
        var people = new List<SeerrPerson>();
        if (OptionalObject(root, "credits") is { } credits)
            foreach (var key in new[] { "cast", "crew" })
                foreach (var person in Array(credits, key))
                    if (Number(person, "id") is > 0 and var personId && Text(person, "name") is { Length: > 0 } name)
                        people.Add(new(personId, name, Text(person, key == "cast" ? "character" : "job")));
        return new(title, Text(root, type == CatalogMediaType.Movie ? "originalTitle" : "originalName"), Text(root, "tagline"),
            runtime is > 0 ? runtime : null, Names(root, "genres"), Names(root, "productionCompanies"), seasons,
            people.DistinctBy(x => (x.Id, x.Role)).ToArray(), ImageUri(Text(root, "backdropPath"), "w1280"));
    }
    private async Task<SeerrTitlePage> ReadTitlePageAsync(string path, int page, CatalogMediaType? type, CancellationToken token)
    {
        RequireSession();
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        using var json = await ReadAsync($"{path}{(path.Contains('?') ? '&' : '?')}page={page.ToString(CultureInfo.InvariantCulture)}", token);
        var root = json.RootElement;
        if (Number(root, "page") is { } returned && returned != page) throw new InvalidDataException("Seerr 返回页码不匹配。");
        var pages = Number(root, "totalPages"); var total = Number(root, "totalResults");
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Seerr 结果列表无效。");
        if (results.GetArrayLength() > 200 || (pages == 0 || total == 0) && results.GetArrayLength() > 0 || pages is > 0 && page > pages)
            throw new InvalidDataException("Seerr 分页信息无效。");
        var items = new List<SeerrTitle>(); var skipped = 0; var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in results.EnumerateArray())
        {
            var title = ReadTitle(item, type);
            if (title is not null && keys.Add(title.Key)) items.Add(title); else skipped++;
        }
        return new(items, page, pages, total, skipped);
    }
    private SeerrTitle? ReadTitle(JsonElement root, CatalogMediaType? fallback)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Seerr 作品格式无效。");
        var type = Text(root, "mediaType") switch { "movie" => CatalogMediaType.Movie, "tv" => CatalogMediaType.Tv, "" => fallback, _ => null };
        if (type is null || Number(root, "id") is not (> 0 and var id)) return null;
        var name = Text(root, type == CatalogMediaType.Movie ? "title" : "name");
        if (name.Length == 0) name = Text(root, type == CatalogMediaType.Movie ? "originalTitle" : "originalName");
        if (name.Length == 0) return null;
        double? rating = null;
        if (root.TryGetProperty("voteAverage", out var vote) && vote.ValueKind != JsonValueKind.Null)
            rating = vote.ValueKind == JsonValueKind.Number && vote.TryGetDouble(out var value) && double.IsFinite(value) && value is >= 0 and <= 10
                ? value : throw new InvalidDataException("Seerr 评分格式无效。");
        var info = OptionalObject(root, "mediaInfo");
        var status = info is { } media ? Number(media, "status") : null;
        return new(id, type.Value, name, Text(root, type == CatalogMediaType.Movie ? "releaseDate" : "firstAirDate"), rating,
            ImageUri(Text(root, "posterPath"), "w500"), Text(root, "overview"), status, info is { } fourK ? Number(fourK, "status4k") : null,
            status is 2 or 3 || info is { } requested && Array(requested, "requests").Any(x => Number(x, "status") is 1 or 2));
    }
    private Uri? ImageUri(string path, string size)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var file = path.TrimStart('/');
        if (file.Length == 0 || file.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) || file.Contains("..", StringComparison.Ordinal)) return null;
        return new Uri(BaseUri, $"imageproxy/tmdb/t/p/{size}/{file}");
    }
    private void RequireSession()
    {
        if (_connection is null) throw new InvalidOperationException("Seerr 目录需要登录。");
    }
    private static string TitlePath(CatalogMediaType type, int id)
    {
        if (!Enum.IsDefined(type) || id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        return $"{(type == CatalogMediaType.Movie ? "movie" : "tv")}/{id.ToString(CultureInfo.InvariantCulture)}";
    }
    private static int? Number(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 0 ? n : throw new InvalidDataException("Seerr 数值字段无效。");
    }
    private static JsonElement? OptionalObject(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.Object ? value : throw new InvalidDataException("Seerr 对象字段无效。");
    }
    private static JsonElement[] Array(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return [];
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : throw new InvalidDataException("Seerr 列表字段无效。");
    }
    private static string[] Names(JsonElement root, string key) => Array(root, key).Select(x => Text(x, "name")).Where(x => x.Length > 0).Distinct().ToArray();
}
