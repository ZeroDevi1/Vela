using System.Globalization;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>执行完整的服务端媒体查询；不丢失分页、排序、观看状态或人物范围。</summary>
    /// <param name="userId">当前客户端的服务端用户身份。</param>
    /// <param name="filter">不可变查询条件，页长 1–200、偏移非负。</param>
    /// <param name="cancellationToken">页面离开或查询被替换时取消。</param>
    /// <returns>服务器分页结果；验证、认证、网络或格式错误直接失败。</returns>
    public async Task<MediaPage> GetItemsAsync(string userId, MediaQuery filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegative(filter.Start);
        ArgumentOutOfRangeException.ThrowIfLessThan(filter.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(filter.Limit, 200);
        if (!Enum.IsDefined(filter.Sort) || !Enum.IsDefined(filter.Watch)) throw new ArgumentException("查询选项无效。", nameof(filter));
        if (filter.Year is < 1 or > 9999) throw new ArgumentOutOfRangeException(nameof(filter));
        var query = new Dictionary<string, string>
        {
            ["StartIndex"] = filter.Start.ToString(CultureInfo.InvariantCulture), ["Limit"] = filter.Limit.ToString(CultureInfo.InvariantCulture),
            ["Recursive"] = filter.Recursive || !string.IsNullOrWhiteSpace(filter.Search) || filter.Favorites || filter.PersonId is not null ? "true" : "false",
            ["SortBy"] = filter.Sort.ToString(), ["SortOrder"] = filter.Descending ? "Descending" : "Ascending",
            ["Fields"] = MetadataFields, ["EnableUserData"] = "true"
        };
        // 所有选择同时进入服务端过滤，不在当前页做过滤或重新排序。
        AddQuery(query, "ParentId", filter.ParentId);
        AddQuery(query, "SearchTerm", filter.Search?.Trim());
        AddQuery(query, "Genres", filter.Genre);
        AddQuery(query, "Tags", filter.Tag);
        AddQuery(query, "PersonIds", filter.PersonId);
        if (filter.Year is { } year) query["Years"] = year.ToString(CultureInfo.InvariantCulture);
        if (filter.Types.Count > 0)
        {
            if (filter.Types.Any(type => string.IsNullOrWhiteSpace(type) || type.Any(c => !char.IsAsciiLetter(c))))
                throw new ArgumentException("媒体类型无效。", nameof(filter));
            query["IncludeItemTypes"] = string.Join(',', filter.Types.Distinct(StringComparer.Ordinal));
        }
        var filters = new List<string>();
        if (filter.Favorites) filters.Add("IsFavorite");
        if (filter.Watch != MediaWatchFilter.All) filters.Add(filter.Watch switch
        {
            MediaWatchFilter.Played => "IsPlayed", MediaWatchFilter.Unplayed => "IsUnplayed", MediaWatchFilter.Resumable => "IsResumable",
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        });
        if (filters.Count > 0) query["Filters"] = string.Join(',', filters);
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Items?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>获取服务端按用户计算的接下来观看，不用本地集号猜测观看历史。</summary>
    /// <param name="userId">固定用户 ID。</param>
    /// <param name="cancellationToken">页面取消信号。</param>
    /// <param name="seriesId">可选系列范围，首页为 null。</param>
    /// <param name="start">零起点分页偏移。</param>
    /// <returns>最多 30 条下一集结果；无观看历史可为空。</returns>
    public async Task<MediaPage> GetNextUpAsync(string userId, CancellationToken cancellationToken, string? seriesId = null, int start = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        var query = new Dictionary<string, string> { ["UserId"] = userId, ["Limit"] = "30", ["StartIndex"] = start.ToString(CultureInfo.InvariantCulture),
            ["Fields"] = MetadataFields, ["EnableUserData"] = "true", ["EnableImages"] = "true" };
        AddQuery(query, "SeriesId", seriesId);
        using var json = await SendAsync(HttpMethod.Get, $"Shows/NextUp?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>读取指定系列的真实季列表，包含特别篇，不把系列作为无简介文件夹处理。</summary>
    /// <param name="userId">固定用户 ID。</param>
    /// <param name="seriesId">系列条目 ID。</param>
    /// <param name="cancellationToken">页面取消信号。</param>
    /// <returns>季列表；认证或无此系列等错误直接抛出。</returns>
    public async Task<MediaPage> GetSeasonsAsync(string userId, string seriesId, CancellationToken cancellationToken)
    {
        var query = Query(new() { ["UserId"] = userId, ["Fields"] = MetadataFields, ["EnableUserData"] = "true" });
        using var json = await SendAsync(HttpMethod.Get, $"Shows/{Segment(seriesId)}/Seasons?{query}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>按系列及可选季分页读取单集，使用服务端集顺序。</summary>
    /// <param name="userId">固定用户身份。</param>
    /// <param name="seriesId">所属系列 ID。</param>
    /// <param name="seasonId">可选季 ID；全系列为 null。</param>
    /// <param name="start">非负分页偏移。</param>
    /// <param name="cancellationToken">页面取消信号。</param>
    /// <returns>最多 100 集及总数；未知与零项分别保留。</returns>
    public async Task<MediaPage> GetEpisodesAsync(string userId, string seriesId, string? seasonId, int start, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        var query = new Dictionary<string, string> { ["UserId"] = userId, ["Fields"] = MetadataFields,
            ["StartIndex"] = start.ToString(CultureInfo.InvariantCulture), ["Limit"] = "100", ["EnableUserData"] = "true" };
        AddQuery(query, "SeasonId", seasonId);
        using var json = await SendAsync(HttpMethod.Get, $"Shows/{Segment(seriesId)}/Episodes?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>按季内真实集号查找服务器列表位置；只读取轻量索引，不假设集号连续或从 1 开始。</summary>
    /// <param name="userId">固定用户身份。</param>
    /// <param name="seriesId">所属系列 ID。</param>
    /// <param name="seasonId">固定季 ID，避免跨季重号。</param>
    /// <param name="number">非负集号。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>零起点列表位置及真实条目 ID；不存在为 null，重号或重复分页显式失败。</returns>
    public async Task<(int Offset, string ItemId)?> FindEpisodePositionAsync(string userId, string seriesId, string seasonId, int number, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        (int Offset, string ItemId)? result = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        while (true)
        {
            var query = new Dictionary<string, string> { ["UserId"] = userId, ["SeasonId"] = seasonId,
                ["StartIndex"] = start.ToString(CultureInfo.InvariantCulture), ["Limit"] = "500",
                ["EnableImages"] = "false", ["EnableUserData"] = "false", ["Fields"] = "IndexNumber" };
            using var json = await SendAsync(HttpMethod.Get, $"Shows/{Segment(seriesId)}/Episodes?{Query(query)}", null, cancellationToken);
            var page = ReadPage(json.RootElement);
            for (var index = 0; index < page.Items.Count; index++)
            {
                var item = page.Items[index];
                if (!seen.Add(item.Id)) throw new InvalidDataException("剧集索引发生重复，请刷新后重试。");
                if (item.Metadata.IndexNumber != number) continue;
                if (result is not null) throw new InvalidDataException("本季存在相同集号，请使用标题搜索区分。");
                result = (checked(start + index), item.Id);
            }
            start = checked(start + page.Items.Count);
            if (page.Items.Count == 0 || (page.TotalCount is { } total ? start >= total : page.Items.Count < 500)) return result;
        }
    }

    /// <summary>读取当前账号可访问的类似作品；不包含当前条目。</summary>
    /// <param name="userId">固定用户 ID。</param>
    /// <param name="itemId">当前作品 ID。</param>
    /// <param name="cancellationToken">页面取消信号。</param>
    /// <returns>最多 12 个相似作品，失败不能当作无推荐。</returns>
    public async Task<MediaPage> GetSimilarAsync(string userId, string itemId, CancellationToken cancellationToken)
    {
        var query = Query(new() { ["UserId"] = userId, ["Limit"] = "12", ["Fields"] = MetadataFields });
        using var json = await SendAsync(HttpMethod.Get, $"Items/{Segment(itemId)}/Similar?{query}", null, cancellationToken);
        var page = ReadPage(json.RootElement);
        return page with { Items = page.Items.Where(item => item.Id != itemId).ToArray() };
    }

    /// <summary>只添加有效可选值；编码统一由 Query 完成，防止值注入参数名。</summary>
    /// <param name="query">本次请求字典。</param>
    /// <param name="key">本类固定参数名。</param>
    /// <param name="value">服务端或用户选择，null/空白表示不筛选。</param>
    private static void AddQuery(Dictionary<string, string> query, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) query[key] = value;
    }
}
