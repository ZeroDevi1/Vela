using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.ContentProbe;
using Vela.Domain;
using Vela.Infrastructure;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Vela.App;

/// <summary>固定账号的书籍阅读窗口；只渲染当前客户端读取的独占临时文件。</summary>
public sealed partial class ReaderWindow : Window
{
    /// <summary>当前书籍归档，重试/关闭时先取消资源请求再释放。</summary>
    private SafeBookArchive? _bookArchive;
    /// <summary>EPUB 当前会话 origin 与资源访问规则，切书即丢弃。</summary>
    private BookWebPolicy? _webPolicy;
    /// <summary>Windows PDF 文档，生命周期受对应输入流约束。</summary>
    private PdfDocument? _pdf;
    /// <summary>PDF 保持打开的随机访问输入流，切书时关闭以解除文件锁。</summary>
    private IRandomAccessStream? _pdfInput;
    /// <summary>当前完整有界 TXT 文本；界面每次只显示一个有界片段。</summary>
    private string? _text;
    /// <summary>单个 TXT 页面最大 UTF-16 字符数，避免一次性排版整个 16 MiB 文件。</summary>
    private const int TextPageCharacters = 6_000;
    /// <summary>当前目录，以它和 _pageIndex 为唯一导航事实源。</summary>
    private IReadOnlyList<BookChapter> _chapters = Array.Empty<BookChapter>();
    /// <summary>当前成功渲染的零基页码；未打开时为 -1。</summary>
    private int _pageIndex = -1;
    /// <summary>当前内容路径类型，决定原生渲染方法。</summary>
    private ReadingKind _kind;
    /// <summary>正在执行的打开/翻页操作，关闭时先取消并等待它结束。</summary>
    private Task? _operation;
    /// <summary>当前 UI 操作取消源，按钮取消或窗口关闭时触发。</summary>
    private CancellationTokenSource? _operationCancellation;
    /// <summary>整个书籍的资源请求取消源；跨章保持，切书取消。</summary>
    private CancellationTokenSource? _bookLifetime;
    /// <summary>UI 操作是否进行中，阻止重复命令竞争同一渲染资源。</summary>
    private bool _busy;
    /// <summary>已开始异步关闭，禁止接受新命令。</summary>
    private bool _closing;
    /// <summary>已完成最终关闭，异步回调不再触碰 UI。</summary>
    private bool _closed;
    /// <summary>当前排版/图像缩放倍率，范围 0.5–2。</summary>
    private double _readingScale = 1;
    /// <summary>只有用户点击外链后才保存，宿主按钮再显式交给默认浏览器。</summary>
    private Uri? _externalLink;

    /// <summary>本窗口独占的认证客户端，关闭时释放。</summary>
    private readonly MediaServerClient _client;
    /// <summary>已验证来源的书籍详情；窗口生命周期内不切换。</summary>
    private readonly MediaItem _item;
    /// <summary>本窗口唯一临时文件，关闭并释放渲染资源后删除。</summary>
    private string? _localFile;
    /// <summary>固定账号与条目隔离的本地续读存储。</summary>
    private readonly ReadingProgressStore _progressStore;
    /// <summary>当前已完整下载的书籍摘要；尚未读取时为空。</summary>
    private string _contentHash = "";
    /// <summary>本次打开待恢复的章节索引，只在完整渲染后成为当前页。</summary>
    private int _resumePage;

