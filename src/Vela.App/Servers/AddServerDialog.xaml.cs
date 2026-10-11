using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Data;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 添加服务器：地址 + 用户名 + 密码，或 Quick Connect 配对（只需地址）。地址可省略协议与 <c>/emby</c> 后缀，由探测逻辑补全。
/// 登录成功后写入 <see cref="ServerStore"/> 并关闭；失败时保持打开并显示原因。
/// </summary>
public sealed partial class AddServerDialog : ContentDialog
{
    /// <summary>Quick Connect 配对码的等待上限；超过后需要重新获取配对码。</summary>
    private static readonly TimeSpan QuickConnectTimeout = TimeSpan.FromMinutes(2);

    private readonly AppModel _model;
    /// <summary>进行中的登录 / 配对的取消源；对话框关闭时取消。</summary>
    private CancellationTokenSource? _operation;

    public AddServerDialog(AppModel model)
    {
        _model = model;
        InitializeComponent();
    }

    private bool IsBusy => _operation is not null;

    private void OnInputChanged(object sender, TextChangedEventArgs e) => UpdateButtons();

    /// <summary>用户名密码登录需要地址与用户名；Quick Connect 只需要地址。进行中时两者都禁用。</summary>
    private void UpdateButtons()
    {
        var hasAddress = !string.IsNullOrWhiteSpace(AddressBox.Text);
        IsPrimaryButtonEnabled = !IsBusy && hasAddress && !string.IsNullOrWhiteSpace(UsernameBox.Text);
        IsSecondaryButtonEnabled = !IsBusy && hasAddress;
    }

    private void SetBusy(CancellationTokenSource? operation)
    {
        _operation = operation;
        Progress.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        AddressBox.IsEnabled = UsernameBox.IsEnabled = PasswordBox.IsEnabled = !IsBusy;
        if (!IsBusy) QuickConnectPanel.Visibility = Visibility.Collapsed;
        UpdateButtons();
    }

    private void ShowError(string? message)
    {
        ErrorBar.Message = message ?? "";
        ErrorBar.IsOpen = message is not null;
    }

    private async void OnConnect(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // 登录是异步的：先阻止对话框关闭，成功后再主动关闭。
        args.Cancel = true;
        await RunAsync(token => _model.Login.LoginAsync(AddressBox.Text, UsernameBox.Text.Trim(), PasswordBox.Password, Note, token));
    }

    private async void OnQuickConnect(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await RunAsync(async token =>
        {
            var session = await _model.Login.StartQuickConnectAsync(AddressBox.Text, token);
            QuickConnectCode.Text = session.Code;
            QuickConnectPanel.Visibility = Visibility.Visible;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(QuickConnectTimeout);
            try
            {
                return await _model.Login.CompleteQuickConnectAsync(session, Note, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw ApiException.Transport("配对码已过期，请重新发起 Quick Connect");
            }
        });
    }

    private string? Note => string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();

    /// <summary>执行一次登录流程并保存结果；任何失败都显示在对话框内，不关闭。</summary>
    private async Task RunAsync(Func<CancellationToken, Task<ServerLoginService.Output>> login)
    {
        if (IsBusy) return;
        var operation = new CancellationTokenSource();
        SetBusy(operation);
        ShowError(null);
        try
        {
            var output = await login(operation.Token);
            var server = output.Server with { IsPrivate = PrivateSwitch.IsOn };
            // 与冷启动一致：私密服务器只能通过设备认证解锁；用户取消则保存为锁定状态。
            // 本机没有可用的认证方式时不保存为私密，否则这台服务器将永远无法打开。
            if (server.IsPrivate && !await _model.Privacy.UnlockAsync(server.Id) && _model.Privacy.LastError is { } reason)
            {
                ShowError($"无法启用私密服务器：{reason}");
                return;
            }
            _model.Servers.Upsert(server, output.AccessToken);
            SetBusy(null);
            Hide();
        }
        catch (OperationCanceledException)
        {
            // 对话框已关闭，无需提示。
        }
        catch (Exception error) when (error is ApiException or IOException)
        {
            ShowError(error.Message);
        }
        finally
        {
            if (_operation == operation) SetBusy(null);
            operation.Dispose();
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => _operation?.Cancel();
}
