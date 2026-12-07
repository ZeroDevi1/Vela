using System.Reflection;
using Vela.Network;

namespace Vela.Data;

public static class DeviceIdentity
{
    private const string DeviceIdAccount = "device-id";

    /// <summary>
    /// 生成或读取稳定的设备 id，组成本机在服务器上的身份。设备 id 变化会让服务器管理面板里堆积重复设备，
    /// 因此只在首次运行时生成并持久化。
    /// </summary>
    /// <param name="store">保存设备 id 的存储；应使用与 token 不同的用途命名空间。</param>
    /// <exception cref="IOException">设备 id 无法写入。</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">已保存的设备 id 无法解密。</exception>
    public static ClientIdentity Current(ProtectedDataStore store)
    {
        var deviceId = store.GetString(DeviceIdAccount);
        if (string.IsNullOrEmpty(deviceId))
        {
            deviceId = Guid.NewGuid().ToString("D").ToUpperInvariant();
            store.Set(DeviceIdAccount, deviceId);
        }
        return new ClientIdentity(Environment.MachineName, deviceId, Version);
    }

    /// <summary>入口程序集的版本（去掉构建元数据后缀）；取不到时为 <c>0.1.0</c>。</summary>
    private static string Version
    {
        get
        {
            var informational = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var version = informational?.Split('+')[0];
            return string.IsNullOrEmpty(version) ? "0.1.0" : version;
        }
    }
}
