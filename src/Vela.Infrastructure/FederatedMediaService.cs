using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>按独立账号并行读取媒体；排除私密源，保留部分失败且不改变当前浏览会话。</summary>
public sealed class FederatedMediaService
{
    /// <summary>读取账号和 DPAPI 令牌的唯一事实源。</summary>
    private readonly AccountStore _store;
    /// <summary>为每个账号创建独占客户端；构造器注入仅用于明确的传输契约测试。</summary>
    private readonly Func<ServerAccount, string?, MediaServerClient> _createClient;

    /// <summary>绑定本地账号存储；不读取凭据或连接服务器。</summary>
    /// <param name="store">已初始化的账号存储。</param>
    /// <param name="createClient">可选客户端工厂，必须绑定传入账号与令牌；null 令牌表示匿名实例校验，返回客户端由查询释放。</param>
    public FederatedMediaService(AccountStore store, Func<ServerAccount, string?, MediaServerClient>? createClient = null)
    {
        _store = store;
        _createClient = createClient ?? ((account, token) => new(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, token));
    }

    /// <summary>跨选定的非私密账号搜索或浏览；最多三个服务器同时请求，所有结果保留来源。</summary>
    /// <param name="query">每个源内独立执行的分页和筛选；不接受跨服务器的 ParentId 或 PersonId。</param>
    /// <param name="selectedAccountIds">显式选择的本地账号 ID；null 表示所有非私密账号，空集合表示不查询。</param>
    /// <param name="cancellationToken">取消整次聚合，不能将取消伪装为单源失败。</param>
    /// <returns>各源结果和明确失败；没有可选账号时为空。</returns>
    public async Task<FederatedMediaPage> QueryAsync(MediaQuery query, IReadOnlySet<Guid>? selectedAccountIds, CancellationToken cancellationToken)
    {
        if (query.ParentId is not null || query.PersonId is not null)
            throw new ArgumentException("聚合查询不能复用单服父项或人物 ID。", nameof(query));
        return await ReadAccountsAsync((client, account, token) => client.GetItemsAsync(account.UserId, query with { Recursive = true }, token), selectedAccountIds, cancellationToken);
    }

    /// <summary>查询非私密片库的精确目录匹配；身份校验后每源标识读取最多 60 秒，失败按源保留。不会切换当前浏览身份。</summary>
    public Task<FederatedMediaPage> MatchCatalogAsync(CatalogIdentity identity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return ReadAccountsAsync(async (client, account, token) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            return await client.MatchCatalogAsync(account.UserId, identity, timeout.Token);
        }, null, cancellationToken);
    }

    /// <summary>发现首页的跨服视频分区；每个非私密账号最多 30 项，返回来源与部分失败，不改变活动账号。</summary>
    /// <param name="resume">true 使用服务端继续观看，false 按真实 DateCreated 读取电影/单集最近入库。</param>
    /// <param name="cancellationToken">取消整轮读取；取消不转换为成功空列表。</param>
    public Task<FederatedMediaPage> GetHomeAsync(bool resume, CancellationToken cancellationToken) => ReadAccountsAsync(
        (client, account, token) => resume ? client.GetResumeItemsAsync(account.UserId, 0, 30, token)
            : client.GetItemsAsync(account.UserId, new MediaQuery { Recursive = true, Types = ["Movie", "Episode"], Limit = 30, Sort = MediaSort.DateCreated, Descending = true }, token),
        null, cancellationToken);

    private async Task<FederatedMediaPage> ReadAccountsAsync(Func<MediaServerClient, ServerAccount, CancellationToken, Task<MediaPage>> read,
        IReadOnlySet<Guid>? selectedAccountIds, CancellationToken cancellationToken)
    {
        var accounts = (await _store.ListAsync())
            .Where(account => !account.IsPrivate && (selectedAccountIds is null || selectedAccountIds.Contains(account.Id)))
            .DistinctBy(account => account.Id).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        using var gate = new SemaphoreSlim(3);
        // 在读凭据之前过滤私密账号；每个任务只捕获自己的账号，不读全局活动身份。
        var pages = await Task.WhenAll(accounts.Select(account => QueryAccountAsync(account, read, gate, cancellationToken)));
        return new(pages);
    }

    /// <summary>验证一个固定账号后执行查询；失败仅影响该源，取消传播到整次聚合。</summary>
    /// <param name="account">已通过隐私与选择过滤的账号。</param>
    /// <param name="read">只使用传入固定账号客户端的读取操作。</param>
    /// <param name="gate">本轮三个并发槽位。</param>
    /// <param name="cancellationToken">整轮取消信号。</param>
    /// <returns>带来源的成功分页或脱敏失败。</returns>
    private async Task<FederatedSourcePage> QueryAccountAsync(ServerAccount account, Func<MediaServerClient, ServerAccount, CancellationToken, Task<MediaPage>> read, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var accessToken = await _store.ReadTokenAsync(account.Id);
            cancellationToken.ThrowIfCancellationRequested();
            using var client = await new AccountRouteService(_store, _createClient).OpenVerifiedAsync(account, accessToken, cancellationToken);
            var page = await read(client, account, cancellationToken);
            return new(account, page, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            // 每个失败源都留在结果中，禁止输出底层异常里的 URL、凭据或响应正文。
            return new(account, null, error switch
            {
                HttpRequestException request when request.StatusCode is { } code => $"请求失败（HTTP {(int)code}）",
                HttpRequestException => "服务器连接失败",
                OperationCanceledException => "服务器请求超时",
                System.Security.Cryptography.CryptographicException => "本地凭据无法解密，请重新登录",
                FileNotFoundException => "本地凭据缺失，请重新登录",
                InvalidDataException => "服务器身份或数据不匹配",
                _ => $"读取失败（{error.GetType().Name}）"
            }) { Failure = error is InvalidDataException ? new(SearchFailureKind.IdentityMismatch) : SearchFailureClassifier.Classify(error) };
        }
        finally { gate.Release(); }
    }
}
