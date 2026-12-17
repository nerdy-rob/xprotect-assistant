using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

public class EmailTests
{
    [Fact]
    public void AddressesAreSplitAndChecked()
    {
        Assert.Equal(new[] { "a@x.com", "b@y.org" }, EmailSender.ParseAddresses(" a@x.com; b@y.org, A@X.com "));
        Assert.Empty(EmailSender.ParseAddresses(""));
        var e = Assert.Throws<ApiException>(() => EmailSender.ParseAddresses("a@x.com, not-an-address"));
        Assert.Contains("not-an-address", e.Message);
    }

    [Theory]
    [InlineData(401, "Key not found", "did not accept the API key")]
    [InlineData(400, "valid sender email required", "sender address")]
    [InlineData(401, "We have detected you are using an unrecognised IP address", "blocked this PC's IP address")]
    [InlineData(500, "boom", "did not send the email")]
    public void BrevoErrorsAreExplained(int status, string message, string expected)
    {
        var text = EmailSender.ExplainError(status, message);
        Assert.Contains(expected, text);
        Assert.Contains($"HTTP {status}", text);
    }

    [Fact]
    public void LargeAttachmentsAreLeftOut()
    {
        var dir = Directory.CreateTempSubdirectory("xpa-mail").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "report.html"), "<p>small</p>");
            File.WriteAllBytes(Path.Combine(dir, "huge.zip"), new byte[EmailSender.MaxAttachmentBytes + 1]);
            var (attach, skipped) = EmailSender.ChooseAttachments(Directory.GetFiles(dir));
            Assert.Equal(new[] { "report.html" }, attach.Select(Path.GetFileName));
            Assert.Equal(new[] { "huge.zip" }, skipped);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void EmailBodyIsEscapedAndSummarised()
    {
        var result = new PsResult { Stdout = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"Camera <{i}>")) };
        var html = ReportEmail.Body("Camera report", "vms & co", new DateTime(2026, 12, 17, 7, 30, 0), new(), result, true,
                                    @"C:\Reports\Camera report 2026-12-17 0730", new() { "big.zip" });
        Assert.Contains("Camera &lt;1&gt;", html);
        Assert.Contains("vms &amp; co", html);
        Assert.DoesNotContain("Camera &lt;45&gt;", html);       // only the first 40 lines
        Assert.Contains("10 more lines", html);
        Assert.Contains("big.zip", html);
    }

    [Fact]
    public void ScheduleKeepsItsEmailAddresses()
    {
        var s = new Schedule { Id = "x", Report = "cameras", EmailTo = new() { "a@x.com" } };
        var json = new JsonObject
        {
            ["id"] = "x", ["report"] = "cameras", ["email_to"] = new JsonArray("a@x.com", "b@y.org"),
        };
        Assert.Equal(new[] { "a@x.com", "b@y.org" }, Schedule.FromJson(json).EmailTo);
        Assert.Empty(Schedule.FromJson(new JsonObject { ["id"] = "y", ["report"] = "cameras" }).EmailTo);
        Assert.Single(s.EmailTo);
    }
}
