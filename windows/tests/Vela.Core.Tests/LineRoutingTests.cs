using Vela.Core;

namespace Vela.Core.Tests;

public class LineRoutingTests
{
    private static readonly ServerLine Lan = new("lan", "", new Uri("http://192.168.1.2:8096"));
    private static readonly ServerLine Wan = new("wan", "", new Uri("https://media.example.com"));
    private static readonly ServerLine Backup = new("backup", "", new Uri("https://backup.example.com"));

    [Theory]
    [InlineData("192.168.1.2")]
    [InlineData("10.0.0.8")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.1")]
    [InlineData("nas.local")]
    [InlineData("media.lan")]
    [InlineData("localhost")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    public void LanHosts(string host) => Assert.True(LineRouting.IsLANHost(host));

    [Theory]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("example.com")]
    [InlineData("8.8.8.8")]
    [InlineData("")]
    public void WanHosts(string host) => Assert.False(LineRouting.IsLANHost(host));

    [Fact]
    public void PrefersLanOnWiFi()
    {
        var picked = LineRouting.PickPreferredLine([Wan, Lan], new HashSet<string> { "wan", "lan" }, NetworkAccess.LanCapable, "wan");
        Assert.Equal("lan", picked?.Id);
    }

    [Fact]
    public void KeepsCurrentLineWithinPreferredGroup()
    {
        var picked = LineRouting.PickPreferredLine([Wan, Backup, Lan], new HashSet<string> { "wan", "backup" }, NetworkAccess.Wan, "backup");
        Assert.Equal("backup", picked?.Id);
    }

    [Fact]
    public void FallsBackToAnyReachableLine()
    {
        var picked = LineRouting.PickPreferredLine([Wan, Lan], new HashSet<string> { "wan" }, NetworkAccess.LanCapable, "lan");
        Assert.Equal("wan", picked?.Id);
    }

    [Fact]
    public void ReturnsNullWhenNothingReachable()
    {
        Assert.Null(LineRouting.PickPreferredLine([Wan, Lan], new HashSet<string>(), NetworkAccess.Wan, null));
    }

    [Fact]
    public void SavedServerDisplayNamePrefersNote()
    {
        var server = new SavedServer("abc", "Home", MediaServerKind.Jellyfin, "u", "1", [Lan], note: "  ");
        Assert.Equal("Home", server.DisplayName);
        Assert.Equal("客厅 NAS", (server with { Note = "客厅 NAS" }).DisplayName);
        Assert.Equal("abc|1", server.Id);
    }
}

public class SegmentTests
{
    [Fact]
    public void EmbyMarkersBecomeSegments()
    {
        MediaChapter[] chapters =
        [
            new(null, 0, MediaChapterMarker.Chapter),
            new(null, 30, MediaChapterMarker.IntroStart),
            new(null, 120, MediaChapterMarker.IntroEnd),
            new(null, 1300, MediaChapterMarker.CreditsStart)
        ];
        Assert.Equal(
            [new PlaybackSegment(PlaybackSegmentKind.Intro, 30, 120), new PlaybackSegment(PlaybackSegmentKind.Outro, 1300, null)],
            MediaChapter.Segments(chapters));
    }

    [Fact]
    public void IntroWithoutEndIsIgnored()
    {
        Assert.Empty(MediaChapter.Segments([new MediaChapter(null, 30, MediaChapterMarker.IntroStart)]));
    }

    [Fact]
    public void OpenEndedOutroRunsToDuration()
    {
        var outro = new PlaybackSegment(PlaybackSegmentKind.Outro, 1300, null);
        Assert.True(outro.Contains(1350, duration: 1400));
        Assert.False(outro.Contains(1200, duration: 1400));
    }
}

public class LineDecisionTests
{
    private static readonly ServerLine Lan = new("lan", "", new Uri("http://192.168.1.2:8096"));
    private static readonly ServerLine Wan = new("wan", "", new Uri("https://media.example.com"));
    private static readonly HashSet<string> Both = ["wan", "lan"];

    [Fact]
    public void SwitchesToLanWhenBackOnWiFi()
    {
        var decision = LineRouting.Decide([Wan, Lan], Both, NetworkAccess.LanCapable, "wan", new LineCooldown());
        Assert.Equal(new LineDecision.SwitchTo(Lan), decision);
    }

    [Fact]
    public void KeepsCurrentWhenAlreadyBest()
    {
        var decision = LineRouting.Decide([Wan, Lan], Both, NetworkAccess.LanCapable, "lan", new LineCooldown());
        Assert.IsType<LineDecision.Keep>(decision);
    }

    [Fact]
    public void CoolingLineIsSkippedWhenAlternativeExists()
    {
        var now = DateTimeOffset.Now;
        var cooldown = new LineCooldown(TimeSpan.FromSeconds(60));
        cooldown.MarkFailed("lan", now.AddSeconds(-10));
        var decision = LineRouting.Decide([Wan, Lan], Both, NetworkAccess.LanCapable, "wan", cooldown, now);
        Assert.IsType<LineDecision.Keep>(decision);
    }

    [Fact]
    public void CooldownExpires()
    {
        var now = DateTimeOffset.Now;
        var cooldown = new LineCooldown(TimeSpan.FromSeconds(60));
        cooldown.MarkFailed("lan", now.AddSeconds(-61));
        Assert.False(cooldown.IsCoolingDown("lan", now));
    }

    [Fact]
    public void CoolingLineStillUsedAsLastResort()
    {
        var cooldown = new LineCooldown();
        cooldown.MarkFailed("lan");
        var decision = LineRouting.Decide([Wan, Lan], new HashSet<string> { "lan" }, NetworkAccess.LanCapable, "wan", cooldown);
        Assert.Equal(new LineDecision.SwitchTo(Lan), decision);
    }

    [Fact]
    public void NothingReachable()
    {
        var decision = LineRouting.Decide([Wan, Lan], new HashSet<string>(), NetworkAccess.Wan, "wan", new LineCooldown());
        Assert.IsType<LineDecision.Unreachable>(decision);
    }

    [Fact]
    public void OfflineNeverSwitches()
    {
        var decision = LineRouting.Decide([Wan, Lan], new HashSet<string> { "lan" }, NetworkAccess.Offline, "wan", new LineCooldown());
        Assert.IsType<LineDecision.Keep>(decision);
    }

    [Fact]
    public void AutoNames()
    {
        Assert.Equal("局域网", LineRouting.DisplayName(Lan));
        Assert.Equal("家宽", LineRouting.DisplayName(ServerLine.Create(Wan.Url, " 家宽 ")));
    }
}
