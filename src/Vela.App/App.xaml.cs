using Microsoft.UI.Xaml;

namespace Vela.App;

/// <summary>应用入口；进程生命周期内只创建一个主窗口。</summary>
public partial class App : Application
{
    /// <summary>主窗口引用；持有它以防窗口在启动后被回收。<c>OnLaunched</c> 之前为 null。</summary>
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
