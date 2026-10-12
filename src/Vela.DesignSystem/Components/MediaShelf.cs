using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Vela.DesignSystem;

/// <summary>把 <see cref="MediaCardData"/> 渲染为可复用的 <see cref="MediaCard"/>，供 <see cref="ItemsRepeater"/> 虚拟化使用。</summary>
public sealed partial class MediaCardFactory : IElementFactory
{
    private readonly Stack<MediaCard> _pool = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var card = _pool.Count > 0 ? _pool.Pop() : new MediaCard();
        card.Data = args.Data as MediaCardData;
        return card;
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        if (args.Element is MediaCard card) _pool.Push(card);
    }
}

/// <summary>
/// 横向滚动的分区：标题（右侧可放「查看全部」入口）+ 一行卡片。指针悬停时两侧出现翻页箭头，按可见宽度翻页；
/// 键盘用 Tab / 方向键在卡片间移动。
/// </summary>
public sealed partial class MediaShelf : StackPanel
{
    private readonly ScrollViewer _scroller = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Button _previous = PagingButton("", "向前翻页", HorizontalAlignment.Left);
    private readonly Button _next = PagingButton("", "向后翻页", HorizontalAlignment.Right);
    private bool _pointerOver;

    /// <param name="margin">页面左右边距；标题与首尾卡片都与之对齐。</param>
    /// <param name="accessory">标题右侧的附件（数量、箭头等）；null 为没有。</param>
    public MediaShelf(string title, IReadOnlyList<MediaCardData> cards, double margin, UIElement? accessory = null)
    {
        Spacing = VelaTheme.SpacingS;
        var header = new Grid { Margin = new Thickness(margin, 0, margin, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = VelaStyles.SingleLine(title, VelaStyles.Subtitle);
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        header.Children.Add(heading);
        if (accessory is FrameworkElement element)
        {
            Grid.SetColumn(element, 1);
            header.Children.Add(element);
        }
        Children.Add(header);

        _scroller.Content = new ItemsRepeater
        {
            ItemsSource = cards, ItemTemplate = new MediaCardFactory(), Margin = new Thickness(margin, 0, margin, 0),
            Layout = new StackLayout { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM }
        };
        var row = new Grid { Children = { _scroller, _previous, _next } };
        Children.Add(row);

        _previous.Click += (_, _) => Page(-1);
        _next.Click += (_, _) => Page(1);
        _scroller.ViewChanged += (_, _) => UpdatePagingButtons();
        _scroller.SizeChanged += (_, _) => UpdatePagingButtons();
        row.PointerEntered += (_, _) => SetPointerOver(true);
        row.PointerExited += (_, _) => SetPointerOver(false);
    }

    private void SetPointerOver(bool value)
    {
        _pointerOver = value;
        UpdatePagingButtons();
    }

    /// <summary>向前 / 向后翻一屏（留出一点重叠，便于认出上一屏的最后一张）。</summary>
    private void Page(int direction)
    {
        var step = Math.Max(_scroller.ViewportWidth - 80, 120);
        _scroller.ChangeView(_scroller.HorizontalOffset + direction * step, null, null);
    }

    /// <summary>只在指针悬停且该方向还能滚动时显示箭头。</summary>
    private void UpdatePagingButtons()
    {
        _previous.Visibility = _pointerOver && _scroller.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = _pointerOver && _scroller.HorizontalOffset < _scroller.ScrollableWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Button PagingButton(string glyph, string name, HorizontalAlignment alignment)
    {
        // 箭头压在卡片画面上，用实色底的浮层按钮保证在任意海报上可见。
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Style = VelaStyles.OverlayButton, Width = 32, Height = 32, Padding = new Thickness(0),
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 28), Visibility = Visibility.Collapsed, IsTabStop = false
        };
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>分区标题右侧的「数量 ›」或「→」，查看全部的入口。</summary>
    /// <param name="count">总数；null 时只显示箭头。</param>
    public static Button ViewAllButton(int? count, Action open)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (count is { } value) content.Children.Add(VelaStyles.SingleLine(value.ToString("N0"), VelaStyles.BodySecondary));
        content.Children.Add(new FontIcon { Glyph = count is null ? "" : "", FontSize = 12, Opacity = 0.7 });
        var button = new Button { Content = content, Style = VelaStyles.SubtleButton, Padding = new Thickness(8, 4, 8, 4) };
        AutomationProperties.SetName(button, count is { } total ? $"查看全部 {total} 项" : "查看全部");
        button.Click += (_, _) => open();
        return button;
    }
}
