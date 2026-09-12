using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;

namespace Vela.App;

public sealed partial class TraktWindow
{
    private readonly Func<CatalogTitle, Task> _openCatalog;
    private TraktActivityPage? _activity;
    private string? _activitySubject;
    private DateTimeOffset? _activityRead;
    private async void ActivityRefreshClicked(object sender, RoutedEventArgs e) => await RunAsync(token => LoadActivityAsync((TraktActivityKind)Math.Max(0, ActivityKind.SelectedIndex),
        _activity?.Kind == (TraktActivityKind)ActivityKind.SelectedIndex ? _activity.Page : 1, token));
    private async void ActivityPreviousClicked(object sender, RoutedEventArgs e) { if (_activity is { Page: > 1 } page) await RunAsync(token => LoadActivityAsync(page.Kind, page.Page - 1, token)); }
    private async void ActivityNextClicked(object sender, RoutedEventArgs e) { if (_activity is { HasNext: true } page) await RunAsync(token => LoadActivityAsync(page.Kind, page.Page + 1, token)); }
    private async Task LoadActivityAsync(TraktActivityKind kind, int page, CancellationToken token)
    {
        try
        {
            var before = await _store.LoadAsync(token);
            if (_activitySubject is not null && _activitySubject != before.User?.Subject) ClearActivity();
            var result = await _service.GetActivityAsync(kind, page, token);
            var current = await _store.LoadAsync(token);
            if (!current.LoggedIn || current.User?.Subject != before.User?.Subject) throw new OperationCanceledException("Trakt 会话已变化。");
            token.ThrowIfCancellationRequested();
            _activity = result; _activitySubject = current.User!.Subject; _activityRead = DateTimeOffset.Now;
            ActivityKind.SelectedIndex = (int)kind; ActivityRows.ItemsSource = result.Entries;
            ActivityCount.Text = $"{current.User.UserName} · {KindName(kind)} · 第 {page} 页 · {result.Entries.Count} 项 · 读取于 {_activityRead:MM-dd HH:mm:ss}";
            if (result.Entries.Count == 0) ActivityCount.Text += " · 来源未返回记录";
        }
        catch
        {
            if (_activity is not null) ActivityCount.Text = $"{KindName(_activity.Kind)} · 第 {_activity.Page} 页 · 旧快照，读取于 {_activityRead:MM-dd HH:mm:ss}";
            throw;
        }
    }
    private async void ActivityClicked(object sender, ItemClickEventArgs e)
    {
        if (_closed || _operation is not null || e.ClickedItem is not TraktActivityEntry entry) return;
        await RunAsync(async token =>
        {
            var state = await _store.LoadAsync(token);
            if (!state.LoggedIn || state.User?.Subject != _activitySubject) { ClearActivity(); ShowStatus("Trakt 账号已变化，请重新读取记录。", InfoBarSeverity.Warning); return; }
            if (entry.Catalog is not { } identity) { ShowStatus("该记录没有电影或父剧集的 TMDB 标识，无法精确打开目录；记录仍保留。", InfoBarSeverity.Informational); return; }
            await _openCatalog(new(identity.TmdbId, identity.MediaType, entry.Title, "", "", null, 0, null, []));
        });
    }
    private void ClearActivity() { _activity = null; _activitySubject = null; _activityRead = null; ActivityRows.ItemsSource = null; ActivityCount.Text = "尚未读取记录"; }
    private static string KindName(TraktActivityKind kind) => kind switch { TraktActivityKind.History => "已看历史", TraktActivityKind.Playback => "未看完", _ => "正在观看" };
}
