using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vela.Data;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 应用级依赖的组合根：进程内唯一，由 <see cref="App"/> 在启动时创建并通过构造函数下发给窗口与页面。
/// 页面不自行创建服务单例。须在界面线程创建与使用（<see cref="ServerStore"/> 的约束）。
/// </summary>
public sealed class AppModel : IDisposable
{
    private readonly IHost _host;

    public ServerStore Servers { get; }
    public ServerLoginService Login { get; }
    public ILoggerFactory LoggerFactory { get; }

    /// <summary>构建服务并读取已保存的服务器；首次运行时迁入重做前的账号。不访问网络。</summary>
    /// <exception cref="IOException">设备 id 无法写入数据目录。</exception>
    public AppModel()
    {
        // 空宿主：不读 appsettings / 环境变量，也不启用默认的控制台与 Windows 事件日志提供程序。
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.AddDebug();
        builder.Services.AddSingleton(_ =>
            DeviceIdentity.Current(new ProtectedDataStore(VelaPaths.Credentials, "app.vela.device")));
        builder.Services.AddSingleton(_ => new ProtectedDataStore(VelaPaths.Credentials));
        builder.Services.AddSingleton(services => new ServerStore(
            services.GetRequiredService<ClientIdentity>(), services.GetRequiredService<ProtectedDataStore>(), VelaPaths.Root));
        builder.Services.AddSingleton(services => new ServerLoginService(services.GetRequiredService<ClientIdentity>()));
        _host = builder.Build();

        LoggerFactory = _host.Services.GetRequiredService<ILoggerFactory>();
        Servers = _host.Services.GetRequiredService<ServerStore>();
        Login = _host.Services.GetRequiredService<ServerLoginService>();
        MigrateLegacyAccounts();
    }

    /// <summary>迁移结果只写日志（不含 token）；迁移失败的账号需要用户重新登录。</summary>
    private void MigrateLegacyAccounts()
    {
        if (LegacyAccountMigration.RunIfNeeded(Servers, VelaPaths.LegacyClient) is not { } result) return;
        var logger = LoggerFactory.CreateLogger<AppModel>();
        logger.LogInformation("已从旧账号库迁入 {Count} 个账号", result.Migrated);
        foreach (var failure in result.Failures) logger.LogWarning("旧账号未迁入：{Reason}", failure);
    }

    public void Dispose() => _host.Dispose();
}
