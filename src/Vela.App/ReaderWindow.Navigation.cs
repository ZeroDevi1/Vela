using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Vela.App;

public sealed partial class ReaderWindow
{
    /// <summary>图像翻页方向，0 左到右、1 右到左、2 上下；按书籍账号持久化。</summary>
    private int _readingDirection;
    /// <summary>当前是否隐藏阅读工具栏；只属于窗口会话，不持久化。</summary>
    private bool _immersive;
    /// <summary>尚未结束的单指触摸起点；鼠标选中/滚动与多指缩放不进入翻页候选。</summary>
    private Point? _swipeStart;
    /// <summary>触摸候选的指针身份，防止其他手指的释放触发翻页。</summary>
    private uint _swipePointer;
    /// <summary>当前按下的触摸指针，两个及以上时禁止把捏合误识别为翻页。</summary>
    private readonly HashSet<uint> _touchPointers = [];

    /// <summary>显式切换阅读菜单；沉浸时保留返回菜单入口，读取失败仍显示底部错误。</summary>
    /// <param name="sender">沉浸或显示菜单按钮。</param><param name="args">点击事件。</param>
    private void ImmersiveClicked(object sender, RoutedEventArgs args)
    {
        _immersive = !_immersive;
        UpdateReadingPresentation();
    }

