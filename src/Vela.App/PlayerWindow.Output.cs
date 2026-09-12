using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>展示引擎实际输入、输出与解码信息，不把请求模式当作显示器已经生效。</summary>
    /// <param name="sender">输出信息按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OutputInformationClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || _player is null || _switchingEpisode) return;
        try
        {
            var values = _player.ReadCapabilities();
            // 固定白名单不包含播放 URL、认证头或媒体路径；未知属性明确显示为不可用。
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = "会话播放方式：" + _client.GetPlaybackMethod(_offer, _source), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = _offer.VideoRequest.MaxBitrate is { } bitrate ? $"请求码率上限：{bitrate / 1_000_000d:0.##} Mbps" : "请求码率上限：不限制", TextWrapping = TextWrapping.Wrap });
            foreach (var pair in values)
            {
                var row = new Grid { ColumnSpacing = 24 };
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = pair.Key, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
                var value = new TextBlock { Text = pair.Value ?? "不可用", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                content.Children.Add(row);
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "播放信息", CloseButtonText = "关闭",
                Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(120, Root.ActualHeight - 200) }
            };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            await dialog.ShowAsync();
        }
        catch (Exception error) { ShowQueueStatus($"无法读取输出信息（{error.GetType().Name}）。", InfoBarSeverity.Error); }
    }
}
