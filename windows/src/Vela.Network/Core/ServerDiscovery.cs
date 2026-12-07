using Vela.Core;

namespace Vela.Network;

/// <summary>用户输入地址的规范化与服务器类型识别。</summary>
public static class ServerDiscovery
{
    /// <summary>
    /// 把用户输入转换为候选 base URL，按尝试顺序排列。
    /// 未写协议时先试 https 再试 http（局域网地址反过来，因为 NAS 通常只开 http）。
    /// Emby 的接口挂在 <c>/emby</c> 下；用户没写时追加一个带 <c>/emby</c> 的候选。
    /// </summary>
    /// <returns>输入为空或无法构成合法地址时为空列表。</returns>
    public static IReadOnlyList<Uri> Candidates(string input)
    {
        var raw = input.Trim().TrimEnd('/');
        if (raw.Length == 0) return [];

        string[] schemes;
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            schemes = [""];
        }
        else
        {
            var host = raw.Split('/')[0].Split(':')[0];
            schemes = LineRouting.IsLANHost(host) ? ["http://", "https://"] : ["https://", "http://"];
        }

        var result = new List<Uri>();
        foreach (var scheme in schemes)
        {
            var basis = scheme + raw;
            string[] variants = basis.EndsWith("/emby", StringComparison.OrdinalIgnoreCase) ? [basis] : [basis, basis + "/emby"];
            foreach (var variant in variants)
            {
                if (Uri.TryCreate(variant, UriKind.Absolute, out var url) && url.Host.Length > 0
                    && url.Scheme is "http" or "https" && !result.Contains(url))
                {
                    result.Add(url);
                }
            }
        }
        return result;
    }

    /// <summary>根据响应头与 <c>/System/Info/Public</c> 推断服务器类型；均无法判断时返回 null，由调用方按 Jellyfin 处理。</summary>
    /// <param name="applicationHeader">响应头 <c>X-Application</c>。</param>
    public static MediaServerKind? DetectKind(PublicSystemInfo info, string? applicationHeader)
    {
        static MediaServerKind? FromText(string? text)
        {
            if (text is null) return null;
            if (text.Contains("jellyfin", StringComparison.OrdinalIgnoreCase)) return MediaServerKind.Jellyfin;
            if (text.Contains("emby", StringComparison.OrdinalIgnoreCase)) return MediaServerKind.Emby;
            return null;
        }
        if (FromText(applicationHeader) is { } byHeader) return byHeader;
        if (FromText(info.ProductName) is { } byProduct) return byProduct;
        // Emby 4.x 版本号与 Jellyfin 10.x 不重叠。
        return info.Version?.StartsWith("4.", StringComparison.Ordinal) == true ? MediaServerKind.Emby : null;
    }
}
