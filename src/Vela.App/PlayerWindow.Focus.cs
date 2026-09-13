namespace Vela.App;

public sealed partial class PlayerWindow
{
    private bool _focusSuspended;
    private long _focusRevision;

    private void AcquirePlaybackFocus()
    {
        var retained = PlaybackFocus.Owns(this) && !_focusSuspended;
        PlaybackFocus.Acquire(this, SuspendForOtherPlayback);
        if (!retained) Interlocked.Increment(ref _focusRevision);
        _focusSuspended = false;
        UpdateSystemMedia();
    }

    private void SuspendForOtherPlayback()
    {
        _player?.Command("set", "pause", "yes");
        EndHoldSpeed();
        Interlocked.Increment(ref _focusRevision);
        _focusSuspended = true;
        _paused = true;
        _reportState.RequestProgress();
        UpdateSystemMedia();
    }
}
