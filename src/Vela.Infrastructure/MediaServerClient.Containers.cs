using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>在固定服务端账号创建歌单或合集，按原顺序提交 1–200 个条目，保留重复 ID。返回来源生成的目标 ID。</summary>
    /// <remarks>Jellyfin 歌单使用 JSON DTO，Emby 歌单和两种服务器的合集使用来源查询参数；不自动重试写入。
    /// 名称去除两侧空白、1–256 字符且无控制字符。取消、非 2xx 或坏响应不保证服务器未执行，调用方须回读。</remarks>
    public async Task<string> CreateContainerAsync(string userId, MediaContainerKind kind, string name, IReadOnlyList<string> itemIds, CancellationToken token)
    {
        ValidateContainerRequest(userId, kind, itemIds);
        ArgumentNullException.ThrowIfNull(name); name = name.Trim();
        if (name.Length is < 1 or > 256 || name.Any(char.IsControl)) throw new ArgumentException("名称须为 1–256 个字符，且不含控制字符。");
        var path = kind == MediaContainerKind.Playlist ? "Playlists" : "Collections";
        object? body = null;
        if (kind == MediaContainerKind.Playlist && Kind == ServerKind.Jellyfin)
            body = new { Name = name, Ids = itemIds.ToArray(), UserId = userId };
        else
        {
            var query = new Dictionary<string, string> { ["Name"] = name, ["Ids"] = string.Join(',', itemIds) };
            if (kind == MediaContainerKind.Playlist) query["UserId"] = userId;
            path += "?" + Query(query);
        }
        using var json = await SendAsync(HttpMethod.Post, path, body, token);
        var id = json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && json.RootElement.TryGetProperty("Id", out var value)
            && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
        if (!IsContainerItemId(id)) throw new InvalidDataException("服务器未返回有效的歌单或合集编号，创建结果需回读确认。");
        return id!;
    }

    /// <summary>向用户选定的同服歌单或合集追加 1–200 个条目，保留提交顺序与重复项；不替换原内容、不自动重试。</summary>
    /// <remarks>目标类型/可编辑权限由服务器校验。收到 2xx 只表示请求被接受，调用方应重新读取目标；取消和异常可能发生在写入之后。</remarks>
    public async Task AddItemsToContainerAsync(string userId, MediaContainerKind kind, string containerId, IReadOnlyList<string> itemIds, CancellationToken token)
    {
        ValidateContainerRequest(userId, kind, itemIds);
        if (!IsContainerItemId(containerId)) throw new ArgumentException("目标编号无效。");
        var query = new Dictionary<string, string> { ["Ids"] = string.Join(',', itemIds) };
        if (kind == MediaContainerKind.Playlist) query["UserId"] = userId;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{(kind == MediaContainerKind.Playlist ? "Playlists" : "Collections")}/{Segment(containerId)}/Items?{Query(query)}");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"添加条目失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
    }

    private void ValidateContainerRequest(string userId, MediaContainerKind kind, IReadOnlyList<string> itemIds)
    {
        if (_token is null) throw new InvalidOperationException("歌单和合集操作需要认证。");
        ArgumentNullException.ThrowIfNull(itemIds);
        if (!Enum.IsDefined(kind) || !IsContainerItemId(userId) || itemIds.Count is < 1 or > 200 || itemIds.Any(id => !IsContainerItemId(id)))
            throw new ArgumentException("歌单或合集请求无效。");
    }
    // Jellyfin UUID 和 Emby 数值 ID 均适用；拒绝分隔符，防止单个 ID 被来源解析成多个条目。
    private static bool IsContainerItemId(string? id) => id is { Length: > 0 and <= 128 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
