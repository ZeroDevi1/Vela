using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Windows.Networking.Connectivity;

namespace Vela.Data;

/// <summary>
/// 设备网络状态（<c>NetworkInformation</c>）。无网络时界面回退到已下载内容；多线路路由据 <see cref="Access"/> 决定线路偏好。
/// 生命周期与应用相同；属性只在界面线程变化。
/// </summary>
public sealed partial class NetworkStatus : ObservableObject, IDisposable
{
    private readonly Action<Action> _dispatch;

    /// <summary>有可用的互联网或局域网连接；启动时先假定在线，避免首次读取前误显示离线界面。</summary>
    [ObservableProperty]
    public partial bool IsOnline { get; private set; } = true;

    /// <summary>当前连接按流量计费（移动宽带、设为按流量计费的 Wi-Fi）。</summary>
    [ObservableProperty]
    public partial bool IsMetered { get; private set; }

    [ObservableProperty]
    public partial NetworkAccess Access { get; private set; } = NetworkAccess.LanCapable;

    /// <param name="dispatch">把系统回调送回界面线程执行。</param>
    public NetworkStatus(Action<Action> dispatch)
    {
        _dispatch = dispatch;
        NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        Refresh();
    }

    // 系统在任意线程回调。
    private void OnNetworkStatusChanged(object? sender) => _dispatch(Refresh);

    private void Refresh()
    {
        ConnectionProfile? profile;
        try
        {
            profile = NetworkInformation.GetInternetConnectionProfile();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // 网络服务暂不可用时保持上一次的状态，下一次系统回调再读取。
            return;
        }
        var level = profile?.GetNetworkConnectivityLevel() ?? NetworkConnectivityLevel.None;
        IsOnline = level != NetworkConnectivityLevel.None;
        IsMetered = profile?.GetConnectionCost()?.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable;
        // 移动宽带只能走公网；Wi-Fi、有线与 VPN 等无法确定是否在局域网内，按可尝试局域网处理，探测结果会兜底。
        Access = !IsOnline ? NetworkAccess.Offline
            : profile?.IsWwanConnectionProfile == true ? NetworkAccess.Wan
            : NetworkAccess.LanCapable;
    }

    public void Dispose() => NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
}
