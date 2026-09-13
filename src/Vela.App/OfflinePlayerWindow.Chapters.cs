using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class OfflinePlayerWindow
{
    private void ChaptersClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || _failed || !_loaded || _controlsLocked || _player is null) return;
        try
        {
            using var chapters = JsonDocument.Parse(_player.GetText("chapter-list")
                ?? throw new InvalidDataException("无法读取章节列表。"));
            var flyout = new MenuFlyout();
            var index = 0;
            foreach (var chapter in chapters.RootElement.EnumerateArray())
            {
                index++;
                var seconds = chapter.GetProperty("time").GetDouble();
                if (!double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
                    throw new InvalidDataException("章节时间无效。");
                var title = chapter.TryGetProperty("title", out var label) && label.ValueKind == JsonValueKind.String ? label.GetString() : null;
                if (string.IsNullOrWhiteSpace(title)) title = $"章节 {index}";
                var time = TimeSpan.FromSeconds(seconds);
                var choice = new MenuFlyoutItem
                {
                    Text = $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00} · {title}",
                    Tag = seconds,
                    IsEnabled = _player.GetText("seekable") == "yes"
                };
                choice.Click += ChapterSelected;
                flyout.Items.Add(choice);
            }
            if (index == 0) flyout.Items.Add(new MenuFlyoutItem { Text = "此媒体没有容器章节", IsEnabled = false });
            flyout.ShowAt((FrameworkElement)sender);
        }
        catch { ShowChapterFailure("读取本地媒体章节失败，播放仍可继续。"); }
    }

    private void ChapterSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || _failed || !_loaded || _controlsLocked || _player is null) return;
        try
        {
            if (_player.GetText("seekable") != "yes" ||
                !double.TryParse(_player.GetText("duration"), CultureInfo.InvariantCulture, out var duration) || !double.IsFinite(duration) || duration <= 0)
            {
                ShowChapterFailure("当前文件尚不可定位。");
                return;
            }
            var seconds = (double)((MenuFlyoutItem)sender).Tag;
            if (!double.IsFinite(seconds) || seconds < 0) throw new InvalidDataException("章节时间无效。");
            _player.Command("seek", Math.Min(seconds, duration).ToString(CultureInfo.InvariantCulture), "absolute+exact");
        }
        catch { ShowChapterFailure("跳转本地媒体章节失败，播放仍可继续。"); }
    }

    private void ShowChapterFailure(string message)
    {
        _status.Message = message;
        _status.Severity = InfoBarSeverity.Warning;
        _status.IsOpen = true;
    }
}
