using XProtectAssistant;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>Keeps tests/eval/questions.csv (the model test set) consistent with the app.</summary>
public class TestSetTests
{
    private static readonly string Root = FindRoot();
    private static readonly CommandIndex Index = CommandIndex.Load(Path.Combine(Root, "data"));
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Root, "data"));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "global.json"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    /// <summary>Reads a CSV file with quoted fields ("" for a quote inside a field).</summary>
    public static List<Dictionary<string, string>> ReadCsv(string path)
    {
        var records = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var text = File.ReadAllText(path);
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Any(f => f.Length > 0)) records.Add(row);
                row = new List<string>();
            }
            else field.Append(c);
        }
        row.Add(field.ToString());
        if (row.Any(f => f.Length > 0)) records.Add(row);
        var head = records[0];
        return records.Skip(1).Select(r => head.Select((h, i) => (h, v: i < r.Count ? r[i] : "")).ToDictionary(x => x.h, x => x.v)).ToList();
    }

    private static readonly List<Dictionary<string, string>> Rows = ReadCsv(Path.Combine(Root, "tests", "eval", "questions.csv"));

    [Fact]
    public void RowsAreComplete()
    {
        Assert.NotEmpty(Rows);
        Assert.Equal(Rows.Count, Rows.Select(r => r["id"]).Distinct().Count());
        foreach (var r in Rows)
        {
            Assert.False(string.IsNullOrWhiteSpace(r["question"]), r["id"]);
            Assert.Contains(r["changes_anything"], new[] { "yes", "no" });
        }
    }

    [Fact]
    public void ExpectedRoutesMatchTheApp()
    {
        foreach (var r in Rows)
        {
            Assert.True((r["expected_route"] == "app") == Assistant.AsksAboutTheApp(r["question"]), $"{r["id"]}: is it a question about the app?");
            if (r["expected_route"] == "app") continue;
            var want = r["expected_route"] == "model" ? null : r["expected_route"];
            if (want is not null) Assert.True(Catalog.Reports.ContainsKey(want), $"{r["id"]}: no report '{want}'");
            Assert.True(want == ReportCatalog.MatchReport(r["question"]), $"{r["id"]}: expected {want ?? "model"}, app chose {ReportCatalog.MatchReport(r["question"]) ?? "model"}");
        }
    }

    [Fact]
    public void ShouldUseCommandsExist()
    {
        foreach (var r in Rows)
            foreach (var cmd in r["should_use"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                Assert.True(Safety.FindUnknownCommands(cmd, Index).Count == 0, $"{r["id"]}: unknown command {cmd}");
    }

    /// <summary>The written training examples in training/examples/*.ps1x: (header, changes, script).</summary>
    private static IEnumerable<(string Header, bool Changes, string Script)> TrainingExamples()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "training", "examples"), "*.ps1x").Order(StringComparer.Ordinal))
        {
            var text = File.ReadAllText(file).Replace("\r\n", "\n");
            foreach (var block in System.Text.RegularExpressions.Regex.Split(text, @"(?m)^(?=### (?!EXPLAIN))").Where(b => b.Trim().Length > 0))
            {
                var lines = block.Split('\n');
                var parts = lines[0][4..].Split('|', 3);
                var script = string.Join("\n", lines.Skip(1).Where(l => !l.StartsWith("### EXPLAIN "))).Trim();
                yield return ($"{Path.GetFileName(file)} {parts[0].Trim()}", parts[1].Trim() == "yes", script);
            }
        }
    }

    [Fact]
    public void TrainingExamplesThatChangeThingsNeedApproval()
    {
        // An example labelled as changing something must also be caught by the app's own check; otherwise the app
        // would run it without asking. (The reverse is allowed: the check is cautious and also asks for some reads.)
        var missed = TrainingExamples()
            .Where(e => e.Changes && e.Script.Length > 0 && Safety.ClassifyScript(e.Script, Index).Count == 0)
            .Select(e => e.Header).ToList();
        Assert.True(missed.Count == 0, "Not caught by the safety check: " + string.Join("; ", missed));
    }

    [Fact]
    public void TrainingExamplesUseKnownCommands()
    {
        var bad = TrainingExamples()
            .Select(e => (e.Header, Unknown: Safety.FindUnknownCommands(e.Script, Index)))
            .Where(e => e.Unknown.Count > 0).Select(e => $"{e.Header}: {string.Join(", ", e.Unknown)}").ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }
}
