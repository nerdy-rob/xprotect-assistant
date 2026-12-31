using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>What happens to a model's script before it may run, with a pretend model and a pretend MilestonePSTools,
/// in a real PowerShell.</summary>
[Collection("PowerShell")]
public sealed class ScriptCheckTests : IDisposable
{
    private const string Module = """
        function Connect-Vms { param([string]$Name, [switch]$AcceptEula, [switch]$IncludeChildSites) 'server' }
        function Get-VmsCamera { [pscustomobject]@{ Name = 'Door' } }
        function Remove-VmsHardware { [IO.File]::AppendAllText($env:XPA_TEST_LOG, 'removed') }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa_test_" + Guid.NewGuid().ToString("N"));
    private readonly string? _modulePath = Environment.GetEnvironmentVariable("PSModulePath");
    private string LogFile => Path.Combine(_dir, "log.txt");

    public ScriptCheckTests()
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

    /// <summary>Answers with the given scripts in turn, always claiming they are read-only.</summary>
    private sealed class FakeLlm(params string[] scripts) : ILlm
    {
        public List<string> Asked { get; } = new();
        public string Name => "fake";
        public string ModelLabel => "fake";
        public bool Configured => true;
        public Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default)
        {
            Asked.Add(messages[^1].Content);
            return Task.FromResult(new JsonObject
            {
                ["explanation"] = "Answer.", ["powershell_code"] = scripts[Math.Min(Asked.Count, scripts.Length) - 1], ["requires_approval"] = false,
            });
        }
    }

    private static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d!.FullName, "global.json"))) d = d.Parent;
            return d.FullName;
        }
    }

    private static Assistant NewAssistant(ILlm llm)
    {
        var s = Settings.FromValues(new Dictionary<string, string>());
        var data = Path.Combine(Root, "data");
        var a = new Assistant(s, CommandIndex.Load(data), ReportCatalog.Load(data), new PowerShellRunner(s), llm);
        a.Conn.Connected = true;
        a.Conn.Profile = "one";
        return a;
    }

    [Theory]
    [InlineData("Get-VmsCamera | ForEach-Object Delete", true)]
    [InlineData("Get-VmsCamera | % -MemberName 'Delete'", true)]
    [InlineData("Get-VmsCamera | ForEach-Object -Member:Delete", true)]
    [InlineData("Get-VmsCamera | ForEach-Object ChangeIt 1", true)]
    [InlineData("Get-VmsCamera | ForEach-Object -MemberName Any -ArgumentList 1", true)]
    [InlineData("$m = 'Delete'; Get-VmsCamera | ForEach-Object $m", true)]
    [InlineData("$m = 'Delete'; (Get-VmsCamera).$m()", true)]
    [InlineData("(Get-VmsCamera).'Delete'()", true)]
    [InlineData("Get-VmsCamera | ForEach-Object Name", false)]
    [InlineData("Get-VmsCamera | ForEach-Object Settings", false)]
    [InlineData("Get-VmsCamera | ForEach-Object -MemberName StartTime", false)]
    [InlineData("Get-VmsCamera | ForEach-Object { $_.Name.ToUpper() } -End { 'x' } -ErrorAction Stop", false)]
    [InlineData("foreach ($c in Get-VmsCamera) { $c.Name.Trim() }", false)]
    public async Task AMethodCalledByNameNeedsApproval(string script, bool needs)
    {
        var a = NewAssistant(new FakeLlm(script));
        var check = await a.CheckScript(script);
        Assert.True(check.Checked);
        Assert.Empty(check.Missing);
        Assert.Equal(needs ? new[] { "runs a method by name" } : Array.Empty<string>(), check.Reasons);
        if (!script.Contains("ForEach-Object Delete")) return;
        var r = await Ask(new FakeLlm(script), Question);   // and through the whole chat
        Assert.True((bool)r["requires_approval"]!);
        Assert.Null(r["result"]);
    }

    private static Task<JsonObject> Ask(ILlm llm, string text) => NewAssistant(llm).Chat(new JsonObject
    {
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }),
    }, CancellationToken.None);

    private const string Question = "tell me something unusual about this place";

    [Theory]
    [InlineData("what can you do?")]
    [InlineData("What can you do")]
    [InlineData("hi, what can you help me with?")]
    [InlineData("help")]
    [InlineData("who are you?")]
    [InlineData("What can I ask you?")]
    [InlineData("what does this app do?")]
    public async Task QuestionsAboutTheAppAreAnsweredWithoutTheModel(string text)
    {
        var llm = new FakeLlm("powershell_code");
        var r = await Ask(llm, text);
        Assert.Empty(llm.Asked);
        Assert.Equal("", (string)r["powershell_code"]!);
        Assert.Null(r["result"]);
        var said = (string)r["explanation"]!;
        Assert.Contains("Camera health check", said);
        Assert.Contains("- Rename cameras by pattern", said);
        Assert.Contains("Approve & Execute", said);
    }

    [Theory]
    [InlineData("what can you do about the offline cameras?")]
    [InlineData("help me add a camera")]
    [InlineData("what are your storage settings")]
    [InlineData("who are you recording")]
    [InlineData("list cameras")]
    public void RequestsAreNotTakenForQuestionsAboutTheApp(string text) => Assert.False(Assistant.AsksAboutTheApp(text));

    [Theory]
    [InlineData("powershell_code", true)]
    [InlineData("<powershell_code>", true)]
    [InlineData("```\npowershell_code\n```", true)]
    [InlineData("string", true)]
    [InlineData("None", true)]
    [InlineData("N/A", true)]
    [InlineData("# no script needed", true)]
    [InlineData("  ", true)]
    [InlineData("Get-VmsCamera", false)]
    [InlineData("hostname", false)]
    [InlineData("$code", false)]
    [InlineData("'none'; Get-VmsCamera", false)]
    public void PlaceholdersAreNotScripts(string code, bool placeholder) =>
        Assert.Equal(placeholder ? "" : code, ModelReply.Script(new JsonObject { ["powershell_code"] = code }));

    [Fact]
    public async Task ThePlaceholderIsNeverRun()
    {
        var r = await Ask(new FakeLlm("powershell_code"), Question);
        Assert.Equal("", (string)r["powershell_code"]!);
        Assert.Null(r["result"]);
        Assert.False((bool)r["requires_approval"]!);
        Assert.Contains("nothing was run", (string)r["explanation"]!);
    }

    [Fact]
    public async Task AWordPowerShellDoesNotKnowIsSentBackThenHeldForApproval()
    {
        var llm = new FakeLlm("made_up_word");
        var r = await Ask(llm, Question);
        Assert.Equal(2, llm.Asked.Count);
        Assert.Contains("made_up_word", llm.Asked[1]);
        Assert.True((bool)r["requires_approval"]!);
        Assert.Null(r["result"]);
        Assert.Contains("made_up_word", (string)r["warnings"]![0]!);
    }

    [Fact]
    public async Task ACorrectedScriptRuns()
    {
        var r = await Ask(new FakeLlm("made_up_word", "Get-VmsCamera | foreach { $_.Name }"), Question);
        Assert.False((bool)r["requires_approval"]!);
        Assert.True(((string)r["result"]!["stdout"]!).Contains("Door"), r.ToJsonString());
    }

    [Theory]
    [InlineData("hostname", "runs hostname")]                              // a program
    [InlineData("Get-VmsCamera | % { hostname }", "runs hostname")]        // inside a block
    [InlineData("\"$(hostname)\"", "runs hostname")]                       // inside a string
    [InlineData("$x = { 1 }\n. $x", "runs code chosen while the script runs")]
    public async Task ProgramsWaitForApproval(string script, string reason)
    {
        var r = await Ask(new FakeLlm(script), Question);
        Assert.True((bool)r["requires_approval"]!);
        Assert.Null(r["result"]);
        Assert.Contains(reason, r["forced_reasons"]!.AsArray().Select(x => (string)x!));
    }

    [Fact]
    public async Task OwnFunctionsAndShortNamesStillRunAutomatically()
    {
        var r = await Ask(new FakeLlm("function Show { param($c) $c.Name }\nGet-VmsCamera | where { $_.Name } | foreach { Show $_ }"), Question);
        Assert.False((bool)r["requires_approval"]!, r.ToJsonString());
        Assert.True(((string)r["result"]!["stdout"]!).Contains("Door"), r.ToJsonString());
    }

    [Theory]
    [InlineData("Get-VmsCamera\nRemove-VmsHardware\n$x | Format-Table Name")]
    [InlineData("Get-VmsCamera; Remove-VmsHardware | Format-Table Name")]
    [InlineData("Get-VmsCamera (Remove-VmsHardware) | Format-Table Name")]
    public async Task CheckingColumnNamesNeverRunsAChange(string script)
    {
        var r = await Ask(new FakeLlm(script), Question);
        Assert.True((bool)r["requires_approval"]!);
        Assert.False(File.Exists(LogFile), "the change ran before it was approved");
    }

    [Theory]
    [InlineData("$c | Get-SequenceData -SequenceType MotionSequence | Format-Table StartTime, EndTime", "EventSequence")]
    [InlineData("$c | Get-SequenceData | ForEach-Object { $_.StartTime }", "EventSequence")]
    [InlineData("$s = $c | Get-SequenceData\nforeach ($x in $s) { $x.EndTime }", "EventSequence")]
    [InlineData("Get-VmsViewGroup -Name 'Main' -Recurse", "-Name")]
    [InlineData("Get-VmsViewGroup -Recurse `\n  -Name 'Main'", "-Name")]
    [InlineData("Get-VmsCamera | Where-Object { -not $_.Enabled }", "-EnableFilter Disabled")]
    [InlineData("Get-VmsHardware | where { $_.Enabled -eq $false } | ft Name", "-EnableFilter Disabled")]
    [InlineData("Get-VmsCamera | Where-Object Enabled -eq $false", "-EnableFilter Disabled")]
    [InlineData("(Get-VmsSite).Version", "Get-VmsManagementServer")]
    [InlineData("Get-VmsCamera | ForEach-Object -Parallel { $_ }", "5.1")]
    [InlineData("Get-VmsCamera | Get-Stream", "Get-VmsCameraStream")]
    [InlineData("Get-OverallSecurity -Role $r", "Get-VmsRoleOverallSecurity")]
    public void KnownMistakesAreFound(string code, string says) => Assert.Contains(says, Assert.Single(KnownMistakes.Find(code)));

    [Theory]
    [InlineData("$c | Get-SequenceData -StartTime $a -EndTime $b | ForEach-Object { $_.EventSequence.StartDateTime }")]
    [InlineData("$c | Get-SequenceData -StartTime $a -EndTime $b | Measure-Object")]
    [InlineData("Get-VmsViewGroup -Name 'Main'\nGet-VmsViewGroup -Recurse")]
    [InlineData("Get-VmsCamera -EnableFilter All | Where-Object { -not $_.Enabled }")]
    [InlineData("Get-VmsCamera | Where-Object { $_.Enabled }")]
    [InlineData("Get-VmsRule | Where-Object { -not $_.Enabled }")]
    [InlineData("Get-VmsCameraStream -Camera $c")]
    [InlineData("'Get-Stream' # (Get-VmsSite).Version")]
    [InlineData("Get-VmsSite | Select-Object Name; (Get-VmsManagementServer).Version")]
    public void SoundScriptsAreNotMistakes(string code) => Assert.Empty(KnownMistakes.Find(code));

    /// <summary>What the app itself shows the model must not have them either.</summary>
    [Fact]
    public void TheAppsOwnExamplesHaveNoKnownMistakes()
    {
        var examples = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "data", "reference_examples.json")))!;
        var all = (examples as JsonArray ?? examples["examples"]!.AsArray()).Select(e => (string)e!["code"]!).ToList();
        Assert.NotEmpty(all);
        Assert.All(all, c => Assert.Empty(KnownMistakes.Find(c)));
    }

    [Fact]
    public async Task AKnownMistakeIsSentBackAndTheBetterScriptRuns()
    {
        var llm = new FakeLlm("Get-VmsCamera | Where-Object { -not $_.Enabled }", "Get-VmsCamera | foreach { $_.Name }");
        var r = await Ask(llm, Question);
        Assert.Equal(2, llm.Asked.Count);
        Assert.Contains("-EnableFilter Disabled", llm.Asked[1]);
        Assert.Contains("Door", (string)r["result"]!["stdout"]!);
        Assert.Empty(r["warnings"]!.AsArray());
    }

    [Theory]
    [InlineData("Get-VmsCamera | Where-Object { -not $_.Enabled }")]   // the same again
    [InlineData("made_up_word")]                                       // worse
    [InlineData("powershell_code")]                                    // no script
    public async Task AWorseSecondTryIsNotTaken(string second)
    {
        const string first = "Get-VmsCamera | Where-Object { -not $_.Enabled }";
        var r = await Ask(new FakeLlm(first, second), Question);
        Assert.EndsWith(first, (string)r["powershell_code"]!);
        Assert.Contains("may be empty or wrong", (string)Assert.Single(r["warnings"]!.AsArray())!);
    }

    [Fact]
    public void ACheckThatCouldNotRunAsksForApproval() =>
        Assert.NotEmpty(Assistant.ReadCheck("").Reasons);
}
