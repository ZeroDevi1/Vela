using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>一个搜索源（已登录的服务器）。</summary>
public sealed record FederatedSearchSource(string Id, string Name, MediaServerClient Client);

/// <summary>一个搜索源的结果；失败时 <see cref="Error"/> 为原因、<see cref="Items"/> 为空。</summary>
public sealed record FederatedSearchSection(string SourceId, string SourceName, IReadOnlyList<MediaItem> Items, string? Error = null);

/// <summary>多服务器聚合搜索：并发查询、限制同时在途的请求数，单个源失败只影响自己的分区。无状态，可并发使用。</summary>
public sealed class FederatedSearchService
{
    /// <summary>同时在途的服务器请求上限；保存的服务器较多时避免瞬间占满连接与图片队列。</summary>
    public const int MaxConcurrentSources = 4;

    /// <summary>返回顺序与 <paramref name="sources"/> 一致，便于界面稳定展示。关键词为空或没有源时返回空列表。</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消；未完成的请求随之取消。</exception>
    public async Task<IReadOnlyList<FederatedSearchSection>> SearchAsync(
        string term, IReadOnlyList<FederatedSearchSource> sources, int limitPerSource = 40, CancellationToken cancellationToken = default)
    {
        var query = term.Trim();
        if (query.Length == 0 || sources.Count == 0) return [];
        using var gate = new SemaphoreSlim(MaxConcurrentSources);

        async Task<FederatedSearchSection> SearchSourceAsync(FederatedSearchSource source)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var items = await source.Client.SearchAsync(query, limitPerSource, cancellationToken).ConfigureAwait(false);
                return new FederatedSearchSection(source.Id, source.Name, items);
            }
            catch (ApiException error)
            {
                return new FederatedSearchSection(source.Id, source.Name, [], error.Message);
            }
            finally
            {
                gate.Release();
            }
        }

        return await Task.WhenAll(sources.Select(SearchSourceAsync)).ConfigureAwait(false);
    }
}
