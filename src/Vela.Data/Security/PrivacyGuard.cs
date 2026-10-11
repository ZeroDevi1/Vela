using CommunityToolkit.Mvvm.ComponentModel;

namespace Vela.Data;

public enum DeviceAuthStatus
{
    Verified,
    /// <summary>用户取消，不算错误。</summary>
    Canceled,
    /// <summary>本机没有可用的认证方式（未配置 Windows Hello，账户也没有密码）。</summary>
    Unavailable,
    Failed
}

/// <param name="Message">失败或不可用时给用户的说明；成功与取消时为 null。</param>
public sealed record DeviceAuthOutcome(DeviceAuthStatus Status, string? Message = null);

/// <summary>设备所有者认证（Windows Hello，回退到 Windows 账户密码）。由界面层实现，因为认证对话框需要挂在窗口上。</summary>
public interface IDeviceAuthenticator
{
    /// <summary>本机是否有可用的认证方式；没有时不允许启用私密服务器。</summary>
    Task<bool> IsAvailableAsync();

    /// <summary>弹出系统认证界面。</summary>
    /// <param name="reason">显示在认证界面上的说明。</param>
    Task<DeviceAuthOutcome> VerifyAsync(string reason);
}

/// <summary>
/// 私密服务器的解锁状态。解锁记录只放进程内存，不落盘：应用退出后需要重新验证。
/// 验证使用设备所有者认证，取消或没有可用认证方式时保持锁定。只在界面线程使用。
/// </summary>
public sealed partial class PrivacyGuard(IDeviceAuthenticator authenticator) : ObservableObject
{
    [ObservableProperty]
    public partial IReadOnlySet<string> UnlockedServerIds { get; private set; } = new HashSet<string>();

    /// <summary>最近一次验证失败的原因；成功后清除，用户取消不记录。</summary>
    [ObservableProperty]
    public partial string? LastError { get; private set; }

    public bool IsUnlocked(string serverId) => UnlockedServerIds.Contains(serverId);

    /// <summary>本机能否使用私密服务器（有可用的设备认证方式）。</summary>
    public Task<bool> IsAvailableAsync() => authenticator.IsAvailableAsync();

    /// <returns>认证成功返回 true；用户取消、无可用认证方式或验证失败时返回 false（后两者写入 <see cref="LastError"/>）。</returns>
    public async Task<bool> UnlockAsync(string serverId, string reason = "验证身份以访问私密服务器")
    {
        if (IsUnlocked(serverId)) return true;
        var outcome = await authenticator.VerifyAsync(reason);
        switch (outcome.Status)
        {
            case DeviceAuthStatus.Verified:
                UnlockedServerIds = new HashSet<string>(UnlockedServerIds) { serverId };
                LastError = null;
                return true;
            case DeviceAuthStatus.Canceled:
                return false;
            default:
                LastError = outcome.Message ?? "本机没有可用的身份验证方式，无法使用私密服务器";
                return false;
        }
    }

    /// <summary>手动锁定全部私密服务器。</summary>
    public void LockAll() => UnlockedServerIds = new HashSet<string>();
}
