using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class CatalogWindow
{
    private readonly StackPanel _resumeLibrary = new() { Spacing = 8 };
    private readonly StackPanel _recentLibrary = new() { Spacing = 8 };
    private readonly TextBlock _libraryStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.65 };
    private ScrollViewer? _resumeHost, _recentHost;

    private void AddLibraryHome()
    {
        var header = new StackPanel { Spacing = 8 };
        var refresh = new Button { Content = "刷新跨服片库" };
        refresh.Click += async (_, _) => await RunAsync(LoadLibraryHomeAsync);
        header.Children.Add(refresh);
        // 上一次概览的控件先脱离旧父节点，再挂到新的布局。
        if (_libraryStatus.Parent is Panel oldHeader) oldHeader.Children.Remove(_libraryStatus);
        header.Children.Add(_libraryStatus);
        SectionList.Children.Add(header);
        if (_resumeHost is not null) _resumeHost.Content = null;
        if (_recentHost is not null) _recentHost.Content = null;
        foreach (var (name, content) in new[] { ("继续观看", _resumeLibrary), ("最近入库", _recentLibrary) })
        {
            var scroll = new ScrollViewer { Content = content, MaxHeight = 360 };
            if (ReferenceEquals(content, _resumeLibrary)) _resumeHost = scroll; else _recentHost = scroll;
            var section = new Expander { Header = name, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = scroll };
            SectionList.Children.Add(section);
        }
    }

    private async Task LoadLibraryHomeAsync(CancellationToken token)
    {
        _libraryStatus.Text = "正在读取非私密片库 · 每服每区最多 30 项";
        var service = new FederatedMediaService(_accounts);
        // 两个分区各自提交；单服失败保留在各自结果中，不影响其他服务器。
        try
        {
            var resume = await service.GetHomeAsync(true, token);
            token.ThrowIfCancellationRequested();
            RenderLibraryHome(_resumeLibrary, resume, true);
            var recent = await service.GetHomeAsync(false, token);
            token.ThrowIfCancellationRequested();
            RenderLibraryHome(_recentLibrary, recent, false);
            _libraryStatus.Text = $"读取于 {DateTime.Now:MM-dd HH:mm:ss} · 每服每区最多 30 项 · 私密账号不参与";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _libraryStatus.Text = "片库读取已取消；保留已取得的结果，可重新刷新。";
            throw;
        }
        catch (Exception)
        {
            _libraryStatus.Text = "片库读取未完成，可重新刷新。目录栏目仍可使用。";
        }
    }

    private void RenderLibraryHome(StackPanel content, FederatedMediaPage page, bool resume)
    {
        content.Children.Clear();
        foreach (var failure in page.Sources.Where(source => source.Error is not null))
            content.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Message = failure.Account.DisplayName + "：" + failure.Error });
        var rows = page.Sources.SelectMany(source => (source.Page?.Items ?? []).Select(item => (source.Account, Item: item))).ToArray();
        if (!resume) rows = rows.OrderByDescending(row => row.Item.Metadata.DateCreated).ToArray();
        if (rows.Length == 0)
            content.Children.Add(new TextBlock { Text = page.Sources.Count == 0 ? "尚无非私密账号，请在主窗口添加服务器。"
                : page.Sources.Any(source => source.Error is not null) ? "当前未取得可显示的条目，部分来源读取失败。" : "暂无条目。", TextWrapping = TextWrapping.Wrap });
        foreach (var row in rows)
        {
            var label = new StackPanel { Spacing = 4 };
            label.Children.Add(new TextBlock { Text = row.Item.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var detail = resume ? $"已观看 {TimeSpan.FromTicks(Math.Max(0, row.Item.PositionTicks)).TotalMinutes:0.#} 分钟"
                : row.Item.Metadata.DateCreated is { } created ? $"入库于 {created.LocalDateTime:yyyy-MM-dd HH:mm}" : "入库时间未知";
            label.Children.Add(new TextBlock { Text = row.Account.DisplayName + " · " + detail, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            button.Click += async (_, _) => await RunAsync(async _ =>
            {
                if (!await _openResource(row.Account.Id, row.Item.Id, null) && !_closed)
                    ShowStatus("主窗口未能打开资源，请查看提示或等待当前操作完成后重试。", InfoBarSeverity.Warning);
            });
            content.Children.Add(button);
        }
    }
}
