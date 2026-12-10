using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Vela.DesignSystem;

/// <summary>
/// Vela 影院级自绘细进度条（替代系统 Slider）：
/// 未播放熏黑轨道 + 银白已缓冲段 + 品牌蓝渐变已播段 + 章节分段缺口 + 片头/片尾亮白圆点标记 + 发光白色滑块；
/// 悬停与拖动时轨道平滑加粗（4 → 6.5 DIP）、滑块放大并亮起品牌光晕，同时向外广播悬停预览与拖动定位事件。
/// </summary>
public sealed partial class VelaPlayerScrubber : Grid
{
    private const double TrackHeightNormal = 4.0;
    private const double TrackHeightActive = 6.5;
    private const double ThumbNormal = 11.0;
    private const double ThumbActive = 15.0;

    private readonly Border _baseTrack;
    private readonly Border _bufferedTrack;
    private readonly Border _playedTrack;
    private readonly Canvas _chapterNotches = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _segmentDots = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly SolidColorBrush _notchBrush = new(Color.FromArgb(0xE6, 0x08, 0x0B, 0x12));
    private readonly SolidColorBrush _dotBrush = new(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
    private readonly List<(double Start, Border Element)> _notchItems = [];
    private readonly List<(double Time, Border Element)> _dotItems = [];
    private readonly Grid _thumbHost;
    private readonly Border _thumbHalo;
    private readonly Border _thumbCore;
    private readonly TranslateTransform _thumbShift = new();

    private double _maximum = 1;
    private double _value;
    private double _buffered;
    private double _lastLayoutWidth = -1;
    private double _lastLayoutValue = -1;
    private double _lastLayoutBuffered = -1;
    private double _lastLayoutMax = -1;
    private IReadOnlyList<double> _chapters = [];
    private IReadOnlyList<double> _segmentMarkers = [];
    private bool _pointerOver;
    private bool _dragging;

    public event Action<double>? HoverChanged;
    public event Action? HoverExited;
    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubMoved;
    public event Action<double>? ScrubEnded;

    public VelaPlayerScrubber()
    {
        Height = 28;
        Background = new SolidColorBrush(Colors.Transparent);
        VerticalAlignment = VerticalAlignment.Center;

        _baseTrack = new Border
        {
            Height = TrackHeightNormal,
            CornerRadius = new CornerRadius(TrackHeightNormal / 2),
            Background = new SolidColorBrush(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _bufferedTrack = new Border
        {
            Height = TrackHeightNormal,
            CornerRadius = new CornerRadius(TrackHeightNormal / 2),
            Background = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _playedTrack = new Border
        {
            Height = TrackHeightNormal,
            CornerRadius = new CornerRadius(TrackHeightNormal / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x19, 0x76, 0xD2), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6), Offset = 1 }
                }
            }
        };

        _thumbHalo = new Border
        {
            Width = ThumbActive + 10,
            Height = ThumbActive + 10,
            CornerRadius = new CornerRadius((ThumbActive + 10) / 2),
            Background = new SolidColorBrush(Color.FromArgb(0x48, 0x64, 0xB5, 0xF6)),
            Opacity = 0,
            IsHitTestVisible = false
        };
        _thumbCore = new Border
        {
            Width = ThumbNormal,
            Height = ThumbNormal,
            CornerRadius = new CornerRadius(ThumbNormal / 2),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(0.75),
            IsHitTestVisible = false
        };
        _thumbHost = new Grid
        {
            Width = ThumbActive + 10,
            Height = ThumbActive + 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _thumbShift,
            IsHitTestVisible = false,
            Children = { _thumbHalo, _thumbCore }
        };

        Children.Add(_baseTrack);
        Children.Add(_bufferedTrack);
        Children.Add(_playedTrack);
        Children.Add(_chapterNotches);
        Children.Add(_segmentDots);
        Children.Add(_thumbHost);

        SizeChanged += (_, _) =>
        {
            LayoutTracks();
            PositionChapterNotches();
            PositionSegmentDots();
        };
        PointerEntered += (_, _) =>
        {
            _pointerOver = true;
            ApplyActiveState();
        };
        PointerExited += (_, _) =>
        {
            _pointerOver = false;
            ApplyActiveState();
            if (!_dragging) HoverExited?.Invoke();
        };
        PointerPressed += (_, args) =>
        {
            if (_maximum <= 0 || ActualWidth <= 0) return;
            var pt = args.GetCurrentPoint(this);
            if (!pt.Properties.IsLeftButtonPressed) return;
            _dragging = true;
            CapturePointer(args.Pointer);
            ApplyActiveState();
            var time = TimeAt(pt.Position.X);
            _value = time;
            LayoutTracks();
            ScrubStarted?.Invoke(time);
            args.Handled = true;
        };
        PointerMoved += (_, args) =>
        {
            if (_maximum <= 0 || ActualWidth <= 0) return;
            var time = TimeAt(args.GetCurrentPoint(this).Position.X);
            if (_dragging)
            {
                _value = time;
                LayoutTracks();
                ScrubMoved?.Invoke(time);
                args.Handled = true;
            }
            else
            {
                HoverChanged?.Invoke(time);
            }
        };
        PointerEventHandler endDrag = (_, args) =>
        {
            if (!_dragging) return;
            _dragging = false;
            ReleasePointerCapture(args.Pointer);
            ApplyActiveState();
            ScrubEnded?.Invoke(_value);
            args.Handled = true;
        };
        PointerReleased += endDrag;
        PointerCaptureLost += (_, _) =>
        {
            if (!_dragging) return;
            _dragging = false;
            ApplyActiveState();
            ScrubEnded?.Invoke(_value);
        };
    }

