using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Text;

namespace Vela.App;

public sealed partial class MainWindow
{
    private readonly List<string> _libraryShelfKeys = [];

    /// <summary>刷新或移除账号时解除动态分区回调，释放上一批媒体和图片。</summary>
    private void ClearLibraryShelves()
    {
        _homeLanguageUpdates.Clear();
        foreach (var key in _libraryShelfKeys)
        {
            if (!_shelfPages.Remove(key, out var state)) continue;
            state.List.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, state.SourceCallback);
            state.List.SizeChanged -= state.ResizeHandler;
            state.List.ItemsSource = null;
        }
        _libraryShelfKeys.Clear();
        HomeLibraryLatest.Children.Clear();
    }

    private MediaCard[] AddLibraryShelf(LibraryShelf shelf)
    {
        var key = $"library-{_libraryShelfKeys.Count}";
        var title = FormatInterfaceText("HomeLatest", "最近添加 · {0}", shelf.Library.Name);
        var cards = shelf.Result.Items.Select(item => new MediaCard(item, _account!.DisplayName, album: item.Type is "MusicAlbum" or "Audio")
            { PreferSeriesPoster = item.Type is "Episode" or "Season" }).ToArray();
        var section = new StackPanel { Margin = new Thickness(24, 0, 24, 0), Spacing = 12 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var open = new Button
        {
            Content = new TextBlock { Text = title + "  ›", FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 4, 8, 4)
        };
        open.Click += async (_, _) => await RunAsync(token => OpenMediaAsync(shelf.Library, token));
        header.Children.Add(open);
        var pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var previous = CreateShelfArrow(key, -1, "\uE76B", $"{title}上一组");
        var next = CreateShelfArrow(key, 1, "\uE76C", $"{title}下一组");
        var position = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        pager.Children.Add(previous);
        pager.Children.Add(position);
        pager.Children.Add(next);
        Grid.SetColumn(pager, 1);
        header.Children.Add(pager);
        section.Children.Add(header);
        var status = new TextBlock { Style = (Style)Root.Resources["QuietText"], TextWrapping = TextWrapping.Wrap };
        section.Children.Add(status);
        var list = new ListView
        {
            ItemTemplate = (DataTemplate)Root.Resources["MediaPosterTemplate"],
            ItemContainerStyle = (Style)Root.Resources["ShelfItemStyle"],
            ItemsPanel = (ItemsPanelTemplate)Root.Resources["HorizontalShelfPanel"],
            Height = cards.Length > 0 ? cards.Max(card => card.PosterHeight) + 68 : 308,
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.None
        };
        AutomationProperties.SetName(list, title);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        list.ItemClick += MediaClicked;
        RegisterShelf(key, new ShelfPage(list, pager, previous, next, position));
        _libraryShelfKeys.Add(key);
        list.ItemsSource = cards;
        SetShelfState(list, status, cards.Length, shelf.Result.Error, "HomeNoLatest", "暂无最近添加的媒体。");
        RegisterHomeLanguageUpdate(() =>
        {
            var translatedTitle = FormatInterfaceText("HomeLatest", "最近添加 · {0}", shelf.Library.Name);
            ((TextBlock)open.Content).Text = translatedTitle + "  ›";
            AutomationProperties.SetName(open, FormatInterfaceText("HomeOpenLibrary", "打开{0}媒体库", shelf.Library.Name));
            AutomationProperties.SetName(list, translatedTitle);
            SetHomeButtonLabel(previous, FormatInterfaceText("HomeShelfPrevious", "{0}上一组", translatedTitle));
            SetHomeButtonLabel(next, FormatInterfaceText("HomeShelfNext", "{0}下一组", translatedTitle));
        });
        section.Children.Add(list);
        HomeLibraryLatest.Children.Add(section);
        return cards;
    }

    private Button CreateShelfArrow(string key, int direction, string glyph, string name)
    {
        var button = new Button
        {
            Tag = $"{key}:{direction}",
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += ShelfPageClicked;
        return button;
    }
}
