using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Windows.UI;

namespace Vela.App;

/// <summary>
/// 首页轮播：卡片式（每张占 80% 宽，露出相邻卡）或沉浸式大头图（「背景图」样式，铺满宽度）。
/// 每张显示背景图、Logo（没有时为标题）与「★ 评分 · 年份 · 类型 · 分级」。8 秒自动翻到下一张，
/// 到末尾回到第一张；指针悬停或用户拖动时暂停。离开界面树后停止计时。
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
    private readonly bool _immersive;
    private readonly double _heightScale;
    private bool _pointerOver;

    public HeroCarousel(AppModel app, IReadOnlyList<MediaItem> items, Action<MediaItem> open)
    {
        _immersive = app.LibraryPreferences.HeroStyle == ArtworkStyle.Backdrop && app.Layout.IsWide();
        _heightScale = app.LibraryPreferences.HeroSize.Scale();
        foreach (var item in items) _track.Children.Add(Card(app, item, open));
        _scroller.Content = _track;
        Children.Add(_scroller);

        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        PointerEntered += (_, _) => _pointerOver = true;
        PointerExited += (_, _) => _pointerOver = false;
        _timer.Tick += (_, _) => Advance();
        Loaded += (_, _) => _timer.Start();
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

    private void Advance()
    {
        if (_pointerOver || _track.Children.Count <= 1 || _scroller.ViewportWidth <= 0) return;
        var step = ((FrameworkElement)_track.Children[0]).Width + _track.Spacing;
        var next = _scroller.HorizontalOffset + step;
        _scroller.ChangeView(next > _scroller.ScrollableWidth + 1 ? 0 : next, null, null);
    }

    private static Button Card(AppModel app, MediaItem item, Action<MediaItem> open)
    {
        var client = app.Client(item.ServerId);
        var backdrop = new RemoteImage("") { Source = client?.ImageUrl(item, MediaImageKind.Backdrop, 1600), DecodePixelWidth = 1600 };
        var scrim = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.35), EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xCC, 0, 0, 0), Offset = 1 }
                }
            }
        };
        var white = new SolidColorBrush(Colors.White);
        var info = new StackPanel { Spacing = 6, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left };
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
            info.Children.Add(new TextBlock { Text = item.Name, FontSize = 28, FontWeight = FontWeights.Bold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        info.Children.Add(new TextBlock { Text = Meta(item), Foreground = white, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis });

        var card = new Button
        {
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(12),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new Grid { CornerRadius = new CornerRadius(12), Children = { backdrop, scrim, info } }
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
