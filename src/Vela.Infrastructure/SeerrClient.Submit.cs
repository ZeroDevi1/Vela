using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>本机重新读取的状态已不允许原选择；未发送写请求，需重新选择。</summary>
public sealed class SeerrRequestValidationException(string message) : Exception(message);
/// <summary>写入可能已经生效，但未能通过请求 ID 回读确认；禁止自动重试。</summary>
public sealed class SeerrRequestUnconfirmedException(bool authenticationLost = false) : Exception("请求可能已提交，但尚未确认结果。请先刷新我的请求，避免重复提交。")
{
    public bool AuthenticationLost { get; } = authenticationLost;
}

public sealed partial class SeerrClient
{
    /// <summary>重新校验权限/额度/季与目标后仅 POST 一次，随后按返回请求 ID 回读身份、版本及季集合。</summary>
    /// <remarks>调用方须串行提交并事先展示下载副作用。取消或连接中断不保证未写入，不自动重试，也不设置 ignoreQuota/userId。</remarks>
    public async Task<SeerrRequestReceipt> SubmitRequestAsync(CatalogMediaType type, int tmdbId,
        SeerrRequestSelection selection, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(selection); ArgumentNullException.ThrowIfNull(selection.Seasons);
        selection = selection with { Seasons = selection.Seasons.ToArray() };
        var options = await GetRequestOptionsAsync(type, tmdbId, token);
        ValidateRequestSelection(options, selection);
        var body = new Dictionary<string, object> { ["mediaType"] = type == CatalogMediaType.Movie ? "movie" : "tv", ["mediaId"] = tmdbId, ["is4k"] = selection.Is4K };
        if (type == CatalogMediaType.Tv) body["seasons"] = selection.Seasons;
        if (selection.ServerId is { } server) body["serverId"] = server;
        if (selection.ProfileId is { } profile) body["profileId"] = profile;
        if (selection.RootFolder is { } folder) body["rootFolder"] = folder;
        if (selection.LanguageProfileId is { } language) body["languageProfileId"] = language;
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post, "request") { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", _connection!.Cookie);
        long requestId;
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Accepted)
                throw new SeerrRequestValidationException("服务器没有接受新的可请求季。请刷新作品和我的请求后重新选择。");
            EnsureSuccess(response);
            using var json = await ReadJsonAsync(response, timeout.Token);
            var root = json.RootElement;
            if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out requestId) || requestId <= 0)
                throw new SeerrRequestUnconfirmedException();
        }
        catch (HttpRequestException error) when (error.StatusCode is null || (int)error.StatusCode >= 500) { throw new SeerrRequestUnconfirmedException(); }
        catch (Exception error) when (error is OperationCanceledException or JsonException or InvalidOperationException or InvalidDataException) { throw new SeerrRequestUnconfirmedException(); }
        try
        {
            var user = await GetCurrentUserAsync(token);
            using var confirmed = await ReadAsync($"request/{requestId.ToString(CultureInfo.InvariantCulture)}", token);
            var root = confirmed.RootElement;
            var media = OptionalObject(root, "media") ?? throw new InvalidDataException();
            var owner = OptionalObject(root, "requestedBy") ?? throw new InvalidDataException();
            if (!root.TryGetProperty("id", out var id) || !id.TryGetInt64(out var returnedId) || returnedId != requestId ||
                Number(owner, "id") != user.Id || Number(media, "tmdbId") != tmdbId ||
                Text(root, "type") != (type == CatalogMediaType.Movie ? "movie" : "tv") ||
                Text(media, "mediaType") != (type == CatalogMediaType.Movie ? "movie" : "tv") || Boolean(root, "is4k") != selection.Is4K)
                throw new InvalidDataException();
            if (type == CatalogMediaType.Tv && !Array(root, "seasons").Select(s => Number(s, "seasonNumber")).ToHashSet().SetEquals(selection.Seasons.Select(s => (int?)s)))
                throw new InvalidDataException();
            if (selection.ServerId.HasValue && (Number(root, "serverId") != selection.ServerId || Number(root, "profileId") != selection.ProfileId ||
                Text(root, "rootFolder") != selection.RootFolder || Number(root, "languageProfileId") != selection.LanguageProfileId))
                throw new InvalidDataException();
            return new(requestId, Number(root, "status") ?? throw new InvalidDataException());
        }
        catch (SeerrSessionIdentityException) { throw new SeerrRequestUnconfirmedException(true); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        { throw new SeerrRequestUnconfirmedException(true); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or InvalidDataException)
        { throw new SeerrRequestUnconfirmedException(); }
    }
    /// <summary>校验用户明确选择与最新快照一致；失败给出本机可显示原因，不包含服务端原始响应。</summary>
    public static void ValidateRequestSelection(SeerrRequestOptions options, SeerrRequestSelection selection)
    {
        if (!(selection.Is4K ? options.Can4K : options.CanNormal)) throw new SeerrRequestValidationException("当前权限或目标服务不支持所选版本。");
        if (selection.Is4K ? options.FourKBlocked : options.NormalBlocked) throw new SeerrRequestValidationException("所选版本已可用、已请求或被屏蔽，请刷新状态。");
        if (options.Quota.Restricted == true || options.Quota.Limit is > 0 && options.Quota.Remaining == 0)
            throw new SeerrRequestValidationException("请求额度已用尽。");
        if (options.MediaType == CatalogMediaType.Movie && selection.Seasons.Count != 0) throw new SeerrRequestValidationException("电影请求不能携带季号。");
        if (options.MediaType == CatalogMediaType.Tv)
        {
            if (selection.Seasons.Count == 0 || selection.Seasons.Count != selection.Seasons.Distinct().Count() ||
                selection.Seasons.Any(number => !options.Seasons.Any(s => s.Number == number && !(selection.Is4K ? s.FourKBlocked : s.NormalBlocked))))
                throw new SeerrRequestValidationException("请选择仍可请求的季，已请求或不可用的季不能重复提交。");
            if (options.Quota.Limit is > 0 && options.Quota.Remaining is { } remaining && selection.Seasons.Count > remaining)
                throw new SeerrRequestValidationException("所选季数超过剩余额度。");
        }
        var advanced = selection.ServerId.HasValue || selection.ProfileId.HasValue || selection.RootFolder is not null || selection.LanguageProfileId.HasValue;
        if (!advanced) return;
        if (selection.Is4K) throw new SeerrRequestValidationException("4K 请求使用服务端默认目标，不能携带普通版高级配置。");
        var target = options.Destinations.SingleOrDefault(d => d.Id == selection.ServerId) ?? throw new SeerrRequestValidationException("所选高级目标已失效。");
        if (!target.Profiles.Any(p => p.Id == selection.ProfileId) || !target.RootFolders.Contains(selection.RootFolder, StringComparer.Ordinal) ||
            selection.LanguageProfileId != target.DefaultLanguageProfileId)
            throw new SeerrRequestValidationException("质量配置、目录或语言配置已改变，请重新选择。");
    }
}
