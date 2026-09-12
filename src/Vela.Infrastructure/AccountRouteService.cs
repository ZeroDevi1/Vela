using Vela.Domain;
using System.Net;

namespace Vela.Infrastructure;

/// <summary>管理用户明确配置的同服线路；每次发送凭据前匿名核对实例，失败不改变活动线路。</summary>
public sealed class AccountRouteService(AccountStore store,
    Func<ServerAccount, string?, MediaServerClient>? createClient = null)
{
    private readonly Func<ServerAccount, string?, MediaServerClient> _createClient = createClient ??
        ((account, token) => new(account.BaseUri.AbsoluteUri, account.Kind, account.DeviceId, token));

    /// <summary>解析旧账号的默认线路，并验证保存的线路集合；不改写数据库。</summary>
    public static IReadOnlyList<ServerLine> GetLines(ServerAccount account)
    {
        if (account.Lines is null) throw new InvalidDataException("线路配置损坏。");
        var lines = account.Lines.Count == 0
            ? new[] { new ServerLine(account.Id, "默认线路", account.BaseUri) } : account.Lines.ToArray();
        if (lines.Length > 16 || lines.Any(line => line is null || line.Id == Guid.Empty || string.IsNullOrWhiteSpace(line.Name) || line.Name.Length > 100 ||
            line.BaseUri is null || !line.BaseUri.IsAbsoluteUri || MediaServerClient.NormalizeAddress(line.BaseUri.AbsoluteUri) != line.BaseUri) ||
            lines.Select(line => line.Id).Distinct().Count() != lines.Length || lines.Select(line => line.BaseUri).Distinct().Count() != lines.Length ||
            !lines.Any(line => line.BaseUri == account.BaseUri))
            throw new InvalidDataException("线路配置无效。");
        return lines;
    }

    /// <summary>添加并验证同实例线路；不切换当前线路，不创建新账号，取消时不提交。</summary>
    public async Task<ServerAccount> AddAsync(Guid accountId, string address, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Trim().Length > 100) throw new ArgumentException("线路名称过长。", nameof(name));
        var current = await store.GetAsync(accountId);
        var lines = GetLines(current);
        var uri = MediaServerClient.NormalizeAddress(address);
        if (lines.Count >= 16 || lines.Any(line => line.BaseUri == uri)) throw new ArgumentException("线路重复或超过 16 条限制。", nameof(address));
        using var verified = await OpenVerifiedAsync(current with { BaseUri = uri }, await store.ReadTokenAsync(accountId), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return await store.UpdateRoutesAsync(current, [..lines, new(Guid.NewGuid(), name.Trim(), uri)], current.BaseUri, current.AutoRouteEnabled);
    }

    /// <summary>验证指定线路后持久化选择，并关闭自动选路；失败保留原地址。</summary>
    public async Task<ServerAccount> SelectAsync(Guid accountId, Guid lineId, CancellationToken cancellationToken)
    {
        var current = await store.GetAsync(accountId);
        var lines = GetLines(current);
        var selected = lines.SingleOrDefault(line => line.Id == lineId) ?? throw new ArgumentException("线路不存在。", nameof(lineId));
        using var verified = await OpenVerifiedAsync(current with { BaseUri = selected.BaseUri }, await store.ReadTokenAsync(accountId), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return await store.UpdateRoutesAsync(current, lines, selected.BaseUri, false);
    }

    /// <summary>删除非活动线路；活动线路须先成功切换，最后一条不能删除。</summary>
    public async Task<ServerAccount> RemoveAsync(Guid accountId, Guid lineId, CancellationToken cancellationToken)
    {
        var current = await store.GetAsync(accountId);
        var lines = GetLines(current);
        var selected = lines.SingleOrDefault(line => line.Id == lineId) ?? throw new ArgumentException("线路不存在。", nameof(lineId));
        if (lines.Count == 1 || selected.BaseUri == current.BaseUri) throw new InvalidOperationException("请先切换到其他线路，再删除此线路。");
        cancellationToken.ThrowIfCancellationRequested();
        return await store.UpdateRoutesAsync(current, lines.Where(line => line.Id != lineId).ToArray(), current.BaseUri, current.AutoRouteEnabled);
    }

    /// <summary>为固定账号建立已核验客户端；返回值由调用方释放。匿名身份不符时绝不向候选线路发送账号令牌。</summary>
    public async Task<MediaServerClient> OpenVerifiedAsync(ServerAccount account, string accessToken, CancellationToken cancellationToken)
    {
        using (var anonymous = _createClient(account, null))
        {
            var identity = await anonymous.GetIdentityAsync(cancellationToken);
            if (identity.Id != account.ServerId) throw new InvalidDataException("线路不属于当前服务器实例。");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var client = _createClient(account, accessToken);
        try { await client.ValidateSessionAsync(account, cancellationToken); return client; }
        catch { client.Dispose(); throw; }
    }

    /// <summary>保存自动选路偏好；启用后下一次进入账号时重新选路，不在后台修改正在播放的地址。</summary>
    public async Task<ServerAccount> SetAutomaticAsync(Guid accountId, bool enabled, CancellationToken cancellationToken)
    {
        var current = await store.GetAsync(accountId);
        cancellationToken.ThrowIfCancellationRequested();
        return await store.UpdateRoutesAsync(current, GetLines(current), current.BaseUri, enabled);
    }

    /// <summary>读取最新配置并建立账号连接；自动模式优先局域网地址、同级优先活动线路，每条最多四秒，最多尝试 16 条。</summary>
    /// <remarks>excludedAddress 用于跳过本次读取失败地址，excludedAddresses 用于排除同一播放恢复中已失败的线路。仅连接探测可失败切换，不重放媒体写请求。认证拒绝停止选路。取消不提交；成功后保存活动地址。调用方拥有返回客户端。</remarks>
    public async Task<(ServerAccount Account, MediaServerClient Client)> ConnectAsync(Guid accountId, string accessToken, CancellationToken cancellationToken,
        Uri? excludedAddress = null, IReadOnlySet<Uri>? excludedAddresses = null)
    {
        var current = await store.GetAsync(accountId);
        var lines = GetLines(current);
        if (!current.AutoRouteEnabled || lines.Count == 1)
            return (current, await OpenVerifiedAsync(current, accessToken, cancellationToken));
        foreach (var line in lines.Where(line => line.BaseUri != excludedAddress && excludedAddresses?.Contains(line.BaseUri) != true)
            .OrderByDescending(line => IsLocal(line.BaseUri)).ThenByDescending(line => line.BaseUri == current.BaseUri))
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probe.CancelAfter(TimeSpan.FromSeconds(4));
            MediaServerClient client;
            try { client = await OpenVerifiedAsync(current with { BaseUri = line.BaseUri }, accessToken, probe.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; }
            catch (HttpRequestException error) when (error.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) { continue; }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var updated = current.BaseUri == line.BaseUri ? current :
                    await store.UpdateRoutesAsync(current, lines, line.BaseUri, true);
                return (updated, client);
            }
            catch { client.Dispose(); throw; }
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new HttpRequestException("所有已配置线路均不可达。");
    }

    private static bool IsLocal(Uri uri)
    {
        if (uri.IsLoopback || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        return bytes.Length == 4 ? bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254
            : ip.IsIPv6LinkLocal || (bytes[0] & 0xfe) == 0xfc;
    }
}
