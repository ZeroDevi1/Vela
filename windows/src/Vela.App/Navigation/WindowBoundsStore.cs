using Microsoft.UI.Windowing;
using Vela.Data;
using Windows.Graphics;

namespace Vela.App;

/// <summary>
/// 窗口位置、大小与最大化状态的持久化与多显示器安全恢复（主窗口与播放器窗口分别记忆，不再强制全屏/最大化）。
/// </summary>
internal static class WindowBoundsStore
{
    /// <summary>
    /// 恢复上次保存的窗口位置、尺寸与最大化状态；首次启动按默认逻辑尺寸（DIP 乘当前屏幕缩放）居中打开，
    /// 并确保窗口始终落在可见显示器工作区内（拔掉外接屏不丢失窗口）。
    /// </summary>
    public static void Restore(
        AppWindow appWindow, PreferencesStore preferences, string key, int defaultWidthDip, int defaultHeightDip)
    {
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var savedW = preferences.Get($"window.{key}.w", 0);
        var savedH = preferences.Get($"window.{key}.h", 0);
        var savedX = preferences.Get($"window.{key}.x", int.MinValue);
        var savedY = preferences.Get($"window.{key}.y", int.MinValue);
        var maximized = preferences.Get($"window.{key}.maximized", false);

        if (savedW >= 480 && savedH >= 320 && savedX != int.MinValue && savedY != int.MinValue)
        {
            var candidate = new RectInt32(savedX, savedY, savedW, savedH);
            var targetArea = DisplayArea.GetFromRect(candidate, DisplayAreaFallback.Nearest).WorkArea;
            var width = Math.Clamp(savedW, 480, targetArea.Width);
            var height = Math.Clamp(savedH, 320, targetArea.Height);
            var x = Math.Clamp(savedX, targetArea.X, Math.Max(targetArea.X, targetArea.X + targetArea.Width - width));
            var y = Math.Clamp(savedY, targetArea.Y, Math.Max(targetArea.Y, targetArea.Y + targetArea.Height - height));
            appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        else
        {
            // 按工作区比例给出舒适默认窗口尺寸（约占屏宽 78%、屏高 82%，但不超过默认上限），居中呈现。
            var width = Math.Clamp(Math.Min((int)(area.Width * 0.80), defaultWidthDip * 2), 640, area.Width - 48);
            var height = Math.Clamp(Math.Min((int)(area.Height * 0.84), defaultHeightDip * 2), 460, area.Height - 48);
            var x = area.X + (area.Width - width) / 2;
            var y = area.Y + (area.Height - height) / 2;
            appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }

        if (maximized && appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    /// <summary>保存当前窗口状态：最大化时保留最大化标记与最近一次正常窗口几何尺寸。</summary>
    public static void Save(AppWindow appWindow, PreferencesStore preferences, string key, RectInt32? lastNormalBounds)
    {
        if (appWindow.Presenter is not OverlappedPresenter presenter) return;
        var isMaximized = presenter.State == OverlappedPresenterState.Maximized;
        var bounds = isMaximized
            ? lastNormalBounds
            : (presenter.State == OverlappedPresenterState.Restored
                ? new RectInt32(appWindow.Position.X, appWindow.Position.Y, appWindow.Size.Width, appWindow.Size.Height)
                : lastNormalBounds);
        if (bounds is { Width: >= 480, Height: >= 320 } rect)
        {
            preferences.SetMany(
                ($"window.{key}.maximized", isMaximized),
                ($"window.{key}.x", rect.X),
                ($"window.{key}.y", rect.Y),
                ($"window.{key}.w", rect.Width),
                ($"window.{key}.h", rect.Height));
        }
        else
        {
            preferences.Set($"window.{key}.maximized", isMaximized);
        }
    }
}