    public double Maximum => _maximum;
    public bool IsDragging => _dragging;

    public void Update(double value, double buffered, double maximum)
    {
        var nextMax = Math.Max(maximum, 0);
        var maxChanged = Math.Abs(nextMax - _maximum) > 0.01;
        _maximum = nextMax;
        if (!_dragging) _value = Math.Clamp(value, 0, Math.Max(_maximum, 1));
        _buffered = Math.Clamp(buffered, 0, Math.Max(_maximum, 1));
        LayoutTracks();
        if (maxChanged)
        {
            PositionChapterNotches();
            PositionSegmentDots();
        }
    }

    public void SetChapters(IReadOnlyList<double> chapterStarts)
    {
        if (_chapters.Count == chapterStarts.Count && _chapters.SequenceEqual(chapterStarts)) return;
        _chapters = chapterStarts;
        RebuildChapterNotches();
    }

    /// <summary>设置片头 / 片尾等区段起止点（秒），在轨道上绘制 Vela 标志性亮白圆点标记。</summary>
    public void SetSegmentMarkers(IReadOnlyList<double> markerTimes)
    {
        if (_segmentMarkers.Count == markerTimes.Count && _segmentMarkers.SequenceEqual(markerTimes)) return;
        _segmentMarkers = markerTimes;
        RebuildSegmentDots();
    }

    private double TimeAt(double x) => _maximum * Math.Clamp(x / Math.Max(ActualWidth, 1), 0, 1);

    private void ApplyActiveState()
    {
        var active = _pointerOver || _dragging;
        var h = active ? TrackHeightActive : TrackHeightNormal;
        var radius = new CornerRadius(h / 2);
        _baseTrack.Height = _bufferedTrack.Height = _playedTrack.Height = h;
        _baseTrack.CornerRadius = _bufferedTrack.CornerRadius = _playedTrack.CornerRadius = radius;
        _chapterNotches.Height = h;

        var thumbSize = active ? ThumbActive : ThumbNormal;
        _thumbCore.Width = _thumbCore.Height = thumbSize;
        _thumbCore.CornerRadius = new CornerRadius(thumbSize / 2);
        _thumbHalo.Opacity = _dragging ? 1 : _pointerOver ? 0.5 : 0;
        PositionChapterNotches();
        PositionSegmentDots();
    }

