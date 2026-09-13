using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private bool _subtitleStyleDialogOpen;
    private IReadOnlyDictionary<string, string>? _subtitleStyle;

    private async void SubtitleAdjustClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _player is null || _subtitleStyleDialogOpen || _playbackSettingsBusy || _qualityDialogOpen) return;
        _subtitleStyleDialogOpen = true;
        _playbackSettingsBusy = true;
        var player = _player;
        Dictionary<string, string>? original = null;
        var previewed = false;
        var committed = false;
        try
        {
            string[] properties = ["sub-delay", "sub-scale", "sub-pos", "sub-font-size", "sub-outline-size", "sub-shadow-offset",
                "sub-color", "sub-back-color", "sub-outline-color", "sub-border-style", "sub-ass-override"];
            original = properties.ToDictionary(name => name, name => player.GetText(name) ?? throw new InvalidDataException("字幕属性不可读。"));
            var inputs = new Dictionary<string, NumberBox>
            {
                ["sub-delay"] = SubtitleNumber("延迟（秒，正数延后）", "sub-delay", -10, 10, 0.1),
                ["sub-scale"] = SubtitleNumber("文字缩放", "sub-scale", 0.25, 5, 0.1),
                ["sub-pos"] = SubtitleNumber("垂直位置（%，100 为底部）", "sub-pos", 0, 100, 1),
                ["sub-font-size"] = SubtitleNumber("字号（按画面高度缩放）", "sub-font-size", 8, 120, 1),
                ["sub-outline-size"] = SubtitleNumber("边缘宽度", "sub-outline-size", 0, 10, 0.1),
                ["sub-shadow-offset"] = SubtitleNumber("阴影偏移", "sub-shadow-offset", 0, 10, 0.1)
            };
            var content = new StackPanel { Spacing = 12 };
            foreach (var input in inputs.Values) content.Children.Add(input);
            var colors = new Dictionary<string, ColorPicker>();
            foreach (var (name, label) in new[] { ("sub-color", "文字颜色与透明度"), ("sub-back-color", "背景 / 阴影颜色与透明度"),
                ("sub-outline-color", "边缘颜色与透明度") })
            {
                var hex = original[name];
                if (hex.Length != 9 || hex[0] != '#' || !uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
                    throw new InvalidDataException("字幕颜色格式不可识别。");
                var picker = new ColorPicker { IsAlphaEnabled = true, Color = Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb) };
                colors.Add(name, picker);
                content.Children.Add(new Expander { Header = label, Content = picker, HorizontalAlignment = HorizontalAlignment.Stretch });
            }
            string[] styleValues = ["outline-and-shadow", "opaque-box", "background-box"];
            var styleIndex = Array.IndexOf(styleValues, original["sub-border-style"]);
            if (styleIndex < 0) throw new InvalidDataException("字幕边缘模式不可识别。");
            var style = new ComboBox { Header = "背景绘制", ItemsSource = new[] { "描边和阴影", "逐行色块（边缘颜色）", "整段背景色块" }, SelectedIndex = styleIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
            var ass = new CheckBox { Content = "覆盖 ASS 内嵌样式", IsChecked = original["sub-ass-override"] == "force" };
            content.Children.Add(style); content.Children.Add(ass);
            content.Children.Add(new TextBlock { Text = "颜色和透明度在展开项内调整，背景与阴影共用颜色。图形字幕不支持文字样式；ASS 内嵌样式仅在选择覆盖后统一替换。预览直接应用到当前画面，取消恢复原设置；应用后保存到本机，下次播放继续使用。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
            Dictionary<string, string> Selection()
            {
                if (inputs.Values.Any(input => !double.IsFinite(input.Value) || input.Value < input.Minimum || input.Value > input.Maximum) || style.SelectedIndex < 0)
                    throw new ArgumentException("字幕设置超出允许范围。");
                var result = inputs.ToDictionary(entry => entry.Key, entry => entry.Value.Value.ToString(CultureInfo.InvariantCulture));
                foreach (var (name, picker) in colors)
                {
                    var color = picker.Color;
                    result[name] = $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
                }
                result["sub-border-style"] = styleValues[style.SelectedIndex];
                result["sub-ass-override"] = ass.IsChecked == true ? "force" : original["sub-ass-override"] == "force" ? "no" : original["sub-ass-override"];
                return result;
            }
            void Apply(IReadOnlyDictionary<string, string> values)
            {
                foreach (var (name, value) in values) player.Command("set", name, value);
            }
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            var preview = new Button { Content = "预览到当前画面" };
            preview.Click += (_, _) =>
            {
                if (_closed || !_loaded || _switchingEpisode || !ReferenceEquals(player, _player)) return;
                try
                {
                    var values = Selection();
                    previewed = true;
                    Apply(values);
                    feedback.Text = "预览已应用，取消将恢复原设置。";
                }
                catch (Exception error) { feedback.Text = $"预览未能完整应用（{error.GetType().Name}）；取消可恢复原设置。"; }
            };
            content.Children.Add(preview); content.Children.Add(feedback);
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "字幕调整",
                Content = new ScrollViewer { Content = content, MaxHeight = 480 }, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || !_loaded || _switchingEpisode || !ReferenceEquals(player, _player)) return;
            var selected = Selection();
            previewed = true;
            Apply(selected);
            await _playbackPreferences.UpdateAsync(current => current with { SubtitleStyle = selected });
            _subtitleStyle = selected;
            committed = true;
            if (!_closed && _loaded && !ReferenceEquals(player, _player)) ApplySubtitleStyle();
        }
        catch (Exception error) { ShowQueueStatus(committed ? $"字幕偏好已保存，但当前画面更新失败（{error.GetType().Name}）。" : $"字幕设置未能应用或保存（{error.GetType().Name}）。", InfoBarSeverity.Warning); }
        finally
        {
            if (previewed && !committed && original is not null && !_closed && ReferenceEquals(player, _player))
            {
                try { foreach (var (name, value) in original) player.Command("set", name, value); }
                catch (Exception error) { ShowFailure(error); }
            }
            _subtitleStyleDialogOpen = false;
            _playbackSettingsBusy = false;
        }
    }

    private void ApplySubtitleStyle()
    {
        if (_player is null || _subtitleStyle is null) return;
        foreach (var (name, value) in _subtitleStyle) _player.Command("set", name, value);
    }
}
