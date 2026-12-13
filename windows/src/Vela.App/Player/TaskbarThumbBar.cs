using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Vela.App.Player;

/// <summary>
/// Windows 任务栏缩略图预览底部的媒体控制按钮（上一集 / 播放暂停 / 下一集），基于 Win32 <c>ITaskbarList3</c>。
/// 与 <see cref="NowPlaying"/>（SMTC）互补：SMTC 负责系统媒体卡片、锁屏与硬件媒体键，本类负责任务栏悬停预览里的按钮。
/// 生命周期：随 <see cref="PlayerWindow"/> 创建（在 <c>Activate</c> 之前安装子类化以捕获 <c>TaskbarButtonCreated</c>），
/// 窗口关闭时 <see cref="Dispose"/>。只在 UI 线程使用。
/// </summary>
internal sealed class TaskbarThumbBar : IDisposable
{
    private const uint ButtonPrevious = 1;
    private const uint ButtonPlayPause = 2;
    private const uint ButtonNext = 3;

    private const uint WmNcDestroy = 0x0082;
    private const uint WmCommand = 0x0111;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDpiChanged = 0x02E0;
    private const uint ThbnClicked = 0x1800;
    private const uint MsgFltAllow = 1;
    private const int SmCxSmIcon = 49;
    private const nuint SubclassId = 0x56454C41; // "VELA"

    private const uint ThbIcon = 0x2;
    private const uint ThbTooltip = 0x4;
    private const uint ThbFlags = 0x8;
    private const uint ThbfEnabled = 0x0;
    private const uint ThbfDisabled = 0x1;

    private static readonly nint HkeyCurrentUser = unchecked((nint)(int)0x80000001);
    private const uint RrfRtRegDword = 0x00000010;

    private readonly nint _hwnd;
    private readonly PlayerSession _session;
    private readonly DispatcherQueue _dispatcher;
    private readonly uint _taskbarCreatedMsg;
    /// <summary>持有委托引用，防止子类化活跃期间被 GC 回收。</summary>
    private readonly SubclassProc _subclassProc;
    private bool _subclassed;

    private ITaskbarList3? _taskbar;
    private bool _buttonsAdded;
    private (bool IsPlaying, bool HasPrevious, bool HasNext)? _published;

    private int _iconSize;
    private bool _lightTaskbar;
    private IconSet _icons;
    private bool _disposed;

    public TaskbarThumbBar(nint hwnd, PlayerSession session, DispatcherQueue dispatcher)
    {
        _hwnd = hwnd;
        _session = session;
        _dispatcher = dispatcher;
        _subclassProc = OnWindowMessage;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarButtonCreated");

        if (_hwnd == 0) return;

        if (_taskbarCreatedMsg != 0) ChangeWindowMessageFilterEx(_hwnd, _taskbarCreatedMsg, MsgFltAllow, 0);
        ChangeWindowMessageFilterEx(_hwnd, WmCommand, MsgFltAllow, 0);

        _taskbar = CreateTaskbarList();
        if (_taskbar is null) return;

        _iconSize = QueryIconSize(_hwnd);
        _lightTaskbar = IsSystemLightTaskbar();
        _icons = IconSet.Create(_iconSize, _lightTaskbar);

        _subclassed = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
    }

    /// <summary>按会话当前状态同步任务栏按钮；状态未变化时不做任何事。可高频调用。</summary>
    public void Update()
    {
        if (_disposed || _taskbar is null) return;
        if (!_buttonsAdded)
        {
            TryAddButtons();
            return;
        }
        var state = CurrentState();
        if (state == _published) return;
        if (ApplyButtons(state, add: false)) _published = state;
    }

    private (bool IsPlaying, bool HasPrevious, bool HasNext) CurrentState() =>
        (_session.Controller.IsPlaying, _session.PreviousItem is not null, _session.NextItem is not null);

    private void TryAddButtons()
    {
        if (_disposed || _taskbar is null || _buttonsAdded) return;
        var state = CurrentState();
        if (!ApplyButtons(state, add: true)) return;
        _buttonsAdded = true;
        _published = state;
    }

