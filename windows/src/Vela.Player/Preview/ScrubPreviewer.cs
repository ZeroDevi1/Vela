using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Vela.Player;

/// <summary>
/// 拖动进度条时的画面预览，完全在本地解码，不依赖服务器的 trickplay / BIF 预览图（做法与 macOS 版一致）。
/// 用一个独立的、始终暂停且不出声的 mpv 会话：定位到最近的关键帧，把缩小后的画面存成 JPEG，界面按路径显示。
/// 只支持可随机访问的直放地址；服务器转码的 HLS 需要另开一路低码率流，尚未提供（此时 <see cref="IsEnabled"/> 为 false）。
///
/// 请求按「最新优先」处理：拖动过程中只解码最后一次请求的位置，结果按时间桶缓存，来回拖动时直接命中。
/// 公开成员只在界面线程调用；解码在线程池上进行，结果经构造时给出的 <c>dispatch</c> 回到界面线程。
/// 预览会话在第一次请求时才创建，起播不因此多开一路连接。
/// </summary>
public sealed class ScrubPreviewer : IDisposable
{
    /// <summary>预览帧宽度（像素）。与 macOS 版相同；小窗显示宽度的两倍，够 200% 缩放下清晰。</summary>
    private const int PixelWidth = 480;
    /// <summary>缓存的帧数上限；超过后淘汰最早的。</summary>
    private const int CacheLimit = 120;
    /// <summary>时间桶（秒）：直放文件的关键帧间隔通常 2～5 秒，更细的粒度没有意义。</summary>
    private const int BucketSeconds = 2;
    /// <summary>等待片源打开的上限。远程大文件读取索引较慢。</summary>
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(15);
    /// <summary>等待一次定位完成的上限；超时则放弃这一帧。远程 STRM 大文件（如 8K/VR）拉取关键帧略慢，放宽至 8 秒。</summary>
    private static readonly TimeSpan SeekTimeout = TimeSpan.FromSeconds(8);

    /// <summary>持久化磁盘缓存上限（字节）；超出后按最久未用淘汰旧片源目录。</summary>
    private const long MaxDiskCacheBytes = 48L * 1024 * 1024;
    private const long TargetDiskCacheBytes = 36L * 1024 * 1024;
    private const int MaxDiskCacheDirs = 48;
    private const int MaxPriorityWarmNodes = 16;

    private readonly Action<Action> _dispatch;
    /// <summary>保护以下字段；解码线程与界面线程都会访问。</summary>
    private readonly Lock _gate = new();
    private Uri? _source;
    private IReadOnlyDictionary<string, string>? _httpHeaders;
    /// <summary>每次 <see cref="Configure"/> 递增；解码线程据此丢弃旧片源的结果。</summary>
    private int _generation;
    private double? _pendingTime;
    private readonly Queue<double> _warmQueue = new();
    private bool _workerRunning;
    private bool _disposed;
    private bool _idleReleasePending;
    private long _idleSince;
    private const int IdleReleaseMs = 30_000;
    /// <summary>时间桶 → 帧文件路径。</summary>
    private readonly Dictionary<int, string> _cache = [];
    private readonly Queue<int> _cacheOrder = new();
    /// <summary>当前片源的持久化帧缓存目录；退出时保留在磁盘供同片源复用。</summary>
    private string? _directory;

    /// <summary>由解码线程独占，空闲时可在持有 _gate 的情况下摘除。</summary>
    private MpvSession? _session;
    private int _sessionGeneration = -1;
    private bool _videoFormatChecked;
    private bool _usesCpuScale;

    /// <summary>预览专用 SDR 色彩映射配置：使用 gpu-next (libplacebo) 正确还原杜比视界 P5 IPTPQc2 与 HDR10/HLG。</summary>
    private static readonly IReadOnlyDictionary<string, string> ColorManagedPreviewOptions = new Dictionary<string, string>
    {
        ["vo"] = "gpu-next,gpu",
        ["target-trc"] = "srgb",
        ["target-prim"] = "bt.709",
        ["d3d11-output-csp"] = "srgb",
        ["target-colorspace-hint"] = "no",
        ["tone-mapping"] = "bt.2446a",
        ["hdr-compute-peak"] = "no"
    };

    /// <summary>拖动进行中；结束后迟到的解码结果只进缓存，不再显示。只在界面线程访问。</summary>
    private bool _active;

