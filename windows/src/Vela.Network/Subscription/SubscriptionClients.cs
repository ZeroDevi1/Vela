using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vela.Core;

namespace Vela.Network;

public enum MoviePilotErrorKind
{
    InvalidUrl,
    LoginRequired,
    /// <summary>账号开启了二次验证，登录时必须填写验证码（后端返回 401 +「需要二次验证」）。</summary>
    MfaRequired,
    /// <summary>非 2xx。</summary>
    Http,
    /// <summary>服务端明确拒绝（登录失败、订阅写入失败等），消息来自后端。</summary>
    Rejected,
    Malformed
}

/// <summary>MoviePilot 请求失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class MoviePilotException(MoviePilotErrorKind kind, string message, int? statusCode = null) : Exception(message)
{
    public MoviePilotErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;

    internal static MoviePilotException InvalidUrl() => new(MoviePilotErrorKind.InvalidUrl, "MoviePilot 地址无效");
    internal static MoviePilotException LoginRequired() => new(MoviePilotErrorKind.LoginRequired, "MoviePilot 登录已失效，请重新连接");
    internal static MoviePilotException MfaRequired() => new(MoviePilotErrorKind.MfaRequired, "该账号已开启二次验证，请填写两步验证码后再连接");
    internal static MoviePilotException Rejected(string message) => new(MoviePilotErrorKind.Rejected, message);
    internal static MoviePilotException Malformed() => new(MoviePilotErrorKind.Malformed, "无法解析 MoviePilot 响应");

    /// <param name="detail">后端 FastAPI 错误体中的 <c>detail</c>（可能为空）。</param>
    internal static MoviePilotException Http(int status, string? detail) => new(
        MoviePilotErrorKind.Http,
        detail is null ? $"MoviePilot 返回错误（HTTP {status}）" : $"MoviePilot 返回错误（HTTP {status}）：{detail}",
        status);
}

/// <summary>某季的一集（来自 MoviePilot 代理的 TMDB 数据）。</summary>
/// <param name="AirDate"><c>yyyy-MM-dd</c>。</param>
public sealed record MoviePilotEpisode(int? Number, string? Name, string? AirDate);

/// <summary>豆瓣条目（经 MoviePilot 搜索）。只有带 TMDB / IMDb id 的结果才能进入目录详情。</summary>
public sealed record DoubanTitle
{
    public required string DoubanId { get; init; }
    public required string Title { get; init; }
    public string? Overview { get; init; }
    public Uri? PosterUrl { get; init; }
    public required CatalogMediaType MediaType { get; init; }
    public string? Year { get; init; }
    public int? TmdbId { get; init; }
    public string? ImdbId { get; init; }
    public double? Rating { get; init; }
}

