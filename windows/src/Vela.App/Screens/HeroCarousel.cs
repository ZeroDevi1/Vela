using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Vela.App;

/// <summary>
/// Vela 原创影院展台（WinUI 3 / Fluent 2 原生表达）：
/// 单画框全宽大圆角影院舞台（彻底消除多副本 ScrollViewer 露边错位），通过 GPU Composition 横滑淡入丝滑切卡；
/// 局部左下与底沿暗角保持右上画面通透，左下承载 Logo / 标题、元数据、两行简介与品牌蓝/真磨砂胶囊操作坞；
/// 右下角为磨砂玻璃切页胶囊，内嵌弹性拉伸胶囊页码点（与 Apple / Android Vela 视觉签名一致）。
/// </summary>
internal sealed partial class HeroCarousel : Grid
{
    private static readonly TimeSpan AutoAdvance = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan TrailerDelay = TimeSpan.FromMilliseconds(1800);
    private const double StageHeightFraction = 0.50;

    private readonly AppModel _app;
    private readonly IReadOnlyList<MediaItem> _items;
    private readonly Action<MediaItem> _open;
    private readonly Func<MediaItem, Task> _play;
    private readonly Action<Windows.UI.Color?>? _onAmbientTone;
    private readonly bool _wide;
    private readonly double _heightScale;
    private readonly double _margin;
    private readonly ArtworkStyle _heroStyle;
    private readonly bool _animationsEnabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    private int _slideTransitionGeneration;

    private readonly Grid _stageFrame;
    private readonly Grid _slideHost = new();
    private readonly Grid _trailerLayer = new() { IsHitTestVisible = false };
    private readonly StackPanel _dotsPanel = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Border> _dots = [];
    private readonly Button _prevEdgeButton;
    private readonly Button _nextEdgeButton;
    private readonly DispatcherTimer _timer = new() { Interval = AutoAdvance };
    private readonly DispatcherTimer _trailerTimer = new() { Interval = TrailerDelay };

    private int _currentIndex;
    private bool _pointerOver;
    private XamlRoot? _root;
    private CancellationTokenSource? _toneCts;
    private CancellationTokenSource? _trailerCts;
    private MediaPlayer? _trailerPlayer;
    private MediaPlayerElement? _trailerElement;
    private bool _trailerPlaying;

    public HeroCarousel(
        AppModel app, IReadOnlyList<MediaItem> items, Action<MediaItem> open, Func<MediaItem, Task> play,
        Action<Windows.UI.Color?>? onAmbientTone = null)
    {
        _app = app;
        _items = items;
        _open = open;
        _play = play;
        _onAmbientTone = onAmbientTone;
        _wide = app.Layout.IsWide();
        _heightScale = app.LibraryPreferences.HeroSize.Scale();
        _margin = app.Layout.PageMargin();
        _heroStyle = app.LibraryPreferences.HeroStyle;

        var radius = _wide ? VelaTheme.StageRadius : VelaTheme.CardRadius;
        var frameBorder = new Border
        {
            Style = VelaStyles.StageFrameBorder,
            CornerRadius = new CornerRadius(radius),
            IsHitTestVisible = false
        };

        _prevEdgeButton = EdgeNavButton("\uE76B", "上一部", HorizontalAlignment.Left, () => Step(-1));
        _nextEdgeButton = EdgeNavButton("\uE76C", "下一部", HorizontalAlignment.Right, () => Step(1));
        _prevEdgeButton.Opacity = 0;
        _nextEdgeButton.Opacity = 0;

        _stageFrame = new Grid
        {
            Margin = new Thickness(_margin, 0, _margin, 0),
            CornerRadius = new CornerRadius(radius),
            Children = { _slideHost, _trailerLayer, frameBorder }
        };

        if (items.Count > 1)
        {
            _stageFrame.Children.Add(_prevEdgeButton);
            _stageFrame.Children.Add(_nextEdgeButton);
            _stageFrame.Children.Add(BuildPagerCapsule());
        }

        Children.Add(_stageFrame);

        SizeChanged += (_, _) => ArrangeHeight();
        PointerEntered += (_, _) =>
        {
            _pointerOver = true;
            SetEdgeArrowsVisible(true);
        };
        PointerExited += (_, _) =>
        {
            _pointerOver = false;
            SetEdgeArrowsVisible(false);
        };

        _timer.Tick += (_, _) =>
        {
            if (!_pointerOver && !_trailerPlaying && _items.Count > 1) Step(1);
        };
        _trailerTimer.Tick += (_, _) =>
        {
            _trailerTimer.Stop();
            _ = TryStartTrailerAsync();
        };

        Loaded += (_, _) =>
        {
            _root = XamlRoot;
            if (_root is not null) _root.Changed += OnRootChanged;
            ArrangeHeight();
            ShowSlide(0, direction: 0);
            if (_animationsEnabled && items.Count > 1) _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            if (_root is not null) _root.Changed -= OnRootChanged;
            _root = null;
            _timer.Stop();
            StopTrailer();
            _toneCts?.Cancel();
        };
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ArrangeHeight();

    private void ArrangeHeight()
    {
        if (ActualWidth <= 0 || XamlRoot is not { Size.Height: > 0 and var windowHeight }) return;
        var stageWidth = Math.Max(320, ActualWidth - _margin * 2);
        var maxByWindow = windowHeight * StageHeightFraction;
        var ideal = _wide ? Math.Min(stageWidth * 0.40, 500) : Math.Min(stageWidth * 0.56, 360);
        _stageFrame.Height = Math.Round(Math.Clamp(Math.Min(ideal, maxByWindow), 260, 500) * _heightScale);
    }

    private void SetEdgeArrowsVisible(bool visible)
    {
        if (_items.Count <= 1) return;
        var opacity = visible ? 1f : 0f;
        VelaMotion.FadeAndSlide(_prevEdgeButton, opacity, durationMs: 180);
        VelaMotion.FadeAndSlide(_nextEdgeButton, opacity, durationMs: 180);
    }

    private Button EdgeNavButton(string glyph, string name, HorizontalAlignment alignment, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Style = VelaStyles.HeroCircleButton,
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 14, 0),
            RequestedTheme = ElementTheme.Dark
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        VelaMotion.AttachPressSpring(button);
        button.Click += (_, _) => click();
        return button;
    }

