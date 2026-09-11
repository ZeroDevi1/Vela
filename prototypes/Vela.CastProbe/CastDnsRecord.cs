using System.Net;

namespace Vela.CastProbe;

/// <summary>一个已通过长度和指针验证的 mDNS 记录；只用于发现，不证明设备真实性。</summary>
public sealed record CastDnsRecord
{
    /// <summary>逐标签十六进制编码的规范 DNS 名称，避免标签中的点号产生身份歧义。</summary>
    public required string Name { get; init; }
    /// <summary>DNS 类型：1=A、12=PTR、16=TXT、28=AAAA、33=SRV。</summary>
    public required ushort Type { get; init; }
    /// <summary>记录剩余有效秒数；0 是 goodbye，不可显示为当前设备。</summary>
    public required uint Ttl { get; init; }
    /// <summary>PTR 服务实例或 SRV 主机的规范名称，其他类型为空。</summary>
    public string? Target { get; init; }
    /// <summary>SRV 公布的 TCP 端口，非 SRV 为 0。</summary>
    public ushort Port { get; init; }
    /// <summary>TXT 键值，使用 ASCII 键并保持值的 UTF-8 内容；其他类型为空。</summary>
    public IReadOnlyDictionary<string, string>? Properties { get; init; }
    /// <summary>A/AAAA 地址；其他类型为空。链接本地 IPv6 的接口范围由发现器补充。</summary>
    public IPAddress? Address { get; init; }
}
