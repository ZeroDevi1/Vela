namespace Vela.ContentProbe;

/// <summary>ZIP 使用的 IEEE CRC-32；同时校验本地资源和远程分段解压结果。</summary>
public static class ZipCrc32
{
    /// <summary>反射多项式 0xEDB88320 的查表数据，仅初始化一次。</summary>
    private static readonly uint[] Table = CreateTable();

    /// <summary>计算未压缩资源 CRC，不分配与输入等大的额外内存。</summary>
    /// <param name="bytes">完整未压缩字节；允许空资源。</param>
    /// <returns>与 ZIP central directory 中 CRC 字段直接比较的无符号值。</returns>
    public static uint Compute(ReadOnlySpan<byte> bytes)
    {
        var value = uint.MaxValue;
        foreach (var current in bytes) value = Table[(byte)(value ^ current)] ^ (value >> 8);
        return ~value;
    }

    /// <summary>生成 IEEE CRC 表；固定多项式不能替换为硬件 CRC32C 的不同多项式。</summary>
    /// <returns>256 个不可变使用的查表项。</returns>
    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320U ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }
}
