using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private sealed record PartsSection(IReadOnlyList<MediaItem>? Items, string? Error);
    /// <summary>分段列表的公开绑定模型，持有实际条目和来源身份，不借用主影片的播放状态。</summary>
    /// <remarks>展示文字默认中文，渲染时按当前语言初始化；标题、摘要及按钮文字不参与身份判断或播放定位。</remarks>
    public sealed record PartRow(MediaItem Item, Guid AccountId, string ParentId, int Ordinal)
    {
        public string Title { get; init; } = $"第 {Ordinal} 段 · {Item.Name}";
        public string Summary { get; init; } = (Item.RunTimeTicks is > 0 and { } duration ? $"时长 {TimeSpan.FromTicks(duration):h\\:mm\\:ss}" : "时长未知")
            + (Item.PositionTicks > 0 ? $" · 本段上次播放到 {TimeSpan.FromTicks(Item.PositionTicks):h\\:mm\\:ss}" : " · 本段无续播记录");
        public string PlayLabel { get; init; } = "播放此段";
        public string RestartLabel { get; init; } = "从头播放此段";
    }
    private async Task<PartsSection> ReadPartsSectionAsync(MediaServerClient client, string userId, MediaItem item, CancellationToken token)
    {
        if (item.Type != "Movie") return new([], null);
        try { return new(await client.GetAdditionalPartsAsync(userId, item.Id, token), null); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or System.IO.InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or OperationCanceledException or InvalidOperationException)
        { return new(null, error is HttpRequestException { StatusCode: { } status }
            ? FormatInterfaceText("PartsHttpError", "分段读取失败（HTTP {0}），可刷新重试。", (int)status)
            : FormatInterfaceText("PartsReadError", "分段读取失败（{0}），可刷新重试。", error.GetType().Name)); }
    }
    private void RenderPartsSection(MediaItem parent, ServerAccount account, PartsSection section)
    {
        DetailPartsSection.Visibility = parent.Type == "Movie" ? Visibility.Visible : Visibility.Collapsed;
        // 附加段为空不构造虚假多 CD 列表。主片位置只出现在主片自己的行中。
        DetailPartsRows.ItemsSource = section.Items is { Count: > 0 } parts
            ? new[] { parent }.Concat(parts).Select((item, index) => new PartRow(item, account.Id, parent.Id, index + 1)
            {
                Title = FormatInterfaceText("PartsTitle", "第 {0} 段 · {1}", index + 1, item.Name),
                Summary = (item.RunTimeTicks is > 0 and { } duration
                    ? FormatInterfaceText("PartsDuration", "时长 {0}", TimeSpan.FromTicks(duration).ToString(@"h\:mm\:ss")) : InterfaceText("PartsUnknownDuration", "时长未知"))
                    + " · " + (item.PositionTicks > 0
                    ? FormatInterfaceText("PartsPosition", "本段上次播放到 {0}", TimeSpan.FromTicks(item.PositionTicks).ToString(@"h\:mm\:ss")) : InterfaceText("PartsNoResume", "本段无续播记录")),
                PlayLabel = InterfaceText("PartsPlay", "播放此段"),
                RestartLabel = InterfaceText("PartsRestart", "从头播放此段")
            }).ToArray() : Array.Empty<PartRow>();
        DetailPartsStatus.Text = section.Error ?? (section.Items is { Count: > 0 } items
            ? FormatInterfaceText("PartsCount", "共 {0} 段，按服务器顺序显示。请选择分段播放；每段使用自己的续播位置。", items.Count + 1) : InterfaceText("PartsNone", "服务器未返回附加分段。"));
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
                throw new InvalidDataException(InterfaceText("PartsChanged", "分段关联已变化，请刷新后重选。"));
            var actual = await client.GetItemAsync(account.UserId, part.Item.Id, token);
            if (actual.Id != part.Item.Id || actual.Type is not ("Movie" or "Video" or "Episode") || actual.IsFolder) throw new InvalidDataException(InterfaceText("PartsIdentityChanged", "分段身份已变化。"));
            await PlayItemAsync(restart ? actual with { PositionTicks = 0 } : actual, account, token);
        });
    }
}
