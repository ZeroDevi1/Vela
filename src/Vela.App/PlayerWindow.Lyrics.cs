using Microsoft.UI.Xaml;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>当前音频歌词，未读取或失败时为 null，成功后在本窗口内复用。</summary>
    private MediaLyrics? _lyrics;
    /// <summary>歌词读取任务；关闭必须等待取消完成后才能释放客户端。</summary>
    private Task _lyricsTask = Task.CompletedTask;

    /// <summary>切换歌词面板并按需读取；失败后再次打开允许显式重试。</summary>
    /// <param name="sender">当前音频窗口的歌词按钮。</param>
    /// <param name="e">用户点击事件。</param>
    private async void LyricsClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || _switchingEpisode || _item.Type is not ("Audio" or "AudioBook")) return;
        if (LyricsPanel.Visibility == Visibility.Visible)
        {
            LyricsPanel.Visibility = Visibility.Collapsed;
            return;
        }
        LyricsPanel.Visibility = Visibility.Visible;
        if (_lyrics is not null) return;
        // 同一窗口只允许一个读取；隐藏面板不取消请求，关闭窗口才取消。
        if (_lyricsTask.IsCompleted) _lyricsTask = ReadLyricsAsync();
        await _lyricsTask;
    }

    /// <summary>读取歌词并隔离失败显示；关闭后的响应不得修改 UI。</summary>
    /// <returns>成功、显式失败或窗口取消后完成，供关闭流程等待。</returns>
    private async Task ReadLyricsAsync()
    {
        LyricsText.Text = "正在读取歌词…";
        try
        {
            var lyrics = await _client.GetLyricsAsync(_item.Id, _lifetime.Token);
            if (_closed) return;
            _lyrics = lyrics;
            LyricsText.Text = lyrics.FullText.Length == 0 ? "暂无歌词。" : lyrics.FullText;
            CurrentLyric.Text = lyrics.At(_positionTicks);
        }
        catch (OperationCanceledException) when (_closed) { /* 关闭流程主动取消，不再向已关闭窗口写入。 */ }
        catch (Exception error)
        {
            // 歌词是独立读取，不终止音频；只显示异常类别，避免 URL 或凭据进入界面。
            if (!_closed) LyricsText.Text = $"歌词读取失败（{error.GetType().Name}）。关闭歌词面板后重新打开可重试。";
        }
    }
}
