using System.Net;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Vela.Core;
using Vela.Network;

namespace Vela.Data;

/// <summary>
/// 离线下载：原文件用 HTTP Range 断点续传（<c>.part</c> 文件）；服务器转码的 HLS 按分片顺序下载，并写出引用本地分片的 <c>index.m3u8</c>。
/// 记录存 <c>downloads.json</c>（不含 token，见 <see cref="DownloadRecord.SourcePath"/>），媒体文件放在 <c>Downloads</c> 目录。
/// 同时进行的下载不超过 <see cref="MaxConcurrent"/>，其余排队；暂停即取消传输并保留已下载部分。
/// 应用重启后，下载中 / 排队中的记录经 <see cref="ResumeInterrupted"/> 续跑（与 macOS 不同：Windows 没有系统后台下载，但断点可以续上）。
/// <para>线程：公开方法与 <see cref="Records"/> 只在创建它的线程（界面线程）上使用；传输在后台进行，进度与结果经创建时的同步上下文回到该线程。</para>
/// </summary>
public sealed partial class DownloadManager : ObservableObject, IDisposable
{
    /// <summary>同时进行的下载数。经验值：再多会互相抢带宽，且 HLS 下载会让服务器同时开多路转码。</summary>
    public const int MaxConcurrent = 2;
    /// <summary>进度回报的最小间隔，避免每读一块数据就刷新界面。</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(400);
    /// <summary>单个 HLS 分片失败后的重试次数：服务器在生成分片期间偶尔返回错误。</summary>
    private const int SegmentAttempts = 3;

    private readonly string _directory;
    private readonly string _indexPath;
    private readonly Func<string, MediaServerClient?> _clientProvider;
    private readonly HttpClient _http;
    private readonly SynchronizationContext? _context;
    /// <summary>进行中的传输：记录 id → 取消源。只在界面线程访问。</summary>
    private readonly Dictionary<string, CancellationTokenSource> _running = [];

    /// <summary>全部记录，新的在前。整体替换，读取时无需加锁。</summary>
    [ObservableProperty] public partial IReadOnlyList<DownloadRecord> Records { get; private set; } = [];
    /// <summary>最近一次保存记录失败的原因；保存成功后清除。</summary>
    [ObservableProperty] public partial string? PersistenceError { get; private set; }
    /// <summary>用户开启了「仅 Wi-Fi / 非计费网络下载」且当前处于计费网络；期间挂起新传输，切回非计费网络自动恢复。</summary>
    [ObservableProperty] public partial bool IsMeteredBlocked { get; private set; }

    /// <summary>某条下载结束（完成或失败）时触发，在界面线程上。用于系统通知。</summary>
    public event Action<DownloadRecord>? Finished;

