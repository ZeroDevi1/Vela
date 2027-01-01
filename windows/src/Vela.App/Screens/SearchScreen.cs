using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 搜索页（遵循决策 D2 与 specs/ia-and-settings.md §4）：
/// 默认聚焦「当前服务器」高响应单服检索，顶部提供范围切换可扩展至「全部来源（非私密服务器 + TMDB + 豆瓣）」；
/// 未输入时展示当前服务器的 Vela 沉浸式随机推荐展台（私密服务器不展示推荐）。
/// </summary>
internal sealed class SearchScreen : Screen
{
    private enum SearchScope { CurrentServer, AllSources }

    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(350);
    private const int SuggestionLimit = 10;

    private readonly StackPanel _results = new() { Spacing = VelaTheme.SpacingXL };
    private readonly HashSet<SearchKind> _kinds = [.. Enum.GetValues<SearchKind>()];
    private SearchScope _scope = SearchScope.CurrentServer;
    private IReadOnlyList<FederatedSearchSection> _sections = [];
    private IReadOnlyList<MediaItem> _ranked = [];
    private IReadOnlyList<CatalogTitle>? _tmdb;
    private string? _tmdbError;
    private IReadOnlyList<DoubanTitle>? _douban;
    private string? _doubanError;
    private IReadOnlyList<MediaItem>? _suggestions;
    private string? _suggestionsServerId;
    private string _query = "";
    private bool _searching;
    private CancellationTokenSource? _searchSource;
    private Border? _ambientGlow;
    private Windows.UI.Color? _ambientTone;

    public override string Title => "搜索";

    public Action<IReadOnlyList<string>?>? CompletionsChanged { get; init; }

    public void Search(string text, bool immediate) => _ = SearchAsync(text, immediate ? TimeSpan.Zero : Debounce);

