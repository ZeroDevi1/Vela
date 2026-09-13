using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class MainWindow
{
    private async void DetailUserStateClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _detailItem is not { } item || _account is not { } account || _client is not { } client) return;
        var favorite = Equals(button.Tag, "favorite");
        var previous = favorite ? item.IsFavorite : item.Played;
        if (!previous.HasValue) return;
        await RunAsync(async token =>
        {
            // 超时也可能已经写入服务端，不能继续将旧首页当作当前观看状态。
            InvalidateHomeCache();
            var confirmed = false;
            try
            {
                await client.SetUserStateAsync(account.UserId, item.Id, favorite, !previous.Value, token);
                confirmed = true;
                var offset = DetailView.VerticalOffset;
                await OpenDetailAsync(item.Id, account, token, _detailChildrenStart);
                DetailView.ChangeView(null, offset, null, true);
                var actual = favorite ? _detailItem?.IsFavorite : _detailItem?.Played;
                if (actual != !previous.Value)
                    DetailActionStatus.Text = InterfaceText("DetailWriteMismatch", "服务器已接受操作，但回读状态与请求不一致，请刷新确认。");
            }
            catch
            {
                // 请求中断可能发生在服务端写入之后；保留显示，阻止依据旧状态再次切换。
                if (!_closed)
                {
                    DetailFavoriteButton.IsEnabled = DetailPlayedButton.IsEnabled = false;
                    DetailActionStatus.Text = confirmed
                        ? InterfaceText("DetailRefreshFailed", "服务器已确认更新，但页面刷新失败；请刷新状态后继续操作。")
                        : InterfaceText("DetailWriteUnconfirmed", "操作未获确认，服务器状态可能已改变；请刷新状态后再操作。");
                }
                throw;
            }
        });
    }
}
