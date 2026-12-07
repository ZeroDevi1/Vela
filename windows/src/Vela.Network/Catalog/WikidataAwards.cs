using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Vela.Core;

namespace Vela.Network;

/// <summary>奖项及其类别（Wikidata QID）。</summary>
public sealed record AwardDefinition(string Id, string Label, IReadOnlyList<AwardDefinition.Category> Categories)
{
    public sealed record Category(string Qid, string Label);
}

public static class AwardsCatalog
{
    private static AwardDefinition Award(string id, string label, params (string Qid, string Label)[] categories) =>
        new(id, label, [.. categories.Select(category => new AwardDefinition.Category(category.Qid, category.Label))]);

    /// <summary>与 macOS / Android 版相同的 11 个奖项。</summary>
    public static IReadOnlyList<AwardDefinition> Awards { get; } =
    [
        Award("oscars", "奥斯卡金像奖",
            ("Q102427", "最佳影片"), ("Q103360", "最佳导演"), ("Q103916", "最佳男主角"), ("Q103618", "最佳女主角"),
            ("Q106291", "最佳男配角"), ("Q106301", "最佳女配角"), ("Q107258", "最佳改编剧本"), ("Q41417", "最佳原创剧本"),
            ("Q281939", "最佳剪辑"), ("Q131520", "最佳摄影"), ("Q277751", "最佳美术设计"), ("Q277536", "最佳服装设计"),
            ("Q488651", "最佳原创配乐"), ("Q112243", "最佳原创歌曲"), ("Q830079", "最佳音效"), ("Q393686", "最佳视觉效果"),
            ("Q487136", "最佳化妆与发型设计"), ("Q105304", "最佳国际影片"), ("Q106800", "最佳动画长片"), ("Q111332", "最佳纪录长片")),
        Award("bafta", "英国电影学院奖",
            ("Q139184", "最佳影片"), ("Q2663714", "最佳英国影片"), ("Q787131", "最佳导演"), ("Q400007", "最佳男主角"),
            ("Q687123", "最佳女主角"), ("Q548389", "最佳男配角"), ("Q787123", "最佳女配角"), ("Q41375", "最佳原创剧本"),
            ("Q739694", "最佳改编剧本"), ("Q778870", "最佳摄影"), ("Q787145", "最佳剪辑"), ("Q787098", "最佳原创音乐"),
            ("Q739633", "最佳音效"), ("Q787127", "最佳特殊视觉效果"), ("Q2925687", "最佳非英语片")),
        Award("berlin", "柏林国际电影节",
            ("Q154590", "金熊奖"), ("Q664212", "银熊奖 · 评审团大奖"), ("Q321207", "银熊奖 · 评审团奖"),
            ("Q706031", "银熊奖 · 最佳导演"), ("Q819973", "银熊奖 · 最佳男演员"), ("Q182836", "泰迪熊奖"),
            ("Q28799939", "最佳纪录片")),
        Award("cannes", "戛纳国际电影节",
            ("Q179808", "金棕榈奖"), ("Q844804", "评审团大奖"), ("Q510175", "最佳导演"), ("Q840286", "最佳女演员"),
            ("Q586140", "最佳男演员")),
        Award("emmys", "黄金时段艾美奖",
            ("Q20714679", "杰出限定剧"), ("Q989453", "限定剧 / 电视电影最佳男主角"), ("Q989447", "限定剧 / 电视电影最佳女主角"),
            ("Q945887", "限定剧 / 电视电影最佳男配角"), ("Q989449", "限定剧 / 电视电影最佳女配角"),
            ("Q3403229", "限定剧 / 电视电影最佳导演"), ("Q2604800", "剧情类最佳客串男演员"), ("Q17009259", "限定剧 / 电视电影最佳配乐")),
        Award("golden_globes", "金球奖",
            ("Q1011509", "剧情类最佳影片"), ("Q670282", "音乐 / 喜剧类最佳影片"), ("Q593098", "剧情类最佳男主角"),
            ("Q463085", "剧情类最佳女主角"), ("Q181883", "音乐 / 喜剧类最佳男主角"), ("Q822907", "电影类最佳女配角"),
            ("Q586356", "最佳导演"), ("Q849124", "最佳编剧"), ("Q1422140", "最佳原创配乐"), ("Q387380", "最佳非英语片"),
            ("Q1255198", "剧情类最佳剧集"), ("Q1257501", "剧情类剧集最佳女主角")),
        Award("independent_spirit", "独立精神奖",
            ("Q2295041", "最佳导演"), ("Q2544851", "最佳女主角"), ("Q2544859", "最佳男主角"), ("Q2294705", "最佳女配角"),
            ("Q2294693", "最佳男配角"), ("Q1170507", "最佳编剧"), ("Q1171956", "最佳处女作剧本"), ("Q1170500", "最佳处女作"),
            ("Q1170493", "最佳摄影"), ("Q2295011", "最佳国际影片"), ("Q3910543", "约翰·卡萨维茨奖")),
        Award("saturn", "土星奖",
            ("Q1131772", "最佳科幻电影"), ("Q956597", "最佳奇幻电影"), ("Q115705", "最佳恐怖电影"), ("Q115737", "最佳动作 / 冒险电影"),
            ("Q16294258", "最佳惊悚电影"), ("Q1231643", "最佳动画电影"), ("Q1267697", "最佳国际电影"), ("Q1265702", "最佳导演"),
            ("Q1259362", "最佳男主角"), ("Q1413741", "最佳女主角"), ("Q1258647", "最佳男配角"), ("Q1257399", "最佳女配角"),
            ("Q981030", "最佳编剧"), ("Q2226481", "最佳美术设计"), ("Q7426776", "最佳剪辑"), ("Q971008", "最佳服装"),
            ("Q2116650", "最佳化妆"), ("Q8555", "最佳特效"), ("Q1757366", "最佳音乐")),
        Award("sundance", "圣丹斯电影节",
            ("Q3774974", "美国剧情片评审团大奖"), ("Q2366088", "纪录片评审团大奖"), ("Q969394", "世界电影评审团大奖"),
            ("Q1419872", "美国剧情片观众奖"), ("Q2366084", "美国最佳导演")),
        Award("toronto", "多伦多国际电影节",
            ("Q39087364", "观众选择奖"), ("Q16034468", "最佳加拿大电影")),
        Award("venice", "威尼斯国际电影节",
            ("Q209459", "金狮奖"), ("Q944480", "评审团大奖"), ("Q2089923", "沃尔皮杯 · 最佳男演员"),
            ("Q2089918", "沃尔皮杯 · 最佳女演员"), ("Q2504862", "酷儿金狮奖"))
    ];
}

