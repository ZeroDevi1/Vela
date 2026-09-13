using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private void LoginMethodChanged(object sender, SelectionChangedEventArgs e) => UpdateLoginMethod();

    private void UpdateLoginMethod()
    {
        // XAML 初始化时，前面的下拉框可能先于后续控件触发事件。
        if (LoginMethod is null || QuickConnectOption is null || PasswordFields is null || QuickConnectPanel is null) return;
        QuickConnectOption.IsEnabled = ServerType.SelectedIndex == 0;
        if (!QuickConnectOption.IsEnabled && LoginMethod.SelectedIndex == 1) LoginMethod.SelectedIndex = 0;
        var quick = LoginMethod.SelectedIndex == 1;
        PasswordFields.Visibility = quick ? Visibility.Collapsed : Visibility.Visible;
        QuickConnectPanel.Visibility = quick ? Visibility.Visible : Visibility.Collapsed;
        LoginDialog.PrimaryButtonText = quick ? InterfaceText("PairCode", "获取配对码") : InterfaceText("SignIn", "登录");
        if (quick) Password.Password = "";
    }

    /// <summary>只显示用户配对码；每三秒读取授权状态，关闭弹窗取消等待，最多等待两分钟。</summary>
    private async Task<(ServerAccount Account, string Token)> PairQuickConnectAsync(MediaServerClient login,
        ServerIdentity identity, CancellationToken token)
    {
        if (!await login.IsQuickConnectEnabledAsync(token)) throw new NotSupportedException();
        using var challenge = await login.InitiateQuickConnectAsync(token);
        token.ThrowIfCancellationRequested();
        QuickConnectCode.Text = challenge.Code;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(challenge.WaitUntil - DateTimeOffset.UtcNow);
        try
        {
            while (true)
            {
                QuickConnectWait.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    InterfaceText("PairWait", "等待其他设备授权，还剩 {0} 秒。"), Math.Max(0, (int)(challenge.WaitUntil - DateTimeOffset.UtcNow).TotalSeconds));
                await Task.Delay(TimeSpan.FromSeconds(3), deadline.Token);
                if (await login.IsQuickConnectAuthorizedAsync(challenge, deadline.Token)) break;
            }
            QuickConnectWait.Text = InterfaceText("PairAuthorized", "已授权，正在登录…");
            return await login.LoginWithQuickConnectAsync(identity, challenge, AccountNote.Text, PrivateAccount.IsChecked == true, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("配对等待结束。");
        }
    }
}
