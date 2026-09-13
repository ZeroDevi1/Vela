using Microsoft.UI.Xaml;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private bool _controlsLocked;

    private void LockControlsClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode) return;
        SetControlsLocked(true);
    }

    private void UnlockControlsClicked(object sender, RoutedEventArgs e) => SetControlsLocked(false);

    private void SetControlsLocked(bool locked)
    {
        EndHoldSpeed();
        if (locked && (_closed || !_loaded)) return;
        _seekTimer.Stop();
        StopPreview();
        _controlsLocked = locked;
        UnlockControlsButton.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        if (locked)
        {
            TransportPanel.Visibility = PlayerHeading.Visibility = SkipSegmentButton.Visibility = Visibility.Collapsed;
            UnlockControlsButton.Focus(FocusState.Programmatic);
        }
        else
        {
            RevealPlayerChrome();
            if (!_closed) VideoInteraction.Focus(FocusState.Programmatic);
        }
    }
}
