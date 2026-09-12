using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    private async Task<JsonObject> ReadLibraryConfigurationAsync(string userId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (_token is null) throw new InvalidOperationException("媒体库配置需要认证。");
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}", null, token);
        if (Required(json.RootElement, "Id") != userId ||
            !json.RootElement.TryGetProperty("Configuration", out var configuration) || configuration.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("用户身份或媒体库配置无效。");
        return JsonNode.Parse(configuration.GetRawText())!.AsObject();
    }

    private static string[] LibraryIds(JsonObject configuration, string key)
    {
        if (configuration[key] is null) return [];
        if (configuration[key] is not JsonArray values) throw new InvalidDataException("媒体库配置格式无效。");
        return values.Select(value => value is JsonValue text && text.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id)
            ? id : throw new InvalidDataException("媒体库配置包含无效标识。")).ToArray();
    }

    private static MediaItem[] OrderLibraries(IEnumerable<MediaItem> libraries, JsonObject configuration)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = LibraryIds(configuration, "OrderedViews");
        for (var index = 0; index < ids.Length; index++) order[ids[index]] = index;
        // LINQ 稳定排序保留未配置条目的服务端顺序，与 Android 一致。
        return libraries.OrderBy(item => order.GetValueOrDefault(item.Id, int.MaxValue)).ToArray();
    }

    /// <summary>读取包含隐藏项的可管理媒体库，沿用服务端 OrderedViews；不修改配置，不将失败视为空结果。</summary>
    public async Task<IReadOnlyList<LibraryVisibility>> GetManageableLibrariesAsync(string userId, CancellationToken token)
    {
        var configuration = await ReadLibraryConfigurationAsync(userId, token);
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Views?IncludeHidden=true", null, token);
        var page = ReadPage(json.RootElement);
        var allowed = json.RootElement.GetProperty("Items").EnumerateArray()
            .Where(item => Text(item, "CollectionType").ToLowerInvariant() is not ("boxsets" or "playlists" or "folders") &&
                Text(item, "Type") is "CollectionFolder" or "Folder")
            .Select(item => Required(item, "Id")).ToHashSet(StringComparer.Ordinal);
        var hidden = LibraryIds(configuration, "MyMediaExcludes").ToHashSet(StringComparer.Ordinal);
        return OrderLibraries(page.Items.Where(item => allowed.Contains(item.Id) && !string.IsNullOrWhiteSpace(item.Name)), configuration)
            .Select(item => new LibraryVisibility(item, hidden.Contains(item.Id))).ToArray();
    }

    /// <summary>重新读取完整配置，仅修改指定库的 MyMediaExcludes，再读回确认；保留未知字段与排序，不自动重试写入。</summary>
    /// <remarks>调用方应串行保存。服务端整体配置接口没有条件更新，无法避免其他客户端同时修改；取消或网络失败后需重新读取状态。</remarks>
    public async Task SetLibraryHiddenAsync(string userId, string libraryId, bool hidden, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        var configuration = await ReadLibraryConfigurationAsync(userId, token);
        var ids = LibraryIds(configuration, "MyMediaExcludes").ToList();
        if (ids.Contains(libraryId, StringComparer.Ordinal) == hidden) return;
        if (hidden) ids.Add(libraryId); else ids.RemoveAll(id => id == libraryId);
        configuration["MyMediaExcludes"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var path = Kind == ServerKind.Jellyfin ? $"Users/Configuration?userId={Segment(userId)}" : $"Users/{Segment(userId)}/Configuration";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(configuration) };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"保存媒体库显隐失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        var confirmed = await ReadLibraryConfigurationAsync(userId, token);
        if (LibraryIds(confirmed, "MyMediaExcludes").Contains(libraryId, StringComparer.Ordinal) != hidden)
            throw new InvalidDataException("服务器尚未确认媒体库显隐，请重新读取后操作。");
    }
}
