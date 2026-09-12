using Microsoft.UI.Xaml;
using Vela.Domain;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private BangumiCalendarWindow? _bangumiWindow;
    private void BangumiClicked(object sender, RoutedEventArgs e)
    {
        if (_bangumiWindow is null)
        {
            var window = new BangumiCalendarWindow(Root.ActualTheme, OpenBangumiTitleAsync);
            window.Closed += (_, _) => { if (ReferenceEquals(_bangumiWindow, window)) _bangumiWindow = null; };
            _bangumiWindow = window;
        }
        _bangumiWindow.Activate();
    }
    private async Task OpenBangumiTitleAsync(CatalogIdentity identity)
    {
        if (_closed || _operation is not null) throw new InvalidOperationException("发现窗口正在处理其他操作，请稍后再打开关联作品。");
        if (_client is null) throw new InvalidOperationException("请先在发现窗口配置 TMDB，再打开关联作品。");
        Activate();
        await RunAsync(token => ShowTitleAsync(new(identity.TmdbId, identity.MediaType, "", "", "", null, 0, null, []), token));
    }
}
