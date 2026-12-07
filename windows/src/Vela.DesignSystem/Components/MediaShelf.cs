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
/// 横向滚动的分区：标题（右侧可放「查看全部」入口）+ 一行卡片（<see cref="HorizontalPager"/>）。
/// </summary>
public sealed partial class MediaShelf : StackPanel
{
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

        var repeater = new ItemsRepeater
        {
            ItemsSource = cards, ItemTemplate = new MediaCardFactory(), Margin = new Thickness(margin, 0, margin, 0),
            Layout = new StackLayout { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM }
        };
        // 卡片宽度以数据里的宽度为目标，按分区自身的宽度调整到「整数张 + 半张」；同一分区的卡片等宽，取第一张的宽度。
        if (cards.Count > 0)
        {
            CardSizing.Track(repeater, this, viewport => CardSizing.PeekWidth(viewport, margin, cards[0].Width, VelaTheme.SpacingM, cards.Count));
        }
        // 箭头对准卡片画面中部，扣除卡片下方的标题文字高度。
        Children.Add(new HorizontalPager(repeater, arrowBottomInset: 28));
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
