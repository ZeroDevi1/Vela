using System.Text.Json;
using System.Text.RegularExpressions;
using Vela.Core;

namespace Vela.Network;

public enum TmdbErrorKind { MissingKey, InvalidKey, Http, Transport }

/// <summary>TMDB 请求失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class TmdbException(TmdbErrorKind kind, string message, int? statusCode = null) : Exception(message)
{
    public TmdbErrorKind Kind { get; } = kind;
    /// <summary>只有 <see cref="TmdbErrorKind.Http"/> 才有。</summary>
    public int? StatusCode { get; } = statusCode;
}

public sealed record TmdbPage(IReadOnlyList<CatalogTitle> Results, int Page, int TotalPages);

public sealed record TmdbGenre(int Id, string Name);

public sealed record TmdbCastMember(int Id, string Name, string? Character, string? ProfilePath);

/// <summary>目录详情（列表接口之外补充的字段）。</summary>
public sealed record TmdbDetail
{
    public required CatalogTitle Title { get; init; }
    public IReadOnlyList<TmdbGenre> Genres { get; init; } = [];
    public string? Tagline { get; init; }
    /// <summary>电影时长（分钟）。</summary>
    public int? Runtime { get; init; }
    public int? NumberOfSeasons { get; init; }
    public string? Status { get; init; }
    public string? ImdbId { get; init; }
    public int? TvdbId { get; init; }
    public IReadOnlyList<TmdbCastMember> Cast { get; init; } = [];
    public IReadOnlyList<CatalogTitle> Recommendations { get; init; } = [];
}

/// <summary>
/// TMDB v3 接口。不可变、无状态，可在任意线程并发使用。
/// 凭据两种格式：v3 API Key（32 位十六进制，走 <c>api_key</c> 参数）与 v4 Read Access Token（JWT，走 Bearer 头）。
/// 请求地址可能带 v3 key，不得写入日志。
/// </summary>
public sealed partial class TmdbClient(string credential, HttpApiClient? http = null)
{
    private static readonly Uri BaseUrl = new("https://api.themoviedb.org/3");
    private const string Language = "zh-CN";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly string _credential = credential.Trim();
    private readonly HttpApiClient _http = http ?? new HttpApiClient();

    /// <summary>v3 key 为 32 个字符，v4 token 是远长于 40 个字符的 JWT。</summary>
    private bool UsesBearer => _credential.Length > 40;

    [GeneratedRegex("^tt[0-9]+$")]
    private static partial Regex ImdbIdPattern();

    // 接口

    /// <param name="mediaType">类型固定的列表不带 <c>media_type</c>，用它补上；混合列表（趋势榜）传 null。</param>
    public async Task<TmdbPage> PageAsync(CatalogRequest request, CatalogMediaType? mediaType, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<PageDto>(request.Path, request.Parameters, cancellationToken).ConfigureAwait(false);
        return new TmdbPage(Titles(dto.Results, mediaType), dto.Page ?? 1, Math.Min(dto.TotalPages ?? 1, 500));
    }

    public async Task<IReadOnlyList<TmdbGenre>> GenresAsync(CatalogMediaType type, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<GenresDto>($"genre/{type.ApiName()}/list", null, cancellationToken).ConfigureAwait(false);
        return [.. (dto.Genres ?? []).Select(genre => new TmdbGenre(genre.Id, genre.Name))];
    }

