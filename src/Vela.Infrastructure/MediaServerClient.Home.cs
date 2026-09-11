namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取单服首页的有限视频分区；失败抛出异常，不用演示内容替代。</summary>
    /// <param name="userId">当前账号的用户 ID。</param>
    /// <param name="resume">true 为继续观看，false 为最近添加。</param>
    /// <param name="cancellationToken">页面离开或取消请求的信号。</param>
    /// <returns>最多 12 个视频条目及可用总数，空结果表示该分区暂无内容。</returns>
    public async Task<Vela.Domain.MediaPage> GetHomeShelfAsync(string userId, bool resume, CancellationToken cancellationToken)
    {
        // 续播由服务端按用户筛选，不能从最新一页猜测；最近添加使用服务端创建时间排序。
        var query = new Dictionary<string, string>
        {
            ["Limit"] = "12", ["Recursive"] = "true", ["EnableUserData"] = "true",
            ["Fields"] = MetadataFields, ["MediaTypes"] = "Video"
        };
        if (!resume)
        {
            query["SortBy"] = "DateCreated";
            query["SortOrder"] = "Descending";
            query["IncludeItemTypes"] = "Movie,Episode";
        }
        var endpoint = resume ? "Items/Resume" : "Items";
        using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/{endpoint}?{Query(query)}", null, cancellationToken);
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
