namespace Vela.Core;

/// <summary>当前网络对线路选择的意义。</summary>
public enum NetworkAccess
{
    Offline,
    /// <summary>Wi-Fi / 有线：局域网线路可能可达，优先尝试。</summary>
    LanCapable,
    /// <summary>蜂窝等只能走公网的网络。</summary>
    Wan
}

/// <summary>一次探测后的切换决策。</summary>
public abstract record LineDecision
{
    private LineDecision() { }

    /// <summary>当前线路就是最佳选择（或无需切换）。</summary>
    public sealed record Keep : LineDecision;
    /// <summary>切换到指定线路。</summary>
    public sealed record SwitchTo(ServerLine Line) : LineDecision;
    /// <summary>所有线路都不可达：保持原线路，界面提示失联。</summary>
    public sealed record Unreachable : LineDecision;
}

/// <summary>多线路路由的纯逻辑部分；网络探测与切换时机由 Vela.Data 中的路由器负责。</summary>
public static class LineRouting
{
    /// <summary>判断主机是否属于私有 / 本地网络（RFC 1918、localhost、mDNS <c>.local</c>、<c>.lan</c>）。</summary>
    public static bool IsLANHost(string host)
    {
        // Uri.Host 对 IPv6 字面量带方括号，去掉后再比较。
        var value = host.Trim().Trim('[', ']').ToLowerInvariant();
        if (value.Length == 0) return false;
        if (value is "localhost" or "::1" or "0:0:0:0:0:0:0:1") return true;
        if (value.EndsWith(".local", StringComparison.Ordinal) || value.EndsWith(".lan", StringComparison.Ordinal)) return true;
        if (value.StartsWith("192.168.", StringComparison.Ordinal) || value.StartsWith("10.", StringComparison.Ordinal)) return true;
        if (value.StartsWith("172.", StringComparison.Ordinal))
        {
            var parts = value.Split('.');
            return parts.Length > 1 && int.TryParse(parts[1], out var second) && second is >= 16 and <= 31;
        }
        return false;
    }

    /// <summary>从可达线路中挑选一条：优先与当前网络匹配（局域网 / 公网）的线路，同组内保留当前线路以避免无意义切换。</summary>
    /// <returns>没有任何可达线路时返回 null，调用方应保持原线路并提示失联，而不是随意切换。</returns>
    public static ServerLine? PickPreferredLine(
        IReadOnlyList<ServerLine> lines, IReadOnlySet<string> reachableIds, NetworkAccess access, string? currentId)
    {
        var reachable = lines.Where(line => reachableIds.Contains(line.Id)).ToList();
        if (reachable.Count == 0) return null;
        var preferLAN = access == NetworkAccess.LanCapable;
        var preferred = reachable.Where(line => line.IsLAN == preferLAN).ToList();
        var pool = preferred.Count == 0 ? reachable : preferred;
        return pool.FirstOrDefault(line => line.Id == currentId) ?? pool[0];
    }

    /// <summary>根据探测结果决定是否切换。冷却中的线路即使探测成功也只在没有其他可达线路时才会被选中。</summary>
    public static LineDecision Decide(
        IReadOnlyList<ServerLine> lines, IReadOnlySet<string> reachableIds, NetworkAccess access, string currentId,
        LineCooldown cooldown, DateTimeOffset? now = null)
    {
        if (access == NetworkAccess.Offline) return new LineDecision.Keep();
        var moment = now ?? DateTimeOffset.Now;
        var warm = reachableIds.Where(id => !cooldown.IsCoolingDown(id, moment)).ToHashSet();
        var candidates = warm.Count == 0 ? reachableIds : warm;
        if (PickPreferredLine(lines, candidates, access, currentId) is not { } picked) return new LineDecision.Unreachable();
        return picked.Id == currentId ? new LineDecision.Keep() : new LineDecision.SwitchTo(picked);
    }

    /// <summary>自动生成的线路名：用户未命名时按局域网 / 公网区分。</summary>
    public static string DisplayName(ServerLine line)
    {
        var name = line.Name.Trim();
        if (name.Length > 0) return name;
        return line.IsLAN ? "局域网" : "公网";
    }
}

/// <summary>
/// 线路失败冷却：失败过的线路在冷却期内不作为切换目标，避免网络抖动时在两条线路间来回切换。
/// 只记录时间戳，不持久化：重启应用后所有线路重新参与选择。非线程安全，由持有它的路由器在单一线程上使用。
/// </summary>
/// <param name="duration">冷却时长；null 为 60 秒。</param>
public sealed class LineCooldown(TimeSpan? duration = null)
{
    private readonly Dictionary<string, DateTimeOffset> _failedAt = [];

    public TimeSpan Duration { get; } = duration ?? TimeSpan.FromSeconds(60);

    public void MarkFailed(string lineId, DateTimeOffset? at = null) => _failedAt[lineId] = at ?? DateTimeOffset.Now;

    /// <summary>线路恢复可达（探测成功）时清除冷却。</summary>
    public void Clear(string lineId) => _failedAt.Remove(lineId);

    public bool IsCoolingDown(string lineId, DateTimeOffset? now = null) =>
        _failedAt.TryGetValue(lineId, out var date) && (now ?? DateTimeOffset.Now) - date < Duration;
}
