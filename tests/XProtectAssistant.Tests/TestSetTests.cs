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
}
