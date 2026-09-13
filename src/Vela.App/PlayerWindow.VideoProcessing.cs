using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private VideoProcessingSettings _videoProcessing = new();

    private void ApplyVideoProcessing()
    {
        if (_player is null || _item.Type is "Audio" or "AudioBook") return;
        foreach (var (name, value) in _videoProcessing.CreateOptions()) _player.Command("set", name, value);
        ApplyMotionSettings();
    }

    private void ApplyMotionSettings()
    {
        if (_player is null || _item.Type is "Audio" or "AudioBook") return;
        var speed = Convert.ToDouble(SpeedChoice.SelectedItem ?? "1", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (name, value) in _videoProcessing.CreateMotionOptions(speed)) _player.Command("set", name, value);
    }

    private async void VideoProcessingClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _player is null || _playbackSettingsBusy || _qualityDialogOpen || _item.Type is "Audio" or "AudioBook") return;
        _playbackSettingsBusy = true;
        var player = _player;
        var previous = _videoProcessing;
        var applied = false;
        var saved = false;
        try
        {
            string[] upscalers = ["bilinear", "spline36", "lanczos", "ewa_lanczos"];
            string[] downscalers = ["hermite", "mitchell", "catmull_rom", "lanczos"];
            var upscale = new ComboBox { Header = "放大滤镜", ItemsSource = upscalers, SelectedItem = previous.UpscaleFilter, HorizontalAlignment = HorizontalAlignment.Stretch };
            var downscale = new ComboBox { Header = "缩小滤镜", ItemsSource = downscalers, SelectedItem = previous.DownscaleFilter, HorizontalAlignment = HorizontalAlignment.Stretch };
            var deband = new CheckBox { Content = "启用去色带", IsChecked = previous.Deband };
            var smooth = new CheckBox { Content = "平滑运动", IsChecked = previous.SmoothMotion };
            var dynamicPeak = new CheckBox { Content = "自动检测 HDR 动态峰值", IsChecked = previous.DynamicPeak };
            var brightness = new NumberBox { Header = "画面亮度（−100～100，0 为原始画面）", Minimum = -100, Maximum = 100, SmallChange = 5,
                Value = previous.Brightness, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            var content = new StackPanel { Spacing = 16 };
            content.Children.Add(upscale); content.Children.Add(downscale); content.Children.Add(deband);
            content.Children.Add(smooth);
            content.Children.Add(dynamicPeak);
            content.Children.Add(new TextBlock { Text = "用于 HDR 色调映射；开启后由引擎按 GPU 能力自动检测，关闭后使用内容元数据。此选项不代表显示器已输出 HDR。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(brightness);
            content.Children.Add(new TextBlock { Text = "亮度只调整视频画面；显示器亮度请在 Windows 设置或显示器菜单中调整。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(new TextBlock { Text = "平滑运动使用显示器同步与插值；常规倍速超过 1.01 倍时关闭，恢复正常速度后重新启用。按住 H 临时倍速保持原同步模式。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            content.Children.Add(new TextBlock { Text = "滤镜只在画面缩放时影响显示；去色带可减轻渐变中的条纹，可能增加显卡负载。设置保存到本机，正常与离线播放均沿用。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "视频处理",
                Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(120, Root.ActualHeight - 200) }, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _switchingEpisode || !ReferenceEquals(player, _player)) return;
            if (!double.IsFinite(brightness.Value) || brightness.Value != Math.Truncate(brightness.Value) || brightness.Value is < -100 or > 100)
                throw new ArgumentException("画面亮度必须为 −100～100 的整数。");
            var selected = new VideoProcessingSettings((string)upscale.SelectedItem, (string)downscale.SelectedItem, deband.IsChecked == true, smooth.IsChecked == true, (int)brightness.Value, dynamicPeak.IsChecked == true);
            var speed = Convert.ToDouble(SpeedChoice.SelectedItem ?? "1", System.Globalization.CultureInfo.InvariantCulture);
            var options = selected.CreateOptions().Concat(selected.CreateMotionOptions(speed));
            applied = true;
            foreach (var (name, value) in options) player.Command("set", name, value);
            await _playbackPreferences.UpdateAsync(current => current with { VideoProcessing = selected });
            _videoProcessing = selected;
            saved = true;
            if (!_closed && !ReferenceEquals(player, _player)) ApplyVideoProcessing();
            else if (!_closed) ApplyMotionSettings();
            ShowQueueStatus("视频处理设置已保存。", InfoBarSeverity.Informational);
        }
        catch (Exception error)
        {
            if (applied && !saved && !_closed && ReferenceEquals(player, _player))
            {
                try
                {
                    var speed = Convert.ToDouble(SpeedChoice.SelectedItem ?? "1", System.Globalization.CultureInfo.InvariantCulture);
                    foreach (var (name, value) in previous.CreateOptions().Concat(previous.CreateMotionOptions(speed))) player.Command("set", name, value);
                }
                catch (Exception restoreError) { ShowFailure(restoreError); return; }
            }
            ShowQueueStatus(saved ? $"视频处理设置已保存，但当前会话更新失败（{error.GetType().Name}）。" : $"视频处理设置未能应用或保存（{error.GetType().Name}），仍使用原设置。", InfoBarSeverity.Warning);
        }
        finally { _playbackSettingsBusy = false; }
    }
}
