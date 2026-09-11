using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Vela.ContentProbe;

namespace Vela.App;

public sealed partial class ReaderWindow
{
    /// <summary>WebView 已完成初始化且所有安全拦截器已安装。</summary>
    private bool _webReady;
    /// <summary>WebView 环境，用于生成内存响应；窗口关闭时由控件释放浏览器。</summary>
    private CoreWebView2Environment? _webEnvironment;
    /// <summary>尚未交付浏览器的资源读取；切书时必须全部结束。</summary>
    private readonly HashSet<Task> _webRequests = [];
    /// <summary>当前宿主导航目标；只在等待此目标完成时允许非用户导航。</summary>
    private Uri? _navigationTarget;
    /// <summary>当前导航完成信号；失败、取消和浏览器崩溃均不能记作成功。</summary>
    private TaskCompletionSource? _navigationCompletion;
    /// <summary>当前导航资源的首个错误；防止主文档成功覆盖图片/CSS 的损坏。</summary>
    private Exception? _navigationResourceError;

    /// <summary>创建私有阅读浏览器并安装默认拒绝的网络、脚本和权限边界。</summary>
    /// <param name="cancellationToken">打开操作取消信号；初始化后仍检查取消。</param>
    /// <returns>全部策略生效后完成；环境创建失败直接抛出。</returns>
    private async Task EnsureReaderWebViewAsync(CancellationToken cancellationToken)
    {
        if (_webReady) return;
        // 独立配置目录与 InPrivate 会话避免共享账号、Cookie 和持久存储。
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "ReaderWebView2");
        _webEnvironment = await CoreWebView2Environment.CreateWithOptionsAsync(null, data, new CoreWebView2EnvironmentOptions());
        var controller = _webEnvironment.CreateCoreWebView2ControllerOptions();
        controller.IsInPrivateModeEnabled = true;
        await EpubView.EnsureCoreWebView2Async(_webEnvironment, controller);
        var core = EpubView.CoreWebView2;
        var settings = core.Settings;
        settings.IsScriptEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ReaderResourceRequested;
        core.NavigationStarting += ReaderNavigationStarting;
        core.NavigationCompleted += ReaderNavigationCompleted;
        core.FrameNavigationStarting += (_, args) => args.Cancel = true;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        core.PermissionRequested += (_, args) => { args.State = CoreWebView2PermissionState.Deny; args.Handled = true; };
        core.ProcessFailed += (_, args) =>
        {
            var error = new InvalidOperationException($"阅读浏览器进程失败：{args.ProcessFailedKind}");
            _navigationCompletion?.TrySetException(error);
            SetReaderStatus("浏览器失败", error.GetType().Name, InfoBarSeverity.Error);
        };
        _webReady = true;
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>接收浏览器资源事件并登记其异步 deferral，避免切书后访问已释放归档。</summary>
    /// <param name="sender">阅读浏览器。</param><param name="args">请求和延迟响应句柄。</param>
    private void ReaderResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var request = RespondToBookResourceAsync(args);
        // 故障任务必须留给 Drain 观察，不能因下一个资源事件到达而吞掉响应提交失败。
        _webRequests.RemoveWhere(task => task.IsCompletedSuccessfully);
        _webRequests.Add(request);
    }

    /// <summary>从当前归档生成静态响应；任何失败均交付错误响应而不回退到网络。</summary>
    /// <param name="args">浏览器请求；本方法持有 deferral 至响应完成。</param>
    /// <returns>响应提交并释放 deferral 后结束。</returns>
    private async Task RespondToBookResourceAsync(CoreWebView2WebResourceRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        var policy = _webPolicy;
        try
        {
            var response = policy is null
                ? new BookWebResponse { StatusCode = 410, ContentType = "text/plain", Content = [] }
                : await policy.ReadAsync(new Uri(args.Request.Uri), args.Request.Method, _bookLifetime!.Token,
                    _readingScale, ReaderRoot.ActualTheme == ElementTheme.Dark);
            if (!ReferenceEquals(policy, _webPolicy))
                response = new BookWebResponse { StatusCode = 410, ContentType = "text/plain", Content = [] };
            if (ReferenceEquals(policy, _webPolicy) && response.StatusCode == 404)
                throw new InvalidDataException("EPUB 引用的本地资源不存在。");
            // 响应流的所有权交给 WebView，不能在浏览器读取前 Dispose。
            args.Response = _webEnvironment!.CreateWebResourceResponse(new MemoryStream(response.Content, writable: false).AsRandomAccessStream(),
                response.StatusCode, response.StatusCode == 200 ? "OK" : "Blocked",
                $"Content-Type: {response.ContentType}\r\nContent-Security-Policy: {BookWebPolicy.ContentSecurityPolicy}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\n");
        }
        catch (Exception error)
        {
            args.Response = _webEnvironment!.CreateWebResourceResponse(null, error is OperationCanceledException ? 410 : 500, "Book resource failed", "Cache-Control: no-store\r\n");
            if (ReferenceEquals(policy, _webPolicy) && error is not OperationCanceledException)
            {
                _navigationResourceError ??= error;
                _navigationCompletion?.TrySetException(error);
                SetReaderStatus("书籍资源失败", error.GetType().Name, InfoBarSeverity.Error);
            }
        }
        finally { deferral.Complete(); }
    }

    /// <summary>只允许宿主指定章节导航；用户章节链接交回原生目录，外链需要再次显式点击。</summary>
    /// <param name="sender">浏览器。</param><param name="args">导航来源、目标和取消标志。</param>
    private void ReaderNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        args.Cancel = true;
        if (_webPolicy is null || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
        if (_navigationTarget?.AbsoluteUri == uri.AbsoluteUri) { args.Cancel = false; return; }
        if (!args.IsUserInitiated) return;
        try
        {
            var path = BookPath.FromUri(_webPolicy.Origin, uri);
            var index = Enumerable.Range(0, _chapters.Count).FirstOrDefault(index => _chapters[index].Path == path, -1);
            if (index >= 0 && !_busy)
                DispatcherQueue.TryEnqueue(async () => await RunReaderOperationAsync(token => ShowPageAsync(index, token)));
        }
        catch (InvalidDataException)
        {
            if (uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0)
            {
                _externalLink = uri;
                ExternalLinkButton.Visibility = Visibility.Visible;
                UpdateReadingPresentation();
            }
        }
    }

    /// <summary>以浏览器真实导航结果结束宿主等待，不接受 HTTP 错误页作为阅读成功。</summary>
    /// <param name="sender">浏览器。</param><param name="args">导航完成结果。</param>
    private void ReaderNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_navigationTarget is null) return;
        if (args.IsSuccess && args.HttpStatusCode == 200 && sender.Source == _navigationTarget.AbsoluteUri)
            _navigationCompletion?.TrySetResult();
        else _navigationCompletion?.TrySetException(new IOException($"章节导航失败：{args.WebErrorStatus}, HTTP {args.HttpStatusCode}"));
    }

    /// <summary>导航到已声明章节，超时或取消会终止浏览器加载。</summary>
    /// <param name="path">当前书籍目录里的归档路径。</param><param name="cancellationToken">用户取消信号。</param>
    /// <returns>当前目标成功导航后完成；最长 30 秒，失败抛异常。</returns>
    private async Task NavigateChapterAsync(string path, CancellationToken cancellationToken)
    {
        var canonical = BookPath.ToUri(_webPolicy!.Origin, path);
        // 锚点导航不产生 NavigationStarting；从 #anchor 返回相同章节 URI 也不能当作完整重新排版。
        // 同章使用 Reload 保持当前片段，等待真正的文档加载；跨章仍使用受限的宿主导航。
        var reload = Uri.TryCreate(EpubView.CoreWebView2.Source, UriKind.Absolute, out var current) &&
            new UriBuilder(current) { Fragment = "" }.Uri.AbsoluteUri == canonical.AbsoluteUri;
        _navigationTarget = reload ? current : canonical;
        _navigationResourceError = null;
        _navigationCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (reload) EpubView.CoreWebView2.Reload();
            else EpubView.CoreWebView2.Navigate(_navigationTarget!.AbsoluteUri);
            await _navigationCompletion.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            await DrainWebResourcesAsync();
            if (_navigationResourceError is { } error) throw new IOException("章节资源未完整加载。", error);
        }
        catch { EpubView.CoreWebView2.Stop(); throw; }
        finally { _navigationTarget = null; _navigationCompletion = null; }
    }

    /// <summary>等待已登记资源 deferral 完成；删除完成项避免重复等待造成忙循环。</summary>
    /// <returns>当前资源队列为空时完成，任务异常向上传递。</returns>
    private async Task DrainWebResourcesAsync()
    {
        while (_webRequests.Count > 0)
        {
            var pending = _webRequests.ToArray();
            await Task.WhenAll(pending);
            foreach (var request in pending) _webRequests.Remove(request);
        }
    }
}
