namespace Vela.Domain;

/// <summary>服务端排序字段；UI 只提交明确支持的选项，不以当前页本地排序冒充全库排序。</summary>
public enum MediaSort
{
    /// <summary>服务端规范化名称。</summary>
    SortName,
    /// <summary>加入媒体库的时间。</summary>
    DateCreated,
    /// <summary>发行或首播日期。</summary>
    PremiereDate,
    /// <summary>作品年份。</summary>
    ProductionYear,
    /// <summary>公众评分。</summary>
    CommunityRating,
    /// <summary>影评人评分。</summary>
    CriticRating,
    /// <summary>本账号最近播放时间。</summary>
    DatePlayed,
    /// <summary>本账号播放次数。</summary>
    PlayCount,
    /// <summary>家长分级。</summary>
    OfficialRating,
    /// <summary>播放时长。</summary>
    Runtime,
    /// <summary>服务器随机顺序，跨页不能保证稳定。</summary>
    Random,
    /// <summary>季/集/曲目原始编号。</summary>
    IndexNumber
}

/// <summary>服务端用户观看状态筛选，独立于收藏范围。</summary>
public enum MediaWatchFilter
{
    /// <summary>不限制观看状态。</summary>
    All,
    /// <summary>只显示已看条目。</summary>
    Played,
    /// <summary>只显示未看条目。</summary>
    Unplayed,
    /// <summary>只显示可续播条目。</summary>
    Resumable
}

/// <summary>一次不可变的媒体查询，页面、分页和返回历史共享完整条件。</summary>
public sealed record MediaQuery
{
    /// <summary>父媒体库或文件夹 ID，全服为 null。</summary>
    public string? ParentId { get; init; }
    /// <summary>服务端递归搜索词；空白不发送。</summary>
    public string? Search { get; init; }
    /// <summary>零起点偏移，必须非负。</summary>
    public int Start { get; init; }
    /// <summary>页长，允许 1–200，默认 60。</summary>
    public int Limit { get; init; } = 60;
    /// <summary>全库服务端排序字段。</summary>
    public MediaSort Sort { get; init; } = MediaSort.SortName;
    /// <summary>是否降序，默认升序。</summary>
    public bool Descending { get; init; }
    /// <summary>是否递归父范围；普通文件夹浏览为 false。</summary>
    public bool Recursive { get; init; }
    /// <summary>是否只查询当前用户收藏。</summary>
    public bool Favorites { get; init; }
    /// <summary>当前用户观看状态筛选。</summary>
    public MediaWatchFilter Watch { get; init; }
    /// <summary>服务端条目类型列表，空集合表示不限制。</summary>
    public IReadOnlyList<string> Types { get; init; } = [];
    /// <summary>流派名称，缺省不筛选。</summary>
    public string? Genre { get; init; }
    /// <summary>服务端标签，缺省不筛选。</summary>
    public string? Tag { get; init; }
    /// <summary>演员或制作人员 ID，用于人物作品页。</summary>
    public string? PersonId { get; init; }
    /// <summary>年份，缺省不筛选。</summary>
    public int? Year { get; init; }
}
