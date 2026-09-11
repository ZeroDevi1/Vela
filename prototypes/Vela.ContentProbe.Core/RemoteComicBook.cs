using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Vela.ContentProbe;

/// <summary>通过受版本保护的 HTTP Range 读取普通 ZIP/CBZ；不把整个漫画下载到内存。</summary>
public sealed class RemoteComicBook
{
    /// <summary>本阅读会话固定的分段数据源；所有权仍属于调用方。</summary>
    private readonly HttpBookRangeSource _source;
    /// <summary>自然排序的可显示图像目录，不包含辅助资源。</summary>
    private readonly Entry[] _entries;
    /// <summary>central directory 的起点，所有本地文件头和压缩数据必须位于它之前。</summary>
    private readonly long _directoryOffset;
    /// <summary>串行化读取和 LRU 更新，保证缓存预算严格有效。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>页面缓存，最多四页且总计不超过 48 MiB。</summary>
    private readonly Dictionary<int, CachedPage> _cache = new();
    /// <summary>最近访问页位于尾部，淘汰时从头部移除。</summary>
    private readonly LinkedList<int> _recentPages = new();
    /// <summary>当前缓存实际字节量。</summary>
    private long _cachedBytes;
    /// <summary>源阅读器的页面缓存字节预算：48 MiB。</summary>
    private const long CacheBudget = 48L * 1024 * 1024;
    /// <summary>ZIP 非 UTF-8 文件名使用标准 IBM437，严格拒绝解码错误。</summary>
    private static readonly Encoding LegacyEncoding = CreateLegacyEncoding();

    /// <summary>保存已经过完整结构验证的目录。</summary>
    /// <param name="source">固定版本来源，由调用方负责释放。</param>
    /// <param name="entries">自然排序的图像条目。</param><param name="directoryOffset">目录起点。</param>
    private RemoteComicBook(HttpBookRangeSource source, Entry[] entries, long directoryOffset)
    {
        _source = source;
        _entries = entries;
        _directoryOffset = directoryOffset;
        Chapters = Array.AsReadOnly(entries.Select(entry => new BookChapter
            { Path = entry.Path, Title = System.IO.Path.GetFileName(entry.Path) }).ToArray());
    }

    /// <summary>按自然顺序排列的页目录，仅含归档内身份和标题。</summary>
    public IReadOnlyList<BookChapter> Chapters { get; }

