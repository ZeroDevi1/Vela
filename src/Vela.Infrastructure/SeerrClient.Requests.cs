using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class SeerrClient
{
    /// <summary>验证当前会话用户后读取其电影/剧集额度；缺值未知，读取失败不转成不限额。</summary>
    public async Task<SeerrUserQuotas> GetQuotasAsync(CancellationToken token)
    {
        var user = await GetCurrentUserAsync(token);
        using var json = await ReadAsync($"user/{user.Id.ToString(CultureInfo.InvariantCulture)}/quota", token);
        SeerrQuota Parse(string key)
        {
            if (OptionalObject(json.RootElement, key) is not { } value) return new(null, null, null, null, null);
            var limit = Number(value, "limit"); var remaining = Number(value, "remaining");
            if (limit is > 0 && remaining > limit) throw new InvalidDataException("Seerr 额度数据不一致。");
            return new(limit, Number(value, "days"), remaining, Number(value, "used"), Boolean(value, "restricted"));
        }
        return new(Parse("movie"), Parse("tv"));
    }
    /// <summary>分页读取已验证用户自己的请求；20 条一页，保留请求身份和未知元数据，不读取或展示其他用户记录。</summary>
    public async Task<SeerrRequestPage> GetRequestsAsync(int start, CatalogMediaType? mediaType, CancellationToken token)
    {
        if (start < 0 || start % 20 != 0 || start > int.MaxValue - 20) throw new ArgumentOutOfRangeException(nameof(start));
        if (mediaType.HasValue && !Enum.IsDefined(mediaType.Value)) throw new ArgumentOutOfRangeException(nameof(mediaType));
        var user = await GetCurrentUserAsync(token);
        var type = mediaType switch { CatalogMediaType.Movie => "movie", CatalogMediaType.Tv => "tv", _ => "all" };
        using var json = await ReadAsync($"request?take=20&skip={start.ToString(CultureInfo.InvariantCulture)}&filter=all&requestedBy={user.Id.ToString(CultureInfo.InvariantCulture)}&mediaType={type}", token);
        var root = json.RootElement;
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() > 20)
            throw new InvalidDataException("Seerr 请求列表无效。");
        var pageInfo = OptionalObject(root, "pageInfo");
        var total = pageInfo is { } page ? Number(page, "results") : null;
        if (pageInfo is { } info && (Number(info, "pageSize") is { } size && size != 20 || Number(info, "page") is { } index && index != start / 20 + 1))
            throw new InvalidDataException("Seerr 请求分页不匹配。");
        if (total is { } count && (results.GetArrayLength() > Math.Max(0, count - start) || start + results.GetArrayLength() < count && results.GetArrayLength() != 20))
            throw new InvalidDataException("Seerr 请求数量不一致。");
        var records = new List<SeerrRequestRecord>(); var seen = new HashSet<long>();
        foreach (var entry in results.EnumerateArray())
        {
            if (!entry.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.Number || !idValue.TryGetInt64(out var id) || id <= 0 || !seen.Add(id))
                throw new InvalidDataException("Seerr 请求标识无效或重复。");
            var owner = OptionalObject(entry, "requestedBy");
            if (owner is null || Number(owner.Value, "id") != user.Id) throw new InvalidDataException("Seerr 请求不属于当前用户。");
            var media = OptionalObject(entry, "media");
            CatalogMediaType? ParseType(string text) => text switch { "movie" => CatalogMediaType.Movie, "tv" => CatalogMediaType.Tv, _ => null };
            var entryType = ParseType(Text(entry, "type")); var knownType = media is { } m ? ParseType(Text(m, "mediaType")) : null;
            if (entryType.HasValue && knownType.HasValue && entryType != knownType || mediaType.HasValue && (entryType ?? knownType) is { } returnedType && mediaType != returnedType)
                throw new InvalidDataException("Seerr 请求媒体类型不匹配。");
            var is4K = Boolean(entry, "is4k");
            var created = Text(entry, "createdAt");
            DateTimeOffset? date = Regex.IsMatch(created, @"(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
            var seasons = Array(entry, "seasons").Select(x => Number(x, "seasonNumber")).Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
            var tmdb = media is { } identity ? Number(identity, "tmdbId") : null;
            records.Add(new(id, user.Id, entryType ?? knownType, tmdb is > 0 ? tmdb : null, Number(entry, "status"),
                media is { } state && is4K.HasValue ? Number(state, is4K.Value ? "status4k" : "status") : null,
                is4K, date, seasons, Number(entry, "seasonCount")));
        }
        return new(records, start, total, total is { } known ? start + records.Count < known : records.Count == 20);
    }
    private static bool? Boolean(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new InvalidDataException("Seerr 布尔字段无效。");
    }
}