    public override void Appeared()
    {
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
                IncludeItemTypes = ["Movie", "Series"], Recursive = true, SortBy = ItemSortField.Random, Limit = SuggestionLimit,
                ImageTypes = ["Backdrop"]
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

    private IReadOnlyList<FederatedSearchSource> ActiveSearchSources()
    {
        if (_scope == SearchScope.AllSources) return App.SearchableSources;
        if (App.Servers.ActiveServer is { } active && App.IsActiveServerAccessible && App.ActiveClient is { } client)
        {
            return [new FederatedSearchSource(active.Id, active.DisplayName, client)];
        }
        return [];
    }

    private async Task SearchAsync(string text, TimeSpan delay)
    {
        _searchSource?.Cancel();
        text = text.Trim();
        _query = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _sections = [];
            _ranked = [];
            (_tmdb, _tmdbError, _douban, _doubanError) = (null, null, null, null);
            _searching = false;
            CompletionsChanged?.Invoke(null);
            UpdateResults();
            return;
        }
        using var source = _searchSource = new CancellationTokenSource();
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, source.Token);
            _searching = true;
            _sections = [];
            _ranked = [];
            (_tmdb, _tmdbError, _douban, _doubanError) = (null, null, null, null);
            UpdateResults();
            var sources = ActiveSearchSources();
            var servers = App.Search.SearchAsync(text, sources, cancellationToken: source.Token);
            var includeExternal = _scope == SearchScope.AllSources;
            var tmdb = includeExternal && App.Catalog.Client is { } catalog ? Capture(() => catalog.SearchAsync(text, source.Token)) : null;
            var douban = includeExternal && App.Subscriptions.IsConnected ? Capture(() => App.Subscriptions.SearchDoubanAsync(text, source.Token)) : null;
            var sections = await servers;
            if (source.IsCancellationRequested) return;
            _sections = sections;
            _ranked = SearchResults.Ranked(sections, text);
            CompletionsChanged?.Invoke(SearchResults.Completions(_ranked, text));
            // 外部目录较慢时，先显示已返回的媒体库结果。
            var published = _ranked.Count > 0 && (tmdb?.IsCompleted == false || douban?.IsCompleted == false);
            if (published) UpdateResults();
            var tmdbResult = tmdb is null ? default : await tmdb;
            var doubanResult = douban is null ? default : await douban;
            if (source.IsCancellationRequested) return;
            (_tmdb, _tmdbError) = tmdbResult;
            (_douban, _doubanError) = doubanResult;
            _searching = false;
            if (!published || _tmdb?.Count > 0 || _douban?.Count > 0 || _tmdbError is not null || _doubanError is not null)
            {
                UpdateResults();
            }
        }
        catch (OperationCanceledException)
        {
            // 被新的输入取代。
        }
        finally
        {
            if (ReferenceEquals(_searchSource, source))
            {
                _searchSource = null;
                _searching = false;
            }
        }
    }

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
        (_results.Parent as Panel)?.Children.Remove(_results);
        stack.Children.Add(HeaderRow());
        stack.Children.Add(_results);
        UpdateResults();

        _ambientGlow = new Border { Height = 440, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        ApplyAmbientGlow();
        var root = new Grid { Children = { _ambientGlow, new ScrollViewer { Content = stack } } };
        root.ActualThemeChanged += (_, _) => ApplyAmbientGlow();
        return root;
    }

    private Grid HeaderRow()
    {
        var serverName = App.Servers.ActiveServer?.DisplayName ?? "当前服务器";
        var scopeBar = new VelaPillBar<SearchScope>(
            [
                (SearchScope.CurrentServer, $"当前服务器（{serverName}）"),
                (SearchScope.AllSources, "全部来源（跨服 / 目录）")
            ],
            _scope,
            selected =>
            {
                _scope = selected;
                if (!string.IsNullOrWhiteSpace(_query)) _ = SearchAsync(_query, TimeSpan.Zero);
            });
        scopeBar.HorizontalAlignment = HorizontalAlignment.Right;

        var grid = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0), ColumnSpacing = VelaTheme.SpacingL };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = VelaStyles.SingleLine(Title, VelaStyles.Title);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(scopeBar, 1);
        scopeBar.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(title);
        grid.Children.Add(scopeBar);
        return grid;
    }

    private void UpdateResults()
    {
        _results.Children.Clear();
        if (string.IsNullOrWhiteSpace(_query))
        {
            foreach (var section in SuggestionSections()) _results.Children.Add(section);
            return;
        }
        SetAmbientTone(null);
        var ranked = _ranked;
        if (_searching && _sections.Count == 0)
        {
            _results.Children.Add(Loading());
            return;
        }
        var catalogEmpty = (_tmdb?.Count ?? 0) == 0 && (_douban?.Count ?? 0) == 0 && _tmdbError is null && _doubanError is null;
        if (ranked.Count == 0 && _sections.All(section => section.Error is null) && catalogEmpty)
        {
            var hint = _scope == SearchScope.CurrentServer ? "可切换到「全部来源」搜索其余非私密服务器及 TMDB / 豆瓣。" : "换个关键词试试；搜索范围是所有非私密服务器。";
            _results.Children.Add(Message("\uE721", $"没有找到「{_query}」", hint));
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
            catch (Exception error) when (error is TmdbException or ApiException) { }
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
            SetAmbientTone(null);
            yield return Message("\uE721", "沉浸式搜索", "在顶部搜索框输入片名、剧集或关键词；私密服务器不会出现在跨服推荐中。");
        }
        else
        {
            // 未输入时呈现 Vela 沉浸式随机推荐展台 + 列表卡片。
            yield return new HeroCarousel(App, _suggestions, Cards.OpenItem, PlaySuggestionAsync, SetAmbientTone);
            yield return new MediaShelf("随机发现", [.. _suggestions.Select(item => Cards.Poster(item))], PageMargin);
        }
    }

    private async Task PlaySuggestionAsync(MediaItem item)
    {
        if (!App.CanPlay) return;
        if (item.Kind.IsPlayable())
        {
            App.Play(PlaybackRequest.ForItem(item));
            return;
        }
        if (item.Kind == MediaItemKind.Series && App.Client(item.ServerId) is { } client)
        {
            try
            {
                var nextUp = await client.SeriesNextUpAsync(item.Id) ?? (await client.EpisodesAsync(item.Id)).FirstOrDefault();
                if (nextUp is not null)
                {
                    App.Play(PlaybackRequest.ForItem(nextUp));
                    return;
                }
            }
            catch (ApiException) { }
        }
        Cards.OpenItem(item);
    }

    private void SetAmbientTone(Windows.UI.Color? tone)
    {
        _ambientTone = tone;
        ApplyAmbientGlow();
    }

    private void ApplyAmbientGlow()
    {
        if (_ambientGlow is null) return;
        if (_ambientTone is not { } tone)
        {
            _ambientGlow.Background = null;
            return;
        }
        _ambientGlow.Background = AmbientToneHelper.CreateGlowBrush(tone, _ambientGlow.ActualTheme == ElementTheme.Light);
    }
}
