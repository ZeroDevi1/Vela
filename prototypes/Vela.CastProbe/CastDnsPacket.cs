using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Vela.CastProbe;

/// <summary>Cast 发现所需 DNS-SD 报文编解码；所有网络输入均受长度、记录数和指针跳数限制。</summary>
public static class CastDnsPacket
{
    /// <summary>Google Cast 的固定 DNS-SD 服务名称。</summary>
    public const string Service = "_googlecast._tcp.local.";
    /// <summary>UTF-8 解码错误必须暴露，避免替换字符合并两个不同设备身份。</summary>
    private static readonly UTF8Encoding Utf8 = new(false, true);
    /// <summary>规范服务身份，与解码后的 PTR 名比较。</summary>
    public static string ServiceKey { get; } = string.Join('.', Service.TrimEnd('.').Split('.').Select(label => Convert.ToHexString(Encoding.ASCII.GetBytes(label))));

    /// <summary>生成 PTR 多播查询，要求响应发送回 5353 多播端口。</summary>
    /// <returns>完整 DNS 查询字节；不包含设备身份或任何账号信息。</returns>
    public static byte[] CreateQuery()
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (var label in Service.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            output.WriteByte((byte)bytes.Length);
            output.Write(bytes);
        }
        output.Write(new byte[] { 0, 0, 12, 0, 1 });
        return output.ToArray();
    }

    /// <summary>解析完整 mDNS 响应，忽略未知类型但不忽略错误长度、非法标签或压缩循环。</summary>
    /// <param name="packet">单个 UDP 正文，12–65535 字节。</param>
    /// <returns>已校验 IN 类型记录；查询报文返回空集合；损坏/截断/错误响应抛 InvalidDataException，非法 TXT UTF-8 抛 DecoderFallbackException。</returns>
    public static IReadOnlyList<CastDnsRecord> Parse(byte[] packet)
    {
        if (packet.Length is < 12 or > 65_535) throw new InvalidDataException("DNS 报文长度无效。");
        var flags = Read16(packet, 2);
        if ((flags & 0x8000) == 0) return [];
        if ((flags & 0x7A0F) != 0) throw new InvalidDataException("DNS 响应为错误、截断或非标准操作。");
        var questions = Read16(packet, 4);
        var count = (int)Read16(packet, 6) + Read16(packet, 8) + Read16(packet, 10);
        if (questions > 64 || count > 512) throw new InvalidDataException("DNS 记录数量超限。");
        var cursor = 12;
        for (var index = 0; index < questions; index++)
        {
            _ = ReadName(packet, ref cursor);
            Require(packet, cursor, 4);
            cursor += 4;
        }
        var records = new List<CastDnsRecord>();
        for (var index = 0; index < count; index++)
        {
            var name = ReadName(packet, ref cursor);
            Require(packet, cursor, 10);
            var type = Read16(packet, cursor);
            var recordClass = Read16(packet, cursor + 2) & 0x7FFF;
            var ttl = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(cursor + 4, 4));
            var length = Read16(packet, cursor + 8);
            cursor += 10;
            Require(packet, cursor, length);
            var end = cursor + length;
            var record = new CastDnsRecord { Name = name, Type = type, Ttl = ttl };
            if (recordClass == 1)
            {
                // RDATA 名称允许跳到前面的压缩标签，但原始 RDATA 不能越过声明边界。
                switch (type)
                {
                    case 12:
                        record = record with { Target = ReadName(packet, ref cursor) };
                        break;
                    case 33:
                        if (length < 7) throw new InvalidDataException("SRV 记录截断。");
                        var port = Read16(packet, cursor + 4);
                        cursor += 6;
                        record = record with { Port = port, Target = ReadName(packet, ref cursor) };
                        break;
                    case 16:
                        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        while (cursor < end)
                        {
                            var textLength = packet[cursor++];
                            if (textLength > end - cursor) throw new InvalidDataException("TXT 记录截断。");
                            var text = Utf8.GetString(packet, cursor, textLength);
                            cursor += textLength;
                            if (textLength == 0) continue;
                            var separator = text.IndexOf('=');
                            var key = separator < 0 ? text : text[..separator];
                            if (key.Length == 0 || key.Any(character => character is < ' ' or > '~')
                                || !properties.TryAdd(key, separator < 0 ? string.Empty : text[(separator + 1)..]))
                                throw new InvalidDataException("TXT 属性键非法或重复。");
                        }
                        record = record with { Properties = properties };
                        break;
                    case 1:
                    case 28:
                        if (length != (type == 1 ? 4 : 16)) throw new InvalidDataException("DNS 地址记录长度错误。");
                        record = record with { Address = new IPAddress(packet.AsSpan(cursor, length)) };
                        cursor = end;
                        break;
                    default: cursor = end; break;
                }
                if (cursor != end) throw new InvalidDataException("DNS RDATA 长度与内容不一致。");
                records.Add(record);
            }
            cursor = end;
        }
        if (cursor != packet.Length) throw new InvalidDataException("DNS 报文包含未声明的尾部数据。");
        return records;
    }

    /// <summary>解码一个规范 DNS 名称，保留标签边界并限制压缩指针链与完整名称长度。</summary>
    /// <param name="packet">完整报文。</param><param name="cursor">当前读取位置，返回时指向原始名称后的字节。</param>
    /// <returns>规范标签键；截断、非法指针和超过 255 字节名称均抛异常。</returns>
    private static string ReadName(byte[] packet, ref int cursor)
    {
        var position = cursor;
        var next = -1;
        var labels = new List<string>();
        var visited = new HashSet<int>();
        var wireLength = 1;
        while (true)
        {
            Require(packet, position, 1);
            if (!visited.Add(position) || visited.Count > 128) throw new InvalidDataException("DNS 压缩指针循环或过深。");
            var start = position;
            var length = packet[position++];
            if ((length & 0xC0) == 0xC0)
            {
                Require(packet, position, 1);
                var target = ((length & 0x3F) << 8) | packet[position++];
                if (target < 12 || target >= start) throw new InvalidDataException("DNS 压缩指针未指向先前的有效名称位置。");
                if (next < 0) next = position;
                position = target;
                continue;
            }
            if ((length & 0xC0) != 0) throw new InvalidDataException("DNS 标签类型不支持。");
            if (length == 0) { cursor = next < 0 ? position : next; return string.Join('.', labels); }
            Require(packet, position, length);
            wireLength += length + 1;
            if (wireLength > 255) throw new InvalidDataException("DNS 名称超长。");
            var label = packet.AsSpan(position, length).ToArray();
            // DNS 仅 ASCII 字母不区分大小写；不使用 Unicode 大小写折叠改变设备身份。
            for (var index = 0; index < label.Length; index++) if (label[index] is >= 65 and <= 90) label[index] += 32;
            labels.Add(Convert.ToHexString(label));
            position += length;
        }
    }

    /// <summary>读取一个网络字节序 16 位字段。</summary>
    /// <param name="packet">报文字节。</param><param name="offset">字段偏移。</param><returns>字段数值；越界抛数据异常。</returns>
    private static ushort Read16(byte[] packet, int offset)
    {
        Require(packet, offset, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
    }

    /// <summary>验证后续切片边界，避免溢出或原始索引异常掩盖报文错误。</summary>
    /// <param name="packet">完整报文。</param><param name="offset">切片起点。</param><param name="length">需要读取的字节数。</param>
    private static void Require(byte[] packet, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > packet.Length - length) throw new InvalidDataException("DNS 报文截断。");
    }
}
