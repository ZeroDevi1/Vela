using Microsoft.UI.Xaml;

namespace Vela.App;

public sealed partial class MoviePilotWindow
{
    private void UpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (_updatesWindow is null)
        {
            var window = new SubscriptionUpdatesWindow(Root.ActualTheme, _store, _accounts, _openResource);
            window.Closed += (_, _) => { if (ReferenceEquals(_updatesWindow, window)) _updatesWindow = null; };
            _updatesWindow = window;
        }
        _updatesWindow.Activate();
    }
}
