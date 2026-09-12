using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>本窗口睡眠截止时间；跨曲目沿用，关闭后丢弃。</summary>
    private readonly PlaybackSleepTimer _sleep = new();
    /// <summary>独立于媒体轮询的时钟，切歌等待网络时也能消费到期事件。</summary>
    private readonly DispatcherTimer _sleepClock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>到期后的暂停意图，供异步创建的新引擎继承；明确继续播放时清除。</summary>
    private bool _sleepPauseRequested;

    /// <summary>显示与源应用一致的 15/30/60 分钟及取消选项；只有音频窗口显示此入口。</summary>
    /// <param name="sender">睡眠按钮，作为菜单锚点。</param>
    /// <param name="e">用户点击事件。</param>
    private void SleepClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed) return;
        var menu = new MenuFlyout();
        foreach (var minutes in new[] { 15, 30, 60 })
        {
            var option = new MenuFlyoutItem { Text = $"{minutes} 分钟后暂停" };
            option.Click += (_, _) => SetSleepTimer(minutes);
            menu.Items.Add(option);
        }
        var cancel = new MenuFlyoutItem { Text = "取消定时", IsEnabled = _sleep.Deadline is not null };
        cancel.Click += (_, _) => SetSleepTimer(null);
        menu.Items.Add(cancel);
        menu.ShowAt(MoreOptionsButton);
    }

    /// <summary>替换或取消倒计时；不会自动恢复已经暂停的播放，也不修改当前队列。</summary>
    /// <param name="minutes">15/30/60 分钟或表示取消的 null。</param>
    private void SetSleepTimer(int? minutes)
    {
        if (_closed) return;
        _sleep.Set(minutes, DateTimeOffset.UtcNow);
        if (minutes is null) _sleepClock.Stop(); else _sleepClock.Start();
        UpdateSleepLabel();
    }

    /// <summary>检查独立截止时间并暂停引擎；切换中的后续引擎继承暂停，失败走显式播放错误路径。</summary>
    /// <param name="sender">独立睡眠时钟。</param>
    /// <param name="e">每秒通知，系统恢复后按绝对截止时间判断。</param>
    private void SleepClockTick(object? sender, object e)
    {
        if (_closed) return;
        try
        {
            if (_sleep.TakeExpired(DateTimeOffset.UtcNow))
            {
                _sleepClock.Stop();
                _sleepPauseRequested = true;
                // 先记录暂停意图，异步切歌即使尚无引擎也不能在到期后重新起播。
                _player?.Command("set", "pause", "yes");
                _paused = true;
                UpdatePauseAppearance(false, true);
                _reportState.RequestProgress();
                UpdateSystemMedia();
                ShowQueueStatus("睡眠定时已到，播放已暂停。", InfoBarSeverity.Informational);
            }
            UpdateSleepLabel();
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>显示剩余分钟和秒；不把媒体播放位置作为倒计时来源。</summary>
    private void UpdateSleepLabel()
    {
        var remaining = _sleep.Deadline - DateTimeOffset.UtcNow;
        SleepButton.Content = remaining is { } value
            ? $"睡眠：{Math.Max(0, (int)Math.Ceiling(value.TotalSeconds)) / 60:00}:{Math.Max(0, (int)Math.Ceiling(value.TotalSeconds)) % 60:00}"
            : "睡眠定时";
    }

    /// <summary>关闭或播放失败时清除倒计时；不影响独立的最终进度上报与引擎释放。</summary>
    private void StopSleepTimer()
    {
        _sleepClock.Stop();
        _sleep.Set(null, DateTimeOffset.UtcNow);
        _sleepPauseRequested = false;
        UpdateSleepLabel();
    }
}
