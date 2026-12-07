using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.App;

public abstract record AppUpdateState
{
    public sealed record Idle : AppUpdateState;
    public sealed record Checking : AppUpdateState;
    public sealed record UpToDate(string Current) : AppUpdateState;
    public sealed record Available(string Latest, Uri ReleaseUrl, Uri? InstallerUrl) : AppUpdateState;
    public sealed record Failed(string Message) : AppUpdateState;
}

/// <summary>
/// 查询 GitHub Releases 最新 <c>windows-v*</c> 正式发行版并对比当前版本（与 Apple <c>AppUpdateChecker</c>、Android 更新检查语义对齐）。
/// </summary>
public sealed class AppUpdateChecker
{
    private const string TagPrefix = "windows-v";
    private static readonly Uri Endpoint = new("https://api.github.com/repos/ZeroDevi1/Vela/releases?per_page=15");
    private static readonly HttpClient Http = CreateHttpClient();

    public AppUpdateState State { get; private set; } = new AppUpdateState.Idle();
    public event Action? StateChanged;

    public static string CurrentVersion =>
        typeof(AppUpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (State is AppUpdateState.Checking) return;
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
            var latest = releases.FirstOrDefault(r => !r.Draft && !r.Prerelease && r.TagName.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase));
            if (latest is null || !Uri.TryCreate(latest.HtmlUrl, UriKind.Absolute, out var releaseUrl))
            {
                SetState(new AppUpdateState.UpToDate(current));
                return;
            }
            var remote = latest.TagName[TagPrefix.Length..];
            if (IsNewer(remote, current))
            {
                var msi = latest.Assets?
                    .FirstOrDefault(a => a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))?.DownloadUrl;
                Uri.TryCreate(msi, UriKind.Absolute, out var installerUrl);
                SetState(new AppUpdateState.Available(remote, releaseUrl, installerUrl));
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

    public static bool IsNewer(string remote, string local)
    {
        var lhs = ParseParts(remote);
        var rhs = ParseParts(local);
        var count = Math.Max(lhs.Length, rhs.Length);
        for (var i = 0; i < count; i++)
        {
            var a = i < lhs.Length ? lhs[i] : 0;
            var b = i < rhs.Length ? rhs[i] : 0;
            if (a != b) return a > b;
        }
        return false;
    }

    private static int[] ParseParts(string version)
    {
        var core = version.Trim().Split('-')[0];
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
