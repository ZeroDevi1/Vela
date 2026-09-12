using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class TmdbCatalogClient
{
    /// <summary>按 IMDb 精确查找同类型作品；人物、单集和异类型结果不进入候选，无结果或多个候选返回 null。</summary>
    public async Task<CatalogTitle?> FindByImdbAsync(CatalogMediaType type, string imdbId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imdbId);
        _ = new CatalogIdentity(type, 1, imdbId);
        using var json = await GetAsync("find/" + imdbId, new() { ["external_source"] = "imdb_id" }, token);
        var rows = ReadTitles(json.RootElement.GetProperty(type == CatalogMediaType.Movie ? "movie_results" : "tv_results"), type);
        if (rows.Count != 1) return null;
        var detail = await GetDetailAsync(type, rows[0].TmdbId, token);
        if (detail.ImdbId is { Length: > 0 } actual && actual != imdbId) throw new InvalidDataException("TMDB 返回的 IMDb 身份不一致。");
        return detail;
    }
}
