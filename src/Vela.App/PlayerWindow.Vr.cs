using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前引擎已应用的 VR shader 文件；新媒体引擎不继承此路径。</summary>
    private string? _vrShader;
    /// <summary>本窗口生成的 shader 文件，关闭且引擎释放后逐个删除。</summary>
    private readonly List<string> _vrFiles = [];
    /// <summary>当前选择的投影，null 表示尚未选择。</summary>
    private VrProjection? _vrProjection;
    /// <summary>当前水平朝向，单位度。</summary>
    private double _vrYaw;
    /// <summary>当前垂直朝向，单位度。</summary>
    private double _vrPitch;
    /// <summary>当前输出视场角，范围 40–120°。</summary>
    private double _vrFov = 90;
    /// <summary>当前 VR 设置及 shader 写入任务，关闭时取消对话框并等待文件写入退出。</summary>
    private Task _vrTask = Task.CompletedTask;

    /// <summary>以原生对话框选择源投影并调整视角，明确应用或关闭 GPU 展平。</summary>
    /// <param name="sender">VRTo2D 按钮。</param>
    /// <param name="e">用户点击事件。</param>
    private async void VrClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (!_vrTask.IsCompleted) return;
        _vrTask = ConfigureVrAsync();
        await _vrTask;
    }

    /// <summary>执行单次 VR 编辑，关闭窗口时通过生命周期取消并结束所有文件访问。</summary>
    /// <returns>设置应用、取消或错误展示后完成。</returns>
    private async Task ConfigureVrAsync()
    {
        var player = _player;
        if (!_loaded || _closed || _switchingEpisode || player is null) return;
        try
        {
            var projection = new ComboBox { Header = "源投影", ItemsSource = VrProjection.Presets, DisplayMemberPath = "Name",
                SelectedItem = _vrProjection, PlaceholderText = "选择视频实际投影格式" };
            var yaw = VrNumber("水平朝向（度）", _vrYaw, -180, 180);
            var pitch = VrNumber("垂直朝向（度）", _vrPitch, -90, 90);
            var fov = VrNumber("视场角（度）", _vrFov, 40, 120);
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(projection); panel.Children.Add(yaw); panel.Children.Add(pitch); panel.Children.Add(fov);
            panel.Children.Add(new TextBlock { Text = "180° 和鱼眼投影的水平范围为 ±90°；左右/上下格式取左眼/上眼。", TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "VRTo2D", Content = panel,
                PrimaryButtonText = "应用", SecondaryButtonText = "关闭展平", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
            projection.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = projection.SelectedItem is VrProjection;
            dialog.IsPrimaryButtonEnabled = projection.SelectedItem is VrProjection;
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            var result = await dialog.ShowAsync();
            if (_closed || !ReferenceEquals(player, _player) || result == ContentDialogResult.None) return;
            if (result == ContentDialogResult.Secondary)
            {
                if (_vrShader is not null) player.Command("change-list", "glsl-shaders", "remove", _vrShader);
                _vrShader = null;
                return;
            }
            var selected = projection.SelectedItem as VrProjection ?? throw new InvalidOperationException("尚未选择源投影。");
            var shader = selected.CreateShader(yaw.Value, pitch.Value, fov.Value);
            // 数值写入受控模板，不接收任意 shader/路径输入；独立文件名使 MPV 重新编译新视角。
            var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "shaders");
            System.IO.Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(directory, Guid.NewGuid().ToString("N") + ".glsl");
            _vrFiles.Add(path);
            await System.IO.File.WriteAllTextAsync(path, shader, _lifetime.Token);
            if (_closed || !ReferenceEquals(player, _player)) return;
            if (_vrShader is not null) player.Command("change-list", "glsl-shaders", "remove", _vrShader);
            player.Command("change-list", "glsl-shaders", "append", path);
            _vrShader = path;
            _vrProjection = selected;
            _vrYaw = yaw.Value; _vrPitch = pitch.Value; _vrFov = fov.Value;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>构建限定角度输入，不允许输入值直接拼入 shader。</summary>
    /// <param name="label">标题及角度单位。</param>
    /// <param name="value">当前角度。</param>
    /// <param name="minimum">最小角度。</param>
    /// <param name="maximum">最大角度。</param>
    /// <returns>采用 5° 步长的输入控件，提交时还需领域校验。</returns>
    private static NumberBox VrNumber(string label, double value, double minimum, double maximum) => new()
    {
        Header = label, Value = value, Minimum = minimum, Maximum = maximum, SmallChange = 5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
    };

    /// <summary>引擎完全释放后删除本窗口生成的 shader 文件；失败由关闭流程明确报告。</summary>
    private void DeleteVrFiles()
    {
        foreach (var path in _vrFiles) System.IO.File.Delete(path);
        _vrFiles.Clear();
    }
}
