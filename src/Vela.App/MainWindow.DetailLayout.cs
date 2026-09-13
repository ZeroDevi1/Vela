using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>详情可用宽度变化后重新排列海报、资料和剧集，不改变导航与数据绑定。</summary>
    /// <param name="sender">详情主体网格。</param>
    /// <param name="e">新的布局尺寸，单位 DIP。</param>
    private void DetailColumnsSizeChanged(object sender, SizeChangedEventArgs e) => UpdateDetailLayout();

    /// <summary>宽屏采用左图右文，季列表接在右侧资料下；单集的同季卡片横跨全宽，窄屏按图、文、列表排列。</summary>
    private void UpdateDetailLayout()
    {
        if (DetailColumns is null || DetailChildrenSection is null) return;
        // hasPoster 控制图片列是否占位；narrow 按内容区域而非窗口总宽度决定单列布局。
        var hasPoster = DetailPosterPanel.Visibility == Visibility.Visible;
        var narrow = DetailColumns.ActualWidth < 600;
        // 单集使用 16:9 剧照，其他类型使用 2:3 海报；宽度均为 DIP，限制超宽窗口中的图片体积。
        var episode = _detailItem?.Type == "Episode";
        var posterWidth = narrow ? (episode ? 280 : 144)
            : Math.Clamp(DetailColumns.ActualWidth * (episode ? 0.34 : 0.27), 220, episode ? 360 : 300);
        DetailColumns.ColumnDefinitions[0].Width = narrow || !hasPoster ? new GridLength(1, GridUnitType.Star) : new GridLength(posterWidth);
        DetailColumns.ColumnDefinitions[1].Width = narrow || !hasPoster ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(DetailInformation, narrow || !hasPoster ? 0 : 1);
        Grid.SetRow(DetailInformation, narrow && hasPoster ? 1 : 0);
        Grid.SetRowSpan(DetailPosterPanel, narrow || episode ? 1 : 2);
        Grid.SetColumn(DetailChildrenSection, narrow || !hasPoster || episode ? 0 : 1);
        Grid.SetRow(DetailChildrenSection, narrow && hasPoster || episode ? 2 : 1);
        Grid.SetColumnSpan(DetailChildrenSection, !narrow && episode && hasPoster ? 2 : 1);
        DetailPosterPanel.Width = posterWidth;
        DetailPosterPanel.Height = posterWidth * (episode ? 9d / 16 : 1.5);
        DetailName.FontSize = narrow ? 26 : 28;
        DetailBackdropPanel.Height = episode ? 280 : 400;
    }

    /// <summary>按剧集行自身的宽度排列缩略图和简介；窄行上下排列，长季使用紧凑图片。</summary>
    /// <param name="sender">当前单集的模板网格。</param>
    /// <param name="e">该行的新尺寸，单位 DIP。</param>
    private void EpisodeRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid row) return;
        // 440 DIP 以下避免简介被压成极窄一列；imageWidth 为普通/长季的横图宽度。
        var narrow = e.NewSize.Width < 440;
        var imageWidth = _compactEpisodes ? 132 : 180;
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
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }

    private async Task OpenDetailParentAsync(string itemId, Vela.Domain.ServerAccount account)
    {
        await RunAsync(async token =>
        {
            var previous = CaptureNavigation();
            await OpenDetailAsync(itemId, account, token);
            RememberNavigation(previous);
            LibraryView.IsBackEnabled = true;
        });
    }
}
