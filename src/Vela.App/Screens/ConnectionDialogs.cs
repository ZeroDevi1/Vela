using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Core;
using Vela.DesignSystem;
using Vela.Network;

namespace Vela.App;

/// <summary>外部服务（TMDB 等）的连接对话框。发现页与设置页共用。</summary>
internal static class ConnectionDialogs
{
    /// <summary>
    /// 填写或清除 TMDB 凭据。保存前用新凭据请求一次类型列表：凭据无效或 TMDB 无法访问时不保存并显示原因，对话框保持打开。
    /// </summary>
    /// <returns>凭据已保存或已清除时为 true；取消为 false。</returns>
    public static async Task<bool> EditTmdbAsync(AppModel app, XamlRoot root)
    {
        var catalog = app.Catalog;
        var box = new PasswordBox { PlaceholderText = "API Key 或 Read Access Token" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "TMDB 凭据");
        var status = new TextBlock
        {
            Style = VelaStyles.CaptionSecondary, TextWrapping = TextWrapping.Wrap,
            Text = catalog.IsConfigured ? "已保存凭据（DPAPI 加密，仅本机当前用户可读）。填写新值会替换它。" : "未配置：发现页与获奖作品不可用。"
        };
        var error = new TextBlock { Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var link = new HyperlinkButton { Content = "在 TMDB 申请 API Key", NavigateUri = new Uri("https://www.themoviedb.org/settings/api"), Padding = new Thickness(0) };
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = app.Theme, Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "TMDB", PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            SecondaryButtonText = catalog.IsConfigured ? "清除凭据" : "", IsPrimaryButtonEnabled = false,
            Content = new StackPanel { Spacing = VelaTheme.SpacingS, MinWidth = 360, Children = { box, status, link, error } }
        };
        box.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Password.Trim().Length > 0;

        void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            box.IsEnabled = false;
            try
            {
                var value = box.Password.Trim();
                await new TmdbClient(value).GenresAsync(CatalogMediaType.Movie);
                catalog.SetCredential(value);
            }
            catch (Exception failure) when (failure is TmdbException or ApiException or IOException)
            {
                args.Cancel = true;
                ShowError(failure is IOException ? $"无法保存凭据：{failure.Message}" : $"验证失败：{failure.Message}");
            }
            finally
            {
                box.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = box.Password.Trim().Length > 0;
                deferral.Complete();
            }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            try
            {
                catalog.SetCredential("");
            }
            catch (IOException failure)
            {
                args.Cancel = true;
                ShowError($"无法清除凭据：{failure.Message}");
            }
        };
        return await dialog.ShowAsync() != ContentDialogResult.None;
    }
}
