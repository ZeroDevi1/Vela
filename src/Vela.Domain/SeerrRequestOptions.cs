namespace Vela.Domain;

public sealed record SeerrRequestProfile(int Id, string Name);
public sealed record SeerrRequestDestination(int Id, string Name, bool IsDefault, int? DefaultProfileId,
    string? DefaultRootFolder, int? DefaultLanguageProfileId, IReadOnlyList<SeerrRequestProfile> Profiles,
    IReadOnlyList<string> RootFolders);
public sealed record SeerrRequestSeason(int Number, int? Episodes, bool NormalBlocked, bool FourKBlocked);
public sealed record SeerrRequestOptions(CatalogMediaType MediaType, int TmdbId, bool CanNormal, bool Can4K,
    bool NormalBlocked, bool FourKBlocked, SeerrQuota Quota, IReadOnlyList<SeerrRequestSeason> Seasons,
    IReadOnlyList<SeerrRequestDestination> Destinations, IReadOnlyList<string> Warnings);
/// <summary>用户明确选择的请求参数；普通电影不携带季号，4K 不携带高级目标参数。</summary>
public sealed record SeerrRequestSelection(bool Is4K, IReadOnlyList<int> Seasons, int? ServerId = null,
    int? ProfileId = null, string? RootFolder = null, int? LanguageProfileId = null);
/// <summary>通过请求 ID 回读验证的服务端记录，不代表已经批准或完成下载。</summary>
public sealed record SeerrRequestReceipt(long RequestId, int Status);
