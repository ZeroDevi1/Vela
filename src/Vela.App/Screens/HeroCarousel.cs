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
/// 首页轮播，两种样式（「海报」/「背景图」偏好）：
/// 海报——一行竖版海报卡，一屏多张，自由横向滚动；
/// 背景图——16:9 大图逐张翻页，宽版式铺满宽度，否则每张约占 80% 宽、露出相邻卡，下方的页码点
/// （<see cref="PipsPager"/>）与滚动位置双向同步。
/// 两种样式的高度都受窗口高度约束，使首屏能露出轮播下面的分区。
/// 每张显示图片、Logo（没有时为标题）与「★ 评分 · 年份 · 类型 · 分级」。8 秒自动前进一张，到末尾回到第一张；
/// 指针悬停时暂停。离开界面树后停止计时；系统关闭动画效果时不自动前进。
/// </summary>
internal sealed partial class HeroCarousel : Grid
{
    /// <summary>自动翻页间隔，与 macOS 版一致。</summary>
    private static readonly TimeSpan AutoAdvance = TimeSpan.FromSeconds(8);
    /// <summary>海报卡高度占窗口高度的比例及上下限（有效像素）。经验值：常见窗口高度下首屏还能露出下一个分区的卡片。</summary>
    private const double PosterHeightFraction = 0.5, PosterMinHeight = 240, PosterMaxHeight = 560;
    /// <summary>背景图样式的高度上限占窗口高度的比例，取值理由同上。</summary>
    private const double BackdropHeightFraction = 0.55;

