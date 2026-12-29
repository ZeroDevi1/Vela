using System.Buffers.Binary;
using System.Text;

namespace Vela.Data;

/// <summary>虚拟主片字节流到原始 ISO 镜像物理字节偏移的映射片段。</summary>
public readonly record struct IsoByteExtent(long VirtualOffset, long IsoOffset, long Length);

/// <summary>从蓝光 / DVD ISO 镜像中解析出的可直接顺序播放与随机定位的主片虚拟流。</summary>
public sealed record IsoResolvedStream(
    IReadOnlyList<IsoByteExtent> Extents,
    long TotalLength,
    string Container,
    string MimeType,
    double? DurationSeconds = null);

/// <summary>支持按字节偏移随机读取的底层 ISO 数据源（通常由 HTTP Range 或本地文件提供）。</summary>
public interface IIsoRandomAccessSource
{
    long TotalSize { get; }
    Task<byte[]> ReadAtAsync(long offset, int length, CancellationToken cancellationToken = default);
}

/// <summary>
/// 纯 C# 只读 ISO 光盘镜像主片解析器：
/// - 蓝光原盘（UDF 1.02 / 2.01 / 2.50 / 2.60，含 Type 2 Metadata Partition）：解析 <c>BDMV/PLAYLIST/*.mpls</c>
///   选出主片播放列表，并映射对应 <c>BDMV/STREAM/*.m2ts</c> 的物理字节区间；
/// - DVD 原盘（UDF 或 ISO-9660）：解析 <c>VIDEO_TS/VTS_XX_1..9.VOB</c> 选出主标题集并串联其物理字节区间；
/// - 仅用于未加密原盘，自动校验 MPEG-TS / MPEG-PS 同步头与加密标志，加密或无法识别时返回 null 交由上层回退。
/// </summary>
public static class IsoDiscParser
{
    private const int SectorSize = 2048;
    private const int MaxVdsBytes = 128 * 1024;
    private const int MaxDirBytes = 2 * 1024 * 1024;
    private const int MaxMplsBytes = 512 * 1024;
    private const int MaxMplsFiles = 128;
    private const int MaxChainExtents = 64;
    private const long MinMediaBytes = 64 * 1024;

    public static async Task<IsoResolvedStream?> ParseAsync(IIsoRandomAccessSource source, CancellationToken cancellationToken = default)
    {
        if (source.TotalSize < SectorSize * 20L) return null;
        var udf = await UdfReader.OpenAsync(source, cancellationToken).ConfigureAwait(false);
        if (udf is not null)
        {
            if (await ParseBluRayAsync(source, udf, cancellationToken).ConfigureAwait(false) is { } bd) return bd;
            if (await ParseDvdFromUdfAsync(source, udf, cancellationToken).ConfigureAwait(false) is { } dvd) return dvd;
        }
        var iso9660 = await Iso9660Reader.OpenAsync(source, cancellationToken).ConfigureAwait(false);
        if (iso9660 is not null)
        {
            if (await ParseDvdFromIso9660Async(source, iso9660, cancellationToken).ConfigureAwait(false) is { } dvd) return dvd;
        }
        return null;
    }

    // 蓝光 BDMV（UDF）

