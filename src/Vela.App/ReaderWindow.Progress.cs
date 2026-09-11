using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Infrastructure;
using Vela.ContentProbe;

namespace Vela.App;

public sealed partial class ReaderWindow
{
    /// <summary>当前内容摘要对应的逐章滚动位置；换内容时清空，不混用其他版本的章节偏移。</summary>
    private readonly Dictionary<int, double> _chapterOffsets = [];
    /// <summary>当前页已成功显示；翻页开始即清除，防止失败页面覆盖旧的成功位置。</summary>
    private bool _pageReady;
    /// <summary>每秒采集一次实际滚动，只在位置变化时落盘；关闭前停止并等待任务。</summary>
    private readonly DispatcherTimer _progressClock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>唯一进行中的滚动采集与保存任务，翻页、重开和关闭必须等待。</summary>
    private Task _progressCapture = Task.CompletedTask;
    /// <summary>内存快照尚未成功写入；失败后保持为 true，显式重试不能因偏移未变而跳过保存。</summary>
    private bool _progressDirty;

    /// <summary>采集已显示文本位置；操作忙碌或尚有采集任务时跳过本次时钟，失败明确显示并暂停自动保存。</summary>
    /// <param name="sender">一秒采集时钟。</param><param name="args">Tick 通知。</param>
    private void ProgressClockTick(object? sender, object args)
    {
        if (_busy || _closing || _closed || !_pageReady || !_progressCapture.IsCompleted) return;
        _progressCapture = CaptureProgressTickAsync();
    }

    /// <summary>保存时钟采集或显示明确失败后结束，供导航/关闭等待；失败保留脏状态并停止重复自动写入。</summary>
    /// <returns>采集与保存成功，或失败已显示且自动采集停止后完成。</returns>
    private async Task CaptureProgressTickAsync()
    {
        try { await CaptureReadingPositionAsync(CancellationToken.None); }
        catch (Exception error)
        {
            _progressClock.Stop();
            SetReaderStatus("续读保存失败", error.GetType().Name, InfoBarSeverity.Error);
        }
    }

    /// <summary>读取当前章真实位置，变化后保存完整快照；调用方串行等待，不能与导航或释放 WebView 并发。</summary>
    /// <param name="token">调用方的取消信号；关闭最终保存使用独立未取消信号。</param>
    /// <returns>位置未变或原子保存完成后返回，浏览器读取和磁盘错误向上传播。</returns>
    private async Task CaptureReadingPositionAsync(CancellationToken token)
    {
        if (!_pageReady || _pageIndex < 0 || _kind is not (ReadingKind.Epub or ReadingKind.Text)) return;
        var offset = _kind == ReadingKind.Text ? TextScroll.VerticalOffset : await ReadEpubOffsetAsync(token);
        token.ThrowIfCancellationRequested();
        if (!_progressDirty && _chapterOffsets.TryGetValue(_pageIndex, out var saved) && Math.Abs(offset - saved) < 0.5) return;
        _chapterOffsets[_pageIndex] = offset;
        await SaveReadingProgressAsync(token);
    }

    /// <summary>复制逐章偏移再保存，避免异步序列化期间 UI 改动字典。</summary>
    /// <param name="token">取消不提交新快照。</param><returns>原子写入完成，失败向调用方传播。</returns>
    private async Task SaveReadingProgressAsync(CancellationToken token)
    {
        _progressDirty = true;
        await _progressStore.SaveAsync(new ReadingProgress(_contentHash, _pageIndex, _readingScale, ReaderRoot.ActualTheme == ElementTheme.Dark)
            { ChapterOffsets = new Dictionary<int, double>(_chapterOffsets), Direction = _readingDirection }, token);
        _progressDirty = false;
    }

