using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private async Task ShowResourcesAsync(CatalogTitle title, CancellationToken token)
    {
        var identity = new CatalogIdentity(title.MediaType, title.TmdbId, title.ImdbId);
        while (true)
        {
            ShowStatus("正在查找非私密片库中的精确匹配；大型 Jellyfin 片库可能需要更长时间。", InfoBarSeverity.Informational);
            var result = await new FederatedMediaService(_accounts).MatchCatalogAsync(identity, token);
            token.ThrowIfCancellationRequested();
            Status.IsOpen = false;
            var content = new StackPanel { Spacing = 12, MinWidth = 360 };
            content.Children.Add(new TextBlock { Text = "仅显示 TMDB / IMDb 标识匹配的电影或剧集。选择资源后在主窗口打开详情，再选择版本或单集播放。私密账号不参与查找。", TextWrapping = TextWrapping.Wrap });
            if (result.Sources.Count == 0)
                content.Children.Add(new TextBlock { Text = "没有可查询的非私密账号，请先在主窗口登录服务器。", TextWrapping = TextWrapping.Wrap });
            (Guid AccountId, string ItemId)? selected = null;
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title.Name + " · 片库资源",
                Content = new ScrollViewer { Content = content, MaxHeight = 520 }, PrimaryButtonText = "重新查找", CloseButtonText = "返回目录" };
            foreach (var source in result.Sources)
            {
                content.Children.Add(new TextBlock { Text = source.Account.DisplayName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                if (source.Error is { } error)
                    content.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = error + "；该来源尚未完成查询。" });
                else if (source.Page is { } page)
                {
                    if (page.Items.Count == 0) content.Children.Add(new TextBlock { Text = "未找到标识匹配的资源。", Opacity = 0.65 });
                    foreach (var item in page.Items)
                    {
                        var button = new Button { Content = new TextBlock { Text = item.Name + (item.Year is { } year ? $"（{year}）" : "") + " · 打开详情", TextWrapping = TextWrapping.Wrap },
                            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
                        button.Click += (_, _) => { selected = (source.Account.Id, item.Id); dialog.Hide(); };
                        content.Children.Add(button);
                    }
                }
            }
            _dialog = dialog;
            using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            ContentDialogResult choice;
            try { choice = await dialog.ShowAsync(); } finally { _dialog = null; }
            token.ThrowIfCancellationRequested();
            if (selected is { } resource)
            {
                if (!await _openResource(resource.AccountId, resource.ItemId, identity) && !_closed)
                    ShowStatus("主窗口未能打开资源，请查看主窗口的提示或等待当前操作结束后重试。", InfoBarSeverity.Warning);
                return;
            }
            if (choice != ContentDialogResult.Primary) return;
        }
    }
}
