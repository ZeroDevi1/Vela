using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Data;

/// <summary>
/// 远程图片的磁盘缓存与下载（三级缓存中的后两级；已解码位图的内存缓存在界面层）。
/// 缓存键是完整 URL：服务器图片地址带 tag（内容变化时 tag 变化）且不含访问 token，可以长期缓存。
/// 同一地址的并发请求合并为一次下载；服务器明确没有这张图（4xx）时短期记住，避免无图条目每次滚动都重新请求。
/// 磁盘占用累计维护，超出上限时按最后访问时间从旧到新淘汰到上限的 80%。线程安全。
/// </summary>
public sealed class ImageCache
{
    /// <summary>可选的磁盘缓存上限（字节）：256 MB – 2 GB。</summary>
    public static IReadOnlyList<long> DiskLimitOptions { get; } = [256L << 20, 512L << 20, 1024L << 20, 2048L << 20];

    private const string DiskLimitKey = "imageCache.diskLimit";
    private const long DefaultDiskLimit = 512L << 20;
    /// <summary>负缓存有效期：条目补图后最多等这么久就会重新请求。</summary>
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(10);
    /// <summary>读取命中时刷新访问时间的最小间隔，减少磁盘写入。</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromDays(1);
    /// <summary>单次预取上限，避免一次排入过多下载挤占前台请求。</summary>
    private const int PrefetchLimit = 40;

    private readonly string _directory;
    private readonly PreferencesStore _preferences;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Lock _inFlightGate = new();
    private readonly Dictionary<Uri, InFlightFetch> _inFlight = [];
    private readonly ConcurrentDictionary<Uri, DateTimeOffset> _failures = new();
    /// <summary>限制同时下载数，滚动大网格时不占满连接。</summary>
    private readonly SemaphoreSlim _downloads = new(6);
    private readonly Lock _sizeGate = new();
    /// <summary>磁盘缓存累计大小；null 表示尚未统计（首次需要时扫描一次目录）。受 <see cref="_sizeGate"/> 保护。</summary>
    private long? _diskSize;

    private enum FetchStatus
    {
        Loaded,
        /// <summary>服务器没有该图，可短期记住。</summary>
        Missing,
        /// <summary>网络错误等暂时性失败，恢复后可立即重试。</summary>
        Failed
    }

    private readonly record struct Fetch(FetchStatus Status, string? Path);

    /// <summary>同一地址的共享下载任务：多个调用方复用同一请求，所有等待方都取消时立即终止排队与网络下载。</summary>
    private sealed class InFlightFetch
    {
        public CancellationTokenSource Cts { get; } = new();
        public Task<Fetch> Task { get; set; } = null!;
        public int Waiters;
        public bool Finished;
    }

