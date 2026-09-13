using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private sealed record ContainerSelection(string? Id, string? Name);

    private async void DetailContainerClicked(object sender, RoutedEventArgs e)
    {
        DetailMoreFlyout.Hide();
        if (sender is not Button button || _detailItem is not { } item || _account is not { } account || _client is not { } client) return;
        var kind = Equals(button.Tag, "playlist") ? MediaContainerKind.Playlist : MediaContainerKind.Collection;
        await RunAsync(async token =>
        {
            var selected = await ChooseContainerAsync(client, account, item, kind, token);
            if (selected is null) return;
            var accepted = false; var submitted = false;
            try
            {
                var targetId = selected.Id;
                var expectedType = kind == MediaContainerKind.Playlist ? "Playlist" : "BoxSet";
                if (targetId is not null)
                {
                    var target = await client.GetItemAsync(account.UserId, targetId, token);
                    if (target.Id != targetId || target.Type != expectedType) throw new InvalidDataException(InterfaceText("ContainerTargetChanged", "目标类型或身份发生变化。"));
                    submitted = true;
                    await client.AddItemsToContainerAsync(account.UserId, kind, targetId, [item.Id], token);
                }
                else
                {
                    submitted = true;
                    targetId = await client.CreateContainerAsync(account.UserId, kind, selected.Name!, [item.Id], token);
                }
                accepted = true;
                var updated = await client.GetItemAsync(account.UserId, targetId, token);
                if (updated.Id != targetId || updated.Type != expectedType) throw new InvalidDataException(InterfaceText("ContainerReadbackMismatch", "服务器回读目标不一致。"));
                await OpenMediaAsync(updated, token, account);
                Status.Severity = InfoBarSeverity.Informational;
                Status.Message = InterfaceText("ContainerAccepted", "服务器已接受操作，已重新打开目标；请以服务器返回的内容为准。");
                Status.IsOpen = true;
            }
            catch
            {
                if (submitted && !_closed)
                {
                    DetailPlaylistButton.IsEnabled = DetailCollectionButton.IsEnabled = false;
                    DetailActionStatus.Text = accepted ? InterfaceText("ContainerReadbackIncomplete", "服务器已接受写入，但回读未完成；请先检查目标内容，避免重复添加。")
                        : InterfaceText("ContainerUnconfirmed", "写入结果未获确认，可能已经执行；请先检查歌单或合集，刷新后再操作。");
                }
                throw;
            }
        });
    }

    private async Task<ContainerSelection?> ChooseContainerAsync(MediaServerClient client, ServerAccount account, MediaItem item, MediaContainerKind kind, CancellationToken token)
    {
        var label = kind == MediaContainerKind.Playlist ? InterfaceText("ContainerPlaylist", "歌单") : InterfaceText("ContainerCollection", "合集");
        var newTarget = new CheckBox { Content = FormatInterfaceText("ContainerNew", "新建{0}", label) };
        var name = new TextBox { Header = FormatInterfaceText("ContainerNewName", "新{0}名称", label), MaxLength = 256, Visibility = Visibility.Collapsed };
        var search = new TextBox { PlaceholderText = FormatInterfaceText("ContainerSearchHint", "搜索本账号可见的{0}", label), MaxLength = 256 };
        var find = new Button { Content = InterfaceText("ContainerSearch", "搜索 / 刷新") };
        var previous = new Button { Content = InterfaceText("PreviousPage", "上一页"), IsEnabled = false };
        var next = new Button { Content = InterfaceText("NextPage", "下一页"), IsEnabled = false };
        var rows = new ListView { DisplayMemberPath = "Name", SelectionMode = ListViewSelectionMode.Single, MaxHeight = 220 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rows, FormatInterfaceText("ContainerChoose", "选择目标{0}", label));
        var message = new TextBlock { Text = InterfaceText("ContainerLoading", "正在读取…"), TextWrapping = TextWrapping.Wrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(find); buttons.Children.Add(previous); buttons.Children.Add(next);
        var existing = new StackPanel { Spacing = 8 }; existing.Children.Add(search); existing.Children.Add(buttons); existing.Children.Add(message); existing.Children.Add(rows);
        var content = new StackPanel { Spacing = 12, MinWidth = 320, MaxWidth = 460 };
        content.Children.Add(new TextBlock { Text = FormatInterfaceText("ContainerContext", "来源：{0}\n条目：{1}\n将添加到此服务器上的{2}，不会移动或删除原文件。", account.DisplayName, item.Name, label), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(newTarget); content.Children.Add(name); content.Children.Add(existing);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = FormatInterfaceText("ContainerJoin", "加入{0}", label), Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 540 },
            PrimaryButtonText = InterfaceText("ContainerAdd", "添加"), CloseButtonText = InterfaceText("Cancel", "取消"), IsPrimaryButtonEnabled = false };
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var cancelDialog = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
        var loading = false; var start = 0; var hasNext = false; var activeSearch = ""; Task load = Task.CompletedTask;
        void Update()
        {
            var create = newTarget.IsChecked == true;
            name.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            existing.Visibility = create ? Visibility.Collapsed : Visibility.Visible;
            dialog.PrimaryButtonText = create ? InterfaceText("ContainerCreateAdd", "创建并添加") : InterfaceText("ContainerAdd", "添加");
            dialog.IsPrimaryButtonEnabled = !loading && (create ? !string.IsNullOrWhiteSpace(name.Text) && !name.Text.Any(char.IsControl) : rows.SelectedItem is MediaItem);
            search.IsEnabled = find.IsEnabled = rows.IsEnabled = newTarget.IsEnabled = !loading;
            previous.IsEnabled = !loading && start > 0; next.IsEnabled = !loading && hasNext;
        }
        async Task LoadAsync(int offset, string query)
        {
            if (loading || readCancellation.IsCancellationRequested) return;
            loading = true; rows.SelectedItem = null; Update();
            try
            {
                var page = await client.GetItemsAsync(account.UserId, new MediaQuery { Types = [kind == MediaContainerKind.Playlist ? "Playlist" : "BoxSet"], Recursive = true, Search = query, Start = offset, Limit = 60 }, readCancellation.Token);
                readCancellation.Token.ThrowIfCancellationRequested();
                if (page.Items.Count > 60 || page.Items.Any(row => row.Type != (kind == MediaContainerKind.Playlist ? "Playlist" : "BoxSet")) || page.TotalCount < 0
                    || page.Items.Count == 0 && page.TotalCount > offset)
                    throw new InvalidDataException(InterfaceText("ContainerListMismatch", "目标列表返回类型不一致。"));
                rows.ItemsSource = page.Items; start = offset; activeSearch = query;
                hasNext = offset < int.MaxValue - 60 && (page.TotalCount is { } total ? offset + page.Items.Count < total : page.Items.Count == 60);
                message.Text = page.Items.Count == 0 ? FormatInterfaceText("ContainerEmpty", "本页没有{0}，可返回上一页、调整搜索或新建。", label)
                    : FormatInterfaceText("ContainerPage", "第 {0} 页 · {1} 项", offset / 60 + 1, page.Items.Count)
                    + (page.TotalCount is { } count ? FormatInterfaceText("AggregateTotal", " / 共 {0} 项", count) : "");
            }
            catch (OperationCanceledException) when (readCancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                rows.ItemsSource = null; hasNext = false;
                message.Text = FormatInterfaceText("ContainerReadFailed", "读取失败（{0}），可搜索 / 刷新重试或新建。",
                    error is HttpRequestException { StatusCode: { } status } ? $"HTTP {(int)status}" : error.GetType().Name);
            }
            finally { loading = false; if (!readCancellation.IsCancellationRequested) Update(); }
        }
        newTarget.Checked += (_, _) => Update(); newTarget.Unchecked += (_, _) => Update(); name.TextChanged += (_, _) => Update(); rows.SelectionChanged += (_, _) => Update();
        find.Click += (_, _) => load = LoadAsync(0, search.Text.Trim());
        previous.Click += (_, _) => load = LoadAsync(Math.Max(0, start - 60), activeSearch);
        next.Click += (_, _) => load = LoadAsync(checked(start + 60), activeSearch);
        dialog.Opened += (_, _) => load = LoadAsync(0, "");
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { readCancellation.Cancel(); await load; }
        token.ThrowIfCancellationRequested();
        return result != ContentDialogResult.Primary ? null : newTarget.IsChecked == true ? new(null, name.Text.Trim()) : rows.SelectedItem is MediaItem target ? new(target.Id, null) : null;
    }
}
