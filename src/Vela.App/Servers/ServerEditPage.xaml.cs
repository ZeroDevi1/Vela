using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Vela.Core;
using Vela.Data;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 服务器编辑页：备注、私密、STRM 原始地址、自动切换线路，以及线路管理（状态与延迟、手动切换、检测、新增、重命名、删除）。
/// 导航参数为服务器 id。所有修改即时写入 <see cref="ServerStore"/>，页面随存储与路由器的变化刷新。
/// </summary>
public sealed partial class ServerEditPage : Page
{
    private AppModel? _model;
    private NavigationHistory? _history;
    /// <summary>进入本页时的导航上下文；从本页再进入的页面沿用它（同一标签）。</summary>
    private PageContext? _context;
    private string _serverId = "";
    /// <summary>正在用存储中的值刷新控件；此时控件的变更事件不回写，避免循环。</summary>
    private bool _refreshing;

    public ServerEditPage() => InitializeComponent();

    private SavedServer? Server => _model?.Servers.Servers.FirstOrDefault(server => server.Id == _serverId);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not PageContext { Argument: string serverId } context) return;
        _model = context.App;
        _history = context.History;
        _context = context;
        _serverId = serverId;
        _model.Servers.PropertyChanged += OnStoreChanged;
        _model.LineRouter.PropertyChanged += OnStoreChanged;
        Refresh();
        // 进入页面时检测一次，让用户看到各线路的当前状态。
        if (Server is { } server && server.Lines.Any(line => !_model.LineRouter.Statuses.ContainsKey(line.Id)))
        {
            _ = _model.LineRouter.CheckLinesAsync(server.Id);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_model is null) return;
        _model.Servers.PropertyChanged -= OnStoreChanged;
        _model.LineRouter.PropertyChanged -= OnStoreChanged;
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_model is null) return;
        var server = Server;
        Editor.Visibility = server is null ? Visibility.Collapsed : Visibility.Visible;
        MissingText.Visibility = server is null ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Text = server?.DisplayName ?? "服务器";
        if (server is null) return;

        _refreshing = true;
        // 备注框有焦点时不覆盖用户正在输入的内容。
        if (NoteBox.FocusState == FocusState.Unfocused) NoteBox.Text = server.Note ?? "";
        PrivateSwitch.IsOn = server.IsPrivate;
        StrmSwitch.IsOn = server.PreferStrmOriginalPath;
        AutoRouteSwitch.IsOn = server.AutoRouteEnabled;
        _refreshing = false;

        var router = _model.LineRouter;
        var probing = router.ProbingServerIds.Contains(server.Id);
        CheckButton.IsEnabled = !probing;
        CheckProgress.IsActive = probing;
        CheckProgress.Visibility = probing ? Visibility.Visible : Visibility.Collapsed;
        ActivateButton.Visibility = server.Id == _model.Servers.ActiveServer?.Id ? Visibility.Collapsed : Visibility.Visible;
        RouteFooter.Text = server.AutoRouteEnabled
            ? "已开启自动切换：Wi-Fi / 有线网络下优先局域网线路，移动宽带下使用公网线路；当前线路连接失败时自动换用其他可达线路。手动选择的线路会在下次网络变化时重新评估。"
            : "自动切换已关闭，始终使用所选线路。";

        LineList.Children.Clear();
        foreach (var line in server.Lines)
        {
            LineList.Children.Add(LineRow(server, line, router.Statuses.GetValueOrDefault(line.Id)));
        }
    }

    // 基本设置

    private void Update(Func<SavedServer, SavedServer> change)
    {
        if (!_refreshing && Server is { } server) _model!.Servers.Update(change(server));
    }

    private void OnNoteCommitted(object sender, RoutedEventArgs e)
    {
        var note = NoteBox.Text.Trim();
        Update(server => server with { Note = note.Length == 0 ? null : note });
    }

    private void OnStrmToggled(object sender, RoutedEventArgs e) => Update(server => server with { PreferStrmOriginalPath = StrmSwitch.IsOn });

    private void OnAutoRouteToggled(object sender, RoutedEventArgs e) => Update(server => server with { AutoRouteEnabled = AutoRouteSwitch.IsOn });

    /// <summary>
    /// 开启或关闭私密都要先通过设备认证：开启前确认本机确实能解锁（否则这台服务器将无法再打开），
    /// 关闭前确认是设备所有者在操作。认证未通过时开关恢复原状。
    /// </summary>
    private async void OnPrivateToggled(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _model is null || Server is not { } server || server.IsPrivate == PrivateSwitch.IsOn) return;
        PrivacyErrorBar.IsOpen = false;
        var reason = PrivateSwitch.IsOn ? "验证身份以启用私密服务器" : "验证身份以取消私密服务器";
        PrivateSwitch.IsEnabled = false;
        try
        {
            if (await _model.Privacy.UnlockAsync(server.Id, reason))
            {
                _model.Servers.Update(server with { IsPrivate = PrivateSwitch.IsOn });
                return;
            }
            if (_model.Privacy.LastError is { } error)
            {
                PrivacyErrorBar.Message = error;
                PrivacyErrorBar.IsOpen = true;
            }
            Refresh();
        }
        finally
        {
            PrivateSwitch.IsEnabled = true;
        }
    }

    private void OnActivate(object sender, RoutedEventArgs e) => _model?.Servers.Activate(_serverId);

    private void OnAdmin(object sender, RoutedEventArgs e)
    {
        if (_context is { } context) context.History.Push(new ServerAdminScreen(_serverId), context with { Argument = null });
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_model is null || Server is not { } server) return;
        if (await ConfirmRemoveAsync(_model, server, XamlRoot)) _history?.Back();
    }

    /// <summary>确认后移除服务器及其登录信息。</summary>
    /// <returns>用户确认并已移除时为 true。</returns>
    public static async Task<bool> ConfirmRemoveAsync(AppModel model, SavedServer server, XamlRoot xamlRoot)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot, RequestedTheme = model.Theme,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = $"删除「{server.DisplayName}」？",
            Content = "将移除本机保存的登录信息，服务器上的数据不受影响。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        model.Servers.Remove(server.Id);
        return true;
    }

    // 线路

    private Button LineRow(SavedServer server, ServerLine line, LineProbeResult? status)
    {
        var isActive = line.Id == server.ActiveLineId;
        var (statusText, statusBrush) = status switch
        {
            LineProbeResult.Reachable reachable => ($"{reachable.Latency.TotalMilliseconds:F0} ms", "SystemFillColorSuccessBrush"),
            LineProbeResult.Mismatch => ("非同一服务器", "SystemFillColorCautionBrush"),
            LineProbeResult.Unreachable => ("不可达", "SystemFillColorCriticalBrush"),
            _ => ("", "TextFillColorSecondaryBrush")
        };
        var name = LineRouting.DisplayName(line);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = line.IsLAN ? "" : "", FontSize = 16 };
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = name },
                new TextBlock
                {
                    Text = line.Url.ToString(), TextTrimming = TextTrimming.CharacterEllipsis,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                }
            }
        };
        var statusLabel = new TextBlock
        {
            Text = statusText, VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources[statusBrush]
        };
        var check = new FontIcon { Glyph = "", FontSize = 14, Opacity = isActive ? 1 : 0 };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(statusLabel, 2);
        Grid.SetColumn(check, 3);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(statusLabel);
        grid.Children.Add(check);

        var row = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = Vela.DesignSystem.VelaStyles.SubtleButton, Padding = new Thickness(12, 8, 12, 8)
        };
        AutomationProperties.SetName(row, $"{name}，{line.Url}{(statusText.Length > 0 ? "，" + statusText : "")}{(isActive ? "，当前线路" : "")}");
        row.Click += (_, _) => _model?.LineRouter.SwitchManually(server.Id, line.Id);

        var rename = new MenuFlyoutItem { Text = "重命名…", Icon = new FontIcon { Glyph = "" } };
        rename.Click += async (_, _) => await RenameLineAsync(server.Id, line);
        var flyout = new MenuFlyout { Items = { rename } };
        // 至少保留一条线路。
        if (server.Lines.Count > 1)
        {
            var remove = new MenuFlyoutItem { Text = "删除", Icon = new FontIcon { Glyph = "" } };
            remove.Click += (_, _) => _model?.Servers.RemoveLine(server.Id, line.Id);
            flyout.Items.Add(remove);
        }
        row.ContextFlyout = flyout;
        return row;
    }

    private void OnCheckLines(object sender, RoutedEventArgs e)
    {
        if (_model is not null && Server is { } server) _ = _model.LineRouter.CheckLinesAsync(server.Id);
    }

    private async Task RenameLineAsync(string serverId, ServerLine line)
    {
        var box = new TextBox { Text = line.Name, PlaceholderText = "名称（留空自动命名）", MaxLength = 40 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = _model?.Theme ?? ElementTheme.Default,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "重命名线路",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) _model?.Servers.RenameLine(serverId, line.Id, box.Text);
    }

    /// <summary>新增线路：输入地址后探测并核对服务器实例 id，确认是同一台服务器才保存。</summary>
    private async void OnAddLine(object sender, RoutedEventArgs e)
    {
        if (_model is null || Server is not { } server) return;
        var address = new TextBox { Header = "地址", PlaceholderText = "例如 192.168.1.10:8096 或 media.example.com", IsSpellCheckEnabled = false };
        var name = new TextBox { Header = "名称（可选）", MaxLength = 40 };
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = _model.Theme,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "添加线路",
            Content = new StackPanel
            {
                Width = 400, Spacing = 12,
                Children =
                {
                    address, name,
                    new TextBlock
                    {
                        Text = "未写协议时自动尝试 https / http；Emby 自动补全 /emby。会核对是否为同一台服务器。", TextWrapping = TextWrapping.Wrap,
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    },
                    progress, error
                }
            },
            PrimaryButtonText = "添加",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        address.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(address.Text);
        using var cancellation = new CancellationTokenSource();
        dialog.Closing += (_, _) => cancellation.Cancel();
        dialog.PrimaryButtonClick += async (clicked, args) =>
        {
            // 探测是异步的：先阻止关闭，确认是同一台服务器后再主动关闭。
            args.Cancel = true;
            dialog.IsPrimaryButtonEnabled = false;
            progress.Visibility = Visibility.Visible;
            error.IsOpen = false;
            try
            {
                var url = await _model.LineRouter.ResolveNewLineAsync(address.Text, server, cancellation.Token);
                _model.Servers.AddLine(server.Id, url, name.Text);
                dialog.Hide();
                _ = _model.LineRouter.CheckLinesAsync(server.Id);
            }
            catch (LineException failure)
            {
                error.Message = failure.Message;
                error.IsOpen = true;
            }
            catch (OperationCanceledException)
            {
                // 对话框已关闭。
            }
            finally
            {
                progress.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(address.Text);
            }
        };
        await dialog.ShowAsync();
    }
}
