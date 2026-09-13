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
            content.Children.Add(new TextBlock { Text = $"当前版本：{_source.Name}", TextWrapping = TextWrapping.Wrap });
            if (_item.Metadata.Versions.FirstOrDefault(version => version.Id == _source.Id) is { } version)
            {
                content.Children.Add(new TextBlock { Text = $"源容器：{(string.IsNullOrWhiteSpace(version.Container) ? "未知" : version.Container)}"
                    + (version.BitRate is > 0 ? $" · 源码率 {version.BitRate.Value / 1_000_000d:0.##} Mbps" : ""), TextWrapping = TextWrapping.Wrap });
                var video = version.Streams.FirstOrDefault(stream => stream.Type == "Video");
                if (video?.Width is > 0 && video.Height is > 0)
                    content.Children.Add(new TextBlock { Text = $"源分辨率：{video.Width} × {video.Height}"
                        + (video.FrameRate is > 0 ? $" · {video.FrameRate:0.###} fps" : ""), TextWrapping = TextWrapping.Wrap });
            }
            content.Children.Add(new TextBlock { Text = "会话播放方式：" + _client.GetPlaybackMethod(_offer, _source), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = _offer.VideoRequest.MaxBitrate is { } bitrate ? $"请求码率上限：{bitrate / 1_000_000d:0.##} Mbps" : "请求码率上限：不限制", TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = $"播放倍速：{_player.GetText("speed") ?? "不可用"}×", TextWrapping = TextWrapping.Wrap });
            UpdateCacheStatus();
            content.Children.Add(new TextBlock { Text = CacheStatus.Text + $"\n前向上限 {_cacheMiB} MiB / {_cacheSeconds} 秒 · 回退上限 {_cacheMiB / 4} MiB", TextWrapping = TextWrapping.Wrap });
            foreach (var pair in values)
            {
                var row = new Grid { ColumnSpacing = 24 };
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = PlaybackInformationLabel(pair.Key), Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
                var value = new TextBlock { Text = pair.Value ?? "不可用", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                content.Children.Add(row);
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "媒体信息", CloseButtonText = "关闭",
                Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(120, Root.ActualHeight - 200) }
            };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            await dialog.ShowAsync();
        }
        catch (Exception error) { ShowQueueStatus($"无法读取输出信息（{error.GetType().Name}）。", InfoBarSeverity.Error); }
    }

    private static string PlaybackInformationLabel(string name) => name switch
    {
        "mpv-version" => "播放器引擎", "ffmpeg-version" => "解码组件", "current-vo" => "视频输出后端",
        "video-format" => "视频格式", "video-codec" => "视频解码器", "hwdec-current" => "硬件解码",
        "video-params/pixelformat" => "源像素格式", "video-params/primaries" => "源色彩基色", "video-params/gamma" => "源传递函数",
        "video-target-params/primaries" => "引擎输出基色", "video-target-params/gamma" => "引擎输出传递函数",
        "audio-codec-name" => "音频编码", "audio-out-params/format" => "音频输出格式", "audio-out-params/channels" => "音频输出声道",
        "aid" => "当前音轨编号", "sid" => "当前字幕编号", _ => name
    };
}
