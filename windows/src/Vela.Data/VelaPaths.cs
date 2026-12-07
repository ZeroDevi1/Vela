namespace Vela.Data;

/// <summary>应用数据目录约定。所有路径位于当前 Windows 用户的 LocalApplicationData 下，不漫游。</summary>
public static class VelaPaths
{
    /// <summary><c>%LOCALAPPDATA%\Vela</c>：服务器列表、偏好、缓存与下载的根目录。</summary>
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela");

    /// <summary>DPAPI 凭据文件目录。</summary>
    public static string Credentials => Path.Combine(Root, "credentials");

    /// <summary>重做前的客户端数据目录（SQLite 账号库与旧凭据）；只读取用于一次性迁移，不删除。</summary>
    public static string LegacyClient => Path.Combine(Root, "client");
}