    /// <param name="root">应用数据目录；下载放在其下的 <c>Downloads</c>，记录为 <c>downloads.json</c>。</param>
    /// <param name="clientProvider">按服务器 id 取 client（拼带 token 的地址、结束转码）；服务器已删除时返回 null。</param>
    /// <param name="handler">测试用的 HTTP 处理器；null 为默认（不自动跟随 Cookie，超时由各请求控制）。</param>
    public DownloadManager(string root, Func<string, MediaServerClient?> clientProvider, HttpMessageHandler? handler = null)
    {
        _directory = Path.Combine(root, "Downloads");
        _indexPath = Path.Combine(root, "downloads.json");
        _clientProvider = clientProvider;
        _http = handler is null ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan } : new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _context = SynchronizationContext.Current;
        Records = Load();
    }

    /// <summary>续跑上次退出时下载中 / 排队中的记录。构造后由调用方在依赖（client 的创建条件）就绪后调用一次。</summary>
    public void ResumeInterrupted() => Pump();

    /// <summary>更新计费网络拦截状态：开启后挂起正在传输的任务回到排队状态，解除后自动继续调度。</summary>
    public void SetMeteredBlocked(bool blocked)
    {
        if (IsMeteredBlocked == blocked) return;
        IsMeteredBlocked = blocked;
        if (blocked)
        {
            foreach (var id in _running.Keys.ToList())
            {
                Cancel(id);
                Update(id, current => current.State == DownloadState.Downloading ? current with { State = DownloadState.Queued } : current);
            }
            Save();
        }
        else
        {
            Pump();
        }
    }

    // 查询

    public IReadOnlyList<DownloadRecord> RecordsFor(string serverId, string itemId) =>
        [.. Records.Where(record => record.ServerId == serverId && record.ItemId == itemId)];

    public bool HasActiveDownloads => Records.Any(record => record.State is DownloadState.Downloading or DownloadState.Queued);
    public bool HasPausedDownloads => Records.Any(record => record.State == DownloadState.Paused);

    /// <summary>下载目录所在磁盘的可用空间（字节）；取不到时为 null。</summary>
    public long? AvailableBytes()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_directory))!).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>预计大小已知且超过可用空间时为 true；未知时不拦截（与 macOS / Android 一致）。</summary>
    public bool ExceedsAvailable(long? required) => required is { } bytes && AvailableBytes() is { } available && bytes > available;

    /// <summary>已完成下载的本地文件（原文件或 <c>index.m3u8</c>）；未完成或文件丢失时为 null。</summary>
    public string? LocalPath(DownloadRecord record)
    {
        if (record.State != DownloadState.Completed || record.RelativePath is not { } relative) return null;
        var path = Path.Combine(_directory, relative);
        return File.Exists(path) ? path : null;
    }

    // 操作

    /// <summary>
    /// 加入下载队列。同一条目同一画质已有记录时：失败的记录被替换重新下载，其余情况不重复添加。
    /// </summary>
    /// <param name="title">剧集名或电影名。</param>
    /// <param name="subtitle">「S01E05 · 标题」等；没有为 null。</param>
    /// <returns>加入了队列为 true；已存在未失败的同一下载为 false。</returns>
    public bool Enqueue(MediaItem item, string title, string? subtitle, DownloadSource source, DownloadQuality quality, Uri? posterUrl, int? audioStreamIndex = null)
    {
        if (_clientProvider(item.ServerId) is not { } client) return false;
        var name = SafeName(DownloadRecord.MakeId(item.ServerId, item.Id, quality));
        var record = DownloadRecord.Create(
            item.ServerId, item.Id, title, subtitle, posterUrl, quality, source.IsHls, source.PlaySessionId, source.IsHls ? audioStreamIndex : null) with
        {
            SourcePath = RelativeWithoutToken(source.Url, client.BaseUrl),
            // HLS：一个目录放分片与本地列表；原文件：单个文件，扩展名为容器名。
            RelativePath = source.IsHls ? $"{name}/index.m3u8" : $"{name}.{source.FileExtension}"
        };
        var existing = Records.FirstOrDefault(candidate => candidate.Id == record.Id);
        if (existing is not null)
        {
            if (existing.State != DownloadState.Failed) return false;
            // 同一地址重试时保留已下载部分（断点续传）；地址变了（例如换了版本）旧的部分不能接着用。
            if (existing.SourcePath != record.SourcePath) RemoveFiles(existing);
        }
        Records = [record, .. Records.Where(candidate => candidate.Id != record.Id)];
        Save();
        Pump();
        return true;
    }

    /// <summary>暂停：停止传输并保留已下载部分。</summary>
    public void Pause(DownloadRecord record)
    {
        if (Find(record.Id) is not { State: DownloadState.Downloading or DownloadState.Queued }) return;
        Update(record.Id, current => current with { State = DownloadState.Paused });
        Cancel(record.Id);
        Save();
        Pump();
    }

    /// <summary>继续：重新排队，从断点接着下载。</summary>
    public void Resume(DownloadRecord record)
    {
        if (Find(record.Id) is not { State: DownloadState.Paused }) return;
        Update(record.Id, current => current with { State = DownloadState.Queued, ErrorMessage = null });
        Save();
        Pump();
    }

    public void PauseAll()
    {
        foreach (var record in Records.Where(record => record.State is DownloadState.Downloading or DownloadState.Queued).ToList()) Pause(record);
    }

    public void ResumeAll()
    {
        foreach (var record in Records.Where(record => record.State == DownloadState.Paused).ToList()) Resume(record);
    }

    /// <summary>删除记录与本地文件；进行中的下载被取消，HLS 下载同时结束服务器上的转码。</summary>
    public void Delete(DownloadRecord record)
    {
        if (Find(record.Id) is not { } current) return;
        Cancel(record.Id);
        RemoveFiles(current);
        Records = [.. Records.Where(candidate => candidate.Id != record.Id)];
        Save();
        StopEncoding(current);
        Pump();
    }

    public void Dispose()
    {
        foreach (var source in _running.Values) source.Cancel();
        _running.Clear();
        _http.Dispose();
    }

    // 调度

    /// <summary>按创建时间先后启动排队中的记录，直到达到并发上限。</summary>
    private void Pump()
    {
        if (IsMeteredBlocked) return;
        foreach (var record in Records.Where(record => record.State is DownloadState.Queued or DownloadState.Downloading)
                     .OrderBy(record => record.CreatedAt).ToList())
        {
            if (_running.ContainsKey(record.Id)) continue;
            if (_running.Count >= MaxConcurrent)
            {
                // 重启后续跑的「下载中」记录在名额不足时退回排队。
                if (record.State == DownloadState.Downloading) Update(record.Id, current => current with { State = DownloadState.Queued });
                continue;
            }
            Start(record);
        }
    }

    private void Start(DownloadRecord record)
    {
        if (record.SourcePath is not { } sourcePath || _clientProvider(record.ServerId) is not { } client)
        {
            Fail(record.Id, "服务器已不可用，请删除后重新下载");
            return;
        }
        var source = new CancellationTokenSource();
        _running[record.Id] = source;
        Update(record.Id, current => current with { State = DownloadState.Downloading, ErrorMessage = null });
        var url = client.AbsoluteUrl(sourcePath);
        // HLS 列表里的分片地址不一定带 token：一律换成服务器相对地址后经 client 补上。
        Uri Authorize(Uri remote) => client.AbsoluteUrl(RelativeWithoutToken(remote, client.BaseUrl));
        var target = Path.Combine(_directory, record.RelativePath!);
        _ = Task.Run(async () =>
        {
            string? error = null;
            long? size = null;
            try
            {
                size = record.IsHLS
                    ? await DownloadHlsAsync(url, target, Authorize, progress => Report(record.Id, progress), source.Token).ConfigureAwait(false)
                    : await DownloadFileAsync(url, target, progress => Report(record.Id, progress), source.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                // 暂停或删除：状态已由发起方设置，登记也已由 Cancel 移除。
                return;
            }
            catch (Exception failure) when (failure is HttpRequestException or IOException or DownloadException or UnauthorizedAccessException or OperationCanceledException)
            {
                error = failure is HttpRequestException { StatusCode: { } status } ? $"服务器返回错误（HTTP {(int)status}）" : failure.Message;
            }
            Post(() => Complete(record.Id, source, size, error));
        });
    }

    /// <param name="source">该次传输的取消源；已被暂停 / 删除（登记已换成别的或已移除）时结果作废。</param>
    private void Complete(string id, CancellationTokenSource source, long? size, string? error)
    {
        if (!_running.TryGetValue(id, out var current) || current != source) return;
        _running.Remove(id);
        source.Dispose();
        if (Find(id) is not { } record || record.State == DownloadState.Paused) return;
        var finished = error is null
            ? record with { State = DownloadState.Completed, Progress = 1, FileSize = size, ErrorMessage = null }
            : record with { State = DownloadState.Failed, ErrorMessage = error };
        // 先落盘再触发 Records 变更通知，避免监听方在保存完成前重启或重读 downloads.json 读到旧状态。
        var next = Records.Select(candidate => candidate.Id == id ? finished : candidate).ToList();
        Save(next);
        Records = next;
        StopEncoding(finished);
        Finished?.Invoke(finished);
        Pump();
    }

    private void Fail(string id, string message)
    {
        Update(id, current => current with { State = DownloadState.Failed, ErrorMessage = message });
        Save();
    }

    private void Report(string id, double progress) => Post(() =>
    {
        if (Find(id) is { State: DownloadState.Downloading } current && Math.Abs(current.Progress - progress) >= 0.001)
        {
            Update(id, record => record with { Progress = Math.Clamp(progress, 0, 1) });
        }
    });

    private void Cancel(string id)
    {
        if (_running.Remove(id, out var source)) source.Cancel();
    }

    private DownloadRecord? Find(string id) => Records.FirstOrDefault(record => record.Id == id);

    private void Update(string id, Func<DownloadRecord, DownloadRecord> change) =>
        Records = [.. Records.Select(record => record.Id == id ? change(record) : record)];

    private void Post(Action action)
    {
        if (_context is null) action();
        else _context.Post(_ => action(), null);
    }

    /// <summary>HLS 下载结束（完成、失败或删除）后结束服务器上的转码会话；失败只影响服务器资源，不报告。</summary>
    private void StopEncoding(DownloadRecord record)
    {
        if (!record.IsHLS || record.PlaySessionId is not { } session || _clientProvider(record.ServerId) is not { } client) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await client.StopActiveEncodingsAsync(session).ConfigureAwait(false);
            }
            catch (ApiException)
            {
                // 见上：服务器会在超时后自行结束转码。
            }
        });
    }

    // 传输

    /// <summary>原文件：从 <c>.part</c> 的长度处续传，完成后改名。服务器不支持 Range 时从头下载。</summary>
    /// <returns>文件大小（字节）。</returns>
    internal async Task<long> DownloadFileAsync(Uri url, string target, Action<double> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        var existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
        {
            // 断点已在文件末尾：上次只差改名。
            File.Move(part, target, overwrite: true);
            return existing;
        }
        response.EnsureSuccessStatusCode();
        var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (!append) existing = 0;
        var total = response.Content.Headers.ContentLength is { } length ? existing + length : (long?)null;

        await using (var output = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        {
            var buffer = new byte[1 << 20];
            var written = existing;
            var lastReport = DateTime.MinValue;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                if (total is > 0 and var size && DateTime.UtcNow - lastReport >= ProgressInterval)
                {
                    lastReport = DateTime.UtcNow;
                    progress((double)written / size);
                }
            }
            if (total is { } expected && written < expected) throw new DownloadException("连接中断，文件不完整，请继续下载");
        }
        File.Move(part, target, overwrite: true);
        return new FileInfo(target).Length;
    }

    /// <summary>
    /// HLS：取主列表的第一条码流，按顺序下载初始化段与各分片（已存在的跳过，即断点续传），最后写出引用本地文件的 <c>index.m3u8</c>。
    /// 只接受点播列表（带 <c>#EXT-X-ENDLIST</c>）：直播或未完成的列表无法离线播放。
    /// </summary>
    /// <param name="target">本地 <c>index.m3u8</c> 的路径；分片放在同一目录。</param>
    /// <param name="authorize">把列表里解析出的地址换成带 token 的地址。</param>
    /// <returns>分片总大小（字节）。</returns>
    internal async Task<long> DownloadHlsAsync(Uri url, string target, Func<Uri, Uri> authorize, Action<double> progress, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var mediaUrl = url;
        var text = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        if (HlsPlaylist.FirstVariant(text, url) is { } variant)
        {
            mediaUrl = variant;
            text = await _http.GetStringAsync(authorize(variant), cancellationToken).ConfigureAwait(false);
        }
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        if (!lines.Any(line => line.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal))) throw new DownloadException("服务器返回的不是完整的点播列表，无法离线下载");

        // 先列出要下载的文件：(列表中的行号, 远程地址, 本地文件名, 是否为标签里的 URI)。
        var files = new List<(int Line, Uri Remote, string Local, bool InTag)>();
        var segment = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal) && TagUri(line) is { } mapUri)
            {
                var remote = new Uri(mediaUrl, mapUri);
                files.Add((index, remote, "init" + Extension(remote, ".mp4"), true));
            }
            else if (line.Length > 0 && !line.StartsWith('#'))
            {
                var remote = new Uri(mediaUrl, line);
                files.Add((index, remote, $"{segment++:D5}{Extension(remote, ".ts")}", false));
            }
        }
        if (segment == 0) throw new DownloadException("播放列表里没有分片");

        long total = 0;
        for (var done = 0; done < files.Count; done++)
        {
            var (_, remote, local, _) = files[done];
            var path = Path.Combine(directory, local);
            if (!File.Exists(path)) await DownloadSegmentAsync(authorize(remote), path, cancellationToken).ConfigureAwait(false);
            total += new FileInfo(path).Length;
            progress((double)(done + 1) / files.Count);
        }

        foreach (var (line, _, local, inTag) in files)
        {
            lines[line] = inTag ? ReplaceTagUri(lines[line], local) : local;
        }
        var temporary = target + ".tmp";
        await File.WriteAllTextAsync(temporary, string.Join('\n', lines), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, target, overwrite: true);
        return total;
    }

    /// <summary>下载一个分片到临时文件再改名（目录里出现的分片都是完整的）；失败重试 <see cref="SegmentAttempts"/> 次。</summary>
    private async Task DownloadSegmentAsync(Uri remote, string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync(remote, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var temporary = path + ".part";
                await using (var output = File.Create(temporary))
                {
                    await response.Content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (HttpRequestException) when (attempt < SegmentAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string? TagUri(string line)
    {
        var start = line.IndexOf("URI=\"", StringComparison.Ordinal);
        if (start < 0) return null;
        start += 5;
        var end = line.IndexOf('"', start);
        return end < 0 ? null : line[start..end];
    }

    private static string ReplaceTagUri(string line, string replacement) =>
        TagUri(line) is { } uri ? line.Replace($"URI=\"{uri}\"", $"URI=\"{replacement}\"", StringComparison.Ordinal) : line;

    /// <summary>远程地址路径的扩展名（含点）；没有或过长时用 <paramref name="fallback"/>。</summary>
    private static string Extension(Uri remote, string fallback)
    {
        var extension = Path.GetExtension(remote.AbsolutePath);
        return extension.Length is > 1 and <= 5 ? extension : fallback;
    }

    // 存储

    /// <summary>记录 id → 文件 / 目录名（去掉路径分隔符等不能出现在文件名里的字符）。</summary>
    internal static string SafeName(string id) =>
        string.Concat(id.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));

    /// <summary>
    /// 去掉访问 token 后、相对服务器根的路径与查询（服务器地址里的子路径如 <c>/emby</c> 一并去掉）。
    /// 之后用 <see cref="MediaServerClient.AbsoluteUrl"/> 按当前线路与 token 拼回完整地址。
    /// </summary>
    internal static string RelativeWithoutToken(Uri url, Uri baseUrl)
    {
        var basePath = baseUrl.AbsolutePath.TrimEnd('/');
        var path = url.AbsolutePath;
        if (basePath.Length > 0 && path.StartsWith(basePath + "/", StringComparison.OrdinalIgnoreCase)) path = path[basePath.Length..];
        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair =>
            {
                var name = Uri.UnescapeDataString(pair.Split('=', 2)[0]);
                return !(name.Equals("api_key", StringComparison.OrdinalIgnoreCase) || name.Equals("ApiKey", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("X-Emby-Token", StringComparison.OrdinalIgnoreCase));
            })
            .ToList();
        return query.Count == 0 ? path : $"{path}?{string.Join('&', query)}";
    }

    private void RemoveFiles(DownloadRecord record)
    {
        if (record.RelativePath is not { } relative) return;
        var path = Path.Combine(_directory, relative);
        try
        {
            if (record.IsHLS)
            {
                var directory = Path.GetDirectoryName(path)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            else
            {
                File.Delete(path);
                File.Delete(path + ".part");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 文件被占用（例如正在播放）：记录照常删除，残留文件不影响之后的下载（同名会被覆盖）。
        }
    }

    /// <summary>读取记录；进行中的状态保留，由 <see cref="Pump"/> 续跑。文件损坏时从空列表开始并记下原因。</summary>
    private List<DownloadRecord> Load()
    {
        try
        {
            if (!File.Exists(_indexPath)) return [];
            return JsonSerializer.Deserialize<List<DownloadRecord>>(File.ReadAllText(_indexPath)) ?? [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            PersistenceError = $"下载记录读取失败：{error.Message}";
            return [];
        }
    }

    private void Save(IReadOnlyList<DownloadRecord>? records = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
            var temporary = _indexPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(records ?? Records));
            File.Move(temporary, _indexPath, overwrite: true);
            PersistenceError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PersistenceError = $"下载记录保存失败：{error.Message}";
        }
    }
}

/// <summary>下载内容本身的问题（列表不完整、文件被截断等）。<see cref="Exception.Message"/> 可直接展示。</summary>
public sealed class DownloadException(string message) : Exception(message);