    private static async Task<IsoResolvedStream?> ParseBluRayAsync(
        IIsoRandomAccessSource source, UdfReader udf, CancellationToken cancellationToken)
    {
        var bdmv = await udf.FindChildAsync(udf.RootIcb, "BDMV", cancellationToken).ConfigureAwait(false);
        if (bdmv is not { IsDirectory: true }) return null;
        var streamDir = await udf.FindChildAsync(bdmv.Icb, "STREAM", cancellationToken).ConfigureAwait(false);
        if (streamDir is not { IsDirectory: true }) return null;

        var streamEntries = (await udf.ListDirectoryAsync(streamDir.Icb, cancellationToken).ConfigureAwait(false))
            .Where(entry => !entry.IsDirectory && entry.Name.EndsWith(".m2ts", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (streamEntries.Count == 0) return null;

        var streamByClipName = new Dictionary<string, UdfEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in streamEntries)
        {
            var dot = entry.Name.LastIndexOf('.');
            var stem = dot > 0 ? entry.Name[..dot] : entry.Name;
            streamByClipName[stem.ToUpperInvariant()] = entry;
        }

        MplsPlaylist? selectedPlaylist = null;
        var playlistDir = await udf.FindChildAsync(bdmv.Icb, "PLAYLIST", cancellationToken).ConfigureAwait(false);
        if (playlistDir is { IsDirectory: true })
        {
            var mplsFiles = (await udf.ListDirectoryAsync(playlistDir.Icb, cancellationToken).ConfigureAwait(false))
                .Where(entry => !entry.IsDirectory && entry.Name.EndsWith(".mpls", StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxMplsFiles);
            var candidates = new List<MplsPlaylist>();
            foreach (var entry in mplsFiles)
            {
                var bytes = await udf.ReadFileBytesAsync(entry.Icb, MaxMplsBytes, cancellationToken).ConfigureAwait(false);
                if (bytes is null) continue;
                var playlist = ParseMpls(entry.Name, bytes);
                if (playlist is null || playlist.PlayItems.Count == 0 || playlist.PlayItems.Count > 200) continue;
                if (playlist.TotalDurationSeconds <= 0) continue;
                if (playlist.PlayItems.Any(item => !streamByClipName.ContainsKey(item.ClipName))) continue;
                var maxRepeat = playlist.PlayItems.GroupBy(item => item.ClipName).Max(group => group.Count());
                if (maxRepeat > 8) continue;
                candidates.Add(playlist);
            }
            if (candidates.Count > 0)
            {
                var longest = candidates.Max(candidate => candidate.TotalDurationSeconds);
                selectedPlaylist = candidates
                    .Where(candidate => longest - candidate.TotalDurationSeconds <= 2.0)
                    .OrderBy(candidate => candidate.PlayItems.Count)
                    .ThenBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
        }

        var clipExtentsCache = new Dictionary<string, List<PhysicalExtent>>(StringComparer.OrdinalIgnoreCase);
        var orderedPhysical = new List<PhysicalExtent>();
        double? durationSeconds = null;

        if (selectedPlaylist is not null)
        {
            var allOk = true;
            foreach (var item in selectedPlaylist.PlayItems)
            {
                if (!clipExtentsCache.TryGetValue(item.ClipName, out var extents))
                {
                    if (!streamByClipName.TryGetValue(item.ClipName, out var entry))
                    {
                        allOk = false;
                        break;
                    }
                    extents = await udf.ResolveFileExtentsAsync(entry.Icb, cancellationToken).ConfigureAwait(false);
                    if (extents is null || extents.Count == 0)
                    {
                        allOk = false;
                        break;
                    }
                    clipExtentsCache[item.ClipName] = extents;
                }
                orderedPhysical.AddRange(extents);
            }
            if (allOk && orderedPhysical.Count > 0)
            {
                durationSeconds = selectedPlaylist.TotalDurationSeconds;
            }
            else
            {
                orderedPhysical.Clear();
            }
        }

        if (orderedPhysical.Count == 0)
        {
            List<PhysicalExtent>? bestExtents = null;
            var bestSize = 0L;
            foreach (var entry in streamEntries)
            {
                var extents = await udf.ResolveFileExtentsAsync(entry.Icb, cancellationToken).ConfigureAwait(false);
                if (extents is null) continue;
                var size = extents.Sum(ext => ext.Length);
                if (size > bestSize)
                {
                    bestSize = size;
                    bestExtents = extents;
                }
            }
            if (bestExtents is not null) orderedPhysical.AddRange(bestExtents);
        }

        var merged = MergeAndMapExtents(orderedPhysical, source.TotalSize);
        if (merged is null || merged.Value.TotalLength < MinMediaBytes) return null;
        if (!await VerifyUnencryptedM2tsAsync(source, merged.Value.Extents[0], cancellationToken).ConfigureAwait(false)) return null;

        return new IsoResolvedStream(
            merged.Value.Extents,
            merged.Value.TotalLength,
            "m2ts",
            "video/mp2t",
            durationSeconds is > 1.0 ? durationSeconds : null);
    }

    private sealed record MplsPlayItem(string ClipName, double DurationSeconds);
    private sealed record MplsPlaylist(string Name, List<MplsPlayItem> PlayItems, double TotalDurationSeconds);

    private static MplsPlaylist? ParseMpls(string name, byte[] data)
    {
        if (data.Length < 20) return null;
        if (data[0] != (byte)'M' || data[1] != (byte)'P' || data[2] != (byte)'L' || data[3] != (byte)'S') return null;
        var playListStart = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4));
        if (playListStart < 16 || playListStart + 10 > data.Length) return null;
        var numPlayItems = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(playListStart + 6, 2));
        if (numPlayItems <= 0) return null;

        var pos = playListStart + 10;
        var items = new List<MplsPlayItem>(numPlayItems);
        var totalDuration = 0.0;
        for (var i = 0; i < numPlayItems; i++)
        {
            if (pos + 2 > data.Length) return null;
            var itemLen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
            var nextPos = pos + 2 + itemLen;
            if (itemLen < 20 || nextPos > data.Length) return null;

            var clipName = Encoding.ASCII.GetString(data, pos + 2, 5).ToUpperInvariant();
            var codecId = Encoding.ASCII.GetString(data, pos + 7, 4).ToUpperInvariant();
            if (codecId is not ("M2TS" or "FMTS")) return null;
            var inTime = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 14, 4));
            var outTime = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 18, 4));
            var duration = outTime > inTime ? (outTime - inTime) / 45_000.0 : 0.0;
            items.Add(new MplsPlayItem(clipName, duration));
            totalDuration += duration;
            pos = nextPos;
        }
        return new MplsPlaylist(name, items, totalDuration);
    }

    private static async Task<bool> VerifyUnencryptedM2tsAsync(
        IIsoRandomAccessSource source, IsoByteExtent firstExtent, CancellationToken cancellationToken)
    {
        var probeLen = (int)Math.Min(firstExtent.Length, 192L * 16L);
        if (probeLen < 192 * 4) return false;
        var head = await source.ReadAtAsync(firstExtent.IsoOffset, probeLen, cancellationToken).ConfigureAwait(false);
        if (head.Length < 192 * 4) return false;

        int stride, tsOffset;
        if (head[4] == 0x47 && head[4 + 192] == 0x47 && head[4 + 384] == 0x47)
        {
            stride = 192;
            tsOffset = 4;
        }
        else if (head[0] == 0x47 && head[188] == 0x47 && head[376] == 0x47)
        {
            stride = 188;
            tsOffset = 0;
        }
        else
        {
            return false;
        }

        var checkedPackets = 0;
        var scrambled = 0;
        for (var offset = tsOffset; offset + 4 <= head.Length && checkedPackets < 16; offset += stride)
        {
            if (head[offset] == 0x47)
            {
                var pid = ((head[offset + 1] & 0x1F) << 8) | head[offset + 2];
                var tsc = (head[offset + 3] >> 6) & 0x03;
                if (pid != 0x1FFF)
                {
                    checkedPackets++;
                    if (tsc != 0) scrambled++;
                }
            }
        }
        return checkedPackets > 0 && scrambled * 2 < checkedPackets;
    }

    // DVD VIDEO_TS（UDF / ISO-9660）

    private static (string TitleSet, int Part)? ParseVtsVobName(string name)
    {
        if (name.Length != 12) return null;
        var upper = name.ToUpperInvariant();
        if (!upper.StartsWith("VTS_", StringComparison.Ordinal) || !upper.EndsWith(".VOB", StringComparison.Ordinal)) return null;
        if (!char.IsAsciiDigit(upper[4]) || !char.IsAsciiDigit(upper[5]) || upper[6] != '_') return null;
        if (upper[7] is < '1' or > '9') return null;
        return (upper[4..6], upper[7] - '0');
    }

    private static async Task<IsoResolvedStream?> ParseDvdFromUdfAsync(
        IIsoRandomAccessSource source, UdfReader udf, CancellationToken cancellationToken)
    {
        var videoTs = await udf.FindChildAsync(udf.RootIcb, "VIDEO_TS", cancellationToken).ConfigureAwait(false);
        if (videoTs is not { IsDirectory: true }) return null;
        var entries = await udf.ListDirectoryAsync(videoTs.Icb, cancellationToken).ConfigureAwait(false);
        var grouped = new Dictionary<string, List<(int Part, List<PhysicalExtent> Extents)>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory || ParseVtsVobName(entry.Name) is not { } parsed) continue;
            var extents = await udf.ResolveFileExtentsAsync(entry.Icb, cancellationToken).ConfigureAwait(false);
            if (extents is null || extents.Count == 0) continue;
            if (!grouped.TryGetValue(parsed.TitleSet, out var list))
            {
                list = [];
                grouped[parsed.TitleSet] = list;
            }
            list.Add((parsed.Part, extents));
        }
        return await BuildDvdStreamAsync(source, grouped, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IsoResolvedStream?> ParseDvdFromIso9660Async(
        IIsoRandomAccessSource source, Iso9660Reader iso, CancellationToken cancellationToken)
    {
        var videoTs = await iso.FindChildAsync(iso.RootDir, "VIDEO_TS", cancellationToken).ConfigureAwait(false);
        if (videoTs is not { IsDirectory: true }) return null;
        var entries = await iso.ListDirectoryAsync(videoTs, cancellationToken).ConfigureAwait(false);
        var grouped = new Dictionary<string, List<(int Part, List<PhysicalExtent> Extents)>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory || entry.Extents.Count == 0 || ParseVtsVobName(entry.Name) is not { } parsed) continue;
            if (!grouped.TryGetValue(parsed.TitleSet, out var list))
            {
                list = [];
                grouped[parsed.TitleSet] = list;
            }
            list.Add((parsed.Part, entry.Extents));
        }
        return await BuildDvdStreamAsync(source, grouped, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IsoResolvedStream?> BuildDvdStreamAsync(
        IIsoRandomAccessSource source,
        Dictionary<string, List<(int Part, List<PhysicalExtent> Extents)>> grouped,
        CancellationToken cancellationToken)
    {
        if (grouped.Count == 0) return null;
        List<PhysicalExtent>? bestExtents = null;
        var bestSize = 0L;
        foreach (var parts in grouped.Values)
        {
            var ordered = parts.OrderBy(item => item.Part).SelectMany(item => item.Extents).ToList();
            var size = ordered.Sum(ext => ext.Length);
            if (size > bestSize)
            {
                bestSize = size;
                bestExtents = ordered;
            }
        }
        if (bestExtents is null) return null;
        var merged = MergeAndMapExtents(bestExtents, source.TotalSize);
        if (merged is null || merged.Value.TotalLength < MinMediaBytes) return null;
        if (!await VerifyUnencryptedVobAsync(source, merged.Value.Extents[0], cancellationToken).ConfigureAwait(false)) return null;
        return new IsoResolvedStream(merged.Value.Extents, merged.Value.TotalLength, "vob", "video/mpeg", null);
    }

    private static async Task<bool> VerifyUnencryptedVobAsync(
        IIsoRandomAccessSource source, IsoByteExtent firstExtent, CancellationToken cancellationToken)
    {
        var probeLen = (int)Math.Min(firstExtent.Length, 4096L);
        if (probeLen < 32) return false;
        var head = await source.ReadAtAsync(firstExtent.IsoOffset, probeLen, cancellationToken).ConfigureAwait(false);
        if (head.Length < 32) return false;
        if (head[0] != 0x00 || head[1] != 0x00 || head[2] != 0x01 || head[3] != 0xBA) return false;
        for (var offset = 0; offset + 20 <= head.Length; offset++)
        {
            if (head[offset] == 0x00 && head[offset + 1] == 0x00 && head[offset + 2] == 0x01)
            {
                var streamId = head[offset + 3];
                if (streamId is >= 0xC0 and <= 0xEF or 0xBD)
                {
                    var flags = head[offset + 6];
                    if ((flags & 0xC0) == 0x80 && (flags & 0x30) != 0) return false;
                    break;
                }
            }
        }
        return true;
    }

    // 区间合并

    private readonly record struct PhysicalExtent(long IsoOffset, long Length);

    private static (List<IsoByteExtent> Extents, long TotalLength)? MergeAndMapExtents(
        IReadOnlyList<PhysicalExtent> raw, long isoTotalSize)
    {
        if (raw.Count == 0) return null;
        var merged = new List<IsoByteExtent>();
        var virtualPos = 0L;
        foreach (var ext in raw)
        {
            if (ext.Length <= 0) continue;
            if (ext.IsoOffset < 0 || ext.IsoOffset > isoTotalSize || ext.Length > isoTotalSize - ext.IsoOffset) return null;
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (last.IsoOffset + last.Length == ext.IsoOffset)
                {
                    merged[^1] = last with { Length = last.Length + ext.Length };
                    virtualPos += ext.Length;
                    continue;
                }
            }
            merged.Add(new IsoByteExtent(virtualPos, ext.IsoOffset, ext.Length));
            virtualPos += ext.Length;
        }
        return merged.Count > 0 && virtualPos > 0 ? (merged, virtualPos) : null;
    }

    // ECMA-167 / OSTA UDF

    private readonly record struct UdfLocation(long Block, int PartRef);
    private sealed record UdfEntry(string Name, bool IsDirectory, UdfLocation Icb);

    private abstract record PartitionMapping
    {
        public sealed record Physical(long StartSector, long LengthSectors) : PartitionMapping;
        public sealed record Metadata(List<PhysicalExtent> Extents, int BlockSize) : PartitionMapping;
    }

    private sealed class UdfReader(
        IIsoRandomAccessSource source, int blockSize, List<PartitionMapping> partitions, UdfLocation rootIcb)
    {
        public UdfLocation RootIcb { get; } = rootIcb;

        public static async Task<UdfReader?> OpenAsync(IIsoRandomAccessSource source, CancellationToken cancellationToken)
        {
            var totalSectors = source.TotalSize / SectorSize;
            var candidates = new List<long>(3);
            if (totalSectors > 256) candidates.Add(256);
            if (totalSectors > 1) candidates.Add(totalSectors - 1);
            if (totalSectors > 256) candidates.Add(totalSectors - 256);

            long mainLoc = -1, reserveLoc = -1;
            int mainLen = 0, reserveLen = 0;
            foreach (var sector in candidates)
            {
                var buf = await source.ReadAtAsync(sector * SectorSize, SectorSize, cancellationToken).ConfigureAwait(false);
                if (buf.Length < 32) continue;
                if (ReadU16LE(buf, 0) == 2 && VerifyTagChecksum(buf, 0))
                {
                    mainLen = (int)ReadU32LE(buf, 16);
                    mainLoc = ReadU32LE(buf, 20);
                    reserveLen = (int)ReadU32LE(buf, 24);
                    reserveLoc = ReadU32LE(buf, 28);
                    break;
                }
            }
            if (mainLoc < 0 || mainLen <= 0) return null;
            return await ParseVdsAsync(source, mainLoc, mainLen, cancellationToken).ConfigureAwait(false)
                ?? (reserveLoc >= 0 && reserveLen > 0
                    ? await ParseVdsAsync(source, reserveLoc, reserveLen, cancellationToken).ConfigureAwait(false)
                    : null);
        }

        private static async Task<UdfReader?> ParseVdsAsync(
            IIsoRandomAccessSource source, long vdsStartSector, int vdsByteLen, CancellationToken cancellationToken)
        {
            var readLen = Math.Min(vdsByteLen, MaxVdsBytes);
            var vds = await source.ReadAtAsync(vdsStartSector * SectorSize, readLen, cancellationToken).ConfigureAwait(false);
            if (vds.Length < SectorSize) return null;

            var physicalByNumber = new Dictionary<int, (long Start, long Length)>();
            var logicalBlockSize = SectorSize;
            UdfLocation? fsdLocation = null;
            byte[]? partitionMapsBytes = null;
            var numPartitionMaps = 0;

            for (var off = 0; off + SectorSize <= vds.Length; off += SectorSize)
            {
                var tagId = ReadU16LE(vds, off);
                if (tagId == 8) break;
                if (!VerifyTagChecksum(vds, off)) continue;
                if (tagId == 5)
                {
                    var partNum = ReadU16LE(vds, off + 22);
                    var partStart = (long)ReadU32LE(vds, off + 188);
                    var partLen = (long)ReadU32LE(vds, off + 192);
                    physicalByNumber[partNum] = (partStart, partLen);
                }
                else if (tagId == 6)
                {
                    var lbs = (int)ReadU32LE(vds, off + 212);
                    if (lbs is >= 512 and <= 65536 && (lbs & (lbs - 1)) == 0) logicalBlockSize = lbs;
                    var fsdBlock = (long)ReadU32LE(vds, off + 248 + 4);
                    var fsdPartRef = ReadU16LE(vds, off + 248 + 8);
                    fsdLocation = new UdfLocation(fsdBlock, fsdPartRef);
                    var mapTableLen = (int)ReadU32LE(vds, off + 264);
                    numPartitionMaps = (int)ReadU32LE(vds, off + 268);
                    if (mapTableLen > 0 && off + 440 + mapTableLen <= vds.Length)
                    {
                        partitionMapsBytes = vds[(off + 440)..(off + 440 + mapTableLen)];
                    }
                }
            }

            if (fsdLocation is not { } fsdLoc || partitionMapsBytes is null) return null;
            var resolvedMaps = new List<PartitionMapping>();
            var mapOff = 0;
            for (var i = 0; i < numPartitionMaps; i++)
            {
                if (mapOff + 2 > partitionMapsBytes.Length) break;
                var mapType = partitionMapsBytes[mapOff];
                var mapLen = partitionMapsBytes[mapOff + 1];
                if (mapLen < 2 || mapOff + mapLen > partitionMapsBytes.Length) break;

                if (mapType == 1)
                {
                    var partNum = ReadU16LE(partitionMapsBytes, mapOff + 4);
                    if (!physicalByNumber.TryGetValue(partNum, out var phys)) return null;
                    resolvedMaps.Add(new PartitionMapping.Physical(phys.Start, phys.Length));
                }
                else if (mapType == 2)
                {
                    var ident = Encoding.ASCII.GetString(partitionMapsBytes, mapOff + 5, 23).TrimEnd('\0');
                    var partNum = ReadU16LE(partitionMapsBytes, mapOff + 38);
                    if (!physicalByNumber.TryGetValue(partNum, out var phys)) return null;
                    if (ident.StartsWith("*UDF Metadata Partition", StringComparison.Ordinal))
                    {
                        var metaLoc = (long)ReadU32LE(partitionMapsBytes, mapOff + 40);
                        var mirrorLoc = (long)ReadU32LE(partitionMapsBytes, mapOff + 44);
                        var temp = new UdfReader(
                            source, logicalBlockSize, [new PartitionMapping.Physical(phys.Start, phys.Length)], default);
                        var metaExtents = await temp.ResolveFileExtentsAsync(new UdfLocation(metaLoc, 0), cancellationToken).ConfigureAwait(false);
                        if (metaExtents is null || metaExtents.Count == 0)
                        {
                            metaExtents = await temp.ResolveFileExtentsAsync(new UdfLocation(mirrorLoc, 0), cancellationToken).ConfigureAwait(false);
                        }
                        if (metaExtents is null || metaExtents.Count == 0) return null;
                        resolvedMaps.Add(new PartitionMapping.Metadata(metaExtents, logicalBlockSize));
                    }
                    else
                    {
                        resolvedMaps.Add(new PartitionMapping.Physical(phys.Start, phys.Length));
                    }
                }
                else
                {
                    return null;
                }
                mapOff += mapLen;
            }

            if (resolvedMaps.Count == 0) return null;
            var bootstrap = new UdfReader(source, logicalBlockSize, resolvedMaps, default);
            var fsdSector = await bootstrap.ReadBlockAsync(fsdLoc, cancellationToken).ConfigureAwait(false);
            if (fsdSector is null || ReadU16LE(fsdSector, 0) != 256 || !VerifyTagChecksum(fsdSector, 0)) return null;
            var rootBlock = (long)ReadU32LE(fsdSector, 400 + 4);
            var rootPartRef = ReadU16LE(fsdSector, 400 + 8);
            return new UdfReader(source, logicalBlockSize, resolvedMaps, new UdfLocation(rootBlock, rootPartRef));
        }

        private long? ResolveBlockOffset(UdfLocation loc)
        {
            if (loc.PartRef < 0 || loc.PartRef >= partitions.Count) return null;
            return partitions[loc.PartRef] switch
            {
                PartitionMapping.Physical phys => loc.Block >= 0 && loc.Block < phys.LengthSectors
                    ? (phys.StartSector + loc.Block) * blockSize
                    : null,
                PartitionMapping.Metadata meta => ResolveMetadataOffset(meta, loc.Block),
                _ => null
            };
        }

        private static long? ResolveMetadataOffset(PartitionMapping.Metadata meta, long block)
        {
            var remaining = block * meta.BlockSize;
            foreach (var ext in meta.Extents)
            {
                if (remaining < ext.Length) return ext.IsoOffset + remaining;
                remaining -= ext.Length;
            }
            return null;
        }

        private List<PhysicalExtent>? MapRangeToPhysical(UdfLocation loc, long byteLength)
        {
            if (byteLength <= 0) return [];
            if (loc.PartRef < 0 || loc.PartRef >= partitions.Count) return null;
            switch (partitions[loc.PartRef])
            {
                case PartitionMapping.Physical phys:
                    return [new PhysicalExtent((phys.StartSector + loc.Block) * blockSize, byteLength)];
                case PartitionMapping.Metadata meta:
                    var result = new List<PhysicalExtent>();
                    var skip = loc.Block * meta.BlockSize;
                    var left = byteLength;
                    foreach (var ext in meta.Extents)
                    {
                        if (skip >= ext.Length)
                        {
                            skip -= ext.Length;
                            continue;
                        }
                        var take = Math.Min(left, ext.Length - skip);
                        result.Add(new PhysicalExtent(ext.IsoOffset + skip, take));
                        skip = 0;
                        left -= take;
                        if (left <= 0) break;
                    }
                    return left > 0 ? null : result;
                default:
                    return null;
            }
        }

        private async Task<byte[]?> ReadBlockAsync(UdfLocation loc, CancellationToken cancellationToken)
        {
            if (ResolveBlockOffset(loc) is not { } offset) return null;
            var bytes = await source.ReadAtAsync(offset, blockSize, cancellationToken).ConfigureAwait(false);
            return bytes.Length >= blockSize ? bytes : null;
        }

        private sealed record ParsedFileEntry(long InfoLength, int AdType, byte[]? InlineData, List<PhysicalExtent> Extents);

        private async Task<ParsedFileEntry?> ParseFileEntryAsync(UdfLocation icb, CancellationToken cancellationToken)
        {
            var sector = await ReadBlockAsync(icb, cancellationToken).ConfigureAwait(false);
            if (sector is null || !VerifyTagChecksum(sector, 0)) return null;
            var tagId = ReadU16LE(sector, 0);
            int fixedSize, lEaOffset, lAdOffset;
            if (tagId == 261)
            {
                fixedSize = 176; lEaOffset = 168; lAdOffset = 172;
            }
            else if (tagId == 266)
            {
                fixedSize = 216; lEaOffset = 208; lAdOffset = 212;
            }
            else
            {
                return null;
            }
            var icbFlags = ReadU16LE(sector, 16 + 18);
            var adType = icbFlags & 0x07;
            var infoLengthU64 = BinaryPrimitives.ReadUInt64LittleEndian(sector.AsSpan(56, 8));
            if (infoLengthU64 > long.MaxValue) return null;
            var infoLength = (long)infoLengthU64;
            var lEa = (int)ReadU32LE(sector, lEaOffset);
            var lAd = (int)ReadU32LE(sector, lAdOffset);
            var adStart = fixedSize + lEa;
            if (lEa < 0 || lAd < 0 || adStart + lAd > sector.Length) return null;

            if (adType == 3)
            {
                var len = (int)Math.Max(0, Math.Min(infoLength, lAd));
                return new ParsedFileEntry(infoLength, adType, sector[adStart..(adStart + len)], []);
            }

            var collected = new List<PhysicalExtent>();
            var remainingInfo = infoLength;
            var currentBuf = sector;
            var curOff = adStart;
            var curEnd = adStart + lAd;
            var curPartRef = icb.PartRef;
            var chainCount = 0;

            while (remainingInfo > 0 && chainCount < MaxChainExtents)
            {
                UdfLocation? chainedNext = null;
                if (adType == 0)
                {
                    while (curOff + 8 <= curEnd && remainingInfo > 0)
                    {
                        var rawLen = ReadU32LE(currentBuf, curOff);
                        var extType = (int)((rawLen >> 30) & 0x03);
                        var extLen = (long)(rawLen & 0x3FFFFFFF);
                        var extPos = (long)ReadU32LE(currentBuf, curOff + 4);
                        curOff += 8;
                        if (extLen == 0) break;
                        if (extType == 3) { chainedNext = new UdfLocation(extPos, curPartRef); break; }
                        if (extType == 0)
                        {
                            var take = Math.Min(extLen, remainingInfo);
                            var mapped = MapRangeToPhysical(new UdfLocation(extPos, curPartRef), take);
                            if (mapped is null) return null;
                            collected.AddRange(mapped);
                            remainingInfo -= take;
                        }
                    }
                }
                else if (adType == 1)
                {
                    while (curOff + 16 <= curEnd && remainingInfo > 0)
                    {
                        var rawLen = ReadU32LE(currentBuf, curOff);
                        var extType = (int)((rawLen >> 30) & 0x03);
                        var extLen = (long)(rawLen & 0x3FFFFFFF);
                        var extBlock = (long)ReadU32LE(currentBuf, curOff + 4);
                        var extPartRef = ReadU16LE(currentBuf, curOff + 8);
                        curOff += 16;
                        if (extLen == 0) break;
                        if (extType == 3) { chainedNext = new UdfLocation(extBlock, extPartRef); break; }
                        if (extType == 0)
                        {
                            var take = Math.Min(extLen, remainingInfo);
                            var mapped = MapRangeToPhysical(new UdfLocation(extBlock, extPartRef), take);
                            if (mapped is null) return null;
                            collected.AddRange(mapped);
                            remainingInfo -= take;
                        }
                    }
                }
                else if (adType == 2)
                {
                    while (curOff + 20 <= curEnd && remainingInfo > 0)
                    {
                        var rawLen = ReadU32LE(currentBuf, curOff);
                        var extType = (int)((rawLen >> 30) & 0x03);
                        var extLen = (long)(rawLen & 0x3FFFFFFF);
                        var extBlock = (long)ReadU32LE(currentBuf, curOff + 12);
                        var extPartRef = ReadU16LE(currentBuf, curOff + 16);
                        curOff += 20;
                        if (extLen == 0) break;
                        if (extType == 3) { chainedNext = new UdfLocation(extBlock, extPartRef); break; }
                        if (extType == 0)
                        {
                            var take = Math.Min(extLen, remainingInfo);
                            var mapped = MapRangeToPhysical(new UdfLocation(extBlock, extPartRef), take);
                            if (mapped is null) return null;
                            collected.AddRange(mapped);
                            remainingInfo -= take;
                        }
                    }
                }
                else
                {
                    return null;
                }

                if (chainedNext is { } nextLoc)
                {
                    chainCount++;
                    var nextSector = await ReadBlockAsync(nextLoc, cancellationToken).ConfigureAwait(false);
                    if (nextSector is null || ReadU16LE(nextSector, 0) != 258 || !VerifyTagChecksum(nextSector, 0)) break;
                    var nextLen = (int)ReadU32LE(nextSector, 20);
                    if (nextLen <= 0 || 24 + nextLen > nextSector.Length) break;
                    currentBuf = nextSector;
                    curOff = 24;
                    curEnd = 24 + nextLen;
                    curPartRef = nextLoc.PartRef;
                }
                else
                {
                    break;
                }
            }

            return new ParsedFileEntry(infoLength, adType, null, collected);
        }

        public async Task<List<PhysicalExtent>?> ResolveFileExtentsAsync(UdfLocation icb, CancellationToken cancellationToken)
        {
            var fe = await ParseFileEntryAsync(icb, cancellationToken).ConfigureAwait(false);
            return fe is null || fe.AdType == 3 ? null : fe.Extents;
        }

        public async Task<byte[]?> ReadFileBytesAsync(UdfLocation icb, int maxBytes, CancellationToken cancellationToken)
        {
            var fe = await ParseFileEntryAsync(icb, cancellationToken).ConfigureAwait(false);
            if (fe is null || fe.InfoLength <= 0 || fe.InfoLength > maxBytes) return null;
            if (fe.InlineData is not null) return fe.InlineData;
            var output = new byte[fe.InfoLength];
            var written = 0;
            foreach (var ext in fe.Extents)
            {
                var toRead = (int)Math.Min(ext.Length, output.Length - written);
                if (toRead <= 0) break;
                var chunk = await source.ReadAtAsync(ext.IsoOffset, toRead, cancellationToken).ConfigureAwait(false);
                if (chunk.Length < toRead) return null;
                Buffer.BlockCopy(chunk, 0, output, written, toRead);
                written += toRead;
            }
            return written == output.Length ? output : null;
        }

        public async Task<List<UdfEntry>> ListDirectoryAsync(UdfLocation dirIcb, CancellationToken cancellationToken)
        {
            var bytes = await ReadFileBytesAsync(dirIcb, MaxDirBytes, cancellationToken).ConfigureAwait(false);
            if (bytes is null) return [];
            var entries = new List<UdfEntry>();
            var pos = 0;
            while (pos + 38 <= bytes.Length)
            {
                if (ReadU16LE(bytes, pos) != 257 || !VerifyTagChecksum(bytes, pos)) break;
                var characteristics = bytes[pos + 18];
                var lFi = bytes[pos + 19];
                var icbBlock = (long)ReadU32LE(bytes, pos + 20 + 4);
                var icbPartRef = ReadU16LE(bytes, pos + 20 + 8);
                var lIu = ReadU16LE(bytes, pos + 36);
                var nameStart = pos + 38 + lIu;
                var nameEnd = nameStart + lFi;
                if (nameEnd > bytes.Length) break;
                var totalLen = ((38 + lIu + lFi + 3) / 4) * 4;
                var isDeleted = (characteristics & 0x04) != 0;
                var isParent = (characteristics & 0x08) != 0;
                var isDir = (characteristics & 0x02) != 0;
                if (!isDeleted && !isParent && lFi > 0)
                {
                    var name = DecodeOstaCompressedUnicode(bytes, nameStart, lFi);
                    if (name.Length > 0) entries.Add(new UdfEntry(name, isDir, new UdfLocation(icbBlock, icbPartRef)));
                }
                pos += totalLen;
            }
            return entries;
        }

        public async Task<UdfEntry?> FindChildAsync(UdfLocation dirIcb, string targetName, CancellationToken cancellationToken) =>
            (await ListDirectoryAsync(dirIcb, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(entry => entry.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
    }

    // ISO-9660

    private sealed record Iso9660Entry(string Name, bool IsDirectory, List<PhysicalExtent> Extents);

    private sealed class Iso9660Reader(IIsoRandomAccessSource source, int blockSize, Iso9660Entry rootDir)
    {
        public Iso9660Entry RootDir { get; } = rootDir;

        public static async Task<Iso9660Reader?> OpenAsync(IIsoRandomAccessSource source, CancellationToken cancellationToken)
        {
            var pvd = await source.ReadAtAsync(16L * SectorSize, SectorSize, cancellationToken).ConfigureAwait(false);
            if (pvd.Length < 190 || pvd[0] != 0x01 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") return null;
            var rawBlockSize = ReadU16LE(pvd, 128);
            var blockSize = rawBlockSize is >= 512 and <= 65536 ? rawBlockSize : SectorSize;
            var rootRecLen = pvd[156];
            if (rootRecLen < 34 || 156 + rootRecLen > pvd.Length) return null;
            var rootLba = (long)ReadU32LE(pvd, 156 + 2);
            var rootLen = (long)ReadU32LE(pvd, 156 + 10);
            var root = new Iso9660Entry("", true, [new PhysicalExtent(rootLba * blockSize, rootLen)]);
            return new Iso9660Reader(source, blockSize, root);
        }

        public async Task<List<Iso9660Entry>> ListDirectoryAsync(Iso9660Entry dir, CancellationToken cancellationToken)
        {
            if (dir.Extents.Count == 0) return [];
            var ext = dir.Extents[0];
            var dirLen = (int)Math.Min(ext.Length, MaxDirBytes);
            if (dirLen <= 0) return [];
            var bytes = await source.ReadAtAsync(ext.IsoOffset, dirLen, cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0) return [];

            var order = new List<string>();
            var buckets = new Dictionary<string, (bool IsDir, List<PhysicalExtent> Extents)>(StringComparer.Ordinal);
            var pos = 0;
            while (pos < bytes.Length)
            {
                var recLen = bytes[pos];
                if (recLen == 0)
                {
                    var nextSector = ((pos / blockSize) + 1) * blockSize;
                    if (nextSector <= pos) break;
                    pos = nextSector;
                    continue;
                }
                if (recLen < 34 || pos + recLen > bytes.Length) break;
                var lba = (long)ReadU32LE(bytes, pos + 2);
                var dataLen = (long)ReadU32LE(bytes, pos + 10);
                var flags = bytes[pos + 25];
                var idLen = bytes[pos + 32];
                if (idLen > 0 && pos + 33 + idLen <= pos + recLen)
                {
                    var isSpecial = idLen == 1 && bytes[pos + 33] is 0x00 or 0x01;
                    if (!isSpecial)
                    {
                        var rawName = Encoding.ASCII.GetString(bytes, pos + 33, idLen).Split(';', 2)[0];
                        var isDir = (flags & 0x02) != 0;
                        if (rawName.Length > 0)
                        {
                            var key = rawName.ToUpperInvariant();
                            if (!buckets.TryGetValue(key, out var bucket))
                            {
                                order.Add(key);
                                bucket = (isDir, []);
                                buckets[key] = bucket;
                            }
                            bucket.Extents.Add(new PhysicalExtent(lba * blockSize, dataLen));
                        }
                    }
                }
                pos += recLen;
            }
            return [.. order.Select(key => new Iso9660Entry(key, buckets[key].IsDir, buckets[key].Extents))];
        }

        public async Task<Iso9660Entry?> FindChildAsync(Iso9660Entry dir, string targetName, CancellationToken cancellationToken) =>
            (await ListDirectoryAsync(dir, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(entry => entry.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
    }

    // 字节序与编码工具

    private static bool VerifyTagChecksum(byte[] buf, int offset)
    {
        if (offset + 16 > buf.Length) return false;
        var sum = 0;
        for (var i = 0; i < 16; i++)
        {
            if (i != 4) sum += buf[offset + i];
        }
        return (sum & 0xFF) == buf[offset + 4];
    }

    private static string DecodeOstaCompressedUnicode(byte[] buf, int offset, int length)
    {
        if (length <= 1 || offset + length > buf.Length) return "";
        return buf[offset] switch
        {
            8 => Encoding.Latin1.GetString(buf, offset + 1, length - 1),
            16 => Encoding.BigEndianUnicode.GetString(buf, offset + 1, (length - 1) & ~1),
            _ => ""
        };
    }

    private static int ReadU16LE(byte[] buf, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset, 2));
    private static uint ReadU32LE(byte[] buf, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset, 4));
}
