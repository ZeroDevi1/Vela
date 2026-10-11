using System.Globalization;

namespace Vela.Network;

public enum ItemSortField
{
    Name,
    DateCreated,
    PremiereDate,
    CommunityRating,
    Random,
    /// <summary>剧集按最近新增单集的时间排序，用于「最近更新」。</summary>
    DateLastContentAdded,
    ProductionYear,
    CriticRating,
    DatePlayed,
    PlayCount,
    OfficialRating
}

/// <summary><c>/Users/{id}/Items</c> 的查询条件。只暴露当前用到的参数，空值不会出现在请求里。</summary>
public sealed record ItemQuery
{
    public string? ParentId { get; init; }
    public string? SearchTerm { get; init; }
    public IReadOnlyList<string> IncludeItemTypes { get; init; } = [];
    public bool Recursive { get; init; }
    public ItemSortField? SortBy { get; init; }
    public bool SortDescending { get; init; }
    public int StartIndex { get; init; }
    public int? Limit { get; init; }
    public bool? IsFavorite { get; init; }
    /// <summary>只返回具有这些图片类型的条目（例如 <c>Backdrop</c>），用于轮播图。</summary>
    public IReadOnlyList<string> ImageTypes { get; init; } = [];
    /// <summary>只返回这些人物参与的作品（演职人员详情页）。</summary>
    public IReadOnlyList<string> PersonIds { get; init; } = [];
    /// <summary><c>IsPlayed</c>：true 只返回已看，false 只返回未看，null 不筛选。</summary>
    public bool? IsPlayed { get; init; }
    /// <summary><c>AnyProviderIdEquals</c>，例如 <c>Tmdb.123</c>、<c>Imdb.tt456</c>；服务器可能忽略，结果需调用方核对。</summary>
    public IReadOnlyList<string> AnyProviderIds { get; init; } = [];
    /// <summary>只返回这些风格下的条目。</summary>
    public IReadOnlyList<string> GenreIds { get; init; } = [];
    /// <summary>只返回这些工作室下的条目。</summary>
    public IReadOnlyList<string> StudioIds { get; init; } = [];
    /// <summary><c>CollapseBoxSetItems</c>：把属于合集的电影折叠为合集条目（Emby / Jellyfin 均支持）。</summary>
    public bool CollapseBoxSets { get; init; }

    internal List<QueryItem> QueryItems
    {
        get
        {
            var items = new List<QueryItem>();
            void Add(string name, string value) => items.Add(new QueryItem(name, value));
            void AddList(string name, IReadOnlyList<string> values)
            {
                if (values.Count > 0) Add(name, string.Join(',', values));
            }
            static string Flag(bool value) => value ? "true" : "false";

            if (ParentId is not null) Add("ParentId", ParentId);
            if (!string.IsNullOrEmpty(SearchTerm)) Add("SearchTerm", SearchTerm);
            AddList("IncludeItemTypes", IncludeItemTypes);
            if (Recursive) Add("Recursive", "true");
            if (SortBy is { } sortBy)
            {
                // 主排序相同时按名称稳定排序，分页不会重复或漏项。
                Add("SortBy", sortBy == ItemSortField.Name ? "SortName" : $"{sortBy},SortName");
                Add("SortOrder", SortDescending ? "Descending" : "Ascending");
            }
            if (StartIndex > 0) Add("StartIndex", StartIndex.ToString(CultureInfo.InvariantCulture));
            if (Limit is { } limit) Add("Limit", limit.ToString(CultureInfo.InvariantCulture));
            if (IsFavorite is { } favorite) Add("IsFavorite", Flag(favorite));
            AddList("GenreIds", GenreIds);
            AddList("StudioIds", StudioIds);
            AddList("AnyProviderIdEquals", AnyProviderIds);
            AddList("PersonIds", PersonIds);
            if (IsPlayed is { } played) Add("IsPlayed", Flag(played));
            AddList("ImageTypes", ImageTypes);
            if (CollapseBoxSets) Add("CollapseBoxSetItems", "true");
            return items;
        }
    }
}
