using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vela.Core;

namespace Vela.Network;

/// <summary>
/// 社区片头 / 片尾标记，两个来源：
/// TheIntroDB（<c>api.theintrodb.org</c>，按 TMDB 剧集 id + 季 + 集）：片头、回顾、片尾、预告；
/// IntroDB（<c>api.introdb.app</c>，按 IMDb 剧集 id + 季 + 集）：只有片头，TheIntroDB 没有片头时补充。
/// 只用于单集，且只补充服务器（媒体片段 / 章节）没有给出的类型。请求超时很短：拿不到时不影响播放。
/// 线程安全；结果（含「没有数据」）在进程内缓存 6 小时。
/// </summary>
public sealed class CommunitySegmentsClient(HttpApiClient? http = null)
{
    private static readonly Uri TheIntroDbBase = new("https://api.theintrodb.org");
    private static readonly Uri IntroDbBase = new("https://api.introdb.app");
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    private readonly HttpApiClient _http = http ?? new HttpApiClient();
    private readonly ConcurrentDictionary<string, (IReadOnlyList<PlaybackSegment> Segments, DateTimeOffset At)> _cache = new();

    /// <summary>查询某一集的社区标记，按起点升序。任何网络或解析失败都按「没有数据」处理，不抛出。</summary>
    /// <param name="tmdbId">剧集（不是单集）的 TMDB id；单集自己的 id 也可作为退路。</param>
    /// <param name="imdbId">剧集的 IMDb id。</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<IReadOnlyList<PlaybackSegment>> SegmentsAsync(
        string? tmdbId, string? imdbId, int season, int episode, CancellationToken cancellationToken = default)
    {
        var key = $"{tmdbId ?? "-"}|{imdbId ?? "-"}|{season}|{episode}";
        if (_cache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheLifetime) return cached.Segments;

        var result = new List<PlaybackSegment>();
        var seasonText = season.ToString(CultureInfo.InvariantCulture);
        var episodeText = episode.ToString(CultureInfo.InvariantCulture);
        if (tmdbId is not null)
        {
            var data = await FetchAsync(
                TheIntroDbBase, "/v2/media",
                [new("tmdb_id", tmdbId), new("season", seasonText), new("episode", episodeText)], cancellationToken).ConfigureAwait(false);
            if (data is not null && TryParse(() => ParseTheIntroDb(data), out var segments)) result.AddRange(segments!);
        }
        if (imdbId is not null && result.All(segment => segment.Kind != PlaybackSegmentKind.Intro))
        {
            var data = await FetchAsync(
                IntroDbBase, "/segments",
                [new("imdb_id", imdbId), new("season", seasonText), new("episode", episodeText), new("segment_type", "intro")],
                cancellationToken).ConfigureAwait(false);
            if (data is not null && TryParse(() => ParseIntroDb(data), out var intro) && intro is not null) result.Add(intro);
        }
        IReadOnlyList<PlaybackSegment> sorted = [.. result.OrderBy(segment => segment.Start)];
        _cache[key] = (sorted, DateTimeOffset.UtcNow);
        return sorted;
    }

    /// <returns>请求失败（网络、非 2xx）时为 null。</returns>
    private async Task<byte[]?> FetchAsync(Uri baseUrl, string path, IReadOnlyList<QueryItem> query, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.DataAsync(
                new ApiRequest(path) { Query = query, Timeout = RequestTimeout }, baseUrl, NoHeaders, cancellationToken).ConfigureAwait(false);
            return response.Data;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private static bool TryParse<T>(Func<T> parse, out T? value)
    {
        try
        {
            value = parse();
            return true;
        }
        catch (JsonException)
        {
            value = default;
            return false;
        }
    }

    private sealed record Window
    {
        [JsonPropertyName("start_ms")]
        public long? StartMs { get; init; }
        [JsonPropertyName("end_ms")]
        public long? EndMs { get; init; }

        /// <summary>开始缺省为 0；结束缺省表示到片尾（片尾标记常见）；结束不晚于开始的视为无效。</summary>
        public PlaybackSegment? Segment(PlaybackSegmentKind kind)
        {
            if (StartMs is null && EndMs is null) return null;
            var start = (StartMs ?? 0) / 1000.0;
            double? end = EndMs is { } value ? value / 1000.0 : null;
            return end <= start ? null : new PlaybackSegment(kind, start, end);
        }
    }

    private sealed record TheIntroDbResponse
    {
        [JsonPropertyName("intro")] public List<Window>? Intro { get; init; }
        [JsonPropertyName("recap")] public List<Window>? Recap { get; init; }
        [JsonPropertyName("credits")] public List<Window>? Credits { get; init; }
        [JsonPropertyName("preview")] public List<Window>? Preview { get; init; }
    }

    private sealed record IntroDbResponse
    {
        [JsonPropertyName("intro")] public Window? Intro { get; init; }
    }

    /// <exception cref="JsonException">正文不是预期结构。</exception>
    internal static IReadOnlyList<PlaybackSegment> ParseTheIntroDb(ReadOnlySpan<byte> data)
    {
        var response = JsonSerializer.Deserialize<TheIntroDbResponse>(data) ?? new TheIntroDbResponse();
        PlaybackSegment?[] segments =
        [
            response.Intro?.FirstOrDefault()?.Segment(PlaybackSegmentKind.Intro),
            response.Recap?.FirstOrDefault()?.Segment(PlaybackSegmentKind.Recap),
            response.Credits?.FirstOrDefault()?.Segment(PlaybackSegmentKind.Outro),
            response.Preview?.FirstOrDefault()?.Segment(PlaybackSegmentKind.Preview)
        ];
        return [.. segments.OfType<PlaybackSegment>()];
    }

    /// <summary>IntroDB 的片头必须同时有开始与结束，否则为 null。</summary>
    /// <exception cref="JsonException">正文不是预期结构。</exception>
    internal static PlaybackSegment? ParseIntroDb(ReadOnlySpan<byte> data)
    {
        var window = JsonSerializer.Deserialize<IntroDbResponse>(data)?.Intro;
        return window is { StartMs: not null, EndMs: not null } ? window.Segment(PlaybackSegmentKind.Intro) : null;
    }
}