    /// <exception cref="TmdbException">条目缺少标题等必要字段时按 404 处理。</exception>
    public async Task<TmdbDetail> DetailAsync(CatalogMediaType type, int id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<DetailDto>(
            $"{type.ApiName()}/{id}", new Dictionary<string, string> { ["append_to_response"] = "external_ids,credits,recommendations" },
            cancellationToken).ConfigureAwait(false);
        return new TmdbDetail
        {
            Title = dto.ToTitle(type) ?? throw NotFound(),
            Genres = [.. (dto.Genres ?? []).Select(genre => new TmdbGenre(genre.Id, genre.Name))],
            Tagline = string.IsNullOrEmpty(dto.Tagline) ? null : dto.Tagline,
            Runtime = dto.Runtime,
            NumberOfSeasons = dto.NumberOfSeasons,
            Status = dto.Status,
            ImdbId = dto.ExternalIds?.ImdbId ?? dto.ImdbId,
            TvdbId = dto.ExternalIds?.TvdbId,
            Cast = [.. (dto.Credits?.Cast ?? []).Take(20).Select(cast => new TmdbCastMember(cast.Id, cast.Name, cast.Character, cast.ProfilePath))],
            Recommendations = Titles(dto.Recommendations?.Results ?? [], type)
        };
    }

    /// <summary>只取条目基本信息（标题、海报、日期），不附带演职员与推荐；获奖作品列表按 TMDB id 补全用。</summary>
    public async Task<CatalogTitle> TitleAsync(CatalogMediaType type, int id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<DetailDto>($"{type.ApiName()}/{id}", null, cancellationToken).ConfigureAwait(false);
        return dto.ToTitle(type) ?? throw NotFound();
    }

    /// <summary>按 IMDb id 查找（豆瓣条目只有 IMDb id 时换算 TMDB 身份）。id 格式不是 <c>tt</c> + 数字时返回空列表，不发请求。</summary>
    public async Task<IReadOnlyList<CatalogTitle>> FindAsync(string imdbId, CancellationToken cancellationToken = default)
    {
        if (!ImdbIdPattern().IsMatch(imdbId)) return [];
        var dto = await GetAsync<FindDto>(
            $"find/{imdbId}", new Dictionary<string, string> { ["external_source"] = "imdb_id" }, cancellationToken).ConfigureAwait(false);
        return [.. Titles(dto.MovieResults ?? [], CatalogMediaType.Movie), .. Titles(dto.TvResults ?? [], CatalogMediaType.Tv)];
    }