    private readonly StackPanel _track = new() { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingM };
    private readonly HorizontalPager _pager;
    private readonly DispatcherTimer _timer = new() { Interval = AutoAdvance };
    private readonly PipsPager _pips = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, VelaTheme.SpacingXS, 0, 0) };
    /// <summary>系统「动画效果」是否开启；关闭时不自动翻页，翻页不带过渡。创建时读取一次。</summary>
    private readonly bool _animationsEnabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    /// <summary>代码正在按滚动位置更新页码点，忽略由此触发的 SelectedIndexChanged。</summary>
    private bool _syncingPips;
    /// <summary>海报样式；否则为背景图样式。</summary>
    private readonly bool _poster;
    /// <summary>背景图样式下是否铺满宽度（宽版式）。</summary>
    private readonly bool _immersive;
    private readonly double _heightScale;
    /// <summary>页面左右边距；海报样式的首尾卡片与之对齐。</summary>
    private readonly double _margin;
    private bool _pointerOver;
    /// <summary>已订阅 Changed（窗口尺寸变化）的界面根；未加载时为 null。</summary>
    private XamlRoot? _root;

    private ScrollViewer Scroller => _pager.Scroller;

    public HeroCarousel(AppModel app, IReadOnlyList<MediaItem> items, Action<MediaItem> open)
    {
        _poster = app.LibraryPreferences.HeroStyle == ArtworkStyle.Poster;
        _immersive = !_poster && app.Layout.IsWide();
        _heightScale = app.LibraryPreferences.HeroSize.Scale();
        _margin = app.Layout.PageMargin();
        foreach (var item in items) _track.Children.Add(Card(app, item, open, _poster));
        _pager = new HorizontalPager(_track);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(_pager);
        if (!_poster)
        {
            Scroller.HorizontalSnapPointsType = SnapPointsType.MandatorySingle;
            Scroller.HorizontalSnapPointsAlignment = SnapPointsAlignment.Center;
        }
        if (!_poster && items.Count > 1)
        {
            _pips.NumberOfPages = items.Count;
            Grid.SetRow(_pips, 1);
            Children.Add(_pips);
            _pips.SelectedIndexChanged += (sender, _) =>
            {
                if (!_syncingPips) ScrollTo(sender.SelectedPageIndex);
            };
            Scroller.ViewChanged += (_, _) => SyncPips();
        }

        SizeChanged += (_, _) => Arrange();
        PointerEntered += (_, _) => _pointerOver = true;
        PointerExited += (_, _) => _pointerOver = false;
        _timer.Tick += (_, _) => Advance();
        Loaded += (_, _) =>
        {
            // 窗口只改变高度时本控件的宽度不变，不触发 SizeChanged，须另行监听。
            _root = XamlRoot;
            if (_root is not null) _root.Changed += OnRootChanged;
            Arrange();
            if (_animationsEnabled) _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            if (_root is not null) _root.Changed -= OnRootChanged;
            _root = null;
            _timer.Stop();
        };
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Arrange();

    /// <summary>按可用宽度与窗口高度确定卡片尺寸和两端留白。</summary>
    private void Arrange()
    {
        var width = ActualWidth;
        // 尚未加载（无界面根）时不排版，Loaded 时会再排一次。
        if (width <= 0 || XamlRoot is not { Size.Height: > 0 and var windowHeight }) return;
        double cardWidth, height, side;
        if (_poster)
        {
            height = Math.Round(Math.Clamp(windowHeight * PosterHeightFraction, PosterMinHeight, PosterMaxHeight) * _heightScale);
            cardWidth = Math.Round(height * 2 / 3);
            side = _margin;
        }
        else
        {
            var maxHeight = windowHeight * BackdropHeightFraction;
            if (_immersive)
            {
                cardWidth = width;
                height = Math.Min(Math.Min(width * 0.42, 620), maxHeight) * _heightScale;
            }
            else
            {
                // 保持 16:9：高度受限时卡片随之变窄，露出更多相邻卡。
                height = Math.Min(Math.Min(width * 0.8, 1100) * 9 / 16, maxHeight) * _heightScale;
                cardWidth = Math.Round(height * 16 / 9);
            }
            // 两端留白使第一张与最后一张也能居中。
            side = (width - cardWidth) / 2;
        }
        _track.Padding = new Thickness(side, 0, side, 0);
        foreach (var card in _track.Children.OfType<FrameworkElement>())
        {
            card.Width = cardWidth;
            card.Height = height;
        }
        // 背景图样式的箭头逐张翻页；海报样式按可见宽度翻一屏。
        _pager.PageStep = _poster ? null : cardWidth + _track.Spacing;
    }

    /// <summary>相邻两张卡片的滚动距离；尚未布局时为 0。</summary>
    private double Step => _track.Children.Count > 0 && ((FrameworkElement)_track.Children[0]).Width is > 0 and var width ? width + _track.Spacing : 0;

    /// <summary>背景图样式下当前居中的卡片序号。</summary>
    private int CurrentIndex => Step > 0 ? Math.Clamp((int)Math.Round(Scroller.HorizontalOffset / Step), 0, _track.Children.Count - 1) : 0;

    private void ScrollTo(int index)
    {
        if (Step > 0) Scroller.ChangeView(index * Step, null, null, disableAnimation: !_animationsEnabled);
    }

    private void SyncPips()
    {
        var index = CurrentIndex;
        if (_pips.SelectedPageIndex == index) return;
        _syncingPips = true;
        _pips.SelectedPageIndex = index;
        _syncingPips = false;
    }

    /// <summary>自动前进一张；已到末尾（或全部可见）时回到开头。</summary>
    private void Advance()
    {
        if (_pointerOver || _track.Children.Count <= 1 || Scroller.ViewportWidth <= 0 || Step <= 0) return;
        var atEnd = Scroller.HorizontalOffset >= Scroller.ScrollableWidth - 1;
        Scroller.ChangeView(atEnd ? 0 : Scroller.HorizontalOffset + Step, null, null, disableAnimation: !_animationsEnabled);
    }

    /// <param name="poster">true 用竖版海报图、文字居中；false 用背景图、文字居左。</param>
    private static Button Card(AppModel app, MediaItem item, Action<MediaItem> open, bool poster)
    {
        var client = app.Client(item.ServerId);
        var pixelWidth = poster ? 600 : 1600;
        var picture = new RemoteImage("")
        {
            Source = client?.ImageUrl(item, poster ? MediaImageKind.Primary : MediaImageKind.Backdrop, pixelWidth), DecodePixelWidth = pixelWidth
        };
        var scrim = new Border { Background = VelaStyles.BottomScrim(poster ? 0.5 : 0.35, 0xCC) };
        var alignment = poster ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        // 文字压在遮罩上，固定取深色主题的前景色。
        var info = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(poster ? VelaTheme.SpacingM : VelaTheme.SpacingXL), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = alignment, RequestedTheme = ElementTheme.Dark
        };
        if (client?.LogoUrl(item, 480) is { } logoUrl)
        {
            info.Children.Add(new RemoteImage("")
            {
                Source = logoUrl, Stretch = Stretch.Uniform, Height = poster ? 56 : 72, MaxWidth = poster ? 200 : 320, HorizontalAlignment = alignment,
                Background = new SolidColorBrush(Colors.Transparent)
            });
        }
        else
        {
            var title = VelaStyles.SingleLine(item.Name, poster ? VelaStyles.Subtitle : VelaStyles.Title);
            title.HorizontalAlignment = alignment;
            info.Children.Add(title);
        }
        var meta = VelaStyles.SingleLine(Meta(item), poster ? VelaStyles.CaptionSecondary : VelaStyles.BodySecondary);
        meta.HorizontalAlignment = alignment;
        info.Children.Add(meta);

        var card = new Button
        {
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(VelaTheme.CardRadius),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new Grid { CornerRadius = new CornerRadius(VelaTheme.CardRadius), Children = { picture, scrim, info } }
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
