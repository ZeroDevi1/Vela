using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private void ShowTracks(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _failed || _controlsLocked || _player is null) return;
        try
        {
            using var json = JsonDocument.Parse(_player.GetText("track-list")
                ?? throw new InvalidDataException("无法读取轨道。"));
            var menu = new MenuFlyout();
            foreach (var type in new[] { "audio", "sub" })
            {
                var group = new MenuFlyoutSubItem { Text = type == "audio" ? "音轨" : "字幕" };
                var property = type == "audio" ? "aid" : "sid";
                var current = _player.GetText(property);
                void Add(string label, string id)
                {
                    var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = current == id };
                    item.Click += (_, _) => SelectTrack(property, id);
                    group.Items.Add(item);
                }
                Add(type == "audio" ? "关闭音轨" : "关闭字幕", "no");
                foreach (var track in json.RootElement.EnumerateArray().Where(track => track.GetProperty("type").GetString() == type))
                {
                    var id = track.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
                    var label = PlayerTrackLabel.Create(id, key => track.TryGetProperty(key, out var value)
                        ? value.ValueKind switch
                        {
                            JsonValueKind.String => value.GetString(),
                            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                            _ => null
                        } : null);
                    Add(label, id);
                }
                if (group.Items.Count == 1) group.Items.Add(new MenuFlyoutItem { Text = type == "audio" ? "没有音轨" : "没有字幕轨道", IsEnabled = false });
                menu.Items.Add(group);
            }
            menu.ShowAt((FrameworkElement)sender);
        }
        catch { ShowTrackFailure("读取本地媒体轨道失败，播放仍可继续。"); }
    }

    private void SelectTrack(string property, string id)
    {
        if (_closed || !_loaded || _failed || _controlsLocked || _player is null) return;
        try
        {
            _player.Command("set", property, id);
            if (_player.GetText(property) != id) throw new InvalidDataException("播放器未确认轨道切换。");
        }
        catch { ShowTrackFailure("轨道切换未获播放器确认，请重新打开菜单查看当前选择。播放仍可继续。"); }
    }

    private void ShowTrackFailure(string message)
    {
        _status.Message = message;
        _status.Severity = InfoBarSeverity.Warning;
        _status.IsOpen = true;
    }
}
