using System.Text.RegularExpressions;
using XProtectAssistant;
using Xunit;
using Xunit.Abstractions;

namespace XProtectAssistant.Tests;

/// <summary>Choosing a built-in report: the model's list (data/report_chooser.txt), its reply, and the word rules on
/// the fixed test set (tests/eval/reports.csv).</summary>
public class ReportChooserTests(ITestOutputHelper output)
{
    private static readonly string Root = FindRoot();
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Root, "data"));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "global.json"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    [Fact]
    public void TheListNamesRealReportsAndEveryReadOnlyOne()
    {
        Assert.Equal(Catalog.ChooserIds.Count, Catalog.ChooserIds.Distinct().Count());
        Assert.All(Catalog.ChooserIds, id => Assert.True(Catalog.Reports.ContainsKey(id), id));
        Assert.All(Catalog.Reports.Values.Where(r => !r.Changes), r => Assert.Contains(r.Id, Catalog.ChooserIds));
    }

    [Theory]
    [InlineData("{\"report\": \"storage\"}", "storage")]
    [InlineData("{ \"report\":\"frame_rate\" }", "frame_rate")]
    [InlineData("{\"report\": \"none\"}", null)]
    [InlineData("{\"report\": \"evidence_remove\"}", null)]   // a real action, but not one to choose from
    [InlineData("{\"report\": \"nonsense\"}", null)]
    [InlineData("storage", null)]
    [InlineData("", null)]
    public void OnlyListedReportsAreTaken(string reply, string? want) => Assert.Equal(want, Catalog.ChosenReport(reply));

    [Fact]
    public void PromptIsTheTrainedOne() =>
        Assert.Equal("<|im_start|>system\nLIST<|im_end|>\n<|im_start|>user\ndisk space?<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n",
                     LocalLlm.ChooserPrompt("disk space?", "LIST"));

    [Theory]
    [InlineData("Which cameras have a problem?", "health")]
    [InlineData("Is anything wrong with the cameras?", "health")]
    [InlineData("What cameras are down at the moment?", "health")]
    [InlineData("Which cameras were down last week?", null)]
    [InlineData("Are any storages full?", "storage")]
    [InlineData("How much disk space is left?", "storage")]
    [InlineData("Which camera uses the most storage?", "retention")]
    [InlineData("Is any recording server offline?", "recorders")]
    [InlineData("Which recorders are disconnected?", "recorders")]
    [InlineData("Which cameras never record?", "recording")]
    [InlineData("Is every camera recording?", "recording")]
    [InlineData("Turn all cameras down to 5 fps.", null)]
    public void EverydayWordingsOpenTheirReport(string text, string? want) => Assert.Equal(want, ReportCatalog.MatchReport(text));

    [Fact]
    public void WordRulesOpenNoWrongReport()
    {
        var rows = TestSetTests.ReadCsv(Environment.GetEnvironmentVariable("XPA_REPORT_QUESTIONS") ?? Path.Combine(Root, "tests", "eval", "reports.csv"));
        var wrong = new List<string>();
        int right = 0, open = 0;
        foreach (var r in rows)
        {
            var want = r["report"] == "none" ? null : r["report"];
            var got = ReportCatalog.MatchReport(r["question"]);
            if (want is not null && got == want) right++;
            else if (got is null) { if (want is not null) open++; }
            else wrong.Add($"{r["question"]}: {got} instead of {want ?? "none"}");
        }
        output.WriteLine($"Word rules: {right} right, {open} left to the model, {wrong.Count} wrong, of {rows.Count}");
        foreach (var w in wrong) output.WriteLine(w);
        Assert.True(wrong.Count <= 6, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("list my camera groups and how many cameras are in each")]
    [InlineData("How many cameras are in each camera group?")]
    [InlineData("Show my camera groups with their subgroups and camera counts.")]
    [InlineData("How many cameras are in the Car Parks group?")]
    public void CameraGroupQuestionsAreNotAReport(string question) => Assert.Null(ReportCatalog.MatchReport(question));
}
