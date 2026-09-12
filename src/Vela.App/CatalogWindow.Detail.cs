using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private async Task ShowTitleAsync(CatalogTitle initial, CancellationToken token, DoubanTitle? douban = null)
    {
        var title = await _client!.GetDetailAsync(initial.MediaType, initial.TmdbId, token);
        var history = new Stack<CatalogTitle>();
        string? error = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var content = new StackPanel { Spacing = 16 };
            if (error is not null) content.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = error });
            content.Children.Add(new TextBlock { Text = title.Summary + " · TMDB", TextWrapping = TextWrapping.Wrap });
            if (douban is not null && title.Key == initial.Key)
                content.Children.Add(new HyperlinkButton { Content = douban.Summary + " · 查看豆瓣来源", NavigateUri = douban.Website });
            content.Children.Add(new TextBlock { Text = string.Join(" / ", title.Genres.Select(genre => genre.Name)), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = title.Overview.Length > 0 ? title.Overview : "暂无简介。", TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = "目录资料不代表媒体已入库。", Opacity = 0.65 });
            content.Children.Add(new HyperlinkButton { Content = "在 TMDB 查看", NavigateUri = title.Website });
            CatalogTitle? selected = null;
            var collectionRequested = false;
            var subscribeRequested = false;
            var traktRatingRequested = false;
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title.Name,
                Content = new ScrollViewer { Content = content, MaxHeight = 520 }, PrimaryButtonText = "查找片库资源",
                SecondaryButtonText = history.Count > 0 ? "返回上一部" : "", CloseButtonText = "返回目录" };
            var subscribe = new Button { Content = "订阅到 MoviePilot" };
            subscribe.Click += (_, _) => { subscribeRequested = true; dialog.Hide(); };
            content.Children.Add(subscribe);
            var trakt = new Button { Content = "查看 Trakt 社区评分" };
            trakt.Click += (_, _) => { traktRatingRequested = true; dialog.Hide(); }; content.Children.Add(trakt);
            if (title.MediaType == CatalogMediaType.Movie && title.CollectionId is not null)
            {
                var collection = new Button { Content = "查看所属合集" };
                collection.Click += (_, _) => { collectionRequested = true; dialog.Hide(); };
                content.Children.Add(collection);
            }
            content.Children.Add(new TextBlock { Text = "相似作品", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var similar = title.Similar.Where(value => value.Key != title.Key).ToArray();
            if (similar.Length == 0) content.Children.Add(new TextBlock { Text = "暂无相似作品。", Opacity = 0.65 });
            foreach (var related in similar)
                content.Children.Add(TitleButton(related, () => { selected = related; dialog.Hide(); }));
            var choice = await ShowDetailDialogAsync(dialog, token);
            if (choice == ContentDialogResult.Secondary) { title = history.Pop(); error = null; continue; }
            if (choice == ContentDialogResult.Primary)
            {
                await ShowResourcesAsync(title, token);
                continue;
            }
            if (subscribeRequested) { await SubscribeTitleAsync(title, token); continue; }
            if (traktRatingRequested) { await ShowTraktRatingAsync(title, token); continue; }
            if (!collectionRequested && selected is null) return;
            try
            {
                if (collectionRequested)
                {
                    var collection = await _client!.GetCollectionAsync(title.CollectionId!.Value, token);
                    selected = await SelectCollectionTitleAsync(collection, token);
                }
                if (selected is null || selected.Key == title.Key) continue;
                // 关联读取成功后才推进返回栈；失败仍展示当前作品并允许重试原入口。
                var next = await _client!.GetDetailAsync(selected.MediaType, selected.TmdbId, token);
                token.ThrowIfCancellationRequested();
                history.Push(title); title = next; error = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                error = exception is OperationCanceledException ? "关联资料读取超时，请重试。"
                    : exception is HttpRequestException ? "关联资料暂时无法读取，请稍后重试。" : "关联资料格式不符合预期，保留当前作品。";
            }
        }
    }

    private async Task<CatalogTitle?> SelectCollectionTitleAsync(CatalogCollection collection, CancellationToken token)
    {
        CatalogTitle? selected = null;
        var content = new StackPanel { Spacing = 12 };
        if (collection.Overview.Length > 0) content.Children.Add(new TextBlock { Text = collection.Overview, TextWrapping = TextWrapping.Wrap });
        if (collection.Items.Count == 0) content.Children.Add(new TextBlock { Text = "合集暂无作品。" });
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = collection.Name,
            Content = new ScrollViewer { Content = content, MaxHeight = 520 }, CloseButtonText = "返回作品" };
        foreach (var member in collection.Items)
            content.Children.Add(TitleButton(member, () => { selected = member; dialog.Hide(); }));
        await ShowDetailDialogAsync(dialog, token);
        return selected;
    }

    private static Button TitleButton(CatalogTitle title, Action select)
    {
        var label = new StackPanel { Spacing = 4 };
        label.Children.Add(new TextBlock { Text = title.Name, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(new TextBlock { Text = title.Summary, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => select();
        return button;
    }

    private async Task<ContentDialogResult> ShowDetailDialogAsync(ContentDialog dialog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _dialog = dialog;
        using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
        try
        {
            var result = await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally { _dialog = null; }
    }
}
