namespace Vela.Domain;

/// <summary>Wi-Fi 默认关闭，与 Android 一致；计费网络限制为独立的 Windows 偏好。</summary>
public sealed record DownloadNetworkPolicy(bool WifiOnly = false, bool AllowMetered = true)
{
    public string? BlockReason(bool internetAvailable, bool wifi, bool? metered)
    {
        if (WifiOnly && (!internetAvailable || !wifi)) return "已启用仅 Wi-Fi 下载，请连接可访问互联网的 Wi-Fi 后重试。";
        if (!AllowMetered && metered != false) return "当前网络按流量计费或费用状态未知，请切换网络或调整下载设置后重试。";
        return null;
    }
}
