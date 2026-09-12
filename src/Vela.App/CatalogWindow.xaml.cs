using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

/// <summary>与服务器浏览独立的目录窗口；请求、凭据和作品身份不借用当前媒体账号。</summary>
public sealed partial class CatalogWindow : Window
{
    private sealed record Location(CatalogShelf Shelf, int Page, CatalogFilter Filter, string? Search = null);
    private sealed class Card(CatalogTitle title)
    {
        public CatalogTitle Title { get; } = title;
        public string Name => Title.Name;
        public string Summary => Title.Summary;
        public ImageSource? Poster { get; } = title.Poster is { } uri ? new BitmapImage(uri) : null;
    }
    private readonly TmdbCredentialStore _store = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "tmdb.bin"));
    private TmdbCatalogClient? _client;
    private CancellationTokenSource? _operation;
    private Location? _location, _requested;
    private CatalogPage? _page;
    private bool _ready, _syncing, _closed;
    private CatalogMediaType? _genreType;
    private ContentDialog? _dialog;
    private readonly AccountStore _accounts;
    private readonly Func<Guid, string, CatalogIdentity?, Task<bool>> _openResource;
    private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CatalogWindow(ElementTheme theme, AccountStore accounts, Func<Guid, string, CatalogIdentity?, Task<bool>> openResource)
    {
        _accounts = accounts;
        _openResource = openResource;
        InitializeComponent();
        Root.RequestedTheme = theme;
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "vela-app.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 850));
        Closed += (_, _) => { _closed = true; _initialized.TrySetCanceled(); _operation?.Cancel(); _dialog?.Hide(); _bangumiWindow?.Close(); _client?.Dispose(); };
        ResetShelves();
    }
    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= WindowLoaded;
        _ready = true;
        try { await RunAsync(async token =>
        {
            try { _layout = await _layoutStore.LoadAsync(token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { ShowStatus("分区布局无法读取，暂用默认布局；原文件未修改，可在管理分区中重置。", InfoBarSeverity.Warning); }
            var credential = await _store.LoadAsync(token);
            if (credential is not null) _client = new(credential);
            await ShowOverviewAsync(token);
        }); }
        finally { _initialized.TrySetResult(); }
    }
    private void ResetShelves()
    {
        _syncing = true;
        try
        {
            ShelfChoice.ItemsSource = CatalogShelfInfo.All.Where(value => value.Category == (CatalogCategory)Math.Max(0, CategoryChoice.SelectedIndex)).ToArray();
            ShelfChoice.SelectedIndex = 0;
            ResetFilters();
        }
        finally { _syncing = false; }
    }
    private void ResetFilters()
    {
        YearBox.Text = ""; CountryChoice.SelectedIndex = SortChoice.SelectedIndex = 0;
        GenreChoice.ItemsSource = new[] { new CatalogGenre(0, "全部类型") }; GenreChoice.SelectedIndex = 0;
        _genreType = null;
        Filters.Visibility = ShelfChoice.SelectedItem is CatalogShelfInfo { Filterable: true } ? Visibility.Visible : Visibility.Collapsed;
    }
    private Location SelectedLocation(bool useFilters = false)
    {
        var shelf = ShelfChoice.SelectedItem as CatalogShelfInfo ?? throw new InvalidOperationException("未选择目录分区。");
        int? year = null;
        if (useFilters && shelf.Filterable && YearBox.Text.Trim().Length > 0)
            year = int.TryParse(YearBox.Text.Trim(), out var value) ? value : throw new ArgumentException("年份无效。");
        var genre = (GenreChoice.SelectedItem as CatalogGenre)?.Id;
        return new(shelf.Shelf, 1, useFilters && shelf.Filterable
            ? new(genre is > 0 ? genre : null, year, (CountryChoice.SelectedItem as ComboBoxItem)?.Tag as string ?? "", (CatalogSort)Math.Max(0, SortChoice.SelectedIndex)) : new());
    }
    private async void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _syncing || _operation is not null) return;
        ResetShelves(); await RunAsync(ShowOverviewAsync);
    }
    private async void ShelfChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _syncing || _operation is not null) return;
        ResetFilters(); await RunAsync(token => LoadAsync(SelectedLocation(), token));
    }
    private async void BrowseClicked(object sender, RoutedEventArgs e) => await RunAsync(token => LoadAsync(SelectedLocation(), token));
    private async void FilterClicked(object sender, RoutedEventArgs e) => await RunAsync(token => LoadAsync(SelectedLocation(true), token));
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        if (_overview)
        {
            if (CategoryChoice.SelectedIndex == 0) await LoadLibraryHomeAsync(token);
            foreach (var section in _sections.Values.Where(value => SectionList.Children.Contains(value.Expander) && value.Expander.IsExpanded)) await LoadSectionAsync(section, token);
        }
        else await LoadAsync(_requested ?? _location ?? SelectedLocation(), token);
    });
    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        await RunAsync(token => LoadAsync(new(CatalogShelf.Day, 1, new(), args.QueryText), token));
    private async void PreviousClicked(object sender, RoutedEventArgs e)
    { if (_location is { Page: > 1 } location) await RunAsync(token => LoadAsync(location with { Page = location.Page - 1 }, token)); }
    private async void NextClicked(object sender, RoutedEventArgs e)
    { if (_location is { } location && _page is { } page && page.Page < page.TotalPages) await RunAsync(token => LoadAsync(location with { Page = location.Page + 1 }, token)); }
    private void CancelClicked(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private async Task LoadAsync(Location location, CancellationToken token)
    {
        _requested = location;
        if (_client is null) { ShowStatus("尚未配置 TMDB，请先打开“配置 TMDB”。", InfoBarSeverity.Informational); return; }
        var info = CatalogShelfInfo.All.Single(value => value.Shelf == location.Shelf);
        var page = location.Search is { } query ? await _client.SearchAsync(query, location.Page, token)
            : await _client.GetShelfAsync(location.Shelf, location.Page, location.Filter, token);
        if (location.Search is null && info.Filterable && info.MediaType is { } type && _genreType != type)
        {
            try
            {
                var genres = await _client.GetGenresAsync(type, token);
                GenreChoice.ItemsSource = new[] { new CatalogGenre(0, "全部类型") }.Concat(genres).ToArray();
                GenreChoice.SelectedItem = ((IEnumerable<CatalogGenre>)GenreChoice.ItemsSource).FirstOrDefault(genre => genre.Id == location.Filter.Genre) ?? ((IEnumerable<CatalogGenre>)GenreChoice.ItemsSource).First();
                _genreType = type;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { ShowStatus($"作品已读取，但类型筛选暂不可用（{error.GetType().Name}）。", InfoBarSeverity.Warning); }
        }
        token.ThrowIfCancellationRequested();
        _page = page; _location = location;
        _overview = false; Sections.Visibility = Visibility.Collapsed; Results.Visibility = Pagination.Visibility = Visibility.Visible;
        _syncing = true;
        try
        {
            SearchBox.Text = location.Search ?? "";
            if (location.Search is null)
            {
                CategoryChoice.SelectedIndex = (int)info.Category;
                ShelfChoice.ItemsSource = CatalogShelfInfo.All.Where(value => value.Category == info.Category).ToArray();
                ShelfChoice.SelectedItem = info;
                YearBox.Text = location.Filter.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
                CountryChoice.SelectedItem = CountryChoice.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string, location.Filter.Country, StringComparison.OrdinalIgnoreCase));
                SortChoice.SelectedIndex = (int)location.Filter.Sort;
            }
        }
        finally { _syncing = false; }
        Results.ItemsSource = page.Items.Select(title => new Card(title)).ToArray();
        ResultHeading.Text = location.Search is null ? info.Name : $"搜索：{location.Search}";
        Filters.Visibility = location.Search is null && info.Filterable ? Visibility.Visible : Visibility.Collapsed;
        PageLabel.Text = page.Items.Count == 0 ? "没有匹配的作品" : $"第 {page.Page} / {page.TotalPages} 页 · {page.Items.Count} 部作品";
    }

    private async void TitleClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Card card || _client is null) return;
        await RunAsync(token => ShowTitleAsync(card.Title, token));
    }
    private async void ConfigureClicked(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _dialog is not null) return;
        var kind = new ComboBox { Header = "凭据类型", HorizontalAlignment = HorizontalAlignment.Stretch };
        kind.Items.Add(new ComboBoxItem { Content = "API Read Access Token" }); kind.Items.Add(new ComboBoxItem { Content = "API Key（v3）" });
        kind.SelectedIndex = 0;
        var secret = new PasswordBox { Header = "TMDB 访问凭据", PasswordRevealMode = PasswordRevealMode.Peek };
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(kind); content.Children.Add(secret);
        content.Children.Add(new TextBlock { Text = "凭据仅用于 TMDB，验证后加密保存在当前 Windows 用户下。不会读取或替换媒体服务器令牌。", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new HyperlinkButton { Content = "打开 TMDB API 设置", NavigateUri = new("https://www.themoviedb.org/settings/api") });
        _dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "配置 TMDB",
            Content = content, PrimaryButtonText = "验证并保存", SecondaryButtonText = "移除本地凭据", CloseButtonText = "取消" };
        ContentDialogResult result;
        try { result = await _dialog.ShowAsync(); } finally { _dialog = null; }
        if (_closed) { secret.Password = ""; return; }
        var value = secret.Password; secret.Password = "";
        if (result == ContentDialogResult.Secondary)
        {
            await RunAsync(async token => { token.ThrowIfCancellationRequested(); await _store.RemoveAsync(); _client?.Dispose(); _client = null; Results.ItemsSource = null; _page = null; ClearSections(); PageLabel.Text = "尚未配置"; ShowStatus("已移除本地 TMDB 凭据。", InfoBarSeverity.Informational); });
        }
        else if (result == ContentDialogResult.Primary)
        {
            await RunAsync(async token =>
            {
                var credential = new TmdbCredential(kind.SelectedIndex == 0 ? TmdbCredentialKind.ReadAccessToken : TmdbCredentialKind.ApiKey, value);
                var candidate = new TmdbCatalogClient(credential);
                try
                {
                    await candidate.GetGenresAsync(CatalogMediaType.Movie, token);
                    await _store.SaveAsync(credential, token);
                    _client?.Dispose(); _client = candidate;
                    ClearSections();
                    await ShowOverviewAsync(token);
                }
                finally { if (!ReferenceEquals(_client, candidate)) candidate.Dispose(); }
            });
        }
    }
    private async void CreditsClicked(object sender, RoutedEventArgs e)
    {
        if (_dialog is not null || _operation is not null || _closed) return;
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new Image { Source = new SvgImageSource(new("ms-appx:///Assets/tmdb-logo.svg")), Width = 100, HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(new TextBlock { Text = "This product uses the TMDB API but is not endorsed or certified by TMDB.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new HyperlinkButton { Content = "The Movie Database", NavigateUri = new("https://www.themoviedb.org") });
        _dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "目录数据来源", Content = content, CloseButtonText = "关闭" };
        try { await _dialog.ShowAsync(); } finally { _dialog = null; }
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_operation is not null || _closed) return;
        using var cancellation = new CancellationTokenSource(); _operation = cancellation;
        SetBusy(true); Status.IsOpen = false;
        try { await action(cancellation.Token); }
        catch (OperationCanceledException) { if (!_closed) ShowStatus(cancellation.IsCancellationRequested ? "请求已取消，保留此前结果。" : "TMDB 请求超时，保留此前结果，可刷新重试。", InfoBarSeverity.Warning); }
        catch (Exception error)
        {
            if (!_closed) ShowStatus(error switch
            {
                SubscriptionMutationUnconfirmedException => error.Message,
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "TMDB 凭据无效，请重新配置。",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "TMDB 请求过于频繁，请稍后刷新重试。",
                HttpRequestException => "无法读取 TMDB，保留此前结果，请检查网络或稍后刷新。",
                ArgumentException => "请检查凭据、年份和筛选条件。",
                _ => $"目录操作失败（{error.GetType().Name}），保留此前结果。"
            }, InfoBarSeverity.Error);
        }
        finally { _operation = null; if (!_closed) SetBusy(false); }
    }
    private void SetBusy(bool busy)
    {
        CategoryChoice.IsEnabled = ShelfChoice.IsEnabled = BrowseButton.IsEnabled = SearchBox.IsEnabled = RefreshButton.IsEnabled = ConfigureButton.IsEnabled = CreditsButton.IsEnabled = Filters.IsEnabled = Results.IsEnabled = !busy;
        OverviewButton.IsEnabled = LayoutButton.IsEnabled = Sections.IsEnabled = !busy;
        DoubanButton.IsEnabled = !busy;
        Progress.Visibility = CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = !busy && _page is { Page: > 1 };
        NextButton.IsEnabled = !busy && _page is { } page && page.Items.Count > 0 && page.Page < page.TotalPages;
    }
    private void ShowStatus(string text, InfoBarSeverity severity)
    { Status.Message = text; Status.Severity = severity; Status.IsOpen = true; }
}