/// <summary>获奖 / 提名作品的引用：Wikidata 中带 TMDB id 的电影或剧集。</summary>
public sealed record AwardTitleRef(int TmdbId, CatalogMediaType MediaType, int? Year);

public enum AwardMode { Winners, Nominees }

/// <summary>
/// Wikidata SPARQL 查询：作品本身获奖，或人物因该作品获奖（<c>pq:P1686</c> 指向作品）；
/// 只保留有 TMDB 电影（P4947）/ 剧集（P4983）id 的作品，按年份倒序。
/// 线程安全；结果在进程内缓存：Wikidata 公共查询服务有频率限制，奖项数据也很少变化。
/// </summary>
public sealed class WikidataAwardsClient(HttpApiClient? http = null)
{
    private static readonly Uri BaseUrl = new("https://query.wikidata.org");

    private readonly HttpApiClient _http = http ?? new HttpApiClient();
    private readonly ConcurrentDictionary<(string Qid, AwardMode Mode), IReadOnlyList<AwardTitleRef>> _cache = new();

    /// <summary>一次查询多个类别，返回每个类别的作品（最多 <paramref name="limit"/> 部）。</summary>
    /// <exception cref="ApiException">查询失败或响应无法解析。</exception>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<AwardTitleRef>>> TitlesAsync(
        IReadOnlyList<string> categories, AwardMode mode, int limit = 300, CancellationToken cancellationToken = default)
    {
        var uncached = categories.Where(qid => !_cache.ContainsKey((qid, mode))).ToList();
        if (uncached.Count > 0)
        {
            var fetched = await QueryAsync(uncached, mode, cancellationToken).ConfigureAwait(false);
            foreach (var qid in uncached)
            {
                _cache[(qid, mode)] = fetched.TryGetValue(qid, out var titles) ? [.. titles.Take(limit)] : [];
            }
        }
        return categories.Distinct().ToDictionary(qid => qid, qid => _cache.GetValueOrDefault((qid, mode)) ?? []);
    }

    private async Task<Dictionary<string, List<AwardTitleRef>>> QueryAsync(
        IReadOnlyList<string> categories, AwardMode mode, CancellationToken cancellationToken)
    {
        var property = mode == AwardMode.Nominees ? "P1411" : "P166";
        var values = string.Join(' ', categories.Select(qid => $"wd:{qid}"));
        var sparql = $$"""
            SELECT ?cat ?tmdb ?type (MAX(?yr) AS ?year) WHERE {
              VALUES ?cat { {{values}} }
              { ?work wdt:{{property}} ?cat . }
              UNION { ?person p:{{property}} ?st . ?st ps:{{property}} ?cat ; pq:P1686 ?work . }
              { ?work wdt:P4947 ?tmdb . BIND("movie" AS ?type) }
              UNION { ?work wdt:P4983 ?tmdb . BIND("tv" AS ?type) }
              OPTIONAL { ?work wdt:P577 ?d . BIND(YEAR(?d) AS ?yr) }
            }
            GROUP BY ?cat ?tmdb ?type
            ORDER BY DESC(?year)
            """;
        var headers = new Dictionary<string, string>
        {
            ["Accept"] = "application/sparql-results+json",
            // Wikidata 要求可识别的 User-Agent。
            ["User-Agent"] = "Vela/awards (Windows)"
        };
        var response = await _http.DataAsync(
            new ApiRequest("/sparql") { Query = [new("format", "json"), new("query", sparql)], Timeout = TimeSpan.FromSeconds(60) },
            BaseUrl, headers, cancellationToken).ConfigureAwait(false);
        return Parse(response.Data);
    }

    /// <summary>解析 SPARQL JSON 结果，按类别分组（保持服务器给出的年份倒序）。缺少类别、TMDB id 或类型的行丢弃。</summary>
    /// <exception cref="ApiException">正文不是 SPARQL 结果结构。</exception>
    internal static Dictionary<string, List<AwardTitleRef>> Parse(ReadOnlySpan<byte> data)
    {
        var grouped = new Dictionary<string, List<AwardTitleRef>>();
        try
        {
            using var document = JsonDocument.Parse(data.ToArray());
            foreach (var binding in document.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray())
            {
                static string? Value(JsonElement binding, string name) =>
                    binding.TryGetProperty(name, out var cell) && cell.TryGetProperty("value", out var value) ? value.GetString() : null;

                var category = Value(binding, "cat")?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                CatalogMediaType? type = Value(binding, "type") switch
                {
                    "movie" => CatalogMediaType.Movie,
                    "tv" => CatalogMediaType.Tv,
                    _ => null
                };
                if (string.IsNullOrEmpty(category) || type is not { } mediaType
                    || !int.TryParse(Value(binding, "tmdb"), NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId))
                {
                    continue;
                }
                int? year = int.TryParse(Value(binding, "year"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
                if (!grouped.TryGetValue(category, out var titles)) grouped[category] = titles = [];
                titles.Add(new AwardTitleRef(tmdbId, mediaType, year));
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw ApiException.Decoding(error.Message, error);
        }
        return grouped;
    }
}
