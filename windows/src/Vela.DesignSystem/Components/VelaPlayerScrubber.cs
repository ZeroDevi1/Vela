using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Vela.DesignSystem;

/// <summary>
/// Vela 跨端统一影院进度条（与 Apple / Android `PlayerScrubber` 视觉完全一致）：
/// 章节真分段暗轨（22% 白）+ 银白已缓冲段（50% 白）+ 品牌蓝渐变已播段（#1565C0 → #64B5F6）+
/// 片头/片尾亮白圆点标记 + 圆形白色滑块（常态 10 DIP，悬停/拖动 16 DIP 并亮起 34% 品牌蓝光晕）。
/// </summary>
public sealed partial class VelaPlayerScrubber : Grid
{
    private const double TrackHeightNormal = 4.0;
    private const double TrackHeightActive = 6.5;
    private const double ThumbNormal = 10.0;
    private const double ThumbActive = 16.0;
    private const double ChapterGap = 4.5;
    private const double MinChapterSpacing = 8.0;

    private readonly SolidColorBrush _unbufferedBrush = new(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _bufferedBrush = new(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _dotBrush = new(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
    private readonly GradientStop _playedStartStop = new() { Color = Color.FromArgb(0xFF, 0x15, 0x65, 0xC0), Offset = 0 };
    private readonly GradientStop _playedEndStop = new() { Color = Color.FromArgb(0xFF, 0x64, 0xB5, 0xF6), Offset = 1 };
    private readonly SolidColorBrush _thumbHaloBrush = new(Color.FromArgb(0x57, 0x64, 0xB5, 0xF6));
    private readonly Canvas _unbufferedLayer = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _bufferedLayer = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _playedTrack;
    private readonly Canvas _segmentDots = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Border> _unbufferedSegments = [];
    private readonly List<Border> _bufferedSegments = [];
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
    private bool _lastLayoutActive;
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

        _unbufferedLayer.Height = TrackHeightNormal;
        _bufferedLayer.Height = TrackHeightNormal;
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
                GradientStops = { _playedStartStop, _playedEndStop }
            }
        };

        _thumbHalo = new Border
        {
            Width = ThumbActive + 10,
            Height = ThumbActive + 10,
            CornerRadius = new CornerRadius((ThumbActive + 10) / 2),
            Background = _thumbHaloBrush,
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

        Children.Add(_unbufferedLayer);
        Children.Add(_bufferedLayer);
        Children.Add(_playedTrack);
        Children.Add(_segmentDots);
        Children.Add(_thumbHost);

        SizeChanged += (_, _) =>
        {
            LayoutTracks(force: true);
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

    /// <summary>同步已播放渐变与滑块光晕强调色（品牌蓝或 Windows 系统强调色）。</summary>
    public void SetAccentColors(Color deep, Color light)
    {
        _playedStartStop.Color = deep;
        _playedEndStop.Color = light;
        _thumbHaloBrush.Color = Color.FromArgb(0x57, light.R, light.G, light.B);
    }

    public void Update(double value, double buffered, double maximum)
    {
        var nextMax = Math.Max(maximum, 0);
        var maxChanged = Math.Abs(nextMax - _maximum) > 0.01;
        _maximum = nextMax;
        if (!_dragging) _value = Math.Clamp(value, 0, Math.Max(_maximum, 1));
        _buffered = Math.Clamp(buffered, 0, Math.Max(_maximum, 1));
        LayoutTracks(force: maxChanged);
        if (maxChanged)
        {
            PositionSegmentDots();
        }
    }

    public void SetChapters(IReadOnlyList<double> chapterStarts)
    {
        if (_chapters.Count == chapterStarts.Count && _chapters.SequenceEqual(chapterStarts)) return;
        _chapters = chapterStarts;
        LayoutTracks(force: true);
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
        _unbufferedLayer.Height = _bufferedLayer.Height = _playedTrack.Height = h;
        _playedTrack.CornerRadius = radius;

        var thumbSize = active ? ThumbActive : ThumbNormal;
        _thumbCore.Width = _thumbCore.Height = thumbSize;
        _thumbCore.CornerRadius = new CornerRadius(thumbSize / 2);
        _thumbHalo.Opacity = _dragging ? 1 : _pointerOver ? 0.5 : 0;
        LayoutTracks(force: true);
        PositionSegmentDots();
    }

    private void LayoutTracks(bool force = false)
    {
        var width = ActualWidth;
        if (width <= 0) return;
        var active = _pointerOver || _dragging;
        if (!force
            && active == _lastLayoutActive
            && Math.Abs(width - _lastLayoutWidth) < 0.25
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
        _lastLayoutActive = active;

        var h = active ? TrackHeightActive : TrackHeightNormal;
        var denom = _maximum > 0 ? _maximum : 1;
        var playedFraction = _maximum > 0 ? Math.Clamp(_value / denom, 0, 1) : 0;
        var bufferedFraction = _maximum > 0 ? Math.Clamp(_buffered / denom, 0, 1) : 0;
        var playedX = width * playedFraction;
        var bufferedX = width * bufferedFraction;

        var segments = BuildTrackSegments(width);
        LayoutSegmentLayer(_unbufferedLayer, _unbufferedSegments, _unbufferedBrush, segments, 0, width, h);
        LayoutSegmentLayer(_bufferedLayer, _bufferedSegments, _bufferedBrush, segments, playedX, bufferedX, h);

        _playedTrack.Width = playedX;
        _thumbHost.Visibility = _maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
        var halfThumb = (active ? ThumbActive : ThumbNormal) / 2;
        _thumbShift.X = Math.Clamp(playedX - _thumbHost.Width / 2, -_thumbHost.Width / 2 + halfThumb, width - _thumbHost.Width / 2 - halfThumb);
    }

    /// <summary>按章节起点切分出真间隙分段区间（与 Apple / Android 的 4.5pt 章节间隙一致）。</summary>
    private List<(double Start, double End)> BuildTrackSegments(double width)
    {
        var result = new List<(double Start, double End)>(_chapters.Count + 1);
        double segmentStart = 0;
        double lastCut = double.NegativeInfinity;
        if (_maximum > 0 && _chapters.Count > 0)
        {
            foreach (var start in _chapters)
            {
                if (start <= 0.5 || start >= _maximum - 0.5) continue;
                var x = width * (start / _maximum);
                if (x - lastCut < MinChapterSpacing || x - segmentStart < MinChapterSpacing) continue;
                var segEnd = x - ChapterGap / 2;
                if (segEnd > segmentStart + 0.5) result.Add((segmentStart, segEnd));
                segmentStart = x + ChapterGap / 2;
                lastCut = x;
            }
        }
        if (width > segmentStart + 0.5) result.Add((segmentStart, width));
        return result;
    }

    private static void LayoutSegmentLayer(
        Canvas layer,
        List<Border> pool,
        SolidColorBrush brush,
        List<(double Start, double End)> segments,
        double clipFrom,
        double clipTo,
        double height)
    {
        var used = 0;
        if (clipTo > clipFrom + 0.5)
        {
            foreach (var (segStart, segEnd) in segments)
            {
                var left = Math.Max(segStart, clipFrom);
                var right = Math.Min(segEnd, clipTo);
                var length = right - left;
                if (length < 0.5) continue;

                Border element;
                if (used < pool.Count)
                {
                    element = pool[used];
                }
                else
                {
                    element = new Border { Background = brush, IsHitTestVisible = false };
                    pool.Add(element);
                    layer.Children.Add(element);
                }
                used++;
                var radius = Math.Min(height, length) / 2;
                element.Visibility = Visibility.Visible;
                element.Width = length;
                element.Height = height;
                element.CornerRadius = new CornerRadius(radius);
                Canvas.SetLeft(element, left);
                Canvas.SetTop(element, 0);
            }
        }
        for (var i = used; i < pool.Count; i++)
        {
            pool[i].Visibility = Visibility.Collapsed;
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
