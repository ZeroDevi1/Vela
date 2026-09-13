using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    private int _cacheMiB = 200;
    private int _cacheSeconds = 180;
    private bool _playbackPreferencesLoaded;
    private bool _playbackSettingsBusy;
    private readonly PlaybackPreferencesStore _playbackPreferences = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "playback-cache.json"));
    private DateTimeOffset _cacheStatusUpdatedAt;

    // 只缓存压缩媒体包，后向缓冲单独限制为前向容量的四分之一；不写离线文件。
    private void ApplyCacheSettings(int mebibytes, int seconds)
    {
        if (_player is null) return;
        _player.Command("set", "cache", "yes");
        _player.Command("set", "cache-on-disk", "no");
        _player.Command("set", "demuxer-max-bytes", ((long)mebibytes * 1024 * 1024).ToString(CultureInfo.InvariantCulture));
        _player.Command("set", "demuxer-max-back-bytes", ((long)mebibytes * 1024 * 1024 / 4).ToString(CultureInfo.InvariantCulture));
        _player.Command("set", "cache-secs", seconds.ToString(CultureInfo.InvariantCulture));
    }

    private async void CacheSettingsClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_closed || _switchingEpisode || _player is null || _playbackSettingsBusy || _qualityDialogOpen) return;
        var size = new ComboBox { Header = "前向缓存上限（MiB）", ItemsSource = Enumerable.Range(1, 10).Select(x => x * 50).Append(_cacheMiB).Distinct().Order().ToArray(), SelectedItem = _cacheMiB, HorizontalAlignment = HorizontalAlignment.Stretch };
        var duration = new ComboBox { Header = "预读时长上限（秒）", ItemsSource = Enumerable.Range(1, 30).Select(x => x * 30).Append(_cacheSeconds).Distinct().Order().ToArray(), SelectedItem = _cacheSeconds, HorizontalAlignment = HorizontalAlignment.Stretch };
        var prefetch = new CheckBox { Content = "预加载下一集", IsChecked = _prefetchEnabled };
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(size);
        content.Children.Add(duration);
        content.Children.Add(prefetch);
        content.Children.Add(new TextBlock { Text = "下一集预加载额外使用最多三分之一前向容量和一个暂停的播放器；关闭后释放。多版本需先选择，因此不自动预加载。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        content.Children.Add(new TextBlock { Text = "达到容量或时长上限即停止预读，另留四分之一容量用于回退。缩小上限不会立即丢弃已有缓存。设置保存到本机，下次播放继续使用；缓存数据在关闭后释放。", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "播放缓存", Content = content,
            PrimaryButtonText = "应用", CloseButtonText = "取消" };
        _playbackSettingsBusy = true;
        try
        {
            using var cancellation = _lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _switchingEpisode || _player is null) return;
            var nextSize = (int)size.SelectedItem;
            var nextDuration = (int)duration.SelectedItem;
            var previousPrefetch = _prefetchEnabled;
            var previousSize = _cacheMiB;
            var previousDuration = _cacheSeconds;
            try
            {
                ApplyCacheSettings(nextSize, nextDuration);
                _prefetchEnabled = prefetch.IsChecked == true;
                _cacheMiB = nextSize; _cacheSeconds = nextDuration;
                await _playbackPreferences.UpdateAsync(current => current with { Mebibytes = nextSize, Seconds = nextDuration, PrefetchNextEpisodeEnabled = _prefetchEnabled });
            }
            catch
            {
                // 多个引擎属性并非原子提交，恢复旧值失败时由外层明确终止播放。
                _prefetchEnabled = previousPrefetch;
                _cacheMiB = previousSize; _cacheSeconds = previousDuration;
                ApplyCacheSettings(previousSize, previousDuration);
                if (_closed) return;
                ShowQueueStatus("缓存设置未能应用或保存，已恢复原设置。", InfoBarSeverity.Error);
                return;
            }
            await DrainPrefetchAsync(discard: true);
            _prefetchAttemptItem = null;
            BeginNextEpisodePrefetch();
            if (_closed) return;
            ShowQueueStatus($"缓存已设为 {_cacheMiB} MiB / {_cacheSeconds} 秒，回退缓存最多 {_cacheMiB / 4} MiB。", InfoBarSeverity.Informational);
        }
        catch (Exception error) { ShowFailure(error); }
        finally { _playbackSettingsBusy = false; }
    }

    /// <summary>每秒更新缓冲文字和预加载调度；缓冲不足时释放下一集以优先供给当前媒体，诊断失败只显示状态。</summary>
    private void UpdateCacheStatus()
    {
        if (_player is null || DateTimeOffset.UtcNow - _cacheStatusUpdatedAt < TimeSpan.FromSeconds(1)) return;
        _cacheStatusUpdatedAt = DateTimeOffset.UtcNow;
        try
        {
            var duration = _player.GetText("demuxer-cache-duration");
            var cache = _player.GetText("demuxer-cache-state");
            using var snapshot = cache is null ? null : JsonDocument.Parse(cache);
            var seconds = double.TryParse(duration, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? $"约 {value:0.#} 秒" : "时长未知";
            var amount = snapshot is not null && snapshot.RootElement.TryGetProperty("fw-bytes", out var bytes)
                && bytes.TryGetInt64(out var count) && count >= 0 ? $" · {count / 1048576d:0.#} MiB" : "";
            // MPV 的 raw-input-rate 为最近输入速率（字节/秒）；换算为 Mbps，缺失时不猜测网速。
            var inputRate = snapshot is not null && snapshot.RootElement.TryGetProperty("raw-input-rate", out var rate)
                && rate.TryGetInt64(out var bytesPerSecond) && bytesPerSecond >= 0 ? $" · 下载 {bytesPerSecond * 8d / 1_000_000:0.##} Mbps" : "";
            // 缓冲期间显示轻量状态，避免用户只能通过媒体信息弹窗识别网络停顿。
            var buffering = _player.GetText("paused-for-cache") == "yes";
            CacheStatus.Text = (buffering ? "正在缓冲 · " : "已缓存 · ") + seconds + amount + inputRate;
            CacheStatus.Visibility = buffering ? Visibility.Visible : Visibility.Collapsed;
            if (buffering)
            {
                // 已尝试的预加载不在同一集内反复重启；取消仅影响下一集，不改变当前暂停意图。
                _prefetchCancellation?.Cancel();
                ReleaseCachedPrefetch();
            }
            else BeginNextEpisodePrefetch();
        }
        catch (Exception error)
        {
            // 诊断读取失败不改变定位权限，也不打断正在正常解码的媒体。
            CacheStatus.Text = $"缓存状态不可用（{error.GetType().Name}）";
        }
    }
}
