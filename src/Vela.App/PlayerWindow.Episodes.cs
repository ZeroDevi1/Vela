using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class PlayerWindow
{
    /// <summary>列表呈现数据与服务端身份，点击事件直接使用此对象而非控件容器。</summary>
    /// <param name="Id">固定系列内的条目 ID。</param>
    /// <param name="Label">包含季集号、标题与当前播放标记的显示文本。</param>
    [Microsoft.UI.Xaml.Data.Bindable]
    public sealed record EpisodeChoice(string Id, string Label);

    /// <summary>选集浮层可见时暂停自动下一集，避免用户选择期间列表身份变化。</summary>
    private bool _episodePickerOpen;
    /// <summary>分页读取期间阻止重复加载；关闭播放器仍等待统一切换任务。</summary>
    private bool _episodeListLoading;

    /// <summary>打开或重试当前系列的完整剧集列表，点击条目即可切换。</summary>
    /// <param name="sender">控制条选集或浮层重试按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void EpisodeListClicked(object sender, RoutedEventArgs e)
    {
        if (_closed || !_loaded || _switchingEpisode || _episodeListLoading || _qualityDialogOpen || _playbackSettingsBusy || _item.Type != "Episode") return;
        _episodePickerOpen = true;
        _transitionTask = LoadEpisodeChoicesAsync();
        await _transitionTask;
    }

    /// <summary>逐页展示服务端顺序和当前播放位置；坏分页或读取失败明确提示并允许重试。</summary>
    /// <returns>完整列表加载、取消或失败提示结束后完成。</returns>
    private async Task LoadEpisodeChoicesAsync()
    {
        _episodeListLoading = _playbackSettingsBusy = true;
        EpisodeChoices.Items.Clear();
        EpisodeListRetry.Visibility = Visibility.Collapsed;
        EpisodeListStatus.Text = "正在加载剧集…";
        UpdateQueueControls();
        try
        {
            // 固定系列身份，分页偏移按服务端实际返回数推进，去重集合用于识别不稳定分页。
            var seriesId = _item.Metadata.SeriesId ?? throw new InvalidDataException("当前单集缺少系列身份。");
            var start = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            EpisodeChoice? currentRow = null;
            while (true)
            {
                var page = await _client.GetEpisodesAsync(_userId, seriesId, null, start, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                if (_item.Metadata.SeriesId != seriesId) throw new InvalidDataException("当前系列已变化，请重新打开选集。");
                foreach (var episode in page.Items)
                {
                    if (!seen.Add(episode.Id)) throw new InvalidDataException("系列分页包含重复单集，请重试。");
                    if (episode.Type != "Episode") continue;
                    // 标识包含季号、集号及标题，不用显示文本反推播放身份。
                    var ordinal = $"S{episode.Metadata.ParentIndexNumber?.ToString() ?? "?"} E{episode.Metadata.IndexNumber?.ToString() ?? "?"}";
                    var row = new EpisodeChoice(episode.Id, $"{(episode.Id == _item.Id ? "正在播放 · " : "")}{ordinal} · {episode.Name}");
                    EpisodeChoices.Items.Add(row);
                    if (episode.Id == _item.Id) currentRow = row;
                }
                start = checked(start + page.Items.Count);
                if (page.Items.Count == 0 || (page.TotalCount is { } total ? start >= total : page.Items.Count < 100)) break;
            }
            if (currentRow is null) throw new InvalidDataException("当前单集不在系列列表中，请刷新详情后重试。");
            EpisodeChoices.SelectedItem = currentRow;
            EpisodeChoices.ScrollIntoView(currentRow);
            EpisodeListStatus.Text = $"共 {EpisodeChoices.Items.Count} 集 · 点击播放";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_closed)
            {
                EpisodeChoices.Items.Clear();
                EpisodeListStatus.Text = $"剧集列表加载失败（{error.GetType().Name}），请重试。";
                EpisodeListRetry.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _episodeListLoading = _playbackSettingsBusy = false;
            if (!_closed) UpdateQueueControls();
        }
    }

    /// <summary>通过条目 ID 选择剧集；统一切换流程重新读取详情、选择版本并保存旧播放进度。</summary>
    /// <param name="sender">剧集列表。</param>
    /// <param name="e">所点击的服务端条目。</param>
    private async void EpisodeChosen(object sender, ItemClickEventArgs e)
    {
        if (_closed || _episodeListLoading || _switchingEpisode || _qualityDialogOpen || _playbackSettingsBusy || e.ClickedItem is not EpisodeChoice { Id: string id }) return;
        EpisodeListFlyout.Hide();
        if (id == _item.Id) return;
        _transitionTask = AdvanceEpisodeAsync(episodeId: id);
        await _transitionTask;
    }

    /// <summary>选集浮层关闭后恢复自动连播判定。</summary>
    /// <param name="sender">选集浮层。</param>
    /// <param name="e">关闭事件。</param>
    private void EpisodeListClosed(object sender, object e)
    {
        _episodePickerOpen = false;
    }
}
