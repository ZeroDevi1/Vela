using Vela.Domain;

namespace Vela.Infrastructure;

public sealed record DownloadResult(long Bytes, long? TotalBytes, string Extension, long? EstimatedBytes);

/// <summary>进程内下载调度；锁文件排除第二个调度器，所有任务状态提交串行化。文件传输与编码清理由 runner 完整负责。</summary>
public sealed class DownloadQueue : IAsyncDisposable
{
    private readonly DownloadTaskStore _store;
    private readonly Func<DownloadTask, Action<DownloadTransferProgress>, CancellationToken, Task<DownloadResult>> _runner;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<Guid, DownloadTask> _tasks = [];
    private readonly Dictionary<Guid, (CancellationTokenSource Cancel, Task Work)> _workers = [];
    private readonly HashSet<Guid> _deleting = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<DownloadTask> _notifications = new();
    private readonly FileStream _exclusive;
    private int _concurrency = 1;
    public int Concurrency => Volatile.Read(ref _concurrency);

    /// <summary>保存已完成下载的本地观看进度（100ns ticks），不调用服务器；记录删除或状态改变时拒绝保存。</summary>
    public async Task SaveOfflinePositionAsync(Guid id, long ticks, bool completed)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            if (!_tasks.TryGetValue(id, out var task) || task.State != DownloadTaskState.Completed || _deleting.Contains(id))
                throw new InvalidOperationException("本地下载已删除或不可播放。");
            var updated = task.WithOfflinePosition(ticks, completed);
            if (updated != task) await SaveAsync(updated);
        }
        finally { _gate.Release(); }
    }
    private string _appDirectory = "";
    private string? _customDirectory;
    public string DownloadDirectory => _customDirectory ?? _appDirectory;
    public bool UsesAppStorage => _customDirectory is null;
    public DownloadNetworkPolicy NetworkPolicy { get; private set; } = new();
    private bool _stopping;
    public Task Completion { get; private set; } = Task.CompletedTask;

    private DownloadQueue(DownloadTaskStore store, FileStream exclusive,
        Func<DownloadTask, Action<DownloadTransferProgress>, CancellationToken, Task<DownloadResult>> runner)
    { _store = store; _exclusive = exclusive; _runner = runner; }

    /// <summary>取得独占权后恢复被进程中断的任务；原排队继续，明确暂停/取消/失败保持不变。锁被占用则抛出 IOException。</summary>
    public static async Task<DownloadQueue> OpenAsync(string directory,
        Func<DownloadTask, Action<DownloadTransferProgress>, CancellationToken, Task<DownloadResult>> runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var store = new DownloadTaskStore(directory);
        var exclusive = new FileStream(Path.Combine(directory, "download-scheduler.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var queue = new DownloadQueue(store, exclusive, runner);
        try
        {
            await store.InitializeAsync();
            queue._concurrency = await store.ReadConcurrencyAsync();
            queue._appDirectory = Path.Combine(directory, "files");
            queue._customDirectory = await store.ReadDirectoryAsync();
            queue.NetworkPolicy = await store.ReadNetworkPolicyAsync();
            foreach (var task in await store.ListAsync())
            {
                var restored = task.State == DownloadTaskState.Downloading
                    ? await store.UpdateAsync(task with { State = DownloadTaskState.Queued, Error = null }) : task;
                queue._tasks.Add(restored.Id, restored);
            }
            queue.Completion = Task.Run(queue.PumpAsync);
            return queue;
        }
        catch { exclusive.Dispose(); queue._shutdown.Dispose(); throw; }
    }

    public async Task<IReadOnlyList<DownloadTask>> SnapshotAsync()
    {
        await _gate.WaitAsync();
        try { return _tasks.Values.OrderBy(x => x.CreatedAt).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task EnqueueAsync(IReadOnlyList<DownloadTask> tasks)
    {
        var snapshot = tasks.ToArray();
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            foreach (var task in snapshot) task.Validate();
            var identities = _tasks.Values.Where(x => x.State != DownloadTaskState.Cancelled)
                .Select(x => (x.AccountId, x.ServerId, x.UserId, x.Selection)).ToHashSet();
            foreach (var task in snapshot)
                if (!identities.Add((task.AccountId, task.ServerId, task.UserId, task.Selection)))
                    throw new InvalidOperationException("已有相同账号、版本和画质的下载任务，请在下载列表中继续或重试。");
            await CheckSpaceAsync(snapshot);
            await _store.AddAsync(snapshot);
            foreach (var task in snapshot) _tasks.Add(task.Id, task);
        }
        finally { _gate.Release(); }
    }

    private Task CheckSpaceAsync(IReadOnlyList<DownloadTask> incoming) => Task.Run(() =>
    {
        var all = _tasks.Values.Concat(incoming).ToArray();
        foreach (var directory in incoming.Select(x => x.RootDirectory).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var budget = DownloadSpace.Estimate(directory, all);
            if (DownloadSpace.AvailableBytes(directory) is { } free && budget.KnownRemainingBytes > free)
                throw new IOException("磁盘空间不足以容纳新任务和已有队列的剩余下载，请减少任务或更改目录。");
        }
    });

    /// <summary>并发范围 1–10；降低上限不强行中断现有传输，在当前任务退出后按新上限调度。</summary>
    public async Task SetConcurrencyAsync(int value)
    {
        if (value is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(value));
        await _gate.WaitAsync();
        try { EnsureRunning(); await _store.SaveConcurrencyAsync(value); _concurrency = value; }
        finally { _gate.Release(); }
    }

    /// <summary>保存新任务的默认目录，null 恢复应用存储；目录不可访问时传输显示失败，不回退到其他位置。</summary>
    public async Task SetDirectoryAsync(string? directory)
    {
        await _gate.WaitAsync();
        try { EnsureRunning(); await _store.SaveDirectoryAsync(directory); _customDirectory = directory; }
        finally { _gate.Release(); }
    }

    public async Task SetNetworkPolicyAsync(DownloadNetworkPolicy policy)
    {
        await _gate.WaitAsync();
        try { EnsureRunning(); await _store.SaveNetworkPolicyAsync(policy); NetworkPolicy = policy; }
        finally { _gate.Release(); }
    }

    /// <summary>暂停/取消先持久化意图，再中止传输并等待编码清理；保留分片，不删除文件。</summary>
    public async Task StopAsync(Guid id, bool cancel)
    {
        Task? running = null;
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            var task = _tasks[id];
            if (_deleting.Contains(id)) throw new InvalidOperationException("任务正在删除。");
            if (task.State == DownloadTaskState.Completed) throw new InvalidOperationException("已完成任务不能暂停或取消。");
            await SaveAsync(task with { State = cancel ? DownloadTaskState.Cancelled : DownloadTaskState.Paused, Error = null });
            if (_workers.TryGetValue(id, out var worker)) { worker.Cancel.Cancel(); running = worker.Work; }
        }
        finally { _gate.Release(); }
        if (running is not null) await running;
    }

    /// <summary>恢复暂停或重试失败任务；无法安全续传的任务必须新建 ID 重新开始，不能拼接旧分片。</summary>
    public async Task ResumeAsync(Guid id)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            var task = _tasks[id];
            if (_deleting.Contains(id)) throw new InvalidOperationException("任务正在删除。");
            if (_workers.ContainsKey(id)) throw new InvalidOperationException("任务仍在停止，请稍后重试。");
            if (task.State is not (DownloadTaskState.Paused or DownloadTaskState.Failed))
                throw new InvalidOperationException("此任务不能继续；需要重新开始时请创建新任务。");
            await CheckSpaceAsync(new[] { task with { State = DownloadTaskState.Queued } });
            await SaveAsync(task with { State = DownloadTaskState.Queued, Error = null });
        }
        finally { _gate.Release(); }
    }

    /// <summary>取消或删除本地下载，等待传输清理后删除固定文件；不调用服务端删除。失败保留可重试记录。</summary>
    public async Task DeleteAsync(Guid id)
    {
        Task? running = null;
        var registered = false;
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            if (!_deleting.Add(id)) throw new InvalidOperationException("任务正在删除。");
            registered = true;
            await SaveAsync(_tasks[id] with { State = DownloadTaskState.Cancelled, Error = null });
            if (_workers.TryGetValue(id, out var worker)) { worker.Cancel.Cancel(); running = worker.Work; }
        }
        catch { if (registered) _deleting.Remove(id); throw; }
        finally { _gate.Release(); }
        if (running is not null)
        {
            try { await running; }
            catch { await _gate.WaitAsync(); try { _deleting.Remove(id); } finally { _gate.Release(); } throw; }
        }
        await _gate.WaitAsync();
        try
        {
            var task = _tasks[id];
            try
            {
                await Task.Run(() => DownloadLocalFile.DeleteFiles(task));
                await _store.RemoveAsync(task);
                _tasks.Remove(id);
            }
            catch
            {
                await SaveAsync(task with { Error = "本地文件删除失败。请先关闭离线播放器，并检查目录权限后重试删除。" });
                throw;
            }
        }
        finally { _deleting.Remove(id); _gate.Release(); }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                await _gate.WaitAsync();
                try
                {
                    foreach (var id in _workers.Where(x => x.Value.Work.IsCompleted).Select(x => x.Key).ToArray())
                    {
                        var worker = _workers[id];
                        _workers.Remove(id); worker.Cancel.Dispose();
                        await worker.Work; // 存储失败使调度器整体失败，由宿主通过 Completion 显示，不能假装仍在运行。
                    }
                    foreach (var task in _tasks.Values.Where(x => x.State == DownloadTaskState.Queued && !_workers.ContainsKey(x.Id))
                                 .OrderBy(x => x.CreatedAt).Take(Math.Max(0, _concurrency - _workers.Count)).ToArray())
                    {
                        if (_stopping) break;
                        await SaveAsync(task with { State = DownloadTaskState.Downloading, Error = null });
                        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                        var work = Task.Run(() => RunAsync(task.Id, cancel.Token));
                        _workers.Add(task.Id, (cancel, work));
                    }
                }
                finally { _gate.Release(); }
                await Task.Delay(250, _shutdown.Token);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        finally
        {
            _stopping = true;
            _shutdown.Cancel();
            try { await Task.WhenAll(_workers.Values.Select(x => x.Work)); }
            finally { foreach (var worker in _workers.Values) worker.Cancel.Dispose(); }
        }
    }

    private async Task RunAsync(Guid id, CancellationToken token)
    {
        DownloadResult? result = null;
        DownloadTaskState state = DownloadTaskState.Completed;
        string? error = null;
        try
        {
            DownloadTask task;
            await _gate.WaitAsync();
            try { task = _tasks[id]; }
            finally { _gate.Release(); }
            result = await _runner(task, progress => SaveProgressAsync(id, progress).GetAwaiter().GetResult(), token);
            // 完成状态必须对应真实发布文件；传输成功后的清理失败也不能被吞掉。
            if (!File.Exists(task.CompletedPath) || new FileInfo(task.CompletedPath).Length != result.Bytes || result.Bytes <= 0)
                throw new InvalidDataException("下载完成文件不匹配。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { state = DownloadTaskState.Queued; }
        catch (DownloadRestartRequiredException) { state = DownloadTaskState.RestartRequired; error = "旧分片无法安全续传，请重新开始下载。"; }
        catch (DownloadNetworkException blocked) { state = DownloadTaskState.Failed; error = blocked.Message; }
        catch (Exception) { state = DownloadTaskState.Failed; error = "下载或编码清理失败；请检查账号、网络、目录权限及可用空间后重试。"; }
        await _gate.WaitAsync();
        try
        {
            var task = _tasks[id];
            if (task.State is DownloadTaskState.Paused or DownloadTaskState.Cancelled)
                await SaveAsync(task with { Error = error });
            else
                await SaveAsync(task with { State = state, Error = error,
                    DownloadedBytes = result?.Bytes ?? task.DownloadedBytes, TotalBytes = result?.TotalBytes ?? task.TotalBytes,
                    Extension = result?.Extension ?? task.Extension, EstimatedBytes = result?.EstimatedBytes ?? task.EstimatedBytes });
        }
        finally { _gate.Release(); }
    }

    private async Task SaveProgressAsync(Guid id, DownloadTransferProgress progress)
    {
        await _gate.WaitAsync();
        try { await SaveAsync(_tasks[id] with { DownloadedBytes = progress.DownloadedBytes, TotalBytes = progress.TotalBytes }); }
        finally { _gate.Release(); }
    }

    /// <summary>消费本进程新产生且已落盘的完成/失败状态，不重播历史记录，不包含下载 URL。</summary>
    public IReadOnlyList<DownloadTask> DrainNotifications()
    {
        var result = new List<DownloadTask>();
        while (_notifications.TryDequeue(out var task)) result.Add(task);
        return result;
    }

    private async Task SaveAsync(DownloadTask task)
    {
        var previous = _tasks[task.Id];
        var saved = await _store.UpdateAsync(task);
        _tasks[task.Id] = saved;
        if (previous.State != saved.State && saved.State is DownloadTaskState.Completed or DownloadTaskState.Failed or DownloadTaskState.RestartRequired)
            _notifications.Enqueue(saved);
    }
    private void EnsureRunning()
    {
        if (_stopping || Completion.IsCompleted) throw new InvalidOperationException("下载调度器已停止，请重新打开应用。");
    }

    /// <summary>退出取消并等待全部传输及清理；未主动暂停的任务保持排队，下次启动恢复。失败经 DisposeAsync/Completion 抛出。</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try { _stopping = true; _shutdown.Cancel(); }
        finally { _gate.Release(); }
        try { await Completion; }
        finally { _exclusive.Dispose(); }
    }
}
