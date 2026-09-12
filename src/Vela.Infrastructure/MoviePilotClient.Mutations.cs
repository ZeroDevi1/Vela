using System.Net.Http.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MoviePilotClient
{
    internal async Task AddSubscriptionAsync(CatalogTitle title, int? season, CancellationToken token)
    {
        var body = new Dictionary<string, object?> { ["name"] = title.Name, ["tmdbid"] = title.TmdbId,
            ["type"] = title.MediaType == CatalogMediaType.Movie ? "电影" : "电视剧", ["year"] = title.Date.Length >= 4 ? title.Date[..4] : "" };
        if (season is not null) body["season"] = season.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "subscribe/") { Content = JsonContent.Create(body) };
        await MutateAsync(request, token);
    }
    internal async Task RemoveSubscriptionAsync(int id, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"subscribe/{id}");
        await MutateAsync(request, token);
    }
    private async Task MutateAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!_authenticated) throw new InvalidOperationException("尚未登录 MoviePilot。");
        using var response = await SendAsync(request, token);
        EnsureSuccess(response);
        using var json = await ReadAsync(response, token);
        if (!json.RootElement.TryGetProperty("success", out var success) || success.ValueKind != System.Text.Json.JsonValueKind.True)
            throw new InvalidDataException("MoviePilot 未确认订阅操作成功。");
    }
}
