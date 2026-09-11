using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>当前页面封面加载的取消源；离页立即取消，禁止旧账号回写新页面。</summary>
    private CancellationTokenSource? _posterRequests;
    /// <summary>窗口内最多同时四个封面请求；切页共享限流，避免大库突发请求。</summary>
    private readonly SemaphoreSlim _posterSlots = new(4);

    /// <summary>按有效窗口宽度调整搜索、精选和详情，窄窗口由原生导航折叠侧栏。</summary>
    /// <param name="sender">根容器。</param>
    /// <param name="e">有效像素尺寸变化。</param>
    private void RootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DetailInformation is null || FeaturedPanel is null) return;
        SearchBox.Width = Math.Clamp(e.NewSize.Width - 500, 120, 420);
        FeaturedPanel.Height = e.NewSize.Width < 1008 ? 400 : 440;
        FeaturedText.MaxWidth = Math.Max(240, Math.Min(680, e.NewSize.Width - (e.NewSize.Width >= 1008 ? 360 : 120)));
        var narrowDetail = e.NewSize.Width < 1100;
        DetailColumns.ColumnDefinitions[0].Width = narrowDetail ? new GridLength(1, GridUnitType.Star) : new GridLength(240);
        DetailColumns.ColumnDefinitions[1].Width = narrowDetail ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(DetailInformation, narrowDetail ? 0 : 1);
        Grid.SetRow(DetailInformation, narrowDetail ? 1 : 0);
    }

    /// <summary>替换页面海报集合与空态，并异步加载图片；分页文本由调用方设置。</summary>
    /// <param name="items">已成功读取的当前页条目，最多一个服务端分页。</param>
    private void ShowMediaCards(IReadOnlyList<MediaItem> items)
    {
        // ItemsWrapGrid 以一致的单元尺寸虚拟化；混合搜索不能用首个条目决定其他卡片尺寸。
        var landscape = items.All(item => item.Type is "CollectionFolder" or "Episode");
        var album = items.All(item => item.Type == "MusicAlbum");
        var cards = items.Select(item => new MediaCard(item, _account!.DisplayName, landscape, album)).ToArray();
        ItemsList.ItemsSource = cards;
        EmptyLibrary.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartPosters(cards);
    }

    /// <summary>切换图片加载批次；固定捕获客户端，图片不会跟随全局账号变化。</summary>
    /// <param name="cards">属于当前页面、当前账号的卡片。</param>
    private async void StartPosters(IReadOnlyList<MediaCard> cards)
    {
        CancelPosters();
        var cancellation = new CancellationTokenSource();
        _posterRequests = cancellation;
        var client = _client!;
        // 每张图独立报告错误；图片请求不阻塞导航、搜索或取消按钮。
        await Task.WhenAll(cards.Select(card => LoadPosterAsync(card, client, cancellation.Token)));
    }

    /// <summary>取消旧页图片并释放取消源；在 UI 线程调用，正在执行的任务持有自己的 token。</summary>
    private void CancelPosters()
    {
        _posterRequests?.Cancel();
        _posterRequests?.Dispose();
        _posterRequests = null;
    }

    /// <summary>限流读取并解码单张封面；网络或格式错误显示在对应卡片，不清空媒体列表。</summary>
    /// <param name="card">固定身份的 UI 卡片，不能来自其他账号。</param>
    /// <param name="client">开始加载时捕获的独占账号客户端。</param>
    /// <param name="token">页面取消信号。</param>
    /// <returns>成功、明确缺图、显示失败或离页取消后完成。</returns>
    private async Task LoadPosterAsync(MediaCard card, Vela.Infrastructure.MediaServerClient client, CancellationToken token)
    {
        if (card.ArtworkTag is not { } tag) return;
        var entered = false;
        try
        {
            await _posterSlots.WaitAsync(token);
            entered = true;
            var bytes = card.UsesBackdrop
                ? await client.GetBackdropImageAsync(card.ArtworkId, tag, token, card.DecodeWidth)
                : await client.GetPrimaryImageAsync(card.ArtworkId, tag, token);
            token.ThrowIfCancellationRequested();
            if (bytes is null) { card.SetPoster(null, "暂无封面"); return; }
            // 只在内存解码，不把用户媒体图像或含凭据 URL 写入磁盘。
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = card.DecodeWidth };
            await bitmap.SetSourceAsync(stream);
            token.ThrowIfCancellationRequested();
            card.SetPoster(bitmap, "");
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested && !_closed) card.SetPoster(null, "封面加载超时");
        }
        catch (Exception)
        {
            // 网络、无效图片和已释放旧连接均不可泄露地址；离页的结果不再展示。
            if (!token.IsCancellationRequested && !_closed) card.SetPoster(null, "封面加载失败");
        }
        finally
        {
            if (entered) _posterSlots.Release();
        }
    }
}
