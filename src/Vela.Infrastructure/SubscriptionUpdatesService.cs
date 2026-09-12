using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>按订阅的精确目录身份读取非私密片库进度；不写已看状态，不将自定义剧集组当作标准季序。</summary>
public sealed class SubscriptionUpdatesService
{
    private readonly AccountStore _store;
    private readonly Func<ServerAccount, string?, MediaServerClient> _client;
    private readonly SemaphoreSlim _gate = new(3);
    public SubscriptionUpdatesService(AccountStore store, Func<ServerAccount, string?, MediaServerClient>? client = null)
    { _store = store; _client = client ?? ((account, token) => new(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, token)); }
    public async Task<SubscriptionUpdates> GetAsync(SubscriptionRecord record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (record.Catalog is not { } identity) return SubscriptionUpdateSummary.Create(record, [], [], ["缺少 TMDB 类型或编号，无法精确匹配片库。"], false);
        var matches = await new FederatedMediaService(_store, _client).MatchCatalogAsync(identity, token);
        var issues = matches.Sources.Where(source => source.Error is not null).Select(source => $"{source.Account.DisplayName}：{source.Error}").ToList();
        if (matches.Sources.Count == 0) issues.Add("没有可检查的非私密服务器。");
        var canReadEpisodes = record.MediaType == CatalogMediaType.Movie || record.Season is >= 0 && record.EpisodeGroup.Length == 0;
        if (!canReadEpisodes) issues.Add(record.EpisodeGroup.Length > 0 ? "自定义剧集组与片库季序无法直接对应，进度未知。" : "订阅缺少季号，进度未知。");
        var results = await Task.WhenAll(matches.Sources.SelectMany(source => source.Page?.Items.Select(item => ReadResourceAsync(record, source.Account, item, canReadEpisodes, token)) ?? []));
        token.ThrowIfCancellationRequested();
        issues.AddRange(results.SelectMany(result => result.Issues));
        var currentAccounts = (await _store.ListAsync()).ToDictionary(account => account.Id);
        bool StillVisible(SubscriptionResource resource) => currentAccounts.TryGetValue(resource.Account.Id, out var current) && SameAccount(resource.Account, current);
        if (results.SelectMany(result => result.Resources).Any(resource => !StillVisible(resource))) issues.Add("部分账号已移除、设为私密或身份变化，相关结果已丢弃，请刷新。");
        token.ThrowIfCancellationRequested();
        return SubscriptionUpdateSummary.Create(record, results.SelectMany(result => result.Resources).Where(StillVisible).ToArray(), results.SelectMany(result => result.Episodes).Where(StillVisible).ToArray(),
            issues, issues.Count == 0 && canReadEpisodes);
    }
    private async Task<(SubscriptionResource[] Resources, SubscriptionResource[] Episodes, string[] Issues)> ReadResourceAsync(SubscriptionRecord record,
        ServerAccount account, MediaItem match, bool canReadEpisodes, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        SubscriptionResource[] resources = [];
        try
        {
            if (!SameAccount(account, await _store.GetAsync(account.Id))) throw new InvalidDataException("账号身份或隐私设置已经变化。");
            var access = await _store.ReadTokenAsync(account.Id);
            using var client = await new AccountRouteService(_store, _client).OpenVerifiedAsync(account, access, token);
            var detail = await client.GetItemAsync(account.UserId, match.Id, token);
            if (!record.Catalog!.Matches(detail)) throw new InvalidDataException("作品身份已经变化。");
            resources = [new(account, detail)];
            if (record.MediaType == CatalogMediaType.Movie || !canReadEpisodes) return (resources, [], []);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var episodes = await client.GetSubscriptionEpisodesAsync(account.UserId, detail.Id, record.Season!.Value, timeout.Token);
            return (resources, episodes.Select(item => new SubscriptionResource(account, item)).ToArray(), []);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            return (resources, [], [$"{account.DisplayName}：" + (error switch
            {
                HttpRequestException { StatusCode: { } code } => $"片库读取失败（HTTP {(int)code}）",
                HttpRequestException => "片库连接失败", OperationCanceledException => "片库读取超时", _ => "片库身份、分页或凭据无效"
            })]);
        }
        finally { _gate.Release(); }
    }
    private static bool SameAccount(ServerAccount expected, ServerAccount current) => !current.IsPrivate && expected.Id == current.Id
        && expected.ServerId == current.ServerId && expected.UserId == current.UserId && expected.Kind == current.Kind;
}
