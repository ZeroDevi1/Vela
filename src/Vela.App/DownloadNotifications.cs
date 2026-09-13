using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Vela.Domain;

namespace Vela.App;

/// <summary>只发布已保存的下载结果；系统通知不可用时由宿主显示限制，不影响下载结果。</summary>
internal sealed class DownloadNotifications(Action openDownloads, Action<string> unavailable, Func<UiText?>? language = null) : IDisposable
{
    private bool _registered, _failed;
    // 每次发出通知时取当前资源，不重发已进入系统通知中心的历史结果。
    private string Text(string key, string initial) => language?.Invoke()?.Text(key) ?? initial;
    private string Format(string key, string initial, params object[] arguments) => language?.Invoke()?.Format(key, arguments)
        ?? string.Format(System.Globalization.CultureInfo.InvariantCulture, initial, arguments);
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

    private void ReportFailure(string stage, Exception error)
    {
        var diagnosticFailure = "";
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client");
            Directory.CreateDirectory(directory);
            // 不记录异常消息、媒体名称或激活参数，避免诊断文件包含用户数据。
            File.WriteAllText(Path.Combine(directory, "notification-error.log"),
                $"{DateTimeOffset.UtcNow:O} stage={stage} type={error.GetType().FullName} hresult=0x{error.HResult:X8}");
        }
        catch (Exception diagnosticError) when (diagnosticError is IOException or UnauthorizedAccessException)
        {
            diagnosticFailure = Text("OperationLogFailed", " 诊断日志写入失败。");
        }
        unavailable(Format("DownloadNoticeUnavailable", "系统下载通知不可用（0x{0:X8}）；下载任务仍可在应用内查看。请检查 Windows 通知设置或运行时组件。", error.HResult) + diagnosticFailure);
    }

    public void Dispose()
    {
        if (!_registered) return;
        AppNotificationManager.Default.NotificationInvoked -= Invoked;
        try { AppNotificationManager.Default.Unregister(); }
        catch { unavailable(Text("DownloadNoticeCleanupFailed", "系统通知资源清理失败，下载记录不受影响。")); }
        _registered = false;
    }
}
