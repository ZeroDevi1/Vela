using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow : Window
{
    private readonly ServerAccount _account;
    private readonly SeerrConnectionStore _store = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "seerr"));
    private SeerrConnection? _connection;
    private CancellationTokenSource? _operation;
    private TaskCompletionSource? _completion;
    private bool _closed;
    public Guid AccountId => _account.Id;
    private readonly AccountStore _accounts;
    private readonly Func<Guid, string, CatalogIdentity?, Task<bool>> _openResource;
    public SeerrWindow(ServerAccount account, ElementTheme theme, AccountStore accounts, Func<Guid, string, CatalogIdentity?, Task<bool>> openResource)
    {
        _account = account; _accounts = accounts; _openResource = openResource; InitializeComponent(); Root.RequestedTheme = theme;
        AccountLabel.Text = $"关联媒体账号：{account.DisplayName}"; UserName.Text = account.UserName;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(820, 980));
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); _detailDialog?.Hide(); Password.Password = ""; };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= WindowLoaded;
        await RunAsync(async token =>
        {
            await LoadDisplayPreferencesAsync(token);
            _connection = await _store.LoadAsync(AccountId, token);
            if (_closed) return;
            if (_connection is null) { ConnectionLabel.Text = "尚未配置"; return; }
            Address.Text = _connection.BaseUri.AbsoluteUri;
            await ValidateAsync(token);
            await ReadCatalogAsync(new(), token);
        });
    }
    private async void ConnectClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        SeerrConnection next;
        try { next = await SeerrClient.LoginAsync(AccountId, Address.Text, UserName.Text, Password.Password,
            LoginType.SelectedIndex == 1, _account.BaseUri.AbsoluteUri, token); }
        finally { Password.Password = ""; }
        token.ThrowIfCancellationRequested();
        await _store.SaveAsync(next, token);
        _connection = next;
        _verified = true;
        if (!_closed) { ClearCatalog(); ClearRequests(); ConnectionSettings.IsExpanded = false; ConnectionLabel.Text = $"已验证并保存：{next.UserName} · Seerr {next.Version}"; }
        await ReadCatalogAsync(new(), token);
    });
    private async Task ValidateAsync(CancellationToken token)
    {
        var connection = _connection ?? throw new InvalidOperationException("尚未保存连接。");
        if (!_closed) ConnectionLabel.Text = $"正在验证：{connection.UserName}";
        using var client = new SeerrClient(connection);
        try
        {
            var user = await client.GetCurrentUserAsync(token);
            _verified = true;
            if (!_closed) ConnectionSettings.IsExpanded = false;
            if (!_closed) ConnectionLabel.Text = $"已验证：{user.Name} · Seerr {(connection.Version.Length > 0 ? connection.Version : "版本未知")}";
        }
        catch { _verified = false; if (!_closed) ConnectionLabel.Text = $"会话未通过验证：{connection.UserName}"; throw; }
    }
    private async void TestClicked(object sender, RoutedEventArgs e) => await RunAsync(ValidateAsync);
    private async void LogoutClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        token.ThrowIfCancellationRequested(); await _store.RemoveAsync(AccountId); _connection = null;
        _verified = false;
        if (!_closed) { ClearCatalog(); ClearRequests(); ConnectionSettings.IsExpanded = true; Password.Password = ""; ConnectionLabel.Text = "已移除此账号的本地 Seerr 连接。"; }
    });
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();
    /// <summary>移除账号前先结束保存，避免关闭窗口后仍写回已经删除的会话。</summary>
    public async Task CloseForRemovalAsync()
    {
        var pending = _completion?.Task;
        Close();
        if (pending is not null) await pending;
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_closed || _operation is not null) return;
        using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _completion = completion;
        SetBusy(true); Status.IsOpen = false;
        try { await action(cancellation.Token); }
        catch (Exception error)
        {
            if (!_closed)
            {
                if (error is SeerrRequestUnconfirmedException { AuthenticationLost: true } or SeerrSessionIdentityException or HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden })
                { _verified = false; ClearCatalog(); ClearRequests(); ConnectionLabel.Text = "会话或权限已失效，请重新验证或登录。"; }
                Status.Message = error switch
                {
                    SeerrRequestUnconfirmedException { AuthenticationLost: true } => "请求可能已提交，但会话或权限已失效。请重新登录后核对我的请求，避免重复提交。",
                    SeerrRequestUnconfirmedException => "请求可能已经提交，但无法确认结果。请先刷新我的请求，避免重复提交。",
                    SeerrRequestValidationException validation => validation.Message,
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict } => "所选版本或季已有请求，请刷新作品与我的请求后核对。",
                    SeerrSessionIdentityException => "Seerr 会话用户已改变，已清除旧用户数据，请重新登录。",
                    OperationCanceledException => cancellation.IsCancellationRequested ? "操作已取消。" : "Seerr 请求超时。",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "登录失败或会话已过期，请重新登录。",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } => "Seerr 拒绝访问，请检查账号权限。",
                    HttpRequestException { StatusCode: { } code } => $"Seerr 请求失败（HTTP {(int)code}），请检查地址与服务端登录设置。",
                    HttpRequestException => "无法连接 Seerr，请检查地址和网络。",
                    ArgumentException => "请检查根地址、用户名和密码。",
                    System.Security.Cryptography.CryptographicException => "本地会话无法解密，请重新登录或移除本地连接。",
                    _ => "Seerr 响应或配置无效，本次操作未能完成。"
                };
                Status.Severity = InfoBarSeverity.Warning; Status.IsOpen = true;
            }
        }
        finally { _operation = null; _completion = null; completion.TrySetResult(); if (!_closed) SetBusy(false); }
    }
    private void SetBusy(bool busy)
    {
        Address.IsEnabled = UserName.IsEnabled = Password.IsEnabled = LoginType.IsEnabled = ConnectButton.IsEnabled = LogoutButton.IsEnabled = !busy;
        TestButton.IsEnabled = !busy && _connection is not null;
        CatalogControls.IsEnabled = CatalogList.IsEnabled = !busy && _verified;
        RequestControls.IsEnabled = RequestList.IsEnabled = !busy && _verified;
        RequestPrevious.IsEnabled = !busy && _verified && _requests is { Start: > 0 };
        RequestNext.IsEnabled = !busy && _verified && _requests?.HasNext == true;
        CatalogBack.IsEnabled = !busy && _verified && _catalogHistory.Count > 0;
        PreviousPage.IsEnabled = !busy && _verified && _catalogPage is { Page: > 1 };
        NextPage.IsEnabled = !busy && _verified && _catalogPage?.HasNext == true;
        StudiosToggle.IsEnabled = NetworksToggle.IsEnabled = !busy && _displayLoaded;
        ReloadDisplayPreferences.IsEnabled = !busy;
        ApplyBrandDisplay();
        Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
