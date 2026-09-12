using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class TraktClient
{
    /// <summary>只读本人活动，每页 50 条；优先使用来源分页头，缺头则按原始页长判断可能的下一页。正在观看仅支持第一页及 204 空态。</summary>
    public async Task<TraktActivityPage> GetActivityAsync(TraktTokens tokens, TraktActivityKind kind, int page, CancellationToken token)
    {
        if (!Enum.IsDefined(kind) || page is < 1 or > 10000 || kind == TraktActivityKind.Watching && page != 1) throw new ArgumentException("Trakt 活动分页无效。");
        var path = kind switch { TraktActivityKind.History => "sync/history", TraktActivityKind.Playback => "sync/playback", _ => "users/me/watching" };
        using var response = await SendAsync("https://api.trakt.tv/" + path + (kind == TraktActivityKind.Watching ? "" : $"?page={page}&limit=50"), null, tokens.AccessToken, token);
        EnsureSuccess(response);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent && kind == TraktActivityKind.Watching) return new(kind, 1, [], false, 1);
        using var json = await ReadAsync(response, token);
        var raw = kind == TraktActivityKind.Watching ? new[] { json.RootElement } : json.RootElement.EnumerateArray().ToArray();
        var entries = raw.Select((row, index) => ReadActivity(row, kind, page, index)).ToArray();
        var returnedPage = Header(response, "X-Pagination-Page"); var total = Header(response, "X-Pagination-Page-Count");
        var limit = Header(response, "X-Pagination-Limit") ?? 50;
        if (returnedPage is { } actual && actual != page || limit <= 0 || total < 0) throw new InvalidDataException("Trakt 分页头不一致。");
        if (total is { } pages && (raw.Length == 0 && page < pages || raw.Length > 0 && page > pages)) throw new InvalidDataException("Trakt 分页内容与总页数不一致。");
        return new(kind, page, entries, kind != TraktActivityKind.Watching && page < 10000 && (total is { } count ? page < count : raw.Length >= limit), total);
    }
    /// <summary>只按明确的 TMDB 类型/编号匹配唯一 Trakt 作品再读取社区评分；无票数或零票不合成评分。</summary>
    public async Task<TraktCommunityRating?> GetCommunityRatingAsync(CatalogIdentity identity, CancellationToken token)
    {
        var type = identity.MediaType == CatalogMediaType.Movie ? "movie" : "show";
        using var response = await SendAsync($"https://api.trakt.tv/search/tmdb/{identity.TmdbId}?type={type}&page=1&limit=100", null, null, token);
        EnsureSuccess(response); using var json = await ReadAsync(response, token);
        if (Header(response, "X-Pagination-Page-Count") is > 1) return null;
        var ids = json.RootElement.EnumerateArray().Where(row => String(row, "type") == type && row.TryGetProperty(type, out var value)
                && value.TryGetProperty("ids", out var keys) && Integer(keys, "tmdb") == identity.TmdbId)
            .Select(row => Integer(row.GetProperty(type).GetProperty("ids"), "trakt")).Where(id => id is > 0).Distinct().ToArray();
        if (ids.Length != 1) return null;
        using var ratings = await SendAsync($"https://api.trakt.tv/{type}s/{ids[0]}/ratings", null, null, token);
        EnsureSuccess(ratings); using var details = await ReadAsync(ratings, token);
        var votes = Integer(details.RootElement, "votes"); var rating = Number(details.RootElement, "rating");
        if (votes < 0 || rating is < 0 or > 10) throw new InvalidDataException("Trakt 社区评分格式无效。");
        return new(votes is > 0 ? rating : null, votes);
    }
    private static TraktActivityEntry ReadActivity(JsonElement row, TraktActivityKind kind, int page, int index)
    {
        if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Trakt 活动记录无效。");
        var movie = row.TryGetProperty("movie", out var media) && media.ValueKind == JsonValueKind.Object;
        if (!movie) row.TryGetProperty("show", out media);
        row.TryGetProperty("episode", out var episode);
        var title = String(media, "title"); if (title.Length == 0) title = String(episode, "title");
        if (title.Length == 0) title = "未命名 Trakt 记录";
        CatalogIdentity? identity = null;
        if (media.ValueKind == JsonValueKind.Object && media.TryGetProperty("ids", out var ids) && Integer(ids, "tmdb") is > 0 and { } tmdb)
            identity = new(movie ? CatalogMediaType.Movie : CatalogMediaType.Tv, tmdb);
        var progress = Number(row, "progress"); if (progress is < 0 or > 100) throw new InvalidDataException("Trakt 进度超出范围。");
        var rawTime = String(row, kind switch { TraktActivityKind.History => "watched_at", TraktActivityKind.Playback => "paused_at", _ => "started_at" });
        DateTimeOffset? time = null;
        if ((rawTime.EndsWith('Z') || rawTime.Length >= 6 && rawTime[^3] == ':' && rawTime[^6] is '+' or '-')
            && DateTimeOffset.TryParse(rawTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) time = parsed;
        var key = row.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetRawText() : $"{page}:{index}";
        var season = Integer(episode, "season"); var number = Integer(episode, "number");
        return new($"{kind}:{key}:{index}", title, kind, identity, season is >= 0 ? season : null, number is >= 0 ? number : null, String(episode, "title"), time, progress);
    }
    private static string String(JsonElement root, string property) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static int? Integer(JsonElement root, string property) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    private static double? Number(JsonElement root, string property)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number)) throw new InvalidDataException("Trakt 数值格式无效。");
        return number;
    }
    private static int? Header(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var values)
        ? int.TryParse(values.Single(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw new InvalidDataException("Trakt 分页头无效。") : null;
}