    /// <summary>绑定书籍及认证客户端；构造成功后由窗口负责释放客户端。</summary>
    /// <param name="client">只属于当前阅读窗口的固定账号客户端。</param>
    /// <param name="item">当前账号已读取的 Book 详情。</param>
    /// <param name="accountId">本地账号稳定身份，用于隔离续读记录。</param>
    public ReaderWindow(MediaServerClient client, MediaItem item, Guid accountId)
    {
        _client = client;
        _item = item;
        _progressStore = new ReadingProgressStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vela", "client", "reading-progress"), accountId, item.Id);
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        ReaderTitleBar.Title = item.Name;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 1100));
        AppWindow.Closing += ReaderClosing;
        ReaderRoot.Loaded += ReaderLoaded;
        _progressClock.Tick += ProgressClockTick;
        ReaderRoot.KeyDown += ReaderKeyDown;
        // ScrollViewer 会处理触摸路由，仍观察原始事件以区分单指翻页与多指缩放。
        ImageScroll.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(RasterPointerPressed), true);
        ImageScroll.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(RasterPointerReleased), true);
        ImageScroll.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(RasterPointerCancelled), true);
        ImageScroll.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(RasterPointerCancelled), true);
    }

    /// <summary>首次显示后下载并渲染当前书籍，任务纳入统一取消与关闭等待。</summary>
    /// <param name="sender">根布局。</param><param name="args">加载事件。</param>
    private async void ReaderLoaded(object sender, RoutedEventArgs args)
    {
        ReaderRoot.Loaded -= ReaderLoaded;
        await RunReaderOperationAsync(OpenServerBookAsync);
    }

    /// <summary>显式重试当前书籍，只有成功下载后才交付本地渲染器。</summary>
    /// <param name="sender">重新打开按钮。</param><param name="args">点击事件。</param>
    private async void OpenBookClicked(object sender, RoutedEventArgs args) =>
        await RunReaderOperationAsync(OpenServerBookAsync);

    /// <summary>清理旧渲染状态，在独占文件中读取当前书籍，再打开已完整下载的文件。</summary>
    /// <param name="token">当前操作取消信号。</param>
    /// <returns>首章渲染完成后返回；失败和取消保持显式状态。</returns>
    private async Task OpenServerBookAsync(CancellationToken token)
    {
        _progressClock.Stop();
        await _progressCapture;
        await CaptureReadingPositionAsync(token);
        await ReleaseBookAsync();
        DeleteLocalBook();
        if (_item.Metadata.BookFormat is not ("epub" or "pdf" or "cbz" or "zip" or "txt"))
            throw new NotSupportedException("书籍格式不支持。");
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "reading");
        Directory.CreateDirectory(directory);
        _localFile = Path.Combine(directory, Guid.NewGuid().ToString("N") + "." + _item.Metadata.BookFormat);
        try
        {
            SetReaderStatus("正在读取书籍", "正在从服务器获取当前书籍，可取消。", InfoBarSeverity.Informational);
            await using (var output = new FileStream(_localFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                await _client.ReadBookAsync(_item, output, token);
            // 内容发生替换时重新从头阅读，不能把旧版章节位置应用到另一份文件。
            await using (var input = File.OpenRead(_localFile))
                _contentHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input, token));
            var saved = await _progressStore.LoadAsync(token);
            _resumePage = saved?.ContentHash == _contentHash ? saved.Page : 0;
            _chapterOffsets.Clear();
            if (saved?.ContentHash == _contentHash)
                foreach (var entry in saved.ChapterOffsets) _chapterOffsets.Add(entry.Key, entry.Value);
            _progressDirty = false;
            if (saved is not null)
            {
                _readingScale = saved.Scale;
                ReadingZoom.Value = saved.Scale * 100;
                ReaderRoot.RequestedTheme = saved.Dark ? ElementTheme.Dark : ElementTheme.Light;
                _readingDirection = saved.Direction;
                ReadingDirectionChoice.SelectedIndex = _readingDirection;
            }
            await OpenBookAsync(_localFile, token);
        }
        catch
        {
            // 下载或渲染失败先释放文件句柄，再删除当前窗口独占文件；不清理其他阅读窗口。
            await ReleaseBookAsync();
            DeleteLocalBook();
            throw;
        }
    }

    /// <summary>删除本窗口生成的单个临时文件；删除失败向上传递，禁止默默留下失败缓存。</summary>
    private void DeleteLocalBook()
    {
        if (_localFile is null) return;
        File.Delete(_localFile);
        _localFile = null;
    }
    /// <summary>取消当前打开或页面解码，不把取消记为渲染成功。</summary>
    /// <param name="sender">取消按钮。</param><param name="args">点击事件。</param>
    private void CancelReadClicked(object sender, RoutedEventArgs args) => _operationCancellation?.Cancel();

    /// <summary>跳至当前页之前一页；开头按钮本身禁用。</summary>
    /// <param name="sender">上一页按钮。</param><param name="args">点击事件。</param>
    private async void PreviousPageClicked(object sender, RoutedEventArgs args) =>
        await RunReaderOperationAsync(token => ShowPageAsync(_pageIndex - 1, token));

    /// <summary>跳至当前页之后一页；末尾按钮本身禁用。</summary>
    /// <param name="sender">下一页按钮。</param><param name="args">点击事件。</param>
    private async void NextPageClicked(object sender, RoutedEventArgs args) =>
        await RunReaderOperationAsync(token => ShowPageAsync(_pageIndex + 1, token));

    /// <summary>以原生目录选择切换实际页面，程序同步目录时不重复发起加载。</summary>
    /// <param name="sender">目录选择控件。</param><param name="args">选择变化。</param>
    private async void ChapterSelected(object sender, SelectionChangedEventArgs args)
    {
        if (_busy || ChapterPicker.SelectedIndex < 0 || ChapterPicker.SelectedIndex == _pageIndex) return;
        var selected = ChapterPicker.SelectedIndex;
        await RunReaderOperationAsync(token => ShowPageAsync(selected, token));
    }

    /// <summary>应用用户缩放值并重新生成当前页面；初始化时不启动渲染。</summary>
    /// <param name="sender">缩放控件。</param><param name="args">百分比缩放值。</param>
    private async void ReadingZoomChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        _readingScale = args.NewValue / 100;
        if (_pageIndex >= 0 && !_busy) await RunReaderOperationAsync(token => ShowPageAsync(_pageIndex, token));
    }

    /// <summary>切换原生主题与 EPUB 底色，不运行书籍脚本修改样式。</summary>
    /// <param name="sender">主题按钮。</param><param name="args">点击事件。</param>
    private async void ReaderThemeClicked(object sender, RoutedEventArgs args)
    {
        if (_busy) return;
        ReaderRoot.RequestedTheme = ReaderRoot.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        if (_pageIndex >= 0)
            await RunReaderOperationAsync(token => ShowPageAsync(_pageIndex, token));
    }

    /// <summary>只响应用户明确点击的外链按钮，不接受文档自动发起的系统导航。</summary>
    /// <param name="sender">打开外链按钮。</param><param name="args">点击事件。</param>
    private async void OpenExternalLinkClicked(object sender, RoutedEventArgs args)
    {
        var uri = _externalLink;
        if (uri is null || uri.Scheme is not ("http" or "https")) return;
        if (!await Windows.System.Launcher.LaunchUriAsync(uri))
            SetReaderStatus("外链未打开", "系统未能打开默认浏览器。", InfoBarSeverity.Error);
    }

    /// <summary>串行化用户读取命令并显示失败/取消；清理完成前不允许关闭窗口。</summary>
    /// <param name="action">接收当前操作取消信号的实际读取行为。</param>
    /// <returns>操作及异常展示完成时结束；忙碌或关闭期间不接受重复命令。</returns>
    private async Task RunReaderOperationAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _closing || _closed) return;
        _busy = true;
        _operationCancellation = new CancellationTokenSource();
        UpdateReaderControls();
        try
        {
            _operation = action(_operationCancellation.Token);
            await _operation;
        }
        catch (OperationCanceledException) when (_operationCancellation.IsCancellationRequested)
        {
            SetReaderStatus("已取消", "本次读取没有标记为完成。", InfoBarSeverity.Informational);
        }
        catch (Exception error)
        {
            SetReaderStatus("阅读失败", $"读取失败（{error.GetType().Name}）。请重新打开重试。", InfoBarSeverity.Error);
        }
        finally
        {
            _operation = null;
            _operationCancellation.Dispose();
            _operationCancellation = null;
            ChapterPicker.SelectedIndex = _pageIndex;
            _busy = false;
            UpdateReaderControls();
        }
    }

    /// <summary>切换书籍时取消旧资源、打开并校验新内容，再生成第一页。</summary>
    /// <param name="location">本窗口刚完整下载的本机绝对路径。</param>
    /// <param name="cancellationToken">本次打开取消信号。</param>
    /// <returns>第一页真正显示后完成；任何格式/大小/网络/渲染失败向上抛出。</returns>
    private async Task OpenBookAsync(string location, CancellationToken cancellationToken)
    {
        await ReleaseBookAsync();
        _bookLifetime = new CancellationTokenSource();
        try
        {
        SetReaderStatus("正在打开", "正在验证书籍结构并读取目录。", InfoBarSeverity.Informational);
        {
            if (!Path.IsPathFullyQualified(location) || new Uri(Path.GetFullPath(location)).IsUnc)
                throw new ArgumentException("书籍缓存路径无效。");
            var length = new FileInfo(location).Length;
            if (length > BookLimits.MaxBookBytes) throw new InvalidDataException("书籍超过 512 MiB。");
            switch (Path.GetExtension(location).ToLowerInvariant())
            {
                case ".epub":
                    _bookArchive = await SafeBookArchive.OpenFileAsync(location, cancellationToken);
                    _chapters = await Task.Run(() => BookIndex.EpubAsync(_bookArchive, cancellationToken), cancellationToken);
                    _webPolicy = new BookWebPolicy(_bookArchive);
                    _kind = ReadingKind.Epub;
                    await EnsureReaderWebViewAsync(cancellationToken);
                    break;
                case ".cbz":
                case ".zip":
                    _bookArchive = await SafeBookArchive.OpenFileAsync(location, cancellationToken);
                    _chapters = BookIndex.Comic(_bookArchive.Paths);
                    _kind = ReadingKind.Comic;
                    break;
                case ".pdf":
                    var file = new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
                    _pdfInput = file.AsRandomAccessStream();
                    if (file.Length > BookLimits.MaxBookBytes) throw new InvalidDataException("PDF 大小在打开时超过限制。");
                    _pdf = await PdfDocument.LoadFromStreamAsync(_pdfInput).AsTask(cancellationToken);
                    if (_pdf.PageCount is 0 or > BookLimits.MaxEntries) throw new InvalidDataException("PDF 页数超出 1–10000 页限制。");
                    _chapters = Enumerable.Range(0, checked((int)_pdf.PageCount)).Select(index => new BookChapter
                        { Path = index.ToString(System.Globalization.CultureInfo.InvariantCulture), Title = $"第 {index + 1} 页" }).ToArray();
                    _kind = ReadingKind.Pdf;
                    break;
                case ".txt":
                    await using (var input = new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous))
                    {
                        if (input.Length > BookLimits.MaxTextBytes) throw new InvalidDataException("TXT 超过 16 MiB。");
                        var bytes = new byte[checked((int)input.Length)];
                        await input.ReadExactlyAsync(bytes, cancellationToken);
                        _text = await Task.Run(() => BookText.Decode(bytes), cancellationToken);
                    }
                    var count = Math.Max(1, (_text.Length + TextPageCharacters - 1) / TextPageCharacters);
                    _chapters = Enumerable.Range(0, count).Select(index => new BookChapter
                        { Path = index.ToString(System.Globalization.CultureInfo.InvariantCulture), Title = $"文本 {index + 1} / {count}" }).ToArray();
                    _kind = ReadingKind.Text;
                    break;
                default: throw new NotSupportedException("请选择 EPUB、PDF、CBZ、ZIP 或 TXT。");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        ChapterPicker.ItemsSource = _chapters;
        await ShowPageAsync(Math.Clamp(_resumePage, 0, _chapters.Count - 1), cancellationToken);
        }
        catch
        {
            // 打开失败不保留半初始化的文档、文件锁或网页会话。
            await ReleaseBookAsync();
            throw;
        }
    }

    /// <summary>实际渲染一页；仅在成功后提交目录选择和页码，失败保留明确状态。</summary>
    /// <param name="index">目录中的零基索引。</param><param name="cancellationToken">本次翻页取消信号。</param>
    /// <returns>对应渲染器完成后结束；WebView 必须收到成功导航，图像必须完成解码。</returns>
    private async Task ShowPageAsync(int index, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= _chapters.Count) throw new ArgumentOutOfRangeException(nameof(index));
        // 先保存仍可见的旧页，再开始替换内容；失败的新页不能覆盖旧章的滚动偏移。
        _progressClock.Stop();
        await _progressCapture;
        await CaptureReadingPositionAsync(cancellationToken);
        _pageReady = false;
        EpubView.Visibility = Visibility.Collapsed;
        ImageScroll.Visibility = Visibility.Collapsed;
        TextScroll.Visibility = Visibility.Collapsed;
        switch (_kind)
        {
            case ReadingKind.Epub:
                EpubView.Visibility = Visibility.Visible;
                await NavigateChapterAsync(_chapters[index].Path, cancellationToken);
                break;
            case ReadingKind.Comic:
                await DisplayImageAsync(await _bookArchive!.ReadAsync(_chapters[index].Path, cancellationToken), cancellationToken);
                break;
            case ReadingKind.Pdf:
                using (var page = _pdf!.GetPage((uint)index))
                using (var image = new InMemoryRandomAccessStream())
                {
                    var width = Math.Clamp((uint)Math.Round(Math.Max(240, BookSurface.ActualWidth) * ReaderRoot.XamlRoot.RasterizationScale * _readingScale), 240U, 4096U);
                    // 宽高都限制在 4096 像素，极长 PDF 页面不能仅靠宽度预算绕过内存上限。
                    var size = page.Size;
                    if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0)
                        throw new InvalidDataException("PDF 页面尺寸无效。");
                    var factor = Math.Min(width / size.Width, 4096 / size.Height);
                    await page.RenderToStreamAsync(image, new PdfPageRenderOptions
                    {
                        DestinationWidth = Math.Max(1U, (uint)Math.Round(size.Width * factor)),
                        DestinationHeight = Math.Max(1U, (uint)Math.Round(size.Height * factor))
                    }).AsTask(cancellationToken);
                    image.Seek(0);
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(image).AsTask(cancellationToken);
                    BookImage.Source = bitmap;
                    BookImage.Width = Math.Max(240, BookSurface.ActualWidth) * _readingScale;
                    ImageScroll.Visibility = Visibility.Visible;
                }
                break;
            case ReadingKind.Text:
                var start = index * TextPageCharacters;
                var end = Math.Min(_text!.Length, start + TextPageCharacters);
                if (start > 0 && start < _text.Length && char.IsLowSurrogate(_text[start]) && char.IsHighSurrogate(_text[start - 1])) start++;
                if (end < _text.Length && end > 0 && char.IsHighSurrogate(_text[end - 1])) end++;
                BookTextView.Text = _text[start..end];
                BookTextView.FontSize = 18 * _readingScale;
                TextScroll.Visibility = Visibility.Visible;
                TextScroll.ChangeView(null, 0, null, disableAnimation: true);
                break;
            default: throw new InvalidOperationException("尚未打开书籍。");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await RestoreReadingPositionAsync(index, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _pageIndex = index;
        _pageReady = true;
        FitRasterPage();
        ChapterPicker.SelectedIndex = index;
        ImageScroll.ChangeView(0, 0, 1, disableAnimation: true);
        SetReaderStatus($"{index + 1} / {_chapters.Count}", _chapters[index].Title, InfoBarSeverity.Success);
        // 只有真实渲染完成的位置可保存；写失败交给操作边界显示，不假称续读已保存。
        await SaveReadingProgressAsync(cancellationToken);
        _progressClock.Start();
    }

    /// <summary>通过 Windows 图像解码器验证并显示实际漫画页，解码尺寸限制为可见视口预算。</summary>
    /// <param name="bytes">已通过归档长度和 CRC 的图片字节。</param><param name="cancellationToken">解码取消信号。</param>
    /// <returns>BitmapImage 真正加载后完成；伪装格式、非法尺寸或解码失败抛异常。</returns>
    private async Task DisplayImageAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(bytes, writable: false);
        using var input = buffer.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (ulong)decoder.PixelWidth * decoder.PixelHeight > 100_000_000)
            throw new InvalidDataException("图像尺寸无效或超过一亿像素安全预算。");
        input.Seek(0);
        var width = Math.Max(240, BookSurface.ActualWidth) * _readingScale;
        var decodeFactor = Math.Min(Math.Clamp(width * ReaderRoot.XamlRoot.RasterizationScale, 240, 4096) / decoder.PixelWidth, 4096d / decoder.PixelHeight);
        var bitmap = new BitmapImage
        {
            DecodePixelWidth = Math.Max(1, (int)Math.Round(decoder.PixelWidth * decodeFactor)),
            DecodePixelHeight = Math.Max(1, (int)Math.Round(decoder.PixelHeight * decodeFactor))
        };
        await bitmap.SetSourceAsync(input).AsTask(cancellationToken);
        BookImage.Source = bitmap;
        BookImage.Width = width;
        ImageScroll.Visibility = Visibility.Visible;
    }

    /// <summary>取消本书 WebView 请求并等待资源收尾，再关闭归档/PDF 文件。</summary>
    /// <returns>所有旧书资源已释放后完成；失败传播，不能继续宣称已切换书籍。</returns>
    private async Task ReleaseBookAsync()
    {
        _progressClock.Stop();
        await _progressCapture;
        _pageReady = false;
        _bookLifetime?.Cancel();
        _webPolicy = null;
        if (_webReady) EpubView.CoreWebView2.Stop();
        await DrainWebResourcesAsync();
        if (_bookArchive is not null) { await _bookArchive.DisposeAsync(); _bookArchive = null; }
        _pdf = null;
        _pdfInput?.Dispose();
        _pdfInput = null;
        _text = null;
        _bookLifetime?.Dispose();
        _bookLifetime = null;
        _chapters = Array.Empty<BookChapter>();
        _pageIndex = -1;
        _kind = ReadingKind.None;
        BookImage.Source = null;
        BookTextView.Text = string.Empty;
        ChapterPicker.ItemsSource = null;
        EpubView.Visibility = ImageScroll.Visibility = TextScroll.Visibility = Visibility.Collapsed;
        _externalLink = null;
        ExternalLinkButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>系统关闭先取消进行中的读取，等资源释放后再次执行真正关闭。</summary>
    /// <param name="sender">应用窗口。</param><param name="args">可取消关闭事件。</param>
    private async void ReaderClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        _progressClock.Stop();
        _operationCancellation?.Cancel();
        try
        {
            // 命令外层负责展示原始失败；关闭这里只等待实际任务退场。
            if (_operation is { } running)
            {
                try { await running; }
                catch (OperationCanceledException) { }
                catch (Exception error) { SetReaderStatus("关闭前读取失败", error.GetType().Name, InfoBarSeverity.Error); }
            }
            await _progressCapture;
            await CaptureReadingPositionAsync(CancellationToken.None);
            await ReleaseBookAsync();
            DeleteLocalBook();
            if (_webReady) EpubView.Close();
            _client.Dispose();
            _closed = true;
            AppWindow.Closing -= ReaderClosing;
            Close();
        }
        catch (Exception error)
        {
            _closing = false;
            SetReaderStatus("关闭失败", error.GetType().Name, InfoBarSeverity.Error);
        }
    }

    /// <summary>根据当前操作和真实目录控制原生按钮，不提供无法执行的翻页入口。</summary>
    private void UpdateReaderControls()
    {
        OpenBookButton.IsEnabled = !_busy && !_closing;
        CancelReadButton.IsEnabled = _busy && !_closing;
        ChapterPicker.IsEnabled = !_busy && _chapters.Count > 0;
        PreviousPageButton.IsEnabled = !_busy && _pageIndex > 0;
        NextPageButton.IsEnabled = !_busy && _pageIndex >= 0 && _pageIndex + 1 < _chapters.Count;
        ReadingZoom.IsEnabled = !_busy;
        UpdateReadingPresentation();
    }

    /// <summary>更新原生可访问状态栏，关闭后丢弃迟到回调。</summary>
    /// <param name="title">明确状态。</param><param name="message">用户可读原因，不记录远程凭据。</param><param name="severity">结果严重级别。</param>
    private void SetReaderStatus(string title, string message, InfoBarSeverity severity)
    {
        if (_closed) return;
        ReaderStatus.Title = title;
        ReaderStatus.Message = message;
        ReaderStatus.Severity = severity;
        UpdateReadingPresentation();
    }

    /// <summary>真实打开内容使用的渲染路径。</summary>
    private enum ReadingKind
    {
        /// <summary>没有有效书籍。</summary>
        None,
        /// <summary>隔离 WebView2 EPUB。</summary>
        Epub,
        /// <summary>本地 ZIP/CBZ 图片。</summary>
        Comic,
        /// <summary>Windows PDF 渲染。</summary>
        Pdf,
        /// <summary>严格解码并分页的 TXT。</summary>
        Text
    }
}
