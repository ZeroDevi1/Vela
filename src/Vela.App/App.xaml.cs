using Microsoft.UI.Xaml;

namespace Vela.App;

/// <summary>Vela 媒体服务器客户端入口；技术原型保留在独立工程。</summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    /// <summary>应用生命周期内持有主窗口，启动前为 null。</summary>
    private MainWindow? _window;

    /// <summary>加载原生资源；失败由运行时报告，禁止假启动。</summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>创建唯一客户端窗口，不接受命令行凭据。</summary>
    /// <param name="args">WinUI 启动参数，当前不用于远程请求。</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception error)
        {
            // 此阶段尚未请求账号或网络；只记录静态 XAML 解析原因，其余异常不展开消息。
            var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
            System.IO.Directory.CreateDirectory(directory);
            var detail = error is Microsoft.UI.Xaml.Markup.XamlParseException ? error.Message : "窗口初始化失败";
            System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "startup-error.log"),
                $"{DateTimeOffset.UtcNow:O} {error.GetType().Name} 0x{error.HResult:X8}\n{detail}\n{error.StackTrace}");
            throw;
        }
    }
}
