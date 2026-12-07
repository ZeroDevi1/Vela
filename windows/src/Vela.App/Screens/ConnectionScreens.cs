using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Vela.Data;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>
/// 表单式页面（连接设置、服务器管理、元数据管理）的共用部分：分组、只读行、输入控件与一次提交的状态。
/// 表单输入保存在子类字段里，重建界面时用它们重新填入控件，不丢失已输入的内容。只在界面线程使用。
/// </summary>
internal abstract class FormScreen : Screen
{
    /// <summary>正在提交；期间禁用提交按钮。</summary>
    protected bool Busy { get; set; }
    /// <summary>最近一次操作的失败原因；null 为没有。</summary>
    protected string? Error { get; set; }

    /// <summary>一组：小标题 + 若干行，限制宽度以便阅读。</summary>
    protected Grid Group(string title, params UIElement?[] rows) => Group(title, 560, rows);

    /// <param name="maxWidth">分组的最大宽度；图片网格等较宽的内容用 <see cref="double.PositiveInfinity"/>。</param>
    protected Grid Group(string title, double maxWidth, params UIElement?[] rows)
    {
        var heading = new TextBlock { Text = title, Style = VelaStyles.BodyStrong };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var group = new StackPanel { Spacing = VelaTheme.SpacingS };
        group.Children.Add(heading);
        foreach (var row in rows)
        {
            if (row is not null) group.Children.Add(row);
        }
        // 用列的最大宽度而不是面板的：靠左的面板会按内容收缩，各组宽度随内容参差；列在上限内铺满可用宽度。
        var host = new Grid { Margin = new Thickness(PageMargin, 0, PageMargin, 0), Children = { group } };
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = maxWidth });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return host;
    }

    /// <summary>只读的「名称：值」行。</summary>
    protected static TextBlock Info(string name, string value) => new() { Text = $"{name}：{value}", Style = VelaStyles.Body, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };

    protected static TextBlock Note(string text) => new() { Text = text, Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap };

    protected TextBlock? ErrorText() => Error is { } error
        ? new TextBlock { Text = error, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], TextWrapping = TextWrapping.Wrap }
        : null;

    /// <summary>文本输入：每次改动写回 <paramref name="set"/> 并调用 <paramref name="changed"/>（更新提交按钮的可用状态）。</summary>
    protected static TextBox Field(string header, string placeholder, string value, Action<string> set, Action changed)
    {
        var box = new TextBox { Header = header, PlaceholderText = placeholder, Text = value, IsSpellCheckEnabled = false };
        box.TextChanged += (_, _) =>
        {
            set(box.Text);
            changed();
        };
        return box;
    }

    protected static PasswordBox Secret(string header, string value, Action<string> set, Action changed)
    {
        var box = new PasswordBox { Header = header, Password = value };
        box.PasswordChanged += (_, _) =>
        {
            set(box.Password);
            changed();
        };
        return box;
    }

    /// <summary>提交按钮 + 进行中的进度环。</summary>
    protected StackPanel Submit(Button button) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS,
        Children = { button, new ProgressRing { IsActive = Busy, Width = 20, Height = 20, Visibility = Busy ? Visibility.Visible : Visibility.Collapsed } }
    };

    /// <summary>执行一次提交：期间 <see cref="Busy"/>，失败原因写入 <see cref="Error"/>；结束后重建界面。</summary>
    protected async Task RunAsync(Func<Task> action)
    {
        Busy = true;
        Error = null;
        Refresh();
        try
        {
            await action();
        }
        catch (Exception error) when (error is MoviePilotException or SeerrException or TraktException or ApiException or IOException)
        {
            Error = error.Message;
        }
        finally
        {
            Busy = false;
            Refresh();
        }
    }
}

/// <summary>连接设置页：显示期间订阅服务的属性变化并重建界面。</summary>
internal abstract class ConnectionScreen : FormScreen
{
    /// <summary>页面显示期间监听其属性变化的服务。</summary>
    protected abstract INotifyPropertyChanged Service { get; }

    public override void Appeared()
    {
        Service.PropertyChanged += OnServiceChanged;
        Refresh();
    }

    public override void Disappeared() => Service.PropertyChanged -= OnServiceChanged;

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e) => Refresh();
}

