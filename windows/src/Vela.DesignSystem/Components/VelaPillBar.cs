using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Vela.DesignSystem;

/// <summary>
/// Fluent 2 磨砂分段胶囊控件：替代传统细下划线 SelectorBar，提供更柔和、立体的桌面端分段切换体验
/// （呼应 Apple / Android Vela 的胶囊分段语义，同时严格沿用 WinUI 3 玻璃描边与 GPU 弹簧动效）。
/// </summary>
public sealed partial class VelaPillBar<T> : Grid where T : notnull
{
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly List<(T Value, Button Button, TextBlock Label)> _entries = [];
    private T _selected;

    public VelaPillBar(IEnumerable<(T Value, string Label)> items, T selected, Action<T> onSelected)
    {
        _selected = selected;
        CornerRadius = new CornerRadius(18);
        Padding = new Thickness(3);
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_row);

        foreach (var (value, text) in items)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Button
            {
                Style = VelaStyles.SubtleButton,
                CornerRadius = new CornerRadius(15),
                Height = 30,
                Padding = new Thickness(14, 0, 14, 0),
                BorderThickness = new Thickness(1),
                Content = label
            };
            AutomationProperties.SetName(button, text);
            VelaMotion.AttachPressSpring(button);
            var captured = value;
            button.Click += (_, _) =>
            {
                if (EqualityComparer<T>.Default.Equals(_selected, captured)) return;
                _selected = captured;
                ApplyVisuals();
                onSelected(captured);
            };
            _entries.Add((value, button, label));
            _row.Children.Add(button);
        }

        ApplyVisuals();
        ActualThemeChanged += (_, _) => ApplyVisuals();
    }

    private void ApplyVisuals()
    {
        var isLight = ActualTheme == ElementTheme.Light;
        Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x10, 0x0B, 0x16, 0x2C)
            : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1C, 0x0B, 0x16, 0x2C)
            : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

        var activeBg = new SolidColorBrush(isLight
            ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x36, 0x64, 0xB5, 0xF6));
        var activeBorder = new SolidColorBrush(isLight
            ? Color.FromArgb(0x26, 0x15, 0x65, 0xC0)
            : Color.FromArgb(0x55, 0x64, 0xB5, 0xF6));
        var activeFg = new SolidColorBrush(isLight
            ? Color.FromArgb(0xFF, 0x15, 0x65, 0xC0)
            : Colors.White);
        var inactiveFg = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);

        foreach (var (value, button, label) in _entries)
        {
            var isCurrent = EqualityComparer<T>.Default.Equals(value, _selected);
            button.Background = isCurrent ? activeBg : transparent;
            button.BorderBrush = isCurrent ? activeBorder : transparent;
            label.Foreground = isCurrent ? activeFg : inactiveFg;
            label.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
