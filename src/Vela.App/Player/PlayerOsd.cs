using System.Diagnostics;
using System.Net.NetworkInformation;
using Vela.Player;
using Windows.System.Power;

namespace Vela.App.Player;

/// <summary>
/// 「OSD 信息显示」的内容：系统时间、帧率、网速、倍速、播放时间、CPU 与电量，按偏好取舍，顺序与 macOS 版一致。
/// 网速与 CPU 由相邻两次采样之差得出，调用间隔即采样间隔（播放器每秒调用一次）；首次调用时这两项显示为「--」。
/// 只在界面线程使用。
/// </summary>
internal sealed class PlayerOsd
{
    private (long Bytes, DateTime At)? _lastNetwork;
    private (TimeSpan Cpu, DateTime At)? _lastCpu;

    /// <param name="clock">把秒数格式化为播放时间的函数（与进度条两侧的格式一致）。</param>
    /// <returns>要显示的各行；偏好全部关闭时为空。</returns>
    public IReadOnlyList<string> Lines(PlayerPreferences preferences, IPlaybackEngine engine, DateTime now, Func<double, string> clock)
    {
        var lines = new List<string>();
        if (preferences.OsdClock) lines.Add(now.ToString("HH:mm"));
        if (preferences.OsdFrameRate) lines.Add(engine.CurrentFrameRate() is { } fps ? $"{fps:0.00} fps" : "-- fps");
        if (preferences.OsdNetworkSpeed) lines.Add("网速 " + (NetworkBytesPerSecond(now) is { } rate ? ByteRate(rate) : "--"));
        if (preferences.OsdPlaybackSpeed) lines.Add($"倍速 {engine.Rate:0.##}×");
        if (preferences.OsdPlaybackTime) lines.Add($"{clock(engine.CurrentTime)} / {clock(engine.Duration)}");
        if (preferences.OsdCpuUsage) lines.Add("CPU " + (CpuUsage(now) is { } cpu ? $"{cpu:0}%" : "--"));
        if (preferences.OsdBattery) lines.Add("电量 " + (BatteryPercent() is { } battery ? $"{battery}%" : "--"));
        return lines;
    }

    private static string ByteRate(double bytesPerSecond) =>
        bytesPerSecond >= 1_000_000 ? $"{bytesPerSecond / 1_000_000:0.0} MB/s" : $"{bytesPerSecond / 1000:0} KB/s";

    /// <summary>设备级下行速率（所有已连接的非回环网卡，不只本应用）；没有上一次采样或读取失败时为 null。</summary>
    private double? NetworkBytesPerSecond(DateTime now)
    {
        long bytes;
        try
        {
            bytes = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up
                    && adapter.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Sum(adapter => adapter.GetIPStatistics().BytesReceived);
        }
        catch (NetworkInformationException)
        {
            return null;
        }
        var last = _lastNetwork;
        _lastNetwork = (bytes, now);
        return last is var (lastBytes, at) && now > at && bytes >= lastBytes ? (bytes - lastBytes) / (now - at).TotalSeconds : null;
    }

    /// <summary>本进程 CPU 占用（所有线程之和，多核下可超过 100%，口径与 macOS 版一致）；没有上一次采样时为 null。</summary>
    private double? CpuUsage(DateTime now)
    {
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var last = _lastCpu;
        _lastCpu = (cpu, now);
        return last is var (lastCpu, at) && now > at ? (cpu - lastCpu).TotalSeconds / (now - at).TotalSeconds * 100 : null;
    }

    /// <summary>电量百分比；没有电池（台式机）时为 null。</summary>
    private static int? BatteryPercent() =>
        PowerManager.BatteryStatus == BatteryStatus.NotPresent ? null : PowerManager.RemainingChargePercent;
}
