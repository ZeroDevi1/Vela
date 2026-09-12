using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MoviePilotWindow
{
    private sealed record StateChoice(string? Code, string Label);
    private IReadOnlyList<SubscriptionRecord>? _subscriptions;
    private DateTimeOffset? _subscriptionsRead;
    private bool _subscriptionsStale;
    private ContentDialog? _detailDialog;
    private void SetSubscriptions(IReadOnlyList<SubscriptionRecord> records)
    {
        var previousState = (SubscriptionState.SelectedItem as StateChoice)?.Code;
        _subscriptions = records; _subscriptionsRead = DateTimeOffset.Now; _subscriptionsStale = false;
        var states = new[] { new StateChoice(null, "全部状态") }.Concat(records.DistinctBy(row => row.State).Select(row => new StateChoice(row.State, row.StateLabel))).ToArray();
        SubscriptionState.ItemsSource = states;
        SubscriptionState.SelectedItem = states.FirstOrDefault(value => value.Code == previousState) ?? states[0];
        ConnectionSettings.IsExpanded = false;
        RenderSubscriptions();
    }
    private void ClearSubscriptions()
    {
        _subscriptions = null; _subscriptionsRead = null; _subscriptionsStale = false;
        SubscriptionList.ItemsSource = null; SubscriptionCount.Text = "连接未启用，尚未读取订阅。";
    }
    private void MarkSubscriptionsStale() { _subscriptionsStale = true; RenderSubscriptions(); }
    private void SubscriptionSearchChanged(object sender, TextChangedEventArgs e) => RenderSubscriptions();
    private void SubscriptionFilterChanged(object sender, SelectionChangedEventArgs e) => RenderSubscriptions();
    private void RenderSubscriptions()
    {
        if (_subscriptions is null || SubscriptionList is null || SubscriptionType is null || SubscriptionOrder is null) return;
        var rows = SubscriptionQuery.Apply(_subscriptions, SubscriptionSearch.Text, (SubscriptionTypeFilter)Math.Max(0, SubscriptionType.SelectedIndex),
            (SubscriptionState.SelectedItem as StateChoice)?.Code, (SubscriptionSort)Math.Max(0, SubscriptionOrder.SelectedIndex));
        SubscriptionList.ItemsSource = rows;
        SubscriptionCount.Text = $"显示 {rows.Count} / {_subscriptions.Count} 条 · 读取于 {_subscriptionsRead!.Value.LocalDateTime:MM-dd HH:mm:ss}"
            + (_subscriptionsStale ? " · 刷新未完成，当前为旧快照" : "") + (rows.Count == 0 ? _subscriptions.Count == 0 ? " · 暂无订阅" : " · 没有符合筛选条件的记录" : "");
    }
    private async void SubscriptionClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SubscriptionRecord row) return;
        await RunAsync(async token =>
        {
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = row.Summary, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(new TextBlock { Text = $"订阅编号：{row.Id}\n添加时间：{(row.Added.Length > 0 ? row.Added : "未知")}\n更新时间：{(row.Updated.Length > 0 ? row.Updated : "未知")}\n目标集数：{row.TotalEpisodes?.ToString() ?? "未知"}", TextWrapping = TextWrapping.Wrap });
            if (row.EpisodeGroup.Length > 0) content.Children.Add(new TextBlock { Text = "自定义剧集组：" + row.EpisodeGroup, TextWrapping = TextWrapping.Wrap });
            if (row.Catalog is { } identity)
                content.Children.Add(new HyperlinkButton { Content = "查看 TMDB 来源", NavigateUri = new($"https://www.themoviedb.org/{(identity.MediaType == CatalogMediaType.Movie ? "movie" : "tv")}/{identity.TmdbId}") });
            else content.Children.Add(new TextBlock { Text = "未提供可关联的 TMDB 类型与编号；该订阅仍保留在完整列表中。", TextWrapping = TextWrapping.Wrap });
            if (row.DoubanId.Length > 0) content.Children.Add(new TextBlock { Text = "豆瓣编号：" + row.DoubanId, TextWrapping = TextWrapping.Wrap });
            if (row.BangumiId is { } bangumi) content.Children.Add(new TextBlock { Text = $"Bangumi 编号：{bangumi}" });
            content.Children.Add(new TextBlock { Text = "移除操作只针对上面的订阅编号和季，不会按作品编号批量移除其他季。MoviePilot 会触发其配置的订阅删除事件。", TextWrapping = TextWrapping.Wrap });
            if (_connection?.SyncRemoval != true) content.Children.Add(new TextBlock { Text = "已禁止移除；可在连接设置中启用。", TextWrapping = TextWrapping.Wrap });
            if (_subscriptionsStale) content.Children.Add(new TextBlock { Text = "当前为旧快照，请先刷新完整列表再移除。", TextWrapping = TextWrapping.Wrap });
            var expected = _connection;
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = row.DisplayName,
                Content = new ScrollViewer { Content = content, MaxHeight = 480 }, PrimaryButtonText = "移除此订阅", IsPrimaryButtonEnabled = !_subscriptionsStale && expected is { Enabled: true, SyncRemoval: true }, CloseButtonText = "返回列表" };
            _detailDialog = dialog;
            using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); } finally { _detailDialog = null; }
            token.ThrowIfCancellationRequested();
            if (result == ContentDialogResult.Primary && expected is not null)
            {
                try
                {
                    var changed = await new MoviePilotSubscriptionService(_store).RemoveAsync(expected, row, token);
                    SetSubscriptions(changed.Records);
                    ShowStatus(changed.Changed ? "订阅已移除，并已回读确认。" : "该订阅已不存在，列表已刷新。", InfoBarSeverity.Success);
                }
                catch { MarkSubscriptionsStale(); throw; }
            }
        });
    }

    private async void RemovalChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || _operation is not null || _connection is null || _closed) return;
        var enabled = RemovalToggle.IsOn;
        await RunAsync(async token =>
        {
            var next = _connection.WithRemoval(enabled);
            await _store.SaveAsync(next, token); _connection = next;
        });
        if (!_closed) { _syncing = true; RemovalToggle.IsOn = _connection?.SyncRemoval == true; _syncing = false; }
    }
}
