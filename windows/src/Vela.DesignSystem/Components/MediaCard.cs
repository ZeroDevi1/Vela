using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Vela.DesignSystem;

/// <summary>卡片版式。</summary>
public enum MediaCardShape
{
    /// <summary>竖版海报（2:3）。</summary>
    Poster,
    /// <summary>横版（16:9），用于媒体库入口、继续观看与单集。</summary>
    Landscape
}

/// <summary>一张卡片要显示的内容，与业务模型解耦。</summary>
public sealed record MediaCardData
{
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public Uri? ImageUrl { get; init; }
    /// <summary>主图 404 或加载失败时的回退图片地址。</summary>
    public Uri? FallbackImageUrl { get; init; }
    /// <summary>观看进度 0...1；null 或 0 不显示进度条。</summary>
    public double? Progress { get; init; }
    /// <summary>横版卡右上角的角标，例如「剩余 15 分钟」。</summary>
    public string? Caption { get; init; }
    /// <summary>右上角未看集数的文字（已处理 99+）；null 不显示。</summary>
    public string? UnplayedText { get; init; }
    public bool IsPlayed { get; init; }
    public double? Rating { get; init; }
    /// <summary>大于 1 时左上角显示「N 版本」。</summary>
    public int VersionCount { get; init; } = 1;
    public MediaCardShape Shape { get; init; } = MediaCardShape.Poster;
    public double Width { get; init; } = 150;
    /// <summary>占位图标字形。</summary>
    public string PlaceholderGlyph { get; init; } = "";
    /// <summary>点按 / 回车：打开条目。</summary>
    public Action? Open { get; init; }
    /// <summary>空格与悬停「播放」按钮；null 表示不可播放，不显示播放按钮。</summary>
    public Action? Play { get; init; }
    /// <summary>是否在画面中央常驻显示直接播放按钮（对应媒体库配置「继续观看显示直接播放按钮」）。</summary>
    public bool AlwaysShowPlayButton { get; init; }
    /// <summary>右键与悬停「更多」的菜单；null 表示没有菜单。每次打开时调用，反映条目的最新状态。</summary>
    public Func<MenuFlyout>? Menu { get; init; }
}

/// <summary>海报卡的显示偏好（「媒体库配置 → 海报偏好」），由应用按偏好设置；修改后新建的卡片生效。</summary>
public static class PosterDisplayOptions
{
    public static bool TitleCentered { get; set; }
    public static bool ShowRating { get; set; } = true;
    public static bool ShowPlayedMark { get; set; } = true;
    public static bool ShowUnplayedCount { get; set; } = true;
}

