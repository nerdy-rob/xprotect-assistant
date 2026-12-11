using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

public class ScheduleTests
{
    // Friday 11 December 2026, 21:50 local time
    private static readonly DateTime Fri = new(2026, 12, 11, 21, 50, 0);

    [Fact]
    public void DailyRunsTomorrowWhenTodaysTimeHasPassed()
    {
        Assert.Equal(new DateTime(2026, 12, 12, 7, 30, 0), new Frequency("daily", "07:30").NextAfter(Fri));
        Assert.Equal(new DateTime(2026, 12, 11, 22, 0, 0), new Frequency("daily", "22:00").NextAfter(Fri));
    }

    [Fact]
    public void WeekdaysSkipTheWeekend()
    {
        var friMorning = new DateTime(2026, 12, 11, 8, 0, 0);   // Friday 08:00, after the 07:30 run
        Assert.Equal(new DateTime(2026, 12, 14, 7, 30, 0), new Frequency("weekdays", "07:30").NextAfter(friMorning));
    }

    [Fact]
    public void WeeklyAndMonthly()
    {
        Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0), new Frequency("weekly", "06:00", Day: 1).NextAfter(Fri));   // Monday
        Assert.Equal(new DateTime(2027, 1, 1, 6, 0, 0), new Frequency("monthly", "06:00", Day: 1).NextAfter(Fri));
        Assert.Equal(new DateTime(2026, 12, 28, 6, 0, 0), new Frequency("monthly", "06:00", Day: 28).NextAfter(Fri));
    }

    [Fact]
    public void HourlyStaysOnItsGrid()
    {
        Assert.Equal(new DateTime(2026, 12, 11, 23, 0, 0), new Frequency("hourly", "07:00", Every: 4).NextAfter(Fri));
        Assert.Equal(new DateTime(2026, 12, 11, 22, 15, 0), new Frequency("hourly", "00:15", Every: 1).NextAfter(Fri));
    }

    [Theory]
    [InlineData("daily", "7:30", 0, 0)]
    [InlineData("daily", "25:00", 0, 0)]
    [InlineData("weekly", "07:30", 7, 0)]
    [InlineData("monthly", "07:30", 31, 0)]
    [InlineData("hourly", "07:30", 0, 5)]
    [InlineData("yearly", "07:30", 0, 0)]
    public void BadFrequenciesAreRefused(string kind, string time, int day, int every) =>
        Assert.NotNull(new Frequency(kind, time, day, every).Problem());

    [Fact]
    public void FolderMustBeAFullPath()
    {
        Assert.Equal(400, Assert.Throws<ApiException>(() => ScheduleStore.CheckFolder("Reports")).Status);
        Assert.Equal(400, Assert.Throws<ApiException>(() => ScheduleStore.CheckFolder("")).Status);
        var dir = Path.Combine(Path.GetTempPath(), "xpa-sched-test-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(dir, ScheduleStore.CheckFolder(dir));
        Assert.True(Directory.Exists(dir));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void ReportPageEscapesTextAndDrawsCharts()
    {
        var r = new PsResult
        {
            Stdout = "<script>alert(1)</script> camera list",
            Charts = new JsonArray(new JsonObject
            {
                ["kind"] = "capacity", ["title"] = "Disk", ["unit"] = "GB",
                ["items"] = new JsonArray(new JsonObject { ["label"] = "D:", ["used"] = 95.0, ["total"] = 100.0 }),
                ["notes"] = new JsonArray(),
            }),
        };
        var html = ReportHtml.Build("Recorder disk usage", "Storage used.", "RC-MS-01", Fri, new() { "Recorder: all" }, r, true,
                                    new() { "storage.csv" });
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("fill bad", html);            // 95% full is drawn red
        Assert.Contains("href=\"storage.csv\"", html);
    }
}
