using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前曲目封面任务；切曲和关闭等待结束，防止客户端释放和旧封面回写竞态。</summary>
    private Task _musicArtworkTask = Task.CompletedTask;

    /// <summary>呈现当前音频标题、歌手、专辑和封面；独立网络失败仅显示封面错误，不终止播放。</summary>
    /// <returns>封面解码、明确缺图、显示失败或关闭取消后完成；由切曲和关闭流程等待。</returns>
    private async Task UpdateMusicPresentationAsync()
    {
        // 音频界面覆盖视频面板，保留底层交换链生命周期，视频条目不发起图片请求。
        var item = _item;
        MusicPanel.Visibility = item.Type is "Audio" or "AudioBook" ? Visibility.Visible : Visibility.Collapsed;
        if (MusicPanel.Visibility != Visibility.Visible) return;
        MusicName.Text = item.Name;
        MusicArtist.Text = string.Join("、", item.Metadata.Artists);
        MusicAlbum.Text = item.Metadata.Album;
        MusicCover.Source = null;
        var backdrop = item.PrimaryImageTag is null && item.BackdropImageTag is not null && item.BackdropItemId is not null;
        var tag = backdrop ? item.BackdropImageTag : item.PrimaryImageTag;
        MusicCoverStatus.Text = tag is null ? "暂无封面" : "正在加载封面…";
        if (tag is null) return;
        try
        {
            // 使用固定账号客户端和服务端图片身份；只在内存解码，不持久化媒体或凭据地址。
            var bytes = backdrop
                ? await _client.GetBackdropImageAsync(item.BackdropItemId!, tag, _lifetime.Token, 480)
                : await _client.GetPrimaryImageAsync(item.Id, tag, _lifetime.Token);
            if (_closed) return;
            if (bytes is null) { MusicCoverStatus.Text = "暂无封面"; return; }
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = 480 };
            await bitmap.SetSourceAsync(stream);
            if (_closed) return;
            MusicCover.Source = bitmap;
            MusicCoverStatus.Text = "";
        }
        catch (OperationCanceledException) when (_closed) { /* 窗口关闭主动取消，无需更新失效界面。 */ }
        catch (Exception error)
        {
            if (!_closed) MusicCoverStatus.Text = $"封面加载失败（{error.GetType().Name}）";
        }
    }
}
