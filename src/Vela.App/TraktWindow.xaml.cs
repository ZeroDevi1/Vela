using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class TraktWindow : Window
{
    private readonly TraktConnectionStore _store = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "trakt.bin"));
    private readonly TraktConnectionService _service;
    private CancellationTokenSource? _operation;
    private bool _closed, _loggingOut;
    private int _generation;
    private bool _renderingScrobble;
    private async void ScrobbleToggled(object sender, RoutedEventArgs e)
    {
        if (_renderingScrobble) return;
        var enabled = ScrobbleToggle.IsOn;
        await RunAsync(async token =>
        {
            await _service.SetScrobblingAsync(enabled, token);
            ShowStatus(enabled ? "已启用，从下次视频播放或切集开始上报。" : "已关闭后续播放上报；已发送的记录保留。", InfoBarSeverity.Success);
        });
    }
    public TraktWindow(ElementTheme theme, Func<Vela.Domain.CatalogTitle, Task> openCatalog)
    {
        _openCatalog = openCatalog;
        _service = new(_store); InitializeComponent(); Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico")); AppWindow.Resize(new Windows.Graphics.SizeInt32(780, 920));
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); ClientSecret.Password = ""; UserCode.Text = ""; };
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e) { Root.Loaded -= WindowLoaded; await RunAsync(RenderAsync); }
    private async void AuthorizeClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        var credentials = new TraktAppCredentials(ClientId.Text.Trim(), ClientSecret.Password.Trim(), RedirectUri.Text.Trim()); ClientSecret.Password = "";
        await _service.AuthorizeAsync(credentials, prompt =>
        {
            if (_closed || token.IsCancellationRequested) return;
            UserCode.Text = prompt.UserCode; VerificationLink.NavigateUri = prompt.VerificationUri;
            ExpiresLabel.Text = $"等待授权，最迟于 {prompt.ExpiresAt.LocalDateTime:yyyy-MM-dd HH:mm:ss} 结束。"; CodePanel.Visibility = Visibility.Visible;
        }, token);
        ShowStatus("Trakt 已授权，并已读取账号资料确认连接。", InfoBarSeverity.Success);
    });
    private async void ValidateClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    { await _service.ValidateAsync(token); ShowStatus("Trakt 连接验证成功，已按需更新令牌。", InfoBarSeverity.Success); });
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private async void LogoutClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || _loggingOut) return;
        _loggingOut = true; _generation++; _operation?.Cancel(); LogoutButton.IsEnabled = false;
        try { await _service.LogoutAsync(CancellationToken.None); await RenderAsync(CancellationToken.None); ShowStatus("已退出并清除本机 Trakt 凭据。", InfoBarSeverity.Success); }
        catch (Exception error) { ShowStatus($"本机凭据清除失败（{error.GetType().Name}），请重试。", InfoBarSeverity.Error); }
        finally { _loggingOut = false; if (!_closed) LogoutButton.IsEnabled = true; }
    }
    private async Task RenderAsync(CancellationToken token)
    {
        var state = await _store.LoadAsync(token); if (_closed) return;
        _renderingScrobble = true;
        try { ScrobbleToggle.IsOn = state.LoggedIn && state.ScrobbleGrant is not null; }
        finally { _renderingScrobble = false; }
        if (!state.LoggedIn || _activitySubject is not null && _activitySubject != state.User?.Subject) ClearActivity();
        ClientId.Text = state.Credentials?.ClientId ?? ""; RedirectUri.Text = state.Credentials?.RedirectUri ?? "urn:ietf:wg:oauth:2.0:oob";
        ConnectionLabel.Text = state.RefreshPending ? "上次续期结果未确认，请重新授权；不会重用旧刷新令牌。" : state.LoggedIn
            ? $"已保存账号：{state.User!.UserName} · 令牌到期：{state.Tokens!.ExpiresAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}"
                + (state.RetryAt is { } retry && retry > DateTimeOffset.UtcNow ? $" · 续期需等待至 {retry.LocalDateTime:HH:mm:ss}" : "")
            : "尚未授权";
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_closed || _operation is not null || _loggingOut) return;
        var generation = _generation; using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        SetBusy(true); Status.IsOpen = false;
        try { await action(cancellation.Token); }
        catch (Exception error)
        {
            if (!_closed && generation == _generation) ShowStatus(error switch
            {
                OperationCanceledException => cancellation.IsCancellationRequested ? "操作已取消。" : "会话已变化或请求超时，请重试。",
                TimeoutException => error.Message,
                TraktHttpException { Status: 404 } => "设备码无效，请重新授权。",
                TraktHttpException { Status: 409 } => "设备码已被使用，请重新授权。",
                TraktHttpException { Status: 410 } => "设备码已过期，请重新授权。",
                TraktHttpException { Status: 418 } => "你已在 Trakt 拒绝本次授权。",
                TraktHttpException { Status: 429 } rate => $"Trakt 要求稍后重试{(rate.RetryAfter is { } wait ? $"（至少 {Math.Ceiling(wait.TotalSeconds)} 秒）" : "")}。",
                TraktHttpException { Status: 400 or 401 } => "Trakt 拒绝授权或续期，请检查应用配置并重新授权。",
                HttpRequestException => "无法连接 Trakt，请检查网络后重试。",
                InvalidOperationException => error.Message,
                ArgumentException => "请检查 Client ID、Client Secret 和 Redirect URI。",
                _ => $"Trakt 操作失败（{error.GetType().Name}）。如续期结果未确认，请重新授权。"
            }, InfoBarSeverity.Warning);
        }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                CodePanel.Visibility = Visibility.Collapsed; UserCode.Text = ""; VerificationLink.NavigateUri = null; ClientSecret.Password = "";
                try { await RenderAsync(CancellationToken.None); } catch (Exception) { ConnectionLabel.Text = "本机 Trakt 配置无法读取，可退出清除后重新授权。"; }
                SetBusy(false);
            }
        }
    }
    private void SetBusy(bool busy)
    {
        ClientId.IsEnabled = ClientSecret.IsEnabled = RedirectUri.IsEnabled = AuthorizeButton.IsEnabled = ValidateButton.IsEnabled = !busy;
        ActivityKind.IsEnabled = ActivityRefresh.IsEnabled = ActivityRows.IsEnabled = !busy;
        ScrobbleToggle.IsEnabled = !busy;
        ActivityPrevious.IsEnabled = !busy && _activity is { Page: > 1 }; ActivityNext.IsEnabled = !busy && _activity?.HasNext == true;
        Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowStatus(string message, InfoBarSeverity severity) { if (_closed) return; Status.Message = message; Status.Severity = severity; Status.IsOpen = true; }
}
