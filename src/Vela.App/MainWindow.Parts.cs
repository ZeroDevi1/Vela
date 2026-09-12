using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private sealed record PartsSection(IReadOnlyList<MediaItem>? Items, string? Error);
    /// <summary>分段列表的公开绑定模型，持有实际条目和来源身份，不借用主影片的播放状态。</summary>
    public sealed record PartRow(MediaItem Item, Guid AccountId, string ParentId, int Ordinal)
    {
        public string Title => $"第 {Ordinal} 段 · {Item.Name}";
        public string Summary => (Item.RunTimeTicks is > 0 and { } duration ? $"时长 {TimeSpan.FromTicks(duration):h\\:mm\\:ss}" : "时长未知")
            + (Item.PositionTicks > 0 ? $" · 本段上次播放到 {TimeSpan.FromTicks(Item.PositionTicks):h\\:mm\\:ss}" : " · 本段无续播记录");
    }
    private static async Task<PartsSection> ReadPartsSectionAsync(MediaServerClient client, string userId, MediaItem item, CancellationToken token)
    {
        if (item.Type != "Movie") return new([], null);
        try { return new(await client.GetAdditionalPartsAsync(userId, item.Id, token), null); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or System.IO.InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or OperationCanceledException or InvalidOperationException)
        { return new(null, error is HttpRequestException { StatusCode: { } status } ? $"分段读取失败（HTTP {(int)status}），可刷新重试。" : $"分段读取失败（{error.GetType().Name}），可刷新重试。"); }
    }
    private void RenderPartsSection(MediaItem parent, ServerAccount account, PartsSection section)
    {
        DetailPartsSection.Visibility = parent.Type == "Movie" ? Visibility.Visible : Visibility.Collapsed;
        // 附加段为空不构造虚假多 CD 列表。主片位置只出现在主片自己的行中。
        DetailPartsRows.ItemsSource = section.Items is { Count: > 0 } parts
            ? new[] { parent }.Concat(parts).Select((item, index) => new PartRow(item, account.Id, parent.Id, index + 1)).ToArray() : Array.Empty<PartRow>();
        DetailPartsStatus.Text = section.Error ?? (section.Items is { Count: > 0 } items
            ? $"共 {items.Count + 1} 段，按服务器顺序显示。请选择分段播放；每段使用自己的续播位置。" : "服务器未返回附加分段。");
    }
    private async void RefreshPartsClicked(object sender, RoutedEventArgs e)
    {
        if (_detailItem is not { Type: "Movie" } item || _account is not { } account || _client is not { } client) return;
        await RunAsync(async token => { var result = await ReadPartsSectionAsync(client, account.UserId, item, token); token.ThrowIfCancellationRequested(); RenderPartsSection(item, account, result); });
    }
    private async void PlayPartClicked(object sender, RoutedEventArgs e) => await PlayPartAsync(sender, false);
    private async void RestartPartClicked(object sender, RoutedEventArgs e) => await PlayPartAsync(sender, true);
    private async Task PlayPartAsync(object sender, bool restart)
    {
        if (sender is not Button { Tag: PartRow part } || _account is not { } account || _client is not { } client
            || account.Id != part.AccountId || _detailItem?.Id != part.ParentId) return;
        await RunAsync(async token =>
        {
            if (part.Item.Id != part.ParentId && !(await client.GetAdditionalPartsAsync(account.UserId, part.ParentId, token)).Any(item => item.Id == part.Item.Id))
                throw new InvalidDataException("分段关联已变化，请刷新后重选。");
            var actual = await client.GetItemAsync(account.UserId, part.Item.Id, token);
            if (actual.Id != part.Item.Id || actual.Type is not ("Movie" or "Video" or "Episode") || actual.IsFolder) throw new InvalidDataException("分段身份已变化。");
            await PlayItemAsync(restart ? actual with { PositionTicks = 0 } : actual, account, token);
        });
    }
}
