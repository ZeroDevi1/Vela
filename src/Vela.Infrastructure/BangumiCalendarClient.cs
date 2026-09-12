using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>固定 Bangumi 公共端点，无账号凭据、Cookie 或重定向；不根据标题推断 TMDB 关联。</summary>
public sealed class BangumiCalendarClient : IDisposable
{
    private readonly HttpClient _http;
    public BangumiCalendarClient(HttpMessageHandler? handler = null)
    {
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("VelaCalendar/1.0 (https://github.com/ZeroDevi1/Vela)");
    }
    public async Task<BangumiCalendarFeed> GetAsync(DateOnly today, CancellationToken token)
    {
        using var response = await _http.GetAsync("https://api.bgm.tv/calendar", HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        const int limit = 4 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("公开日历响应过大。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes = new MemoryStream(); var buffer = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (bytes.Length + count > limit) throw new InvalidDataException("公开日历响应过大。");
            bytes.Write(buffer, 0, count);
        }
        using var json = JsonDocument.Parse(bytes.ToArray());
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("公开日历格式无效。");
        var rows = new List<BangumiCalendarEntry>(); var skipped = 0;
        foreach (var day in json.RootElement.EnumerateArray())
        {
            if (day.ValueKind != JsonValueKind.Object || !day.TryGetProperty("weekday", out var weekday)
                || Number(weekday, "id") is not (>= 1 and <= 7) || !day.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            { skipped++; continue; }
            var date = today.AddDays((Number(weekday, "id")!.Value - ((int)today.DayOfWeek + 6) % 7 - 1 + 7) % 7);
            foreach (var item in items.EnumerateArray())
            {
                if (Number(item, "id") is not (> 0) || Text(item, "name_cn").Length == 0 && Text(item, "name").Length == 0) { skipped++; continue; }
                var original = Text(item, "name"); var title = Text(item, "name_cn");
                rows.Add(new(Number(item, "id")!.Value, title.Length > 0 ? title : original, original, date));
            }
        }
        token.ThrowIfCancellationRequested();
        return new(today, rows.DistinctBy(row => (row.SubjectId, row.Date)).OrderBy(row => row.Date).ThenBy(row => row.Title).ToArray(), skipped);
    }
    private static int? Number(JsonElement row, string name) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result) ? result : null;
    private static string Text(JsonElement row, string name) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
    public void Dispose() => _http.Dispose();
}