    private bool ApplyButtons((bool IsPlaying, bool HasPrevious, bool HasNext) state, bool add)
    {
        if (_taskbar is null) return false;
        var buttons = new ThumbButton[]
        {
            new()
            {
                Mask = ThbIcon | ThbTooltip | ThbFlags,
                Id = ButtonPrevious,
                Icon = state.HasPrevious ? _icons.Previous : _icons.PreviousDisabled,
                Tip = "上一集",
                Flags = state.HasPrevious ? ThbfEnabled : ThbfDisabled
            },
            new()
            {
                Mask = ThbIcon | ThbTooltip | ThbFlags,
                Id = ButtonPlayPause,
                Icon = state.IsPlaying ? _icons.Pause : _icons.Play,
                Tip = state.IsPlaying ? "暂停" : "播放",
                Flags = ThbfEnabled
            },
            new()
            {
                Mask = ThbIcon | ThbTooltip | ThbFlags,
                Id = ButtonNext,
                Icon = state.HasNext ? _icons.Next : _icons.NextDisabled,
                Tip = "下一集",
                Flags = state.HasNext ? ThbfEnabled : ThbfDisabled
            }
        };
        var hr = add
            ? _taskbar.ThumbBarAddButtons(_hwnd, (uint)buttons.Length, buttons)
            : _taskbar.ThumbBarUpdateButtons(_hwnd, (uint)buttons.Length, buttons);
        return hr >= 0;
    }

    private void RefreshIconsIfChanged()
    {
        if (_disposed || _taskbar is null) return;
        var size = QueryIconSize(_hwnd);
        var light = IsSystemLightTaskbar();
        if (size == _iconSize && light == _lightTaskbar) return;

        var previous = _icons;
        _iconSize = size;
        _lightTaskbar = light;
        _icons = IconSet.Create(size, light);

        if (_buttonsAdded)
        {
            var state = CurrentState();
            if (ApplyButtons(state, add: false)) _published = state;
        }
        previous.Destroy();
    }

    private void HandleButtonClick(uint buttonId)
    {
        if (_disposed) return;
        switch (buttonId)
        {
            case ButtonPrevious when _session.PreviousItem is not null:
                _ = _session.PlayPreviousAsync();
                break;
            case ButtonPlayPause:
                _session.Controller.TogglePlayPause();
                break;
            case ButtonNext when _session.NextItem is not null:
                _ = _session.PlayNextAsync();
                break;
        }
        Update();
    }

    private nint OnWindowMessage(nint hwnd, uint msg, nuint wParam, nint lParam, nuint subclassId, nuint refData)
    {
        if (msg == WmNcDestroy)
        {
            RemoveSubclass();
            return DefSubclassProc(hwnd, msg, wParam, lParam);
        }
        if (_disposed) return DefSubclassProc(hwnd, msg, wParam, lParam);

        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            // 系统首次创建任务栏按钮或 Explorer 重启重建任务栏时重新注册。
            _buttonsAdded = false;
            _published = null;
            TryAddButtons();
        }
        else if (msg == WmCommand)
        {
            var notifyCode = (uint)((wParam >> 16) & 0xFFFF);
            var buttonId = (uint)(wParam & 0xFFFF);
            if (notifyCode == ThbnClicked && buttonId is ButtonPrevious or ButtonPlayPause or ButtonNext)
            {
                _dispatcher.TryEnqueue(() => CrashLog.Guard(() => HandleButtonClick(buttonId)));
                return 0;
            }
        }
        else if (msg is WmDpiChanged or WmSettingChange)
        {
            _dispatcher.TryEnqueue(() => CrashLog.Guard(RefreshIconsIfChanged));
        }

        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private void RemoveSubclass()
    {
        if (!_subclassed || _hwnd == 0) return;
        _subclassed = false;
        RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveSubclass();
        if (_taskbar is not null)
        {
            Marshal.ReleaseComObject(_taskbar);
            _taskbar = null;
        }
        _icons.Destroy();
    }

    private static ITaskbarList3? CreateTaskbarList()
    {
        try
        {
            var taskbar = (ITaskbarList3)(object)new TaskbarListClass();
            if (taskbar.HrInit() < 0)
            {
                Marshal.ReleaseComObject(taskbar);
                return null;
            }
            return taskbar;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return null;
        }
    }

    private static int QueryIconSize(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        var size = GetSystemMetricsForDpi(SmCxSmIcon, dpi);
        return Math.Clamp(size > 0 ? size : 16, 16, 64);
    }

