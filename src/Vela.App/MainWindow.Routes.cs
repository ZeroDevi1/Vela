using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class MainWindow
{
    private async void ManageRoutesClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: ServerAccount selectedAccount }) return;
        await RunAsync(async token =>
        {
            var service = new AccountRouteService(RequireStore());
            var current = await RequireStore().GetAsync(selectedAccount.Id);
            var failure = "";
            while (true)
            {
                var lines = AccountRouteService.GetLines(current);
                var list = new ComboBox { Header = InterfaceText("RouteChoice", "线路"), HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var line in lines)
                    list.Items.Add(new ComboBoxItem { Content = line.Name + (line.BaseUri == current.BaseUri ? " · " + InterfaceText("RouteCurrent", "当前") : "") + "\n" + line.BaseUri, Tag = line });
                list.SelectedIndex = lines.ToList().FindIndex(line => line.BaseUri == current.BaseUri);
                var action = new ComboBox { Header = InterfaceText("RouteAction", "操作"), HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var label in new[] { InterfaceText("RouteSelect", "切换到所选线路"), InterfaceText("RouteAdd", "添加线路"), InterfaceText("RouteDelete", "删除所选线路"), current.AutoRouteEnabled ? InterfaceText("RouteAutoDisable", "关闭自动选路") : InterfaceText("RouteAutoEnable", "启用自动选路") })
                    action.Items.Add(new ComboBoxItem { Content = label });
                var name = new TextBox { Header = InterfaceText("RouteNewName", "新线路名称"), MaxLength = 100, PlaceholderText = InterfaceText("RouteNameHint", "例如：家中局域网") };
                var address = new TextBox { Header = InterfaceText("RouteNewAddress", "新线路地址"), PlaceholderText = "https://media.example.com/jellyfin" };
                var addFields = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
                addFields.Children.Add(name); addFields.Children.Add(address);
                action.SelectionChanged += (_, _) =>
                {
                    addFields.Visibility = action.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                    list.IsEnabled = action.SelectedIndex is 0 or 2;
                };
                action.SelectedIndex = 0;
                var panel = new StackPanel { Spacing = 16, MinWidth = 340 };
                panel.Children.Add(new TextBlock { Text = FormatInterfaceText("RouteAccountStatus", "{0}\n自动选路：{1}", current.DisplayName, current.AutoRouteEnabled ? InterfaceText("On", "开启") : InterfaceText("Off", "关闭")), TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new InfoBar { IsOpen = failure.Length > 0, Message = failure, Severity = InfoBarSeverity.Error });
                panel.Children.Add(list); panel.Children.Add(action); panel.Children.Add(addFields);
                panel.Children.Add(new TextBlock { Text = InterfaceText("RouteManagementHint", "切换前校验同一服务器与用户。手动切换会关闭自动选路；视频保留进度重新连接，音频结束旧会话。自动选路优先尝试可达的局域网线路。"), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
                var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
                    Title = InterfaceText("RouteManage", "管理服务器线路"), Content = new ScrollViewer { Content = panel, MaxHeight = 530 },
                    PrimaryButtonText = InterfaceText("FilterApply", "应用"), CloseButtonText = InterfaceText("LibraryDone", "完成"), DefaultButton = ContentDialogButton.Close };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                token.ThrowIfCancellationRequested();
                try
                {
                    var line = ((ComboBoxItem)list.SelectedItem).Tag as ServerLine ?? throw new InvalidDataException();
                    current = action.SelectedIndex switch
                    {
                        0 => await service.SelectAsync(current.Id, line.Id, token),
                        1 => await service.AddAsync(current.Id, address.Text, name.Text, token),
                        2 => await service.RemoveAsync(current.Id, line.Id, token),
                        _ => await service.SetAutomaticAsync(current.Id, !current.AutoRouteEnabled, token)
                    };
                    UpdateAccounts(await RequireStore().ListAsync());
                    failure = "";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    failure = error switch
                    {
                        ArgumentException => InterfaceText("RouteInvalidInput", "请检查名称和完整 HTTP(S) 地址；线路不能重复，最多 16 条。"),
                        InvalidDataException => InterfaceText("RouteInvalidIdentity", "服务器身份或线路数据不匹配，未应用本次更改。"),
                        InvalidOperationException => InterfaceText("RouteInvalidState", "请先切换其他线路再删除当前线路；配置已改变时请重新打开。"),
                        HttpRequestException request when request.StatusCode is { } code => FormatInterfaceText("RouteHttpError", "线路验证失败（HTTP {0}），请检查权限。", (int)code),
                        HttpRequestException or OperationCanceledException => InterfaceText("RouteConnectionFailed", "线路无法连接或已超时，请检查地址和网络。"),
                        _ => FormatInterfaceText("RouteOperationFailed", "线路操作失败（{0}），请重新打开并检查配置。", error.GetType().Name)
                    };
                    continue;
                }
                // 已提交线路后浏览失败不会撤回持久化配置，用户可从账号节点重试。
                if (action.SelectedIndex == 0 || action.SelectedIndex == 3 && current.AutoRouteEnabled)
                {
                    if (_account?.Id == current.Id)
                        await EnterAccountAsync(current, await RequireStore().ReadTokenAsync(current.Id), token);
                    return;
                }
            }
        });
    }
}
