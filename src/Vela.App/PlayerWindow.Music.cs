using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>明确请求当前版本的兼容音频；失败后仍可重试，不自动跳过曲目或恢复直放。</summary>
    /// <param name="sender">兼容音频按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void CompatibleAudioClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || _item.Type is not ("Audio" or "AudioBook")) return;
        _transitionTask = AdvanceEpisodeAsync(retryCompatibleAudio: true);
        await _transitionTask;
    }

    /// <summary>视频切换上一集；音频保留超过三秒先回到本曲开头的规则。</summary>
    /// <param name="sender">上一首按钮。</param>
    /// <param name="e">用户点击事件。</param>
    private async void PreviousTrackClicked(object sender, RoutedEventArgs e)
    {
        if (_audioQueue is not null) { await PlayPreviousTrackAsync(); return; }
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || _episodeListLoading || _item.Type != "Episode") return;
        _transitionTask = AdvanceEpisodeAsync(episodeDirection: -1);
        await _transitionTask;
    }

    /// <summary>窗口和系统上一首共用的三秒回退规则；失败显式显示，切换任务仍由关闭流程等待。</summary>
    /// <returns>回到本曲开头、切换完成或无需操作后完成。</returns>
    private async Task PlayPreviousTrackAsync()
    {
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || _audioQueue is null) return;
        try
        {
            if (_player?.GetPosition() is > 3)
            {
                if (SeekTo(0)) _endHandled = false;
                return;
            }
            if (_audioQueue.Adjacent(-1) is not { } index) return;
            _transitionTask = AdvanceEpisodeAsync(index);
            await _transitionTask;
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>依次切换关闭、列表和单曲循环，模式变化后重新计算末尾行为。</summary>
    /// <param name="sender">循环模式按钮。</param>
    /// <param name="e">点击事件。</param>
    private void RepeatQueueChanged(object sender, RoutedEventArgs e)
    {
        if (_audioQueue is null) return;
        _audioQueue.SetRepeat((AudioRepeat)(((int)_audioQueue.Repeat + 1) % 3));
        RepeatQueue.Content = _audioQueue.Repeat switch { AudioRepeat.All => "循环：列表", AudioRepeat.One => "循环：单曲", _ => "循环：关闭" };
        _lastEpisode = _endHandled = false;
        UpdateQueueControls();
    }

    /// <summary>切换随机顺序时保留当前曲目，后续上一首和下一首沿新顺序移动。</summary>
    /// <param name="sender">随机播放选框。</param>
    /// <param name="e">选中状态变化。</param>
    private void ShuffleQueueChanged(object sender, RoutedEventArgs e)
    {
        if (_audioQueue is null) return;
        _audioQueue.SetShuffle(ShuffleQueue.IsChecked == true);
        _lastEpisode = _endHandled = false;
        UpdateQueueControls();
    }

    /// <summary>展示完整有序队列，重复名称和 ID 用列表位置区分。</summary>
    /// <param name="sender">播放队列按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void AudioQueueClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || !_loaded || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || _audioQueue is null) return;
        _transitionTask = ChooseAudioQueueAsync();
        await _transitionTask;
    }

    /// <summary>选择队列位置期间阻止自动切换；关闭取消对话框，选择后沿用统一切换生命周期。</summary>
    /// <returns>取消、失败或所选曲目开始加载后完成。</returns>
    private async Task ChooseAudioQueueAsync()
    {
        _switchingEpisode = true;
        UpdateQueueControls();
        int? selected = null;
        try
        {
            // 随机模式展示实际顺序，选中位置再映射回原始索引；重复媒体不能按 ID 查找。
            var order = _audioQueue!.Order;
            var choices = new ListView { ItemsSource = order.Select(index => $"{index + 1}. {_audioQueue.Items[index].Name}").ToArray(),
                SelectedIndex = Enumerable.Range(0, order.Count).First(position => order[position] == _audioQueue.Index),
                SelectionMode = ListViewSelectionMode.Single, Height = 400 };
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "播放队列", Content = choices,
                PrimaryButtonText = "播放所选曲目", CloseButtonText = "取消" };
            choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0;
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && choices.SelectedIndex >= 0) selected = order[choices.SelectedIndex];
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { ShowQueueStatus($"队列打开失败（{error.GetType().Name}）。", InfoBarSeverity.Error); }
        finally
        {
            _switchingEpisode = false;
            if (!_closed) UpdateQueueControls();
        }
        if (!_closed && selected is >= 0) await AdvanceEpisodeAsync(selected);
    }
}