/// <summary>
/// MoviePilot v2 接口（<c>/api/v1</c>）。订阅真相源在 MoviePilot，客户端只读写、不缓存。不可变，可并发使用。
/// 所有请求方法失败时抛出 <see cref="MoviePilotException"/>（连接失败为 <see cref="ApiException"/>）。
/// </summary>
public sealed class MoviePilotClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly string? _token;
    private readonly HttpApiClient _http;

    public Uri BaseUrl { get; }

    /// <param name="baseUrl">用户输入的地址，可带或不带 <c>/api/v1</c>。</param>
    /// <param name="token">access token；未登录时为 null，只能调用 <see cref="LoginAsync"/>。</param>
    /// <exception cref="MoviePilotException">地址无效。</exception>
    public MoviePilotClient(string baseUrl, string? token = null, HttpApiClient? http = null)
    {
        BaseUrl = Normalize(baseUrl) ?? throw MoviePilotException.InvalidUrl();
        _token = token;
        _http = http ?? new HttpApiClient();
    }

    /// <summary>去掉末尾斜杠与 <c>/api/v1</c>；只接受不带账号、查询与片段的 http(s) 地址。</summary>
    public static Uri? Normalize(string raw) => ServiceUrl.Normalize(raw);

    // 接口

    /// <summary>用户名密码换 access token（表单提交）。</summary>
    /// <param name="otp">两步验证码；未开启二次验证时留空。</param>
    public async Task<string> LoginAsync(string username, string password, string otp = "", CancellationToken cancellationToken = default)
    {
        var form = $"username={Uri.EscapeDataString(username)}&password={Uri.EscapeDataString(password)}";
        if (otp.Length > 0) form += $"&otp_password={Uri.EscapeDataString(otp)}";
        var result = await SendAsync(
            new ApiRequest("/api/v1/login/access-token")
            {
                Method = HttpMethod.Post, Body = Encoding.UTF8.GetBytes(form), ContentType = "application/x-www-form-urlencoded", Timeout = Timeout
            },
            authorized: false, cancellationToken).ConfigureAwait(false);
        return LooseJson.String(result, "access_token") ?? throw MoviePilotException.Malformed();
    }

    public async Task<IReadOnlyList<SubscriptionRecord>> SubscriptionsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await GetAsync("subscribe/", null, cancellationToken).ConfigureAwait(false);
        return [.. Rows(rows).Select(ParseSubscription).OfType<SubscriptionRecord>()];
    }

    /// <param name="season">剧集订阅的季号；电影为 null。</param>
    public async Task AddSubscriptionAsync(CatalogTitle title, int? season, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["name"] = title.Title,
            ["tmdbid"] = title.TmdbId,
            ["type"] = title.MediaType == CatalogMediaType.Movie ? "电影" : "电视剧"
        };
        if (title.Year is { } year) body["year"] = year.ToString(CultureInfo.InvariantCulture);
        if (season is { } value) body["season"] = value;
        CheckSuccess(await SendAsync(
            new ApiRequest("/api/v1/subscribe/") { Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(body), Timeout = Timeout },
            authorized: true, cancellationToken).ConfigureAwait(false));
    }

    /// <param name="id">订阅行 id（<see cref="SubscriptionRecord.Id"/>）。</param>
    public async Task RemoveSubscriptionAsync(int id, CancellationToken cancellationToken = default) =>
        CheckSuccess(await SendAsync(
            new ApiRequest($"/api/v1/subscribe/{id}") { Method = HttpMethod.Delete, Timeout = Timeout },
            authorized: true, cancellationToken).ConfigureAwait(false));

    /// <summary>某季各集的播出日期。</summary>
    public async Task<IReadOnlyList<MoviePilotEpisode>> EpisodesAsync(int tmdbId, int season, string? episodeGroup = null, CancellationToken cancellationToken = default)
    {
        var rows = await GetAsync(
            $"tmdb/{tmdbId}/{season}", episodeGroup is null ? null : [new("episode_group", episodeGroup)], cancellationToken).ConfigureAwait(false);
        return
        [
            .. Rows(rows).Select(row => new MoviePilotEpisode(
                LooseJson.Int(row, "episode_number"), LooseJson.String(row, "name"), LooseJson.String(row, "air_date")))
        ];
    }

    /// <summary>电影上映日期（<c>yyyy-MM-dd</c>）；后端没有时为 null。</summary>
    public async Task<string?> MovieReleaseDateAsync(int tmdbId, CancellationToken cancellationToken = default)
    {
        var result = await GetAsync($"media/tmdb:{tmdbId}", [new("type_name", "电影")], cancellationToken).ConfigureAwait(false);
        return LooseJson.String(result, "release_date");
    }

    /// <summary>豆瓣搜索（经 MoviePilot 代理）。缺少豆瓣 id 或标题的行丢弃。</summary>
    public async Task<IReadOnlyList<DoubanTitle>> SearchDoubanAsync(string query, CancellationToken cancellationToken = default)
    {
        var rows = await GetAsync("media/search", [new("title", query), new("source", "douban"), new("count", "30")], cancellationToken).ConfigureAwait(false);
        var results = new List<DoubanTitle>();
        foreach (var row in Rows(rows))
        {
            if (LooseJson.String(row, "douban_id") is not { } id || LooseJson.String(row, "title") is not { } title) continue;
            var releaseDate = LooseJson.String(row, "release_date");
            results.Add(new DoubanTitle
            {
                DoubanId = id,
                Title = title,
                Overview = LooseJson.String(row, "overview"),
                PosterUrl = Uri.TryCreate(LooseJson.String(row, "poster_path"), UriKind.Absolute, out var poster) ? poster : null,
                MediaType = LooseJson.String(row, "type") == "电影" ? CatalogMediaType.Movie : CatalogMediaType.Tv,
                Year = LooseJson.String(row, "year") ?? (releaseDate is null ? null : releaseDate[..Math.Min(4, releaseDate.Length)]),
                TmdbId = LooseJson.Int(row, "tmdb_id") is > 0 and var tmdbId ? tmdbId : null,
                ImdbId = LooseJson.String(row, "imdb_id"),
                Rating = LooseJson.Double(row, "vote_average")
            });
        }
        return results;
    }

    // 解析

    /// <summary>解析订阅行；缺少有效 id 时为 null。电影不带季号。</summary>
    internal static SubscriptionRecord? ParseSubscription(JsonElement row)
    {
        if (LooseJson.Int(row, "id") is not { } id || id <= 0) return null;
        var type = SubscriptionRecord.MediaTypeFromMoviePilot(LooseJson.String(row, "type"));
        return new SubscriptionRecord
        {
            Id = id,
            Name = LooseJson.String(row, "name") ?? "",
            PosterUrl = Uri.TryCreate(LooseJson.String(row, "poster"), UriKind.Absolute, out var poster) ? poster : null,
            MediaType = type,
            Season = type == CatalogMediaType.Tv && LooseJson.Int(row, "season") is >= 0 and var season ? season : null,
            TmdbId = LooseJson.Int(row, "tmdbid") is > 0 and var tmdbId ? tmdbId : null,
            Year = LooseJson.String(row, "year"),
            State = LooseJson.String(row, "state"),
            TotalEpisodes = LooseJson.Int(row, "total_episode") is > 0 and var total ? total : null,
            LackEpisodes = LooseJson.Int(row, "lack_episode"),
            EpisodeGroup = LooseJson.String(row, "episode_group")
        };
    }

    /// <exception cref="MoviePilotException">不是数组。</exception>
    private static IEnumerable<JsonElement> Rows(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object)
            : throw MoviePilotException.Malformed();

    private static void CheckSuccess(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) throw MoviePilotException.Malformed();
        if (LooseJson.Bool(result, "success") != true)
        {
            throw MoviePilotException.Rejected(LooseJson.String(result, "message") ?? "MoviePilot 拒绝了此操作");
        }
    }

    /// <summary>FastAPI 错误体的 <c>detail</c>：字符串，或校验错误的 <c>[{"msg": …}]</c> 列表；取不到时为 null。</summary>
    internal static string? ErrorDetail(ReadOnlySpan<byte> data)
    {
        if (LooseJson.Parse(data) is not { ValueKind: JsonValueKind.Object } body) return null;
        var detail = LooseJson.Property(body, "detail");
        if (LooseJson.String(detail) is { } text) return text;
        if (detail is { ValueKind: JsonValueKind.Array } items)
        {
            var messages = items.EnumerateArray().Select(item => LooseJson.String(item, "msg")).OfType<string>().ToList();
            return messages.Count == 0 ? null : string.Join("；", messages);
        }
        return LooseJson.String(body, "message");
    }

    // 请求

    /// <param name="path">相对 <c>/api/v1/</c> 的路径；列表接口末尾的斜杠必须保留。</param>
    private Task<JsonElement> GetAsync(string path, IReadOnlyList<QueryItem>? query, CancellationToken cancellationToken) =>
        SendAsync(new ApiRequest($"/api/v1/{path}") { Query = query ?? [], Timeout = Timeout }, authorized: true, cancellationToken);

    private async Task<JsonElement> SendAsync(ApiRequest request, bool authorized, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>();
        if (authorized) headers["Authorization"] = $"Bearer {_token ?? throw MoviePilotException.LoginRequired()}";
        var response = await _http.RawAsync(request, BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        if (response.Status is 401 or 403)
        {
            if (authorized) throw MoviePilotException.LoginRequired();
            // 登录接口：密码正确但需要二次验证时同样是 401，靠响应头 / detail 区分，不能一律报「密码错误」。
            var detail = ErrorDetail(response.Data);
            if (response.Header("X-MFA-Required") == "true" || detail == "需要二次验证") throw MoviePilotException.MfaRequired();
            throw MoviePilotException.Rejected(detail ?? "用户名或密码错误");
        }
        if (!response.IsSuccess) throw MoviePilotException.Http(response.Status, ErrorDetail(response.Data));
        return LooseJson.Parse(response.Data) ?? throw MoviePilotException.Malformed();
    }
}

