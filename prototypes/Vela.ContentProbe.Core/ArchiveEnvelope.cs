using System.Buffers.Binary;

namespace Vela.ContentProbe;

/// <summary>在 ZipArchive 物化条目集合前检查目录大小和数量，避免恶意海量条目抢占内存。</summary>
internal static class ArchiveEnvelope
{
    /// <summary>验证普通 ZIP 和 ZIP64 的目录边界；不支持分卷，保留完整 ZIP64 文件能力。</summary>
    /// <param name="stream">可定位、可读的单书流；调用方独占，方法返回后位置复原。</param>
    /// <returns>已验证的条目数，范围 1–10000；损坏/超限抛 InvalidDataException。</returns>
    public static int Validate(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek) throw new ArgumentException("归档流必须可读且可定位。", nameof(stream));
        if (stream.Length is < 22 or > BookLimits.MaxBookBytes) throw new InvalidDataException("归档文件长度无效或超过 512 MiB。");
        var originalPosition = stream.Position;
        try
        {
            // EOCD 只允许尾部最多 65535 字节注释，不能任意扫描整个归档。
            var tailLength = (int)Math.Min(stream.Length, 65_557);
            var tail = new byte[tailLength];
            stream.Position = stream.Length - tailLength;
            stream.ReadExactly(tail);
            var end = -1;
            for (var index = tail.Length - 22; index >= 0; index--)
            {
                if (Read32(tail, index) == 0x06054b50 && index + 22 + Read16(tail, index + 20) == tail.Length)
                { end = index; break; }
            }
            if (end < 0) throw new InvalidDataException("ZIP 结束目录不存在。");
            if (Read16(tail, end + 4) != 0 || Read16(tail, end + 6) != 0)
                throw new InvalidDataException("不支持分卷书籍归档。");
            ulong count = Read16(tail, end + 10);
            ulong directoryLength = Read32(tail, end + 12);
            ulong directoryOffset = Read32(tail, end + 16);
            var boundary = (ulong)(stream.Length - tailLength + end);

            if (count == ushort.MaxValue || directoryLength == uint.MaxValue || directoryOffset == uint.MaxValue)
            {
                // ZIP64 locator 和结束目录必须紧邻，不允许目录指向文件外或分卷数据。
                if (end < 20 || Read32(tail, end - 20) != 0x07064b50 || Read32(tail, end - 16) != 0 || Read32(tail, end - 4) != 1)
                    throw new InvalidDataException("ZIP64 locator 无效。");
                var zip64Offset = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(end - 12, 8));
                if (zip64Offset > (ulong)stream.Length - 56) throw new InvalidDataException("ZIP64 目录偏移越界。");
                stream.Position = (long)zip64Offset;
                Span<byte> zip64 = stackalloc byte[56];
                stream.ReadExactly(zip64);
                var recordLength = BinaryPrimitives.ReadUInt64LittleEndian(zip64[4..]);
                if (Read32(zip64, 0) != 0x06064b50 || recordLength < 44 || recordLength > BookLimits.MaxDirectoryBytes
                    || zip64Offset + 12 + recordLength != boundary - 20 || Read32(zip64, 16) != 0 || Read32(zip64, 20) != 0)
                    throw new InvalidDataException("ZIP64 结束目录无效。");
                count = BinaryPrimitives.ReadUInt64LittleEndian(zip64[32..]);
                if (BinaryPrimitives.ReadUInt64LittleEndian(zip64[24..]) != count)
                    throw new InvalidDataException("ZIP64 条目数量不一致。");
                directoryLength = BinaryPrimitives.ReadUInt64LittleEndian(zip64[40..]);
                directoryOffset = BinaryPrimitives.ReadUInt64LittleEndian(zip64[48..]);
                boundary = zip64Offset;
            }
            else if (Read16(tail, end + 8) != count)
                throw new InvalidDataException("ZIP 条目数量不一致。");

            if (count is 0 or > BookLimits.MaxEntries || directoryLength is 0 or > BookLimits.MaxDirectoryBytes
                || directoryOffset > boundary || directoryLength != boundary - directoryOffset)
                throw new InvalidDataException("ZIP 条目数量、目录长度或位置超限。");
            return (int)count;
        }
        finally { stream.Position = originalPosition; }
    }

    /// <summary>读取固定目录结构中的 16 位小端字段；上层先验证完整头部长度。</summary>
    /// <param name="bytes">目录字节。</param><param name="offset">字段偏移。</param><returns>无符号字段值。</returns>
    private static ushort Read16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    /// <summary>读取固定目录结构中的 32 位小端字段；上层先验证完整头部长度。</summary>
    /// <param name="bytes">目录字节。</param><param name="offset">字段偏移。</param><returns>无符号字段值。</returns>
    private static uint Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
