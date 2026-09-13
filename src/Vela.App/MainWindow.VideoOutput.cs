using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private readonly PlaybackPreferencesStore _videoOutputPreferences = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "playback-cache.json"));

    private async Task LoadVideoOutputPreferencesAsync(CancellationToken token)
    {
        var preferences = await _videoOutputPreferences.LoadAsync();
        token.ThrowIfCancellationRequested();
        if (_closed) return;
        var output = preferences.VideoOutput ?? new();
        OutputModeChoice.SelectedIndex = (int)output.Mode;
        ToneMappingChoice.SelectedItem = output.ToneMapping;
        OutputLevelsChoice.SelectedIndex = output.OutputLevels switch { "full" => 1, "limited" => 2, _ => 0 };
    }

    private async void SaveVideoOutputClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var selected = ReadVideoOutputSelection();
            selected.CreateOptions();
            await _videoOutputPreferences.UpdateAsync(current => current with { VideoOutput = selected });
            if (_closed) return;
            Status.Title = InterfaceText("OutputSaved", "色彩输出默认值已保存");
            Status.Message = InterfaceText("OutputSavedHint", "下次打开在线或离线视频时生效；当前播放会话保持原配置。");
            Status.Severity = InfoBarSeverity.Success;
            Status.IsOpen = true;
        });
    }

    private VideoOutputSettings ReadVideoOutputSelection() => new((VideoOutputMode)OutputModeChoice.SelectedIndex,
        (string)ToneMappingChoice.SelectedItem, (string)((ComboBoxItem)OutputLevelsChoice.SelectedItem).Tag);
}
