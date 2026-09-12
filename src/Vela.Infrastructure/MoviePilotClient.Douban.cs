using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MoviePilotClient
{
    /// <summary>通过 MoviePilot 查询豆瓣，每页最多 30 条；无总数，满页仅表示可继续尝试。格式或身份无效整页失败。</summary>
    public async Task<IReadOnlyList<DoubanTitle>> SearchDoubanAsync(string query, int page, CancellationToken token)
    {
        if (!_authenticated) throw new InvalidOperationException("尚未登录 MoviePilot。");
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (query.Length > 200 || page is < 1 or > 500) throw new ArgumentException("豆瓣搜索条件无效。");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"media/search?title={Uri.EscapeDataString(query.Trim())}&source=douban&count=30&page={page}");
        using var response = await SendAsync(request, token); EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("豆瓣搜索格式不兼容。");
        return json.RootElement.EnumerateArray().Select(ReadDouban).ToArray();
    }
    /// <summary>仅按豆瓣数字身份补充资料；返回身份必须与请求一致，不从空响应合成成功结果。</summary>
    public async Task<DoubanTitle> GetDoubanAsync(string id, CancellationToken token)
    {
        if (!_authenticated) throw new InvalidOperationException("尚未登录 MoviePilot。");
        ValidateDoubanId(id);
        using var request = new HttpRequestMessage(HttpMethod.Get, "douban/" + id);
        using var response = await SendAsync(request, token); EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        var title = ReadDouban(json.RootElement);
        if (title.Id != id) throw new InvalidDataException("豆瓣详情身份与请求不一致。");
        return title;
    }
    private static void ValidateDoubanId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 20 || id[0] == '0' || id.Any(c => !char.IsAsciiDigit(c))) throw new ArgumentException("豆瓣编号无效。");
    }
    private static DoubanTitle ReadDouban(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("豆瓣资料格式无效。");
        var id = Text(row, "douban_id"); ValidateDoubanId(id);
        var title = Text(row, "title"); if (string.IsNullOrWhiteSpace(title)) throw new InvalidDataException("豆瓣作品名缺失。");
        CatalogMediaType? type = Text(row, "type") switch { "电影" or "movie" => CatalogMediaType.Movie, "电视剧" or "tv" => CatalogMediaType.Tv, _ => null };
        var tmdb = Number(row, "tmdb_id");
        var imdb = Text(row, "imdb_id");
        if (imdb.Length is < 9 or > 14 || !imdb.StartsWith("tt", StringComparison.Ordinal) || imdb.AsSpan(2).ContainsAnyExceptInRange('0', '9')) imdb = "";
        var rawRating = Text(row, "vote_average");
        double? rating = double.TryParse(rawRating, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) && number is > 0 and <= 10 ? number : null;
        var date = Text(row, "release_date"); if (date.Length == 0) date = Text(row, "year");
        return new(id, title, Text(row, "overview"), date, type, tmdb is > 0 ? tmdb : null, imdb.Length > 0 ? imdb : null, rating);
    }
}