    private void LayoutTracks()
    {
        var width = ActualWidth;
        if (width <= 0) return;
        if (Math.Abs(width - _lastLayoutWidth) < 0.25
            && Math.Abs(_value - _lastLayoutValue) < 0.005
            && Math.Abs(_buffered - _lastLayoutBuffered) < 0.05
            && Math.Abs(_maximum - _lastLayoutMax) < 0.01)
        {
            return;
        }
        _lastLayoutWidth = width;
        _lastLayoutValue = _value;
        _lastLayoutBuffered = _buffered;
        _lastLayoutMax = _maximum;

        var denom = _maximum > 0 ? _maximum : 1;
        var playedFraction = _maximum > 0 ? Math.Clamp(_value / denom, 0, 1) : 0;
        var bufferedFraction = _maximum > 0 ? Math.Clamp(_buffered / denom, 0, 1) : 0;

        _bufferedTrack.Width = width * bufferedFraction;
        _playedTrack.Width = width * playedFraction;
        _thumbHost.Visibility = _maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
        _thumbShift.X = Math.Clamp(width * playedFraction - _thumbHost.Width / 2, -_thumbHost.Width / 2 + 6, width - _thumbHost.Width / 2 - 6);
    }

    private void RebuildChapterNotches()
    {
        _chapterNotches.Children.Clear();
        _notchItems.Clear();
        foreach (var start in _chapters)
        {
            if (start <= 1) continue;
            var notch = new Border
            {
                Width = 2.5,
                Height = TrackHeightNormal + 0.5,
                Background = _notchBrush
            };
            _notchItems.Add((start, notch));
            _chapterNotches.Children.Add(notch);
        }
        PositionChapterNotches();
    }

    private void PositionChapterNotches()
    {
        var width = ActualWidth;
        var show = _notchItems.Count > 0 && _maximum > 0 && width > 24;
        _chapterNotches.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var h = (_pointerOver || _dragging ? TrackHeightActive : TrackHeightNormal) + 0.5;
        _chapterNotches.Height = h;
        foreach (var (start, notch) in _notchItems)
        {
            if (start >= _maximum - 1)
            {
                notch.Visibility = Visibility.Collapsed;
                continue;
            }
            notch.Visibility = Visibility.Visible;
            if (Math.Abs(notch.Height - h) > 0.01) notch.Height = h;
            Canvas.SetLeft(notch, width * (start / _maximum) - 1.25);
        }
    }

    private void RebuildSegmentDots()
    {
        _segmentDots.Children.Clear();
        _dotItems.Clear();
        foreach (var point in _segmentMarkers)
        {
            if (point <= 0.5) continue;
            var dot = new Border
            {
                Width = 5.2,
                Height = 5.2,
                CornerRadius = new CornerRadius(2.6),
                Background = _dotBrush
            };
            _dotItems.Add((point, dot));
            _segmentDots.Children.Add(dot);
        }
        PositionSegmentDots();
    }

    private void PositionSegmentDots()
    {
        var width = ActualWidth;
        var show = _dotItems.Count > 0 && _maximum > 0 && width > 24;
        _segmentDots.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var dotSize = _pointerOver || _dragging ? 7.0 : 5.2;
        var radius = new CornerRadius(dotSize / 2);
        _segmentDots.Height = dotSize;
        foreach (var (point, dot) in _dotItems)
        {
            if (point >= _maximum - 0.5)
            {
                dot.Visibility = Visibility.Collapsed;
                continue;
            }
            dot.Visibility = Visibility.Visible;
            if (Math.Abs(dot.Width - dotSize) > 0.01)
            {
                dot.Width = dot.Height = dotSize;
                dot.CornerRadius = radius;
            }
            var x = Math.Clamp(width * (point / _maximum), dotSize / 2 + 1, width - dotSize / 2 - 1);
            Canvas.SetLeft(dot, x - dotSize / 2);
        }
    }
}
