using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Vela.Domain;

namespace Vela.App;

/// <summary>只发布已保存的下载结果；可选系统通知不可用时记录诊断，不显示全局警告。</summary>
/// <param name="openDownloads">用户点击系统通知后打开下载列表的回调。</param>
/// <param name="language">获取当前界面语言；未加载资源时使用初始文本。</param>
internal sealed class DownloadNotifications(Action openDownloads, Func<UiText?>? language = null) : IDisposable
{
    private bool _registered, _failed;
    // 每次发出通知时取当前资源，不重发已进入系统通知中心的历史结果。
    private string Text(string key, string initial) => language?.Invoke()?.Text(key) ?? initial;
    private void Invoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => openDownloads();

    public void Initialize()
    {
        if (_registered || _failed) return;
        var stage = "manager";
        try
        {
            var manager = AppNotificationManager.Default;
            stage = "subscribe";
            manager.NotificationInvoked += Invoked;
            stage = "register";
            try
            {
                // 自包含桌面包直接提供品牌资源，避免系统从宿主 EXE 推断名称和图标。
                manager.Register("Vela", new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app-icon.png")));
                _registered = true;
            }
            catch { AppNotificationManager.Default.NotificationInvoked -= Invoked; throw; }
            stage = "activation";
            if (Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind ==
                Microsoft.Windows.AppLifecycle.ExtendedActivationKind.AppNotification) openDownloads();
        }
        catch (Exception error)
        {
            _failed = true;
            ReportFailure(stage, error);
        }
    }

    public void Show(DownloadTask task)
    {
        Initialize();
        if (_failed) return;
        try
        {
            var title = task.State == DownloadTaskState.Completed ? Text("DownloadNoticeCompleted", "下载完成") : Text("DownloadNoticeAttention", "下载需要处理");
            // 使用结构化构建器，媒体标题不能注入通知 XML 或激活参数。
            var notification = new AppNotificationBuilder().AddText(title).AddText(task.Name)
                .AddText(task.State == DownloadTaskState.Completed ? Text("DownloadNoticeOffline", "可在下载列表中离线播放。") : task.Error ?? Text("DownloadNoticeOpen", "打开下载列表查看任务状态。"))
                .BuildNotification();
            notification.Tag = task.Id.ToString("N");
            notification.Group = "downloads";
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception error)
        {
            _failed = true;
            ReportFailure("show", error);
        }
    }

    /// <summary>记录脱敏的通知组件错误；日志不可写时退回诊断输出，不干扰媒体浏览或下载。</summary>
    /// <param name="stage">失败的通知生命周期阶段。</param>
    /// <param name="error">原始异常，仅记录类型和 HRESULT。</param>
    private static void ReportFailure(string stage, Exception error)
    {
        // 诊断内容不包含异常消息、媒体名称或激活参数。
        var diagnostic = $"{DateTimeOffset.UtcNow:O} stage={stage} type={error.GetType().FullName} hresult=0x{error.HResult:X8}";
        try
        {
            // 通知组件自己的诊断目录，与下载状态存储分离。
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "notification-error.log"), diagnostic);
        }
        catch (Exception diagnosticError) when (diagnosticError is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"{diagnostic} logType={diagnosticError.GetType().FullName} logHresult=0x{diagnosticError.HResult:X8}");
        }
    }

    /// <summary>释放系统通知注册；清理失败只写诊断，不修改下载记录。</summary>
    public void Dispose()
    {
        if (!_registered) return;
        AppNotificationManager.Default.NotificationInvoked -= Invoked;
        try { AppNotificationManager.Default.Unregister(); }
        catch (Exception error) { ReportFailure("unregister", error); }
        _registered = false;
    }
}
