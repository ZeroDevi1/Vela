using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private ServerAdminWindow? _adminWindow;
    private async void AdministrationClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: ServerAccount selected } || _closed) return;
        if (_adminWindow?.AccountId == selected.Id) { _adminWindow.Activate(); return; }
        await RunAsync(async token =>
        {
            var account = await RequireStore().GetAsync(selected.Id);
            var client = await new AccountRouteService(RequireStore()).OpenVerifiedAsync(account, await RequireStore().ReadTokenAsync(account.Id), token);
            try
            {
                token.ThrowIfCancellationRequested();
                var window = new ServerAdminWindow(account, client, Root.ActualTheme);
                window.Closed += (_, _) => { if (ReferenceEquals(_adminWindow, window)) _adminWindow = null; };
                _adminWindow?.Close(); _adminWindow = window; window.Activate();
            }
            catch { client.Dispose(); throw; }
        });
    }
}
