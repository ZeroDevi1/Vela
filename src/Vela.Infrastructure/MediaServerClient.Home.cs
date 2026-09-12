namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取指定媒体库最近添加的分组条目；系列和音乐专辑的聚合由服务器 Latest API 决定。</summary>
    /// <param name="userId">当前账号的非空用户 ID。</param>
    /// <param name="libraryId">非空媒体库 ID，作为 ParentId 限定范围，支持视频、音乐和图书等库。</param>
    /// <param name="cancellationToken">页面离开或取消请求的信号。</param>
    /// <returns>按服务端顺序返回最多 16 项；Latest 不返回总数，因此 TotalCount 为 null。空集合表示该库暂无最新内容。</returns>
    /// <remarks>沿用服务器隐藏已看内容的用户偏好。认证、网络、取消和无效响应均向调用方传播，不退回平铺查询或演示内容。</remarks>
    public async Task<Vela.Domain.MediaPage> GetLatestItemsAsync(string userId, string libraryId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        var query = new Dictionary<string, string>
        {
            ["ParentId"] = libraryId, ["Limit"] = "16", ["GroupItems"] = "true",
            ["Fields"] = MetadataFields + ",ParentId", ["EnableUserData"] = "true", ["EnableImages"] = "true"
        };
        // Jellyfin 使用当前用户查询路由；Emby 保留用户路径。不要施加视频过滤，避免丢掉非视频媒体库。
        var endpoint = Kind == Vela.Domain.ServerKind.Emby ? $"Users/{Segment(userId)}/Items/Latest" : "Items/Latest";
        if (Kind == Vela.Domain.ServerKind.Jellyfin) query["UserId"] = userId;
        using var json = await SendAsync(HttpMethod.Get, $"{endpoint}?{Query(query)}", null, cancellationToken);
        // Latest 是数组而非 Items 分页对象；枚举类型不符时直接抛错。
        return new Vela.Domain.MediaPage(json.RootElement.EnumerateArray().Take(16).Select(ReadItem).ToArray(), null);
    }

    /// <summary>读取单服首页的有限视频分区；失败抛出异常，不用演示内容替代。</summary>
    /// <param name="userId">当前账号的用户 ID。</param>
    /// <param name="resume">true 为继续观看，false 为最近添加。</param>
    /// <param name="cancellationToken">页面离开或取消请求的信号。</param>
    /// <returns>最多 12 个视频条目及可用总数，空结果表示该分区暂无内容。</returns>
    public async Task<Vela.Domain.MediaPage> GetHomeShelfAsync(string userId, bool resume, CancellationToken cancellationToken)
    {
        if (resume) return await GetResumeItemsAsync(userId, 0, 12, cancellationToken);
        // 最近添加使用服务端创建时间排序。
        var query = new Dictionary<string, string>
        {
            ["Limit"] = "12", ["Recursive"] = "true", ["EnableUserData"] = "true",
            ["Fields"] = MetadataFields, ["MediaTypes"] = "Video",
            ["SortBy"] = "DateCreated", ["SortOrder"] = "Descending", ["IncludeItemTypes"] = "Movie,Episode"
        };
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Items?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>按服务器顺序分页读取当前用户的未看完视频；失败和取消向调用方传播。</summary>
    /// <param name="userId">固定账号的非空用户 ID。</param>
    /// <param name="start">零起始偏移，不能为负。</param>
    /// <param name="limit">每页 1 至 100 项。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>实际条目及服务端提供的总数；缺失总数保持 null。</returns>
    public async Task<Vela.Domain.MediaPage> GetResumeItemsAsync(string userId, int start, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var query = new Dictionary<string, string>
        {
            ["StartIndex"] = start.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Limit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MediaTypes"] = "Video", ["Fields"] = MetadataFields,
            ["EnableUserData"] = "true", ["EnableTotalRecordCount"] = "true"
        };
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Items/Resume?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }

    /// <summary>读取服务器根据用户计算的推荐，沿用 JellyCine 对 Jellyfin/Emby 的明确路由区别。</summary>
    /// <param name="userId">固定账号用户 ID。</param>
    /// <param name="cancellationToken">首页请求取消信号。</param>
    /// <returns>最多 15 个推荐条目；不支持或请求失败必须向 UI 显示错误。</returns>
    public async Task<Vela.Domain.MediaPage> GetRecommendationsAsync(string userId, CancellationToken cancellationToken)
    {
        var query = new Dictionary<string, string> { ["Limit"] = "15", ["Fields"] = MetadataFields };
        var endpoint = Kind == Vela.Domain.ServerKind.Emby ? $"Users/{Segment(userId)}/Suggestions" : "Items/Suggestions";
        if (Kind == Vela.Domain.ServerKind.Emby) query["IncludeItemTypes"] = "Movie,Series";
        else { query["UserId"] = userId; query["Type"] = "Movie,Series"; }
        using var json = await SendAsync(HttpMethod.Get, $"{endpoint}?{Query(query)}", null, cancellationToken);
        return ReadPage(json.RootElement);
    }
}