    private Border BuildPagerCapsule()
    {
        var visibleCount = Math.Min(_items.Count, 10);
        for (var i = 0; i < visibleCount; i++)
        {
            var index = i;
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF))
            };
            dot.Tapped += (_, _) =>
            {
                if (index != _currentIndex) ShowSlide(index, index > _currentIndex ? 1 : -1);
            };
            _dots.Add(dot);
            _dotsPanel.Children.Add(dot);
        }

        var prev = PagerStepButton("\uE76B", "上一部", () => Step(-1));
        var next = PagerStepButton("\uE76C", "下一部", () => Step(1));
        return new Border
        {
            Style = VelaStyles.OverlayCard,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(8, 5, 8, 5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 22, 22),
            RequestedTheme = ElementTheme.Dark,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { prev, _dotsPanel, next }
            }
        };
    }

    private static Button PagerStepButton(string glyph, string name, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 10 },
            Style = VelaStyles.IconButton,
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12)
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private void Step(int delta)
    {
        if (_items.Count <= 1) return;
        var next = (_currentIndex + delta + _items.Count) % _items.Count;
        ShowSlide(next, delta);
    }

    private void ShowSlide(int index, int direction)
    {
        if (_items.Count == 0) return;
        _currentIndex = Math.Clamp(index, 0, _items.Count - 1);
        StopTrailer();

        var item = _items[_currentIndex];
        var slide = BuildSlide(item);
        var transitionGen = ++_slideTransitionGeneration;
        if (direction != 0 && _slideHost.Children.Count > 0 && _animationsEnabled)
        {
            // 双层叠化切卡：保留旧画布垫底，新画布在上层横滑淡入，彻底消除切卡瞬间闪空底色。
            while (_slideHost.Children.Count > 1) _slideHost.Children.RemoveAt(0);
            _slideHost.Children.Add(slide);
            VelaMotion.SlideInHorizontal(slide, direction > 0 ? 28f : -28f, durationMs: 320);
            _ = RemovePreviousSlideAfterTransitionAsync(slide, transitionGen);
        }
        else
        {
            _slideHost.Children.Clear();
            _slideHost.Children.Add(slide);
        }

        UpdateDots();
        _ = UpdateAmbientToneAsync(item);
        ScheduleTrailer();
    }

    private async Task RemovePreviousSlideAfterTransitionAsync(UIElement currentSlide, int transitionGen)
    {
        await Task.Delay(360);
        if (transitionGen != _slideTransitionGeneration) return;
        for (var i = _slideHost.Children.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_slideHost.Children[i], currentSlide)) _slideHost.Children.RemoveAt(i);
        }
    }

    private void UpdateDots()
    {
        if (_dots.Count == 0) return;
        var active = _items.Count > _dots.Count
            ? (int)Math.Round((double)_currentIndex / Math.Max(1, _items.Count - 1) * (_dots.Count - 1))
            : _currentIndex;
        for (var i = 0; i < _dots.Count; i++)
        {
            var isCurrent = i == active;
            _dots[i].Width = isCurrent ? 22 : 6;
            _dots[i].Background = new SolidColorBrush(isCurrent
                ? Colors.White
                : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
        }
    }

    private async Task UpdateAmbientToneAsync(MediaItem item)
    {
        if (_onAmbientTone is null) return;
        _toneCts?.Cancel();
        var cts = _toneCts = new CancellationTokenSource();
        var client = _app.Client(item.ServerId);
        var url = client?.ImageUrl(item, MediaImageKind.Backdrop, 200) ?? client?.ImageUrl(item, MediaImageKind.Primary, 200);
        var tone = await AmbientToneHelper.ExtractAsync(_app.Images, url, cts.Token);
        if (!cts.IsCancellationRequested) _onAmbientTone(tone);
    }

    private void ScheduleTrailer()
    {
        StopTrailer();
        if (!_app.LibraryPreferences.AutoplayTrailers || _app.Network.IsMetered) return;
        _trailerTimer.Start();
    }

    private async Task TryStartTrailerAsync()
    {
        if (!_app.LibraryPreferences.AutoplayTrailers || _app.Network.IsMetered || _items.Count == 0) return;
        var capturedIndex = _currentIndex;
        var item = _items[capturedIndex];
        if (_app.Client(item.ServerId) is not { } client) return;

        _trailerCts?.Cancel();
        var cts = _trailerCts = new CancellationTokenSource();
        try
        {
            var trailers = await client.LocalTrailersAsync(item.Id, cts.Token);
            if (cts.IsCancellationRequested || trailers.Count == 0 || _currentIndex != capturedIndex) return;
            var trailer = trailers[0];
            var url = client.DirectStreamUrl(trailer.Id, trailer.Id, null, null);

            var player = new MediaPlayer { IsMuted = true, AutoPlay = true };
            player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_trailerPlayer != player) return;
                StopTrailer();
                Step(1);
            });
            player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_trailerPlayer == player) StopTrailer();
            });
            player.Source = MediaSource.CreateFromUri(url);
            var element = new MediaPlayerElement { Stretch = Stretch.UniformToFill, AreTransportControlsEnabled = false };
            element.SetMediaPlayer(player);

            _trailerLayer.Children.Clear();
            _trailerLayer.Children.Add(element);
            _trailerPlayer = player;
            _trailerElement = element;
            _trailerPlaying = true;
        }
        catch (Exception error) when (error is Vela.Network.ApiException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            // 预告片不可用时静默保留静态剧照。
        }
    }

    private void StopTrailer()
    {
        _trailerTimer.Stop();
        _trailerCts?.Cancel();
        _trailerCts = null;
        _trailerPlaying = false;
        _trailerLayer.Children.Clear();
        if (_trailerElement is not null)
        {
            _trailerElement.SetMediaPlayer(null);
            _trailerElement = null;
        }
        _trailerPlayer?.Dispose();
        _trailerPlayer = null;
    }

    private Grid BuildSlide(MediaItem item)
    {
        var client = _app.Client(item.ServerId);
        var usePosterStyle = _heroStyle == ArtworkStyle.Poster;
        var picture = new RemoteImage("\uE714")
        {
            Source = usePosterStyle
                ? client?.ImageUrl(item, MediaImageKind.Backdrop, 960) ?? client?.ImageUrl(item, MediaImageKind.Primary, 960)
                : client?.ImageUrl(item, MediaImageKind.Backdrop, 1920) ?? client?.ImageUrl(item, MediaImageKind.Primary, 1200),
            SaveSource = client?.ImageUrl(item, MediaImageKind.Backdrop, 2560) ?? client?.ImageUrl(item, MediaImageKind.Primary, 2560),
            SaveName = item.Name,
            DecodePixelWidth = usePosterStyle ? 960 : 1920,
            Opacity = usePosterStyle ? 0.55 : 1.0
        };

        // 局部左下与底沿暗角：保证右上 65% 画面通透鲜活，左下 Logo / 文字 / 玻璃操作坞高对比度。
        var leftScrim = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.55),
                EndPoint = new Windows.Foundation.Point(_wide ? 0.58 : 0.72, 0.42),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xB8, 0x05, 0x07, 0x0C), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0x05, 0x07, 0x0C), Offset = 1 }
                }
            }
        };
        var bottomScrim = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0.30),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x00, 0x05, 0x07, 0x0C), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0x6E, 0x05, 0x07, 0x0C), Offset = 0.55 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0xDE, 0x05, 0x07, 0x0C), Offset = 1 }
                }
            }
        };

        var info = new StackPanel
        {
            Spacing = _wide ? 10 : 7,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(_wide ? 32 : 18, 16, _wide ? 210 : 18, _wide ? 26 : 18),
            RequestedTheme = ElementTheme.Dark
        };

        if (client?.LogoUrl(item, 640) is { } logoUrl)
        {
            info.Children.Add(new RemoteImage("")
            {
                Source = logoUrl, Stretch = Stretch.Uniform,
                Height = _wide ? 80 : 54, MaxWidth = _wide ? 340 : 220,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent)
            });
        }
        else
        {
            info.Children.Add(new TextBlock
            {
                Text = item.Name,
                Style = _wide ? VelaStyles.Title : VelaStyles.Subtitle,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        info.Children.Add(BuildMetadataRow(item));

        if (!string.IsNullOrWhiteSpace(item.Overview))
        {
            info.Children.Add(new TextBlock
            {
                Text = item.Overview.Trim(),
                Style = VelaStyles.BodySecondary,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = _wide ? 540 : 380,
                Opacity = 0.88
            });
        }

        info.Children.Add(BuildActionDock(item));

        var slide = new Grid { Children = { picture, leftScrim, bottomScrim } };
        if (usePosterStyle && _wide && client?.ImageUrl(item, MediaImageKind.Primary, 600) is { } posterUrl)
        {
            var posterCard = new Border
            {
                Width = 186,
                Height = 279,
                CornerRadius = new CornerRadius(12),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 48, 22),
                IsHitTestVisible = false,
                Child = new RemoteImage("\uE714")
                {
                    Source = posterUrl,
                    DecodePixelWidth = 540,
                    CornerRadius = new CornerRadius(11)
                }
            };
            slide.Children.Add(posterCard);
        }
        slide.Children.Add(info);
        slide.Tapped += (_, args) =>
        {
            if (IsInsideButton(args.OriginalSource, slide)) return;
            _open(item);
        };
        AutomationProperties.SetName(slide, item.Name);
        return slide;
    }

    private StackPanel BuildActionDock(MediaItem item)
    {
        var playIcon = new FontIcon { Glyph = "\uF5B0", FontSize = 13 };
        var playSpinner = new ProgressRing { Width = 14, Height = 14, IsActive = false, Visibility = Visibility.Collapsed };
        var playButton = new Button
        {
            Style = VelaStyles.HeroPrimaryButton,
            IsEnabled = _app.CanPlay,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { playIcon, playSpinner, new TextBlock { Text = _wide ? "立即播放" : "播放", Style = VelaStyles.BodyStrong } }
            }
        };
        AutomationProperties.SetName(playButton, $"立即播放 {item.Name}");
        VelaMotion.AttachPressSpring(playButton);
        playButton.Click += async (_, _) =>
        {
            if (!playButton.IsEnabled) return;
            playButton.IsEnabled = false;
            playIcon.Visibility = Visibility.Collapsed;
            playSpinner.Visibility = Visibility.Visible;
            playSpinner.IsActive = true;
            try { await _play(item); }
            finally
            {
                playSpinner.IsActive = false;
                playSpinner.Visibility = Visibility.Collapsed;
                playIcon.Visibility = Visibility.Visible;
                playButton.IsEnabled = _app.CanPlay;
            }
        };

        var detailButton = new Button
        {
            Style = VelaStyles.StageGlassButton,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE946", FontSize = 13 },
                    new TextBlock { Text = _wide ? "查看详情" : "详情", Style = VelaStyles.BodyStrong }
                }
            }
        };
        AutomationProperties.SetName(detailButton, $"查看 {item.Name} 详情");
        VelaMotion.AttachPressSpring(detailButton);
        detailButton.Click += (_, _) => _open(item);

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { playButton, detailButton }
        };
    }

    private static StackPanel BuildMetadataRow(MediaItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (item.CommunityRating is > 0 and var rating)
        {
            var starRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            starRow.Children.Add(new FontIcon
            {
                Glyph = "\uE735",
                FontSize = 12,
                Foreground = new SolidColorBrush(VelaTheme.RatingGold),
                VerticalAlignment = VerticalAlignment.Center
            });
            starRow.Children.Add(new TextBlock { Text = $"{rating:F1}", Style = VelaStyles.BodyStrong, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(starRow);
        }
        if (item.ProductionYear is { } year)
        {
            row.Children.Add(new TextBlock { Text = year.ToString(), Style = VelaStyles.BodySecondary, VerticalAlignment = VerticalAlignment.Center });
        }
        if (item.Genres.Count > 0)
        {
            row.Children.Add(VelaStyles.SingleLine(string.Join(" / ", item.Genres.Take(3)), VelaStyles.BodySecondary));
        }
        if (!string.IsNullOrEmpty(item.OfficialRating))
        {
            row.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(7, 1, 7, 2),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = item.OfficialRating, Style = VelaStyles.Caption }
            });
        }
        return row;
    }

    private static bool IsInsideButton(object source, Grid root)
    {
        for (var element = source as DependencyObject; element is not null && element != root; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase) return true;
        }
        return false;
    }
}
