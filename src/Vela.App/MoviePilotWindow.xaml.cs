using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MoviePilotWindow : Window
{
    private readonly MoviePilotConnectionStore _store = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "moviepilot.bin"));
    private MoviePilotConnection? _connection;
    private CancellationTokenSource? _operation;
    private bool _closed, _syncing;
    private SubscriptionCalendarWindow? _calendarWindow;
    private SubscriptionUpdatesWindow? _updatesWindow;
    private readonly AccountStore _accounts;
    private readonly Func<Guid, string, Vela.Domain.CatalogIdentity?, Task<bool>> _openResource;
    public MoviePilotWindow(ElementTheme theme, AccountStore accounts, Func<Guid, string, Vela.Domain.CatalogIdentity?, Task<bool>> openResource)
    {
        _accounts = accounts; _openResource = openResource;
        InitializeComponent(); Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(720, 920));
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); _detailDialog?.Hide(); _calendarWindow?.Close(); _updatesWindow?.Close(); Password.Password = Otp.Password = ""; };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= WindowLoaded;
        await RunAsync(async token =>
        {
            _connection = await _store.LoadAsync(token);
            RenderConnection();
            if (_connection is { Enabled: true }) await ValidateAsync(token);
        });
    }
    private void RenderConnection()
    {
        _syncing = true;
        try
        {
            EnabledToggle.IsOn = _connection?.Enabled == true;
            RemovalToggle.IsOn = _connection?.SyncRemoval == true;
            ConnectionLabel.Text = _connection is null ? "尚未配置" : $"已保存：{_connection.UserName} · {(_connection.Enabled ? "已启用，待验证" : "已停用")}";
            if (_connection is { } value) { Address.Text = value.ApiUri.AbsoluteUri; UserName.Text = value.UserName; }
        }
        finally { _syncing = false; }
    }
    private async void ConnectClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            using var anonymous = new MoviePilotClient(Address.Text);
            var candidate = await anonymous.LoginAsync(UserName.Text, Password.Password, Otp.Password, token);
            if (_connection is not null) candidate = candidate.WithRemoval(_connection.SyncRemoval);
            using var verified = new MoviePilotClient(candidate);
            var records = await verified.GetSubscriptionsAsync(token);
            await _store.SaveAsync(candidate, token);
            _connection = candidate;
            Password.Password = Otp.Password = "";
            RenderConnection();
            SetSubscriptions(records);
            ConnectionLabel.Text = $"已验证：{candidate.UserName} · {records.Count} 条订阅";
            ShowStatus("连接已验证并加密保存。", InfoBarSeverity.Success);
        });
    }
    private async Task ValidateAsync(CancellationToken token)
    {
        using var client = new MoviePilotClient(_connection ?? throw new InvalidOperationException("尚未保存连接。"));
        ConnectionLabel.Text = $"正在验证：{_connection.UserName}";
        try
        {
            var records = await client.GetSubscriptionsAsync(token);
            SetSubscriptions(records);
            ConnectionLabel.Text = $"已验证：{_connection.UserName} · {records.Count} 条订阅";
            ShowStatus("MoviePilot 连接正常。", InfoBarSeverity.Success);
        }
        catch { ConnectionLabel.Text = $"未通过验证：{_connection.UserName}"; MarkSubscriptionsStale(); throw; }
    }
    private async void TestClicked(object sender, RoutedEventArgs e) => await RunAsync(ValidateAsync);
    private async void EnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _operation is not null || _connection is null || _closed) return;
        var enabled = EnabledToggle.IsOn;
        await RunAsync(async token =>
        {
            var next = _connection.WithEnabled(enabled);
            await _store.SaveAsync(next, token);
            _connection = next; RenderConnection();
            if (!enabled) ClearSubscriptions();
            if (enabled) await ValidateAsync(token);
        });
        _syncing = true; EnabledToggle.IsOn = _connection?.Enabled == true; _syncing = false;
    }
    private async void LogoutClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        token.ThrowIfCancellationRequested();
        await _store.RemoveAsync(); _connection = null;
        ClearSubscriptions();
        Password.Password = Otp.Password = ""; RenderConnection();
        ShowStatus("已移除本机连接，服务器订阅未修改。", InfoBarSeverity.Informational);
    });
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private void CalendarClicked(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (_calendarWindow is null)
        {
            var window = new SubscriptionCalendarWindow(Root.ActualTheme, _store);
            window.Closed += (_, _) => { if (ReferenceEquals(_calendarWindow, window)) _calendarWindow = null; };
            _calendarWindow = window;
        }
        _calendarWindow.Activate();
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_closed || _operation is not null) return;
        using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        SetBusy(true); Status.IsOpen = false;
        try { await action(cancellation.Token); }
        catch (Exception error)
        {
            if (!_closed) ShowStatus(error switch
            {
                MoviePilotMfaRequiredException => "需要二次验证，请填写验证码后再次登录；若账号只支持安全密钥，请先在 MoviePilot 配置可用的验证码方式。",
                SubscriptionMutationUnconfirmedException => "订阅操作未能通过回读确认，服务器可能已经处理。请刷新订阅列表核实后再操作。",
                OperationCanceledException => cancellation.IsCancellationRequested ? "操作已取消。" : "MoviePilot 请求超时，请重试。",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "认证失败或令牌已过期，请检查用户名、密码和验证码并重新登录。",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } => "此 MoviePilot 账号没有访问权限。",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed } => "MoviePilot API 不兼容或地址不正确；当前使用 /api/v1 接口。",
                HttpRequestException => "无法连接 MoviePilot，请检查地址与网络。",
                ArgumentException => "请检查 MoviePilot 地址、用户名及密码。",
                InvalidOperationException => "MoviePilot 连接或操作设置已变化，请检查连接设置后重试。",
                InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException => "MoviePilot 返回格式或本地配置不兼容，原连接未被替换。",
                System.Security.Cryptography.CryptographicException => "本地 MoviePilot 凭据无法解密，请重新登录或退出本地连接。",
                _ => $"MoviePilot 操作失败（{error.GetType().Name}）。"
            }, InfoBarSeverity.Warning);
        }
        finally { _operation = null; if (!_closed) SetBusy(false); }
    }
    private void SetBusy(bool busy)
    {
        Address.IsEnabled = UserName.IsEnabled = Password.IsEnabled = Otp.IsEnabled = ConnectButton.IsEnabled = LogoutButton.IsEnabled = !busy;
        EnabledToggle.IsEnabled = !busy && _connection is not null;
        RemovalToggle.IsEnabled = !busy && _connection is { Enabled: true };
        TestButton.IsEnabled = !busy && _connection is { Enabled: true };
        RefreshSubscriptionsButton.IsEnabled = !busy && _connection is { Enabled: true };
        CalendarButton.IsEnabled = !busy;
        SubscriptionSearch.IsEnabled = SubscriptionType.IsEnabled = SubscriptionState.IsEnabled = SubscriptionOrder.IsEnabled = SubscriptionList.IsEnabled = !busy && _connection is { Enabled: true };
        Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowStatus(string text, InfoBarSeverity severity) { Status.Message = text; Status.Severity = severity; Status.IsOpen = true; }
}
