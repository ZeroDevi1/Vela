using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Vela.DesignSystem;

/// <summary>
/// 嵌在纵向页面里的横向滚动区的滚轮规则：普通滚轮交给外层页面纵向滚动，按住 Shift 或横向滚轮才横向滚动；
/// 触摸、触控笔平移不受影响。
/// </summary>
public static class HorizontalScroll
{
    /// <summary>建立只横向滚动、并应用上述滚轮规则的滚动区。</summary>
    /// <param name="scrollBar">横向滚动条的显示方式。</param>
    /// <param name="padding">内容四周的留白，随内容滚动。</param>
    public static ScrollViewer Create(UIElement content, ScrollBarVisibility scrollBar, Thickness padding = default)
    {
        var scroller = new ScrollViewer
        {
            Content = content, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = scrollBar,
            VerticalScrollMode = ScrollMode.Disabled, Padding = padding
        };
        PassWheelToPage(scroller, content);
        return scroller;
    }

    /// <summary>为只横向滚动的 <paramref name="scroller"/> 应用上述规则。</summary>
    /// <param name="content"><paramref name="scroller"/> 的内容根元素；滚轮事件须先经过它再到达 <paramref name="scroller"/>。</param>
    public static void PassWheelToPage(ScrollViewer scroller, UIElement content)
    {
        // ScrollViewer 在纵向不可滚时会把滚轮当作横向滚动并吞掉事件。事件自内容冒泡到 ScrollViewer 的类处理器之前，
        // 先临时关闭横向滚动，使其不处理、事件继续冒泡到外层页面。
        content.PointerWheelChanged += (_, e) =>
        {
            var horizontal = e.GetCurrentPoint(null).Properties.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
            scroller.HorizontalScrollMode = horizontal ? ScrollMode.Enabled : ScrollMode.Disabled;
        };
        // 类处理器之后（实例处理器晚于类处理器）立即恢复，否则触摸平移会一直失效。
        scroller.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((_, _) => scroller.HorizontalScrollMode = ScrollMode.Enabled),
            handledEventsToo: true);
    }
}

/// <summary>
/// 一行横向滚动的内容：指针悬停时两侧出现翻页箭头，滚轮规则见 <see cref="HorizontalScroll"/>。
/// 键盘用 Tab / 方向键在内容间移动。
/// </summary>
public sealed partial class HorizontalPager : Grid
{
    private readonly Button _previous = PagingButton("", "向前翻页", HorizontalAlignment.Left);
    private readonly Button _next = PagingButton("", "向后翻页", HorizontalAlignment.Right);
    private bool _pointerOver;

    /// <summary>承载内容的滚动区；调用方可读取位置、设置吸附点或调用 <see cref="ScrollViewer.ChangeView(double?, double?, float?)"/>。</summary>
    public ScrollViewer Scroller { get; } = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    /// <summary>箭头每次滚动的距离（有效像素）；null 时按可见宽度翻一屏。</summary>
    public double? PageStep { get; set; }

    /// <param name="arrowBottomInset">箭头垂直居中时扣除的底部高度（例如卡片下方的文字），使箭头对准画面中部。</param>
    public HorizontalPager(UIElement content, double arrowBottomInset = 0)
    {
        Scroller.Content = content;
        HorizontalScroll.PassWheelToPage(Scroller, content);
        _previous.Margin = _next.Margin = new Thickness(8, 0, 8, arrowBottomInset);
        Children.Add(Scroller);
        Children.Add(_previous);
        Children.Add(_next);

        _previous.Click += (_, _) => Page(-1);
        _next.Click += (_, _) => Page(1);
        Scroller.ViewChanged += (_, _) => UpdatePagingButtons();
        Scroller.SizeChanged += (_, _) => UpdatePagingButtons();
        PointerEntered += (_, _) => SetPointerOver(true);
        PointerExited += (_, _) => SetPointerOver(false);
    }

    private void SetPointerOver(bool value)
    {
        _pointerOver = value;
        UpdatePagingButtons();
    }

    /// <summary>向前 / 向后翻页；按可见宽度翻页时留出一点重叠，便于认出上一屏的最后一张。</summary>
    private void Page(int direction)
    {
        var step = PageStep ?? Math.Max(Scroller.ViewportWidth - 80, 120);
        Scroller.ChangeView(Scroller.HorizontalOffset + direction * step, null, null);
    }

    /// <summary>只在指针悬停且该方向还能滚动时显示箭头。</summary>
    private void UpdatePagingButtons()
    {
        _previous.Visibility = _pointerOver && Scroller.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = _pointerOver && Scroller.HorizontalOffset < Scroller.ScrollableWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Button PagingButton(string glyph, string name, HorizontalAlignment alignment)
    {
        // 箭头压在卡片画面上，用实色底的浮层按钮保证在任意海报上可见。
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Style = VelaStyles.OverlayButton, Width = 32, Height = 32, Padding = new Thickness(0),
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, IsTabStop = false
        };
        AutomationProperties.SetName(button, name);
        return button;
    }
}
