using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;

namespace Vela.App;

/// <summary>
/// 首页轮播：卡片式（每张占 80% 宽，露出相邻卡）或沉浸式大头图（「背景图」样式，铺满宽度）。
/// 每张显示背景图、Logo（没有时为标题）与「★ 评分 · 年份 · 类型 · 分级」。8 秒自动翻到下一张，
/// 到末尾回到第一张；指针悬停或用户拖动时暂停。离开界面树后停止计时；系统关闭动画效果时不自动翻页。
/// 下方的页码点（<see cref="PipsPager"/>）与滚动位置双向同步。
/// </summary>
internal sealed partial class HeroCarousel : Grid
{
    /// <summary>自动翻页间隔，与 macOS 版一致。</summary>
    private static readonly TimeSpan AutoAdvance = TimeSpan.FromSeconds(8);

    private readonly ScrollViewer _scroller = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalSnapPointsType = SnapPointsType.MandatorySingle, HorizontalSnapPointsAlignment = SnapPointsAlignment.Center
    };
    private readonly StackPanel _track = new() { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM };
    private readonly DispatcherTimer _timer = new() { Interval = AutoAdvance };
    private readonly PipsPager _pips = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, VelaTheme.SpacingXS, 0, 0) };
    /// <summary>系统「动画效果」是否开启；关闭时不自动翻页，翻页不带过渡。创建时读取一次。</summary>
    private readonly bool _animationsEnabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    /// <summary>代码正在按滚动位置更新页码点，忽略由此触发的 SelectedIndexChanged。</summary>
    private bool _syncingPips;
    private readonly bool _immersive;
    private readonly double _heightScale;
    private bool _pointerOver;

    public HeroCarousel(AppModel app, IReadOnlyList<MediaItem> items, Action<MediaItem> open)
    {
        _immersive = app.LibraryPreferences.HeroStyle == ArtworkStyle.Backdrop && app.Layout.IsWide();
        _heightScale = app.LibraryPreferences.HeroSize.Scale();
        foreach (var item in items) _track.Children.Add(Card(app, item, open));
        _scroller.Content = _track;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(_scroller);
        if (items.Count > 1)
        {
            _pips.NumberOfPages = items.Count;
            Grid.SetRow(_pips, 1);
            Children.Add(_pips);
            _pips.SelectedIndexChanged += (sender, _) =>
            {
                if (!_syncingPips) ScrollTo(sender.SelectedPageIndex);
            };
            _scroller.ViewChanged += (_, _) => SyncPips();
        }

        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        PointerEntered += (_, _) => _pointerOver = true;
        PointerExited += (_, _) => _pointerOver = false;
        _timer.Tick += (_, _) => Advance();
        Loaded += (_, _) =>
        {
            if (_animationsEnabled) _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>按可用宽度确定卡片尺寸：卡片式 80% 宽、16:9；沉浸式铺满、按版式比例取高度。</summary>
    private void Arrange(double width)
    {
        if (width <= 0) return;
        var cardWidth = _immersive ? width : Math.Min(width * 0.8, 1100);
        var height = (_immersive ? Math.Min(width * 0.42, 620) : cardWidth * 9 / 16) * _heightScale;
        // 两端留白使第一张与最后一张也能居中。
        var side = (width - cardWidth) / 2;
        _track.Padding = new Thickness(side, 0, side, 0);
        foreach (var card in _track.Children.OfType<FrameworkElement>())
        {
            card.Width = cardWidth;
            card.Height = height;
        }
    }

    /// <summary>相邻两张卡片的滚动距离；尚未布局时为 0。</summary>
    private double Step => _track.Children.Count > 0 && ((FrameworkElement)_track.Children[0]).Width is > 0 and var width ? width + _track.Spacing : 0;

    /// <summary>当前居中的卡片序号。</summary>
    private int CurrentIndex => Step > 0 ? Math.Clamp((int)Math.Round(_scroller.HorizontalOffset / Step), 0, _track.Children.Count - 1) : 0;

    private void ScrollTo(int index)
    {
        if (Step > 0) _scroller.ChangeView(index * Step, null, null, disableAnimation: !_animationsEnabled);
    }

    private void SyncPips()
    {
        var index = CurrentIndex;
        if (_pips.SelectedPageIndex == index) return;
        _syncingPips = true;
        _pips.SelectedPageIndex = index;
        _syncingPips = false;
    }

    private void Advance()
    {
        if (_pointerOver || _track.Children.Count <= 1 || _scroller.ViewportWidth <= 0) return;
        ScrollTo((CurrentIndex + 1) % _track.Children.Count);
    }

    private static Button Card(AppModel app, MediaItem item, Action<MediaItem> open)
    {
        var client = app.Client(item.ServerId);
        var backdrop = new RemoteImage("") { Source = client?.ImageUrl(item, MediaImageKind.Backdrop, 1600), DecodePixelWidth = 1600 };
        var scrim = new Border { Background = VelaStyles.BottomScrim(0.35, 0xCC) };
        // 文字压在遮罩上，固定取深色主题的前景色。
        var info = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(VelaTheme.SpacingXL), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left, RequestedTheme = ElementTheme.Dark
        };
        if (client?.LogoUrl(item, 480) is { } logoUrl)
        {
            info.Children.Add(new RemoteImage("")
            {
                Source = logoUrl, Stretch = Stretch.Uniform, Height = 72, MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent)
            });
        }
        else
        {
            info.Children.Add(VelaStyles.SingleLine(item.Name, VelaStyles.Title));
        }
        info.Children.Add(VelaStyles.SingleLine(Meta(item), VelaStyles.BodySecondary));

        var card = new Button
        {
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(VelaTheme.CardRadius),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new Grid { CornerRadius = new CornerRadius(VelaTheme.CardRadius), Children = { backdrop, scrim, info } }
        };
        AutomationProperties.SetName(card, $"{item.Name}，{Meta(item)}");
        card.Click += (_, _) => open(item);
        return card;
    }

    /// <summary>「★ 7.5 · 2020 · 科幻 / 冒险 · PG-13」，缺少的部分省略。</summary>
    private static string Meta(MediaItem item)
    {
        var parts = new List<string>();
        if (item.CommunityRating is > 0 and var rating) parts.Add($"★ {rating:F1}");
        if (item.ProductionYear is { } year) parts.Add(year.ToString());
        if (item.Genres.Count > 0) parts.Add(string.Join(" / ", item.Genres.Take(2)));
        if (!string.IsNullOrEmpty(item.OfficialRating)) parts.Add(item.OfficialRating);
        return string.Join(" · ", parts);
    }
}