/// <summary>Bangumi 放送日历中的一个条目。</summary>
/// <param name="Weekday">1 = 周一 … 7 = 周日。</param>
public sealed record BangumiSubject(int Id, string Name, string? NameCN, Uri? ImageUrl, int Weekday);

/// <summary>Bangumi 公开放送日历（<c>api.bgm.tv/calendar</c>），无需登录。</summary>
public sealed class BangumiClient(HttpApiClient? http = null)
{
    private static readonly Uri BaseUrl = new("https://api.bgm.tv");

    private readonly HttpApiClient _http = http ?? new HttpApiClient();

    /// <exception cref="ApiException">请求失败或响应不是预期结构。</exception>
    public async Task<IReadOnlyList<BangumiSubject>> CalendarAsync(CancellationToken cancellationToken = default)
    {
        // Bangumi 要求带可识别的 User-Agent。
        var headers = new Dictionary<string, string> { ["User-Agent"] = "VelaCalendar/1.0 (https://github.com/ZeroDevi1/Vela)" };
        var response = await _http.DataAsync(
            new ApiRequest("/calendar") { Timeout = TimeSpan.FromSeconds(15) }, BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        if (LooseJson.Parse(response.Data) is not { ValueKind: JsonValueKind.Array } days) throw ApiException.Decoding("Bangumi 日历不是数组");

        var subjects = new List<BangumiSubject>();
        foreach (var day in days.EnumerateArray())
        {
            if (LooseJson.Property(day, "weekday") is not { } weekdayNode || LooseJson.Int(weekdayNode, "id") is not { } weekday
                || LooseJson.Property(day, "items") is not { ValueKind: JsonValueKind.Array } items)
            {
                continue;
            }
            foreach (var item in items.EnumerateArray())
            {
                if (LooseJson.Int(item, "id") is not { } id) continue;
                var images = LooseJson.Property(item, "images");
                var image = images is { } node ? LooseJson.String(node, "large") ?? LooseJson.String(node, "common") : null;
                subjects.Add(new BangumiSubject(
                    id,
                    LooseJson.String(item, "name") ?? "",
                    LooseJson.String(item, "name_cn"),
                    // 接口给出的图片地址是 http，站点支持 https。
                    Uri.TryCreate(image?.Replace("http://", "https://", StringComparison.Ordinal), UriKind.Absolute, out var imageUrl) ? imageUrl : null,
                    weekday));
            }
        }
        return subjects;
    }
}
