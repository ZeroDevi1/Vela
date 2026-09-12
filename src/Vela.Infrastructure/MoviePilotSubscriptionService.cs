using Vela.Domain;

namespace Vela.Infrastructure;

public sealed record SubscriptionMutationResult(IReadOnlyList<SubscriptionRecord> Records, bool Changed);
/// <summary>写请求已开始但未能通过回读确认；不得展示成功或自动重试，用户需刷新核实。</summary>
public sealed class SubscriptionMutationUnconfirmedException() : Exception("订阅操作未能通过回读确认，服务器可能已经处理。请刷新订阅列表核实后再操作。");

/// <summary>跨窗口串行提交 MoviePilot 订阅操作；写前回读、固定连接与行身份，写后回读，绝不自动重试。</summary>
public sealed class MoviePilotSubscriptionService(MoviePilotConnectionStore store, Func<MoviePilotConnection, MoviePilotClient>? createClient = null)
{
    private static readonly SemaphoreSlim Gate = new(1);
    private readonly Func<MoviePilotConnection, MoviePilotClient> _createClient = createClient ?? (connection => new(connection));
    public async Task<SubscriptionMutationResult> AddAsync(MoviePilotConnection expected, CatalogTitle title, int? season, CancellationToken token)
    {
        _ = new CatalogIdentity(title.MediaType, title.TmdbId);
        if (title.MediaType == CatalogMediaType.Tv && season is not > 0 || title.MediaType == CatalogMediaType.Movie && season is not null)
            throw new ArgumentException("剧集需明确选择正整数季号，电影不接受季号。");
        ArgumentException.ThrowIfNullOrWhiteSpace(title.Name);
        await Gate.WaitAsync(token);
        try
        {
            var connection = await ReadConnectionAsync(expected, false, token);
            using var client = _createClient(connection);
            var before = await client.GetSubscriptionsAsync(token);
            bool Matches(SubscriptionRecord row) => row.MediaType == title.MediaType && row.TmdbId == title.TmdbId
                && (title.MediaType == CatalogMediaType.Movie || row.Season == season);
            if (before.Any(Matches)) return new(before, false);
            await ReadConnectionAsync(expected, false, token);
            token.ThrowIfCancellationRequested();
            try
            {
                await client.AddSubscriptionAsync(title, season, token);
                var after = await client.GetSubscriptionsAsync(token);
                if (!after.Any(Matches)) throw new InvalidDataException("新增订阅未出现在回读结果中。");
                return new(after, true);
            }
            catch (Exception) { throw new SubscriptionMutationUnconfirmedException(); }
        }
        finally { Gate.Release(); }
    }
    public async Task<SubscriptionMutationResult> RemoveAsync(MoviePilotConnection expected, SubscriptionRecord selected, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(selected.Id);
        await Gate.WaitAsync(token);
        try
        {
            var connection = await ReadConnectionAsync(expected, true, token);
            using var client = _createClient(connection);
            var before = await client.GetSubscriptionsAsync(token);
            var actual = before.SingleOrDefault(row => row.Id == selected.Id);
            if (actual is null) return new(before, false);
            if (actual.Type != selected.Type || actual.Season != selected.Season || actual.TmdbId != selected.TmdbId || actual.DoubanId != selected.DoubanId
                || actual.BangumiId != selected.BangumiId || actual.EpisodeGroup != selected.EpisodeGroup || actual.Name != selected.Name || actual.Year != selected.Year)
                throw new InvalidDataException("订阅记录已经变化，请刷新后重新选择。");
            await ReadConnectionAsync(expected, true, token);
            token.ThrowIfCancellationRequested();
            try
            {
                await client.RemoveSubscriptionAsync(actual.Id, token);
                var after = await client.GetSubscriptionsAsync(token);
                if (after.Any(row => row.Id == actual.Id)) throw new InvalidDataException("移除的订阅仍出现在回读结果中。");
                return new(after, true);
            }
            catch (Exception) { throw new SubscriptionMutationUnconfirmedException(); }
        }
        finally { Gate.Release(); }
    }
    private async Task<MoviePilotConnection> ReadConnectionAsync(MoviePilotConnection expected, bool removing, CancellationToken token)
    {
        var current = await store.LoadAsync(token) ?? throw new InvalidOperationException("MoviePilot 尚未连接。");
        if (!current.Enabled || current.ApiUri != expected.ApiUri || current.UserName != expected.UserName || current.Token != expected.Token)
            throw new InvalidOperationException("MoviePilot 连接已变化，请重新打开操作。");
        if (removing && !current.SyncRemoval) throw new InvalidOperationException("已关闭 MoviePilot 订阅移除，请先在连接设置中启用。");
        return current;
    }
}
