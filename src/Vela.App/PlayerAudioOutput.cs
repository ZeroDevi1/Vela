using System.Text.Json;
using Vela.Infrastructure;
using Vela.Playback;

namespace Vela.App;

internal sealed record AudioOutputDevice(string Id, string Name);

internal static class PlayerAudioOutput
{
    public static IReadOnlyList<AudioOutputDevice> ReadDevices(MpvSession player)
    {
        using var document = JsonDocument.Parse(player.GetText("audio-device-list") ?? throw new InvalidDataException("无法读取音频设备。"));
        var result = new List<AudioOutputDevice>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = item.GetProperty("name").GetString();
            var description = item.GetProperty("description").GetString();
            if (!PlaybackPreferences.IsValidAudioDevice(id) || string.IsNullOrWhiteSpace(description) || result.Any(device => device.Id == id))
                throw new InvalidDataException("音频设备列表无效。");
            result.Add(new(id!, id == "auto" ? "Windows 默认输出" : description));
        }
        if (!result.Any(device => device.Id == "auto")) throw new InvalidDataException("音频设备列表缺少默认输出。");
        return result;
    }

    /// <summary>应用已保存的设备；缺失时先暂停再配置默认输出，返回 false，调用方必须向用户提示。</summary>
    public static bool Apply(MpvSession player, string requested)
    {
        if (!PlaybackPreferences.IsValidAudioDevice(requested)) throw new InvalidDataException("音频输出设备标识无效。");
        var available = requested == "auto" || ReadDevices(player).Any(device => device.Id == requested);
        if (!available) player.Command("set", "pause", "yes");
        player.Command("set", "audio-device", available ? requested : "auto");
        return available;
    }
}
