using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

internal static class MonitorBrightnessDialog
{
    // 关闭只取消尚未提交的交互；已提交的设备调用结束后再释放物理句柄。
    public static async Task<double?> ShowAsync(Window owner, FrameworkElement root, CancellationToken token)
    {
        var window = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        using var session = await Task.Run(() => MonitorBrightnessSession.Open(window));
        token.ThrowIfCancellationRequested();
        var choice = new ComboBox { Header = "窗口所在显示器", ItemsSource = session.Devices, DisplayMemberPath = "Name", HorizontalAlignment = HorizontalAlignment.Stretch };
        var value = new Slider { Header = "显示器亮度（%）", Minimum = 0, Maximum = 100, StepFrequency = 1 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(choice); panel.Children.Add(value); panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "点击应用后调整显示器本身，影响该屏幕上的所有应用。取消不修改亮度；显示器菜单也可调整。窗口移到其他屏幕后请重新打开此面板。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        var dialog = new ContentDialog { XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme, Title = "显示器亮度",
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, root.ActualHeight - 200) }, PrimaryButtonText = "应用", CloseButtonText = "取消" };
        choice.SelectionChanged += (_, _) =>
        {
            var device = choice.SelectedItem as MonitorBrightnessSession.Device;
            value.IsEnabled = dialog.IsPrimaryButtonEnabled = device?.Supported == true;
            value.Visibility = device?.Supported == true ? Visibility.Visible : Visibility.Collapsed;
            value.Value = device?.Percent ?? 0;
            status.Text = device?.UnavailableReason ?? "已读取设备亮度。此设置独立于视频画面亮度。";
        };
        choice.SelectedItem = session.Devices.FirstOrDefault(device => device.Supported) ?? session.Devices.First();
        using var cancellation = token.Register(() => root.DispatcherQueue.TryEnqueue(dialog.Hide));
        var result = await dialog.ShowAsync();
        token.ThrowIfCancellationRequested();
        if (result != ContentDialogResult.Primary) return null;
        var selected = (MonitorBrightnessSession.Device)choice.SelectedItem;
        var percent = value.Value;
        var actual = await Task.Run(() => selected.SetPercent(percent));
        return actual;
    }
}
