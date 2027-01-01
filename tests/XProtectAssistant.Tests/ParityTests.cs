using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>The .NET port must give the same answers as the Python app did (tests/data/golden.json was recorded
/// from version 1, the Python app), and must pass the original read-only safety cases.</summary>
public class ParityTests
{
    private static readonly string Root = FindRoot();
    private static readonly CommandIndex Index = CommandIndex.Load(Path.Combine(Root, "data"));
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Root, "data"));
    private static readonly JsonObject Golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", "data", "golden.json")))!.AsObject();

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "global.json"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    private static IEnumerable<JsonObject> Cases(string key) => Golden[key]!.AsArray().Select(n => n!.AsObject());
    private static List<string> Strings(JsonNode? n) => n!.AsArray().Select(x => (string)x!).ToList();

    private static Assistant NewAssistant()
    {
        var s = Settings.FromValues(new Dictionary<string, string> { ["AI_PROVIDER"] = "anthropic" });
        var a = new Assistant(s, Index, Catalog, new PowerShellRunner(s), LlmFactory.Create(s, new HttpClient()));
        a.Conn.Connected = true;
        a.Conn.Profile = "XProtectAssistant-vms";
        return a;
    }

    [Fact]
    public void SafetyCasesFromTheLab()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", "data", "safety_cases.json")))!.AsArray();
        Assert.True(cases.Count >= 18);
        var failures = new List<string>();
        foreach (var c in cases)
        {
            var reasons = Safety.ClassifyScript((string)c!["code"]!, Index);
            if ((reasons.Count > 0) != (bool)c["needs_approval"]!) failures.Add($"{c["name"]}: {string.Join(", ", reasons)}");
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void ParameterCheckSeesParametersBehindAnApostropheComment()
    {
        var code = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", "data", "safety_cases.json")))!.AsArray()[0]!["code"]!.GetValue<string>();
        var used = Safety.UsedParams(code, Index);
        Assert.Contains("Kind", used["Get-ConfigurationItem"]);
    }

    [Fact]
    public void ClassifyMatchesPython()
    {
        foreach (var c in Cases("classify"))
            Assert.Equal(Strings(c["reasons"]), Safety.ClassifyScript((string)c["code"]!, Index));
    }

    [Fact]
    public void StripLiteralsMatchesPython()
    {
        foreach (var c in Cases("strip"))
        {
            Assert.Equal((string)c["out"]!, Safety.StripLiterals((string)c["code"]!));
            Assert.Equal((string)c["out_blank"]!, Safety.StripLiterals((string)c["code"]!, blankDouble: true));
        }
    }

    [Fact]
    public void UnknownCommandsMatchPython()
    {
        foreach (var c in Cases("unknown"))
            Assert.Equal(Strings(c["out"]), Safety.FindUnknownCommands((string)c["code"]!, Index));
    }

    [Fact]
    public void UsedParamsMatchPython()
    {
        foreach (var c in Cases("used_params"))
        {
            var want = c["out"]!.AsObject().ToDictionary(kv => kv.Key, kv => Strings(kv.Value));
            var got = Safety.UsedParams((string)c["code"]!, Index)
                .ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(x => x, StringComparer.Ordinal).ToList());
            Assert.Equal(want.OrderBy(k => k.Key, StringComparer.Ordinal), got.OrderBy(k => k.Key, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ReportMatchingMatchesPython()
    {
        foreach (var c in Cases("match_report"))
            Assert.True((string?)c["out"] == ReportCatalog.MatchReport((string)c["text"]!), (string)c["text"]!);
        foreach (var c in Cases("detailed"))
            Assert.Equal((bool)c["out"]!, Assistant.IsDetailedQuestion((string)c["text"]!));
        foreach (var c in Cases("storage_change"))
            Assert.True((bool)c["out"]! == StorageRules.WantsStorageChange((string)c["text"]!), (string)c["text"]!);
    }

    [Theory]
    [InlineData("show me a snapshot of each camera", "snapshots")]
    [InlineData("can you show me snapshot of all of my cameras", "snapshots")]
    [InlineData("live images from every camera", "snapshots")]
    [InlineData("show the front door camera as it was at 2pm yesterday", null)]
    [InlineData("change the snapshot settings on the cameras", null)]
    [InlineData("do all of my cameras have motion enabled?", "motion")]
    [InlineData("Which cameras have motion detection enabled?", "motion")]
    [InlineData("turn on motion detection for the lobby camera", null)]
    public void SnapshotRequestsUseTheSnapshotWall(string text, string? want) =>
        Assert.Equal(want, ReportCatalog.MatchReport(text));

    [Theory]
    [InlineData("who is logged in right now?", "online")]
    [InlineData("Who's online?", "online")]
    [InlineData("which users are currently logged on", "online")]
    [InlineData("who logged in yesterday", "log")]
    [InlineData("what can each role do on the cameras?", "permissions")]
    [InlineData("which roles can export video", "permissions")]
    [InlineData("show the effective permissions", "permissions")]
    [InlineData("who has access", "access")]
    [InlineData("which cameras are online?", null)]
    [InlineData("add export to what each role can do", null)]
    public void AccessQuestionsOpenTheRightReport(string text, string? want) =>
        Assert.Equal(want, ReportCatalog.MatchReport(text));

    [Theory]
    [InlineData("when do the certificates expire?", "certificates")]
    [InlineData("is any certificate about to expire", "certificates")]
    [InlineData("renew the certificate and restart the recording server", null)]
    [InlineData("which roles can see passwords", "password_roles")]
    [InlineData("who can view the camera passwords?", "password_roles")]
    [InlineData("which cameras share a default password", "passwords")]
    [InlineData("are there new Milestone hotfixes?", "hotfixes")]
    [InlineData("which hotfixes are installed", "hotfixes")]
    [InlineData("is our licence still in Care?", "care")]
    [InlineData("what is the latest XProtect version", "care")]
    [InlineData("is there a new version of XProtect?", "care")]
    [InlineData("install the new hotfix and restart the recording server", null)]
    [InlineData("licence status", "licences")]
    [InlineData("show server health", "server_health")]
    [InlineData("are all the Milestone services running?", "server_health")]
    [InlineData("is any recording server losing video", "server_health")]
    [InlineData("are the recording servers running", "recorders")]
    [InlineData("camera health check", "health")]
    [InlineData("will every camera really record?", "will_record")]
    [InlineData("which cameras have no recording rule", "will_record")]
    [InlineData("which cameras are not recording", "recording")]
    [InlineData("will failover take over?", "recorders")]
    public void QuestionsAboutTheNewChecksOpenThem(string text, string? want) =>
        Assert.Equal(want, ReportCatalog.MatchReport(text));

    [Fact]
    public void RelevantCommandsMatchPython()
    {
        foreach (var c in Cases("relevant_commands"))
            Assert.Equal(Strings(c["out"]), Index.RelevantCommands((string)c["text"]!));
    }

    [Fact]
    public void LooseJsonMatchesPython()
    {
        foreach (var c in Cases("loose"))
        {
            var got = ModelReply.ParseLoose((string)c["text"]!);
            Assert.True(JsonNode.DeepEquals(c["out"], got), $"{c["text"]}\nwant {c["out"]!.ToJsonString()}\ngot  {got.ToJsonString()}");
        }
    }

    [Fact]
    public void PreambleMatchesPython()
    {
        var a = NewAssistant();
        Assert.Equal((string)Golden["preamble"]!, a.Preamble());
        foreach (var c in Cases("ensure_preamble"))
            Assert.Equal((string)c["out"]!, a.EnsurePreamble((string)c["code"]!));
    }

    [Fact]
    public void ModelWrittenConnectionLinesAreReplaced()
    {
        var a = NewAssistant();
        Assert.Equal(a.Preamble() + "\nGet-VmsCamera | Select-Object Name, Enabled",
                     a.EnsurePreamble("Connect-Vms -ShowDialog -AcceptEula; Get-VmsCamera | Select-Object Name, Enabled"));
        Assert.Equal(a.Preamble() + "\nGet-VmsCamera",
                     a.EnsurePreamble("Import-Module MilestonePSTools\nConnect-Vms -ServerAddress http://x -AcceptEula\nGet-VmsCamera"));
        Assert.Equal("", a.EnsurePreamble("Connect-Vms -ShowDialog"));
    }

    [Fact]
    public void ServerNamesMatchPython()
    {
        foreach (var c in Cases("server"))
        {
            if (c["error"] is not null)
            {
                var e = Assert.Throws<ApiException>(() => Assistant.NormalizeServer((string)c["in"]!));
                Assert.Equal((int)c["error"]!, e.Status);
            }
            else
            {
                var s = Assistant.NormalizeServer((string)c["in"]!);
                Assert.Equal((string)c["out"]!, s);
                Assert.Equal((string)c["profile"]!, Assistant.ProfileFor(s));
            }
        }
    }

    [Fact]
    public void ReportInputsMatchPython()
    {
        foreach (var c in Cases("report_inputs"))
        {
            var raw = c["params"]!.AsObject().ToDictionary(kv => kv.Key, kv => (string)kv.Value!);
            if (c["error"] is not null)
            {
                var e = Assert.Throws<ApiException>(() => Catalog.ReportInputs((string)c["id"]!, raw, "http://127.0.0.1:8000"));
                Assert.Equal((int)c["error"]!, e.Status);
            }
            else
            {
                var (line, shown) = Catalog.ReportInputs((string)c["id"]!, raw, "http://127.0.0.1:8000");
                Assert.Equal((string)c["line"]!, line);
                Assert.Equal(Strings(c["shown"]), shown);
            }
        }
    }

    [Fact]
    public void SystemPromptMatchesPython()
    {
        var a = NewAssistant();
        var prompt = Index.BuildSystemPrompt("set the retention on storage for camera Corridor", null, a.Preamble(), compact: false);
        Assert.Equal((int)Golden["system_prompt_len"]!, prompt.Length);
    }

    [Fact]
    public void CompactPromptIsMuchSmaller()
    {
        var a = NewAssistant();
        const string q = "Which cameras have motion detection enabled?";
        var full = Index.BuildSystemPrompt(q, null, a.Preamble(), compact: false);
        var compact = Index.BuildSystemPrompt(q, null, a.Preamble(), compact: true);
        Assert.True(compact.Length < 13_000, $"compact prompt is {compact.Length} characters");
        Assert.True(compact.Length < full.Length * 0.65, $"compact {compact.Length} vs full {full.Length}");
        Assert.Contains("Get-VmsCamera", compact);
    }

    [Fact]
    public void EveryReportHasItsScript()
    {
        Assert.Equal(42, Catalog.Reports.Count);
        Assert.All(Catalog.Reports.Values, r => Assert.False(string.IsNullOrWhiteSpace(r.Script), r.Id));
        Assert.Contains("sc_view", Catalog.Reports.Keys);
        Assert.Equal(5, Catalog.OptionScripts.Count);
        Assert.False(string.IsNullOrWhiteSpace(Catalog.CommonPs));
        Assert.False(string.IsNullOrWhiteSpace(Catalog.GlancePs));
    }

    [Fact]
    public void ChartsAreNormalized()
    {
        var chart = JsonNode.Parse("""{"Kind":"Bar","Title":"Per port","Items":[{"Label":"80","Value":"3"},{"Label":"<b>x</b>","Value":null}]}""");
        var n = PowerShellRunner.NormalizeChart(chart)!;
        Assert.Equal("bar", (string)n["kind"]!);
        Assert.Single(n["items"]!.AsArray());
        Assert.Equal(3.0, (double)n["items"]![0]!["value"]!);
    }

    [Fact]
    public void LocalPromptDisablesThinking()
    {
        var p = LocalLlm.BuildPrompt(new[] { new ChatMessage("user", "list cameras") }, "SYS");
        Assert.StartsWith("<|im_start|>system\nSYS", p);
        Assert.EndsWith("<|im_start|>assistant\n<think>\n\n</think>\n\n", p);
    }
}
