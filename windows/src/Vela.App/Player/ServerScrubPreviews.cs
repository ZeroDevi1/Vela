using System.Runtime.InteropServices;
using Vela.Core;
using Vela.Network;
using Vela.Player;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Vela.App.Player;

/// <summary>
/// 统一进度条预览管理器：
/// 1) 优先加载服务器原生预览索引（Jellyfin Trickplay 图板 LRU 缓存 + 邻近图板预取；Emby BIF / ThumbnailSet）；直放与转码流均可秒出预览；
/// 2) 服务器未生成预览索引时，自动无感回退到本地 <see cref="ScrubPreviewer"/>（直放关键帧抽帧）；
/// 3) 当 VR 转平面开启时，通过 <see cref="VRPreviewFlattener"/> 按当前视角毫秒级反投影展平预览帧。
/// </summary>
public sealed class ScrubPreviewCoordinator : IDisposable
{
    private const int MaxDecodedTiles = 3;
    private const int MaxRawTiles = 10;
    private const long MaxDecodedBytes = 64L * 1024 * 1024;
    private const long MaxRawBytes = 16L * 1024 * 1024;

    private readonly Action<Action> _dispatch;
    private readonly Func<(VRLayout Layout, VRViewState View)?> _getActiveVr;
    private readonly ScrubPreviewer _localFallback;
    private readonly Lock _gate = new();

    private MediaServerClient? _client;
    private string? _itemId;
    private MediaSourceInfo? _source;
    private bool _allowsPrefetch = true;
    private int _generation;
    private string? _directory;

    // 服务器索引（Jellyfin Trickplay 或 Emby BIF）
    private JellyfinTrickplayLayout? _jellyfinLayout;
    private IReadOnlyList<EmbySeekThumbnail>? _embyThumbnails;
    private string? _embyItemId;
    private bool _hasServerPreview;

    // Trickplay 图板 LRU 缓存
    private readonly Dictionary<int, (byte[] Bgra, int Width, int Height)> _decodedTiles = [];
    private readonly LinkedList<int> _decodedTileOrder = new();
    private readonly Dictionary<int, byte[]> _rawTiles = [];
    private readonly LinkedList<int> _rawTileOrder = new();
    private readonly Dictionary<int, Task<(byte[] Bgra, int Width, int Height)?>> _tileTasks = [];

    private double? _pendingTime;
    private bool _workerRunning;
    private bool _active;
    private bool _disposed;
    private int _frameSerial;

    public string? ImagePath { get; private set; }
    public double? ImageTime { get; private set; }
    public bool IsEnabled => _hasServerPreview || _localFallback.IsEnabled;

    public ScrubPreviewCoordinator(Action<Action> dispatch, Func<(VRLayout Layout, VRViewState View)?> getActiveVr)
    {
        _dispatch = dispatch;
        _getActiveVr = getActiveVr;
        _localFallback = new ScrubPreviewer(dispatch);
        _localFallback.Changed += OnLocalFallbackChanged;
    }

