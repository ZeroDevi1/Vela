using Vela.Domain;

namespace Vela.Infrastructure;

/// <summary>每次调度重新取得固定账号的当前凭据与线路；不复用浏览页客户端，不记录播放进度。</summary>
public sealed class MediaDownloadRunner(AccountStore accounts, DownloadTaskStore settings)
{
    public async Task<DownloadResult> RunAsync(DownloadTask task, Action<DownloadTransferProgress> progress, CancellationToken token)
    {
        task.Validate();
        var networkPolicy = await settings.ReadNetworkPolicyAsync();
        DownloadNetwork.Validate(networkPolicy);
        var saved = (await accounts.ListAsync()).SingleOrDefault(x => x.Id == task.AccountId)
            ?? throw new InvalidOperationException("下载账号已移除。");
        ValidateIdentity(saved, task);
        token.ThrowIfCancellationRequested();
        var connected = await new AccountRouteService(accounts).ConnectAsync(task.AccountId, await accounts.ReadTokenAsync(task.AccountId), token);
        using var client = connected.Client;
        ValidateIdentity(connected.Account, task);
        await using var session = await client.PrepareDownloadAsync(connected.Account, task.Selection, token);
        using var transfer = new DownloadFileTransfer();
        DownloadTransferProgress latest = new(task.DownloadedBytes, task.TotalBytes);
        DownloadNetwork.Validate(networkPolicy);
        var path = await session.TransferAsync(transfer, task.TaskDirectory, value =>
        {
            latest = value; progress(value);
            DownloadNetwork.Validate(networkPolicy);
        }, token);
        return new(new FileInfo(path).Length, latest.TotalBytes, session.Extension, session.EstimatedBytes);
    }

    private static void ValidateIdentity(ServerAccount account, DownloadTask task)
    {
        if (account.Id != task.AccountId || account.ServerId != task.ServerId || account.UserId != task.UserId)
            throw new InvalidOperationException("下载账号身份已变化，请创建新任务。");
    }
}
