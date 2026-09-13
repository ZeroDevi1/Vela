using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private async void ManageLibrariesClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: ServerAccount selected } || _closed) return;
        await RunAsync(async token =>
        {
            var account = await RequireStore().GetAsync(selected.Id);
            using var client = await new AccountRouteService(RequireStore()).OpenVerifiedAsync(account,
                await RequireStore().ReadTokenAsync(account.Id), token);
            var message = "";
            var attempted = false;
            while (true)
            {
                var libraries = await client.GetManageableLibrariesAsync(account.UserId, token);
                var list = new ComboBox { Header = InterfaceText("NavLibraries", "媒体库"), HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var library in libraries)
                    list.Items.Add(new ComboBoxItem { Content = library.Library.Name + " · " + (library.Hidden ? InterfaceText("LibraryHidden", "已隐藏") : InterfaceText("LibraryVisible", "显示中")), Tag = library });
                var panel = new StackPanel { Spacing = 16, MinWidth = 340 };
                panel.Children.Add(new TextBlock { Text = account.DisplayName, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = InterfaceText("LibraryVisibilityHint", "显隐同步到此服务端用户。首页与侧栏沿用服务器的媒体库顺序；隐藏后仍可在这里恢复显示。"), TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new InfoBar { IsOpen = message.Length > 0, Severity = InfoBarSeverity.Warning, Message = message });
                panel.Children.Add(list);
                if (libraries.Count == 0) panel.Children.Add(new TextBlock { Text = InterfaceText("LibraryManageEmpty", "暂无可管理的媒体库。") });
                var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
                    Title = InterfaceText("LibraryManage", "管理媒体库显隐"), Content = panel, CloseButtonText = InterfaceText("LibraryDone", "完成"), PrimaryButtonText = InterfaceText("LibraryHideSelected", "隐藏所选媒体库"),
                    IsPrimaryButtonEnabled = libraries.Count > 0, DefaultButton = ContentDialogButton.Close };
                list.SelectionChanged += (_, _) => dialog.PrimaryButtonText =
                    list.SelectedItem is ComboBoxItem { Tag: LibraryVisibility { Hidden: true } } ? InterfaceText("LibraryShowSelected", "显示所选媒体库") : InterfaceText("LibraryHideSelected", "隐藏所选媒体库");
                if (libraries.Count > 0) list.SelectedIndex = 0;
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) break;
                token.ThrowIfCancellationRequested();
                var choice = (LibraryVisibility)((ComboBoxItem)list.SelectedItem).Tag;
                attempted = true;
                if (_account?.Id == account.Id) InvalidateHomeCache();
                try
                {
                    await client.SetLibraryHiddenAsync(account.UserId, choice.Library.Id, !choice.Hidden, token);
                    message = "";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
                {
                    message = InterfaceText("LibrarySaveUnconfirmed", "未能确认保存结果。下方已重新读取服务端状态，请核对后再操作。");
                }
            }
            // 仅刷新当前浏览的同一账号，管理其他账号不改变当前页面身份。
            if (attempted && _account?.Id == account.Id)
                await EnterAccountAsync(_account, await RequireStore().ReadTokenAsync(account.Id), token);
        });
    }
}