    /// <summary>读取末尾 EOCD 和 central directory，校验后建立可按页读取的目录。</summary>
    /// <param name="source">独立 HTTP 文件版本会话。</param>
    /// <param name="cancellationToken">尾部/目录读取取消信号。</param>
    /// <returns>至少含一页的漫画；分卷/ZIP64 与源 Range 路径一致，显式提示需完整文件路径。</returns>
    public static async Task<RemoteComicBook> OpenAsync(HttpBookRangeSource source, CancellationToken cancellationToken = default)
    {
        var tail = await source.ReadAsync(null, 65_557, cancellationToken);
        var end = -1;
        for (var offset = tail.Bytes.Length - 22; offset >= 0; offset--)
        {
            if (Read32(tail.Bytes, offset) == 0x06054b50 && offset + 22 + Read16(tail.Bytes, offset + 20) == tail.Bytes.Length)
            { end = offset; break; }
        }
        if (end < 0) throw new InvalidDataException("远程漫画 ZIP 结束目录不存在。");
        var count = Read16(tail.Bytes, end + 10);
        var length = Read32(tail.Bytes, end + 12);
        var directoryOffset = Read32(tail.Bytes, end + 16);
        if (Read16(tail.Bytes, end + 4) != 0 || Read16(tail.Bytes, end + 6) != 0 || Read16(tail.Bytes, end + 8) != count
            || count == ushort.MaxValue || length == uint.MaxValue || directoryOffset == uint.MaxValue)
            throw new BookRangeUnavailableException("分段漫画暂不支持分卷或 ZIP64，请明确选择完整文件阅读。");
        if (count is 0 or > BookLimits.MaxEntries || length is 0 or > BookLimits.MaxDirectoryBytes
            || (long)directoryOffset + length != tail.Start + end)
            throw new InvalidDataException("漫画 ZIP 目录数量、长度或位置无效。");
        var directory = directoryOffset >= tail.Start
            ? tail.Bytes.AsSpan(checked((int)(directoryOffset - tail.Start)), checked((int)length)).ToArray()
            : (await source.ReadAsync(directoryOffset, checked((int)length), cancellationToken)).Bytes;

        // 先验证所有条目再提供页面，不能读取一半目录后把损坏归档展示为正常书籍。
        var entries = new List<Entry>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var cursor = 0;
        long totalUncompressed = 0;
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cursor > directory.Length - 46 || Read32(directory, cursor) != 0x02014b50)
                throw new InvalidDataException("漫画 central directory 条目损坏。");
            var flags = Read16(directory, cursor + 8);
            var method = Read16(directory, cursor + 10);
            var compressed = Read32(directory, cursor + 20);
            var size = Read32(directory, cursor + 24);
            var nameLength = Read16(directory, cursor + 28);
            var next = cursor + 46 + nameLength + Read16(directory, cursor + 30) + Read16(directory, cursor + 32);
            if (next > directory.Length || Read16(directory, cursor + 34) != 0)
                throw new InvalidDataException("漫画目录条目越界或位于其他分卷。");
            var path = BookPath.Validate(DecodeName(directory.AsSpan(cursor + 46, nameLength), flags));
            if (!names.Add(path)) throw new InvalidDataException("漫画目录包含重复路径。");
            if (size > BookLimits.MaxResourceBytes || (totalUncompressed += size) > BookLimits.MaxBookBytes)
                throw new InvalidDataException("漫画单资源或总解压量超限。");
            var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (!path.StartsWith("__MACOSX/", StringComparison.Ordinal) && extension is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif")
            {
                var localOffset = Read32(directory, cursor + 42);
                if ((flags & 0x41) != 0 || method is not (0 or 8))
                    throw new InvalidDataException("漫画图片使用不支持的加密或压缩方法。");
                if (size == 0 || compressed is 0 or > BookLimits.MaxRangeBytes || (long)localOffset + 30 > directoryOffset)
                    throw new InvalidDataException("漫画页面长度或偏移无效。");
                entries.Add(new Entry(path, flags, method, Read32(directory, cursor + 16), checked((int)compressed), checked((int)size), localOffset));
            }
            cursor = next;
        }
        if (cursor != directory.Length || entries.Count == 0) throw new InvalidDataException("漫画没有完整有效的图像目录。");
        return new RemoteComicBook(source, entries.OrderBy(entry => entry.Path, Comparer<string>.Create(BookIndex.CompareNaturally)).ToArray(), directoryOffset);
    }

    /// <summary>读取一页，核对本地文件头、范围、真实解压长度和 CRC，再放入有界 LRU。</summary>
    /// <param name="pageIndex">零基页码，必须位于 Chapters 范围内。</param>
    /// <param name="cancellationToken">排队、网络、解压取消信号。</param>
    /// <returns>调用方独占的完整图片字节；错误/取消不写缓存。</returns>
    public async Task<byte[]> ReadPageAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (pageIndex < 0 || pageIndex >= _entries.Length) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(pageIndex, out var cached))
            {
                _recentPages.Remove(cached.Node);
                _recentPages.AddLast(cached.Node);
                return cached.Bytes.ToArray();
            }
            var entry = _entries[pageIndex];
            var header = (await _source.ReadAsync(entry.Offset, 30, cancellationToken)).Bytes;
            if (Read32(header, 0) != 0x04034b50 || Read16(header, 6) != entry.Flags || Read16(header, 8) != entry.Method)
                throw new InvalidDataException("漫画页面本地文件头与目录不一致。");
            var nameLength = Read16(header, 26);
            var start = entry.Offset + 30L + nameLength + Read16(header, 28);
            if (nameLength == 0 || start + entry.Compressed > _directoryOffset)
                throw new InvalidDataException("漫画页面范围越过 central directory。");
            var name = (await _source.ReadAsync(entry.Offset + 30, nameLength, cancellationToken)).Bytes;
            if (DecodeName(name, entry.Flags) != entry.Path) throw new InvalidDataException("漫画页面文件名与目录不一致。");
            if ((entry.Flags & 8) == 0 && (Read32(header, 14) != entry.Crc || Read32(header, 18) != entry.Compressed || Read32(header, 22) != entry.Length))
                throw new InvalidDataException("漫画页面长度或 CRC 头部不一致。");
            var compressed = (await _source.ReadAsync(start, entry.Compressed, cancellationToken)).Bytes;

            // 以目录声明长度分配一次，读多一个字节检测解压炸弹，CRC 匹配后才缓存。
            var bytes = await Task.Run(async () =>
            {
                // 内存流的异步 API 可能同步解压；明确移到线程池以保持原生窗口可取消。
                using var buffer = new MemoryStream(compressed, writable: false);
                using Stream input = entry.Method == 0 ? buffer : new DeflateStream(buffer, CompressionMode.Decompress);
                var decoded = new byte[entry.Length];
                await input.ReadExactlyAsync(decoded, cancellationToken);
                var extra = new byte[1];
                if (await input.ReadAsync(extra, cancellationToken) != 0 || ZipCrc32.Compute(decoded) != entry.Crc)
                    throw new InvalidDataException("漫画页面实际长度或 CRC 校验失败。");
                return decoded;
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var node = _recentPages.AddLast(pageIndex);
            _cache.Add(pageIndex, new CachedPage(bytes, node));
            _cachedBytes += bytes.Length;
            while (_cache.Count > 4 || _cachedBytes > CacheBudget)
            {
                var oldest = _recentPages.First!;
                _cachedBytes -= _cache[oldest.Value].Bytes.Length;
                _cache.Remove(oldest.Value);
                _recentPages.RemoveFirst();
            }
            return bytes.ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>解码 central/local 文件名，禁止替换字符掩盖两个不同字节名称。</summary>
    /// <param name="bytes">文件名原始字节。</param><param name="flags">ZIP 通用标志，bit 11 表示 UTF-8。</param>
    /// <returns>完整名称；非法编码抛 DecoderFallbackException。</returns>
    private static string DecodeName(ReadOnlySpan<byte> bytes, ushort flags) =>
        ((flags & 0x800) != 0 ? new UTF8Encoding(false, true) : LegacyEncoding).GetString(bytes);

    /// <summary>初始化 ZIP 传统文件名编码；不使用机器当前区域代码页。</summary>
    /// <returns>严格 IBM437 编码器。</returns>
    private static Encoding CreateLegacyEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(437, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    /// <summary>读取已验证头部中的小端 16 位字段。</summary>
    /// <param name="bytes">头部。</param><param name="offset">字节偏移。</param><returns>字段值。</returns>
    private static ushort Read16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    /// <summary>读取已验证头部中的小端 32 位字段。</summary>
    /// <param name="bytes">头部。</param><param name="offset">字节偏移。</param><returns>字段值。</returns>
    private static uint Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    /// <summary>受验证 central directory 的不可变图像记录。</summary>
    /// <param name="Path">归档名称。</param><param name="Flags">ZIP 通用标志。</param><param name="Method">0=stored，8=deflate。</param>
    /// <param name="Crc">未压缩数据 CRC。</param><param name="Compressed">压缩字节数。</param><param name="Length">解压字节数。</param><param name="Offset">本地头偏移。</param>
    private sealed record Entry(string Path, ushort Flags, ushort Method, uint Crc, int Compressed, int Length, long Offset);

    /// <summary>一页已通过 CRC 的缓存。</summary>
    /// <param name="Bytes">仅内部持有的完整页字节。</param><param name="Node">对应 LRU 节点。</param>
    private sealed record CachedPage(byte[] Bytes, LinkedListNode<int> Node);
}
