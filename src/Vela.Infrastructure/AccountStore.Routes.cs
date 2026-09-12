using System.Text.Json;
using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class AccountStore
{
    /// <summary>读取一个现有账号的最新元数据；不存在或损坏时失败。</summary>
    public Task<ServerAccount> GetAsync(Guid accountId) => Task.Run(() =>
    {
        using var connection = Open();
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT metadata FROM accounts WHERE id=$id";
        read.Parameters.AddWithValue("$id", accountId.ToString("N"));
        var json = read.ExecuteScalar() as string ?? throw new InvalidDataException("账号不存在。");
        return JsonSerializer.Deserialize<ServerAccount>(json) ?? throw new InvalidDataException("账号数据损坏。");
    });

    // 只由已经验证线路的用例提交；比较旧线路快照，避免慢网络结果覆盖另一窗口的线路操作。
    internal Task<ServerAccount> UpdateRoutesAsync(ServerAccount expected, IReadOnlyList<ServerLine> lines, Uri active, bool automatic) => Task.Run(() =>
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT metadata FROM accounts WHERE id=$id";
        read.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        var json = read.ExecuteScalar() as string ?? throw new InvalidDataException("账号不存在。");
        var current = JsonSerializer.Deserialize<ServerAccount>(json) ?? throw new InvalidDataException("账号数据损坏。");
        if (current.BaseUri != expected.BaseUri || current.AutoRouteEnabled != expected.AutoRouteEnabled ||
            !AccountRouteService.GetLines(current).SequenceEqual(AccountRouteService.GetLines(expected)))
            throw new InvalidOperationException("线路配置已改变，请刷新后重试。");
        var updated = current with { Lines = lines.ToArray(), BaseUri = active, AutoRouteEnabled = automatic };
        AccountRouteService.GetLines(updated);
        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "UPDATE accounts SET metadata=$metadata WHERE id=$id";
        write.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        write.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(updated));
        if (write.ExecuteNonQuery() != 1) throw new InvalidDataException("账号更新未完成。");
        transaction.Commit();
        return updated;
    });
}
