using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.App;

public abstract record AppUpdateState
{
    public sealed record Idle : AppUpdateState;
    public sealed record Checking : AppUpdateState;
    public sealed record UpToDate(string Current) : AppUpdateState;
    public sealed record Available(string Latest, Uri ReleaseUrl, Uri? InstallerUrl, string? InstallerName, string? ReleaseNotes) : AppUpdateState;
    public sealed record Downloading(string Latest, double Progress) : AppUpdateState;
    public sealed record Failed(string Message) : AppUpdateState;
}

/// <summary>
/// 查询 GitHub Releases 最新 <c>windows-v*</c> 正式发行版、对比当前版本并支持一键下载启动 <c>.exe</c> / <c>.msi</c> 安装包。
/// </summary>
public sealed class AppUpdateChecker
{
    private const string TagPrefix = "windows-v";
    private static readonly Uri Endpoint = new("https://api.github.com/repos/ZeroDevi1/Vela/releases?per_page=100");
    private static readonly HttpClient Http = CreateHttpClient();

    public AppUpdateState State { get; private set; } = new AppUpdateState.Idle();
    public event Action? StateChanged;

    public static string CurrentVersion =>
        typeof(AppUpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "1.3.47";

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (State is AppUpdateState.Checking or AppUpdateState.Downloading) return;
        SetState(new AppUpdateState.Checking());
        var current = CurrentVersion;
        try
        {
            using var response = await Http.GetAsync(Endpoint, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                SetState(new AppUpdateState.Failed($"无法获取发行列表（HTTP {(int)response.StatusCode}）"));
                return;
            }
            var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var releases = JsonSerializer.Deserialize<List<GitHubRelease>>(data) ?? [];
            var selected = SelectLatestWindowsRelease(releases);
            if (selected is null)
            {
                SetState(new AppUpdateState.UpToDate(current));
                return;
            }
            var (latest, remote, releaseUrl) = selected.Value;
            if (IsNewer(remote, current))
            {
                // 优先选择 Setup.exe 安装程序，其次任意 .exe，最后回退 .msi。
                var asset = latest.Assets?.FirstOrDefault(a => a.Name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase))
                    ?? latest.Assets?.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    ?? latest.Assets?.FirstOrDefault(a => a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase));
                Uri.TryCreate(asset?.DownloadUrl, UriKind.Absolute, out var installerUrl);
                SetState(new AppUpdateState.Available(remote, releaseUrl, installerUrl, asset?.Name, latest.Body));
            }
            else
            {
                SetState(new AppUpdateState.UpToDate(current));
            }
        }
        catch (OperationCanceledException)
        {
            SetState(new AppUpdateState.Idle());
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException)
        {
            SetState(new AppUpdateState.Failed(error.Message));
        }
    }

    /// <summary>下载最新安装包至临时更新目录并直接启动安装程序。</summary>
    public async Task DownloadAndInstallAsync(AppUpdateState.Available available, CancellationToken cancellationToken = default)
    {
        if (available.InstallerUrl is not { } url) return;
        if (State is AppUpdateState.Downloading) return;
        SetState(new AppUpdateState.Downloading(available.Latest, 0));
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "Vela", "updates");
            Directory.CreateDirectory(directory);
            var fileName = string.IsNullOrWhiteSpace(available.InstallerName)
                ? $"Vela-{available.Latest}-win-x64-Setup.exe"
                : Path.GetFileName(available.InstallerName);
            var targetPath = Path.Combine(directory, fileName);

            using var downloader = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            downloader.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Vela-Windows", CurrentVersion));
            using var response = await downloader.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1L;

            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var fileStream = File.Create(targetPath))
            {
                var buffer = new byte[65536];
                long received = 0;
                var lastReport = DateTime.MinValue;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    var now = DateTime.UtcNow;
                    if (total > 0 && (now - lastReport).TotalMilliseconds >= 120)
                    {
                        lastReport = now;
                        SetState(new AppUpdateState.Downloading(available.Latest, Math.Clamp((double)received / total, 0, 1)));
                    }
                }
            }

            SetState(available);
            Process.Start(new ProcessStartInfo(targetPath) { UseShellExecute = true });
        }
        catch (OperationCanceledException)
        {
            SetState(available);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TaskCanceledException)
        {
            SetState(new AppUpdateState.Failed($"下载或启动安装包失败：{error.Message}"));
        }
    }

    public static bool IsNewer(string remote, string local) => CompareVersions(remote, local) > 0;

    public static int CompareVersions(string left, string right)
    {
        var lhs = ParseParts(left);
        var rhs = ParseParts(right);
        var count = Math.Max(lhs.Length, rhs.Length);
        for (var i = 0; i < count; i++)
        {
            var a = i < lhs.Length ? lhs[i] : 0;
            var b = i < rhs.Length ? rhs[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        return 0;
    }

    private static (GitHubRelease Release, string Version, Uri ReleaseUrl)? SelectLatestWindowsRelease(IReadOnlyList<GitHubRelease> releases)
    {
        (GitHubRelease Release, string Version, Uri ReleaseUrl)? best = null;
        foreach (var release in releases)
        {
            if (release.Draft || release.Prerelease) continue;
            var tag = release.TagName.Trim();
            if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out var releaseUrl)) continue;
            if (release.Assets is { Count: > 0 } assets && !assets.Any(IsWindowsAsset)) continue;

            var version = tag[TagPrefix.Length..].Trim();
            if (string.IsNullOrWhiteSpace(version)) continue;

            if (best is null || CompareVersions(version, best.Value.Version) > 0)
            {
                best = (release, version, releaseUrl);
            }
        }
        return best;
    }

    private static bool IsWindowsAsset(GitHubAsset asset)
    {
        var name = asset.Name;
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            || (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && name.Contains("win", StringComparison.OrdinalIgnoreCase));
    }

    private static int[] ParseParts(string version)
    {
        var core = version.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return [.. core.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(p => int.TryParse(p, out var n) ? n : 0)];
    }

    private void SetState(AppUpdateState state)
    {
        State = state;
        StateChanged?.Invoke();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Vela-Windows", CurrentVersion));
        return client;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = "";
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = "";
    }
}