    /// <summary>配置新条目 / 新码流的预览来源；起播后在后台探测服务器 Trickplay / BIF 索引，无索引时为 STRM/直放温和预热优先节点。</summary>
    public void Configure(
        MediaServerClient? client, string? itemId, MediaSourceInfo? source, Uri? directFallbackUrl, double startTime, bool isMetered,
        IReadOnlyDictionary<string, string>? directFallbackHeaders = null,
        IReadOnlyList<double>? priorityNodes = null)
    {
        int generation;
        lock (_gate)
        {
            generation = ++_generation;
            _client = client;
            _itemId = itemId;
            _source = source;
            _allowsPrefetch = !isMetered;
            _jellyfinLayout = null;
            _embyThumbnails = null;
            _embyItemId = null;
            _hasServerPreview = false;
            _pendingTime = null;
            ClearCachesLocked();
            ResetDirectoryLocked();
            _directory = Path.Combine(Path.GetTempPath(), "Vela", $"preview-srv-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
        }

        var cacheKey = !string.IsNullOrEmpty(itemId) && source is not null ? $"{itemId}_{source.Id}" : null;
        _localFallback.Configure(directFallbackUrl, directFallbackHeaders, cacheKey);
        Clear();

        var warmNodes = BuildPriorityNodes(startTime, priorityNodes);
        if (client is not null && !string.IsNullOrEmpty(itemId) && source is not null)
        {
            _ = Task.Run(() => PreloadIndexAsync(client, itemId, source, startTime, warmNodes, isMetered, generation));
        }
        else if (!isMetered && warmNodes.Count > 0 && _localFallback.IsEnabled)
        {
            _localFallback.WarmPriorityNodes(warmNodes);
        }
    }

    private static List<double> BuildPriorityNodes(double startTime, IReadOnlyList<double>? priorityNodes)
    {
        var nodes = new List<double>();
        if (double.IsFinite(startTime) && startTime >= 0) nodes.Add(startTime);
        if (priorityNodes is not null)
        {
            foreach (var t in priorityNodes)
            {
                if (double.IsFinite(t) && t >= 0) nodes.Add(t);
            }
        }
        return nodes;
    }

    public void Request(double time)
    {
        time = Math.Max(0, time);
        _active = true;
        bool useServer;
        lock (_gate)
        {
            if (_disposed) return;
            useServer = _hasServerPreview;
            if (useServer)
            {
                _pendingTime = time;
                if (_workerRunning) return;
                _workerRunning = true;
            }
        }
        if (useServer)
        {
            _ = Task.Run(DrainServerAsync);
        }
        else if (_localFallback.IsEnabled)
        {
            _localFallback.Request(time);
        }
    }

    public void Clear()
    {
        _active = false;
        lock (_gate) _pendingTime = null;
        _localFallback.Clear();
        ImagePath = null;
        ImageTime = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _pendingTime = null;
            ClearCachesLocked();
            ResetDirectoryLocked();
        }
        _localFallback.Changed -= OnLocalFallbackChanged;
        _localFallback.Dispose();
    }

    private void OnLocalFallbackChanged()
    {
        if (_hasServerPreview) return;
        var path = _localFallback.ImagePath;
        var time = _localFallback.ImageTime;
        if (path is null || !_active)
        {
            ImagePath = null;
            ImageTime = null;
            return;
        }
        if (_getActiveVr() is { } vr)
        {
            int gen;
            string? dir;
            lock (_gate)
            {
                gen = _generation;
                dir = _directory;
            }
            if (dir is null) return;
            var outPath = Path.Combine(dir, $"vr-local-{Interlocked.Increment(ref _frameSerial) % 24}.jpg");
            _ = Task.Run(async () =>
            {
                if (!await VRPreviewFlattener.FlattenFileAsync(path, outPath, vr.Layout, vr.View).ConfigureAwait(false)) return;
                _dispatch(() =>
                {
                    lock (_gate) { if (gen != _generation || !_active || _hasServerPreview) return; }
                    ImagePath = outPath;
                    ImageTime = time;
                });
            });
            return;
        }
        ImagePath = path;
        ImageTime = time;
    }

