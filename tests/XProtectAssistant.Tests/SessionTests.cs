using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>The PowerShell that stays open, run for real against a pretend MilestonePSTools that writes down each
/// connection and cache clear.</summary>
[Collection("PowerShell")]   // these set PSModulePath, so one class at a time
public sealed class SessionTests : IDisposable
{
    private const string Module = """
        function Note([string]$s) {
            # Scripts that run at the same time write here too, and only one can have the file open.
            for ($i = 0; $i -lt 100; $i++) { try { [IO.File]::AppendAllText($env:XPA_TEST_LOG, "$s`n"); return } catch { Start-Sleep -Milliseconds 20 } }
            throw 'The test log stayed in use.'
        }
        function Connect-Vms { param([string]$Name, [switch]$AcceptEula, [switch]$IncludeChildSites) Note "connect $Name"; 'server' }
        function Test-VmsConnection { return ($env:XPA_FAKE_LOST -ne '1') }
        function Clear-VmsCache { Note 'clear' }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa_test_" + Guid.NewGuid().ToString("N"));
    private readonly string? _modulePath = Environment.GetEnvironmentVariable("PSModulePath");
    private string LogFile => Path.Combine(_dir, "log.txt");
    private string[] Log => File.Exists(LogFile) ? File.ReadAllLines(LogFile) : Array.Empty<string>();

    public SessionTests()
    {
        var module = Path.Combine(_dir, "MilestonePSTools");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "MilestonePSTools.psm1"), Module);
        Environment.SetEnvironmentVariable("PSModulePath", _dir + Path.PathSeparator + _modulePath);
        Environment.SetEnvironmentVariable("XPA_TEST_LOG", LogFile);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PSModulePath", _modulePath);
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static PowerShellRunner Runner(string reuse = "1") =>
        new(Settings.FromValues(new Dictionary<string, string> { ["REUSE_POWERSHELL"] = reuse }));

    private static string Script(string body, string profile = "one") =>
        $"Import-Module MilestonePSTools; Connect-Vms -Name '{profile}' -AcceptEula | Out-Null;\n$ErrorActionPreference = 'Stop'\n{body}";

    [Fact]
    public async Task ConnectsOnceAndClearsTheCacheBeforeEachFurtherScript()
    {
        using var ps = Runner();
        var a = await ps.RunReusedAsync(Script("\"pid $PID\""));
        var b = await ps.RunReusedAsync(Script("\"pid $PID\""));
        Assert.Equal((0, "", false), (a.ExitCode, a.Stderr, a.Reused));
        Assert.Equal((0, "", true), (b.ExitCode, b.Stderr, b.Reused));
        Assert.StartsWith("pid ", a.Stdout);
        Assert.Equal(a.Stdout, b.Stdout);
        Assert.Equal(new[] { "connect one", "clear" }, Log);
    }

    [Fact]
    public async Task GivesTheSameResultAsANewPowerShell()
    {
        // A table, objects shown by default, text without a line end, accents, a chart, a CSV and an image marker
        var code = Script("""
            $rows = @([pscustomobject]@{ Name = 'Café'; Count = 3 }, [pscustomobject]@{ Name = 'Zürich'; Count = 12 })
            $rows | Format-Table -AutoSize | Out-String -Width 260
            $rows
            $rows | Export-Csv (Join-Path $env:XPA_OUT_DIR 'rows.csv') -NoTypeInformation -Encoding UTF8
            [IO.File]::WriteAllText((Join-Path $env:XPA_OUT_DIR 'a.chart.json'), '{"kind":"bar","title":"T","items":[{"label":"x","value":1}]}')
            Write-Host 'no line end' -NoNewline
            """);
        using var ps = Runner();
        var alone = await ps.RunAsync(code);
        await ps.RunReusedAsync(code);
        for (var i = 0; i < 2; i++)
        {
            var again = await ps.RunReusedAsync(code);
            Assert.True(again.Reused);
            Assert.Equal(alone.Stdout, again.Stdout);
            Assert.Equal((0, ""), (again.ExitCode, again.Stderr));
            Assert.Single(again.Charts);
            Assert.Equal("rows.csv", (string?)Assert.Single(again.Files)!["name"]);
        }
    }

    [Fact]
    public async Task NothingIsLeftForTheNextScript()
    {
        using var ps = Runner();
        await ps.RunReusedAsync(Script("$left = 1; $script:also = 2; function Leftover { 'x' }; $P = @{ camera = 'x' }; $WarningPreference = 'SilentlyContinue'; 'ok'"));
        var r = await ps.RunReusedAsync(Script(
            "\"[$WarningPreference][$left][$script:also][$(@(Get-Command Leftover -ErrorAction SilentlyContinue).Count)][$(@(Get-Variable -Name P -Scope Script -ErrorAction SilentlyContinue).Count)]\""));
        Assert.True(r.Reused);
        Assert.Equal("[Continue][][][0][0]", r.Stdout.Trim());
    }

    [Theory]
    [InlineData("'before'; throw 'it broke'", 1, "it broke")]
    [InlineData("'before'; Write-Error 'it broke' -ErrorAction Continue; exit 3", 3, "it broke")]
    [InlineData("'before'; [Environment]::Exit(5)", 5, "")]
    public async Task AFailureReadsTheSameAndTheNextScriptStartsClean(string body, int exit, string error)
    {
        using var ps = Runner();
        for (var i = 0; i < 2; i++)
        {
            if (i == 1) Assert.Equal(0, (await ps.RunReusedAsync(Script("'ok'"))).ExitCode);   // now fails in a used one
            var r = await ps.RunReusedAsync(Script(body));
            Assert.Equal(exit, r.ExitCode);
            Assert.Equal("before", r.Stdout.Trim());
            Assert.Contains(error, r.Stderr);
            Assert.False(r.Reused);
            Assert.Empty(ps.IdleSessionIds);
        }
    }

    [Fact]
    public async Task ALostConnectionIsMadeAgain()
    {
        using var ps = Runner();
        await ps.RunReusedAsync(Script("$env:XPA_FAKE_LOST = '1'; 'ok'"));
        var r = await ps.RunReusedAsync(Script("'fine'"));
        Assert.Equal(("fine", 0, ""), (r.Stdout, r.ExitCode, r.Stderr));
        Assert.Equal(new[] { "connect one", "connect one" }, Log);
    }

    [Fact]
    public async Task APowerShellThatWasClosedIsReplaced()
    {
        using var ps = Runner();
        await ps.RunReusedAsync(Script("'ok'"));
        using (var p = Process.GetProcessById(Assert.Single(ps.IdleSessionIds))) { p.Kill(); p.WaitForExit(); }
        Assert.Equal("fine", (await ps.RunReusedAsync(Script("'fine'"))).Stdout);
        Assert.Single(ps.IdleSessionIds);
    }

    [Fact]
    public async Task TimeoutAndCancelStopTheScriptAndKeepWhatItSaid()
    {
        using var ps = Runner();
        await ps.RunReusedAsync(Script("'ok'"));
        var id = Assert.Single(ps.IdleSessionIds);
        var r = await ps.RunReusedAsync(Script("'partly'; Start-Sleep 60"), timeout: 3);
        Assert.True(r.TimedOut);
        Assert.Contains("partly", r.Stdout);
        Assert.Equal("Stopped after 3 seconds.", r.Stderr);
        Assert.Empty(ps.IdleSessionIds);
        await Task.Delay(500);
        Assert.DoesNotContain(Process.GetProcesses(), p => p.Id == id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();
        Assert.True((await ps.RunReusedAsync(Script("Start-Sleep 60"), ct: cts.Token)).TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
        Assert.Equal("fine", (await ps.RunReusedAsync(Script("'fine'"))).Stdout);
    }

    [Fact]
    public async Task ScriptsAtTheSameTimeDoNotMix()
    {
        using var ps = Runner();
        var all = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => ps.RunReusedAsync(Script($"1..200 | ForEach-Object {{ '{i}' }}; Start-Sleep 1"))));
        for (var i = 0; i < 4; i++)
            Assert.Equal(string.Join("\n", Enumerable.Repeat(i.ToString(), 200)), all[i].Stdout);
        Assert.Equal(PowerShellRunner.MaxSessions, ps.IdleSessionIds.Count);
    }

    [Fact]
    public async Task AnotherConnectionAndAResetStartNew()
    {
        using var ps = Runner();
        await ps.RunReusedAsync(Script("'ok'"));
        Assert.False((await ps.RunReusedAsync(Script("'ok'", "two"))).Reused);
        ps.ResetSessions();
        Assert.Empty(ps.IdleSessionIds);
        Assert.False((await ps.RunReusedAsync(Script("'ok'"))).Reused);
        Assert.Equal(new[] { "connect one", "connect two", "connect one" }, Log);

        var running = ps.RunReusedAsync(Script("Start-Sleep 2; 'ok'"));
        await Task.Delay(500);
        ps.ResetSessions();   // while a script runs: it finishes, and its PowerShell is not used again
        Assert.Equal("ok", (await running).Stdout);
        Assert.Empty(ps.IdleSessionIds);
    }

    [Fact]
    public void ANoteAboutASkippedPictureIsNotAnError()
    {
        const string note = "** ReadThread: Failed to retrieve IMAGE data. Response ignored. ";
        Assert.False(new PsResult { Stderr = $"{note}\r\n{note}" }.Failed);
        Assert.Equal("before\nit broke\n", new PsResult { Stderr = $"before\n{note}\nit broke\n" }.Stderr);
    }

    [Fact]
    public async Task CanBeSwitchedOff()
    {
        using var ps = Runner("0");
        await ps.RunReusedAsync(Script("'ok'"));
        Assert.False((await ps.RunReusedAsync(Script("'ok'"))).Reused);
        Assert.Empty(ps.IdleSessionIds);
    }

    [Fact]
    public void MedianOfTheSpeedTest()
    {
        Assert.Equal(2, SpeedTest.Median(new double[] { 9, 1, 2 }));
        Assert.Equal(1.5, SpeedTest.Median(new double[] { 2, 1 }));
        Assert.Equal(0, SpeedTest.Median(Array.Empty<double>()));
    }
}

/// <summary>Every read-only report, against the pretend XProtect in tests/reports/mock.ps1: the open PowerShell must
/// give what a new one gives, also when other reports ran in it before.</summary>
[Collection("PowerShell")]   // these set PSModulePath, so one class at a time
public sealed class SessionReportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa_test_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PSModulePath", _modulePath);
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        var d = new FileInfo(file).Directory;
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "XProtectAssistant.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("the repository");
    }

    private readonly string? _modulePath = Environment.GetEnvironmentVariable("PSModulePath");
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Repo(), "data"));

    public SessionReportTests()
    {
        var module = Path.Combine(_dir, "MilestonePSTools");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "MilestonePSTools.psm1"),
            $". '{Path.Combine(Repo(), "tests", "reports", "mock.ps1")}'\n" +
            "function Connect-Vms { param([string]$Name, [switch]$AcceptEula) }\nfunction Test-VmsConnection { $true }\nfunction Clear-VmsCache { }\n");
        Environment.SetEnvironmentVariable("PSModulePath", _dir + Path.PathSeparator + _modulePath);
    }

    private static readonly Regex Clock = new(@"\d{1,2}:\d{2}(:\d{2})?|(?<=\d_)\d{2}-\d{2}(-\d{2})?");   // times, and the time in a file name

    [Fact]
    public async Task ReportsGiveTheSameInAnOpenPowerShell()
    {
        using var ps = new PowerShellRunner(Settings.FromValues(new Dictionary<string, string>()));
        var reused = 0;
        var scripts = Catalog.Reports.Values.Where(r => !r.Changes && !r.NeedsInput).Select(r => (r.Id, r.Script)).Append(("status", Catalog.GlancePs));
        foreach (var (id, script) in scripts)
        {
            var code = "Import-Module MilestonePSTools; Connect-Vms -Name 'one' -AcceptEula | Out-Null;\n$P = @{}\n" + Catalog.CommonPs.Trim() + "\n" + script.Trim();
            var alone = ps.RunAsync(code);
            if (id == "backup") await alone;   // both save to the same file in Documents, so not at the same time
            var open = ps.RunReusedAsync(code);
            var (a, b) = (await alone, await open);
            // The pretend XProtect lacks some commands, so a few reports fail: they must then fail in both
            Assert.Equal((id, a.ExitCode, Clock.Replace(a.Stdout, "T")), (id, b.ExitCode, Clock.Replace(b.Stdout, "T")));
            Assert.Equal((id, a.Stderr.Length > 0, a.Files.Count, a.Charts.Count), (id, b.Stderr.Length > 0, b.Files.Count, b.Charts.Count));
            if (b.Reused) reused++;
        }
        Assert.True(reused >= 10, $"only {reused} reports ran in an open PowerShell");
    }

    [Fact]
    public async Task TheSpeedTestTimesBothWays()
    {
        File.WriteAllText(Path.Combine(_dir, "connection.json"), """{"recent":[{"profile":"one"}]}""");
        var settings = Settings.Load(_dir, _dir);
        using var ps = new PowerShellRunner(settings);
        var app = new Assistant(settings, CommandIndex.Load(Path.Combine(Repo(), "data")), Catalog, ps, LlmFactory.Create(settings, new HttpClient()));
        Assert.Equal(2, await SpeedTest.Run(app, new[] { "enable_camera" }));
        Assert.Equal(0, await SpeedTest.Run(app, new[] { "device_counts" }, rounds: 1));
        Assert.Matches(@"device_counts +new +[\d.]+ s +open +[\d.]+ s +saves", File.ReadAllText(Path.Combine(_dir, "speedtest.txt")));
    }
}