/// <summary>
/// 媒体卡片：画面 + 角标 + 进度条 + 标题 / 副标题。可获得键盘焦点：回车打开、空格播放；
/// 指针悬停或获得焦点时在画面右上角显示「播放 / 更多」并给画面加描边（不缩放，布局尺寸不变）；
/// 右键、Shift+F10 与菜单键打开同一菜单。画面上的角标与按钮恒为深色遮罩上的浅色内容，与应用主题无关。
/// 通过 <see cref="Data"/> 复用到不同条目（列表虚拟化）。
/// </summary>
public sealed partial class MediaCard : Button
{
    private readonly RemoteImage _image = new();
    private readonly Grid _artwork = new() { CornerRadius = new CornerRadius(VelaTheme.CardRadius) };
    private readonly Border _progressTrack = new()
    {
        Height = 4, Margin = new Thickness(6, 0, 6, 6), VerticalAlignment = VerticalAlignment.Bottom, Style = VelaStyles.ProgressTrack
    };
    /// <summary>已播段，品牌模式下为品牌蓝胶囊渐变，跟随系统时为系统强调色。</summary>
    private readonly Border _progressFill = new() { HorizontalAlignment = HorizontalAlignment.Left, Style = VelaStyles.ProgressFill };
    private readonly Button _centerPlayButton = new()
    {
        Content = new FontIcon { Glyph = "\uF5B0", FontSize = 18 },
        Style = VelaStyles.OverlayButton, Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        RequestedTheme = ElementTheme.Dark, Visibility = Visibility.Collapsed, IsTabStop = false
    };
    /// <summary>常驻微弱顶缘反光描边，让暗色海报与深海背景之间保有精致分层。</summary>
    private readonly Border _restingBorder = new()
    {
        CornerRadius = new CornerRadius(VelaTheme.CardRadius),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
        BorderBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), Offset = 1 }
            }
        }
    };
    /// <summary>底沿轻柔渐变暗角，托起进度条与金星评分。</summary>
    private readonly Border _bottomVignette = new()
    {
        Height = 40, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0x05, 0x07, 0x0C), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(0xA6, 0x05, 0x07, 0x0C), Offset = 1 }
            }
        }
    };
    /// <summary>悬停 / 键盘焦点时的描边，叠在画面最上层。</summary>
    private readonly Border _hoverStroke = new() { Style = VelaStyles.ImageHoverStroke, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border _topRight = Badge(HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly Border _topLeft = Badge(HorizontalAlignment.Left, VerticalAlignment.Top);
    private readonly Border _ratingBadge;
    private readonly TextBlock _ratingLabel = VelaStyles.SingleLine("", VelaStyles.Caption);
    private readonly FontIcon _playedMark = new()
    {
        Glyph = "\uEC61", FontSize = 20, Margin = new Thickness(6), RequestedTheme = ElementTheme.Dark,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Border _hoverActions = new()
    {
        Style = VelaStyles.ImageBadge, Padding = new Thickness(2), RequestedTheme = ElementTheme.Dark,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
    };
    private readonly Button _playButton = OverlayButton("\uF5B0", "播放");
    private readonly Button _moreButton = OverlayButton("\uE712", "更多");
    private readonly TextBlock _title = VelaStyles.SingleLine("", VelaStyles.BodyStrong);
    private readonly TextBlock _subtitle = VelaStyles.SingleLine("", VelaStyles.CaptionSecondary);
    private MediaCardData? _data;
    private bool _pointerOver;

    public MediaCard()
    {
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        Background = new SolidColorBrush(Colors.Transparent);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        // 去掉按钮默认的悬停 / 按下底色，画面本身就是反馈区域。
        Resources["ButtonBackgroundPointerOver"] = Background;
        Resources["ButtonBackgroundPressed"] = Background;

        _image.EnableContextSave = false;
        _ratingLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _ratingBadge = new Border
        {
            Style = VelaStyles.ImageBadge,
            RequestedTheme = ElementTheme.Dark,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE735",
                        FontSize = 10,
                        Foreground = new SolidColorBrush(VelaTheme.RatingGold),
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    _ratingLabel
                }
            }
        };

        _progressTrack.Child = _progressFill;
        _hoverActions.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _playButton, _moreButton } };
        _title.Margin = new Thickness(0, 8, 0, 0);
        foreach (var layer in (UIElement[])[_image, _bottomVignette, _progressTrack, _topLeft, _ratingBadge, _topRight, _playedMark, _centerPlayButton, _restingBorder, _hoverStroke, _hoverActions])
        {
            _artwork.Children.Add(layer);
        }
        Content = new StackPanel { Children = { _artwork, _title, _subtitle } };

        Click += (_, _) => _data?.Open?.Invoke();
        _playButton.Click += (_, _) => _data?.Play?.Invoke();
        _centerPlayButton.Click += (_, _) => _data?.Play?.Invoke();
        AutomationProperties.SetName(_centerPlayButton, "直接播放");
        ToolTipService.SetToolTip(_centerPlayButton, "直接播放");
        _moreButton.Click += (_, _) => _data?.Menu?.Invoke().ShowAt(_moreButton);
        ContextRequested += OnContextRequested;
        PointerEntered += (_, _) => SetHover(pointerOver: true);
        PointerExited += (_, _) => SetHover(pointerOver: false);
        PointerPressed += (_, _) => VelaMotion.SpringScale(_artwork, 0.975f, 0.8f, 32);
        PointerReleased += (_, _) => VelaMotion.SpringScale(_artwork, _pointerOver ? 1.028f : 1.0f);
        GotFocus += (_, _) => UpdateHoverActions();
        LostFocus += (_, _) => UpdateHoverActions();
        // 空格默认等同点按；这里先截下来用于播放。
        AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
    }

    /// <summary>卡片内容；设置后刷新全部显示。</summary>
    public MediaCardData? Data
    {
        get => _data;
        set
        {
            _data = value;
            if (value is not null) Apply(value);
        }
    }

    /// <summary>
    /// 由所在的行或网格按可用宽度算出的卡片宽度（DIP），优先于 <see cref="MediaCardData.Width"/>；null 时用数据里的宽度。
    /// 卡片被虚拟化复用时保留上一次的值，容器须在元素就绪时重新设置（见 <see cref="CardSizing"/>）。
    /// </summary>
    public double? WidthOverride
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_data is not null) ApplySize(_data);
        }
    }

    /// <summary>按当前宽度设置卡片、画面与进度条的尺寸；画面高度由版式的宽高比决定。</summary>
    private void ApplySize(MediaCardData data)
    {
        var width = WidthOverride ?? data.Width;
        Width = width;
        _artwork.Width = width;
        _artwork.Height = data.Shape == MediaCardShape.Poster ? width * 1.5 : width * 9 / 16;
        _progressFill.Width = Math.Max(0, width - 12) * Progress(data);
    }

    /// <summary>进度条显示的比例 0...1；没有进度时为 0。</summary>
    private static double Progress(MediaCardData data) => data.Progress is > 0 and var value ? Math.Min(value, 1) : 0;

    private void Apply(MediaCardData data)
    {
        ApplySize(data);
        _image.DecodePixelWidth = (int)((WidthOverride ?? data.Width) * 2);
        _image.PlaceholderGlyph = data.PlaceholderGlyph;
        _image.FallbackSource = data.FallbackImageUrl;
        _image.Source = data.ImageUrl;

        var progress = Progress(data);
        _progressTrack.Visibility = progress > 0 ? Visibility.Visible : Visibility.Collapsed;

        // 右上角：横版卡显示剩余时长；海报卡显示未看集数，否则已看勾。
        var unplayed = PosterDisplayOptions.ShowUnplayedCount ? data.UnplayedText : null;
        SetBadge(_topRight, data.Caption ?? unplayed);
        _playedMark.Visibility = data.Caption is null && unplayed is null && data.IsPlayed && PosterDisplayOptions.ShowPlayedMark
            ? Visibility.Visible : Visibility.Collapsed;
        SetBadge(_topLeft, data.VersionCount > 1 ? $"{data.VersionCount} 版本" : null);
        var showRating = PosterDisplayOptions.ShowRating && data.Rating is > 0;
        _ratingLabel.Text = showRating ? $"{data.Rating!.Value:F1}" : "";
        _ratingBadge.Visibility = showRating ? Visibility.Visible : Visibility.Collapsed;
        _bottomVignette.Visibility = progress > 0 || showRating ? Visibility.Visible : Visibility.Collapsed;

        var centered = data.Shape == MediaCardShape.Landscape || PosterDisplayOptions.TitleCentered;
        _title.Text = data.Title;
        _title.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left;
        _subtitle.Text = data.Subtitle ?? "";
        _subtitle.TextAlignment = _title.TextAlignment;
        _subtitle.Visibility = string.IsNullOrEmpty(data.Subtitle) ? Visibility.Collapsed : Visibility.Visible;

        _centerPlayButton.Visibility = data.AlwaysShowPlayButton && data.Play is not null ? Visibility.Visible : Visibility.Collapsed;
        _playButton.Visibility = data.Play is null ? Visibility.Collapsed : Visibility.Visible;
        _moreButton.Visibility = data.Menu is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateHoverActions();

        var parts = new List<string?> { data.Title, data.Subtitle, data.Caption };
        if (unplayed is not null) parts.Add($"{unplayed} 集未看");
        if (_playedMark.Visibility == Visibility.Visible) parts.Add("已看");
        if (progress > 0) parts.Add($"已观看 {(int)(progress * 100)}%");
        AutomationProperties.SetName(this, string.Join("，", parts.Where(part => !string.IsNullOrEmpty(part))));
    }

    private void SetHover(bool pointerOver)
    {
        _pointerOver = pointerOver;
        UpdateHoverActions();
    }

    private void UpdateHoverActions()
    {
        var active = _pointerOver || FocusState != FocusState.Unfocused;
        var hasActions = _data is { Play: not null } or { Menu: not null };
        _hoverStroke.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _hoverActions.Visibility = hasActions && active ? Visibility.Visible : Visibility.Collapsed;
        // 纯 GPU 合成层微浮弹簧（不触发布局重算、不推挤相邻卡片）。
        VelaMotion.SpringScale(_artwork, active ? 1.028f : 1.0f);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        MenuFlyout? flyout = null;
        if (_data?.Menu is { } menu)
        {
            flyout = menu();
        }
        else if (_data?.ImageUrl is { } imageUrl && RemoteImage.SaveHandler is not null)
        {
            flyout = RemoteImage.CreateSaveFlyout(imageUrl, _data.Title);
        }
        if (flyout is null) return;
        args.Handled = true;
        // 键盘触发（Shift+F10 / 菜单键）时没有指针位置，菜单贴着卡片显示。
        if (args.TryGetPosition(this, out var point)) flyout.ShowAt(this, point);
        else flyout.ShowAt(this);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || _data?.Play is not { } play) return;
        e.Handled = true;
        play();
    }

    private static Border Badge(HorizontalAlignment horizontal, VerticalAlignment vertical) => new()
    {
        Style = VelaStyles.ImageBadge, RequestedTheme = ElementTheme.Dark,
        HorizontalAlignment = horizontal, VerticalAlignment = vertical, Visibility = Visibility.Collapsed,
        Child = VelaStyles.SingleLine("", VelaStyles.Caption)
    };

    private static void SetBadge(Border badge, string? text)
    {
        ((TextBlock)badge.Child).Text = text ?? "";
        badge.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>画面上的小按钮（28 DIP），位于深色遮罩之上。</summary>
    private static Button OverlayButton(string glyph, string name)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Style = VelaStyles.IconButton, Width = 28, Height = 28, IsTabStop = false
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }
}