    /// <summary>最近一次生成的预览帧（JPEG 文件路径）；没有时为 null。</summary>
    public string? ImagePath { get; private set; }
    /// <summary><see cref="ImagePath"/> 对应的请求时间（秒）。</summary>
    public double? ImageTime { get; private set; }
    /// <summary>是否配置了预览源；未配置或片源打开失败后为 false，界面不显示预览框。</summary>
    public bool IsEnabled { get; private set; }

    /// <summary><see cref="ImagePath"/> 变化时在界面线程触发。</summary>
    public event Action? Changed;

    /// <param name="dispatch">把回调送到界面线程执行。</param>
    public ScrubPreviewer(Action<Action> dispatch) => _dispatch = dispatch;

    /// <summary>设置预览源；切换条目或码流时须重新调用。</summary>
    /// <param name="source">可随机访问的直放地址（地址可能带 token，不写入日志）；null 关闭预览。</param>
    /// <param name="httpHeaders">直放地址要求的 HTTP 请求头（例如 STRM / 115 的 User-Agent）。</param>
    /// <param name="cacheKey">稳定的片源缓存键（例如 itemId_sourceId），用于跨会话持久化复用 STRM 缩略图。</param>
    public void Configure(Uri? source, IReadOnlyDictionary<string, string>? httpHeaders = null, string? cacheKey = null)
    {
        lock (_gate)
        {
            _generation++;
            if (!_workerRunning) ReleaseSession(inBackground: true);
            _source = source;
            _httpHeaders = httpHeaders is { Count: > 0 } ? new Dictionary<string, string>(httpHeaders) : null;
            _pendingTime = null;
            _warmQueue.Clear();
            ResetMemoryCache();
            if (source is not null)
            {
                var stableKey = !string.IsNullOrWhiteSpace(cacheKey) ? cacheKey : StripQuery(source);
                _directory = Path.Combine(DiskCacheRoot, ComputeSourceHash(stableKey));
                Directory.CreateDirectory(_directory);
                try { Directory.SetLastWriteTimeUtc(_directory, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                HydrateExistingDiskFramesLocked(_directory);
            }
        }
        IsEnabled = source is not null;
        Clear();
    }

    /// <summary>在无服务器预览索引时，于后台温和预热指定关键节点（如起播点与章节起始点），拖动时自动让位。</summary>
    public void WarmPriorityNodes(IReadOnlyList<double> times)
    {
        if (!IsEnabled || times.Count == 0) return;
        bool shouldStart = false;
        lock (_gate)
        {
            if (_disposed || _source is null || _directory is null) return;
            _warmQueue.Clear();
            var seen = new HashSet<int>();
            foreach (var raw in times)
            {
                if (!double.IsFinite(raw) || raw < 0) continue;
                var bucket = Bucket(raw);
                if (_cache.ContainsKey(bucket) || !seen.Add(bucket)) continue;
                _warmQueue.Enqueue(raw);
                if (_warmQueue.Count >= MaxPriorityWarmNodes) break;
            }
            if (_warmQueue.Count > 0 && !_workerRunning)
            {
                _workerRunning = true;
                shouldStart = true;
            }
        }
        if (shouldStart) _ = Task.Run(Drain);
    }

    /// <summary>请求某个位置的预览。可高频调用，内部只处理最新一次。</summary>
    public void Request(double time)
    {
        if (!IsEnabled) return;
        time = Math.Max(0, time);
        _active = true;
        string? cached;
        lock (_gate)
        {
            if (_disposed || _source is null) return;
            if (!_cache.TryGetValue(Bucket(time), out cached))
            {
                _pendingTime = time;
                if (_workerRunning) return;
                _workerRunning = true;
            }
        }
        // 事件在锁外触发，避免订阅方回调进来时仍持有锁。
        if (cached is not null) Publish(cached, time);
        else _ = Task.Run(Drain);
    }

    /// <summary>拖动结束：清掉当前帧（保留缓存）。</summary>
    public void Clear()
    {
        _active = false;
        lock (_gate) _pendingTime = null;
        if (ImagePath is null) return;
        ImagePath = null;
        ImageTime = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _pendingTime = null;
            _warmQueue.Clear();
            if (!_workerRunning) ReleaseSession(inBackground: true);
            ResetMemoryCache();
        }
    }

    private static int Bucket(double time) => (int)time / BucketSeconds;

    private void Publish(string path, double time)
    {
        if (!_active) return;
        ImagePath = path;
        ImageTime = time;
        Changed?.Invoke();
    }

    /// <summary>调用方须持有 <see cref="_gate"/>。仅清空内存索引，保留磁盘缩略图缓存供跨会话复用。</summary>
    private void ResetMemoryCache()
    {
        _cache.Clear();
        _cacheOrder.Clear();
        _directory = null;
    }

    private static string DiskCacheRoot => Path.Combine(Path.GetTempPath(), "Vela", "preview-cache");

    private static string StripQuery(Uri uri) => uri.IsFile ? uri.LocalPath : uri.GetLeftPart(UriPartial.Path);

    private static string ComputeSourceHash(string raw)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    /// <summary>调用方须持有 <see cref="_gate"/>。从持久化目录预加载已有缩略图桶索引。</summary>
    private void HydrateExistingDiskFramesLocked(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.jpg"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (!int.TryParse(stem, out var bucket)) continue;
                var info = new FileInfo(file);
                if (!info.Exists || info.Length == 0) continue;
                if (_cache.TryAdd(bucket, file)) _cacheOrder.Enqueue(bucket);
                if (_cacheOrder.Count > CacheLimit) _cache.Remove(_cacheOrder.Dequeue());
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void PruneDiskCacheIfNeeded()
    {
        try
        {
            var root = DiskCacheRoot;
            if (!Directory.Exists(root)) return;
            var dirs = Directory.EnumerateDirectories(root)
                .Select(d => new DirectoryInfo(d))
                .ToList();
            long totalBytes = 0;
            var allFiles = new List<FileInfo>(256);
            foreach (var dir in dirs)
            {
                try
                {
                    foreach (var file in dir.EnumerateFiles("*.jpg"))
                    {
                        totalBytes += file.Length;
                        allFiles.Add(file);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (dirs.Count > MaxDiskCacheDirs)
            {
                foreach (var oldDir in dirs.OrderBy(d => d.LastWriteTimeUtc).Take(dirs.Count - MaxDiskCacheDirs))
                {
                    try { oldDir.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            if (totalBytes <= MaxDiskCacheBytes) return;
            foreach (var oldFile in allFiles.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (totalBytes <= TargetDiskCacheBytes) break;
                try
                {
                    var len = oldFile.Length;
                    oldFile.Delete();
                    totalBytes -= len;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // 解码线程

    /// <summary>循环处理最新的用户拖动请求，空闲时再温和预热 STRM 优先节点。</summary>
    private void Drain()
    {
        var decodedSincePrune = 0;
        while (true)
        {
            double time;
            bool isWarmNode = false;
            int generation;
            Uri source;
            IReadOnlyDictionary<string, string>? httpHeaders;
            string directory;
            lock (_gate)
            {
                if (_disposed || _source is null || _directory is null)
                {
                    _workerRunning = false;
                    ReleaseSession(inBackground: true);
                    return;
                }
                if (_pendingTime is { } pending)
                {
                    time = pending;
                    _pendingTime = null;
                }
                else
                {
                    double? warmNext = null;
                    while (_warmQueue.Count > 0)
                    {
                        var candidate = _warmQueue.Dequeue();
                        if (!_cache.ContainsKey(Bucket(candidate)))
                        {
                            warmNext = candidate;
                            break;
                        }
                    }
                    if (warmNext is null)
                    {
                        _workerRunning = false;
                        if (_sessionGeneration != _generation)
                        {
                            ReleaseSession(inBackground: true);
                        }
                        else if (_session is not null)
                        {
                            _idleSince = Environment.TickCount64;
                            if (!_idleReleasePending) _ = ReleaseWhenIdleAsync();
                        }
                        return;
                    }
                    time = warmNext.Value;
                    isWarmNode = true;
                }
                (generation, source, httpHeaders, directory) = (_generation, _source, _httpHeaders, _directory);
            }

            var path = Path.Combine(directory, $"{Bucket(time)}.jpg");
            bool decoded;
            try
            {
                decoded = Decode(source, httpHeaders, generation, time, path);
            }
            catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or IOException)
            {
                // 片源打不开或 mpv 不可用：本片源不再尝试，界面不显示预览框；不影响主播放。
                ReleaseSession();
                _dispatch(() =>
                {
                    lock (_gate)
                    {
                        if (generation != _generation) return;
                    }
                    IsEnabled = false;
                    Clear();
                });
                lock (_gate)
                {
                    if (generation != _generation) continue;
                    _pendingTime = null;
                    _warmQueue.Clear();
                    _workerRunning = false;
                    return;
                }
            }
            if (!decoded) continue;

            lock (_gate)
            {
                if (generation != _generation) continue;
                var bucket = Bucket(time);
                if (_cache.TryAdd(bucket, path)) _cacheOrder.Enqueue(bucket);
                if (_cacheOrder.Count > CacheLimit) _cache.Remove(_cacheOrder.Dequeue());
            }
            if (++decodedSincePrune >= 8)
            {
                decodedSincePrune = 0;
                PruneDiskCacheIfNeeded();
            }

            if (isWarmNode)
            {
                // 后台节点预热保持低节奏，让主播放优先占带宽。
                Thread.Sleep(250);
                continue;
            }
            // 解码期间用户可能已拖到别处：仍然展示这帧（比空白好），随后继续处理最新位置。
            _dispatch(() =>
            {
                lock (_gate)
                {
                    if (generation != _generation) return;
                }
                Publish(path, time);
            });
        }
    }

    /// <summary>定位到 <paramref name="time"/> 附近的关键帧并存为 <paramref name="path"/>。</summary>
    /// <returns>帧文件已写出为 true；定位超时或片源已更换为 false。</returns>
    /// <exception cref="InvalidOperationException">片源打不开或 mpv 命令失败。</exception>
    private bool Decode(Uri source, IReadOnlyDictionary<string, string>? httpHeaders, int generation, double time, string path)
    {
        if (_session is null || _sessionGeneration != generation)
        {
            ReleaseSession();
            MpvSession session;
            try
            {
                session = new MpvSession(ColorManagedPreviewOptions, lightweight: true);
            }
            catch (InvalidOperationException)
            {
                session = new MpvSession(lightweight: true);
            }
            _session = session;
            _sessionGeneration = generation;
            _videoFormatChecked = false;
            _usesCpuScale = false;
            // 只为取关键帧：不出声、不要字幕、软解保留完整杜比视界/HDR 侧数据给 gpu-next 渲染映射，定位只到关键帧。
            foreach (var (name, value) in new (string, string)[]
            {
                ("pause", "yes"), ("aid", "no"), ("sid", "no"), ("sub-auto", "no"), ("hwdec", "no"), ("hr-seek", "no"),
                ("screenshot-format", "jpg"), ("screenshot-jpeg-quality", "70"),
                // 预览会话始终暂停，只需定位点附近的数据；默认的预读会持续下载，与主播放抢带宽。
                ("cache", "no"), ("demuxer-readahead-secs", "0"), ("demuxer-max-bytes", "16MiB"), ("demuxer-max-back-bytes", "0")
            })
            {
                session.SetProperty(name, value);
            }
            if (httpHeaders is { Count: > 0 })
            {
                var userAgent = httpHeaders
                    .FirstOrDefault(header => header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)).Value;
                if (!string.IsNullOrEmpty(userAgent)) session.TrySetProperty("user-agent", userAgent);
                var extraHeaders = httpHeaders
                    .Where(header => !header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    .Select(header => $"{header.Key}: {header.Value}");
                var joined = string.Join(',', extraHeaders);
                if (!string.IsNullOrEmpty(joined)) session.TrySetProperty("http-header-fields", joined);
            }
            // 截图走 VO (libplacebo) 色彩管线而非 CPU swscale，确保杜比视界 P5 与 HDR10/HLG 颜色准确。
            session.TrySetProperty("screenshot-sw", "no");
            session.TrySetProperty("screenshot-tag-colorspace", "no");
            // 快速软解关键帧提取：仅解关键帧、跳环路滤波，最大化降低拖动预览延迟与 CPU 占用。
            session.TrySetProperty("vd-lavc-fast", "yes");
            session.TrySetProperty("vd-lavc-skiploopfilter", "nonkey");
            session.TrySetProperty("vd-lavc-skipframe", "nonkey");
            session.TrySetProperty("vd-lavc-threads", "2");
            session.Command("loadfile", source.IsFile ? source.LocalPath : source.AbsoluteUri);
            if (!WaitFor(session, MpvEvent.FileLoaded, OpenTimeout, generation)) throw new InvalidOperationException("预览片源打开超时。");
        }
        // 清掉上一次定位遗留的事件，避免把旧的「定位完成」当成这一次的。
        while (_session.NextEvent() is not null) { }
        _session.Command("seek", time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute+keyframes");
        if (!WaitFor(_session, MpvEvent.PlaybackRestart, SeekTimeout, generation)) return false;

        // 首次解出关键帧后按实际视频格式决定缩放策略：
        // 普通 SDR 可直接用前置 CPU vf=scale 提速；杜比视界 / HDR 跳过前置 vf=scale，避免破坏 RPU 侧数据，出图后缩放 JPEG。
        var scaledBeforeSeek = _usesCpuScale;
        if (!_videoFormatChecked)
        {
            _videoFormatChecked = true;
            var colormatrix = _session.TryGetText("video-params/colormatrix");
            var gamma = _session.TryGetText("video-params/gamma");
            var primaries = _session.TryGetText("video-params/primaries");
            var isHdrOrDovi =
                string.Equals(colormatrix, "dolbyvision", StringComparison.OrdinalIgnoreCase)
                || string.Equals(gamma, "pq", StringComparison.OrdinalIgnoreCase)
                || string.Equals(gamma, "hlg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(primaries, "bt.2020", StringComparison.OrdinalIgnoreCase);
            if (!isHdrOrDovi && _session.TrySetProperty("vf", $"scale={PixelWidth}:-2"))
            {
                _usesCpuScale = true;
            }
        }

        // 「video」：不含字幕与 OSD 的渲染帧（gpu-next 下经过 libplacebo 色彩映射且保留原画幅无黑边）。
        _session.Command("screenshot-to-file", path, "video");
        if (!File.Exists(path)) return false;
        if (!scaledBeforeSeek) DownscaleJpegIfNeeded(path, PixelWidth);
        return true;
    }

    /// <summary>将超过目标宽度的预览 JPEG 等比缩放到 <paramref name="maxWidth"/>，控制磁盘与界面解码开销。</summary>
    private static void DownscaleJpegIfNeeded(string path, int maxWidth)
    {
        try
        {
            var raw = File.ReadAllBytes(path);
            using var input = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(input.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(raw);
                writer.StoreAsync().GetAwaiter().GetResult();
                writer.DetachStream();
            }
            input.Seek(0);
            var decoder = BitmapDecoder.CreateAsync(input).GetAwaiter().GetResult();
            var srcWidth = (int)decoder.PixelWidth;
            var srcHeight = (int)decoder.PixelHeight;
            if (srcWidth <= maxWidth || srcWidth <= 0 || srcHeight <= 0) return;

            var dstWidth = (uint)maxWidth;
            var dstHeight = (uint)Math.Max(1, (int)Math.Round((double)srcHeight * maxWidth / srcWidth));
            var transform = new BitmapTransform
            {
                ScaledWidth = dstWidth,
                ScaledHeight = dstHeight,
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pixelData = decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).GetAwaiter().GetResult();
            var bytes = pixelData.DetachPixelData();

            using var output = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(0.75f, Windows.Foundation.PropertyType.Single)
            };
            var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, props).GetAwaiter().GetResult();
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, dstWidth, dstHeight, 96, 96, bytes);
            encoder.FlushAsync().GetAwaiter().GetResult();

            output.Seek(0);
            var encoded = new byte[output.Size];
            using (var reader = new DataReader(output.GetInputStreamAt(0)))
            {
                reader.LoadAsync((uint)encoded.Length).GetAwaiter().GetResult();
                reader.ReadBytes(encoded);
            }
            File.WriteAllBytes(path, encoded);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // 缩放失败时保留原图，不影响预览显示。
        }
    }

    /// <summary>轮询事件直到出现 <paramref name="eventId"/>；片源出错时抛出，超时或片源已更换时返回 false。</summary>
    private bool WaitFor(MpvSession session, int eventId, TimeSpan timeout, int generation)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation) return false;
            }
            while (session.NextEvent() is { } received)
            {
                if (received.Id == eventId) return true;
                if (received is { Id: MpvEvent.EndFile, EndFileReason: MpvEvent.ReasonError })
                {
                    throw new InvalidOperationException($"预览片源无法播放：{received.Error}。");
                }
            }
            Thread.Sleep(15);
        }
        return false;
    }

    // 连续拖动只维护一个延时任务。保留 JPEG 缓存，长时间不再抽帧时释放第二路 mpv 和网络连接。
    private async Task ReleaseWhenIdleAsync()
    {
        _idleReleasePending = true;
        var remaining = IdleReleaseMs;
        while (true)
        {
            await Task.Delay(remaining).ConfigureAwait(false);
            lock (_gate)
            {
                if (!_disposed && !_workerRunning && _session is not null)
                {
                    var elapsed = Environment.TickCount64 - _idleSince;
                    if (elapsed < IdleReleaseMs)
                    {
                        remaining = IdleReleaseMs - (int)elapsed;
                        continue;
                    }
                    ReleaseSession(inBackground: true);
                }
                _idleReleasePending = false;
                return;
            }
        }
    }

    private void ReleaseSession(bool inBackground = false)
    {
        var session = Interlocked.Exchange(ref _session, null);
        _sessionGeneration = -1;
        if (session is null) return;
        if (inBackground) session.DisposeInBackground();
        else session.Dispose();
    }
}
