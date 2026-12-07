using System.Text.Json.Serialization;

namespace Vela.Core;

/// <summary>媒体服务器类型。Jellyfin 由 Emby 分叉而来，接口大体一致，差异集中在认证头与 token 参数名。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MediaServerKind>))]
public enum MediaServerKind
{
    [JsonStringEnumMemberName("jellyfin")] Jellyfin,
    [JsonStringEnumMemberName("emby")] Emby
}

public static class MediaServerKindExtensions
{
    public static string DisplayName(this MediaServerKind kind) => kind switch
    {
        MediaServerKind.Jellyfin => "Jellyfin",
        MediaServerKind.Emby => "Emby",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

/// <summary>同一台服务器的一个可达地址（局域网 / 公网 / 备用）。token 绑定在 <see cref="SavedServer"/> 上，与线路无关。</summary>
/// <param name="Name">用户命名；为空时界面按局域网 / 公网自动命名。</param>
public sealed record ServerLine(string Id, string Name, Uri Url)
{
    /// <summary>新建线路，自动生成 id。</summary>
    public static ServerLine Create(Uri url, string name = "") => new(Guid.NewGuid().ToString("D").ToUpperInvariant(), name, url);

    [JsonIgnore]
    public bool IsLAN => LineRouting.IsLANHost(Url.Host);
}

/// <summary>
/// 已登录的服务器账号。身份是「服务器实例 id + 用户 id」，不是 URL：同一台服务器换地址仍是同一账号。
/// 访问 token 不在此结构中，而是按 <see cref="Id"/> 存在 DPAPI 保护的凭据文件，避免随 JSON 落盘。
/// 不变量：<see cref="Lines"/> 至少一条；<see cref="Id"/> 等于 <see cref="MakeId"/> 的结果。
/// </summary>
public sealed record SavedServer
{
    /// <summary><c>"{ServerInstanceId}|{UserId}"</c>，见 <see cref="MakeId"/>。</summary>
    public string Id { get; init; }
    public string ServerInstanceId { get; init; }
    public string ServerName { get; init; }
    public MediaServerKind Kind { get; init; }
    public string Username { get; init; }
    public string UserId { get; init; }
    /// <summary>用户备注；非空时替换服务器自报的名称显示。</summary>
    public string? Note { get; init; }
    public IReadOnlyList<ServerLine> Lines { get; init; }
    public string ActiveLineId { get; init; }
    /// <summary>私密服务器：进入前需要设备认证，解锁状态只保存在进程内存中。</summary>
    public bool IsPrivate { get; init; }
    /// <summary>网络变化时是否自动在局域网 / 公网线路之间切换。</summary>
    public bool AutoRouteEnabled { get; init; }
    /// <summary>STRM 条目的 Path 为 http(s) 时直接播放原始地址，而不是走服务器串流接口。</summary>
    public bool PreferStrmOriginalPath { get; init; }
    public DateTimeOffset LastUsedAt { get; init; }

    /// <param name="activeLineId">null 时取第一条线路。</param>
    /// <param name="lastUsedAt">null 时取当前时间。</param>
    /// <exception cref="ArgumentException"><paramref name="lines"/> 为空。</exception>
    public SavedServer(
        string serverInstanceId,
        string serverName,
        MediaServerKind kind,
        string username,
        string userId,
        IReadOnlyList<ServerLine> lines,
        string? note = null,
        string? activeLineId = null,
        bool isPrivate = false,
        bool autoRouteEnabled = true,
        bool preferStrmOriginalPath = true,
        DateTimeOffset? lastUsedAt = null)
    {
        if (lines.Count == 0) throw new ArgumentException("SavedServer 至少需要一条线路", nameof(lines));
        Id = MakeId(serverInstanceId, userId);
        ServerInstanceId = serverInstanceId;
        ServerName = serverName;
        Kind = kind;
        Username = username;
        UserId = userId;
        Note = note;
        Lines = lines;
        ActiveLineId = activeLineId ?? lines[0].Id;
        IsPrivate = isPrivate;
        AutoRouteEnabled = autoRouteEnabled;
        PreferStrmOriginalPath = preferStrmOriginalPath;
        LastUsedAt = lastUsedAt ?? DateTimeOffset.Now;
    }

    /// <summary>
    /// 反序列化入口：参数类型须与属性类型完全一致（System.Text.Json 的要求），因此与公开构造函数分开。
    /// <paramref name="id"/> 只为绑定而接收，实际值由实例 id 与用户 id 重新推出，保证不变量。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="lines"/> 为空。</exception>
    [JsonConstructor]
    private SavedServer(
        string id, string serverInstanceId, string serverName, MediaServerKind kind, string username, string userId, string? note,
        IReadOnlyList<ServerLine> lines, string activeLineId, bool isPrivate, bool autoRouteEnabled, bool preferStrmOriginalPath,
        DateTimeOffset lastUsedAt)
        : this(serverInstanceId, serverName, kind, username, userId, lines, note, activeLineId, isPrivate, autoRouteEnabled,
            preferStrmOriginalPath, lastUsedAt)
    {
        _ = id;
    }

    public static string MakeId(string serverInstanceId, string userId) => $"{serverInstanceId}|{userId}";

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Note) ? ServerName : Note.Trim();

    /// <summary>当前用于 API 与播放的线路；<see cref="ActiveLineId"/> 失效时回退到第一条。</summary>
    [JsonIgnore]
    public ServerLine ActiveLine => Lines.FirstOrDefault(line => line.Id == ActiveLineId) ?? Lines[0];

    [JsonIgnore]
    public Uri BaseUrl => ActiveLine.Url;
}
