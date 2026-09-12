using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>真实时钟回填滑块时为 true，防止回填触发新的 seek。</summary>
    private bool _syncingPosition;
    /// <summary>用户连续拖动期间合并 seek；250 ms 无变化后提交最终位置，关闭时停止。</summary>
    private readonly DispatcherTimer _seekTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    /// <summary>当前版本已加载的外部字幕服务器索引到 MPV sid 映射；窗口关闭后丢弃。</summary>
    private readonly Dictionary<int, string> _externalSubtitleIds = [];

    /// <summary>读取当前引擎全文件与缓存定位能力；MPV 的 seekable=no 不排除已缓存位置可定位。</summary>
    /// <returns>当前快照；没有引擎时返回不可定位，损坏缓存结构向调用方传播。</returns>
    private PlaybackSeekState ReadSeekState() => PlaybackSeekState.Parse(
        _player?.GetText("seekable") == "yes" && _player.GetText("partially-seekable") != "yes",
        _player?.GetText("demuxer-cache-state"));

    /// <summary>统一提交绝对定位；刷新缓存范围，拒绝未缓存目标并显示原因，命令失败仍由调用方处理。</summary>
    /// <param name="seconds">非负有限目标，单位秒；不能用下载量推定缓存范围。</param>
    /// <returns>实际命令成功提交为 true；窗口不可用或目标尚不可定位时 false。</returns>
    private bool SeekTo(double seconds)
    {
        if (_closed || !_loaded || _switchingEpisode || _player is null) return false;
        // 新按钮或系统请求取代尚未提交的滑块请求，避免 250ms 后被旧目标拉回。
        _seekTimer.Stop();
        // 拖动期间缓存可能变化，不能使用上次 Tick 的能力快照执行命令。
        if (!ReadSeekState().Allows(seconds))
        {
            ShowQueueStatus("此位置尚不可跳转；请等待缓存后重试。", InfoBarSeverity.Informational);
            return false;
        }
        _player.Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "absolute+exact");
        _reportState.RequestProgress();
        return true;
    }

    /// <summary>窗口与系统按钮共用的暂停/播放控制；播放完毕后先回到开头，定位不成功则保留结束状态。</summary>
    /// <param name="pause">true 明确暂停；false 继续或从自然结束状态重播。</param>
    private void SetPaused(bool pause)
    {
        if (_closed || !_loaded || _switchingEpisode || _player is null) return;
        // EOF 后仅取消 pause 不会重新供给数据，必须先成功提交从头定位。
        if (!pause && _player.GetText("eof-reached") == "yes")
        {
            if (!SeekTo(0)) return;
            _endHandled = false;
        }
        _player.Command("set", "pause", pause ? "yes" : "no");
        if (!pause) _sleepPauseRequested = false;
        _reportState.RequestProgress();
    }

    /// <summary>收集用户选定位置；程序回填、未加载及不可 seek 的媒体不会提交命令。</summary>
    /// <param name="sender">进度滑块。</param>
    /// <param name="e">秒数变化，最终值在定时回调读取。</param>
    private void PositionChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingPosition || !_loaded || _closed || !Position.IsEnabled) return;
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    /// <summary>提交合并后的绝对位置；网络缓存不足等失败显示在播放窗口。</summary>
    /// <param name="sender">单次 seek 定时器。</param>
    /// <param name="e">到期通知。</param>
    private void CommitSeek(object? sender, object e)
    {
        _seekTimer.Stop();
        if (!_loaded || _closed || _switchingEpisode || !_canSeek || !Position.IsEnabled) return;
        try
        {
            SeekTo(Position.Value);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>媒体加载后应用窗口中当前的倍速与音量；初始化 XAML 的事件不访问未创建的引擎。</summary>
    private void ApplyPlaybackControls()
    {
        if (_player is null) return;
        _player.Command("set", "speed", Convert.ToString(SpeedChoice.SelectedItem, CultureInfo.InvariantCulture) ?? "1");
        _player.Command("set", "volume", Volume.Value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>应用用户选定的 0.25–4 倍速度，设置失败明确停止当前播放。</summary>
    /// <param name="sender">倍速选择框。</param>
    /// <param name="e">选择变化。</param>
    private void SpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _closed) return;
        try { ApplyPlaybackControls(); }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>设置 0–100 的引擎音量，不修改 Windows 系统音量。</summary>
    /// <param name="sender">音量滑块。</param>
    /// <param name="e">引擎音量百分比。</param>
    private void VolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_loaded || _closed) return;
        try { _player?.Command("set", "volume", e.NewValue.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>按真实 MPV 轨道 ID 展示音轨与字幕；不用服务端 Index 或数组位置猜测映射。</summary>
    /// <param name="sender">打开菜单的按钮。</param>
    /// <param name="e">点击事件。</param>
    private void TracksClicked(object sender, RoutedEventArgs e)
    {
        if (_player is null || !_loaded || _switchingEpisode) return;
        try
        {
            var flyout = new MenuFlyout();
            if (_source.Tracks.Count > 0) AddSourceTracks(flyout);
            var audio = new MenuFlyoutSubItem { Text = "音轨" };
            var subtitles = new MenuFlyoutSubItem { Text = "字幕" };
            // 无字幕是明确选择，与默认轨道及尚未加载分开处理。
            AddTrackChoice(subtitles, "关闭字幕", "sid", "no", _player.GetText("sid") == "no");
            var count = int.Parse(_player.GetText("track-list/count") ?? "0", CultureInfo.InvariantCulture);
            for (var index = 0; index < count; index++)
            {
                var prefix = $"track-list/{index}/";
                var type = _player.GetText(prefix + "type");
                if (type is not ("audio" or "sub")) continue;
                var id = _player.GetText(prefix + "id") ?? throw new InvalidDataException("轨道缺少身份。");
                var label = string.Join(" · ", new[] { _player.GetText(prefix + "title"), _player.GetText(prefix + "lang"),
                    _player.GetText(prefix + "codec") }.Where(value => !string.IsNullOrWhiteSpace(value)));
                if (label.Length == 0) label = $"轨道 {id}";
                AddTrackChoice(type == "audio" ? audio : subtitles, label, type == "audio" ? "aid" : "sid", id,
                    _player.GetText(prefix + "selected") == "yes");
            }
            audio.IsEnabled = audio.Items.Count > 0;
            foreach (var subtitle in _source.ExternalSubtitles.Where(subtitle => !_externalSubtitleIds.ContainsKey(subtitle.Index)))
            {
                var choice = new MenuFlyoutItem { Text = $"{subtitle.Name} · 外部", Tag = (_offer.PlaySessionId, subtitle) };
                choice.Click += ExternalSubtitleSelected;
                subtitles.Items.Add(choice);
            }
            if (_source.Tracks.Count > 0)
            {
                var native = new MenuFlyoutSubItem { Text = "当前播放流" };
                native.Items.Add(audio);
                native.Items.Add(subtitles);
                flyout.Items.Add(native);
            }
            else { flyout.Items.Add(audio); flyout.Items.Add(subtitles); }
            flyout.ShowAt((FrameworkElement)sender);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>构建固定类型和真实 ID 的菜单项，仅在用户点击后切换引擎轨道。</summary>
    /// <param name="parent">音轨或字幕子菜单。</param>
    /// <param name="label">媒体自带的显示文本，不作为命令解析。</param>
    /// <param name="property">调用方固定指定 aid 或 sid。</param>
    /// <param name="id">当前文件的 MPV 轨道 ID；字幕关闭为 no。</param>
    /// <param name="selected">引擎报告的当前选择。</param>
    private void AddTrackChoice(MenuFlyoutSubItem parent, string label, string property, string id, bool selected)
    {
        var choice = new ToggleMenuFlyoutItem { Text = label, IsChecked = selected, Tag = (_offer.PlaySessionId, property, id) };
        choice.Click += TrackSelected;
        parent.Items.Add(choice);
    }

    /// <summary>切换当前会话轨道；失败显示错误，不把菜单勾选状态当作引擎成功。</summary>
    /// <param name="sender">携带固定属性与轨道 ID 的菜单项。</param>
    /// <param name="e">选择事件。</param>
    private async void TrackSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode) return;
        try
        {
            var (session, property, id) = ((string, string, string))((ToggleMenuFlyoutItem)sender).Tag;
            if (session != _offer.PlaySessionId) return;
            _player?.Command("set", property, id);
            if (_player?.GetText(property) != id) throw new InvalidDataException("播放器未确认轨道切换。");
            if (_client.GetPlaybackMethod(_offer, _source) == PlaybackMethod.DirectPlay && SourceIndexForNativeTrack(property == "aid" ? "audio" : "sub", id) is { } index)
            {
                _trackSaveTask = RememberSelectionAsync(_item, _source, new(_source.Id, property == "aid" ? index : null, property == "sid" ? index : null));
                await _trackSaveTask;
            }
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>加载当前版本的外部文字字幕并记录引擎实际分配的 ID，防止重复载入。</summary>
    /// <param name="sender">携带协商字幕身份的菜单项。</param>
    /// <param name="e">点击事件。</param>
    private async void ExternalSubtitleSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || _player is null) return;
        try
        {
            var (session, subtitle) = ((string, PlaybackSubtitle))((MenuFlyoutItem)sender).Tag;
            if (session != _offer.PlaySessionId) return;
            LoadExternalSubtitle(subtitle);
            _trackSaveTask = RememberSelectionAsync(_item, _source, new(_source.Id, SubtitleIndex: subtitle.Index));
            await _trackSaveTask;
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>展示当前容器章节并按真实时间跳转；没有章节时提供明确空状态。</summary>
    /// <param name="sender">章节按钮。</param>
    /// <param name="e">点击事件。</param>
    private void ChaptersClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_player is null || !_loaded) return;
        try
        {
            var flyout = new MenuFlyout();
            var count = int.Parse(_player.GetText("chapter-list/count") ?? "0", CultureInfo.InvariantCulture);
            for (var index = 0; index < count; index++)
            {
                var seconds = double.Parse(_player.GetText($"chapter-list/{index}/time")
                    ?? throw new InvalidDataException("章节缺少时间。"), CultureInfo.InvariantCulture);
                var title = _player.GetText($"chapter-list/{index}/title") ?? $"章节 {index + 1}";
                var choice = new MenuFlyoutItem { Text = $"{TimeSpan.FromSeconds(seconds):hh\\:mm\\:ss} · {title}", Tag = seconds, IsEnabled = _canSeek };
                choice.Click += ChapterSelected;
                flyout.Items.Add(choice);
            }
            if (count == 0) flyout.Items.Add(new MenuFlyoutItem { Text = "此媒体没有容器章节", IsEnabled = false });
            flyout.ShowAt(MoreOptionsButton);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>按章节起点跳转，同步下一次进度上报时机。</summary>
    /// <param name="sender">携带秒数的章节菜单。</param>
    /// <param name="e">点击事件。</param>
    private void ChapterSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || !_canSeek) return;
        try
        {
            SeekTo((double)((MenuFlyoutItem)sender).Tag);
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>编辑当前会话字幕延迟、缩放和位置；保留 ASS 样式为默认，用户可明确覆盖。</summary>
    /// <param name="sender">字幕调整按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void SubtitleAdjustClicked(object sender, RoutedEventArgs e)
    {
        PlaybackOptionsFlyout.Hide();
        if (_player is null || !_loaded) return;
        try
        {
            var delay = SubtitleNumber("延迟（秒，正数延后）", "sub-delay", -10, 10, 0.1);
            var scale = SubtitleNumber("文字缩放", "sub-scale", 0.25, 4, 0.1);
            var position = SubtitleNumber("垂直位置（%，100 为原位）", "sub-pos", 0, 100, 1);
            var ass = new CheckBox { Content = "覆盖 ASS 字幕样式", IsChecked = _player.GetText("sub-ass-override") == "force" };
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(delay); content.Children.Add(scale); content.Children.Add(position); content.Children.Add(ass);
            content.Children.Add(new TextBlock { Text = "图形字幕不支持文字样式调整。", TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = ElementTheme.Dark, Title = "字幕调整",
                Content = content, PrimaryButtonText = "应用", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _player is null) return;
            // 先检查全部值，再开始改变引擎状态；非数字输入不能静默变为默认值。
            if (new[] { delay, scale, position }.Any(input => !double.IsFinite(input.Value) || input.Value < input.Minimum || input.Value > input.Maximum))
                throw new ArgumentException("字幕设置超出允许范围。");
            _player.Command("set", "sub-delay", delay.Value.ToString(CultureInfo.InvariantCulture));
            _player.Command("set", "sub-scale", scale.Value.ToString(CultureInfo.InvariantCulture));
            _player.Command("set", "sub-pos", position.Value.ToString(CultureInfo.InvariantCulture));
            _player.Command("set", "sub-ass-override", ass.IsChecked == true ? "force" : "yes");
        }
        catch (Exception error) { ShowFailure(error); }
    }

    /// <summary>从真实引擎值构造字幕数字输入；未知值视为读取失败。</summary>
    /// <param name="label">中文标题及单位。</param>
    /// <param name="property">可信代码指定的数值属性。</param>
    /// <param name="minimum">允许下限。</param>
    /// <param name="maximum">允许上限。</param>
    /// <param name="step">步进按钮增量。</param>
    /// <returns>有边界且初始值来自引擎的输入控件。</returns>
    private NumberBox SubtitleNumber(string label, string property, double minimum, double maximum, double step) => new()
    {
        Header = label, Minimum = minimum, Maximum = maximum, SmallChange = step, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        Value = double.Parse(_player!.GetText(property) ?? throw new InvalidDataException("字幕属性不可读。"), CultureInfo.InvariantCulture)
    };
}
