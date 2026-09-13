using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>同一盘符上排队/运行任务尚需写入的已知预算；未知大小单独计数，不作为零大小保证。</summary>
public sealed record DownloadSpace(long KnownRemainingBytes, int UnknownTasks)
{
    public static DownloadSpace Estimate(string directory, IEnumerable<DownloadTask> tasks)
    {
        var volume = Path.GetPathRoot(Path.GetFullPath(directory));
        long known = 0;
        var unknown = 0;
        foreach (var task in tasks.Where(x => x.State is DownloadTaskState.Queued or DownloadTaskState.Downloading))
        {
            if (!string.Equals(volume, Path.GetPathRoot(Path.GetFullPath(task.RootDirectory)), StringComparison.OrdinalIgnoreCase)) continue;
            if ((task.TotalBytes ?? task.EstimatedBytes) is { } total)
                known = checked(known + Math.Max(0, total - task.DownloadedBytes));
            else unknown++;
        }
        return new(known, unknown);
    }

    public static long? AvailableBytes(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        return new DriveInfo(Path.GetPathRoot(full)!).AvailableFreeSpace;
    }
}
