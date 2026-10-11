using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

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
/// 指针悬停或获得焦点时在画面右上角显示「播放 / 更多」；右键、Shift+F10 与菜单键打开同一菜单。
/// 通过 <see cref="Data"/> 复用到不同条目（列表虚拟化）。
/// </summary>
public sealed partial class MediaCard : Button
{
    private static readonly Brush Scrim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
    private static readonly Brush White = new SolidColorBrush(Colors.White);
    /// <summary>进度条用红色，在任意海报色调上都醒目（与 macOS / Android 版一致）。</summary>
    private static readonly Brush ProgressBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xE5, 0x39, 0x35));

    private readonly RemoteImage _image = new();
    private readonly Grid _artwork = new() { CornerRadius = new CornerRadius(VelaTheme.CardRadius) };
    private readonly Border _progressTrack = new() { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Background = Scrim };
    private readonly Border _progressFill = new() { HorizontalAlignment = HorizontalAlignment.Left, Background = ProgressBrush };
    private readonly Border _topRight = Badge(HorizontalAlignment.Right, VerticalAlignment.Top);
    private readonly Border _topLeft = Badge(HorizontalAlignment.Left, VerticalAlignment.Top);
    private readonly Border _bottomRight = Badge(HorizontalAlignment.Right, VerticalAlignment.Bottom);
    private readonly FontIcon _playedMark = new()
    {
        Glyph = "", FontSize = 20, Foreground = White, Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly StackPanel _hoverActions = new()
    {
        Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(6), Padding = new Thickness(2), CornerRadius = new CornerRadius(16),
        Background = Scrim, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
    };
    private readonly Button _playButton = OverlayButton("", "播放");
    private readonly Button _moreButton = OverlayButton("", "更多");
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _subtitle = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Opacity = 0.65 };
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

        _progressTrack.Child = _progressFill;
        _hoverActions.Children.Add(_playButton);
        _hoverActions.Children.Add(_moreButton);
        foreach (var layer in (UIElement[])[_image, _progressTrack, _topLeft, _bottomRight, _topRight, _playedMark, _hoverActions])
        {
            _artwork.Children.Add(layer);
        }
        Content = new StackPanel { Children = { _artwork, _title, _subtitle } };

        Click += (_, _) => _data?.Open?.Invoke();
        _playButton.Click += (_, _) => _data?.Play?.Invoke();
        _moreButton.Click += (_, _) => _data?.Menu?.Invoke().ShowAt(_moreButton);
        ContextRequested += OnContextRequested;
        PointerEntered += (_, _) => SetHover(pointerOver: true);
        PointerExited += (_, _) => SetHover(pointerOver: false);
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

    private void Apply(MediaCardData data)
    {
        var height = data.Shape == MediaCardShape.Poster ? data.Width * 1.5 : data.Width * 9 / 16;
        Width = data.Width;
        _artwork.Width = data.Width;
        _artwork.Height = height;
        _image.DecodePixelWidth = (int)(data.Width * 2);
        _image.PlaceholderGlyph = data.PlaceholderGlyph;
        _image.Source = data.ImageUrl;

        var progress = data.Progress is > 0 and var value ? Math.Min(value, 1) : 0;
        _progressTrack.Visibility = progress > 0 ? Visibility.Visible : Visibility.Collapsed;
        _progressFill.Width = data.Width * progress;

        // 右上角：横版卡显示剩余时长；海报卡显示未看集数，否则已看勾。
        var unplayed = PosterDisplayOptions.ShowUnplayedCount ? data.UnplayedText : null;
        SetBadge(_topRight, data.Caption ?? unplayed);
        _playedMark.Visibility = data.Caption is null && unplayed is null && data.IsPlayed && PosterDisplayOptions.ShowPlayedMark
            ? Visibility.Visible : Visibility.Collapsed;
        SetBadge(_topLeft, data.VersionCount > 1 ? $"{data.VersionCount} 版本" : null);
        SetBadge(_bottomRight, PosterDisplayOptions.ShowRating && data.Rating is > 0 and var rating ? rating.ToString("F1") : null);

        var centered = data.Shape == MediaCardShape.Landscape || PosterDisplayOptions.TitleCentered;
        _title.Text = data.Title;
        _title.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left;
        _subtitle.Text = data.Subtitle ?? "";
        _subtitle.TextAlignment = _title.TextAlignment;
        _subtitle.Visibility = string.IsNullOrEmpty(data.Subtitle) ? Visibility.Collapsed : Visibility.Visible;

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
        // 悬停时画面轻微放大；标题文字不跟着缩放。
        _artwork.Scale = pointerOver ? new System.Numerics.Vector3(1.03f) : System.Numerics.Vector3.One;
        _artwork.CenterPoint = new System.Numerics.Vector3((float)_artwork.Width / 2, (float)_artwork.Height / 2, 0);
        UpdateHoverActions();
    }

    private void UpdateHoverActions()
    {
        var hasActions = _data is { Play: not null } or { Menu: not null };
        _hoverActions.Visibility = hasActions && (_pointerOver || FocusState != FocusState.Unfocused) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (_data?.Menu is not { } menu) return;
        args.Handled = true;
        // 键盘触发（Shift+F10 / 菜单键）时没有指针位置，菜单贴着卡片显示。
        if (args.TryGetPosition(this, out var point)) menu().ShowAt(this, point);
        else menu().ShowAt(this);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || _data?.Play is not { } play) return;
        e.Handled = true;
        play();
    }

    private static Border Badge(HorizontalAlignment horizontal, VerticalAlignment vertical) => new()
    {
        Background = Scrim, CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(6),
        HorizontalAlignment = horizontal, VerticalAlignment = vertical, Visibility = Visibility.Collapsed,
        Child = new TextBlock { Foreground = White, FontSize = 11, FontWeight = FontWeights.SemiBold }
    };

    private static void SetBadge(Border badge, string? text)
    {
        ((TextBlock)badge.Child).Text = text ?? "";
        badge.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>画面上的小按钮（28 DIP），白色图标压在半透明深色底上。</summary>
    private static Button OverlayButton(string glyph, string name)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = White }, Width = 28, Height = 28, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
            IsTabStop = false
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }
}
