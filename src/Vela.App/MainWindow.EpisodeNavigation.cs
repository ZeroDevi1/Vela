using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Vela.Domain;
using Windows.Foundation;
using Windows.System;

namespace Vela.App;

public sealed partial class MainWindow
{
    private bool _syncingEpisodeRange;
    private bool _compactEpisodes;
    private sealed record EpisodeRange(int Start, string Label)
    {
        public override string ToString() => Label;
    }

    private void SyncEpisodeNavigation(MediaPage? page, int start, bool episodes)
    {
        _syncingEpisodeRange = true;
        try
        {
            EpisodeRangeChoice.ItemsSource = page?.TotalCount is int count && count > 0
                ? Enumerable.Range(0, (count + 99) / 100).Select(index => new EpisodeRange(index * 100,
                    FormatInterfaceText("EpisodeRange", "第 {0}–{1} 项", index * 100 + 1, Math.Min(count, (index + 1) * 100)))).ToArray() : [];
            EpisodeRangeChoice.SelectedIndex = start / 100;
            EpisodeRangeChoice.Visibility = episodes && page?.TotalCount is > 100 ? Visibility.Visible : Visibility.Collapsed;
            EpisodeJumpPanel.Visibility = episodes && _detailItem?.Metadata.SeriesId is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncingEpisodeRange = false; }
    }

    private async void EpisodeRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingEpisodeRange || EpisodeRangeChoice.SelectedItem is not EpisodeRange range || _detailItem is not { } detail) return;
        await RunAsync(async token =>
        {
            var page = await ReadDetailChildrenAsync(_client!, _account!.UserId, detail, range.Start, token);
            token.ThrowIfCancellationRequested();
            RenderDetailChildren(new(page, null), range.Start);
            ScrollToEpisodeRows();
        });
        // 请求失败时恢复已提交页面对应的选择。
        _syncingEpisodeRange = true;
        EpisodeRangeChoice.SelectedIndex = _detailChildrenStart / 100;
        _syncingEpisodeRange = false;
    }

    private async void EpisodeJumpClicked(object sender, RoutedEventArgs e) => await JumpToEpisodeAsync();
    private async void EpisodeNumberKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await JumpToEpisodeAsync();
    }

    private async Task JumpToEpisodeAsync()
    {
        if (_detailItem is not { Type: "Season" } season || season.Metadata.SeriesId is not { } seriesId) return;
        if (!int.TryParse(EpisodeNumberInput.Text.Trim(), out var number) || number < 0)
        {
            DetailChildrenStatus.Text = InterfaceText("EpisodeInvalidNumber", "请输入有效的非负整数集号。");
            DetailChildrenStatus.Visibility = Visibility.Visible;
            return;
        }
        await RunAsync(async token =>
        {
            var found = await _client!.FindEpisodePositionAsync(_account!.UserId, seriesId, season.Id, number, token);
            if (found is null)
            {
                DetailChildrenStatus.Text = FormatInterfaceText("EpisodeNotFound", "本季没有第 {0} 集。可使用标题搜索，或选择其他分段。", number);
                DetailChildrenStatus.Visibility = Visibility.Visible;
                return;
            }
            var start = found.Value.Offset / 100 * 100;
            var page = await ReadDetailChildrenAsync(_client, _account.UserId, season, start, token);
            token.ThrowIfCancellationRequested();
            if (!page.Items.Any(item => item.Id == found.Value.ItemId)) throw new InvalidDataException(InterfaceText("EpisodeListChanged", "剧集列表已变化，请重新定位。"));
            RenderDetailChildren(new(page, null), start);
            FocusEpisode(found.Value.ItemId);
        });
    }

    private void FocusEpisode(string itemId)
    {
        var card = ((MediaCard[])DetailEpisodes.ItemsSource).SingleOrDefault(item => item.Item.Id == itemId);
        if (card is null) return;
        // 深页定位后先加载落点及后续可见行，避免等待本页前九十多张缩略图。
        var cards = (MediaCard[])DetailEpisodes.ItemsSource;
        var index = Array.IndexOf(cards, card);
        StartPosters(cards.Skip(index).Concat(cards.Take(index)).Concat(_detailFixedCards).Where(item => item.Poster is null).ToArray());
        DetailEpisodes.SelectedItem = card;
        DetailView.UpdateLayout();
        if (DetailEpisodes.ContainerFromItem(card) is FrameworkElement row)
        {
            var point = row.TransformToVisual(DetailView).TransformPoint(new Point());
            DetailView.ChangeView(null, Math.Max(0, DetailView.VerticalOffset + point.Y - 20), null, disableAnimation: true);
            if (row is Control control) control.Focus(FocusState.Programmatic);
        }
    }

    private void ScrollToEpisodeRows()
    {
        DetailView.UpdateLayout();
        var point = DetailChildrenSection.TransformToVisual(DetailView).TransformPoint(new Point());
        DetailView.ChangeView(null, Math.Max(0, DetailView.VerticalOffset + point.Y - 20), null, disableAnimation: true);
    }
}
