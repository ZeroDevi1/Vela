using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>指针稳定 200ms 后读取预览，避免移动期间连续发出图片请求。</summary>
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    /// <summary>当前预览任务；切片或关闭前取消并等待。</summary>
    private Task _previewTask = Task.CompletedTask;
    /// <summary>当前请求取消源，指针变化或离开时取消。</summary>
    private CancellationTokenSource? _previewCancellation;
    /// <summary>指针最新目标时间，单位 100ns ticks。</summary>
    private long _previewTicks;
    /// <summary>每次指针变化递增，阻止旧请求回写新位置。</summary>
    private long _previewRevision;
    /// <summary>唯一缓存拼图的媒体、版本、分辨率和编号。</summary>
    private (string Item, string Source, int Width, int Sheet)? _previewKey;
    /// <summary>当前唯一拼图的压缩字节，最多 16 MiB，切片后丢弃。</summary>
    private byte[]? _previewBytes;

    /// <summary>按进度条上的指针位置安排预览，不改变播放位置。</summary>
    /// <param name="sender">播放进度条。</param>
    /// <param name="e">指针移动信息，坐标相对进度条。</param>
    private void PreviewPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        // 音频没有视频帧，使用进度滑块自带的时间提示，避免空缩略图遮挡音乐封面。
        if (_item.Type is "Audio" or "AudioBook" || _closed || !_loaded || _switchingEpisode || !Position.IsEnabled || Position.ActualWidth <= 0) return;
        _previewTicks = checked((long)(Math.Clamp(e.GetCurrentPoint(Position).Position.X / Position.ActualWidth, 0, 1) * Position.Maximum * TimeSpan.TicksPerSecond));
        _previewRevision++;
        _previewCancellation?.Cancel();
        SeekPreview.Visibility = Visibility.Visible;
        SeekPreviewImage.Source = null;
        SeekPreviewImage.Visibility = Visibility.Collapsed;
        var chapter = _item.Metadata.Chapters.Where(chapter => chapter.StartTicks <= _previewTicks)
            .OrderByDescending(chapter => chapter.StartTicks).FirstOrDefault();
        SeekPreviewText.Text = FormatPlaybackTime(_previewTicks / (double)TimeSpan.TicksPerSecond)
            + (!_chapterMarkersEnabled || string.IsNullOrWhiteSpace(chapter?.Name) ? "" : $" · {chapter.Name}");
        var point = e.GetCurrentPoint(Root).Position;
        SeekPreview.Margin = new Thickness(Math.Clamp(point.X - 110, 12, Math.Max(12, Root.ActualWidth - 244)), 0, 12, TransportPanel.ActualHeight + 40);
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    /// <summary>离开进度条即取消读取和隐藏预览，缓存可在同一版本下一次悬停复用。</summary>
    /// <param name="sender">进度条。</param>
    /// <param name="e">指针离开事件。</param>
    private void PreviewPointerExited(object sender, PointerRoutedEventArgs e) => StopPreview();

    /// <summary>停止计时和网络读取，使已完成但迟到的结果失效。</summary>
    private void StopPreview()
    {
        _previewRevision++;
        _previewTimer.Stop();
        _previewCancellation?.Cancel();
        SeekPreview.Visibility = Visibility.Collapsed;
    }

    /// <summary>串行提交最近一次预览，上一任务未退出时继续等待。</summary>
    /// <param name="sender">预览防抖计时器。</param>
    /// <param name="e">计时到期事件。</param>
    private void PreviewTimerTick(object? sender, object e)
    {
        _previewTimer.Stop();
        if (_closed || _switchingEpisode || SeekPreview.Visibility != Visibility.Visible) return;
        if (!_previewTask.IsCompleted) { _previewTimer.Start(); return; }
        _previewTask = ReadPreviewAsync(_previewRevision, _previewTicks);
    }

    /// <summary>读取当前版本拼图并裁剪目标帧；不匹配版本或无网格时显示暂无预览。</summary>
    /// <param name="revision">本次请求对应的指针版本。</param>
    /// <param name="ticks">本次目标媒体时间。</param>
    /// <returns>图片提交、取消或独立错误显示后完成，不中断媒体播放。</returns>
    private async Task ReadPreviewAsync(long revision, long ticks)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewCancellation = cancellation;
        try
        {
            var info = _item.Metadata.Trickplay.Where(info => info.MatchesSource(_source.Id)).OrderBy(info => info.Width).FirstOrDefault();
            if (info is null) { SeekPreviewText.Text += "\n此版本暂无服务端缩略图"; return; }
            var cell = info.Locate(ticks);
            var key = (_item.Id, info.SourceId, info.Width, cell.Sheet);
            var bytes = _previewKey == key ? _previewBytes : await _client.GetTrickplayImageAsync(_item.Id, info, cell.Sheet, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (revision != _previewRevision) return;
            if (bytes is null) { SeekPreviewText.Text += " · 预览图不存在"; return; }
            _previewKey = key;
            _previewBytes = bytes;
            // 解码器验证真实尺寸，再限制裁剪区域；压缩大小不能替代像素预算。
            using var memory = new MemoryStream(bytes, false);
            using var input = memory.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellation.Token);
            if ((long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000 || cell.X + info.Width > decoder.PixelWidth || cell.Y + info.Height > decoder.PixelHeight)
                throw new InvalidDataException("预览拼图尺寸与网格不一致。");
            var transform = new BitmapTransform { Bounds = new BitmapBounds { X = (uint)cell.X, Y = (uint)cell.Y, Width = (uint)info.Width, Height = (uint)info.Height } };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(cancellation.Token);
            var bitmap = new WriteableBitmap(info.Width, info.Height);
            using (var output = bitmap.PixelBuffer.AsStream()) await output.WriteAsync(pixels.DetachPixelData(), cancellation.Token);
            bitmap.Invalidate();
            if (!_closed && revision == _previewRevision)
            {
                SeekPreviewImage.Source = bitmap;
                SeekPreviewImage.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_closed && revision == _previewRevision) SeekPreviewText.Text += $" · 预览失败（{error.GetType().Name}）";
        }
        finally { if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null; }
    }
}
