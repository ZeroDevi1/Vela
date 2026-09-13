using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>核对已完成下载并持有只读租约；播放期间阻止覆盖或删除，不访问服务器。</summary>
public static class DownloadLocalFile
{
    /// <summary>仅清理任务 GUID 目录内的固定下载文件；不递归删除，不移除未知文件，失败由调用方保留任务记录供重试。</summary>
    public static void DeleteFiles(DownloadTask task)
    {
        task.Validate();
        var directory = Path.GetFullPath(task.TaskDirectory);
        var paths = new[] { "media", "media.partial", "transfer.json", "transfer.lock" }.Select(name => Path.Combine(directory, name)).ToArray();
        foreach (var path in paths)
        {
            for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("下载目录包含链接，未删除文件。");
            }
        }
        if (!Directory.Exists(directory)) return;
        // 与传输核心共用排他锁，避免外部实例尚未归还文件时清理检查点。
        using (var exclusive = new FileStream(paths[3], FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            foreach (var path in paths.Take(3)) File.Delete(path);
        File.Delete(paths[3]);
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory, false);
    }

    public static FileStream OpenRead(DownloadTask task)
    {
        task.Validate();
        if (task.State != DownloadTaskState.Completed) throw new InvalidOperationException("下载尚未完成。");
        var path = Path.GetFullPath(task.CompletedPath);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
            throw new IOException("离线播放需要本地磁盘文件，当前目录位于网络驱动器。");
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("下载文件路径已被替换为链接，请检查本地目录。");
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != task.DownloadedBytes)
        {
            file.Dispose();
            throw new InvalidDataException("本地下载文件大小已变化，请重新下载。");
        }
        return file;
    }
}
