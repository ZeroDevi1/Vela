using System.Globalization;

namespace Vela.Domain;

/// <summary>目录与片库的精确关联身份；电影和剧集的 TMDB 编号空间彼此独立，标题不参与匹配。</summary>
public sealed record CatalogIdentity
{
    public CatalogMediaType MediaType { get; }
    public int TmdbId { get; }
    public string? ImdbId { get; }
    public string ItemType => MediaType == CatalogMediaType.Movie ? "Movie" : "Series";
    public string ProviderQuery => "Tmdb." + TmdbId.ToString(CultureInfo.InvariantCulture) + (ImdbId is null ? "" : ",Imdb." + ImdbId);

    public CatalogIdentity(CatalogMediaType mediaType, int tmdbId, string? imdbId = null)
    {
        if (!Enum.IsDefined(mediaType) || tmdbId <= 0) throw new ArgumentException("目录身份无效。");
        if (imdbId is not null && (imdbId.Length is < 9 or > 14 || !imdbId.StartsWith("tt", StringComparison.Ordinal)
            || imdbId.AsSpan(2).ContainsAnyExceptInRange('0', '9'))) throw new ArgumentException("IMDb 身份无效。");
        MediaType = mediaType; TmdbId = tmdbId; ImdbId = imdbId;
    }

    /// <summary>沿用 Android 的类型加 TMDB 或 IMDb 精确匹配；缺少条目身份、类型或 provider ID 均不匹配。</summary>
    public bool Matches(MediaItem item) => !string.IsNullOrWhiteSpace(item.Id) && item.Type == ItemType
        && item.Metadata.ProviderIds.Any(pair =>
            (pair.Key.Equals("Tmdb", StringComparison.OrdinalIgnoreCase) && pair.Value == TmdbId.ToString(CultureInfo.InvariantCulture))
            || (ImdbId is not null && pair.Key.Equals("Imdb", StringComparison.OrdinalIgnoreCase) && pair.Value == ImdbId));
}