    public async Task<IReadOnlyList<CatalogTitle>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync<PageDto>(
            "search/multi", new Dictionary<string, string> { ["query"] = query, ["include_adult"] = "false" }, cancellationToken).ConfigureAwait(false);
        return Titles(dto.Results, null);
    }

    private static IReadOnlyList<CatalogTitle> Titles(IEnumerable<TitleDto>? results, CatalogMediaType? defaultType) =>
        [.. (results ?? []).Select(result => result.ToTitle(defaultType)).OfType<CatalogTitle>()];

    private static TmdbException NotFound() => new(TmdbErrorKind.Http, "TMDB 返回错误（HTTP 404）", 404);

    // 请求

    /// <exception cref="TmdbException">未配置凭据、凭据无效、HTTP 错误或连接失败。</exception>
    /// <exception cref="ApiException">响应无法解析（<see cref="ApiErrorKind.Decoding"/>）。</exception>
    private async Task<T> GetAsync<T>(string path, IReadOnlyDictionary<string, string>? parameters, CancellationToken cancellationToken)
    {
        if (_credential.Length == 0) throw new TmdbException(TmdbErrorKind.MissingKey, "未配置 TMDB API Key，请在设置中填写");
        var query = (parameters ?? new Dictionary<string, string>()).Select(pair => new QueryItem(pair.Key, pair.Value)).ToList();
        query.Add(new QueryItem("language", Language));
        if (!UsesBearer) query.Add(new QueryItem("api_key", _credential));
        var headers = new Dictionary<string, string>();
        if (UsesBearer) headers["Authorization"] = $"Bearer {_credential}";

        ApiResponse response;
        try
        {
            response = await _http.DataAsync(
                new ApiRequest(path) { Query = [.. query.OrderBy(item => item.Name, StringComparer.Ordinal)], Timeout = TimeSpan.FromSeconds(10) },
                BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        }
        catch (ApiException error)
        {
            throw error.Kind switch
            {
                ApiErrorKind.Unauthorized => new TmdbException(TmdbErrorKind.InvalidKey, "TMDB API Key 无效"),
                ApiErrorKind.Http => new TmdbException(TmdbErrorKind.Http, $"TMDB 返回错误（HTTP {error.StatusCode}）", error.StatusCode),
                _ => new TmdbException(TmdbErrorKind.Transport, error.Message)
            };
        }
        try
        {
            return JsonSerializer.Deserialize<T>(response.Data, Json) ?? throw ApiException.Decoding("响应为空");
        }
        catch (JsonException error)
        {
            throw ApiException.Decoding(error.Message, error);
        }
    }

    // DTO（字段名经 snake_case 策略映射）

    private sealed record PageDto
    {
        public int? Page { get; init; }
        public List<TitleDto>? Results { get; init; }
        public int? TotalPages { get; init; }
    }

    private record TitleDto
    {
        public int Id { get; init; }
        public string? MediaType { get; init; }
        public string? Title { get; init; }
        public string? Name { get; init; }
        public string? OriginalTitle { get; init; }
        public string? OriginalName { get; init; }
        public string? Overview { get; init; }
        public string? PosterPath { get; init; }
        public string? BackdropPath { get; init; }
        public string? ReleaseDate { get; init; }
        public string? FirstAirDate { get; init; }
        public double? VoteAverage { get; init; }
        public List<int>? GenreIds { get; init; }

        /// <summary>趋势榜等混合列表带 <c>media_type</c>，类型固定的列表不带，用 <paramref name="defaultType"/> 补上；人物等其他类型丢弃。</summary>
        public CatalogTitle? ToTitle(CatalogMediaType? defaultType)
        {
            var type = MediaType switch
            {
                "movie" => CatalogMediaType.Movie,
                "tv" => CatalogMediaType.Tv,
                null => defaultType,
                _ => null
            };
            var name = Title ?? Name;
            if (type is not { } mediaType || Id <= 0 || string.IsNullOrEmpty(name)) return null;
            var date = ReleaseDate ?? FirstAirDate;
            return new CatalogTitle
            {
                TmdbId = Id,
                MediaType = mediaType,
                Title = name,
                OriginalTitle = OriginalTitle ?? OriginalName,
                Overview = string.IsNullOrEmpty(Overview) ? null : Overview,
                PosterPath = PosterPath,
                BackdropPath = BackdropPath,
                Date = string.IsNullOrEmpty(date) ? null : date,
                VoteAverage = VoteAverage > 0 ? VoteAverage : null,
                GenreIds = GenreIds ?? []
            };
        }
    }

    private sealed record FindDto
    {
        public List<TitleDto>? MovieResults { get; init; }
        public List<TitleDto>? TvResults { get; init; }
    }

    private sealed record GenreDto(int Id, string Name);

    private sealed record GenresDto
    {
        public List<GenreDto>? Genres { get; init; }
    }

    /// <summary>详情响应在条目基本字段之外附带类型、外部 id、演职员与推荐。</summary>
    private sealed record DetailDto : TitleDto
    {
        internal sealed record ExternalIdsDto
        {
            public string? ImdbId { get; init; }
            public int? TvdbId { get; init; }
        }

        internal sealed record CastDto
        {
            public required int Id { get; init; }
            public required string Name { get; init; }
            public string? Character { get; init; }
            public string? ProfilePath { get; init; }
        }

        internal sealed record CreditsDto
        {
            public List<CastDto>? Cast { get; init; }
        }

        internal sealed record RecommendationsDto
        {
            public List<TitleDto>? Results { get; init; }
        }

        public List<GenreDto>? Genres { get; init; }
        public string? Tagline { get; init; }
        public int? Runtime { get; init; }
        public int? NumberOfSeasons { get; init; }
        public string? Status { get; init; }
        public string? ImdbId { get; init; }
        public ExternalIdsDto? ExternalIds { get; init; }
        public CreditsDto? Credits { get; init; }
        public RecommendationsDto? Recommendations { get; init; }
    }
}
