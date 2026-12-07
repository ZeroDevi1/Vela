using System.Text;
using Vela.Core;

namespace Vela.Network;

/// <summary>本机在服务器上的身份。</summary>
/// <param name="DeviceId">必须稳定：服务器按它区分会话与设备，变化会让管理面板里堆积重复设备。</param>
public sealed record ClientIdentity(string DeviceName, string DeviceId, string Version, string ClientName = "Vela");

/// <summary><c>Authorization</c> / <c>X-Emby-Authorization</c> 头。Jellyfin 10.8+ 用 <c>MediaBrowser</c> scheme，Emby 用 <c>Emby</c>。</summary>
/// <param name="Kind">服务器类型；登录前尚未识别时为 null，按 Jellyfin 处理。</param>
/// <param name="AccessToken">登录前为 null。</param>
public sealed record AuthorizationHeader(MediaServerKind? Kind, ClientIdentity Identity, string? AccessToken = null)
{
    public string Value
    {
        get
        {
            var scheme = Kind == MediaServerKind.Emby ? "Emby" : "MediaBrowser";
            var fields = new List<string>
            {
                $"Client=\"{Escape(Identity.ClientName)}\"",
                $"Device=\"{Escape(Identity.DeviceName)}\"",
                $"DeviceId=\"{Escape(Identity.DeviceId)}\"",
                $"Version=\"{Escape(Identity.Version)}\""
            };
            if (!string.IsNullOrEmpty(AccessToken)) fields.Add($"Token=\"{AccessToken}\"");
            return scheme + " " + string.Join(", ", fields);
        }
    }

    /// <summary>两个头都带上：Jellyfin 认 <c>Authorization</c>，Emby 与旧版 Jellyfin 认 <c>X-Emby-Authorization</c>。</summary>
    public IReadOnlyDictionary<string, string> Headers
    {
        get
        {
            var result = new Dictionary<string, string> { ["Authorization"] = Value, ["X-Emby-Authorization"] = Value };
            if (!string.IsNullOrEmpty(AccessToken)) result["X-Emby-Token"] = AccessToken;
            return result;
        }
    }

    /// <summary>
    /// 设备名含引号或非 ASCII 字符时服务器解析会失败（HTTP 头本身也只能可靠携带 ASCII），
    /// 除 ASCII 字母数字与 <c> -_.()</c> 外统一做 UTF-8 百分号编码。
    /// </summary>
    private static string Escape(string raw)
    {
        var builder = new StringBuilder(raw.Length);
        foreach (var value in Encoding.UTF8.GetBytes(raw))
        {
            var character = (char)value;
            if (char.IsAsciiLetterOrDigit(character) || " -_.()".Contains(character)) builder.Append(character);
            else builder.Append('%').Append(value.ToString("X2"));
        }
        return builder.ToString();
    }
}

public static class MediaServerKindNetworkExtensions
{
    /// <summary>拼在媒体 URL 上的 token 参数名：播放内核等外部组件无法注入请求头时使用。</summary>
    public static string TokenQueryName(this MediaServerKind kind) => kind == MediaServerKind.Emby ? "api_key" : "ApiKey";
}
