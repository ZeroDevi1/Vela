using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>同步排序和类型控件时防止事件重新发起请求。</summary>
    private bool _syncingQuery;

    /// <summary>反映最后成功读取的查询；失败后控件也恢复到这一事实源。</summary>
    private void SyncQueryControls()
    {
        _syncingQuery = true;
        try
        {
            SortChoice.SelectedItem = SortChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == _location.Query.Sort.ToString());
            var types = string.Join(',', _location.Query.Types);
            // 空 Tag 在 XAML 中可能为 null；组合类型以集合匹配，避免服务端顺序导致空白。
            var selectedType = BrowseTypeChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                _location.Query.Types.ToHashSet(StringComparer.Ordinal).SetEquals(
                    (item.Tag as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)));
            if (selectedType is null)
            {
                selectedType = new ComboBoxItem { Tag = types, Content = string.Join("、", _location.Query.Types.Select(MediaCard.TypeLabel)) };
                BrowseTypeChoice.Items.Add(selectedType);
            }
            BrowseTypeChoice.SelectedItem = selectedType;
            SortDirectionButton.Content = _location.Query.Descending ? "降序 ↓" : "升序 ↑";
            var descriptions = new List<string>();
            if (_location.Query.Genre is { Length: > 0 } genre) descriptions.Add($"类型：{genre}");
            if (_location.Query.Tag is { Length: > 0 } tag) descriptions.Add($"标签：{tag}");
            if (_location.Query.Year is { } year) descriptions.Add($"年份：{year}");
            if (_location.Query.Watch != MediaWatchFilter.All) descriptions.Add(_location.Query.Watch switch
            {
                MediaWatchFilter.Played => "已看", MediaWatchFilter.Unplayed => "未看", _ => "观看中"
            });
            FilterSummary.Text = string.Join(" · ", descriptions);
            FilterSummary.Visibility = descriptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncingQuery = false; }
    }

    /// <summary>更换全库排序并回到第一页，查询失败恢复原控件状态。</summary>
    /// <param name="sender">排序下拉框。</param>
    /// <param name="e">用户选择变化。</param>
    private async void SortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingQuery || SortChoice.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse<MediaSort>(tag, out var sort)) return;
        await RunAsync(token => BrowseAsync(_location with { Query = _location.Query with { Sort = sort, Start = 0 } }, token));
        if (!_closed) SyncQueryControls();
    }

    /// <summary>切换服务端升降序，保留搜索和全部筛选。</summary>
    /// <param name="sender">排序方向按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void SortDirectionClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(token => BrowseAsync(_location with { Query = _location.Query with { Descending = !_location.Query.Descending, Start = 0 } }, token));
    }

    /// <summary>切换媒体类型，作用于整个服务端结果集而非当前页。</summary>
    /// <param name="sender">类型下拉框。</param>
    /// <param name="e">选择变化。</param>
    private async void BrowseTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingQuery || BrowseTypeChoice.SelectedItem is not ComboBoxItem selected) return;
        var tag = selected.Tag as string ?? "";
        await RunAsync(token => BrowseAsync(_location with { Query = _location.Query with
        {
            Types = tag.Split(',', StringSplitOptions.RemoveEmptyEntries), Start = 0
        } }, token));
        if (!_closed) SyncQueryControls();
    }

    /// <summary>在单个原生弹窗编辑来源与筛选；取消不改变查询，确认后请求成功才更新页面。</summary>
    /// <param name="sender">筛选按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void FilterClicked(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var genre = new TextBox { Header = "类型 / 流派", Text = _location.Query.Genre ?? "", PlaceholderText = "例如：剧情（留空不限）" };
            var tag = new TextBox { Header = "标签", Text = _location.Query.Tag ?? "", PlaceholderText = "服务器标签（留空不限）" };
            var year = new NumberBox { Header = "年份", Minimum = 1, Maximum = 9999, Value = _location.Query.Year ?? double.NaN, PlaceholderText = "不限" };
            var watch = new ComboBox { Header = "观看状态", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var label in new[] { "全部", "已看", "未看", "观看中" }) watch.Items.Add(label);
            watch.SelectedIndex = (int)_location.Query.Watch;
            var panel = new StackPanel { Spacing = 14, MinWidth = 300 };
            panel.Children.Add(genre);
            panel.Children.Add(tag);
            panel.Children.Add(year);
            panel.Children.Add(watch);
            var sourceChoices = new List<CheckBox>();
            if (_location.Page == BrowsePage.Aggregate)
            {
                panel.Children.Add(new TextBlock { Text = "搜索来源（私密账号不会参与）", TextWrapping = TextWrapping.Wrap });
                foreach (var account in (await RequireStore().ListAsync()).Where(account => !account.IsPrivate))
                {
                    var choice = new CheckBox { Content = account.DisplayName, Tag = account.Id,
                        IsChecked = _location.Sources is null || _location.Sources.Contains(account.Id) };
                    sourceChoices.Add(choice);
                    panel.Children.Add(choice);
                }
            }
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "来源与筛选",
                Content = new ScrollViewer { Content = panel, MaxHeight = 500, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "应用", SecondaryButtonText = "重置筛选", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) return;
            token.ThrowIfCancellationRequested();
            var reset = result == ContentDialogResult.Secondary;
            if (!reset && !double.IsNaN(year.Value) && (!double.IsFinite(year.Value) || year.Value != Math.Truncate(year.Value)))
                throw new ArgumentException("年份必须为整数。");
            var query = _location.Query with
            {
                Genre = reset ? null : genre.Text.Trim(), Tag = reset ? null : tag.Text.Trim(),
                Year = reset || double.IsNaN(year.Value) ? null : checked((int)year.Value),
                Watch = reset ? MediaWatchFilter.All : (MediaWatchFilter)watch.SelectedIndex, Start = 0
            };
            var sources = reset || _location.Page != BrowsePage.Aggregate ? null : sourceChoices.Where(choice => choice.IsChecked == true)
                .Select(choice => (Guid)choice.Tag).ToHashSet();
            await BrowseAsync(_location with { Query = query, Sources = sources }, token);
        });
    }

    /// <summary>显示聚合结果和每个源的真实状态；不修改当前单服会话。</summary>
    /// <param name="location">完整聚合查询和选择的来源。</param>
    /// <param name="token">取消整轮请求。</param>
    /// <returns>结果与来源状态显示后完成；无关键词时显示输入提示且不访问服务器。</returns>
    private async Task BrowseAggregateAsync(BrowseLocation location, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(location.Query.Search))
        {
            CancelPosters();
            PrepareListPage(location);
            ItemsList.ItemsSource = null;
            EmptyLibrary.Visibility = Visibility.Collapsed;
            AggregateStatus.Visibility = Visibility.Visible;
            AggregateStatus.Text = "输入关键词，在所选的非私密服务器中搜索。可按电影、剧集、单集、音乐或书籍筛选。";
            SourceContext.Text = "跨服务器 · 独立账号";
            PreviousPage.IsEnabled = NextPage.IsEnabled = false;
            PageCount.Text = "";
            return;
        }
        var result = await new FederatedMediaService(RequireStore()).QueryAsync(location.Query, location.Sources, token);
        token.ThrowIfCancellationRequested();
        var cards = result.Sources.SelectMany(source => source.Page?.Items.Select(item =>
            new MediaCard(item, source.Account.DisplayName, account: source.Account, showSource: true)) ?? []).ToArray();
        PrepareListPage(location);
        SourceContext.Text = $"跨服务器 · {result.Sources.Count} 个来源";
        ItemsList.ItemsSource = cards;
        EmptyLibrary.Visibility = cards.Length == 0 && result.Sources.All(source => source.Error is null) ? Visibility.Visible : Visibility.Collapsed;
        AggregateStatus.Visibility = Visibility.Visible;
        AggregateStatus.Text = result.Sources.Count == 0 ? "没有已选中的非私密服务器。请在来源与筛选中选择。" : string.Join("\n",
            result.Sources.Select(source => $"{source.Account.DisplayName}：" + (source.Error ?? $"本页 {source.Page!.Items.Count} 项"
                + (source.Page.TotalCount is { } total ? $" / 共 {total} 项" : ""))));
        PreviousPage.IsEnabled = location.Query.Start > 0;
        NextPage.IsEnabled = result.Sources.Any(source => source.Page is { } page && (page.TotalCount is { } total
            ? location.Query.Start + page.Items.Count < total : page.Items.Count == location.Query.Limit));
        PageCount.Text = $"各源第 {location.Query.Start / location.Query.Limit + 1} 页 · 本页共 {cards.Length} 项";
        StartFederatedPosters(cards);
    }

    /// <summary>为聚合卡片按来源建立独占图片客户端；所有图片共享窗口并发上限。</summary>
    /// <param name="cards">必须携带来源账号的聚合卡片。</param>
    private async void StartFederatedPosters(IReadOnlyList<MediaCard> cards)
    {
        CancelPosters();
        var cancellation = new CancellationTokenSource();
        _posterRequests = cancellation;
        var token = cancellation.Token;
        await Task.WhenAll(cards.GroupBy(card => card.Account!).Select(group => LoadSourcePostersAsync(group.Key, group.ToArray(), token)));
    }

    /// <summary>读取一个来源的图片，离页取消，凭据读取失败逐卡显示错误。</summary>
    /// <param name="account">这些卡片的固定来源。</param>
    /// <param name="cards">同一账号下的卡片集合。</param>
    /// <param name="token">页面批次取消信号。</param>
    /// <returns>该来源全部卡片处理后完成；失败不清空聚合结果。</returns>
    private async Task LoadSourcePostersAsync(ServerAccount account, IReadOnlyList<MediaCard> cards, CancellationToken token)
    {
        try
        {
            var accessToken = await RequireStore().ReadTokenAsync(account.Id);
            token.ThrowIfCancellationRequested();
            using var client = new MediaServerClient(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, accessToken);
            await Task.WhenAll(cards.Select(card => LoadPosterAsync(card, client, token)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (token.IsCancellationRequested || _closed) return;
            foreach (var card in cards) card.SetPoster(null, "来源封面加载失败");
        }
    }
}
