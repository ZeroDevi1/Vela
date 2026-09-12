namespace Vela.Domain;

/// <summary>同一个服务器账号的访问地址；不携带独立用户或凭据。</summary>
/// <param name="Id">账号内稳定线路 ID。</param>
/// <param name="Name">本地显示名称。</param>
/// <param name="BaseUri">规范化 HTTP(S) API 根地址，保留反代路径。</param>
public sealed record ServerLine(Guid Id, string Name, Uri BaseUri)
{
    public override string ToString() => Name;
}
