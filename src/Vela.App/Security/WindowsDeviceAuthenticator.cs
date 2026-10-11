using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Vela.Data;
using Windows.Security.Credentials.UI;

namespace Vela.App;

/// <summary>
/// 设备所有者认证：优先 Windows Hello（生物识别或 Hello PIN）；本机未配置 Hello 时回退到系统凭据对话框，
/// 验证当前 Windows 账户的密码。账户没有密码时两者都不可用，私密服务器无法使用。
/// 只在界面线程调用。
/// </summary>
/// <param name="windowHandle">认证对话框的所属窗口；返回 0 时由系统选择位置。</param>
internal sealed class WindowsDeviceAuthenticator(Func<nint> windowHandle) : IDeviceAuthenticator
{
    /// <summary>
    /// Hello 可用即可用；否则密码回退是否可用要到验证时才知道（探测账户是否有密码会产生失败登录记录），
    /// 这里按可用处理，账户无密码时由 <see cref="VerifyAsync"/> 返回 <see cref="DeviceAuthStatus.Unavailable"/>。
    /// </summary>
    public Task<bool> IsAvailableAsync() => Task.FromResult(true);

    public async Task<DeviceAuthOutcome> VerifyAsync(string reason)
    {
        if (await UserConsentVerifier.CheckAvailabilityAsync() != UserConsentVerifierAvailability.Available)
        {
            return VerifyWithAccountPassword(reason);
        }
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(windowHandle(), reason);
        return result switch
        {
            UserConsentVerificationResult.Verified => new DeviceAuthOutcome(DeviceAuthStatus.Verified),
            UserConsentVerificationResult.Canceled => new DeviceAuthOutcome(DeviceAuthStatus.Canceled),
            UserConsentVerificationResult.RetriesExhausted => new DeviceAuthOutcome(DeviceAuthStatus.Failed, "验证失败次数过多，请稍后再试"),
            // Hello 在检查之后变为不可用（设备被占用、策略禁用等），改用账户密码。
            _ => VerifyWithAccountPassword(reason)
        };
    }

    // 账户密码回退

    private const int ErrorCancelled = 1223;
    private const int ErrorAccountRestriction = 1327;
    /// <summary>CREDUIWIN_ENUMERATE_CURRENT_USER：只列出当前用户，不能改用别的账户。</summary>
    private const int CredUiEnumerateCurrentUser = 0x200;
    /// <summary>LOGON32_LOGON_NETWORK：只校验凭据，不创建交互式会话。</summary>
    private const int LogonNetwork = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredUiInfo
    {
        public int Size;
        public nint Parent;
        public string MessageText;
        public string CaptionText;
        public nint Banner;
    }

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern int CredUIPromptForWindowsCredentialsW(
        ref CredUiInfo info, int authError, ref uint authPackage, nint inAuthBuffer, uint inAuthBufferSize,
        out nint outAuthBuffer, out uint outAuthBufferSize, ref bool save, int flags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredUnPackAuthenticationBufferW(
        int flags, nint authBuffer, uint authBufferSize, StringBuilder userName, ref int userNameLength,
        StringBuilder domainName, ref int domainNameLength, nint password, ref int passwordLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(string userName, string? domain, nint password, int logonType, int logonProvider, out nint token);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    /// <summary>弹出系统凭据对话框并校验输入的是当前 Windows 账户的密码。密码只存在于非托管缓冲区，用完清零。</summary>
    private DeviceAuthOutcome VerifyWithAccountPassword(string reason)
    {
        var info = new CredUiInfo
        {
            Size = Marshal.SizeOf<CredUiInfo>(), Parent = windowHandle(), MessageText = reason, CaptionText = "Vela"
        };
        uint package = 0;
        var save = false;
        var status = CredUIPromptForWindowsCredentialsW(
            ref info, 0, ref package, 0, 0, out var buffer, out var bufferSize, ref save, CredUiEnumerateCurrentUser);
        if (status == ErrorCancelled) return new DeviceAuthOutcome(DeviceAuthStatus.Canceled);
        if (status != 0) return new DeviceAuthOutcome(DeviceAuthStatus.Unavailable, new Win32Exception(status).Message);

        // 密码缓冲区按凭据对话框允许的最大长度（CREDUI_MAX_PASSWORD_LENGTH = 256 字符）分配。
        const int passwordCapacity = 257;
        var password = Marshal.AllocHGlobal(passwordCapacity * sizeof(char));
        try
        {
            var userName = new StringBuilder(514);
            var domain = new StringBuilder(514);
            int userLength = userName.Capacity, domainLength = domain.Capacity, passwordLength = passwordCapacity;
            if (!CredUnPackAuthenticationBufferW(0, buffer, bufferSize, userName, ref userLength, domain, ref domainLength, password, ref passwordLength))
            {
                return new DeviceAuthOutcome(DeviceAuthStatus.Failed, new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            // 用户名可能是「域\用户」或「用户@域」；前者拆开传入，后者整体作为 UPN。
            var name = userName.ToString();
            var domainName = domain.Length > 0 ? domain.ToString() : null;
            var separator = name.IndexOf('\\');
            if (separator >= 0)
            {
                domainName = name[..separator];
                name = name[(separator + 1)..];
            }
            if (!LogonUserW(name, domainName, password, LogonNetwork, 0, out var token))
            {
                var error = Marshal.GetLastWin32Error();
                return error == ErrorAccountRestriction
                    ? new DeviceAuthOutcome(DeviceAuthStatus.Unavailable, "当前 Windows 账户没有密码，也未配置 Windows Hello，无法使用私密服务器")
                    : new DeviceAuthOutcome(DeviceAuthStatus.Failed, "Windows 账户密码不正确");
            }
            try
            {
                using var verified = new WindowsIdentity(token);
                using var current = WindowsIdentity.GetCurrent();
                return verified.User == current.User
                    ? new DeviceAuthOutcome(DeviceAuthStatus.Verified)
                    : new DeviceAuthOutcome(DeviceAuthStatus.Failed, "需要验证当前登录的 Windows 账户");
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            Marshal.Copy(new byte[passwordCapacity * sizeof(char)], 0, password, passwordCapacity * sizeof(char));
            Marshal.FreeHGlobal(password);
            // 认证缓冲区同样含有密码，清零后释放。
            Marshal.Copy(new byte[bufferSize], 0, buffer, (int)bufferSize);
            Marshal.FreeCoTaskMem(buffer);
        }
    }
}