    /// <param name="directory">缓存目录（绝对路径）。</param>
    /// <param name="handler">HTTP 测试桩；null 时使用独立的连接池（不带 Cookie 与鉴权头）。</param>
    public ImageCache(string directory, PreferencesStore preferences, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _directory = directory;
        _preferences = preferences;
        _time = time ?? TimeProvider.System;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    /// <summary>磁盘缓存上限（字节），默认 512 MB；修改后下次写入时按新上限淘汰。</summary>
    public long DiskLimit
    {
        get => _preferences.Get(DiskLimitKey, 0L) is > 0 and var stored ? stored : DefaultDiskLimit;
        set => _preferences.Set(DiskLimitKey, value);
    }

    /// <summary>取图片的本地文件路径：磁盘命中直接返回，否则下载后返回。</summary>
    /// <returns>失败（404、网络错误）时为 null，由调用方显示占位。</returns>
    public Task<string?> FileAsync(Uri url) => FileAsync(url, CancellationToken.None);

    /// <summary>取图片的本地文件路径：磁盘探测在后台执行，等待并发通道与下载期间支持取消。</summary>
    /// <returns>失败（404、网络错误）时为 null，由调用方显示占位。</returns>
    public async Task<string?> FileAsync(Uri url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_failures.TryGetValue(url, out var failedAt))
        {
            if (_time.GetUtcNow() - failedAt < FailureLifetime) return null;
            _failures.TryRemove(url, out _);
        }
        InFlightFetch entry;
        lock (_inFlightGate)
        {
            if (!_inFlight.TryGetValue(url, out entry!))
            {
                entry = new InFlightFetch { Waiters = 1 };
                _inFlight[url] = entry;
                entry.Task = Task.Run(() => FetchAsync(url, entry));
            }
            else
            {
                entry.Waiters++;
            }
        }
        Fetch fetch;
        try
        {
            fetch = await entry.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_inFlightGate)
            {
                entry.Waiters--;
                if (entry.Waiters == 0)
                {
                    if (_inFlight.TryGetValue(url, out var current) && ReferenceEquals(current, entry)) _inFlight.Remove(url);
                    if (!entry.Finished) entry.Cts.Cancel();
                    else entry.Cts.Dispose();
                }
            }
        }
        if (fetch.Status == FetchStatus.Missing) _failures[url] = _time.GetUtcNow();
        return fetch.Path;
    }

    /// <summary>低优先级预取到磁盘；网格加载下一页后调用，滚动到时图片通常已就绪。不等待完成。</summary>
    public void Prefetch(IEnumerable<Uri> urls)
    {
        var pending = urls.Take(PrefetchLimit).ToList();
        if (pending.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var url in pending) await FileAsync(url).ConfigureAwait(false);
        });
    }

    /// <summary>启动后在后台调用一次：统计磁盘占用并按上限淘汰（例如上次运行后调小了上限）。</summary>
    public Task TrimAsync() => Task.Run(() =>
    {
        lock (_sizeGate)
        {
            _diskSize = Files().Sum(file => file.Length);
            if (_diskSize > DiskLimit) Trim();
        }
    });

    /// <summary>磁盘缓存占用（字节）。</summary>
    public Task<long> DiskUsageAsync() => Task.Run(() =>
    {
        lock (_sizeGate)
        {
            return _diskSize ??= Files().Sum(file => file.Length);
        }
    });

    /// <summary>清空磁盘缓存与负缓存。被占用而删不掉的文件留待下次淘汰。</summary>
    public Task RemoveAllAsync() => Task.Run(() =>
    {
        lock (_sizeGate)
        {
            foreach (var file in Files()) TryDelete(file);
            _diskSize = Files().Sum(file => file.Length);
        }
        _failures.Clear();
    });

    private async Task<Fetch> FetchAsync(Uri url, InFlightFetch entry)
    {
        var cancellationToken = entry.Cts.Token;
        try
        {
            var path = PathFor(url);
            if (File.Exists(path))
            {
                Touch(path);
                return new Fetch(FetchStatus.Loaded, path);
            }
            await _downloads.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (File.Exists(path))
                {
                    Touch(path);
                    return new Fetch(FetchStatus.Loaded, path);
                }
                using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is < 200 or >= 300) return new Fetch(status is >= 400 and < 500 ? FetchStatus.Missing : FetchStatus.Failed, null);
                var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                if (data.Length == 0) return new Fetch(FetchStatus.Missing, null);
                Directory.CreateDirectory(_directory);
                // 先写临时文件再改名：读取方不会看到写到一半的图片。
                var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporary, data, cancellationToken).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    throw;
                }
                DidWrite(data.Length);
                return new Fetch(FetchStatus.Loaded, path);
            }
            finally
            {
                _downloads.Release();
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return new Fetch(FetchStatus.Failed, null);
        }
        finally
        {
            lock (_inFlightGate)
            {
                entry.Finished = true;
                if (_inFlight.TryGetValue(url, out var current) && ReferenceEquals(current, entry)) _inFlight.Remove(url);
                if (entry.Waiters == 0) entry.Cts.Dispose();
            }
        }
    }

    private void DidWrite(long bytes)
    {
        lock (_sizeGate)
        {
            // 尚未统计过时不在这里扫描目录：启动时的 TrimAsync 会建立基准。
            if (_diskSize is not { } size) return;
            _diskSize = size + bytes;
            if (_diskSize > DiskLimit) Trim();
        }
    }

    /// <summary>按访问时间从旧到新删除，直到降到上限的 80%。调用方须持有 <see cref="_sizeGate"/>。</summary>
    private void Trim()
    {
        var entries = Files().OrderBy(file => file.LastWriteTimeUtc).ToList();
        var total = entries.Sum(file => file.Length);
        var target = DiskLimit * 8 / 10;
        foreach (var entry in entries)
        {
            if (total <= target) break;
            var length = entry.Length;
            if (TryDelete(entry)) total -= length;
        }
        _diskSize = total;
    }

    private IEnumerable<FileInfo> Files()
    {
        var directory = new DirectoryInfo(_directory);
        return directory.Exists ? directory.EnumerateFiles().Where(file => file.Extension != ".tmp") : [];
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string PathFor(Uri url) =>
        Path.Combine(_directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri))));

    /// <summary>读取命中时刷新修改时间，供淘汰判断；一天内只刷新一次。失败不影响读取。</summary>
    private void Touch(string path)
    {
        try
        {
            var now = _time.GetUtcNow().UtcDateTime;
            if (now - File.GetLastWriteTimeUtc(path) >= TouchInterval) File.SetLastWriteTimeUtc(path, now);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 文件正被读取或已被淘汰。
        }
    }
}
