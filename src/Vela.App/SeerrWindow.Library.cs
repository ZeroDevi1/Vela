using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow
{
    private async Task FindLibraryResourceAsync(SeerrTitle title, CancellationToken token)
    {
        var identity = new CatalogIdentity(title.MediaType, title.TmdbId);
        while (true)
        {
            var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
            panel.Children.Add(new TextBlock { Text = $"仅查找 {_account.DisplayName} 的精确类型与 TMDB 匹配。选择后在主窗口打开详情，再选择版本或单集播放。", TextWrapping = TextWrapping.Wrap });
            MediaPage? matches = null;
            try
            {
                var account = await _accounts.GetAsync(AccountId);
                using var client = await new AccountRouteService(_accounts).OpenVerifiedAsync(account, await _accounts.ReadTokenAsync(AccountId), token);
                matches = await client.MatchCatalogAsync(account.UserId, identity, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidDataException or InvalidOperationException or KeyNotFoundException or System.Text.Json.JsonException)
            {
                // 媒体服务器失败不使独立 Seerr 会话失效，也不能当作片库没有资源。
                panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                    Message = "媒体账号或片库未能读取。请检查媒体服务器连接、登录状态或账号是否已移除，然后重试。" });
            }
            token.ThrowIfCancellationRequested();
            string? selected = null;
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title.Name + " · 片库资源",
                Content = new ScrollViewer { Content = panel, MaxHeight = 530 }, PrimaryButtonText = "重新查找", CloseButtonText = "返回", DefaultButton = ContentDialogButton.Close };
            if (matches is { Items.Count: 0 }) panel.Children.Add(new TextBlock { Text = "此账号未找到精确匹配的可访问资源。", TextWrapping = TextWrapping.Wrap });
            foreach (var item in matches?.Items ?? [])
            {
                var button = new Button { Content = new TextBlock { Text = item.Name + (item.Year is { } year ? $"（{year}）" : "") + " · 打开详情", TextWrapping = TextWrapping.Wrap },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
                button.Click += (_, _) => { selected = item.Id; dialog.Hide(); }; panel.Children.Add(button);
            }
            _detailDialog = dialog;
            using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); } finally { _detailDialog = null; }
            token.ThrowIfCancellationRequested();
            if (selected is { } id)
            {
                if (!await _openResource(AccountId, id, identity) && !_closed)
                {
                    Status.Message = "主窗口未能打开资源，请查看主窗口提示或等待当前操作结束后重试。";
                    Status.Severity = InfoBarSeverity.Warning; Status.IsOpen = true;
                }
                return;
            }
            if (result != ContentDialogResult.Primary) return;
        }
    }
}
