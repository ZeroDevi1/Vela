using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vela.Core;

namespace Vela.Network;

public enum SeerrErrorKind { InvalidUrl, CredentialsRejected, SessionExpired, MissingSessionCookie, Http }

/// <summary>Seerr 请求失败。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class SeerrException(SeerrErrorKind kind, string message, int? statusCode = null, string? serverMessage = null) : Exception(message)
{
    public SeerrErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;
    /// <summary>错误体中的 <c>message</c>；没有时为 null。</summary>
    public string? ServerMessage { get; } = serverMessage;

    internal static SeerrException InvalidUrl() => new(SeerrErrorKind.InvalidUrl, "Seerr 地址无效，请填写 http(s):// 开头的地址");
    internal static SeerrException CredentialsRejected() => new(SeerrErrorKind.CredentialsRejected, "用户名或密码错误");
    internal static SeerrException SessionExpired() => new(SeerrErrorKind.SessionExpired, "Seerr 登录已失效，请重新连接");
    internal static SeerrException MissingSessionCookie() => new(SeerrErrorKind.MissingSessionCookie, "Seerr 没有返回登录会话");

    internal static SeerrException Http(int status, string? message) => new(
        SeerrErrorKind.Http,
        message is null ? $"Seerr 返回错误（HTTP {status}）" : $"Seerr 返回错误（HTTP {status}）：{message}",
        status, message);
}

/// <summary>条目在 Seerr 中的状态（<c>MediaStatus</c>，数值与服务端一致）。</summary>
public enum SeerrMediaStatus { Unknown = 1, Pending, Processing, PartiallyAvailable, Available, Blacklisted }

public static class SeerrMediaStatusExtensions
{
    public static string Title(this SeerrMediaStatus status) => status switch
    {
        SeerrMediaStatus.Unknown => "未请求",
        SeerrMediaStatus.Pending => "等待审核",
        SeerrMediaStatus.Processing => "处理中",
        SeerrMediaStatus.PartiallyAvailable => "部分可用",
        SeerrMediaStatus.Available => "已可用",
        SeerrMediaStatus.Blacklisted => "已屏蔽",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    /// <summary>服务端数值 → 状态；缺失或未知数值按「未请求」。</summary>
    internal static SeerrMediaStatus FromRaw(int? raw) =>
        raw is { } value && Enum.IsDefined((SeerrMediaStatus)value) ? (SeerrMediaStatus)value : SeerrMediaStatus.Unknown;
}

public sealed record SeerrStatus(string? Version);

public sealed record SeerrUser(int Id, string? DisplayName);

/// <summary>条目详情中与请求有关的部分。</summary>
public sealed record SeerrTitle
{
    public sealed record Season(int Number, string? Name, SeerrMediaStatus Status);

    public required int TmdbId { get; init; }
    public required CatalogMediaType MediaType { get; init; }
    public required string Name { get; init; }
    public string? PosterPath { get; init; }
    public required SeerrMediaStatus Status { get; init; }
    /// <summary>只含正片季（不含特别篇第 0 季）。</summary>
    public IReadOnlyList<Season> Seasons { get; init; } = [];
}

/// <summary>「我的请求」中的一条。</summary>
public sealed record SeerrRequest
{
    public required int Id { get; init; }
    /// <summary>1 待审核、2 已批准、3 已拒绝、4 失败、5 已完成；服务端未给出时为 0。</summary>
    public required int RequestStatus { get; init; }
    public required SeerrMediaStatus MediaStatus { get; init; }
    public int? TmdbId { get; init; }
    public CatalogMediaType? MediaType { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }

    public string RequestStatusTitle => RequestStatus switch
    {
        1 => "待审核",
        2 => "已批准",
        3 => "已拒绝",
        4 => "失败",
        5 => "已完成",
        _ => "未知"
    };
}

/// <summary>
/// Jellyseerr / Overseerr 接口（<c>/api/v1</c>）。不可变，可并发使用。
/// 登录用媒体服务器账号（<c>auth/jellyfin</c>，Emby 同样走这个端点）或 Seerr 本地账号（邮箱，<c>auth/local</c>），
/// 成功后服务器以 <c>connect.sid</c> Cookie 维持会话；之后的请求带上该 Cookie。会话不进进程级 Cookie 容器，
/// 由调用方保存在受保护的凭据存储中。请求失败抛出 <see cref="SeerrException"/>（连接失败为 <see cref="ApiException"/>）。
/// </summary>
public sealed class SeerrClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string? _cookie;
    private readonly HttpApiClient _http;

