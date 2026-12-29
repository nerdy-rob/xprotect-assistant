using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

public sealed class StatusHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa-history-test-" + Guid.NewGuid().ToString("N"));
    private const string Profile = "XProtectAssistant-vms";
    private static readonly double T0 = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static JsonObject Snap(int ok, int cameras, double? disk = 50, string extra = "") => (JsonObject)JsonNode.Parse(
        $$"""{"cameras":{{cameras}},"cameras_ok":{{ok}},"cameras_enabled":10,"disk_pct":{{disk?.ToString() ?? "null"}}{{extra}}}""")!;

    private static List<JsonObject> Points(JsonObject series) => series["points"]!.AsArray().Select(p => p!.AsObject()).ToList();

    [Fact]
    public void ShortOutageStaysVisibleAndSurvivesARestart()
    {
        var h = new StatusHistory(_dir, 90);
        for (var i = 0; i < 24; i++) h.Add(Profile, T0 + i * 300, i == 10 ? Snap(6, 6, 70) : Snap(10, 10));
        var now = T0 + 23 * 300;
        var points = Points(new StatusHistory(_dir, 90).Series(Profile, 168, now, 5));   // read back from the files
        Assert.Equal(60, points.Count);
        Assert.Equal(6, points.Where(p => p["ok"] is not null).Min(p => (int)p["ok"]!));
        Assert.All(points.Where(p => p["ok"] is not null), p => Assert.Equal(10, (int)p["total"]!));   // cameras of a server that is down still count
        Assert.Equal(70, points.Where(p => p["disk"] is not null).Max(p => (double)p["disk"]!));
        Assert.Null(points[0]["ok"]);   // nothing was recorded then
    }

    [Fact]
    public void SlowChecksLeaveNoHoles()
    {
        var h = new StatusHistory(_dir, 90);
        for (var i = 0; i <= 24; i++) h.Add(Profile, T0 + i * 3600, Snap(10, 10));
        Assert.All(Points(h.Series(Profile, 24, T0 + 24 * 3600, 60)), p => Assert.NotNull(p["ok"]));
    }

    [Fact]
    public void OldChecksAreDropped()
    {
        var h = new StatusHistory(_dir, 30);
        h.Add(Profile, T0 - 70 * 86400, Snap(10, 10));
        h.Add(Profile + "_b", T0 - 70 * 86400, Snap(10, 10));
        h.Add(Profile, T0, Snap(9, 10));
        Assert.Equal(new[] { Profile + "_2026-12.jsonl", Profile + "_b_2026-10.jsonl" },
                     Directory.GetFiles(_dir, "*.jsonl").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));   // another server's file stays
        Assert.Equal(T0, (double)h.Series(Profile, 720, T0, 5)["first"]!);
    }

    [Fact]
    public void ProblemsKeepTheirFirstTime()
    {
        const string cam = ""","problems":[{"id":"c1","recorder":"A"}]""", disk = ""","disks":[{"name":"D:","recorder":"A","pct":80}]""";
        var h = new StatusHistory(_dir, 90);
        h.Add(Profile, T0, Snap(9, 10, 80, cam + disk));
        h.Add(Profile, T0 + 300, Snap(9, 10, 80, cam + disk));
        Assert.Equal(T0, (double)h.FirstSeen(Profile)["camera|c1"]!);
        Assert.Equal(T0, (double)h.FirstSeen(Profile)["disk|A|D:"]!);
        // The recording server stops answering: its camera and disk are not known to be fine
        h.Add(Profile, T0 + 600, Snap(0, 0, null, ""","unchecked":["A"],"disks_unread":["A"]"""));
        h.Add(Profile, T0 + 900, Snap(9, 10, 80, cam + disk));
        var seen = new StatusHistory(_dir, 90).FirstSeen(Profile);
        Assert.Equal(T0, (double)seen["camera|c1"]!);
        Assert.Equal(T0, (double)seen["disk|A|D:"]!);
        Assert.False(seen.ContainsKey("recorder|A"));
        h.Add(Profile, T0 + 1200, Snap(10, 10));
        h.Add(Profile, T0 + 1500, Snap(9, 10, 50, cam));
        Assert.Equal(T0 + 1500, (double)h.FirstSeen(Profile)["camera|c1"]!);   // fixed in between, so it starts again
    }

    [Fact]
    public void YesterdayIsTheCheckOneDayAgoOrNothing()
    {
        var h = new StatusHistory(_dir, 90);
        h.Add(Profile, T0, Snap(8, 10, 60, ""","alarms":[{"label":"High","value":2},{"label":"Low","value":3}]"""));
        h.Add(Profile, T0 + 300, Snap(9, 10, 61));
        var y = h.Yesterday(Profile, T0 + 86400 + 60)!;
        Assert.Equal(8, (int)y["ok"]!);
        Assert.Equal(5, (double)y["alarms"]!);
        Assert.Null(h.Yesterday(Profile, T0 + 86400 + 7200));
        Assert.Equal(5, Points(h.Series(Profile, 24, T0 + 600, 5)).Max(p => (double?)p["alarms"]));
    }

    [Fact]
    public void RetentionIsKeptAndBadNamesAreNot()
    {
        var h = new StatusHistory(_dir, 90);
        h.SetRetention(Profile, T0, new JsonArray(new JsonObject { ["label"] = "Meets target", ["value"] = 4 }));
        Assert.Equal(T0, (double)new StatusHistory(_dir, 90).Retention(Profile)!["ts"]!);
        h.Add(@"..\x", T0, Snap(1, 1));
        Assert.Single(Directory.GetFiles(_dir));
    }
}
