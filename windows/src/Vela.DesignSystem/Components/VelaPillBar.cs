using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Vela.DesignSystem;

/// <summary>
/// Fluent 2 磨砂分段胶囊控件：替代传统细下划线 SelectorBar，提供更柔和、立体的桌面端分段切换体验
/// （呼应 Apple / Android Vela 的胶囊分段语义，同时严格沿用 WinUI 3 玻璃描边与 GPU 弹簧动效）。
/// 选项超出可用宽度时自动启用横向滚动、两侧翻页箭头、滚轮横向滚动与选中项自动滚入视野。
/// </summary>
public sealed partial class VelaPillBar<T> : Grid where T : notnull
{
    private readonly StackPanel _row = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 2,
        Background = new SolidColorBrush(Colors.Transparent)
    };
    private readonly ScrollViewer _scroller = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsHorizontalScrollChainingEnabled = false,
        IsVerticalScrollChainingEnabled = true
    };
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly List<(T Value, Button Button, TextBlock Label)> _entries = [];
    private T _selected;
    private double? _pendingScrollOffset;
    private bool _needsInitialScroll = true;

    public VelaPillBar(IEnumerable<(T Value, string Label)> items, T selected, Action<T> onSelected)
    {
        _selected = selected;
        CornerRadius = new CornerRadius(18);
        Padding = new Thickness(3);
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;

        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _prevButton = CreateScrollButton("\uE76B", "向前滚动", -1);
        _nextButton = CreateScrollButton("\uE76C", "向后滚动", 1);
        _scroller.Content = _row;

        Grid.SetColumn(_prevButton, 0);
        Grid.SetColumn(_scroller, 1);
        Grid.SetColumn(_nextButton, 2);
        Children.Add(_prevButton);
        Children.Add(_scroller);
        Children.Add(_nextButton);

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
                ScrollSelectedIntoView(animate: true);
                onSelected(captured);
            };
            _entries.Add((value, button, label));
            _row.Children.Add(button);
        }

        // 在内容层先拦截普通竖向滚轮转为横向滚动，避免被内部 ScrollViewer 吞掉或把外层页面带偏。
        _row.PointerWheelChanged += HandlePointerWheel;
        PointerWheelChanged += HandlePointerWheel;
        SizeChanged += (_, _) => UpdateScrollState();
        _row.SizeChanged += (_, _) => UpdateScrollState();
        _scroller.SizeChanged += (_, _) =>
        {
            _pendingScrollOffset = null;
            UpdateScrollState();
        };
        _scroller.ViewChanged += (_, args) =>
        {
            if (!args.IsIntermediate) _pendingScrollOffset = null;
            UpdateScrollButtons();
        };
        Loaded += (_, _) => UpdateScrollState();

        ApplyVisuals();
        ActualThemeChanged += (_, _) => ApplyVisuals();
    }

    private Button CreateScrollButton(string glyph, string name, int direction)
    {
        var button = new Button
        {
            Style = VelaStyles.SubtleButton,
            Width = 28,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            IsTabStop = false,
            Content = new FontIcon { Glyph = glyph, FontSize = 11 }
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        VelaMotion.AttachPressSpring(button);
        button.Click += (_, _) => ScrollBy(direction * Math.Max(_scroller.ViewportWidth * 0.75, 160));
        return button;
    }

    private void HandlePointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_scroller.ScrollableWidth <= 1) return;
        var props = e.GetCurrentPoint(this).Properties;
        // 原生横向滚轮与触控板横向双指滑动直接交由 ScrollViewer 平滑处理。
        if (props.IsHorizontalMouseWheel) return;
        ScrollBy(-props.MouseWheelDelta * 1.5);
        e.Handled = true;
    }

    private void ScrollBy(double delta)
    {
        if (_scroller.ScrollableWidth <= 1) return;
        var baseOffset = _pendingScrollOffset ?? _scroller.HorizontalOffset;
        var target = Math.Clamp(baseOffset + delta, 0, _scroller.ScrollableWidth);
        if (Math.Abs(target - _scroller.HorizontalOffset) < 0.5)
        {
            _pendingScrollOffset = null;
            return;
        }
        _pendingScrollOffset = target;
        _scroller.ChangeView(target, null, null);
    }

    private void UpdateScrollState()
    {
        var chromeWidth = Padding.Left + Padding.Right + BorderThickness.Left + BorderThickness.Right;
        var innerWidth = ActualWidth - chromeWidth;
        if (innerWidth <= 0 || _row.ActualWidth <= 0) return;

        // 用总内容宽与外框内宽比较，不依赖箭头自身显隐，避免临界宽度下布局振荡。
        var needsScroll = _row.ActualWidth > innerWidth + 1;
        var targetVisibility = needsScroll ? Visibility.Visible : Visibility.Collapsed;
        var visibilityChanged = _prevButton.Visibility != targetVisibility;
        if (visibilityChanged)
        {
            _prevButton.Visibility = targetVisibility;
            _nextButton.Visibility = targetVisibility;
            _scroller.Margin = needsScroll ? new Thickness(2, 0, 2, 0) : new Thickness(0);
        }

        _scroller.HorizontalScrollMode = needsScroll ? ScrollMode.Enabled : ScrollMode.Disabled;
        _scroller.IsVerticalScrollChainingEnabled = !needsScroll;
        UpdateScrollButtons();

        // 箭头刚切换显隐时，等下一轮 _scroller.SizeChanged 得到扣除箭头后的最终 ViewportWidth 再居中选中项。
        if (!visibilityChanged && _needsInitialScroll && needsScroll && _scroller.ScrollableWidth > 1 && _scroller.ViewportWidth > 0)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_needsInitialScroll && ScrollSelectedIntoView(animate: false))
                {
                    _needsInitialScroll = false;
                }
            });
        }
    }

    private void UpdateScrollButtons()
    {
        if (_prevButton.Visibility != Visibility.Visible) return;
        var canPrev = _scroller.HorizontalOffset > 1;
        var canNext = _scroller.HorizontalOffset < _scroller.ScrollableWidth - 1;
        _prevButton.IsEnabled = canPrev;
        _prevButton.Opacity = canPrev ? 1 : 0.35;
        _nextButton.IsEnabled = canNext;
        _nextButton.Opacity = canNext ? 1 : 0.35;
    }

    private bool ScrollSelectedIntoView(bool animate)
    {
        if (_scroller.ScrollableWidth <= 1 || _scroller.ViewportWidth <= 0) return false;
        var current = _entries.FirstOrDefault(entry => EqualityComparer<T>.Default.Equals(entry.Value, _selected));
        if (current.Button is not { ActualWidth: > 0 } button) return false;
        try
        {
            var origin = button.TransformToVisual(_row).TransformPoint(new Point(0, 0));
            var target = Math.Clamp(
                origin.X + button.ActualWidth / 2 - _scroller.ViewportWidth / 2,
                0,
                _scroller.ScrollableWidth);
            if (Math.Abs(target - _scroller.HorizontalOffset) < 0.5)
            {
                _pendingScrollOffset = null;
                return true;
            }
            _pendingScrollOffset = animate ? target : null;
            return _scroller.ChangeView(target, null, null, disableAnimation: !animate);
        }
        catch (ArgumentException)
        {
            // 元素尚未挂入同一可视化树时忽略，待后续布局回调再定位。
            return false;
        }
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

        _prevButton.Foreground = inactiveFg;
        _nextButton.Foreground = inactiveFg;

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
