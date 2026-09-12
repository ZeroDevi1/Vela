using System.Globalization;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class MediaServerClient
{
    /// <summary>读取一个作品在当前用户片库中的全部精确匹配，保留不同条目版本；不使用标题近似匹配。</summary>
    /// <remarks>Emby 使用 AnyProviderIdEquals；Jellyfin 无该查询参数，按类型分页读取轻量标识。
    /// 最多读取十万条；重复页、总数变化、提前空页或超限均失败，不把不完整扫描报告为未入库。取消直接传播。</remarks>
    public async Task<MediaPage> MatchCatalogAsync(string userId, CatalogIdentity identity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var matches = new List<MediaItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int start = 0;
        int? expectedTotal = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (start >= 100_000) throw new InvalidDataException("片库标识查询超过支持范围。");
            var query = new Dictionary<string, string>
            {
                ["StartIndex"] = start.ToString(CultureInfo.InvariantCulture), ["Limit"] = "500", ["Recursive"] = "true",
                ["IncludeItemTypes"] = identity.ItemType, ["Fields"] = "ProviderIds", ["EnableImages"] = "false",
                ["EnableUserData"] = "false", ["EnableTotalRecordCount"] = "true", ["SortBy"] = "SortName", ["SortOrder"] = "Ascending"
            };
            if (Kind == ServerKind.Emby) query["AnyProviderIdEquals"] = identity.ProviderQuery;
            using var json = await SendAsync(HttpMethod.Get, $"Users/{Segment(userId)}/Items?{Query(query)}", null, cancellationToken);
            var page = ReadPage(json.RootElement);
            if (page.Items.Count > 500) throw new InvalidDataException("片库未遵循查询页长。");
            if (page.TotalCount is { } total)
            {
                if (total < 0 || (expectedTotal is { } previous && total != previous)) throw new InvalidDataException("片库在查询期间发生变化，请重试。");
                expectedTotal = total;
            }
            foreach (var item in page.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || !seen.Add(item.Id)) throw new InvalidDataException("片库标识分页重复或缺失身份。");
                if (identity.Matches(item)) matches.Add(item);
            }
            start = checked(start + page.Items.Count);
            if (expectedTotal is { } count)
            {
                if (start > count || (page.Items.Count == 0 && start < count)) throw new InvalidDataException("片库标识分页不完整。");
                if (start == count) break;
            }
            else if (page.Items.Count == 0) break;
        }
        return new(matches, matches.Count);
    }
}
