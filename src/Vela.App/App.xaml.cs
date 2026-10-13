using Microsoft.UI.Xaml;

namespace Vela.App;

/// <summary>应用入口；进程生命周期内只创建一个 <see cref="AppModel"/> 与一个主窗口。</summary>
public partial class App : Application
{
    /// <summary>应用级依赖；<c>OnLaunched</c> 之前为 null，窗口关闭后随进程结束释放。</summary>
    private AppModel? _model;
    /// <summary>主窗口引用；持有它以防窗口在启动后被回收。<c>OnLaunched</c> 之前为 null。</summary>
    private Window? _window;

    public App()
    {
        InitializeComponent();
        // 界面线程上未处理的异常会直接结束进程，事件日志里只剩 HRESULT。退出前把异常写到数据目录的 crash.log（覆盖上一次），
        // 不标记为已处理：进程仍按原样崩溃，不带着损坏的状态继续运行。写文件失败时不再抛出，以免盖住原始异常。
        UnhandledException += (_, e) =>
        {
            try
            {
                Directory.CreateDirectory(Vela.Data.VelaPaths.Root);
                File.WriteAllText(Path.Combine(Vela.Data.VelaPaths.Root, "crash.log"), $"{DateTimeOffset.Now:O}\n{e.Exception}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _model = new AppModel();
        var model = _model;
        _model.PlayHandler = request => Player.PlayerWindow.Show(model, request);
        _window = new MainWindow(_model);
        _window.Closed += (_, _) => _model.Dispose();
        _window.Activate();
    }
}
