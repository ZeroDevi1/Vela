namespace Vela.Domain;

/// <summary>服务端用户额度；limit 为 0 表示不限，null 表示未知。剧集按季计数，电影按部计数。</summary>
public sealed record SeerrQuota(int? Limit, int? Days, int? Remaining, int? Used, bool? Restricted)
{
    public string Describe(string unit) => Limit == 0 ? "不限额" :
        $"额度：{(Limit is { } limit ? $"{limit} {unit}" : "未知")} · 剩余：{(Remaining is { } remaining ? $"{remaining} {unit}" : "未知")} · " +
        (Days is > 0 ? $"统计最近 {Days} 天" : Days == 0 ? "累计统计" : "周期未知");
}
public sealed record SeerrUserQuotas(SeerrQuota Movie, SeerrQuota Tv);

/// <summary>一个服务端请求记录；缺目录身份仍可显示请求状态，但不能打开目录详情。</summary>
public sealed record SeerrRequestRecord(long Id, int UserId, CatalogMediaType? MediaType, int? TmdbId, int? Status,
    int? MediaStatus, bool? Is4K, DateTimeOffset? CreatedAt, IReadOnlyList<int> Seasons, int? SeasonCount)
{
    public string RequestStatus => Status switch { 1 => "待批准", 2 => "已批准", 3 => "已拒绝", 4 => "失败", 5 => "已完成", _ => "请求状态未知" };
    public string Summary => $"请求 #{Id} · {RequestStatus} · {(Is4K == true ? "4K" : Is4K == false ? "普通版本" : "版本未知")}";
    public string SeasonLabel => MediaType != CatalogMediaType.Tv ? "" : Seasons.Count > 0
        ? "季：" + string.Join("、", Seasons.Select(n => n == 0 ? "特别篇" : n.ToString()))
        : SeasonCount is { } count ? $"{count} 季（季号未返回）" : "季信息未知";
}
public sealed record SeerrRequestPage(IReadOnlyList<SeerrRequestRecord> Items, int Start, int? Total, bool HasNext);
