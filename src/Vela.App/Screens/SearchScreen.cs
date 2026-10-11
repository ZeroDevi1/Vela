using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 聚合搜索：同时搜索所有非私密服务器，结果按电影 / 剧集 / 单集分类、按标题与关键词的匹配程度排序；单个源失败单独提示。
/// 未输入时显示当前服务器的随机推荐（私密服务器不显示：搜索页是跨服务器入口）。
/// TMDB 与豆瓣来源随 W8 的连接设置接入。
/// </summary>
internal sealed class SearchScreen : Screen
{
    /// <summary>输入停顿多久后再搜索，避免每个字符都打到所有服务器。</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(350);
    /// <summary>未输入时推荐的条目数。</summary>
    private const int SuggestionLimit = 10;

    private readonly AutoSuggestBox _box = new() { PlaceholderText = "电影、剧集、单集", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly StackPanel _results = new() { Spacing = VelaTheme.SpacingXL };
    private readonly HashSet<SearchKind> _kinds = [.. Enum.GetValues<SearchKind>()];
    private IReadOnlyList<FederatedSearchSection> _sections = [];
    private IReadOnlyList<MediaItem>? _suggestions;
    private string? _suggestionsServerId;
    private string _query = "";
    private bool _searching;
    private CancellationTokenSource? _searchSource;

    public override string Title => "搜索";

    public SearchScreen()
    {
        _box.TextChanged += (sender, args) =>
        {
            // 选中联想项引起的文字变化由 QuerySubmitted 处理。
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) _ = SearchAsync(_box.Text, Debounce);
        };
        _box.QuerySubmitted += (sender, args) => _ = SearchAsync(args.ChosenSuggestion as string ?? args.QueryText, TimeSpan.Zero);
    }

    public override void Appeared()
    {
        _box.Focus(FocusState.Programmatic);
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
            _searching = false;
            _box.ItemsSource = null;
            UpdateResults();
            return;
        }
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, source.Token);
            _searching = true;
            UpdateResults();
            var sections = await App.Search.SearchAsync(text, App.SearchableSources, cancellationToken: source.Token);
            // 期间用户继续输入时丢弃过期结果。
            if (source.IsCancellationRequested) return;
            _sections = sections;
            _searching = false;
            _box.ItemsSource = SearchResults.Completions(SearchResults.Ranked(sections, text), text);
            UpdateResults();
        }
        catch (OperationCanceledException)
        {
            // 被新的输入取代。
        }
    }

    protected override UIElement Build()
    {
        _box.Margin = new Thickness(PageMargin, 0, PageMargin, 0);
        _box.MaxWidth = 640;
        _box.HorizontalAlignment = HorizontalAlignment.Left;
        _box.Width = 480;
        var stack = new StackPanel { Spacing = VelaTheme.SpacingL, Padding = new Thickness(0, VelaTheme.SpacingL, 0, VelaTheme.SpacingXL) };
        // 输入框与结果容器在重建时复用，先从旧的父级摘下。
        (_box.Parent as Panel)?.Children.Remove(_box);
        (_results.Parent as Panel)?.Children.Remove(_results);
        stack.Children.Add(Heading(Title));
        stack.Children.Add(_box);
        stack.Children.Add(_results);
        UpdateResults();
        return new ScrollViewer { Content = stack };
    }

    /// <summary>只重建结果区，输入框保持焦点与光标。</summary>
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
        if (ranked.Count == 0 && _sections.All(section => section.Error is null))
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
            yield return Message("", "聚合搜索", "同时搜索所有非私密服务器。");
        }
        else
        {
            yield return new MediaShelf("推荐", [.. _suggestions.Select(item => Cards.Poster(item))], PageMargin);
        }
    }
}