/// <summary>MoviePilot 连接：地址、账号、密码、可选两步验证码；已连接时显示当前连接与「允许在应用中取消订阅」。</summary>
internal sealed class MoviePilotSettingsScreen : ConnectionScreen
{
    private string _url = "";
    private string _username = "";
    private string _password = "";
    private string _otp = "";
    private bool _prefilled;

    public override string Title => "MoviePilot";

    protected override INotifyPropertyChanged Service => App.Subscriptions;

    public override void Appeared()
    {
        if (!_prefilled)
        {
            _prefilled = true;
            _url = App.Subscriptions.Url;
            _username = App.Subscriptions.Username;
        }
        base.Appeared();
    }

    protected override UIElement Build()
    {
        var service = App.Subscriptions;
        UIElement? current = null;
        if (service.IsConnected)
        {
            var removal = new ToggleSwitch { Header = "允许在应用中取消订阅", IsOn = service.AllowsRemoval };
            removal.Toggled += (_, _) => service.AllowsRemoval = removal.IsOn;
            var disconnect = new Button { Content = "断开连接" };
            disconnect.Click += (_, _) => service.Disconnect();
            current = Group("当前连接", Info("地址", service.Url), Info("账号", service.Username), removal, disconnect);
        }

        var connect = new Button { Content = "连接", Style = VelaStyles.AccentButton };
        void Update() => connect.IsEnabled = !Busy && _url.Trim().Length > 0 && _username.Trim().Length > 0 && _password.Length > 0;
        Update();
        connect.Click += (_, _) => _ = RunAsync(async () =>
        {
            await service.ConnectAsync(_url, _username, _password, _otp);
            _password = "";
            _otp = "";
        });
        var form = Group(service.IsConnected ? "重新连接" : "连接 MoviePilot",
            Field("地址", "例如 https://mp.example.com", _url, value => _url = value, Update),
            Field("用户名", "", _username, value => _username = value, Update),
            Secret("密码", _password, value => _password = value, Update),
            Field("两步验证码", "未开启可留空", _otp, value => _otp = value, Update),
            Note("访问令牌与密码以 DPAPI 加密保存在本机，令牌过期后用密码自动重新登录；填写了两步验证码的账号不保存密码，过期后需重新连接。"),
            ErrorText(),
            Submit(connect));
        return Page(current, form);
    }
}

/// <summary>Seerr 连接（当前媒体服务器）：用媒体服务器账号或 Seerr 本地账号（邮箱）登录；已连接时可进入「我的请求」。</summary>
internal sealed class SeerrSettingsScreen : ConnectionScreen
{
    private string _url = "";
    private string _username = "";
    private string _password = "";
    private bool _prefilled;

    public override string Title => "Seerr";

    protected override INotifyPropertyChanged Service => App.Seerr;

    public override void Appeared()
    {
        if (!_prefilled && App.Seerr.Connection(App.Servers.ActiveServer?.Id) is { } connection)
        {
            _prefilled = true;
            _url = connection.Url;
            _username = connection.Username;
        }
        base.Appeared();
    }

    protected override UIElement Build()
    {
        var service = App.Seerr;
        var server = App.Servers.ActiveServer;
        UIElement? current = null;
        if (server is not null && service.Connection(server.Id) is { } connection)
        {
            var requests = new Button { Content = "我的请求" };
            requests.Click += (_, _) => Open(new SeerrRequestsScreen());
            var disconnect = new Button { Content = "断开连接" };
            disconnect.Click += (_, _) => service.Disconnect(server.Id);
            current = Group("当前连接",
                Info("地址", connection.Url), Info("账号", connection.Username),
                connection.Version is { } version ? Info("版本", version) : null,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS, Children = { requests, disconnect } });
        }

        var connect = new Button { Content = "连接", Style = VelaStyles.AccentButton };
        void Update() => connect.IsEnabled = !Busy && server is not null && _url.Trim().Length > 0 && _username.Trim().Length > 0 && _password.Length > 0;
        Update();
        connect.Click += (_, _) =>
        {
            if (server is null) return;
            _ = RunAsync(async () =>
            {
                await service.ConnectAsync(server.Id, _url, _username, _password, server.BaseUrl.AbsoluteUri);
                _password = "";
            });
        };
        var form = Group(current is null ? "连接 Seerr" : "重新连接",
            Field("地址", "例如 https://requests.example.com", _url, value => _url = value, Update),
            Field("账号", "媒体服务器用户名或 Seerr 邮箱", _username, value => _username = value, Update),
            Secret("密码", _password, value => _password = value, Update),
            Note($"连接只对当前媒体服务器（{server?.DisplayName ?? "未选择"}）生效。密码只用于登录，不会保存；登录会话以 DPAPI 加密保存在本机。"),
            ErrorText(),
            Submit(connect));
        return Page(current, form);
    }
}

