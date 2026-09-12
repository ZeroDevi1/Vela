using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    /// <summary>等待目录窗口加载后打开搜索快照；豆瓣必须仍绑定原 MoviePilot 地址与用户，绝不按当前媒体账号解释目录 ID。</summary>
    public async Task OpenSearchResultAsync(ExternalSearchCard card)
    {
        await _initialized.Task;
        if (_closed || _operation is not null) throw new InvalidOperationException("发现窗口正在处理其他操作，请稍后打开搜索结果。");
        if (card.Catalog is not null && _client is null) throw new InvalidOperationException("请先在发现窗口配置 TMDB，再打开目录搜索结果。");
        Activate();
        await RunAsync(async token =>
        {
            if (card.Catalog is { } catalog) { await ShowTitleAsync(catalog, token); return; }
            if (card.Douban is not { } douban) throw new InvalidOperationException("搜索结果缺少目录身份。");
            var store = new MoviePilotConnectionStore(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "moviepilot.bin"));
            var connection = await store.LoadAsync(token);
            if (connection is not { Enabled: true } || connection.ApiUri != card.ConnectionUri || connection.UserName != card.ConnectionUser)
            { ShowStatus("豆瓣搜索所用的 MoviePilot 连接已变化，请回到聚合搜索刷新。", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning); return; }
            using var client = new MoviePilotClient(connection);
            await ShowDoubanAsync(client, douban, token);
        });
    }
}
