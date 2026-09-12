using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private async Task SubscribeTitleAsync(CatalogTitle title, CancellationToken token)
    {
        var store = new MoviePilotConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "moviepilot.bin"));
        var connection = await store.LoadAsync(token);
        if (connection is not { Enabled: true })
        {
            var missing = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "尚未连接 MoviePilot",
                Content = "请在主窗口的“我的订阅”或“设置 → 连接服务”中登录并启用 MoviePilot。", CloseButtonText = "返回作品" };
            await ShowDetailDialogAsync(missing, token); return;
        }
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new TextBlock { Text = title.Name + " · " + title.Summary, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = $"提交到：{connection.ApiUri.AbsoluteUri} · {connection.UserName}", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = "MoviePilot 可能立即搜索资源并触发下载。提交前检查已有订阅；已有同作品同季记录时不重复新增。", TextWrapping = TextWrapping.Wrap });
        var season = new NumberBox { Header = "订阅季号", Minimum = 1, SmallChange = 1, Value = double.NaN, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        if (title.MediaType == CatalogMediaType.Tv) content.Children.Add(season);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "新增 MoviePilot 订阅", Content = content,
            PrimaryButtonText = "确认订阅", CloseButtonText = "取消", IsPrimaryButtonEnabled = title.MediaType == CatalogMediaType.Movie };
        season.ValueChanged += (_, _) => dialog.IsPrimaryButtonEnabled = double.IsFinite(season.Value) && season.Value is >= 1 and <= int.MaxValue && season.Value == Math.Truncate(season.Value);
        if (await ShowDetailDialogAsync(dialog, token) != ContentDialogResult.Primary) return;
        try
        {
            var result = await new MoviePilotSubscriptionService(store).AddAsync(connection, title, title.MediaType == CatalogMediaType.Tv ? checked((int)season.Value) : null, token);
            var completed = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title.Name,
                Content = result.Changed ? "订阅已新增，并已回读确认。可在主窗口“我的订阅”中刷新查看。" : "该作品已存在对应订阅，未重复新增。", CloseButtonText = "返回作品" };
            await ShowDetailDialogAsync(completed, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            if (token.IsCancellationRequested && error is SubscriptionMutationUnconfirmedException) throw;
            if (token.IsCancellationRequested && error is not SubscriptionMutationUnconfirmedException) throw;
            var message = error is SubscriptionMutationUnconfirmedException ? error.Message : "未能完成订阅。请检查 MoviePilot 连接或刷新订阅列表后重试。";
            ShowStatus(message, InfoBarSeverity.Warning);
            if (!token.IsCancellationRequested)
            {
                var failed = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "订阅未确认", Content = message, CloseButtonText = "返回作品" };
                await ShowDetailDialogAsync(failed, token);
            }
        }
    }
}
