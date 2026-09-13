using Microsoft.UI.Xaml;
using Vela.Domain;

namespace Vela.App;

public sealed partial class MainWindow
{
    // 只保留当前会话的首页控件和图片；切换身份或线路后必须重新读取。
    private ServerAccount? _homeCacheAccount;
    private DateTimeOffset _homeCachedAt;
    private MediaCard[] _homeCachedCards = [];
    private double _homeOffset;

    private void InvalidateHomeCache()
    {
        _homeCacheAccount = null;
        _homeCachedCards = [];
    }

    private bool TryRestoreHome(ServerAccount account)
    {
        if (_homeCacheAccount is not { } cached || cached.Id != account.Id || cached.UserId != account.UserId ||
            cached.BaseUri != account.BaseUri || DateTimeOffset.UtcNow - _homeCachedAt >= TimeSpan.FromMinutes(2) ||
            _playerWindow is not null) return false;

        var offset = _homeOffset;
        ShowHomePage();
        // 已解码图片直接复用；离页时取消的图片允许继续读取。
        StartPosters(_homeCachedCards.Where(card => card.Poster is null).ToArray());
        HomeView.UpdateLayout();
        HomeView.ChangeView(null, offset, null, disableAnimation: true);
        return true;
    }

    private void HomeViewChanged(object? sender, Microsoft.UI.Xaml.Controls.ScrollViewerViewChangedEventArgs e)
    {
        if (HomeView.Visibility == Visibility.Visible && !_showingDetail && !_showingSettings)
            _homeOffset = HomeView.VerticalOffset;
    }
}
