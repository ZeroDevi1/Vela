using System.Globalization;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private void SeekRelative(int seconds)
    {
        if (_closed || _failed || !_loaded || _player is null) return;
        if (_player.GetText("seekable") != "yes" ||
            !double.TryParse(_player.GetText("duration"), CultureInfo.InvariantCulture, out var duration) || !double.IsFinite(duration) || duration <= 0)
        {
            _status.Message = "当前文件尚不可定位。";
            _status.Severity = InfoBarSeverity.Informational;
            _status.IsOpen = true;
            return;
        }
        var position = _player.GetPosition();
        if (position is null || !double.IsFinite(position.Value) || position < 0) throw new InvalidDataException("无法读取当前播放位置。");
        var target = Math.Clamp(position.Value + seconds, 0, duration);
        _player.Command("seek", target.ToString(CultureInfo.InvariantCulture), "absolute+exact");
    }
}
