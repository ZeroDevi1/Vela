using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vela.App;

/// <summary>仅持有指定窗口所在显示器的物理句柄；调用可能等待 DDC/CI，应在后台串行执行，使用后释放。</summary>
internal sealed class MonitorBrightnessSession : IDisposable
{
    public sealed class Device
    {
        private readonly MonitorHandle _handle;
        public string Name { get; }
        public string? UnavailableReason { get; private set; }
        public double? Percent { get; private set; }
        public bool Supported => UnavailableReason is null;

        internal Device(nint handle, string name)
        {
            _handle = new(handle);
            Name = name;
        }

        internal void ReadCapability()
        {
            if (!Native.GetMonitorCapabilities(_handle, out var capabilities, out _))
                UnavailableReason = $"无法读取设备能力（系统错误 {Marshal.GetLastWin32Error()}）。";
            else if ((capabilities & 2) == 0)
                UnavailableReason = "此显示器未提供 DDC/CI 亮度控制。";
            else
            {
                try { Percent = Read().Percent; }
                catch (Exception error) when (error is Win32Exception or InvalidDataException)
                { UnavailableReason = error is Win32Exception native ? $"无法读取亮度（系统错误 {native.NativeErrorCode}）。" : "显示器返回的亮度范围无效。"; }
            }
        }

        private (uint Minimum, uint Maximum, double Percent) Read()
        {
            if (!Native.GetMonitorBrightness(_handle, out var min, out var current, out var max)) throw new Win32Exception();
            if (max <= min || current < min || current > max) throw new InvalidDataException("显示器亮度范围无效。");
            return (min, max, (current - min) * 100d / (max - min));
        }

        /// <summary>明确提交后才写入设备；重新读取范围并回读结果，不修改视频像素或应用默认偏好。</summary>
        public double SetPercent(double percent)
        {
            if (!Supported) throw new InvalidOperationException("显示器未提供可用的亮度控制。");
            var current = Read();
            var value = ToNativeValue(percent, current.Minimum, current.Maximum);
            if (!Native.SetMonitorBrightness(_handle, value)) throw new Win32Exception();
            var actual = Read().Percent;
            Percent = actual;
            return actual;
        }

        internal void Release() => _handle.Dispose();
    }

    public IReadOnlyList<Device> Devices { get; }
    private MonitorBrightnessSession(Device[] devices) => Devices = devices;

    public static MonitorBrightnessSession Open(nint window)
    {
        var monitor = Native.MonitorFromWindow(window, 2);
        if (monitor == 0) throw new InvalidOperationException("无法定位窗口所在显示器。");
        if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count)) throw new Win32Exception();
        if (count is 0 or > 32) throw new InvalidOperationException("无法枚举窗口所在显示器。");
        var physical = new PhysicalMonitor[count];
        if (!Native.GetPhysicalMonitorsFromHMONITOR(monitor, count, physical)) throw new Win32Exception();
        var devices = physical.Select((item, index) => new Device(item.Handle,
            string.IsNullOrWhiteSpace(item.Description) ? $"显示器 {index + 1}" : item.Description)).ToArray();
        var session = new MonitorBrightnessSession(devices);
        try { foreach (var device in devices) device.ReadCapability(); return session; }
        catch { session.Dispose(); throw; }
    }

    internal static uint ToNativeValue(double percent, uint minimum, uint maximum)
    {
        if (!double.IsFinite(percent) || percent is < 0 or > 100 || maximum <= minimum) throw new ArgumentOutOfRangeException(nameof(percent));
        return checked(minimum + (uint)Math.Round(percent / 100 * (maximum - minimum)));
    }

    public void Dispose() { foreach (var device in Devices) device.Release(); }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    private sealed class MonitorHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public MonitorHandle(nint value) : base(true) => SetHandle(value);
        protected override bool ReleaseHandle() => Native.DestroyPhysicalMonitor(handle);
    }

    private static class Native
    {
        [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint window, uint flags);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
        [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Unicode)] internal static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] monitors);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetMonitorCapabilities(MonitorHandle monitor, out uint capabilities, out uint temperatures);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool GetMonitorBrightness(MonitorHandle monitor, out uint minimum, out uint current, out uint maximum);
        [DllImport("dxva2.dll", SetLastError = true)] internal static extern bool SetMonitorBrightness(MonitorHandle monitor, uint brightness);
        [DllImport("dxva2.dll")] internal static extern bool DestroyPhysicalMonitor(nint monitor);
    }
}
