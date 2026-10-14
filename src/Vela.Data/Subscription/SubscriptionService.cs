using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>
/// 订阅与日历。MoviePilot 为订阅真相源（每次从服务端读取，不缓存副本）；未连接或失败时日历回退到 Bangumi 公开放送。
/// 地址与用户名存偏好；access token 与密码存 DPAPI 凭据（按地址区分账号），不落普通存储。
/// token 过期（MoviePilot 默认 8 天）后用保存的密码自动重新登录一次；填写了两步验证码的账号不保存密码，过期后需重新连接。
/// 只在界面线程使用。
/// </summary>
public sealed partial class SubscriptionService : ObservableObject
{
    private const string UrlKey = "moviepilot.url";
    private const string UsernameKey = "moviepilot.username";
    private const string AllowsRemovalKey = "moviepilot.allowsRemoval";
    /// <summary>日历中同时查询的订阅数上限，避免订阅多时瞬间打满 MoviePilot。</summary>
    private const int CalendarConcurrency = 3;

    private readonly PreferencesStore _preferences;
    private readonly ProtectedDataStore _store;
    private readonly HttpApiClient? _http;

    /// <summary>规范化后的 MoviePilot 地址（不带 <c>/api/v1</c>）；从未连接过为空字符串。</summary>
    [ObservableProperty] public partial string Url { get; private set; }
    [ObservableProperty] public partial string Username { get; private set; }
    /// <summary>已保存 token；地址非空且 token 存在时为 true。</summary>
    [ObservableProperty] public partial bool IsConnected { get; private set; }

    /// <param name="http">测试用的 HTTP 层；null 为默认。</param>
    public SubscriptionService(PreferencesStore preferences, ProtectedDataStore store, HttpApiClient? http = null)
    {
        _preferences = preferences;
        _store = store;
        _http = http;
        Url = preferences.GetString(UrlKey) ?? "";
        Username = preferences.GetString(UsernameKey) ?? "";
        IsConnected = Url.Length > 0 && ReadSecret(TokenAccount(Url)) is not null;
    }

    /// <summary>取消订阅时同步删除 MoviePilot 上的订阅；关闭后只读。默认开启。</summary>
    public bool AllowsRemoval
    {
        get => _preferences.Get(AllowsRemovalKey, true);
        set
        {
            if (value == AllowsRemoval) return;
            _preferences.Set(AllowsRemovalKey, value);
            OnPropertyChanged();
        }
    }

    private static MoviePilotException Rejected(string message) => new(MoviePilotErrorKind.Rejected, message);
    private static MoviePilotException LoginRequired() => new(MoviePilotErrorKind.LoginRequired, "MoviePilot 登录已失效，请重新连接");

    private static string TokenAccount(string url) => $"moviepilot:{url}";
    private static string PasswordAccount(string url) => $"moviepilot-password:{url}";

    /// <summary>读取凭据；文件损坏或来自其他用户 / 设备时按不存在处理（需要重新连接）。</summary>
    private string? ReadSecret(string account)
    {
        try
        {
            return _store.GetString(account);
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            return null;
        }
    }

    private MoviePilotClient Client() =>
        IsConnected && ReadSecret(TokenAccount(Url)) is { } token ? new MoviePilotClient(Url, token, _http) : throw LoginRequired();

