using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Vela.CastProbe;

/// <summary>一个发现的 Cast 端点；mDNS 信息不可信，后续连接仍必须认证接收设备。</summary>
/// <param name="Id">设备公布的稳定 ID。</param><param name="Name">用户可见设备名。</param>
/// <param name="Model">设备型号，可为空。</param><param name="Address">经 A 记录解析的 IPv4 地址。</param>
/// <param name="Port">SRV 公布的 TCP 端口。</param>
public sealed record CastReceiver(string Id, string Name, string Model, string Address, ushort Port);

/// <summary>一次有限时长扫描的证据，不将零设备结果解释为 Cast 能力通过。</summary>
/// <param name="Receivers">完成 PTR/SRV/TXT/A 关联的当前有效端点。</param>
/// <param name="Interfaces">成功完成扫描的 IPv4 网卡数。</param><param name="Packets">接收报文总数。</param>
/// <param name="RejectedPackets">明确拒绝的损坏或非 mDNS 来源报文数。</param>
public sealed record CastDiscoveryResult(IReadOnlyList<CastReceiver> Receivers, int Interfaces, int Packets, int RejectedPackets);

/// <summary>直接使用 .NET UDP 的有界 mDNS 发现；不安装 Bonjour，不自动连接或投递媒体。</summary>
public static class CastDiscovery
{
    /// <summary>mDNS IPv4 链路本地多播地址。</summary>
    private static readonly IPAddress Multicast = IPAddress.Parse("224.0.0.251");

    /// <summary>在可用 IPv4 多播网卡并行扫描 Cast 服务，取消时等待所有 socket 释放。</summary>
    /// <param name="duration">扫描时间，1–30 秒；时限结束返回当前集合，用户取消抛异常。</param>
    /// <param name="cancellationToken">用户主动取消信号。</param>
    /// <returns>实际扫描证据；无网卡、socket 失败或资源超限抛异常，不能返回假空结果。</returns>
    public static async Task<CastDiscoveryResult> ScanAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromSeconds(30)) throw new ArgumentOutOfRangeException(nameof(duration));
        var interfaces = NetworkInterface.GetAllNetworkInterfaces().Where(adapter =>
            adapter.OperationalStatus == OperationalStatus.Up && adapter.SupportsMulticast
            && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback && adapter.Supports(NetworkInterfaceComponent.IPv4)).ToArray();
        if (interfaces.Length == 0) throw new InvalidOperationException("没有可用于 Cast 发现的 IPv4 多播网卡。");
        var results = await Task.WhenAll(interfaces.Select(adapter => ScanInterfaceAsync(adapter, duration, cancellationToken)));
        cancellationToken.ThrowIfCancellationRequested();
        return new CastDiscoveryResult(results.SelectMany(result => result.Receivers).Distinct().ToArray(),
            results.Length, results.Sum(result => result.Packets), results.Sum(result => result.RejectedPackets));
    }

    /// <summary>关联受验证记录为设备；同一记录以最后一次公告为准，TTL 0 撤销且不接受缺字段端点。</summary>
    /// <param name="records">一次接口扫描积累的记录，过期记录已由调用方去除。</param>
    /// <returns>完整且可展示的 IPv4 接收端集合；不发起任何 TCP 连接。</returns>
    public static IReadOnlyList<CastReceiver> Resolve(IEnumerable<CastDnsRecord> records)
    {
        var current = records.GroupBy(RecordKey).Select(group => group.Last()).Where(record => record.Ttl > 0).ToArray();
        var receivers = new List<CastReceiver>();
        foreach (var pointer in current.Where(record => record.Type == 12 && record.Name == CastDnsPacket.ServiceKey))
        {
            var srv = current.LastOrDefault(record => record.Name == pointer.Target && record.Type == 33);
            var txt = current.LastOrDefault(record => record.Name == pointer.Target && record.Type == 16)?.Properties;
            if (srv is null || srv.Port == 0 || txt is null || !txt.TryGetValue("id", out var id)
                || !txt.TryGetValue("fn", out var name) || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)
                || id.Any(char.IsControl) || name.Any(char.IsControl)) continue;
            foreach (var address in current.Where(record => record.Type == 1 && record.Name == srv.Target).Select(record => record.Address!))
            {
                var bytes = address.GetAddressBytes();
                if (IPAddress.IsLoopback(address) || bytes[0] is 0 or >= 224) continue;
                receivers.Add(new CastReceiver(id, name, txt.GetValueOrDefault("md", string.Empty), address.ToString(), srv.Port));
            }
        }
        return receivers.Distinct().ToArray();
    }

    /// <summary>在单个网卡上绑定 mDNS 并接收有界公告；socket/解析异常不会被转换成成功连接。</summary>
    /// <param name="adapter">已验证可用的 IPv4 网卡。</param><param name="duration">扫描时间。</param>
    /// <param name="cancellationToken">用户取消信号。</param><returns>该网卡的扫描证据。</returns>
    private static async Task<CastDiscoveryResult> ScanInterfaceAsync(NetworkInterface adapter, TimeSpan duration, CancellationToken cancellationToken)
    {
        var local = adapter.GetIPProperties().UnicastAddresses.FirstOrDefault(address => address.Address.AddressFamily == AddressFamily.InterNetwork)?.Address
            ?? throw new InvalidOperationException("多播网卡没有 IPv4 地址。");
        using var client = new UdpClient(AddressFamily.InterNetwork);
        client.ExclusiveAddressUse = false;
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        client.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
        client.JoinMulticastGroup(Multicast, local);
        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(duration);
        var token = deadline.Token;
        var observations = new Dictionary<string, (CastDnsRecord Record, DateTimeOffset Expires)>();
        var packets = 0;
        var rejected = 0;
        await client.SendAsync(CastDnsPacket.CreateQuery(), new IPEndPoint(Multicast, 5353), token);
        try
        {
            while (true)
            {
                var packet = await client.ReceiveAsync(token);
                if (++packets > 4096) throw new InvalidDataException("mDNS 扫描报文数量超出预算。");
                if (packet.RemoteEndPoint.Port != 5353) { rejected++; continue; }
                IReadOnlyList<CastDnsRecord> records;
                try { records = CastDnsPacket.Parse(packet.Buffer); }
                catch (Exception error) when (error is InvalidDataException or System.Text.DecoderFallbackException)
                {
                    // 不可信局域网报文逐包拒绝并计数，保留其他合法设备发现结果。
                    rejected++;
                    continue;
                }
                var now = DateTimeOffset.UtcNow;
                foreach (var record in records)
                {
                    var key = RecordKey(record);
                    if (record.Ttl == 0) observations.Remove(key);
                    else observations[key] = (record, now.AddSeconds(record.Ttl));
                }
                if (observations.Count > 4096) throw new InvalidDataException("mDNS 扫描记录数量超出预算。");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            // 只有扫描自然到期是正常结束；用户取消必须继续向上传播。
        }
        var finished = DateTimeOffset.UtcNow;
        return new CastDiscoveryResult(Resolve(observations.Values.Where(item => item.Expires > finished).Select(item => item.Record)), 1, packets, rejected);
    }

    /// <summary>构造单记录身份；PTR/地址允许同名多值，SRV/TXT 更新替换旧值。</summary>
    /// <param name="record">已解析记录。</param><returns>用于当前扫描去重与 goodbye 撤销的内部键。</returns>
    private static string RecordKey(CastDnsRecord record) => $"{record.Name}/{record.Type}/{(record.Type is 12 or 1 or 28 ? record.Target ?? record.Address?.ToString() : string.Empty)}";
}
