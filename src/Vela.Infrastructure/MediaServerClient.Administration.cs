using System.Globalization;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取完整系统信息端点中的展示字段；401/403 等错误原样传播，不回退公开信息冒充管理访问。</summary>
    public async Task<ServerSystemInfo> GetSystemInfoAsync(CancellationToken token)
    {
        RequireAdministrationSession();
        using var json = await SendAsync(HttpMethod.Get, "System/Info", null, token);
        var root = json.RootElement;
        var operatingSystem = Text(root, "OperatingSystemDisplayName");
        return new(Required(root, "Id"), Text(root, "ServerName"), Text(root, "Version"), operatingSystem.Length > 0 ? operatingSystem : Text(root, "OperatingSystem"), Boolean(root, "HasUpdateAvailable"));
    }
    /// <summary>读取当前令牌有权看到的会话，沿用源客户端 960 秒活动窗口；无过滤/远控写入，不推断可见范围等于全部用户。</summary>
    public async Task<IReadOnlyList<ServerSessionInfo>> GetActiveSessionsAsync(CancellationToken token)
    {
        RequireAdministrationSession();
        using var json = await SendAsync(HttpMethod.Get, $"Sessions?ActiveWithinSeconds=960&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}", null, token);
        return json.RootElement.EnumerateArray().Select(row =>
        {
            row.TryGetProperty("NowPlayingItem", out var media); row.TryGetProperty("PlayState", out var state);
            if (media.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)
                || state.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)) throw new InvalidDataException("会话播放状态格式无效。");
            var playing = media.ValueKind == JsonValueKind.Object;
            var details = playing ? string.Join(" · ", new[] { Text(media, "Container"),
                Integer(media, "Bitrate") is > 0 and { } bitrate ? $"{bitrate / 1_000_000d:0.##} Mbps" : "" }
                .Concat(Elements(media, "MediaStreams").Select(stream => string.Join(" ", new[] { Text(stream, "Type"), Text(stream, "Codec"), Text(stream, "DisplayTitle") }.Where(x => x.Length > 0)))).Where(x => x.Length > 0)) : "";
            return new ServerSessionInfo(Text(row, "Id"), Text(row, "UserName"), Text(row, "Client"), Text(row, "DeviceName"), Text(row, "ApplicationVersion"),
                Text(row, "RemoteEndPoint"), playing ? Text(media, "Name") : null, Text(media, "SeriesName"), AdminTicks(media, "RunTimeTicks"),
                AdminTicks(state, "PositionTicks"), Boolean(state, "IsPaused"), Text(state, "PlayMethod"), details);
        }).ToArray();
    }
    /// <summary>读取服务端活动日志，每页 50 条，保持来源顺序；未知总数按原页长判断是否可能有下一页。</summary>
    public async Task<ServerActivityPage> GetActivityLogAsync(int start, CancellationToken token)
    {
        RequireAdministrationSession();
        if (start < 0 || start > int.MaxValue - 50) throw new ArgumentOutOfRangeException(nameof(start));
        using var json = await SendAsync(HttpMethod.Get, $"System/ActivityLog/Entries?StartIndex={start.ToString(CultureInfo.InvariantCulture)}&Limit=50&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}", null, token);
        var root = json.RootElement; var rows = root.GetProperty("Items").EnumerateArray().ToArray(); var total = Integer(root, "TotalRecordCount");
        if (rows.Length > 50 || total < 0 || total is { } known &&
            (rows.Length > 0 && start + rows.Length > known || rows.Length < 50 && start + rows.Length < known)) throw new InvalidDataException("活动日志分页不一致。");
        var items = rows.Select(row => new ServerActivityEntry(Number(row, "Id"), Text(row, "Name"), AdminDate(Text(row, "Date")), Text(row, "ShortOverview"))).ToArray();
        return new(start, items, total, start <= int.MaxValue - 100 && (total is { } count ? start + rows.Length < count : rows.Length == 50));
    }
    private void RequireAdministrationSession()
    { if (_token is null) throw new InvalidOperationException("服务器管理读取需要认证。"); }
    private static long? AdminTicks(JsonElement root, string name)
    {
        var ticks = Number(root, name);
        return ticks < 0 ? throw new InvalidDataException("会话时钟无效。") : ticks;
    }
    private static DateTimeOffset? AdminDate(string raw)
    {
        if (raw.EndsWith('Z') || raw.Length >= 6 && raw[^3] == ':' && raw[^6] is '+' or '-')
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) return value;
        return null;
    }
}