    /// <summary>
    /// 以当前 token 执行请求；返回「登录已失效」时用保存的密码重新登录一次并重试。
    /// 没有保存密码（填写过两步验证码）或重新登录失败时抛出登录错误，由界面提示重新连接。
    /// </summary>
    private async Task<T> WithClientAsync<T>(Func<MoviePilotClient, Task<T>> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation(Client());
        }
        catch (MoviePilotException error) when (error.Kind == MoviePilotErrorKind.LoginRequired)
        {
            if (!IsConnected || ReadSecret(PasswordAccount(Url)) is not { } password) throw;
            var token = await new MoviePilotClient(Url, http: _http).LoginAsync(Username, password, cancellationToken: cancellationToken);
            _store.Set(TokenAccount(Url), token);
            return await operation(new MoviePilotClient(Url, token, _http));
        }
    }

    // 连接

    /// <summary>登录并读取一次订阅列表，确认可用后才保存。</summary>
    /// <param name="otp">两步验证码；未开启二次验证时留空。填写时不保存密码（验证码一次性有效，存了也无法自动重新登录）。</param>
    /// <exception cref="MoviePilotException">地址无效、登录被拒、需要两步验证码或服务端错误。</exception>
    /// <exception cref="ApiException">无法连接。</exception>
    /// <exception cref="IOException">凭据无法写入。</exception>
    public async Task ConnectAsync(string rawUrl, string username, string password, string otp = "", CancellationToken cancellationToken = default)
    {
        var anonymous = new MoviePilotClient(rawUrl, http: _http);
        var normalized = anonymous.BaseUrl.AbsoluteUri.TrimEnd('/');
        var name = username.Trim();
        var token = await anonymous.LoginAsync(name, password, otp.Trim(), cancellationToken);
        await new MoviePilotClient(normalized, token, _http).SubscriptionsAsync(cancellationToken);
        if (Url.Length > 0 && Url != normalized) RemoveSecrets(Url);
        _store.Set(TokenAccount(normalized), token);
        if (otp.Trim().Length == 0) _store.Set(PasswordAccount(normalized), password);
        else _store.Remove(PasswordAccount(normalized));
        _preferences.Set(UrlKey, normalized);
        _preferences.Set(UsernameKey, name);
        Url = normalized;
        Username = name;
        IsConnected = true;
    }

    /// <summary>断开连接并删除 token 与密码；地址与用户名保留，便于重新连接时预填。</summary>
    public void Disconnect()
    {
        RemoveSecrets(Url);
        IsConnected = false;
    }

    private void RemoveSecrets(string url)
    {
        try
        {
            _store.Remove(TokenAccount(url));
            _store.Remove(PasswordAccount(url));
        }
        catch (IOException)
        {
            // 凭据文件被占用等：留下的文件只能由本用户解密，下次连接时会被覆盖。
        }
    }

    // 订阅

    /// <exception cref="MoviePilotException">未连接、登录失效或服务端错误。</exception>
    /// <exception cref="ApiException">无法连接。</exception>
    public Task<IReadOnlyList<SubscriptionRecord>> SubscriptionsAsync(CancellationToken cancellationToken = default) =>
        WithClientAsync(client => client.SubscriptionsAsync(cancellationToken), cancellationToken);

    /// <summary>目录条目已订阅的季；电影已订阅时为 {0}。</summary>
    public async Task<IReadOnlySet<int>> SubscribedSeasonsAsync(CatalogTitle title, CancellationToken cancellationToken = default)
    {
        var records = await SubscriptionsAsync(cancellationToken);
        return records
            .Where(record => record.TmdbId == title.TmdbId && record.MediaType == title.MediaType)
            .Select(record => record.MediaType == CatalogMediaType.Movie ? 0 : record.Season ?? 0)
            .ToHashSet();
    }

    /// <summary>订阅 / 取消订阅。剧集必须指定季；已订阅时再订阅不重复添加；取消时只在唯一匹配一条订阅时删除，避免误删。</summary>
    /// <exception cref="MoviePilotException">剧集未指定季、已关闭同步删除、订阅在服务端已变化，或请求失败。</exception>
    public async Task SetSubscriptionAsync(CatalogTitle title, int? season, bool subscribed, CancellationToken cancellationToken = default)
    {
        var isMovie = title.MediaType == CatalogMediaType.Movie;
        if (!isMovie && season is not > 0) throw Rejected("请选择要订阅的季");
        var allowsRemoval = AllowsRemoval;
        var targetSeason = isMovie ? null : season;
        await WithClientAsync<bool>(async client =>
        {
            var matches = (await client.SubscriptionsAsync(cancellationToken))
                .Where(record => record.TmdbId == title.TmdbId && record.MediaType == title.MediaType && record.Season == targetSeason)
                .ToList();
            if (subscribed)
            {
                if (matches.Count == 0) await client.AddSubscriptionAsync(title, targetSeason, cancellationToken);
            }
            else
            {
                if (!allowsRemoval) throw Rejected("已关闭同步删除订阅");
                if (matches.Count != 1) throw Rejected("订阅已在服务端变化，请到「我的订阅」中单独管理");
                await client.RemoveSubscriptionAsync(matches[0].Id, cancellationToken);
            }
            return true;
        }, cancellationToken);
    }

    /// <exception cref="MoviePilotException">已关闭同步删除或请求失败。</exception>
    public async Task RemoveAsync(SubscriptionRecord record, CancellationToken cancellationToken = default)
    {
        if (!AllowsRemoval) throw Rejected("已关闭同步删除订阅");
        await WithClientAsync<bool>(async client =>
        {
            await client.RemoveSubscriptionAsync(record.Id, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DoubanTitle>> SearchDoubanAsync(string query, CancellationToken cancellationToken = default) =>
        WithClientAsync(client => client.SearchDoubanAsync(query, cancellationToken), cancellationToken);

    // 日历

    /// <summary>已连接 MoviePilot 时按订阅生成日历；失败则回退到 Bangumi 并附带原因。未连接时直接用 Bangumi。</summary>
    /// <param name="today">当地日历日；null 为今天。</param>
    /// <exception cref="ApiException">Bangumi 也无法加载（回退之后仍失败）。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task<CalendarFeed> CalendarAsync(DateOnly? today = null, CancellationToken cancellationToken = default)
    {
        var day = today ?? DateOnly.FromDateTime(DateTime.Now);
        if (!IsConnected) return await BangumiCalendarAsync(day, cancellationToken);
        try
        {
            return await MoviePilotCalendarAsync(day, cancellationToken);
        }
        catch (Exception error) when (error is MoviePilotException or ApiException)
        {
            var feed = await BangumiCalendarAsync(day, cancellationToken);
            return feed with { Warning = $"MoviePilot 日历加载失败，已显示 Bangumi 放送：{error.Message}" };
        }
    }

    private async Task<CalendarFeed> MoviePilotCalendarAsync(DateOnly today, CancellationToken cancellationToken)
    {
        // 先经重新登录逻辑取订阅列表，再用最新 token 查各订阅的播出信息。
        var records = await SubscriptionsAsync(cancellationToken);
        var client = Client();
        using var gate = new SemaphoreSlim(CalendarConcurrency);

        async Task<(IReadOnlyList<CalendarEntry>? Entries, string? Error)> EntriesAsync(SubscriptionRecord record)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return (await Entries(record, client, today, cancellationToken).ConfigureAwait(false), null);
            }
            catch (Exception error) when (error is MoviePilotException or ApiException)
            {
                return (null, error.Message);
            }
            finally
            {
                gate.Release();
            }
        }

        var results = await Task.WhenAll(records.Select(EntriesAsync));
        var failures = results.Where(result => result.Entries is null).Select(result => result.Error ?? "").ToList();
        if (results.Length > 0 && failures.Count == results.Length) throw Rejected(failures[0]);
        var seen = new HashSet<string>();
        var entries = results
            .SelectMany(result => result.Entries ?? [])
            .Where(entry => seen.Add(entry.Id))
            .OrderBy(entry => entry.Date)
            .ToList();
        return new CalendarFeed("MoviePilot", entries, failures.Count == 0 ? null : $"{failures.Count} 个订阅的播出信息加载失败");
    }

    /// <summary>一条订阅在日历窗口内的播出：电影为上映日，剧集为该季各集的播出日。没有 TMDB 身份的订阅不出现在日历里。</summary>
    internal static async Task<IReadOnlyList<CalendarEntry>> Entries(
        SubscriptionRecord record, MoviePilotClient client, DateOnly today, CancellationToken cancellationToken)
    {
        if (record.CatalogTitle is not { } catalog) return [];
        if (catalog.MediaType == CatalogMediaType.Movie)
        {
            var date = CalendarRules.Day(await client.MovieReleaseDateAsync(catalog.TmdbId, cancellationToken).ConfigureAwait(false));
            if (date is not { } day || !CalendarRules.IsInWindow(day, today)) return [];
            return [new CalendarEntry { Id = $"mp:{record.Id}", Title = record.Name, PosterUrl = record.PosterUrl, Date = day, Catalog = catalog }];
        }
        if (record.Season is not { } season) return [];
        var episodes = await client.EpisodesAsync(catalog.TmdbId, season, record.EpisodeGroup, cancellationToken).ConfigureAwait(false);
        return
        [
            .. episodes
                .Select(episode => (Episode: episode, Date: CalendarRules.Day(episode.AirDate)))
                .Where(pair => pair.Date is { } day && CalendarRules.IsInWindow(day, today))
                .Select(pair => new CalendarEntry
                {
                    Id = $"mp:{record.Id}:{pair.Episode.Number ?? 0}:{pair.Episode.AirDate}", Title = record.Name, PosterUrl = record.PosterUrl,
                    Date = pair.Date!.Value, Catalog = catalog, Season = season, Episode = pair.Episode.Number, EpisodeName = pair.Episode.Name
                })
        ];
    }

    private async Task<CalendarFeed> BangumiCalendarAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var subjects = await new BangumiClient(_http).CalendarAsync(cancellationToken);
        var entries = subjects
            .Select(subject => CalendarRules.NextDate(subject.Weekday, today) is { } date
                ? new CalendarEntry
                {
                    Id = $"bgm:{subject.Id}", Title = string.IsNullOrEmpty(subject.NameCN) ? subject.Name : subject.NameCN, OriginalTitle = subject.Name,
                    PosterUrl = subject.ImageUrl, Date = date, SourceUrl = new Uri($"https://bgm.tv/subject/{subject.Id}")
                }
                : null)
            .OfType<CalendarEntry>()
            .OrderBy(entry => entry.Date)
            .ToList();
        return new CalendarFeed("Bangumi", entries);
    }
}
