using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private sealed class Section(CatalogShelfInfo info, Expander expander, GridView results, TextBlock status)
    {
        public CatalogShelfInfo Info { get; } = info;
        public Expander Expander { get; } = expander;
        public GridView Results { get; } = results;
        public TextBlock Status { get; } = status;
        public CatalogPage? Page { get; set; }
        public DateTimeOffset? Updated { get; set; }
    }
    private readonly CatalogLayoutStore _layoutStore = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "catalog-layout.json"));
    private CatalogLayout _layout = CatalogLayout.Default;
    private readonly Dictionary<CatalogShelf, Section> _sections = [];
    private bool _overview = true;

    private async void OverviewClicked(object sender, RoutedEventArgs e) => await RunAsync(ShowOverviewAsync);

    private async Task ShowOverviewAsync(CancellationToken token)
    {
        _overview = true;
        Results.Visibility = Pagination.Visibility = Filters.Visibility = Visibility.Collapsed;
        Sections.Visibility = Visibility.Visible;
        SearchBox.Text = "";
        ResultHeading.Text = "分类概览 · 展开分区按需加载";
        SectionList.Children.Clear();
        if (CategoryChoice.SelectedIndex == 0)
        {
            AddLibraryHome();
            await LoadLibraryHomeAsync(token);
        }
        var visible = _layout.Visible((CatalogCategory)Math.Max(0, CategoryChoice.SelectedIndex));
        foreach (var info in visible)
        {
            if (!_sections.TryGetValue(info.Shelf, out var section)) _sections[info.Shelf] = section = CreateSection(info);
            SectionList.Children.Add(section.Expander);
        }
        if (visible.Count == 0)
            SectionList.Children.Add(new TextBlock { Text = "当前分类的分区均已隐藏，可在“管理分区”中恢复。", TextWrapping = TextWrapping.Wrap });
        if (_client is null) { ShowStatus("请先配置 TMDB 后加载分区。", InfoBarSeverity.Informational); return; }
        // 首区默认展开；其余分区只在展开时请求，隐藏分区不触发读取。
        if (visible.FirstOrDefault() is { } first)
        {
            var section = _sections[first.Shelf];
            section.Expander.IsExpanded = true;
            if (section.Page is null) await LoadSectionAsync(section, token);
        }
    }

    private Section CreateSection(CatalogShelfInfo info)
    {
        var status = new TextBlock { Text = "尚未加载", Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = info.Name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        header.Children.Add(status);
        var content = new StackPanel { Spacing = 12 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var refresh = new Button { Content = "刷新此分区" };
        var all = new Button { Content = "查看全部" };
        actions.Children.Add(refresh); actions.Children.Add(all); content.Children.Add(actions);
        var results = new GridView { ItemTemplate = Results.ItemTemplate, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = 370 };
        results.ItemClick += TitleClicked;
        content.Children.Add(results);
        var expander = new Expander { Header = header, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var section = new Section(info, expander, results, status);
        expander.Expanding += async (_, _) =>
        {
            if (section.Page is null) await RunAsync(token => LoadSectionAsync(section, token));
        };
        refresh.Click += async (_, _) => await RunAsync(token => LoadSectionAsync(section, token));
        all.Click += async (_, _) => await RunAsync(token => LoadAsync(new(info.Shelf, 1, new()), token));
        return section;
    }

    private async Task LoadSectionAsync(Section section, CancellationToken token)
    {
        if (_client is null) { section.Status.Text = "请先配置 TMDB。"; return; }
        var previous = section.Updated is { } updated ? $"更新于 {updated.LocalDateTime:MM-dd HH:mm:ss}" : "尚未成功加载";
        section.Status.Text = "正在加载 · " + previous;
        try
        {
            var page = await _client.GetShelfAsync(section.Info.Shelf, 1, new(), token);
            token.ThrowIfCancellationRequested();
            section.Page = page; section.Updated = DateTimeOffset.Now;
            section.Results.ItemsSource = page.Items.Select(title => new Card(title)).ToArray();
            section.Status.Text = $"更新于 {section.Updated.Value.LocalDateTime:MM-dd HH:mm:ss}" + (page.Items.Count == 0 ? " · 暂无作品" : $" · {page.Items.Count} 部作品");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            section.Status.Text = "已取消 · " + previous; throw;
        }
        catch (Exception error)
        {
            section.Status.Text = (error is OperationCanceledException ? "读取超时" : "读取失败") + " · " + previous + "；可刷新此分区重试。";
        }
    }

    private void ClearSections()
    {
        SectionList.Children.Clear(); _sections.Clear();
    }

    private async void LayoutClicked(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _dialog is not null || _closed) return;
        var order = _layout.Order.ToList(); var hidden = _layout.Hidden.ToHashSet();
        var rows = new StackPanel { Spacing = 8 };
        void Render()
        {
            rows.Children.Clear();
            foreach (var shelf in order)
            {
                var info = CatalogShelfInfo.All.Single(value => value.Shelf == shelf);
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var show = new CheckBox { Content = info.Name, IsChecked = !hidden.Contains(shelf) };
                show.Checked += (_, _) => hidden.Remove(shelf); show.Unchecked += (_, _) => hidden.Add(shelf);
                var up = new Button { Content = "上移", IsEnabled = order[0] != shelf };
                var down = new Button { Content = "下移", IsEnabled = order[^1] != shelf };
                void Move(int delta) { var index = order.IndexOf(shelf); order.RemoveAt(index); order.Insert(index + delta, shelf); Render(); }
                up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
                Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
                row.Children.Add(show); row.Children.Add(up); row.Children.Add(down); rows.Children.Add(row);
            }
        }
        Render();
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "管理发现分区",
            Content = new ScrollViewer { Content = rows, MaxHeight = 480 }, PrimaryButtonText = "保存", SecondaryButtonText = "恢复默认", CloseButtonText = "取消" };
        _dialog = dialog;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); } finally { _dialog = null; }
        if (_closed || result == ContentDialogResult.None) return;
        var next = result == ContentDialogResult.Secondary ? CatalogLayout.Default : new CatalogLayout(order, hidden);
        await RunAsync(async token =>
        {
            await _layoutStore.SaveAsync(next, token);
            _layout = next;
            await ShowOverviewAsync(token);
        });
    }
}
