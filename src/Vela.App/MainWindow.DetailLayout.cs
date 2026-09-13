using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Vela.App;

public sealed partial class MainWindow
{
    private void DetailColumnsSizeChanged(object sender, SizeChangedEventArgs e) => UpdateDetailLayout();

    private void UpdateDetailLayout()
    {
        if (DetailColumns is null) return;
        var hasPoster = DetailPosterPanel.Visibility == Visibility.Visible;
        var narrow = DetailColumns.ActualWidth < 600;
        DetailColumns.ColumnDefinitions[0].Width = narrow || !hasPoster ? new GridLength(1, GridUnitType.Star) : new GridLength(200);
        DetailColumns.ColumnDefinitions[1].Width = narrow || !hasPoster ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(DetailInformation, narrow || !hasPoster ? 0 : 1);
        Grid.SetRow(DetailInformation, narrow && hasPoster ? 1 : 0);
        DetailPosterPanel.Width = narrow ? 120 : 200;
        DetailPosterPanel.Height = narrow ? 180 : 300;
        DetailName.FontSize = narrow ? 28 : 40;
        DetailBackdropPanel.Height = narrow ? 420 : 560;
    }

    // 模板依据自身可用宽度响应，导航栏展开/收起与窗口缩放使用同一规则。
    private void EpisodeRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid row) return;
        var narrow = e.NewSize.Width < 520;
        var imageWidth = _compactEpisodes ? 132 : 200;
        row.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(imageWidth);
        row.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        var image = (FrameworkElement)row.Children[0];
        image.Width = narrow ? Math.Min(280, Math.Max(0, e.NewSize.Width - 24)) : imageWidth;
        image.Height = image.Width * 9 / 16;
        image.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn((FrameworkElement)row.Children[1], narrow ? 0 : 1);
        Grid.SetRow((FrameworkElement)row.Children[1], narrow ? 1 : 0);
        if (row.Children[1] is StackPanel text && text.Children[2] is TextBlock overview)
            overview.MaxLines = _compactEpisodes ? 2 : 3;
    }

    private void DetailBrowseChildrenClicked(object sender, RoutedEventArgs e)
    {
        var point = DetailChildrenSection.TransformToVisual(DetailView).TransformPoint(new Point());
        DetailView.ChangeView(null, Math.Max(0, DetailView.VerticalOffset + point.Y - 20), null);
    }

    private async void DetailSeriesClicked(object sender, RoutedEventArgs e)
    {
        if (_detailItem?.Metadata.SeriesId is not { } seriesId || _account is not { } account) return;
        await OpenDetailParentAsync(seriesId, account);
    }

    private async void DetailSeasonClicked(object sender, RoutedEventArgs e)
    {
        if (_detailItem?.Metadata.SeasonId is not { } seasonId || _account is not { } account) return;
        var episode = _detailItem;
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            var position = episode.Metadata.SeriesId is { } seriesId && episode.Metadata.IndexNumber is { } number
                ? await _client!.FindEpisodePositionAsync(account.UserId, seriesId, seasonId, number, token) : null;
            if (position is { } match && match.ItemId != episode.Id) throw new InvalidDataException("剧集索引已变化，请从所属季重新选择。");
            await OpenDetailAsync(seasonId, account, token, position?.Offset / 100 * 100 ?? 0);
            if (position is not null) FocusEpisode(episode.Id);
            _history.Push(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    private async Task OpenDetailParentAsync(string itemId, Vela.Domain.ServerAccount account)
    {
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            await OpenDetailAsync(itemId, account, token);
            _history.Push(previous);
            LibraryView.IsBackEnabled = true;
        });
    }
}
