using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Vela.Core;

namespace Vela.App;

/// <summary>应用入口；通过 Windows App SDK 单实例机制确保进程唯一，并承接下载完成系统通知激活。</summary>
public partial class App : Application
{
    private const string SingleInstanceKey = "Vela.Windows.Main";

    /// <summary>应用级依赖；<c>OnLaunched</c> 之前为 null，窗口关闭后随进程结束释放。</summary>
    private AppModel? _model;
    /// <summary>主窗口引用；持有它以防窗口在启动后被回收。<c>OnLaunched</c> 之前为 null。</summary>
    private MainWindow? _window;
    private bool _notificationsRegistered;

    public App()
    {
        InitializeComponent();
        // 界面线程上未处理的异常会直接结束进程，事件日志里只剩 HRESULT。退出前记下异常（见 CrashLog），
        // 不标记为已处理：进程仍按原样崩溃，不带着损坏的状态继续运行。
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
        // 播放器起播时曾观察到调度队列回调里的空引用异常，保留诊断记录直至实机确认完全消除。
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is NullReferenceException) CrashLog.Write(e.Exception, Environment.StackTrace);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (!TryClaimSingleInstance()) return;

        _model = new AppModel();
        var model = _model;
        _model.PlayHandler = request => Player.PlayerWindow.Show(model, request);
        _window = new MainWindow(_model);
        _window.Closed += (_, _) =>
        {
            UnregisterNotifications();
            _model.Dispose();
        };
        RegisterNotifications(model);
        _window.Activate();
        // 系统解码器与默认音频端点探测放窗口显示之后，避免阻塞首帧。
        _ = Vela.Player.PlaybackCapabilityProbe.ProbeSystemDecodersAsync();
    }

    /// <summary>
    /// 声明单实例：若已有运行中的 Vela 实例，将本次激活重定向给既有实例并直接退出当前进程。
    /// </summary>
    private bool TryClaimSingleInstance()
    {
        try
        {
            var main = AppInstance.FindOrRegisterForKey(SingleInstanceKey);
            if (!main.IsCurrent)
            {
                main.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs()).AsTask().GetAwaiter().GetResult();
                Environment.Exit(0);
                return false;
            }
            main.Activated += (_, _) => BringToFront(openDownloads: false);
            return true;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 单实例注册在极少数受限环境下失败时不阻塞应用启动。
            return true;
        }
    }

    private void RegisterNotifications(AppModel model)
    {
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += (_, invoked) =>
            {
                var openDownloads = invoked.Arguments.TryGetValue("action", out var action) && action == "downloads";
                BringToFront(openDownloads);
            };
            manager.Register();
            _notificationsRegistered = true;
            model.Downloads.Finished += OnDownloadFinished;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _notificationsRegistered = false;
        }
    }

    private void UnregisterNotifications()
    {
        if (_model is not null) _model.Downloads.Finished -= OnDownloadFinished;
        if (!_notificationsRegistered) return;
        _notificationsRegistered = false;
        try { AppNotificationManager.Default.Unregister(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void OnDownloadFinished(DownloadRecord record)
    {
        if (!_notificationsRegistered) return;
        try
        {
            var heading = record.State == DownloadState.Completed ? "离线下载已完成" : "离线下载失败";
            var name = string.IsNullOrEmpty(record.Subtitle) ? record.Title : $"{record.Title} · {record.Subtitle}";
            var detail = record.State == DownloadState.Completed ? name : $"{name}：{record.ErrorMessage ?? "可前往下载页重试"}";
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "downloads")
                .AddText(heading)
                .AddText(detail)
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 系统通知服务不可用时不干扰主流程。
        }
    }

    private void BringToFront(bool openDownloads)
    {
        if (_window is not { } window) return;
        window.DispatcherQueue.TryEnqueue(() =>
        {
            window.BringToFront(openDownloads);
        });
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
