using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>某台服务器上与目录条目为同一作品的库条目。</summary>
public sealed record CatalogMatch(string ServerId, string ServerName, MediaItem Item);

/// <summary>
/// 目录匹配结果。<see cref="Failures"/> 为查询失败的服务器（名称 + 原因）：失败不等于「没有资源」，界面需分别展示。
/// </summary>
public sealed record CatalogMatchResult(IReadOnlyList<CatalogMatch> Matches, IReadOnlyList<(string ServerName, string Message)> Failures);

/// <summary>
/// 发现 / 目录的数据入口：TMDB 凭据管理、目录条目与服务器库的精确匹配、跨服务器继续观看。
/// 凭据保存在 DPAPI 文件中（对应 macOS 的 Keychain）。只在界面线程修改凭据；匹配与聚合为静态方法，可在任意线程调用。
/// 与 macOS 的差异：没有构建时内置的凭据，未填写即视为未配置。
/// </summary>
public sealed partial class CatalogService : ObservableObject
{
    private const string Account = "tmdb.credential";
    private readonly ProtectedDataStore _store;
    /// <summary>按当前凭据缓存的 client；凭据变化时清空。</summary>
    private TmdbClient? _client;

    /// <summary>用户填写的凭据（v3 API Key 或 v4 Read Access Token）；未填写为空字符串。</summary>
    [ObservableProperty] public partial string UserCredential { get; private set; }

    /// <summary>读取已保存的凭据。凭据文件损坏或来自其他用户 / 设备时按未配置处理（需要重新填写），不阻止启动。</summary>
    public CatalogService(ProtectedDataStore store)
    {
        _store = store;
        try
        {
            UserCredential = store.GetString(Account) ?? "";
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            UserCredential = "";
        }
    }

    public bool IsConfigured => UserCredential.Length > 0;

    /// <summary>未配置时为 null。</summary>
    public TmdbClient? Client => IsConfigured ? _client ??= new TmdbClient(UserCredential) : null;

    /// <summary>保存凭据；传空白字符串清除。</summary>
    /// <exception cref="IOException">凭据文件无法写入或删除。</exception>
    public void SetCredential(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) _store.Remove(Account);
        else _store.Set(Account, trimmed);
        _client = null;
        UserCredential = trimmed;
        OnPropertyChanged(nameof(IsConfigured));
    }

    // 匹配

    /// <summary>
    /// 在所有可访问的服务器中按 provider id 查找同一作品；服务器返回的结果逐条核对类型与 id（服务器可能忽略过滤参数）。
    /// 同时在途的查询不超过 <see cref="FederatedSearchService.MaxConcurrentSources"/>；活动服务器的结果排在前面，其余按来源顺序。
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public static async Task<CatalogMatchResult> MatchAsync(
        CatalogIdentity identity, IReadOnlyList<FederatedSearchSource> sources, string? activeServerId, CancellationToken cancellationToken = default)
    {
        using var gate = new SemaphoreSlim(FederatedSearchService.MaxConcurrentSources);
        var query = new ItemQuery
        {
            IncludeItemTypes = [identity.MediaType == CatalogMediaType.Movie ? "Movie" : "Series"], Recursive = true, Limit = 100,
            AnyProviderIds = identity.ProviderQuery
        };

        async Task<(IReadOnlyList<MediaItem>? Items, string? Error)> QueryAsync(FederatedSearchSource source)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return ((await source.Client.ItemsAsync(query, cancellationToken).ConfigureAwait(false)).Items, null);
            }
            catch (ApiException error)
            {
                return (null, error.Message);
            }
            finally
            {
                gate.Release();
            }
        }

        var outcomes = await Task.WhenAll(sources.Select(QueryAsync)).ConfigureAwait(false);
        var matches = new List<CatalogMatch>();
        var failures = new List<(string, string)>();
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            var (items, error) = outcomes[index];
            if (items is null) failures.Add((source.Name, error ?? ""));
            else matches.AddRange(items.Where(identity.Matches).Select(item => new CatalogMatch(source.Id, source.Name, item)));
        }
        // OrderBy 是稳定排序：同组内保持来源顺序。
        return new CatalogMatchResult([.. matches.OrderBy(match => match.ServerId == activeServerId ? 0 : 1)], failures);
    }

    // 跨服务器继续观看

    /// <summary>各服务器的继续观看合并，按最近播放时间倒序。单个服务器失败时跳过（发现页只是聚合视图，不单独报错）。</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public static async Task<IReadOnlyList<CatalogMatch>> FederatedResumeAsync(
        IReadOnlyList<FederatedSearchSource> sources, int limitPerSource = 12, CancellationToken cancellationToken = default)
    {
        async Task<IEnumerable<CatalogMatch>> ResumeAsync(FederatedSearchSource source)
        {
            try
            {
                var page = await source.Client.ResumeAsync(limitPerSource, cancellationToken: cancellationToken).ConfigureAwait(false);
                return page.Items.Select(item => new CatalogMatch(source.Id, source.Name, item));
            }
            catch (ApiException)
            {
                return [];
            }
        }

        var batches = await Task.WhenAll(sources.Select(ResumeAsync)).ConfigureAwait(false);
        return [.. batches.SelectMany(batch => batch).OrderByDescending(match => match.Item.LastPlayedAt ?? DateTimeOffset.MinValue)];
    }
}
