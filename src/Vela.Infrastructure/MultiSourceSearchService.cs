using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>并行搜索独立来源，单源错误隔离，整轮取消传播；不合并同名作品，也不切换活动媒体账号。</summary>
public sealed class MultiSourceSearchService
{
    private readonly FederatedMediaService _library;
    private readonly TmdbCredentialStore _tmdbStore;
    private readonly MoviePilotConnectionStore _moviePilotStore;
    private readonly Func<TmdbCredential, TmdbCatalogClient> _tmdbClient;
    private readonly Func<MoviePilotConnection, MoviePilotClient> _moviePilotClient;
    public MultiSourceSearchService(FederatedMediaService library, TmdbCredentialStore tmdbStore, MoviePilotConnectionStore moviePilotStore,
        Func<TmdbCredential, TmdbCatalogClient>? tmdbClient = null, Func<MoviePilotConnection, MoviePilotClient>? moviePilotClient = null)
    {
        _library = library; _tmdbStore = tmdbStore; _moviePilotStore = moviePilotStore;
        _tmdbClient = tmdbClient ?? (credential => new(credential)); _moviePilotClient = moviePilotClient ?? (connection => new(connection));
    }
    /// <summary>服务器使用 query 偏移/页长，目录按同一页序号分别读取其原生页长。仅媒体类型作用于目录，其他筛选仅作用于服务器。</summary>
    /// <remarks>空账号集合且两个目录源均关闭时不发出网络请求；私密账号由片库服务在凭据读取前排除。
    /// 外部源最大 500 页，超过时返回该源的明确提示，不阻止片库继续翻页。</remarks>
    public async Task<MultiSourceSearchPage> SearchAsync(MediaQuery query, IReadOnlySet<Guid>? accounts, bool tmdb, bool douban, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Search);
        if (query.Search.Length > 200 || query.Start < 0 || query.Limit is < 1 or > 200 || query.Start % query.Limit != 0 || query.ParentId is not null || query.PersonId is not null)
            throw new ArgumentException("聚合搜索条件无效。");
        token.ThrowIfCancellationRequested();
        var page = query.Start / query.Limit + 1;
        var library = ReadLibraryAsync(query, accounts, token);
        var catalog = tmdb ? ReadExternalAsync("TMDB", query, page, token) : Task.FromResult<ExternalSearchPage?>(null);
        var external = douban ? ReadExternalAsync("豆瓣", query, page, token) : Task.FromResult<ExternalSearchPage?>(null);
        await Task.WhenAll(library, catalog, external);
        token.ThrowIfCancellationRequested();
        var libraryResult = await library;
        return new(libraryResult.Page, await catalog, await external, libraryResult.Error)
            { LibraryFailure = libraryResult.Error is null ? null : new(SearchFailureKind.AccountList) };
    }
    private async Task<(FederatedMediaPage Page, string? Error)> ReadLibraryAsync(MediaQuery query, IReadOnlySet<Guid>? accounts, CancellationToken token)
    {
        if (accounts is { Count: 0 }) return (new([]), null);
        try { return (await _library.QueryAsync(query, accounts, token), null); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return (new([]), "已保存服务器列表无法读取，请检查本机账号数据后重试。"); }
    }
    private async Task<ExternalSearchPage?> ReadExternalAsync(string source, MediaQuery query, int page, CancellationToken token)
    {
        try
        {
            if (page > 500) return new(source, [], [], 0, false, "该目录来源最多支持 500 页，请缩小关键词范围。") { Failure = new(SearchFailureKind.PageLimit) };
            if (source == "TMDB")
            {
                var credential = await _tmdbStore.LoadAsync(token);
                if (credential is null) return new(source, [], [], 0, false, "尚未配置 TMDB，请在发现窗口配置。") { Failure = new(SearchFailureKind.TmdbMissing) };
                using var client = _tmdbClient(credential);
                var result = await client.SearchAsync(query.Search!, page, token);
                return new(source, result.Items.Where(title => MatchesType(query.Types, title.MediaType)).ToArray(), [], result.Items.Count,
                    page < result.TotalPages && result.Items.Count > 0, null);
            }
            var connection = await _moviePilotStore.LoadAsync(token);
            if (connection is not { Enabled: true }) return new(source, [], [], 0, false, "尚未连接或已停用 MoviePilot，请在“我的订阅”中登录启用。") { Failure = new(SearchFailureKind.MoviePilotDisabled) };
            using var moviePilot = _moviePilotClient(connection);
            var titles = await moviePilot.SearchDoubanAsync(query.Search!, page, token);
            var current = await _moviePilotStore.LoadAsync(token);
            if (current is not { Enabled: true } || current.ApiUri != connection.ApiUri || current.UserName != connection.UserName)
                return new(source, [], [], 0, false, "MoviePilot 连接已变化，请刷新搜索。") { Failure = new(SearchFailureKind.MoviePilotChanged) };
            return new(source, [], titles.Where(title => MatchesType(query.Types, title.MediaType)).ToArray(), titles.Count, titles.Count == 30 && page < 500, null, connection.ApiUri, connection.UserName);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            return new(source, [], [], 0, false, error switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "来源认证失效，请重新配置或登录。",
                HttpRequestException { StatusCode: { } code } => $"请求失败（HTTP {(int)code}）",
                HttpRequestException => "来源连接失败",
                OperationCanceledException => "来源请求超时",
                System.Security.Cryptography.CryptographicException => "本机凭据无法解密，请重新配置或登录。",
                _ => $"来源读取失败（{error.GetType().Name}）"
            }) { Failure = SearchFailureClassifier.Classify(error) };
        }
    }
    private static bool MatchesType(IReadOnlyList<string> types, CatalogMediaType? type) => types.Count == 0 || type switch
    { CatalogMediaType.Movie => types.Contains("Movie"), CatalogMediaType.Tv => types.Contains("Series"), _ => false };
}
