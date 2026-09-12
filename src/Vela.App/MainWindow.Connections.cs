using Microsoft.UI.Xaml;

namespace Vela.App;

public sealed partial class MainWindow
{
    private SeerrWindow? _seerrWindow;
    private async void SeerrClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.Controls.MenuFlyoutItem { Tag: Vela.Domain.ServerAccount selected } || _closed) return;
        if (_seerrWindow?.AccountId == selected.Id) { _seerrWindow.Activate(); return; }
        await RunAsync(async token =>
        {
            var account = await RequireStore().GetAsync(selected.Id);
            token.ThrowIfCancellationRequested();
            var window = new SeerrWindow(account, Root.ActualTheme, RequireStore(), OpenSeerrResourceAsync);
            window.Closed += (_, _) => { if (ReferenceEquals(_seerrWindow, window)) _seerrWindow = null; };
            _seerrWindow?.Close(); _seerrWindow = window; window.Activate();
        });
    }
    private TraktWindow? _traktWindow;
    private void TraktClicked(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (_traktWindow is null)
        {
            var window = new TraktWindow(Root.ActualTheme, title => OpenExternalSearchAsync(new ExternalSearchCard(title)));
            window.Closed += (_, _) => { if (ReferenceEquals(_traktWindow, window)) _traktWindow = null; };
            _traktWindow = window;
        }
        _traktWindow.Activate();
    }
    private void MoviePilotClicked(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (_moviePilotWindow is null)
        {
            var window = new MoviePilotWindow(Root.ActualTheme, RequireStore(), OpenCatalogResourceAsync);
            window.Closed += (_, _) => { if (ReferenceEquals(_moviePilotWindow, window)) _moviePilotWindow = null; };
            _moviePilotWindow = window;
        }
        _moviePilotWindow.Activate();
    }
}
