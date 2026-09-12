using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>独立公共目录客户端，固定官方 HTTPS 服务，禁止重定向，不继承媒体服务器认证。</summary>
public sealed partial class TmdbCatalogClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly TmdbCredential _credential;
    public TmdbCatalogClient(TmdbCredential credential, HttpMessageHandler? handler = null)
    {
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = new("https://api.themoviedb.org/3/"), Timeout = TimeSpan.FromSeconds(6) };
        if (credential.Kind == TmdbCredentialKind.ReadAccessToken)
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential.Secret);
    }

    /// <summary>读取原 Android 16 分区之一；页码 1–500，非筛选分区拒绝附加条件，日期默认使用本机日历日期。</summary>
    public async Task<CatalogPage> GetShelfAsync(CatalogShelf shelf, int page, CatalogFilter filter, CancellationToken token, DateOnly? today = null)
    {
        var info = CatalogShelfInfo.All.SingleOrDefault(value => value.Shelf == shelf) ?? throw new ArgumentOutOfRangeException(nameof(shelf));
        ValidateFilter(filter);
        if (!info.Filterable && filter != new CatalogFilter()) throw new ArgumentException("该分区不支持筛选。", nameof(filter));
        var date = today ?? DateOnly.FromDateTime(DateTime.Now);
        var type = info.MediaType == CatalogMediaType.Movie ? "movie" : "tv";
        var path = shelf switch
        {
            CatalogShelf.Day => "trending/all/day", CatalogShelf.Week => "trending/all/week",
            CatalogShelf.NowPlaying => "movie/now_playing", CatalogShelf.Upcoming => "movie/upcoming",
            _ => $"discover/{type}"
        };
        var parameters = new Dictionary<string, string>();
        if (shelf is CatalogShelf.NowPlaying or CatalogShelf.Upcoming) parameters["region"] = "CN";
        if (info.Filterable)
        {
            parameters["sort_by"] = "popularity.desc";
            if (shelf is CatalogShelf.TopMovies or CatalogShelf.TopTv or CatalogShelf.AnimationTop or CatalogShelf.RecentTop or CatalogShelf.Classics)
            { parameters["sort_by"] = "vote_average.desc"; parameters["vote_count.gte"] = "200"; }
            if (shelf is CatalogShelf.RecentTop or CatalogShelf.Classics)
            {
                parameters["vote_average.gte"] = "7";
                parameters["primary_release_date.lte"] = Format(shelf == CatalogShelf.Classics ? date.AddYears(-20) : date);
                if (shelf == CatalogShelf.RecentTop) parameters["primary_release_date.gte"] = Format(date.AddYears(-1));
            }
            if (shelf is CatalogShelf.AiringToday or CatalogShelf.OnAir)
            {
                parameters["air_date.gte"] = Format(date);
                parameters["air_date.lte"] = Format(shelf == CatalogShelf.OnAir ? date.AddDays(7) : date);
                parameters["timezone"] = "Asia/Shanghai";
            }
            if (shelf == CatalogShelf.NewTv)
            {
                parameters["first_air_date.gte"] = Format(new(date.Year, (date.Month - 1) / 3 * 3 + 1, 1));
                parameters["first_air_date.lte"] = Format(date);
            }
            var genres = new List<int>();
            if (info.Category == CatalogCategory.Animation) genres.Add(16);
            if (filter.Genre is { } genre && !genres.Contains(genre)) genres.Add(genre);
            if (genres.Count > 0) parameters["with_genres"] = string.Join(',', genres);
            if (filter.Year is { } year) parameters[type == "movie" ? "primary_release_year" : "first_air_date_year"] = year.ToString(CultureInfo.InvariantCulture);
            if (filter.Country.Length > 0) parameters["with_origin_country"] = filter.Country.ToUpperInvariant();
            if (filter.Sort != CatalogSort.Default)
                parameters["sort_by"] = filter.Sort switch { CatalogSort.Popularity => "popularity.desc", CatalogSort.Rating => "vote_average.desc", _ => type == "movie" ? "primary_release_date.desc" : "first_air_date.desc" };
            if (filter.Sort == CatalogSort.Rating) parameters["vote_count.gte"] = "200";
        }
        return await ReadPageAsync(path, info.MediaType, page, parameters, token);
    }

    /// <summary>独立 TMDB 电影/剧集搜索，查询 1–200 字符、页码 1–500；人物结果不进入可匹配作品集合。</summary>
    public Task<CatalogPage> SearchAsync(string query, int page, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (query.Length > 200) throw new ArgumentException("搜索词过长。", nameof(query));
        return ReadPageAsync("search/multi", null, page, new() { ["query"] = query.Trim() }, token);
    }

    /// <summary>读取电影或剧集的中文类型列表；失败和取消传播，也可用于保存凭据前验证访问能力。</summary>
    public async Task<IReadOnlyList<CatalogGenre>> GetGenresAsync(CatalogMediaType type, CancellationToken token)
    {
        using var json = await GetAsync($"genre/{TypeName(type)}/list", [], token);
        return json.RootElement.GetProperty("genres").EnumerateArray().Select(value => new CatalogGenre(PositiveId(value), RequiredText(value, "name"))).ToArray();
    }

    /// <summary>读取正整数 TMDB ID 的同类型详情及外部 ID/相似作品；身份不符拒绝返回，不产生库内播放资源。</summary>
    public async Task<CatalogTitle> GetDetailAsync(CatalogMediaType type, int id, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        using var json = await GetAsync($"{TypeName(type)}/{id}", new() { ["append_to_response"] = "external_ids,similar" }, token);
        var title = ReadTitle(json.RootElement, type);
        if (title.TmdbId != id) throw new InvalidDataException("目录详情身份不一致。");
        return title with
        {
            ImdbId = json.RootElement.TryGetProperty("external_ids", out var external) ? Text(external, "imdb_id") : null,
            CollectionId = json.RootElement.TryGetProperty("belongs_to_collection", out var collection) && collection.ValueKind == JsonValueKind.Object ? PositiveId(collection) : null,
            Genres = json.RootElement.TryGetProperty("genres", out var genres) ? genres.EnumerateArray().Select(value => new CatalogGenre(PositiveId(value), RequiredText(value, "name"))).ToArray() : [],
            Similar = json.RootElement.TryGetProperty("similar", out var similar) ? ReadTitles(similar.GetProperty("results"), type) : []
        };
    }

    /// <summary>读取电影合集及其成员，保留来源顺序；合集身份不符、缺失成员列表、网络失败或取消直接传播。</summary>
    public async Task<CatalogCollection> GetCollectionAsync(int id, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        using var json = await GetAsync($"collection/{id}", [], token);
        var root = json.RootElement;
        if (PositiveId(root) != id) throw new InvalidDataException("目录合集身份不一致。");
        return new(id, RequiredText(root, "name"), Text(root, "overview") ?? "", ReadTitles(root.GetProperty("parts"), CatalogMediaType.Movie));
    }

    private async Task<CatalogPage> ReadPageAsync(string path, CatalogMediaType? type, int page, Dictionary<string, string> parameters, CancellationToken token)
    {
        if (page is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(page));
        parameters["page"] = page.ToString(CultureInfo.InvariantCulture);
        using var json = await GetAsync(path, parameters, token);
        if (json.RootElement.GetProperty("page").GetInt32() != page) throw new InvalidDataException("目录返回页码不一致。");
        var total = json.RootElement.GetProperty("total_pages").GetInt32();
        if (total < 0) throw new InvalidDataException("目录总页数无效。");
        return new(ReadTitles(json.RootElement.GetProperty("results"), type), page, Math.Clamp(total, 1, 500));
    }

    private async Task<JsonDocument> GetAsync(string path, Dictionary<string, string> parameters, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        parameters["language"] = "zh-CN";
        parameters["include_adult"] = "false";
        if (_credential.Kind == TmdbCredentialKind.ApiKey) parameters["api_key"] = _credential.Secret;
        var query = string.Join('&', parameters.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        using var request = new HttpRequestMessage(HttpMethod.Get, path + "?" + query);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("TMDB 请求失败。", null, response.StatusCode);
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
    }
    private static void ValidateFilter(CatalogFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Genre is <= 0 || filter.Year is < 1800 or > 9999 || !Enum.IsDefined(filter.Sort) || filter.Country is null ||
            filter.Country.Length != 0 && (filter.Country.Length != 2 || !filter.Country.All(char.IsAsciiLetter)))
            throw new ArgumentException("目录筛选条件无效。", nameof(filter));
    }
    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string TypeName(CatalogMediaType type) => type switch { CatalogMediaType.Movie => "movie", CatalogMediaType.Tv => "tv", _ => throw new ArgumentOutOfRangeException(nameof(type)) };
    private static string? Text(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string RequiredText(JsonElement root, string name) => Text(root, name) is { Length: > 0 } value ? value : throw new InvalidDataException("目录文本字段缺失。");
    private static int PositiveId(JsonElement root) => root.TryGetProperty("id", out var value) && value.TryGetInt32(out var id) && id > 0 ? id : throw new InvalidDataException("目录身份缺失。");
    private static CatalogTitle ReadTitle(JsonElement root, CatalogMediaType type)
    {
        var poster = Text(root, "poster_path");
        if (poster is { Length: > 0 } && (poster[0] != '/' || poster[1..] is "" or "." or ".." || !poster[1..].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            throw new InvalidDataException("目录图片路径无效。");
        var rating = root.TryGetProperty("vote_average", out var vote) && vote.ValueKind == JsonValueKind.Number ? vote.GetDouble() : (double?)null;
        if (rating is < 0 or > 10) throw new InvalidDataException("目录评分无效。");
        return new(PositiveId(root), type, RequiredText(root, type == CatalogMediaType.Movie ? "title" : "name"), Text(root, "overview") ?? "",
            Text(root, type == CatalogMediaType.Movie ? "release_date" : "first_air_date") ?? "", rating,
            root.TryGetProperty("vote_count", out var count) ? Math.Max(0, count.GetInt32()) : 0,
            string.IsNullOrEmpty(poster) ? null : new Uri("https://image.tmdb.org/t/p/w342" + poster),
            root.TryGetProperty("genre_ids", out var ids) ? ids.EnumerateArray().Select(value => value.GetInt32()).ToArray() : []);
    }
    private static IReadOnlyList<CatalogTitle> ReadTitles(JsonElement results, CatalogMediaType? type) => results.EnumerateArray()
        .Select(root => (Root: root, Type: type ?? (Text(root, "media_type") switch { "movie" => CatalogMediaType.Movie, "tv" => CatalogMediaType.Tv, _ => (CatalogMediaType?)null })))
        .Where(row => row.Type.HasValue).Select(row => ReadTitle(row.Root, row.Type!.Value)).DistinctBy(title => title.Key).ToArray();
    public void Dispose() => _http.Dispose();
}