    /// <summary>从隔离 EPUB 顶层文档读取滚动位置；只执行宿主常量表达式，书籍脚本保持禁用。</summary>
    /// <param name="token">取消读取信号；与章节导航一样最长等待 30 秒。</param>
    /// <returns>实际非负 CSS 像素；缺失、异常或非有限值明确抛错。</returns>
    private async Task<double> ReadEpubOffsetAsync(CancellationToken token)
    {
        var json = await EpubView.CoreWebView2.ExecuteScriptAsync("window.scrollY").AsTask(token).WaitAsync(TimeSpan.FromSeconds(30), token);
        return ParseEpubOffset(json);
    }

    /// <summary>把浏览器 JSON 结果校验为真实滚动偏移，null 不当作零。</summary>
    /// <param name="json">宿主脚本的 JSON 数值结果。</param><returns>非负有限像素值；异常结果抛出。</returns>
    private static double ParseEpubOffset(string json)
    {
        using var value = JsonDocument.Parse(json);
        if (value.RootElement.ValueKind != JsonValueKind.Number || !value.RootElement.TryGetDouble(out var offset) || !double.IsFinite(offset) || offset < 0)
            throw new InvalidDataException("无法读取章节滚动位置。");
        return offset;
    }

    /// <summary>在当前页布局完成后恢复该章偏移；页面变短时保存浏览器/原生实际夹紧后的值。</summary>
    /// <param name="index">刚成功加载的章节索引。</param><param name="token">本次页面操作取消信号。</param>
    /// <returns>位置已应用并校验；不保存尚未显示的目标值。</returns>
    private async Task RestoreReadingPositionAsync(int index, CancellationToken token)
    {
        var offset = _chapterOffsets.GetValueOrDefault(index);
        if (_kind == ReadingKind.Text)
        {
            TextScroll.UpdateLayout();
            await RestoreTextOffsetAsync(offset, token);
            _chapterOffsets[index] = TextScroll.VerticalOffset;
        }
        else if (_kind == ReadingKind.Epub)
        {
            // 只插入已校验的有限数值；不把书籍正文、链接或属性拼接为脚本。
            var expectedUri = JsonSerializer.Serialize(BookPath.ToUri(_webPolicy!.Origin, _chapters[index].Path).AbsoluteUri);
            var json = await EpubView.CoreWebView2.ExecuteScriptAsync(
                $"(() => {{ const current = new URL(window.location.href); current.hash = ''; return current.href === {expectedUri} ? (window.scrollTo({{top:{offset.ToString(CultureInfo.InvariantCulture)},left:0,behavior:'instant'}}), window.scrollY) : null; }})()")
                .AsTask(token).WaitAsync(TimeSpan.FromSeconds(30), token);
            _chapterOffsets[index] = ParseEpubOffset(json);
        }
    }

    /// <summary>等待原生文本视口实际恢复，避免将异步 ChangeView 提交误当作位置已应用。</summary>
    /// <param name="offset">当前章节的已校验 DIP 偏移，超出新排版高度时夹紧。</param>
    /// <param name="token">页面取消信号；最多等待与页面导航相同的 30 秒。</param>
    /// <returns>最终视口已到达目标后完成；无法提交或超时明确失败。</returns>
    private async Task RestoreTextOffsetAsync(double offset, CancellationToken token)
    {
        var target = Math.Clamp(offset, 0, TextScroll.ScrollableHeight);
        if (Math.Abs(TextScroll.VerticalOffset - target) < 0.5) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>只接受已结束且到达夹紧目标的视口事件。</summary>
        /// <param name="sender">当前原生文本视口。</param><param name="args">滚动是否仍在进行。</param>
        void Changed(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (!args.IsIntermediate && Math.Abs(TextScroll.VerticalOffset - Math.Min(target, TextScroll.ScrollableHeight)) < 0.5)
                completion.TrySetResult();
        }
        TextScroll.ViewChanged += Changed;
        try
        {
            if (!TextScroll.ChangeView(null, target, null, disableAnimation: true)) throw new IOException("无法恢复文本滚动位置。");
            if (Math.Abs(TextScroll.VerticalOffset - target) < 0.5) return;
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        }
        finally { TextScroll.ViewChanged -= Changed; }
    }
}
