using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow
{
    private async Task RequestTitleAsync(SeerrTitle title, CancellationToken token)
    {
        using var client = new SeerrClient(_connection ?? throw new InvalidOperationException());
        var options = await client.GetRequestOptionsAsync(title.MediaType, title.TmdbId, token);
        token.ThrowIfCancellationRequested();
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        void Text(string value) => panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Text($"{title.Name}\n目标：{_connection.BaseUri}\n用户：{_connection.UserName}");
        Text("提交会创建 Seerr 请求，可能自动批准并触发下载。选择版本和季后提交；取消不会发送请求。");
        Text(options.Quota.Describe(title.MediaType == CatalogMediaType.Movie ? "部" : "季"));
        foreach (var warning in options.Warnings) Text(warning);
        var quality = new ComboBox { Header = "请求版本", HorizontalAlignment = HorizontalAlignment.Stretch };
        quality.Items.Add(new ComboBoxItem { Content = "普通版本", IsEnabled = options.CanNormal && !options.NormalBlocked });
        quality.Items.Add(new ComboBoxItem { Content = "4K", IsEnabled = options.Can4K && !options.FourKBlocked });
        quality.SelectedIndex = options.CanNormal && !options.NormalBlocked ? 0 : options.Can4K && !options.FourKBlocked ? 1 : 0;
        panel.Children.Add(quality);
        var seasons = new List<(SeerrRequestSeason Season, CheckBox Box)>();
        foreach (var season in options.Seasons)
        {
            var box = new CheckBox { Content = $"第 {season.Number} 季 · {(season.Episodes is { } episodes ? $"{episodes} 集" : "集数未知")}" };
            seasons.Add((season, box)); panel.Children.Add(box);
        }
        var advanced = new StackPanel { Spacing = 10 };
        var destination = new ComboBox { Header = "普通版请求目标", HorizontalAlignment = HorizontalAlignment.Stretch };
        destination.Items.Add(new ComboBoxItem { Content = "使用服务端默认目标" });
        foreach (var target in options.Destinations) destination.Items.Add(new ComboBoxItem { Content = target.Name, Tag = target });
        destination.SelectedIndex = 0;
        var profile = new ComboBox { Header = "质量配置", DisplayMemberPath = "Name", HorizontalAlignment = HorizontalAlignment.Stretch };
        var folder = new ComboBox { Header = "保存目录", HorizontalAlignment = HorizontalAlignment.Stretch };
        advanced.Children.Add(destination); advanced.Children.Add(profile); advanced.Children.Add(folder); panel.Children.Add(advanced);
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap }; panel.Children.Add(validation);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = "确认 Seerr 请求",
            Content = new ScrollViewer { Content = panel, MaxHeight = 530 }, PrimaryButtonText = "提交请求", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        SeerrRequestSelection Selection()
        {
            var target = quality.SelectedIndex == 0 ? (destination.SelectedItem as ComboBoxItem)?.Tag as SeerrRequestDestination : null;
            return new(quality.SelectedIndex == 1, seasons.Where(s => s.Box.IsChecked == true).Select(s => s.Season.Number).ToArray(),
                target?.Id, target is null ? null : (profile.SelectedItem as SeerrRequestProfile)?.Id,
                target is null ? null : folder.SelectedItem as string, target?.DefaultLanguageProfileId);
        }
        var updating = false;
        void Update()
        {
            if (updating) return;
            updating = true;
            try
            {
                var is4K = quality.SelectedIndex == 1;
                advanced.Visibility = !is4K && options.Destinations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                foreach (var (season, box) in seasons)
                {
                    box.IsEnabled = !(is4K ? season.FourKBlocked : season.NormalBlocked);
                    if (!box.IsEnabled) box.IsChecked = false;
                    ToolTipService.SetToolTip(box, box.IsEnabled ? "可选择请求" : "此版本已请求、可用或被屏蔽");
                }
                try { SeerrClient.ValidateRequestSelection(options, Selection()); validation.Text = "提交前将再次核对状态、额度和目标配置。"; dialog.IsPrimaryButtonEnabled = true; }
                catch (SeerrRequestValidationException error) { validation.Text = error.Message; dialog.IsPrimaryButtonEnabled = false; }
            }
            finally { updating = false; }
        }
        destination.SelectionChanged += (_, _) =>
        {
            var target = (destination.SelectedItem as ComboBoxItem)?.Tag as SeerrRequestDestination;
            profile.ItemsSource = target?.Profiles; folder.ItemsSource = target?.RootFolders;
            profile.SelectedItem = target?.Profiles.FirstOrDefault(p => p.Id == target.DefaultProfileId);
            folder.SelectedItem = target?.RootFolders.FirstOrDefault(path => path == target.DefaultRootFolder);
            profile.Visibility = folder.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
            Update();
        };
        profile.Visibility = folder.Visibility = Visibility.Collapsed;
        quality.SelectionChanged += (_, _) => Update(); profile.SelectionChanged += (_, _) => Update(); folder.SelectionChanged += (_, _) => Update();
        foreach (var (_, box) in seasons) { box.Checked += (_, _) => Update(); box.Unchecked += (_, _) => Update(); }
        Update(); _detailDialog = dialog;
        using var cancellation = token.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
        ContentDialogResult choice;
        try { choice = await dialog.ShowAsync(); } finally { _detailDialog = null; }
        token.ThrowIfCancellationRequested();
        if (choice != ContentDialogResult.Primary) return;
        var receipt = await client.SubmitRequestAsync(title.MediaType, title.TmdbId, Selection(), token);
        if (_closed) return;
        ClearRequests(); RequestLabel.Text = "请求已提交，请刷新查看最新列表。"; QuotaLabel.Text = "请求后额度可能已变化，请刷新额度。";
        if (_catalogPage is not null) CatalogLabel.Text = "目录为提交前的状态，请刷新当前列表。";
        Status.Message = $"已回读确认请求 #{receipt.RequestId}：{(receipt.Status == 1 ? "待批准" : receipt.Status == 2 ? "已批准" : receipt.Status == 3 ? "已拒绝" : receipt.Status == 4 ? "失败" : receipt.Status == 5 ? "已完成" : "状态未知")}。";
        Status.Severity = InfoBarSeverity.Informational; Status.IsOpen = true;
    }
}
