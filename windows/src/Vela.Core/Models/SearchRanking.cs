namespace Vela.Core;

/// <summary>搜索匹配程度，值越小越靠前。</summary>
public enum SearchMatch
{
    /// <summary>去掉空白与标点后完全相同。</summary>
    Exact,
    /// <summary>忽略大小写完全相同。</summary>
    ExactText,
    /// <summary>标题包含整个关键词。</summary>
    Phrase,
    /// <summary>去掉空白与标点后包含。</summary>
    NormalizedPhrase,
    /// <summary>关键词的每个词都出现在标题的某个词中。</summary>
    AllWords,
    /// <summary>单个关键词出现在标题的某个词中。</summary>
    SingleWord
}

/// <summary>
/// 搜索结果的相关度排序：服务器搜索还会匹配简介、演职员等字段，
/// 这里按标题 / 原标题与关键词的匹配程度排序，标题完全不含关键词的结果不显示。
/// </summary>
public static class SearchRanking
{
    /// <summary>多个候选文本（标题、原标题）中最好的匹配；都不匹配时为 null。</summary>
    public static SearchMatch? BestMatch(string query, IEnumerable<string?> texts)
    {
        SearchMatch? best = null;
        foreach (var text in texts)
        {
            if (text is null || Match(text, query) is not { } match) continue;
            if (best is null || match < best) best = match;
        }
        return best;
    }

    /// <summary>按匹配程度稳定排序并丢弃不匹配的条目。</summary>
    public static IReadOnlyList<T> Rank<T>(IEnumerable<T> items, string query, Func<T, IEnumerable<string?>> texts) =>
    [
        .. items
            .Select(item => (item, match: BestMatch(query, texts(item))))
            .Where(pair => pair.match is not null)
            // OrderBy 是稳定排序，同一匹配等级内保持原有顺序。
            .OrderBy(pair => pair.match)
            .Select(pair => pair.item)
    ];

    internal static SearchMatch? Match(string text, string query)
    {
        var trimmedQuery = query.Trim();
        if (string.IsNullOrWhiteSpace(text) || trimmedQuery.Length == 0) return null;
        var lowerQuery = trimmedQuery.ToLowerInvariant();
        var lowerText = text.ToLowerInvariant();
        var normalizedQuery = Normalized(lowerQuery);
        var normalizedText = Normalized(lowerText);
        var queryWords = Words(lowerQuery);
        var tokens = Words(lowerText);

        if (normalizedText == normalizedQuery) return SearchMatch.Exact;
        if (lowerText == lowerQuery) return SearchMatch.ExactText;
        if (lowerText.Contains(lowerQuery, StringComparison.Ordinal)) return SearchMatch.Phrase;
        if (normalizedQuery.Length > 0 && normalizedText.Contains(normalizedQuery, StringComparison.Ordinal)) return SearchMatch.NormalizedPhrase;
        bool InSomeToken(string word) => tokens.Any(token => token.Contains(word, StringComparison.Ordinal));
        if (queryWords.Length > 0 && queryWords.All(InSomeToken)) return SearchMatch.AllWords;
        if (queryWords.Length == 1 && InSomeToken(queryWords[0])) return SearchMatch.SingleWord;
        return null;
    }

    /// <summary>空白、标点与符号都视为分隔符。</summary>
    private static bool IsSeparator(char value) => char.IsWhiteSpace(value) || char.IsPunctuation(value) || char.IsSymbol(value);

    private static string[] Words(string text)
    {
        var words = new List<string>();
        var start = -1;
        for (var index = 0; index <= text.Length; index++)
        {
            var separator = index == text.Length || IsSeparator(text[index]);
            if (!separator && start < 0) start = index;
            if (separator && start >= 0)
            {
                words.Add(text[start..index]);
                start = -1;
            }
        }
        return [.. words];
    }

    private static string Normalized(string text) => string.Concat(text.Where(value => !IsSeparator(value)));
}