    /// <summary>读取 Windows 系统任务栏主题（浅色任务栏用深色图标，深色任务栏用白色图标）。</summary>
    private static bool IsSystemLightTaskbar()
    {
        uint size = sizeof(uint);
        var status = RegGetValueW(
            HkeyCurrentUser,
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme",
            RrfRtRegDword,
            out _,
            out var value,
            ref size);
        return status == 0 && value != 0;
    }

    // 矢量 SDF 图标生成（32-bit BGRA HICON，随 DPI 与任务栏深浅色自动重建）

    private struct IconSet
    {
        public nint Previous;
        public nint PreviousDisabled;
        public nint Play;
        public nint Pause;
        public nint Next;
        public nint NextDisabled;

        public static IconSet Create(int size, bool lightTaskbar)
        {
            byte rgb = lightTaskbar ? (byte)0x1B : (byte)0xFF;
            return new IconSet
            {
                Previous = CreateGlyphIcon(size, rgb, 1.0, PreviousSdf),
                PreviousDisabled = CreateGlyphIcon(size, rgb, 0.36, PreviousSdf),
                Play = CreateGlyphIcon(size, rgb, 1.0, PlaySdf),
                Pause = CreateGlyphIcon(size, rgb, 1.0, PauseSdf),
                Next = CreateGlyphIcon(size, rgb, 1.0, NextSdf),
                NextDisabled = CreateGlyphIcon(size, rgb, 0.36, NextSdf)
            };
        }

        public void Destroy()
        {
            DestroyIfValid(ref Previous);
            DestroyIfValid(ref PreviousDisabled);
            DestroyIfValid(ref Play);
            DestroyIfValid(ref Pause);
            DestroyIfValid(ref Next);
            DestroyIfValid(ref NextDisabled);
        }

        private static void DestroyIfValid(ref nint handle)
        {
            if (handle == 0) return;
            DestroyIcon(handle);
            handle = 0;
        }
    }

