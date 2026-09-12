using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

/// <summary>固定账号的只读管理窗口；独占客户端，独立区域请求不相互覆盖或阻塞，关闭取消所有读取。</summary>
public sealed partial class ServerAdminWindow : Window
{
    public Guid AccountId { get; }
    private readonly string _serverId;
    private readonly MediaServerClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Task _system = Task.CompletedTask, _sessions = Task.CompletedTask, _logs = Task.CompletedTask;
    private DateTimeOffset _lastSessionsRequest, _lastLogsRequest;
    private DateTimeOffset? _systemUpdated, _sessionsUpdated, _logsUpdated;
    private bool _closed, _sessionsDenied, _logsDenied, _invalidServer;
    private ServerActivityPage? _logPage;

    public ServerAdminWindow(ServerAccount account, MediaServerClient client, ElementTheme theme)
    {
        AccountId = account.Id; _serverId = account.ServerId; _client = client;
        InitializeComponent(); Root.RequestedTheme = theme; AccountLabel.Text = $"{account.DisplayName} · {account.Kind}";
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico")); AppWindow.Resize(new Windows.Graphics.SizeInt32(980, 900));
        _timer.Tick += (_, _) =>
        {
            if (_closed || _invalidServer || AutoRefresh.IsChecked != true) return;
            if (!_sessionsDenied && _sessions.IsCompleted && DateTimeOffset.UtcNow - _lastSessionsRequest >= TimeSpan.FromSeconds(3)) _sessions = ReadSessionsAsync();
            if (!_logsDenied && _logs.IsCompleted && (_logPage?.Start ?? 0) == 0 && DateTimeOffset.UtcNow - _lastLogsRequest >= TimeSpan.FromSeconds(5)) _logs = ReadLogsAsync(0);
        };
        Closed += async (_, _) =>
        {
            _closed = true; _timer.Stop(); _lifetime.Cancel(); _client.Dispose();
            await Task.WhenAll(_system, _sessions, _logs); _lifetime.Dispose();
        };
    }
    private void WindowLoaded(object sender, RoutedEventArgs e) { Root.Loaded -= WindowLoaded; Refresh(); _timer.Start(); }
    private void RefreshClicked(object sender, RoutedEventArgs e) => Refresh();
    private void Refresh()
    {
        if (_closed || _invalidServer) return;
        if (_system.IsCompleted) _system = ReadSystemAsync();
        if (_sessions.IsCompleted) { _sessionsDenied = false; _sessions = ReadSessionsAsync(); }
        if (_logs.IsCompleted) { _logsDenied = false; _logs = ReadLogsAsync(_logPage?.Start ?? 0); }
    }
    private async Task ReadSystemAsync()
    {
        try
        {
            var info = await _client.GetSystemInfoAsync(_lifetime.Token); if (_closed) return;
            if (info.Id != _serverId)
            {
                _invalidServer = true; _timer.Stop(); _lifetime.Cancel(); _client.Dispose();
                SessionRows.ItemsSource = LogRows.ItemsSource = null; _logPage = null;
                SessionsStatus.Text = LogsStatus.Text = "服务器实例发生变化，已停止读取；请关闭窗口后检查线路。";
                RefreshButton.IsEnabled = AutoRefresh.IsEnabled = LogFirst.IsEnabled = LogPrevious.IsEnabled = LogNext.IsEnabled = false;
                throw new InvalidDataException("服务器实例发生变化。");
            }
            _systemUpdated = DateTimeOffset.Now;
            SystemDetails.Text = $"名称：{Known(info.Name)}\n版本：{Known(info.Version)}\n系统：{Known(info.OperatingSystem)}\n有可用更新：{(info.HasUpdateAvailable is null ? "未知" : info.HasUpdateAvailable.Value ? "是" : "否")}";
            SystemStatus.Text = $"读取成功 · {_systemUpdated:HH:mm:ss}";
        }
        catch (Exception error)
        {
            if (_closed) return;
            if (Denied(error) || error is InvalidDataException) { SystemDetails.Text = ""; _systemUpdated = null; }
            SystemStatus.Text = _invalidServer ? "服务器实例发生变化，已停止读取；请关闭窗口后检查线路。" : Failure(error, _systemUpdated);
        }
    }
    private async Task ReadSessionsAsync()
    {
        if (_invalidServer || _closed) return;
        _lastSessionsRequest = DateTimeOffset.UtcNow;
        try
        {
            var rows = await _client.GetActiveSessionsAsync(_lifetime.Token); if (_closed || _invalidServer) return;
            SessionRows.ItemsSource = rows; _sessionsUpdated = DateTimeOffset.Now;
            SessionsStatus.Text = $"{rows.Count} 个可见会话 · 更新于 {_sessionsUpdated:HH:mm:ss}";
        }
        catch (Exception error)
        {
            if (_closed || _invalidServer) return;
            if (Denied(error)) { _sessionsDenied = true; SessionRows.ItemsSource = null; _sessionsUpdated = null; }
            SessionsStatus.Text = Failure(error, _sessionsUpdated);
        }
    }
    private async Task ReadLogsAsync(int start)
    {
        if (_invalidServer || _closed) return;
        _lastLogsRequest = DateTimeOffset.UtcNow; LogFirst.IsEnabled = LogPrevious.IsEnabled = LogNext.IsEnabled = false;
        try
        {
            var page = await _client.GetActivityLogAsync(start, _lifetime.Token); if (_closed || _invalidServer) return;
            _logPage = page; LogRows.ItemsSource = page.Items; _logsUpdated = DateTimeOffset.Now;
            LogsStatus.Text = $"第 {page.Start / 50 + 1} 页 · {page.Items.Count} 项" + (page.TotalCount is { } total ? $" / 共 {total} 项" : "") + $" · 更新于 {_logsUpdated:HH:mm:ss}";
        }
        catch (Exception error)
        {
            if (_closed || _invalidServer) return;
            if (Denied(error)) { _logsDenied = true; LogRows.ItemsSource = null; _logsUpdated = null; _logPage = null; }
            LogsStatus.Text = Failure(error, _logsUpdated) + (_logPage is { } old ? $"（仍显示第 {old.Start / 50 + 1} 页）" : "");
        }
        finally
        {
            if (!_closed && !_invalidServer) { LogFirst.IsEnabled = true; LogPrevious.IsEnabled = _logPage?.Start > 0; LogNext.IsEnabled = _logPage?.HasNext == true; }
        }
    }
    private void LogFirstClicked(object sender, RoutedEventArgs e) { if (!_closed && _logs.IsCompleted) { _logsDenied = false; _logs = ReadLogsAsync(0); } }
    private void LogPreviousClicked(object sender, RoutedEventArgs e) { if (!_closed && _logs.IsCompleted && _logPage?.Start > 0) _logs = ReadLogsAsync(_logPage.Start - 50); }
    private void LogNextClicked(object sender, RoutedEventArgs e) { if (!_closed && _logs.IsCompleted && _logPage?.HasNext == true) _logs = ReadLogsAsync(_logPage.Start + 50); }
    private static bool Denied(Exception error) => error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden };
    private static string Known(string value) => value.Length == 0 ? "未知" : value;
    private static string Failure(Exception error, DateTimeOffset? previous) => (error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "账号认证已失效，请重新登录后重开窗口。",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } => "当前账号没有该区域的读取权限；可更换管理员账号。",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => "服务器未提供该端点，请检查版本。",
        HttpRequestException { StatusCode: { } status } => $"服务器读取失败（HTTP {(int)status}）。",
        OperationCanceledException => "读取超时。",
        _ => $"读取失败（{error.GetType().Name}）。"
    }) + (previous is { } time ? $" 保留 {time:HH:mm:ss} 的旧快照。" : "");
}