    private async Task PreloadIndexAsync(
        MediaServerClient client, string itemId, MediaSourceInfo source, double startTime,
        IReadOnlyList<double> warmNodes, bool isMetered, int generation)
    {
        try
        {
            if (client.Kind == MediaServerKind.Jellyfin)
            {
                var layouts = await client.TrickplayLayoutsAsync(itemId, source.Id).ConfigureAwait(false);
                var best = layouts
                    .Where(l => l.Width is >= 1 and <= 480 && l.Height is >= 1 and <= 480
                        && l.Columns is >= 1 and <= 20 && l.Rows is >= 1 and <= 20
                        && l.ThumbnailCount is >= 1 and <= 1_000_000 && l.Interval > 0
                        && (long)l.Width * l.Height * l.Columns * l.Rows <= 8_000_000)
                    .OrderByDescending(l => l.Width)
                    .FirstOrDefault();
                if (best is not null)
                {
                    bool prefetch;
                    lock (_gate)
                    {
                        if (generation != _generation || _disposed) return;
                        _jellyfinLayout = best;
                        _hasServerPreview = true;
                        prefetch = _allowsPrefetch;
                    }
                    if (prefetch)
                    {
                        var interval = best.Interval / 1000.0;
                        var sample = Math.Clamp((int)Math.Round(startTime / interval), 0, best.ThumbnailCount - 1);
                        var tileIndex = sample / (best.Columns * best.Rows);
                        _ = await LoadJellyfinTileAsync(client, itemId, source, best, tileIndex, prefetchAdjacent: true, generation).ConfigureAwait(false);
                    }
                    return;
                }
            }
            else if (client.Kind == MediaServerKind.Emby)
            {
                var targetId = !string.IsNullOrEmpty(source.Id) && source.Id.StartsWith("mediasource_", StringComparison.Ordinal)
                    && long.TryParse(source.Id["mediasource_".Length..], out var numeric) && numeric > 0
                    ? numeric.ToString()
                    : itemId;
                var thumbnails = (await client.EmbySeekThumbnailsAsync(targetId).ConfigureAwait(false))
                    .OrderBy(t => t.PositionTicks).ToList();
                if (thumbnails.Count > 0)
                {
                    lock (_gate)
                    {
                        if (generation != _generation || _disposed) return;
                        _embyItemId = targetId;
                        _embyThumbnails = thumbnails;
                        _hasServerPreview = true;
                    }
                    return;
                }
            }
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException)
        {
            // 服务器未开启或无预览索引时静默保持本地回退。
        }

        // 服务器无 Trickplay / BIF（STRM 常见场景）且处于非计费网络时，自动预热起播点与章节关键帧节点。
        if (!isMetered && warmNodes.Count > 0 && _localFallback.IsEnabled)
        {
            lock (_gate)
            {
                if (generation != _generation || _disposed || _hasServerPreview) return;
            }
            _localFallback.WarmPriorityNodes(warmNodes);
        }
    }

    private async Task DrainServerAsync()
    {
        while (true)
        {
            double time;
            int generation;
            MediaServerClient? client;
            string? itemId;
            MediaSourceInfo? source;
            JellyfinTrickplayLayout? jfLayout;
            IReadOnlyList<EmbySeekThumbnail>? embyThumbs;
            string? embyItemId;
            string? dir;
            bool allowPrefetch;

            lock (_gate)
            {
                if (_disposed || _pendingTime is not { } pending || !_hasServerPreview || _directory is null)
                {
                    _workerRunning = false;
                    return;
                }
                time = pending;
                _pendingTime = null;
                generation = _generation;
                client = _client;
                itemId = _itemId;
                source = _source;
                jfLayout = _jellyfinLayout;
                embyThumbs = _embyThumbnails;
                embyItemId = _embyItemId;
                dir = _directory;
                allowPrefetch = _allowsPrefetch;
            }

            if (client is null || itemId is null || source is null || dir is null) continue;
            var vr = _getActiveVr();
            string? outputPath = null;
            var frameTime = time;

            try
            {
                if (jfLayout is not null)
                {
                    var interval = jfLayout.Interval / 1000.0;
                    var sample = Math.Clamp((int)Math.Round(time / interval), 0, jfLayout.ThumbnailCount - 1);
                    frameTime = sample * interval;
                    var cellsPerTile = jfLayout.Columns * jfLayout.Rows;
                    var tileIndex = sample / cellsPerTile;
                    var cell = sample % cellsPerTile;
                    var tile = await LoadJellyfinTileAsync(client, itemId, source, jfLayout, tileIndex, allowPrefetch, generation).ConfigureAwait(false);
                    if (tile is { } decoded)
                    {
                        var col = cell % jfLayout.Columns;
                        var row = cell / jfLayout.Columns;
                        var cropped = CropBgra(decoded.Bgra, decoded.Width, decoded.Height, col * jfLayout.Width, row * jfLayout.Height, jfLayout.Width, jfLayout.Height);
                        if (cropped is not null)
                        {
                            var outW = jfLayout.Width;
                            var outH = jfLayout.Height;
                            if (vr is { } activeVr)
                            {
                                cropped = VRPreviewFlattener.FlattenBgra(cropped, outW, outH, activeVr.Layout, activeVr.View, 420, 236);
                                outW = 420;
                                outH = 236;
                            }
                            var file = Path.Combine(dir, $"jf-{Interlocked.Increment(ref _frameSerial) % 24}.jpg");
                            if (await WriteBgraJpegAsync(cropped, outW, outH, file).ConfigureAwait(false)) outputPath = file;
                        }
                    }
                }
                else if (embyThumbs is { Count: > 0 } && embyItemId is not null)
                {
                    var entry = NearestEmbyThumbnail(embyThumbs, time);
                    if (entry is not null)
                    {
                        frameTime = Ticks.Seconds(entry.PositionTicks);
                        var bytes = await client.EmbySeekThumbnailAsync(embyItemId, source.Id, entry).ConfigureAwait(false);
                        var file = Path.Combine(dir, $"emby-{Interlocked.Increment(ref _frameSerial) % 24}.jpg");
                        if (vr is { } activeVr)
                        {
                            if (await VRPreviewFlattener.FlattenBytesToFileAsync(bytes, file, activeVr.Layout, activeVr.View, 420, 236).ConfigureAwait(false))
                                outputPath = file;
                        }
                        else
                        {
                            await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false);
                            outputPath = file;
                        }
                    }
                }
            }
            catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException or IOException or COMException)
            {
                // 单帧失败不中断播放。
            }