/// <summary>Trakt 同步：填写应用凭据 → 设备码授权 → 播放时自动 scrobble。</summary>
internal sealed class TraktSettingsScreen : ConnectionScreen
{
    private string _clientId = "";
    private string _clientSecret = "";
    private bool _prefilled;

    public override string Title => "Trakt";

    protected override INotifyPropertyChanged Service => App.Trakt;

    public override void Appeared()
    {
        if (!_prefilled)
        {
            _prefilled = true;
            _clientId = App.Trakt.ClientId;
        }
        base.Appeared();
    }

    protected override UIElement Build()
    {
        var trakt = App.Trakt;
        var save = new Button { Content = "保存凭据" };
        void Update() => save.IsEnabled = _clientId.Trim().Length > 0 && _clientSecret.Trim().Length > 0;
        Update();
        save.Click += (_, _) =>
        {
            try
            {
                trakt.SaveCredentials(_clientId, _clientSecret);
                _clientSecret = "";
                Error = null;
            }
            catch (IOException error)
            {
                Error = $"无法保存凭据：{error.Message}";
            }
            Refresh();
        };
        var credentials = Group("应用凭据",
            Field("Client ID", "", _clientId, value => _clientId = value, Update),
            Secret("Client Secret", _clientSecret, value => _clientSecret = value, Update),
            Note(trakt.HasCredentials ? "已保存凭据（DPAPI 加密，仅本机当前用户可读）。" : "在 Trakt 创建应用，Redirect URI 填 urn:ietf:wg:oauth:2.0:oob。"),
            new HyperlinkButton { Content = "打开 Trakt 应用管理", NavigateUri = new Uri("https://trakt.tv/oauth/applications"), Padding = new Thickness(0) },
            save);

        var account = new List<UIElement?>();
        if (trakt.IsConnected)
        {
            var scrobble = new ToggleSwitch { Header = "播放时同步观看记录", IsOn = trakt.ScrobbleEnabled };
            scrobble.Toggled += (_, _) => trakt.ScrobbleEnabled = scrobble.IsOn;
            var disconnect = new Button { Content = "断开连接" };
            disconnect.Click += (_, _) => trakt.Disconnect();
            account.AddRange([new TextBlock { Text = "已连接", Style = VelaStyles.BodyStrong }, scrobble, disconnect]);
        }
        else if (trakt.Pending is { } pending)
        {
            var code = new TextBlock { Text = pending.UserCode, Style = VelaStyles.Title, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), IsTextSelectionEnabled = true };
            var cancel = new Button { Content = "取消" };
            cancel.Click += (_, _) => trakt.CancelAuthorization();
            account.AddRange(
            [
                new TextBlock { Text = "在浏览器打开下面的网址并输入验证码：", Style = VelaStyles.Body },
                code,
                new HyperlinkButton { Content = pending.VerificationUrl.AbsoluteUri, NavigateUri = pending.VerificationUrl, Padding = new Thickness(0) },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = VelaTheme.SpacingS,
                    Children = { new ProgressRing { IsActive = true, Width = 16, Height = 16 }, new TextBlock { Text = "等待确认…", Style = VelaStyles.BodySecondary } }
                },
                cancel
            ]);
        }
        else
        {
            var connect = new Button { Content = "连接 Trakt", Style = VelaStyles.AccentButton, IsEnabled = trakt.HasCredentials };
            connect.Click += (_, _) => _ = trakt.BeginAuthorizationAsync();
            account.Add(connect);
        }
        if ((Error ?? trakt.LastError) is { } message)
        {
            account.Add(new TextBlock { Text = message, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], TextWrapping = TextWrapping.Wrap });
        }
        account.Add(Note("只同步带有 TMDB / IMDb / TVDB id 的电影与单集；进度达到 80% 时 Trakt 记为已看。同步失败不影响播放。"));
        return Page(credentials, Group("账号", [.. account]));
    }
}
