using Microsoft.UI.Xaml;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>当前书籍阅读窗口；账号切换不改变它的认证身份。</summary>
    private ReaderWindow? _readerWindow;

    /// <summary>为所选书籍建立独占客户端并打开原生阅读窗口。</summary>
    /// <param name="sender">详情阅读按钮。</param>
    /// <param name="e">用户点击事件。</param>
    private async void ReadClicked(object sender, RoutedEventArgs e)
    {
        if (_detailItem is not { Type: "Book" } item || _account is not { } account) return;
        await RunAsync(async token =>
        {
            var accessToken = await RequireStore().ReadTokenAsync(account.Id);
            token.ThrowIfCancellationRequested();
            var client = new MediaServerClient(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, accessToken);
            try
            {
                var window = new ReaderWindow(client, item, account.Id);
                window.Closed += (_, _) => { if (ReferenceEquals(_readerWindow, window)) _readerWindow = null; };
                _readerWindow?.Close();
                _readerWindow = window;
                window.Activate();
            }
            catch { client.Dispose(); throw; }
        });
    }
}
