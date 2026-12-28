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

    [Fact]
    public void ACheckThatCouldNotRunAsksForApproval() =>
        Assert.NotEmpty(Assistant.ReadCheck("").Reasons);
}
