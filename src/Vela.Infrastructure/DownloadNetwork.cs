using Vela.Domain;
using Windows.Networking.Connectivity;

namespace Vela.Infrastructure;

public sealed class DownloadNetworkException(string message) : IOException(message);

public static class DownloadNetwork
{
    /// <summary>沿用 Android 的当前互联网连接 Wi-Fi 语义；未启用限制时不以互联网探测拦截局域网媒体服务。</summary>
    public static void Validate(DownloadNetworkPolicy policy)
    {
        if (!policy.WifiOnly && policy.AllowMetered) return;
        var profile = NetworkInformation.GetInternetConnectionProfile();
        var cost = profile?.GetConnectionCost();
        bool? metered = cost is null || cost.NetworkCostType == NetworkCostType.Unknown ? null :
            cost.NetworkCostType != NetworkCostType.Unrestricted || cost.Roaming || cost.OverDataLimit || cost.BackgroundDataUsageRestricted;
        var reason = policy.BlockReason(profile?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess,
            profile?.IsWlanConnectionProfile == true, metered);
        if (reason is not null) throw new DownloadNetworkException(reason);
    }
}