    private static nint CreateGlyphIcon(int size, byte rgb, double opacity, Func<double, double, double> sdf)
    {
        var pixels = new byte[size * size * 4];
        var aa = 1.0 / size;
        for (var y = 0; y < size; y++)
        {
            var v = (y + 0.5) / size;
            for (var x = 0; x < size; x++)
            {
                var u = (x + 0.5) / size;
                var d = sdf(u, v);
                var coverage = Math.Clamp(0.5 - d / aa, 0.0, 1.0) * opacity;
                var alpha = (byte)Math.Round(coverage * 255.0);
                if (alpha == 0) continue;
                var offset = (y * size + x) * 4;
                pixels[offset] = rgb;
                pixels[offset + 1] = rgb;
                pixels[offset + 2] = rgb;
                pixels[offset + 3] = alpha;
            }
        }

        var bmi = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = size,
                Height = -size, // top-down DIB
                Planes = 1,
                BitCount = 32,
                Compression = 0
            }
        };

        nint colorBitmap = 0;
        nint maskBitmap = 0;
        try
        {
            colorBitmap = CreateDIBSection(0, ref bmi, 0, out var bits, 0, 0);
            if (colorBitmap == 0 || bits == 0) return 0;
            Marshal.Copy(pixels, 0, bits, pixels.Length);

            // 1bpp 全 0 掩码（行按 16-bit 对齐），由 32bpp alpha 通道决定透明度。
            var maskStride = ((size + 15) / 16) * 2;
            maskBitmap = CreateBitmap(size, size, 1, 1, new byte[maskStride * size]);
            if (maskBitmap == 0) return 0;

            var info = new IconInfo
            {
                IsIcon = true,
                MaskBitmap = maskBitmap,
                ColorBitmap = colorBitmap
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (colorBitmap != 0) DeleteObject(colorBitmap);
            if (maskBitmap != 0) DeleteObject(maskBitmap);
        }
    }

    private static double PlaySdf(double u, double v) =>
        RoundedTriangle(u, v, 0.31, 0.23, 0.31, 0.77, 0.75, 0.50, 0.045);

    private static double PauseSdf(double u, double v) =>
        Math.Min(
            RoundedBox(u, v, 0.34, 0.50, 0.085, 0.31, 0.035),
            RoundedBox(u, v, 0.66, 0.50, 0.085, 0.31, 0.035));

    private static double PreviousSdf(double u, double v) =>
        Math.Min(
            RoundedBox(u, v, 0.255, 0.50, 0.048, 0.27, 0.024),
            RoundedTriangle(u, v, 0.76, 0.265, 0.76, 0.735, 0.385, 0.50, 0.032));

    private static double NextSdf(double u, double v) =>
        Math.Min(
            RoundedTriangle(u, v, 0.24, 0.265, 0.24, 0.735, 0.615, 0.50, 0.032),
            RoundedBox(u, v, 0.745, 0.50, 0.048, 0.27, 0.024));

    private static double RoundedBox(double u, double v, double cx, double cy, double hx, double hy, double r)
    {
        var qx = Math.Abs(u - cx) - (hx - r);
        var qy = Math.Abs(v - cy) - (hy - r);
        var ox = Math.Max(qx, 0.0);
        var oy = Math.Max(qy, 0.0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0.0) - r;
    }

    private static double RoundedTriangle(
        double u, double v, double ax, double ay, double bx, double by, double cx, double cy, double r)
    {
        var d1 = SegmentDistance(u, v, ax, ay, bx, by);
        var d2 = SegmentDistance(u, v, bx, by, cx, cy);
        var d3 = SegmentDistance(u, v, cx, cy, ax, ay);
        var minDist = Math.Min(d1, Math.Min(d2, d3));

        var c1 = (bx - ax) * (v - ay) - (by - ay) * (u - ax);
        var c2 = (cx - bx) * (v - by) - (cy - by) * (u - bx);
        var c3 = (ax - cx) * (v - cy) - (ay - cy) * (u - cx);
        var inside = (c1 >= 0 && c2 >= 0 && c3 >= 0) || (c1 <= 0 && c2 <= 0 && c3 <= 0);
        return (inside ? -minDist : minDist) - r;
    }

    private static double SegmentDistance(double px, double py, double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var lenSq = dx * dx + dy * dy;
        var t = lenSq > 0 ? Math.Clamp(((px - x1) * dx + (py - y1) * dy) / lenSq, 0.0, 1.0) : 0.0;
        return double.Hypot(px - (x1 + t * dx), py - (y1 + t * dy));
    }

    // Win32 / COM 互操作声明

    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint subclassId, nuint refData);

    [ComImport]
    [Guid("56fdf344-fd6d-11d0-958a-006097c9a090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class TaskbarListClass;

    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(nint hwnd);
        [PreserveSig] int DeleteTab(nint hwnd);
        [PreserveSig] int ActivateTab(nint hwnd);
        [PreserveSig] int SetActiveAlt(nint hwnd);

        // ITaskbarList2
        [PreserveSig] int MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);

        // ITaskbarList3
        [PreserveSig] int SetProgressValue(nint hwnd, ulong ullCompleted, ulong ullTotal);
        [PreserveSig] int SetProgressState(nint hwnd, uint tbpFlags);
        [PreserveSig] int RegisterTab(nint hwndTab, nint hwndMDI);
        [PreserveSig] int UnregisterTab(nint hwndTab);
        [PreserveSig] int SetTabOrder(nint hwndTab, nint hwndInsertBefore);
        [PreserveSig] int SetTabActive(nint hwndTab, nint hwndMDI, uint dwReserved);
        [PreserveSig] int ThumbBarAddButtons(nint hwnd, uint cButtons, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ThumbButton[] pButtons);
        [PreserveSig] int ThumbBarUpdateButtons(nint hwnd, uint cButtons, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ThumbButton[] pButtons);
        [PreserveSig] int ThumbBarSetImageList(nint hwnd, nint himl);
        [PreserveSig] int SetOverlayIcon(nint hwnd, nint hIcon, [MarshalAs(UnmanagedType.LPWStr)] string? pszDescription);
        [PreserveSig] int SetThumbnailTooltip(nint hwnd, [MarshalAs(UnmanagedType.LPWStr)] string? pszTip);
        [PreserveSig] int SetThumbnailClip(nint hwnd, nint prcClip);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
    private struct ThumbButton
    {
        public uint Mask;
        public uint Id;
        public uint Bitmap;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Tip;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public nint MaskBitmap;
        public nint ColorBitmap;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint message, uint action, nint pChangeFilterStruct);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint hdc, ref BitmapInfo pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        nint hkey, string? lpSubKey, string? lpValue, uint dwFlags,
        out uint pdwType, out uint pvData, ref uint pcbData);
}
