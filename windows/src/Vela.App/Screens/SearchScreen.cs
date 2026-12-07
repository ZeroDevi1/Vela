using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 聚合搜索（输入框在主窗口标题栏，经 <see cref="Search"/> 传入关键词）：同时搜索所有非私密服务器，结果按电影 / 剧集 / 单集分类、按标题与关键词的匹配程度排序；单个源失败单独提示。
/// 未输入时显示当前服务器的随机推荐（私密服务器不显示：搜索页是跨服务器入口）。
/// 另外搜索 TMDB（已配置凭据时）与豆瓣（经 MoviePilot，已连接时）：这两类是目录条目，进入目录详情后再按 provider id 匹配服务器资源。
/// </summary>
internal sealed class SearchScreen : Screen
{
    /// <summary>输入停顿多久后再搜索，避免每个字符都打到所有服务器。</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(350);
    /// <summary>未输入时推荐的条目数。</summary>
    private const int SuggestionLimit = 10;

    private readonly StackPanel _results = new() { Spacing = VelaTheme.SpacingXL };
    private readonly HashSet<SearchKind> _kinds = [.. Enum.GetValues<SearchKind>()];
    private IReadOnlyList<FederatedSearchSection> _sections = [];
    /// <summary>TMDB 结果；未配置或尚未搜索为 null。失败原因在 <see cref="_tmdbError"/>。</summary>
    private IReadOnlyList<CatalogTitle>? _tmdb;
    private string? _tmdbError;
    /// <summary>豆瓣结果；未连接 MoviePilot 或尚未搜索为 null。失败原因在 <see cref="_doubanError"/>。</summary>
    private IReadOnlyList<DoubanTitle>? _douban;
    private string? _doubanError;
    private IReadOnlyList<MediaItem>? _suggestions;
    private string? _suggestionsServerId;
    private string _query = "";
    private bool _searching;
    private CancellationTokenSource? _searchSource;

    public override string Title => "搜索";

    /// <summary>联想词变化时通知输入框所在的外壳；null 表示清空。</summary>
    public Action<IReadOnlyList<string>?>? CompletionsChanged { get; init; }

    /// <summary>按关键词搜索。</summary>
    /// <param name="immediate">false 时等输入停顿 <see cref="Debounce"/> 后再搜索；true（回车提交）立即搜索。</param>
    public void Search(string text, bool immediate) => _ = SearchAsync(text, immediate ? TimeSpan.Zero : Debounce);

    public override void Appeared()
    {
        // 切换服务器后推荐随之更换。
        if (_suggestionsServerId != App.Servers.ActiveServer?.Id) _ = LoadSuggestionsAsync();
    }

    public override void Disappeared() => _searchSource?.Cancel();

    private async Task LoadSuggestionsAsync()
    {
        var server = App.Servers.ActiveServer;
        _suggestionsServerId = server?.Id;
        _suggestions = null;
        if (server is { IsPrivate: false } && App.ActiveClient is { } client)
        {
            var (page, _) = await TryLoad(() => client.ItemsAsync(new ItemQuery
            {
                IncludeItemTypes = ["Movie", "Series"], Recursive = true, SortBy = ItemSortField.Random, Limit = SuggestionLimit
            }));
            if (_suggestionsServerId != server.Id) return;
            _suggestions = page?.Items ?? [];
        }
        else
        {
            _suggestions = [];
        }
        UpdateResults();
    }

