using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Network;

// Jellyfin / Emby 共用的 DTO，属性名即 JSON 字段名（PascalCase）。只声明当前用到的字段，新增字段时按需补充。

public sealed record PublicSystemInfo
{
    public string? ServerName { get; init; }
    public string? ProductName { get; init; }
    public string? Version { get; init; }
    public string? Id { get; init; }
    public string? LocalAddress { get; init; }
}

/// <summary>
/// 登录请求体。只发送明文字段 <c>Pw</c>：Emby 的 <c>Password</c> 是旧版 SHA1 哈希字段，
/// 若同时携带明文 <c>Password</c>，Emby 会按哈希校验并返回 401（多次失败还可能触发账号锁定）。
/// </summary>
internal sealed record AuthenticateByNameBody(string Username, string Pw);

public sealed record AuthenticationResult
{
    public sealed record AuthenticatedUser
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public string? ServerId { get; init; }
        public string? PrimaryImageTag { get; init; }
    }

    public required AuthenticatedUser User { get; init; }
    public required string AccessToken { get; init; }
    public string? ServerId { get; init; }
}

public sealed record QueryResult<T>
{
    public IReadOnlyList<T> Items { get; init => field = value ?? []; } = [];
    public int? TotalRecordCount { get; init; }
}

/// <summary>Emby 的 Studios / GenreItems 的 Id 是数字，Jellyfin 是字符串，两种都接受；其他类型读作 null。</summary>
internal sealed class FlexibleIdConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var number) ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

internal sealed record BaseItemDto
{
    internal sealed record UserDataDto
    {
        public long? PlaybackPositionTicks { get; init; }
        public bool? Played { get; init; }
        public bool? IsFavorite { get; init; }
        public int? UnplayedItemCount { get; init; }
        public DateTimeOffset? LastPlayedDate { get; init; }
    }

    internal sealed record RemoteTrailerDto
    {
        public required string Url { get; init; }
        public string? Name { get; init; }
    }

    internal sealed record ChapterDto
    {
        public string? Name { get; init; }
        public required long StartPositionTicks { get; init; }
        public string? MarkerType { get; init; }
        public string? ImageTag { get; init; }
    }

    internal sealed record PersonDto
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public string? Role { get; init; }
        public string? Type { get; init; }
        public string? PrimaryImageTag { get; init; }
    }

    internal sealed record NameIdDto
    {
        public required string Name { get; init; }
        [JsonConverter(typeof(FlexibleIdConverter))]
        public string? Id { get; init; }
    }

    public required string Id { get; init; }
    public string? Name { get; init; }
    public string? Type { get; init; }
    public string? Overview { get; init; }
    public int? ProductionYear { get; init; }
    public string? SeriesId { get; init; }
    public string? SeriesName { get; init; }
    public int? IndexNumber { get; init; }
    public int? ParentIndexNumber { get; init; }
    public long? RunTimeTicks { get; init; }
    public double? CommunityRating { get; init; }
    public string? OfficialRating { get; init; }
    public List<string>? Genres { get; init; }
    public Dictionary<string, string>? ImageTags { get; init; }
    public List<string>? BackdropImageTags { get; init; }
    public string? ParentBackdropItemId { get; init; }
    public List<string>? ParentBackdropImageTags { get; init; }
    public Dictionary<string, string?>? ProviderIds { get; init; }
    public UserDataDto? UserData { get; init; }
    public List<ChapterDto>? Chapters { get; init; }
    public string? ParentLogoItemId { get; init; }
    public string? ParentLogoImageTag { get; init; }
    public string? SeasonId { get; init; }
    public DateTimeOffset? PremiereDate { get; init; }
    public int? ChildCount { get; init; }
    public DateTimeOffset? DateCreated { get; init; }
    public string? Path { get; init; }
    public List<string>? Taglines { get; init; }
    public List<PersonDto>? People { get; init; }
    public List<NameIdDto>? Studios { get; init; }
    /// <summary>带 id 的类型（Fields 含 Genres 时返回），详情页类型胶囊据此跳转类型条目列表。</summary>
    public List<NameIdDto>? GenreItems { get; init; }
    public List<MediaSourceInfo>? MediaSources { get; init; }
    public string? Status { get; init; }
    public DateTimeOffset? EndDate { get; init; }
    public List<RemoteTrailerDto>? RemoteTrailers { get; init; }
    public string? CollectionType { get; init; }
    public List<string>? ProductionLocations { get; init; }
    public int? MediaSourceCount { get; init; }
    public List<string>? Tags { get; init; }
    public string? Video3DFormat { get; init; }
    public int? PartCount { get; init; }
    public int? LocalTrailerCount { get; init; }
}

/// <summary>Jellyfin 10.10+ <c>/MediaSegments/{itemId}</c>。</summary>
internal sealed record MediaSegmentDto
{
    public required string Type { get; init; }
    public required long StartTicks { get; init; }
    public required long EndTicks { get; init; }
}

/// <summary><c>/Sessions/Playing*</c> 的请求体。</summary>
internal sealed record PlaybackReportBody
{
    public required string ItemId { get; init; }
    public required string MediaSourceId { get; init; }
    public string? PlaySessionId { get; init; }
    public required long PositionTicks { get; init; }
    public required bool IsPaused { get; init; }
    public required string PlayMethod { get; init; }
    public int? AudioStreamIndex { get; init; }
    public int? SubtitleStreamIndex { get; init; }
    /// <summary>进度事件名：<c>timeupdate</c> / <c>pause</c> / <c>unpause</c>；Start / Stopped 时为 null。</summary>
    public string? EventName { get; init; }
    public bool CanSeek => true;
    public bool IsMuted => false;
}
