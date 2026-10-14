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
        // 界面线程上未处理的异常会直接结束进程，事件日志里只剩 HRESULT。退出前记下异常（见 CrashLog），
        // 不标记为已处理：进程仍按原样崩溃，不带着损坏的状态继续运行。
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
        // 播放器起播时有一个间歇性崩溃（0xc000027b，HRESULT 80004003 即 NullReferenceException），发生在调度队列的回调里，
        // 上面的事件收不到。空引用异常很少被正常捕获，这里在它第一次抛出时就连同调用栈记下来。
        // TODO：定位并修复该崩溃后移除这一段，只保留上面的事件与 CrashLog.Guard。
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is NullReferenceException) CrashLog.Write(e.Exception, Environment.StackTrace);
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
        // 系统解码器决定系统内核的选流；查询较慢（数百毫秒），放在窗口显示之后。
        _ = Vela.Player.PlaybackCapabilityProbe.ProbeSystemDecodersAsync();
    }
}

/// <summary>把导致进程退出的异常写到数据目录的 <c>crash.log</c>（覆盖上一次）。只记录，不吞掉异常。</summary>
internal static class CrashLog
{
    /// <summary>写入失败时不抛出，以免盖住原始异常。</summary>
    /// <param name="callStack">抛出时的完整调用栈；异常自身的堆栈在首次抛出时只到抛出点，需要时由调用方补充。</param>
    public static void Write(Exception exception, string? callStack = null)
    {
        try
        {
            Directory.CreateDirectory(Vela.Data.VelaPaths.Root);
            File.WriteAllText(
                Path.Combine(Vela.Data.VelaPaths.Root, "crash.log"),
                $"{DateTimeOffset.Now:O}\n{exception}{(callStack is null ? "" : $"\n--- 调用栈 ---\n{callStack}")}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 执行调度队列计时器的回调。这类回调里未处理的异常不经过 <c>Application.UnhandledException</c>，
    /// 进程直接以 0xc000027b 退出、不留堆栈；这里先记下再原样抛出。
    /// </summary>
    public static void Guard(Action tick)
    {
        try
        {
            tick();
        }
        catch (Exception exception)
        {
            Write(exception);
            throw;
        }
    }
}
