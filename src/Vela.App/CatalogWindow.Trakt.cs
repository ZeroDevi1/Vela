using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private async Task ShowTraktRatingAsync(CatalogTitle title, CancellationToken token)
    {
        string message;
        try
        {
            var store = new TraktConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "trakt.bin"));
            var state = await store.LoadAsync(token);
            if (state.Credentials is null) message = "请先在主窗口设置 → 连接服务中配置 Trakt。";
            else
            {
                using var client = new TraktClient(state.Credentials);
                var rating = await client.GetCommunityRatingAsync(new(title.MediaType, title.TmdbId), token);
                message = rating is null ? "未找到唯一的 Trakt 对应作品，未按名称猜测评分。" : rating.Rating is { } value
                    ? $"Trakt 社区评分：{value:0.0} / 10 · {rating.Votes} 票" : "Trakt 暂无可确认的社区评分（缺评分或有效票数）。";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { message = error is TraktHttpException http ? $"Trakt 评分请求失败（HTTP {http.Status}），请稍后重试。" : "无法读取 Trakt 社区评分，请检查连接或配置后重试。"; }
        await ShowDetailDialogAsync(new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title.Name + " · Trakt", Content = message, CloseButtonText = "返回作品" }, token);
    }
}