    /// <summary>按用户明确选择更新翻页方向并保存，忙碌期间的程序同步不触发额外写入。</summary>
    /// <param name="sender">三种方向选择框。</param><param name="args">选择变化。</param>
    private async void ReadingDirectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_busy || _closing || !_pageReady || ReadingDirectionChoice.SelectedIndex < 0) return;
        _readingDirection = ReadingDirectionChoice.SelectedIndex;
        await RunReaderOperationAsync(async token => { await _progressCapture; await SaveReadingProgressAsync(token); });
    }

    /// <summary>同步菜单、页码与方向入口；沉浸不会隐藏失败或待确认的外链操作。</summary>
    private void UpdateReadingPresentation()
    {
        ReaderTitleBar.Visibility = ReaderToolbar.Visibility = _immersive ? Visibility.Collapsed : Visibility.Visible;
        ImmersiveMenu.Visibility = _immersive ? Visibility.Visible : Visibility.Collapsed;
        RestoreReaderMenu.Content = $"{Math.Max(0, _pageIndex + 1)} / {_chapters.Count} · 显示菜单";
        ImmersivePrevious.IsEnabled = PreviousPageButton.IsEnabled;
        ImmersiveNext.IsEnabled = NextPageButton.IsEnabled;
        ReadingDirectionChoice.Visibility = _kind is ReadingKind.Pdf or ReadingKind.Comic ? Visibility.Visible : Visibility.Collapsed;
        ReadingDirectionChoice.IsEnabled = !_busy && !_closing;
        ReaderFooter.Visibility = _immersive && ReaderStatus.Severity == InfoBarSeverity.Success && _externalLink is null
            ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>视口尺寸变化时重新适配当前图像，原始倍率下保持全页可见，放大后才滚动浏览。</summary>
    /// <param name="sender">阅读区域。</param><param name="args">新的布局尺寸。</param>
    private void BookSurfaceSizeChanged(object sender, SizeChangedEventArgs args) => FitRasterPage();

    /// <summary>根据实际已解码比例适配整页，避免将页面平移误识别为纵向翻页。</summary>
    private void FitRasterPage()
    {
        if (BookImage.Source is not BitmapImage bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 ||
            BookSurface.ActualWidth <= 0 || BookSurface.ActualHeight <= 0) return;
        BookImage.Width = Math.Min(BookSurface.ActualWidth, BookSurface.ActualHeight * bitmap.PixelWidth / bitmap.PixelHeight) * _readingScale;
    }

    /// <summary>只为未放大的图像页记录单指触摸；第二指到来立即取消翻页候选。</summary>
    /// <param name="sender">图像视口。</param><param name="args">按下指针及坐标。</param>
    private void RasterPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
        _touchPointers.Add(args.Pointer.PointerId);
        if (_touchPointers.Count != 1) { _swipeStart = null; return; }
        if (_busy || !_pageReady || _kind is not (ReadingKind.Pdf or ReadingKind.Comic) || _readingScale > 1 ||
            ImageScroll.ZoomFactor > 1.01 || args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
        _swipeStart = args.GetCurrentPoint(ImageScroll).Position;
        _swipePointer = args.Pointer.PointerId;
    }

    /// <summary>按设定方向把清晰的单轴滑动交给串行翻页；缩放、斜滑和短距离触摸不改变页码。</summary>
    /// <param name="sender">图像视口。</param><param name="args">释放指针及坐标。</param>
    private async void RasterPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
        var start = _swipeStart;
        _touchPointers.Remove(args.Pointer.PointerId);
        _swipeStart = null;
        if (start is null || args.Pointer.PointerId != _swipePointer || _busy || ImageScroll.ZoomFactor > 1.01 || _readingScale > 1) return;
        var end = args.GetCurrentPoint(ImageScroll).Position;
        var primary = _readingDirection == 2 ? end.Y - start.Value.Y : end.X - start.Value.X;
        var cross = _readingDirection == 2 ? end.X - start.Value.X : end.Y - start.Value.Y;
        if (Math.Abs(primary) < 80 || Math.Abs(primary) <= Math.Abs(cross) * 1.5) return;
        var step = primary < 0 ? 1 : -1;
        if (_readingDirection == 1) step = -step;
        await TurnRasterPageAsync(step);
    }

    /// <summary>取消触摸候选，失去指针或系统取消不能留下下一次误触发的起点。</summary>
    /// <param name="sender">图像视口。</param><param name="args">取消或捕获丢失通知。</param>
    private void RasterPointerCancelled(object sender, PointerRoutedEventArgs args)
    { _swipeStart = null; _touchPointers.Remove(args.Pointer.PointerId); }

    /// <summary>双击或双触在原位和 2.5 倍之间切换，与源阅读器一致；失败明确显示。</summary>
    /// <param name="sender">图像视口。</param><param name="args">双击手势，处理后不继续冒泡。</param>
    private void RasterDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (_busy || !_pageReady || _kind is not (ReadingKind.Pdf or ReadingKind.Comic)) return;
        _swipeStart = null;
        args.Handled = true;
        if (!ImageScroll.ChangeView(0, 0, ImageScroll.ZoomFactor > 1.01 ? 1 : 2.5f, disableAnimation: true))
            SetReaderStatus("缩放未应用", "页面视口暂时无法缩放，请重试。", InfoBarSeverity.Error);
    }

    /// <summary>在图像区域处理方向键；缩放时保留原生滚动行为，Escape 始终恢复阅读菜单。</summary>
    /// <param name="sender">阅读根节点。</param><param name="args">按键事件，成功识别后标记已处理。</param>
    private async void ReaderKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && _immersive) { _immersive = false; UpdateReadingPresentation(); args.Handled = true; return; }
        if (_busy || _kind is not (ReadingKind.Pdf or ReadingKind.Comic) || _readingScale > 1 || ImageScroll.ZoomFactor > 1.01) return;
        // 工具栏选择框仍使用方向键编辑自己的值；只接管图像区域内的按键。
        var focus = args.OriginalSource as DependencyObject;
        while (focus is not null && !ReferenceEquals(focus, ImageScroll)) focus = VisualTreeHelper.GetParent(focus);
        if (focus is null) return;
        var next = _readingDirection switch { 1 => VirtualKey.Left, 2 => VirtualKey.Down, _ => VirtualKey.Right };
        var previous = _readingDirection switch { 1 => VirtualKey.Right, 2 => VirtualKey.Up, _ => VirtualKey.Left };
        if (args.Key != next && args.Key != previous) return;
        args.Handled = true;
        await TurnRasterPageAsync(args.Key == next ? 1 : -1);
    }

    /// <summary>在当前目录边界内串行翻页，不跨越书籍或在加载时排队旧输入。</summary>
    /// <param name="step">可信输入固定为 -1 或 1。</param><returns>翻页完成或目录边界无需操作后结束。</returns>
    private Task TurnRasterPageAsync(int step)
    {
        var page = _pageIndex + step;
        return page >= 0 && page < _chapters.Count ? RunReaderOperationAsync(token => ShowPageAsync(page, token)) : Task.CompletedTask;
    }
}
