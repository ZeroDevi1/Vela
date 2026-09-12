using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class SeerrClient
{
    /// <summary>读取权限、额度、两个版本的状态、可选季和普通版高级目标；附属服务失败会明确列入 Warnings。</summary>
    public async Task<SeerrRequestOptions> GetRequestOptionsAsync(CatalogMediaType type, int tmdbId, CancellationToken token)
    {
        var path = TitlePath(type, tmdbId);
        var user = await GetCurrentUserAsync(token);
        bool Has(long flag) => user.Permissions is { } rights && ((rights & 2) != 0 || (rights & flag) != 0);
        var normal = Has(32 | (type == CatalogMediaType.Movie ? 262144 : 524288));
        var fourK = Has(1024 | (type == CatalogMediaType.Movie ? 2048 : 4096));
        var advanced = Has(8192);
        var warnings = new List<string>();
        SeerrQuota quota = new(null, null, null, null, null);
        try { var quotas = await GetQuotasAsync(token); quota = type == CatalogMediaType.Movie ? quotas.Movie : quotas.Tv; }
        catch (Exception error) when (OptionalRequestFailure(error, token)) { warnings.Add("额度未能读取，提交仍由服务端校验额度。"); }
        using var title = await ReadAsync(path, token);
        var root = title.RootElement;
        if (Number(root, "id") != tmdbId) throw new InvalidDataException("Seerr 作品身份不匹配。");
        if (Text(root, "mediaType") is { Length: > 0 } returnedType && returnedType != (type == CatalogMediaType.Movie ? "movie" : "tv"))
            throw new InvalidDataException("Seerr 作品类型不匹配。");
        var media = OptionalObject(root, "mediaInfo");
        var requests = media is { } m ? Array(m, "requests") : [];
        bool Blocked(bool is4K)
        {
            if (media is not { } info) return false;
            if (Number(info, "status") == 6) return true;
            return Number(info, is4K ? "status4k" : "status") is 2 or 3 or 5 or 6 ||
                requests.Any(r => (Boolean(r, "is4k") == true) == is4K && Number(r, "status") is 1 or 2);
        }
        var seasons = new List<SeerrRequestSeason>();
        if (type == CatalogMediaType.Tv)
            foreach (var season in Array(root, "seasons"))
            {
                if (Number(season, "seasonNumber") is not (> 0 and var number)) continue;
                var state = media is { } info ? Array(info, "seasons").FirstOrDefault(s => Number(s, "seasonNumber") == number) : default;
                bool SeasonBlocked(bool is4K) => state.ValueKind == JsonValueKind.Object && Number(state, is4K ? "status4k" : "status") is >= 2 and <= 6 ||
                    requests.Any(r => (Boolean(r, "is4k") == true) == is4K && Number(r, "status") is 1 or 2 && Array(r, "seasons").Any(s => Number(s, "seasonNumber") == number));
                seasons.Add(new(number, Number(season, "episodeCount"), SeasonBlocked(false), SeasonBlocked(true)));
            }
        var destinations = new List<SeerrRequestDestination>(); var has4KServer = false;
        if (fourK || advanced)
        {
            try
            {
                var servicePath = type == CatalogMediaType.Movie ? "service/radarr" : "service/sonarr";
                using var services = await ReadAsync(servicePath, token);
                if (services.RootElement.ValueKind != JsonValueKind.Array || services.RootElement.GetArrayLength() > 100) throw new InvalidDataException("Seerr 服务列表无效。");
                foreach (var server in services.RootElement.EnumerateArray())
                {
                    var id = Number(server, "id") ?? throw new InvalidDataException("Seerr 服务标识无效。");
                    if (Boolean(server, "is4k") == true) { has4KServer = true; continue; }
                    if (!advanced) continue;
                    try
                    {
                        using var details = await ReadAsync($"{servicePath}/{id}", token);
                        var data = details.RootElement;
                        var configured = OptionalObject(data, "server") ?? throw new InvalidDataException("Seerr 目标配置无效。");
                        if (Number(configured, "id") != id || Boolean(configured, "is4k") == true) throw new InvalidDataException("Seerr 目标配置身份不匹配。");
                        var profiles = Array(data, "profiles").Select(p => new SeerrRequestProfile(Number(p, "id") ?? throw new InvalidDataException("质量配置标识无效。"), Text(p, "name"))).ToArray();
                        var folders = Array(data, "rootFolders").Select(p => Text(p, "path")).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToArray();
                        if (profiles.Any(p => p.Name.Length == 0) || profiles.Select(p => p.Id).Distinct().Count() != profiles.Length) throw new InvalidDataException("质量配置无效。");
                        destinations.Add(new(id, Text(configured, "name"), Boolean(configured, "isDefault") == true,
                            Number(configured, "activeProfileId"), Text(configured, "activeDirectory"), Number(configured, "activeLanguageProfileId"), profiles, folders));
                    }
                    catch (Exception error) when (OptionalRequestFailure(error, token)) { warnings.Add($"目标 #{id} 的高级配置未能读取；仍可使用服务端默认目标。"); }
                }
            }
            catch (Exception error) when (OptionalRequestFailure(error, token)) { warnings.Add("目标服务列表未能完整读取，4K 或高级目标可能不可选。"); }
        }
        if (user.Permissions is null) warnings.Add("权限信息缺失，暂不能提交请求。");
        return new(type, tmdbId, normal, fourK && has4KServer,
            type == CatalogMediaType.Movie ? Blocked(false) : media is { } blocked && Number(blocked, "status") == 6,
            type == CatalogMediaType.Movie ? Blocked(true) : media is { } blocked4K && Number(blocked4K, "status") == 6,
            quota, seasons.DistinctBy(s => s.Number).OrderBy(s => s.Number).ToArray(), destinations.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name).ToArray(), warnings);
    }
    private static bool OptionalRequestFailure(Exception error, CancellationToken token) =>
        !token.IsCancellationRequested && error is not SeerrSessionIdentityException &&
        error is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } &&
        error is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException;
}