            if (outputPath is null) continue;
            var publishedPath = outputPath;
            var publishedTime = frameTime;
            _dispatch(() =>
            {
                lock (_gate)
                {
                    if (_disposed || generation != _generation || !_active) return;
                }
                ImagePath = publishedPath;
                ImageTime = publishedTime;
            });
        }
    }

    private async Task<(byte[] Bgra, int Width, int Height)?> LoadJellyfinTileAsync(
        MediaServerClient client, string itemId, MediaSourceInfo source, JellyfinTrickplayLayout layout,
        int tileIndex, bool prefetchAdjacent, int generation)
    {
        Task<(byte[] Bgra, int Width, int Height)?>? inflight = null;
        byte[]? cachedRaw = null;

        lock (_gate)
        {
            if (generation != _generation || _disposed) return null;
            if (_decodedTiles.TryGetValue(tileIndex, out var hit))
            {
                TouchLru(_decodedTileOrder, tileIndex);
                if (prefetchAdjacent) ScheduleAdjacentTile(client, itemId, source, layout, tileIndex, generation);
                return hit;
            }
            if (_rawTiles.TryGetValue(tileIndex, out cachedRaw))
            {
                TouchLru(_rawTileOrder, tileIndex);
            }
            else if (!_tileTasks.TryGetValue(tileIndex, out inflight))
            {
                inflight = FetchAndDecodeTileAsync(client, itemId, source, layout, tileIndex, generation);
                _tileTasks[tileIndex] = inflight;
            }
        }

        if (cachedRaw is not null)
        {
            var decoded = await DecodeBgraAsync(cachedRaw).ConfigureAwait(false);
            if (decoded is { } result)
            {
                lock (_gate)
                {
                    if (generation == _generation && !_disposed)
                    {
                        StoreDecodedTileLocked(tileIndex, result);
                        if (prefetchAdjacent) ScheduleAdjacentTile(client, itemId, source, layout, tileIndex, generation);
                    }
                }
            }
            return decoded;
        }

        var loaded = await inflight!.ConfigureAwait(false);
        lock (_gate)
        {
            if (generation == _generation && !_disposed)
            {
                _tileTasks.Remove(tileIndex);
                if (loaded is { } result)
                {
                    StoreDecodedTileLocked(tileIndex, result);
                    if (prefetchAdjacent) ScheduleAdjacentTile(client, itemId, source, layout, tileIndex, generation);
                }
            }
        }
        return loaded;
    }

    private void ScheduleAdjacentTile(
        MediaServerClient client, string itemId, MediaSourceInfo source, JellyfinTrickplayLayout layout,
        int currentTile, int generation)
    {
        var cellsPerTile = Math.Max(1, layout.Columns * layout.Rows);
        var maxTile = Math.Max(0, (layout.ThumbnailCount - 1) / cellsPerTile);
        var next = currentTile + 1;
        // 快速跨图板拖动时只允许一路投机预取，目标图板始终可以按需加载。
        if (next > maxTile || _decodedTiles.ContainsKey(next) || _rawTiles.ContainsKey(next) || _tileTasks.Count != 0) return;
        _tileTasks[next] = Task.Run(async () =>
        {
            var result = await FetchAndDecodeTileAsync(client, itemId, source, layout, next, generation).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation == _generation && !_disposed)
                {
                    _tileTasks.Remove(next);
                    if (result is { } decoded) StoreDecodedTileLocked(next, decoded);
                }
            }
            return result;
        });
    }

    private async Task<(byte[] Bgra, int Width, int Height)?> FetchAndDecodeTileAsync(
        MediaServerClient client, string itemId, MediaSourceInfo source, JellyfinTrickplayLayout layout,
        int tileIndex, int generation)
    {
        try
        {
            var data = await client.TrickplayTileAsync(itemId, source.Id, layout.Width, tileIndex).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation != _generation || _disposed) return null;
                StoreRawTileLocked(tileIndex, data);
            }
            return await DecodeBgraAsync(data).ConfigureAwait(false);
        }
        catch (Exception error) when (error is ApiException or HttpRequestException or TaskCanceledException or COMException)
        {
            return null;
        }
    }

    private static EmbySeekThumbnail? NearestEmbyThumbnail(IReadOnlyList<EmbySeekThumbnail> list, double time)
    {
        if (list.Count == 0) return null;
        var target = Ticks.FromSeconds(time);
        int low = 0, high = list.Count;
        while (low < high)
        {
            var mid = (low + high) >> 1;
            if (list[mid].PositionTicks < target) low = mid + 1;
            else high = mid;
        }
        if (low == 0) return list[0];
        if (low == list.Count) return list[^1];
        var prev = list[low - 1];
        var next = list[low];
        return Math.Abs(prev.PositionTicks - target) <= Math.Abs(next.PositionTicks - target) ? prev : next;
    }

    private static async Task<(byte[] Bgra, int Width, int Height)?> DecodeBgraAsync(byte[] bytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var width = (int)decoder.PixelWidth;
        var height = (int)decoder.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 8_000_000) return null;
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return (pixels.DetachPixelData(), width, height);
    }

    private static byte[]? CropBgra(byte[] source, int srcWidth, int srcHeight, int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || x + width > srcWidth || y + height > srcHeight) return null;
        var output = new byte[width * height * 4];
        var srcStride = srcWidth * 4;
        var dstStride = width * 4;
        for (var row = 0; row < height; row++)
        {
            System.Buffer.BlockCopy(source, (y + row) * srcStride + x * 4, output, row * dstStride, dstStride);
        }
        return output;
    }

    private static async Task<bool> WriteBgraJpegAsync(byte[] bgra, int width, int height, string path)
    {
        using var output = new InMemoryRandomAccessStream();
        var props = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.75f, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, props);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();

        output.Seek(0);
        var bytes = new byte[output.Size];
        using (var reader = new DataReader(output.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)bytes.Length);
            reader.ReadBytes(bytes);
        }
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
        return true;
    }

    private void StoreRawTileLocked(int key, byte[] data)
    {
        _rawTiles[key] = data;
        TouchLru(_rawTileOrder, key);
        while (_rawTileOrder.Count > MaxRawTiles || _rawTiles.Values.Sum(bytes => bytes.LongLength) > MaxRawBytes)
        {
            var victim = _rawTileOrder.First!.Value;
            _rawTileOrder.RemoveFirst();
            _rawTiles.Remove(victim);
        }
    }

    private void StoreDecodedTileLocked(int key, (byte[] Bgra, int Width, int Height) tile)
    {
        _decodedTiles[key] = tile;
        TouchLru(_decodedTileOrder, key);
        while (_decodedTileOrder.Count > MaxDecodedTiles || _decodedTiles.Values.Sum(value => value.Bgra.LongLength) > MaxDecodedBytes)
        {
            var victim = _decodedTileOrder.First!.Value;
            _decodedTileOrder.RemoveFirst();
            _decodedTiles.Remove(victim);
        }
    }

    private static void TouchLru(LinkedList<int> list, int key)
    {
        list.Remove(key);
        list.AddLast(key);
    }

    private void ClearCachesLocked()
    {
        _decodedTiles.Clear();
        _decodedTileOrder.Clear();
        _rawTiles.Clear();
        _rawTileOrder.Clear();
        _tileTasks.Clear();
    }

    private void ResetDirectoryLocked()
    {
        if (_directory is null) return;
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _directory = null;
    }
}