    private async Task SearchAsync(string text, TimeSpan delay)
    {
        _searchSource?.Cancel();
        var source = _searchSource = new CancellationTokenSource();
        _query = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _sections = [];
            (_tmdb, _tmdbError, _douban, _doubanError) = (null, null, null, null);
            _searching = false;
            CompletionsChanged?.Invoke(null);
            UpdateResults();
            return;
        }
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, source.Token);
            _searching = true;
            UpdateResults();
            var servers = App.Search.SearchAsync(text, App.SearchableSources, cancellationToken: source.Token);
            var tmdb = App.Catalog.Client is { } catalog ? Capture(() => catalog.SearchAsync(text, source.Token)) : null;
            var douban = App.Subscriptions.IsConnected ? Capture(() => App.Subscriptions.SearchDoubanAsync(text, source.Token)) : null;
            var sections = await servers;
            var tmdbResult = tmdb is null ? default : await tmdb;
            var doubanResult = douban is null ? default : await douban;
            // 期间用户继续输入时丢弃过期结果。
            if (source.IsCancellationRequested) return;
            _sections = sections;
            (_tmdb, _tmdbError) = tmdbResult;
            (_douban, _doubanError) = doubanResult;
            _searching = false;
            CompletionsChanged?.Invoke(SearchResults.Completions(SearchResults.Ranked(sections, text), text));
            UpdateResults();
        }
        catch (OperationCanceledException)
        {
            // 被新的输入取代。
        }
    }

    /// <summary>目录源单独捕获失败：一个来源失败只影响自己的分区。</summary>
    private static async Task<(IReadOnlyList<T>? Value, string? Error)> Capture<T>(Func<Task<IReadOnlyList<T>>> load)
    {
        try
        {
            return (await load(), null);
        }
        catch (Exception error) when (error is TmdbException or MoviePilotException or ApiException)
        {
            return (null, error.Message);
        }
    }

    protected override UIElement Build()
    {
        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        // 结果容器在重建时复用，先从旧的父级摘下。
        (_results.Parent as Panel)?.Children.Remove(_results);
        stack.Children.Add(Heading(Title));
        stack.Children.Add(_results);
        UpdateResults();
        return new ScrollViewer { Content = stack };
    }

    /// <summary>只重建结果区，不重建整页。</summary>
    private void UpdateResults()
    {
        _results.Children.Clear();
        if (string.IsNullOrWhiteSpace(_query))
        {
            foreach (var section in SuggestionSections()) _results.Children.Add(section);
            return;
        }
        var ranked = SearchResults.Ranked(_sections, _query);
        if (_searching && _sections.Count == 0)
        {
            _results.Children.Add(Loading());
            return;
        }
        var catalogEmpty = (_tmdb?.Count ?? 0) == 0 && (_douban?.Count ?? 0) == 0 && _tmdbError is null && _doubanError is null;
        if (ranked.Count == 0 && _sections.All(section => section.Error is null) && catalogEmpty)
        {
            _results.Children.Add(Message("", $"没有找到「{_query}」", "换个关键词试试；搜索范围是所有非私密服务器。"));
            return;
        }
        _results.Children.Add(KindFilter());
        foreach (var kind in Enum.GetValues<SearchKind>().Where(_kinds.Contains))
        {
            var items = ranked.Where(item => kind.Matches(item)).ToList();
            if (items.Count == 0) continue;
            _results.Children.Add(new MediaShelf(
                $"{kind.Title()}（{items.Count}）",
                [.. items.Select(item => Cards.SeriesPoster(item, SearchResults.Subtitle(item, _sections)))], PageMargin));
        }
        foreach (var section in _sections.Where(section => section.Error is not null))
        {
            _results.Children.Add(Warning($"{section.SourceName}：{section.Error}"));
        }
        if (_tmdb is { Count: > 0 } tmdb)
        {
            _results.Children.Add(new MediaShelf(
                $"TMDB（{tmdb.Count}）", [.. tmdb.Select(title => CatalogCards.Poster(title, Layout.PosterWidth(), () => Open(new CatalogDetailScreen(title))))], PageMargin));
        }
        if (_tmdbError is { } tmdbError) _results.Children.Add(Warning($"TMDB：{tmdbError}"));
        if (_douban is { Count: > 0 } douban)
        {
            _results.Children.Add(new MediaShelf($"豆瓣（{douban.Count}）", [.. douban.Select(title => new MediaCardData
            {
                Title = title.Title, Subtitle = title.Year, ImageUrl = title.PosterUrl, Rating = title.Rating, Width = Layout.PosterWidth(),
                Open = () => _ = OpenDoubanAsync(title)
            })], PageMargin));
        }
        if (_doubanError is { } doubanError) _results.Children.Add(Warning($"豆瓣：{doubanError}"));
    }

    /// <summary>
    /// 豆瓣条目 → 目录详情：只按豆瓣返回的 TMDB / IMDb id 换算，不按标题猜测。
    /// 都没有（或 IMDb id 在 TMDB 找不到同类型条目）时说明原因，并可在浏览器打开豆瓣页面。
    /// </summary>
    private async Task OpenDoubanAsync(DoubanTitle title)
    {
        if (title.TmdbId is { } tmdbId)
        {
            Open(new CatalogDetailScreen(new CatalogTitle
            {
                TmdbId = tmdbId, MediaType = title.MediaType, Title = title.Title, Date = title.Year is { } year ? $"{year}-01-01" : null, VoteAverage = title.Rating
            }));
            return;
        }
        if (title.ImdbId is { } imdbId && App.Catalog.Client is { } client)
        {
            try
            {
                if ((await client.FindAsync(imdbId)).FirstOrDefault(candidate => candidate.MediaType == title.MediaType) is { } match)
                {
                    Open(new CatalogDetailScreen(match));
                    return;
                }
            }
            catch (Exception error) when (error is TmdbException or ApiException)
            {
                // 换算失败与没有 id 一样处理：下面的对话框说明无法匹配。
            }
        }
        if (XamlRoot is not { } root) return;
        var result = await new ContentDialog
        {
            XamlRoot = root, RequestedTheme = App.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "无法匹配到 TMDB 条目", Content = "豆瓣没有提供该条目的 TMDB / IMDb id，无法确认它在服务器中对应哪部作品。",
            PrimaryButtonText = "在豆瓣查看", CloseButtonText = "关闭"
        }.ShowAsync();
        if (result == ContentDialogResult.Primary) _ = Windows.System.Launcher.LaunchUriAsync(new Uri($"https://movie.douban.com/subject/{Uri.EscapeDataString(title.DoubanId)}/"));
    }

    /// <summary>类型筛选（至少保留一项）。</summary>
    private StackPanel KindFilter()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        foreach (var kind in Enum.GetValues<SearchKind>())
        {
            var toggle = new ToggleButton { Content = kind.Title(), IsChecked = _kinds.Contains(kind) };
            toggle.Click += (_, _) =>
            {
                if (_kinds.Contains(kind))
                {
                    if (_kinds.Count > 1) _kinds.Remove(kind);
                }
                else
                {
                    _kinds.Add(kind);
                }
                UpdateResults();
            };
            panel.Children.Add(toggle);
        }
        return panel;
    }

    private IEnumerable<UIElement> SuggestionSections()
    {
        if (_suggestions is null)
        {
            yield return Loading();
        }
        else if (_suggestions.Count == 0)
        {
            yield return Message("", "聚合搜索", "同时搜索所有非私密服务器，以及 TMDB（已配置时）与豆瓣（已连接 MoviePilot 时）。");
        }
        else
        {
            yield return new MediaShelf("推荐", [.. _suggestions.Select(item => Cards.Poster(item))], PageMargin);
        }
    }
}
