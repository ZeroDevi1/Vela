using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MoviePilotClient
{
    /// <summary>按当前订阅快照读取过去七日至未来三十日的播出资料，最多三条订阅并行；失败和缺排期记录分别保留。</summary>
    /// <remarks>使用来源日历日，不推断时区。无 TMDB 身份/季号不发送请求；自定义剧集组原样编码传递。
    /// 电影与剧集空间分离，确定的同日同集在相同剧集组内合并订阅来源；未知集号不合并。取消整次传播。</remarks>
    public async Task<SubscriptionCalendarFeed> GetCalendarAsync(IReadOnlyList<SubscriptionRecord> records, DateOnly today, CancellationToken token)
    {
        if (!_authenticated) throw new InvalidOperationException("尚未登录 MoviePilot。");
        using var gate = new SemaphoreSlim(3);
        var results = await Task.WhenAll(records.Select(async record =>
        {
            await gate.WaitAsync(token);
            try { return await ReadCalendarRecordAsync(record, today, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                var reason = error switch
                {
                    HttpRequestException { StatusCode: { } code } => $"排期请求失败（HTTP {(int)code}）",
                    HttpRequestException => "排期服务无法连接", OperationCanceledException => "排期读取超时", _ => "排期资料格式无效"
                };
                return (Entries: Array.Empty<SubscriptionCalendarEntry>(), Issues: new[] { new SubscriptionCalendarIssue(record.Id, record.DisplayName, reason, true) });
            }
            finally { gate.Release(); }
        }));
        token.ThrowIfCancellationRequested();
        var entries = results.SelectMany(result => result.Entries).GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(group => group.First() with { SubscriptionIds = group.SelectMany(entry => entry.SubscriptionIds).Distinct().ToArray() }).OrderBy(entry => entry.Date).ToArray();
        return new(today, records.Count, entries, results.SelectMany(result => result.Issues).ToArray());
    }
    private async Task<(SubscriptionCalendarEntry[] Entries, SubscriptionCalendarIssue[] Issues)> ReadCalendarRecordAsync(SubscriptionRecord record, DateOnly today, CancellationToken token)
    {
        var identity = record.Catalog;
        if (identity is null || identity.MediaType == CatalogMediaType.Tv && record.Season is null)
            return ([], [new(record.Id, record.DisplayName, identity is null ? "缺少可用的 TMDB 类型或编号，订阅仍保留在列表中" : "季号未知，无法查询排期", false)]);
        var path = identity.MediaType == CatalogMediaType.Movie ? $"media/tmdb:{identity.TmdbId}?type_name={Uri.EscapeDataString("电影")}" : $"tmdb/{identity.TmdbId}/{record.Season}";
        if (identity.MediaType == CatalogMediaType.Tv && record.EpisodeGroup.Length > 0) path += "?episode_group=" + Uri.EscapeDataString(record.EpisodeGroup);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, token); EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        var movie = identity.MediaType == CatalogMediaType.Movie;
        if (movie)
        {
            var returnedId = Number(json.RootElement, "tmdb_id");
            if (returnedId is not null && returnedId != identity.TmdbId) throw new InvalidDataException("电影排期身份不一致。");
            var returnedType = Text(json.RootElement, "type");
            if (returnedType.Length > 0 && returnedType is not ("电影" or "movie")) throw new InvalidDataException("电影排期类型不一致。");
        }
        var episodes = movie ? new[] { json.RootElement } : json.RootElement.EnumerateArray().ToArray();
        var entries = new List<SubscriptionCalendarEntry>();
        var missingDates = 0;
        for (var index = 0; index < episodes.Length; index++)
        {
            var episode = episodes[index];
            if (!movie)
            {
                var showId = Number(episode, "show_id");
                var sourceSeason = Number(episode, "season_number");
                if (showId is not null && showId != identity.TmdbId || record.EpisodeGroup.Length == 0 && sourceSeason is not null && sourceSeason != record.Season)
                    throw new InvalidDataException("剧集排期身份不一致。");
            }
            var rawDate = Text(episode, movie ? "release_date" : "air_date");
            if (rawDate.Length < 10 || !DateOnly.TryParseExact(rawDate[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            { missingDates++; continue; }
            if (date < today.AddDays(-7) || date > today.AddDays(30)) continue;
            var episodeNumber = movie ? null : Number(episode, "episode_number");
            if (episodeNumber < 0) episodeNumber = null;
            // 未提供集号的条目仅能保留自己的来源位置，不能据日期/名称猜测为同一集。
            var numberKey = movie ? "movie" : episodeNumber?.ToString(CultureInfo.InvariantCulture) ?? $"unknown:{record.Id}:{index}";
            var key = $"{identity.MediaType}:{identity.TmdbId}:{(movie ? null : record.Season)}:{Uri.EscapeDataString(record.EpisodeGroup)}:{numberKey}:{date:yyyy-MM-dd}";
            entries.Add(new(key, record.DisplayName, date, identity, movie ? null : record.Season, episodeNumber, movie ? "" : Text(episode, "name"), record.EpisodeGroup, [record.Id]));
        }
        var issue = missingDates > 0 ? $"{missingDates} 条资料缺少有效播出日期，未排入日历" : episodes.Length == 0 ? "来源未提供排期资料" : null;
        return (entries.ToArray(), issue is null ? [] : [new(record.Id, record.DisplayName, issue, false)]);
    }
}
