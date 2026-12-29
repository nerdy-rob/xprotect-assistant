using Xunit;

namespace XProtectAssistant.Tests;

public class ScheduleRequestTests
{
    private static readonly string Root = FindRoot();
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Root, "data"));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "global.json"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    [Theory]
    [InlineData(@"every Monday at 7 save the camera report to D:\Reports", "camera_report", "Every Monday at 07:00", @"D:\Reports", "")]
    [InlineData(@"Save the retention check to ""D:\My Reports\VMS"" every day at 6.30pm", "retention", "Every day at 18:30", @"D:\My Reports\VMS", "")]
    [InlineData("email me the storage report every weekday at 07:45 to ops@example.com", "storage", "Weekdays at 07:45", "", "ops@example.com")]
    [InlineData("send the security check monthly on the 15th at noon", "security", "On day 15 of every month at 12:00", "", "")]
    [InlineData("run the health check every 4 hours from 6am", "health", "Every 4 hours (from 06:00)", "", "")]
    [InlineData(@"schedule the open alarms report daily at 12am in \\nas\share\Daily Reports and email it to a@example.com, b@example.com", "open_alarms", "Every day at 00:00", @"\\nas\share\Daily Reports", "a@example.com, b@example.com")]
    [InlineData("set up a weekly models and firmware report on Fridays at 17:00", "firmware", "Every Friday at 17:00", "", "")]
    [InlineData("schedule the device counts on the first of every month at 8", "device_counts", "On day 1 of every month at 08:00", "", "")]
    [InlineData(@"write the naming check into D:\Reports every Sunday at 9", "naming", "Every Sunday at 09:00", @"D:\Reports", "")]
    public void ReadsAScheduleFromAMessage(string text, string report, string when, string folder, string email)
    {
        var s = ScheduleRequest.Parse(text, Catalog);
        Assert.NotNull(s);
        Assert.Equal((report, when, folder, email), (s.Report, s.Frequency.Describe(), s.Folder, string.Join(", ", s.EmailTo)));
        Assert.Empty(s.Notes);
    }

    [Theory]
    [InlineData("send the camera report every day", "Every day at 07:00", "No time was given")]
    [InlineData("send the camera report weekly at 8", "Every Monday at 08:00", "No day was given")]
    [InlineData("send the camera report on the 31st of every month at 8", "On day 28 of every month at 08:00", "day 28 at the latest")]
    [InlineData("send the camera report every Monday and Thursday at 8", "Every Monday at 08:00", "one day of the week")]
    public void SaysWhatItFilledIn(string text, string when, string note)
    {
        var s = ScheduleRequest.Parse(text, Catalog);
        Assert.NotNull(s);
        Assert.Equal(when, s.Frequency.Describe());
        Assert.Contains(note, Assert.Single(s.Notes));
    }

    [Theory]
    [InlineData("show me the camera report")]
    [InlineData("disable the Lobby camera every Monday at 7 and send a report")]
    [InlineData("which cameras were offline every day last week")]
    [InlineData("rename cameras every day")]
    [InlineData("create a rule that records every day at 7")]
    [InlineData("send me a joke every day at 7")]
    [InlineData("save the camera report every 5 hours")]
    [InlineData("")]
    public void LeavesOtherMessagesAlone(string text) => Assert.Null(ScheduleRequest.Parse(text, Catalog));

    [Theory]
    [InlineData("which cameras are not recording?", "recording")]
    [InlineData("which cameras have recording switched off", "recording")]
    [InlineData("are the camera clocks right?", "clocks")]
    [InlineData("run a security check", "security")]
    [InlineData("which cameras still use http", "security")]
    [InlineData("models and firmware", "firmware")]
    [InlineData("firmware versions", "inventory")]
    [InlineData("do any cameras have the same name", "naming")]
    [InlineData("show the disabled cameras", "disabled")]
    [InlineData("how many cameras do we have?", "device_counts")]
    [InlineData("how many cameras do we have per manufacturer", "camera_models")]
    [InlineData("Export the camera list to Excel.", "camera_report")]
    [InlineData("show the camera list", "inventory")]
    [InlineData("Are the Axis cameras all on one firmware version?", "firmware")]
    [InlineData("What is the serial number of the Kitchen camera?", "inventory")]
    [InlineData("Upgrade the firmware on Dock 2.", null)]
    [InlineData("What does Care Plus mean?", null)]
    [InlineData("When does Care Plus run out?", "licences")]
    [InlineData("Switch recording off on all cameras.", null)]
    [InlineData("Turn the motion detection on for Dock 2", null)]
    [InlineData("How many motion sequences did the Car Park camera have in the last 24 hours, and how long were they in total?", null)]
    [InlineData("Take the failover server FO-03 out of 'FO Group 1'.", null)]
    [InlineData("show the failover servers", "recorders")]
    [InlineData("list all camera names", null)]
    [InlineData("disable recording on the lobby camera", null)]
    [InlineData("connect to http://10.0.0.5 and show cameras", null)]
    public void NewReportsAnswerPlainQuestions(string text, string? want) => Assert.Equal(want, ReportCatalog.MatchReport(text));

    [Fact]
    public void OnlyTheNamingCheckNeedsInputBeforeItCanRunFromAMessage() =>
        Assert.Equal(new[] { "naming" }, Catalog.Reports.Values.Where(r => !r.Changes && r.NeedsInput && r.Id != "playback").Select(r => r.Id));

    [Fact]
    public void ActionsWithAListAreChangesAndCheckIt()
    {
        var withList = Catalog.Reports.Values.Where(r => r.Preview).ToList();
        Assert.Equal(3, withList.Count);
        Assert.All(withList, r =>
        {
            Assert.True(r.Changes, r.Id);
            // nothing that changes XProtect may stand before the fingerprint is compared
            var check = r.Script.IndexOf("Assert-Plan $planId", StringComparison.Ordinal);
            var change = System.Text.RegularExpressions.Regex.Match(r.Script, @"\b(?:Set|New)-Vms\w+").Index;
            Assert.True(check > 0 && change > check, r.Id);
        });
    }

    [Fact]
    public void ThePlanLineIsTakenOutOfTheOutput()
    {
        var id = new string('a', 64);
        Assert.Equal((id, "2 cameras"), Assistant.TakePlan($"2 cameras\nXPA_PLAN|{id}\n"));
        Assert.Equal((null, "Nothing to do"), Assistant.TakePlan("Nothing to do"));
    }

    [Theory]
    [InlineData("Get-VmsRole -Name 'Administrators' | Add-VmsRoleMember -AccountName 'x'", true)]
    [InlineData("Get-VmsRole -RoleType Adminstrative | Add-VmsRoleMember -AccountName 'x'", true)]
    [InlineData("Get-VmsRole -Name 'Guards' | Add-VmsRoleMember -AccountName 'x'", false)]
    [InlineData("Get-VmsRole -Name 'Administrators' | Get-VmsRoleMember", false)]
    public void WarnsAboutNewAdministrators(string code, bool want) => Assert.Equal(want, Safety.AddsAdministrator(code));
}
