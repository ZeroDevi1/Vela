using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private bool _controlsLocked;
    private readonly Button _unlockControls = new() { Content = "解锁控制（L / Esc）", Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16) };

    private void SetControlsLocked(bool locked)
    {
        if (locked && (_closed || !_loaded || _failed)) return;
        _controlsLocked = locked;
        _unlockControls.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        _position.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        if (_transportControls is { } controls) controls.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        if (!_closed)
        {
            if (locked) _unlockControls.Focus(FocusState.Programmatic);
            else _videoInput.Focus(FocusState.Programmatic);
        }
    }
}