    public Uri BaseUrl { get; }

    /// <param name="baseUrl">Seerr 地址（可带或不带 <c>/api/v1</c>）。</param>
    /// <param name="cookie">登录得到的 <c>connect.sid=…</c>；未登录时为 null。</param>
    /// <exception cref="SeerrException">地址无效。</exception>
    public SeerrClient(string baseUrl, string? cookie = null, HttpApiClient? http = null)
    {
        BaseUrl = ServiceUrl.Normalize(baseUrl) ?? throw SeerrException.InvalidUrl();
        _cookie = cookie;
        _http = http ?? new HttpApiClient();
    }

    // 连接

    public Task<SeerrStatus> StatusAsync(CancellationToken cancellationToken = default) =>
        DecodeAsync<SeerrStatus>("status", null, cancellationToken);

    /// <summary>
    /// 登录并返回会话 Cookie。名称为邮箱时用 Seerr 本地账号，否则用媒体服务器账号；
    /// Seerr 尚未配置媒体服务器时需提供 <paramref name="mediaServerUrl"/>
    /// （已配置时服务器返回「hostname already configured」，去掉后重试一次）。
    /// </summary>
    public async Task<string> SignInAsync(string username, string password, string? mediaServerUrl, CancellationToken cancellationToken = default)
    {
        if (username.Contains('@') && username.Contains('.'))
        {
            return await SignInRequestAsync("auth/local", new JsonObject { ["email"] = username, ["password"] = password }, cancellationToken).ConfigureAwait(false);
        }
        var body = new JsonObject { ["username"] = username, ["password"] = password };
        if (mediaServerUrl is null) return await SignInRequestAsync("auth/jellyfin", body, cancellationToken).ConfigureAwait(false);
        try
        {
            return await SignInRequestAsync(
                "auth/jellyfin", new JsonObject { ["username"] = username, ["password"] = password, ["hostname"] = mediaServerUrl },
                cancellationToken).ConfigureAwait(false);
        }
        catch (SeerrException error) when (
            error.StatusCode == 500 && error.ServerMessage?.Contains("hostname already configured", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await SignInRequestAsync("auth/jellyfin", body, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> SignInRequestAsync(string path, JsonObject body, CancellationToken cancellationToken)
    {
        var response = await _http.RawAsync(
            new ApiRequest($"/api/v1/{path}") { Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(body) },
            BaseUrl, new Dictionary<string, string>(), cancellationToken).ConfigureAwait(false);
        if (response.Status is 401 or 403) throw SeerrException.CredentialsRejected();
        if (!response.IsSuccess) throw SeerrException.Http(response.Status, Message(response.Data));
        return SessionCookie(response.Headers) ?? throw SeerrException.MissingSessionCookie();
    }

    /// <summary>取 <c>connect.sid=…</c>（只保留名称与值，不带 Path / Expires 等属性）；没有时为 null。</summary>
    internal static string? SessionCookie(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out var values)) return null;
        return values
            .Select(value => value.Split(';')[0].Trim())
            .FirstOrDefault(pair => pair.StartsWith("connect.sid=", StringComparison.Ordinal));
    }

    public Task<SeerrUser> CurrentUserAsync(CancellationToken cancellationToken = default) =>
        DecodeAsync<SeerrUser>("auth/me", null, cancellationToken);

    // 条目与请求

    public async Task<SeerrTitle> TitleAsync(CatalogMediaType type, int tmdbId, CancellationToken cancellationToken = default)
    {
        var dto = await DecodeAsync<TitleDto>($"{type.ApiName()}/{tmdbId}", null, cancellationToken).ConfigureAwait(false);
        var seasonStatuses = new Dictionary<int, int>();
        foreach (var info in dto.MediaInfo?.Seasons ?? [])
        {
            if (info.SeasonNumber is { } number) seasonStatuses.TryAdd(number, info.Status ?? 1);
        }
        return new SeerrTitle
        {
            TmdbId = dto.Id ?? tmdbId,
            MediaType = type,
            Name = dto.Title ?? dto.Name ?? "",
            PosterPath = dto.PosterPath,
            Status = SeerrMediaStatusExtensions.FromRaw(dto.MediaInfo?.Status),
            Seasons =
            [
                .. (dto.Seasons ?? [])
                    .Where(season => season.SeasonNumber > 0)
                    .Select(season => new SeerrTitle.Season(
                        season.SeasonNumber!.Value, season.Name,
                        SeerrMediaStatusExtensions.FromRaw(seasonStatuses.TryGetValue(season.SeasonNumber.Value, out var status) ? status : null)))
            ]
        };
    }

    /// <summary>发起请求；剧集需指定季（null 时先读取条目并请求全部正片季）。</summary>
    public async Task RequestAsync(CatalogMediaType type, int tmdbId, IReadOnlyList<int>? seasons, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject { ["mediaType"] = type.ApiName(), ["mediaId"] = tmdbId, ["is4k"] = false };
        if (type == CatalogMediaType.Tv)
        {
            seasons ??= [.. (await TitleAsync(CatalogMediaType.Tv, tmdbId, cancellationToken).ConfigureAwait(false)).Seasons.Select(season => season.Number)];
            body["seasons"] = new JsonArray([.. seasons.Select(season => (JsonNode?)JsonValue.Create(season))]);
        }
        await SendAsync(
            new ApiRequest("/api/v1/request") { Method = HttpMethod.Post, Body = JsonSerializer.SerializeToUtf8Bytes(body) },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>当前用户发起的请求（新的在前）。</summary>
    public async Task<IReadOnlyList<SeerrRequest>> MyRequestsAsync(int userId, int take = 30, CancellationToken cancellationToken = default)
    {
        var dto = await DecodeAsync<RequestsDto>(
            "request",
            [
                new("take", take.ToString(CultureInfo.InvariantCulture)), new("skip", "0"), new("filter", "all"), new("sort", "added"),
                new("requestedBy", userId.ToString(CultureInfo.InvariantCulture))
            ],
            cancellationToken).ConfigureAwait(false);
        return
        [
            .. (dto.Results ?? []).Select(item => new SeerrRequest
            {
                Id = item.Id,
                RequestStatus = item.Status ?? 0,
                MediaStatus = SeerrMediaStatusExtensions.FromRaw(item.Media?.Status),
                TmdbId = item.Media?.TmdbId,
                MediaType = item.Media?.MediaType switch
                {
                    "movie" => CatalogMediaType.Movie,
                    "tv" => CatalogMediaType.Tv,
                    _ => null
                },
                CreatedAt = item.CreatedAt
            })
        ];
    }

    // 请求执行

    private async Task<T> DecodeAsync<T>(string path, IReadOnlyList<QueryItem>? query, CancellationToken cancellationToken)
    {
        var data = await SendAsync(new ApiRequest($"/api/v1/{path}") { Query = query ?? [] }, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<T>(data, Json) ?? throw SeerrException.Http(200, "响应格式无法识别");
        }
        catch (JsonException)
        {
            throw SeerrException.Http(200, "响应格式无法识别");
        }
    }

    private async Task<byte[]> SendAsync(ApiRequest request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>();
        if (_cookie is not null) headers["Cookie"] = _cookie;
        var response = await _http.RawAsync(request, BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        if (response.Status is 401 or 403 && _cookie is not null) throw SeerrException.SessionExpired();
        if (!response.IsSuccess) throw SeerrException.Http(response.Status, Message(response.Data));
        return response.Data;
    }

    /// <summary>错误体中的 <c>message</c>；取不到时为 null。</summary>
    internal static string? Message(ReadOnlySpan<byte> data) =>
        LooseJson.Parse(data) is { } body && LooseJson.Property(body, "message") is { ValueKind: JsonValueKind.String } message
            ? message.GetString()
            : null;

    // DTO（字段名经 camelCase 策略映射）

    private sealed record TitleDto
    {
        internal sealed record SeasonInfoDto(int? SeasonNumber, int? Status);

        internal sealed record MediaInfoDto
        {
            public int? Status { get; init; }
            public List<SeasonInfoDto>? Seasons { get; init; }
        }

        internal sealed record SeasonDto(int? SeasonNumber, string? Name);

        public int? Id { get; init; }
        public string? Title { get; init; }
        public string? Name { get; init; }
        public string? PosterPath { get; init; }
        public MediaInfoDto? MediaInfo { get; init; }
        public List<SeasonDto>? Seasons { get; init; }
    }

    private sealed record RequestsDto
    {
        internal sealed record MediaDto(int? TmdbId, string? MediaType, int? Status);

        internal sealed record ItemDto
        {
            public required int Id { get; init; }
            public int? Status { get; init; }
            public MediaDto? Media { get; init; }
            public DateTimeOffset? CreatedAt { get; init; }
        }

        public List<ItemDto>? Results { get; init; }
    }
}
