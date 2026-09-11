using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>展示引擎实际输入、输出与解码信息，不把请求模式当作显示器已经生效。</summary>
    /// <param name="sender">输出信息按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OutputInformationClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || _player is null || _switchingEpisode) return;
        try
        {
            var values = _player.ReadCapabilities();
            // 固定白名单不包含播放 URL、认证头或媒体路径；未知属性明确显示为不可用。
            ShowQueueStatus(string.Join(Environment.NewLine, values.Select(pair => $"{pair.Key}: {pair.Value ?? "不可用"}")) +
                Environment.NewLine + "以上为播放器参数，显示器实际 HDR / DV 输出需单独验证。", InfoBarSeverity.Informational);
        }
        catch (Exception error) { ShowQueueStatus($"无法读取输出信息（{error.GetType().Name}）。", InfoBarSeverity.Error); }
    }
}
