using System.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Vela.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, ShelfPage> _shelfPages = [];

    /// <summary>保留完整分区数据；列表只显示当前组，滚轮交给外层页面。</summary>
    private sealed class ShelfPage(ListView list, FrameworkElement pager, Button previous, Button next, TextBlock position)
    {
        public ListView List { get; } = list;
        public FrameworkElement Pager { get; } = pager;
        public Button Previous { get; } = previous;
        public Button Next { get; } = next;
        public TextBlock Position { get; } = position;
        public MediaCard[] Cards { get; set; } = [];
        public int Start { get; set; }
        public int Capacity { get; set; } = 1;
        public bool Updating { get; set; }
        public long SourceCallback { get; set; }
        public SizeChangedEventHandler? ResizeHandler { get; set; }
    }

    private void InitializeShelves()
    {
        foreach (var list in new[] { HomeResume, HomeNextUp, HomeLibraries,
                     DetailChildren, DetailPeople, DetailRelated })
        {
            var state = new ShelfPage(list, (FrameworkElement)Root.FindName(list.Name + "Pager"),
                (Button)Root.FindName(list.Name + "Previous"), (Button)Root.FindName(list.Name + "Next"),
                (TextBlock)Root.FindName(list.Name + "Position"));
            RegisterShelf(list.Name, state);
        }
    }

    private void RegisterShelf(string key, ShelfPage state)
    {
        _shelfPages.Add(key, state);
        state.SourceCallback = state.List.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, (_, _) =>
        {
            if (state.Updating) return;
            state.Cards = (state.List.ItemsSource as IEnumerable)?.Cast<MediaCard>().ToArray() ?? [];
            state.Start = 0;
            ShowShelfPage(state);
        });
        state.ResizeHandler = (_, _) => ShowShelfPage(state);
        state.List.SizeChanged += state.ResizeHandler;
    }

    private static void ShowShelfPage(ShelfPage state)
    {
        if (state.Updating) return;
        // 与 ShelfItemStyle 的左右 Padding 和右侧 Margin 一致，避免出现半张卡片。
        var itemWidth = state.Cards.Length == 0 ? 184 : state.Cards.Max(card => card.CardWidth) + 24;
        var capacity = Math.Max(1, (int)Math.Floor(Math.Max(0, state.List.ActualWidth - 8) / itemWidth));
        var start = state.Start / capacity * capacity;
        var lastStart = Math.Max(0, (state.Cards.Length - 1) / capacity * capacity);
        state.Start = Math.Min(start, lastStart);
        state.Capacity = capacity;
        state.Updating = true;
        try
        {
            state.List.ItemsSource = state.Cards.Skip(state.Start).Take(capacity).ToArray();
        }
        finally
        {
            state.Updating = false;
        }
        state.Pager.Visibility = state.Cards.Length > capacity ? Visibility.Visible : Visibility.Collapsed;
        state.Previous.IsEnabled = state.Start > 0;
        state.Next.IsEnabled = state.Start + capacity < state.Cards.Length;
        state.Position.Text = state.Cards.Length == 0 ? "" : $"{state.Start / capacity + 1} / {(state.Cards.Length + capacity - 1) / capacity}";
    }

    private void ShelfPageClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var parts = tag.Split(':');
        if (parts.Length != 2 || !_shelfPages.TryGetValue(parts[0], out var state) || !int.TryParse(parts[1], out var direction)) return;
        state.Start = Math.Max(0, state.Start + direction * state.Capacity);
        ShowShelfPage(state);
    }
}
