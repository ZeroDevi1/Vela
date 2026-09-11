namespace Vela.ContentProbe;

/// <summary>源阅读器的资源上限，单位统一为字节；所有格式入口共享同一边界。</summary>
public static class BookLimits
{
    /// <summary>单书文件和单归档总解压量上限：512 MiB。</summary>
    public const long MaxBookBytes = 512L * 1024 * 1024;
    /// <summary>单个归档资源解压后上限：32 MiB。</summary>
    public const int MaxResourceBytes = 32 * 1024 * 1024;
    /// <summary>TXT 原始文件上限：16 MiB。</summary>
    public const int MaxTextBytes = 16 * 1024 * 1024;
    /// <summary>归档最大条目数，包含目录及非显示资源。</summary>
    public const int MaxEntries = 10_000;
    /// <summary>远程 ZIP central directory 最大长度：8 MiB。</summary>
    public const int MaxDirectoryBytes = 8 * 1024 * 1024;
    /// <summary>单次 Range 最大长度：33 MiB，可容纳单资源压缩数据及小量头部。</summary>
    public const int MaxRangeBytes = 33 * 1024 * 1024;
}
