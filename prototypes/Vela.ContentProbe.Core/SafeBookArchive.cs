using System.IO.Compression;

namespace Vela.ContentProbe;

/// <summary>只在归档内部读取有界资源，不解压到磁盘；一个对象对应固定的文件版本。</summary>
public sealed class SafeBookArchive : IAsyncDisposable
{
    /// <summary>本会话持有的 ZIP 目录和底层只读流，DisposeAsync 时关闭。</summary>
    private readonly ZipArchive _archive;
    /// <summary>已安全验证的文件条目，路径区分大小写以遵循归档和 URI 语义。</summary>
    private readonly IReadOnlyDictionary<string, ZipArchiveEntry> _resources;
    /// <summary>串行化 ZipArchive 的读取与释放，避免它的共享流被并发 seek。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>是否已关闭，所有资源访问都在持有 gate 时检查。</summary>
    private bool _disposed;

    /// <summary>验证归档目录与全书解压预算；失败时关闭 archive 并传播原错误。</summary>
    /// <param name="archive">已通过目录边界预检的只读 ZIP 对象，所有权交给本对象。</param>
    /// <param name="expectedCount">EOCD/ZIP64 声明且已验证的条目数。</param>
    private SafeBookArchive(ZipArchive archive, int expectedCount)
    {
        _archive = archive;
        try
        {
            if (archive.Entries.Count != expectedCount) throw new InvalidDataException("归档实际目录数量与结束目录不一致。");
            var resources = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                var name = BookPath.Validate(entry.FullName);
                if (!names.Add(name)) throw new InvalidDataException("归档包含重复路径。");
                if (entry.Length is < 0 or > BookLimits.MaxResourceBytes)
                    throw new InvalidDataException("归档单资源超过 32 MiB。");
                total = checked(total + entry.Length);
                if (total > BookLimits.MaxBookBytes) throw new InvalidDataException("归档总解压量超过 512 MiB。");
                // 归档不落盘，符号链接也不能被当作普通正文或图像使用。
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException("书籍归档不接受符号链接。");
                if (!name.EndsWith('/')) resources.Add(name, entry);
            }
            _resources = resources;
        }
        catch { archive.Dispose(); throw; }
    }

    /// <summary>当前书内可读取的文件名称快照，不包含目录。</summary>
    public IReadOnlyCollection<string> Paths => _resources.Keys.ToArray();

    /// <summary>异步打开本机只读书籍；FileShare.Read 阻止打开期间被替换或修改。</summary>
    /// <param name="path">已有本机文件绝对路径，不支持 UNC。</param>
    /// <param name="cancellationToken">打开/目录检查取消信号；取消时不保留流。</param>
    /// <returns>持有该文件的安全归档；路径、目录、限制失败抛异常。</returns>
    public static async Task<SafeBookArchive> OpenFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(path) || new Uri(Path.GetFullPath(path)).IsUnc)
            throw new ArgumentException("书籍必须位于本机绝对路径。", nameof(path));
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                var result = Open(stream);
                if (!cancellationToken.IsCancellationRequested) return result;
                result.DisposeAsync().AsTask().GetAwaiter().GetResult();
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("取消检查状态不一致。");
            }
            catch { stream.Dispose(); throw; }
        }, cancellationToken);
    }

    /// <summary>打开可定位归档流；主要用于内存夹具及已下载固定版本文件。</summary>
    /// <param name="stream">只读/可定位流，成功时本对象取得所有权；失败时也会关闭。</param>
    /// <returns>完成目录安全检查的归档对象，调用者负责异步释放。</returns>
    public static SafeBookArchive Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            var count = ArchiveEnvelope.Validate(stream);
            return new SafeBookArchive(new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false), count);
        }
        catch { stream.Dispose(); throw; }
    }

    /// <summary>按精确资源名异步读取，实际长度和 CRC 都必须与 ZIP 目录匹配。</summary>
    /// <param name="path">归档内文件路径，不接受目录、外部路径或未验证名称。</param>
    /// <param name="cancellationToken">排队与解压读取的取消信号。</param>
    /// <returns>完整未压缩字节；未读完、超额、CRC 错误、取消或已释放均抛异常。</returns>
    public async Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        BookPath.Validate(path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_resources.TryGetValue(path, out var entry)) throw new FileNotFoundException("书籍资源不存在。");
            // 解压及 CRC 是 CPU 工作，不能因流的 ReadAsync 同步完成而落在 WinUI 线程。
            return await Task.Run(async () =>
            {
                var bytes = new byte[checked((int)entry.Length)];
                using var input = entry.Open();
                await input.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                var extra = new byte[1];
                if (await input.ReadAsync(extra, cancellationToken).ConfigureAwait(false) != 0)
                    throw new InvalidDataException("书籍资源实际内容超过目录声明大小。");
                cancellationToken.ThrowIfCancellationRequested();
                if (ZipCrc32.Compute(bytes) != entry.Crc32) throw new InvalidDataException("书籍资源 CRC 校验失败。");
                return bytes;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>等待当前读取结束后释放目录和文件流；可重复调用。</summary>
    /// <returns>底层资源已经释放时完成；不会把正在读取的流中途关闭。</returns>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            _archive.Dispose();
        }
        finally { _gate.Release(); }
    }
}
