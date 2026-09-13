using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Input;

namespace Vela.App;

public sealed partial class MainWindow
{
    /// <summary>返回后可恢复的媒体位置；新导航会清空。</summary>
    private readonly Stack<NavigationEntry> _forwardHistory = new();

    /// <summary>新导航成功后保存原页并丢弃旧前进分支。</summary>
    /// <param name="previous">导航之前的完整页面。</param>
    private void RememberNavigation(NavigationEntry previous)
    {
        _history.Push(previous);
        _forwardHistory.Clear();
    }

    /// <summary>侧键一返回、侧键二前进；弹窗期间不触发底层页面导航。</summary>
    /// <param name="sender">窗口根元素。</param>
    /// <param name="e">原始指针事件；只消费侧键按下。</param>
    private async void NavigationPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // 使用变化类型，避免按住侧键时其他按钮重复触发导航。
        var update = e.GetCurrentPoint(Root).Properties.PointerUpdateKind;
        if (update is not PointerUpdateKind.XButton1Pressed and not PointerUpdateKind.XButton2Pressed) return;
        e.Handled = true;
        if (_closed || _loginDialogOpen || VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(popup => popup.Child is not ToolTip)) return;
        if (update == PointerUpdateKind.XButton1Pressed) await NavigateBackAsync();
        else if (!_showingSettings)
        {
            await RunAsync(async token =>
            {
                if (!_forwardHistory.TryPeek(out var next)) return;
                // 成功才交换历史，服务器暂不可用时仍能再次前进。
                var current = CaptureNavigation();
                await RestoreNavigationAsync(next, token);
                _forwardHistory.Pop();
                _history.Push(current);
                LibraryView.IsBackEnabled = true;
            });
        }
    }
}
