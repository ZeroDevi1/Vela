namespace Vela.Domain;

/// <summary>服务器协议族；决定认证 scheme，不能用正在显示的账号代替请求所属账号。</summary>
public enum ServerKind
{
    /// <summary>Jellyfin 开源媒体服务器。</summary>
    Jellyfin,
    /// <summary>Emby 媒体服务器。</summary>
    Emby
}

/// <summary>不含凭据的本地账号；同服同用户允许保存为不同账号。</summary>
/// <param name="Id">本地独立身份，也是凭据及后续缓存隔离键。</param>
/// <param name="BaseUri">规范化 HTTP(S) API 根地址，保留反向代理路径。</param>
/// <param name="Kind">用户选择并通过公开信息核验的协议族。</param>
/// <param name="ServerId">服务端实例 ID，用于重连时阻止错服。</param>
/// <param name="ServerName">服务器显示名称。</param>
/// <param name="UserId">服务端用户 ID，只对这个实例有效。</param>
/// <param name="UserName">登录成功返回的用户显示名。</param>
/// <param name="DeviceId">本账号稳定客户端设备 ID。</param>
/// <param name="Note">用户自定义备注，可为空字符串。</param>
/// <param name="IsPrivate">是否排除于跨服聚合；不限制单服访问。</param>
public sealed record ServerAccount(Guid Id, Uri BaseUri, ServerKind Kind, string ServerId,
    string ServerName, string UserId, string UserName, string DeviceId, string Note, bool IsPrivate)
{
    /// <summary>用户明确添加的同实例线路；旧账号为空时以 BaseUri 作为默认线路。</summary>
    public IReadOnlyList<ServerLine> Lines { get; init; } = [];
    /// <summary>允许连接时探测并选择可达线路；手动固定线路后关闭。</summary>
    public bool AutoRouteEnabled { get; init; } = true;
    /// <summary>供原生账号列表显示；不包含地址或凭据。</summary>
    public string DisplayName => $"{(string.IsNullOrWhiteSpace(Note) ? ServerName : Note)} · {UserName}";
}

/// <summary>公开实例信息，不表示已经登录。</summary>
/// <param name="Id">非空服务端实例 ID。</param>
/// <param name="Name">服务器名称。</param>
/// <param name="Version">服务端报告的版本，可为空字符串。</param>
public sealed record ServerIdentity(string Id, string Name, string Version);

/// <summary>账号隔离后的媒体条目，不绑定 UI 控件或网络 DTO。</summary>
/// <param name="Id">服务端条目 ID。</param>
/// <param name="Name">显示名称。</param>
/// <param name="Type">服务端类型，如 Movie、Series、Season、Episode、Folder。</param>
/// <param name="IsFolder">是否允许按 ParentId 继续浏览。</param>
/// <param name="Overview">纯文本简介，服务端缺失时为空。</param>
/// <param name="Year">年份，未知为 null。</param>
/// <param name="RunTimeTicks">时长，100ns ticks，未知为 null。</param>
/// <param name="PositionTicks">该账号的续播位置，100ns ticks。</param>
/// <param name="IsFavorite">该账号收藏状态，未知为 null。</param>
/// <param name="Played">该账号已看状态，未知为 null。</param>
/// <param name="PrimaryImageTag">主图版本标签，缺图时为 null。</param>
/// <param name="BackdropImageTag">可用背景图的版本标签，缺图为 null。</param>
/// <param name="BackdropItemId">背景图所属条目；可能是当前条目或服务端明确提供的父剧集。</param>
public sealed record MediaItem(string Id, string Name, string Type, bool IsFolder, string Overview,
    int? Year, long? RunTimeTicks, long PositionTicks, bool? IsFavorite, bool? Played, string? PrimaryImageTag,
    string? BackdropImageTag = null, string? BackdropItemId = null)
{
    /// <summary>实际返回的元数据；列表可只含部分字段，详情请求补齐可用信息。</summary>
    public MediaMetadata Metadata { get; init; } = new();
}

/// <summary>服务端分页结果；空页与失败分开表达。</summary>
/// <param name="Items">当前页条目，成功但无结果时为空集合。</param>
/// <param name="TotalCount">服务端总数；缺失时为 null，不猜测为当前页大小。</param>
public sealed record MediaPage(IReadOnlyList<MediaItem> Items, int? TotalCount);
