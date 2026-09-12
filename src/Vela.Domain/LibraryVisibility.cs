namespace Vela.Domain;

/// <summary>当前服务端用户的可管理媒体库及已确认的首页显隐状态。</summary>
public sealed record LibraryVisibility(MediaItem Library, bool Hidden);
