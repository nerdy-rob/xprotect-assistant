using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private const string Base = "https://github.com/nerdy-rob/xprotect-assistant/releases/download/v2.4.1/";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa-update-test-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _msi = Encoding.UTF8.GetBytes("an installer");
    private readonly List<string> _asked = new();
    private string _sums, _assetBase = Base;
    private (string File, string Sha, string Version)? _installed;

    public AppUpdateTests()
    {
        Directory.CreateDirectory(_dir);
        _sums = $"{Convert.ToHexStringLower(SHA256.HashData(_msi))}  XProtectAssistant-2.4.1.msi\n";
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Web(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r));
    }

    private HttpResponseMessage Answer(HttpRequestMessage r)
    {
        var name = r.RequestUri!.Segments[^1];
        _asked.Add(name);
        HttpContent content = name switch
        {
            "latest" => new StringContent(new JsonObject
            {
                ["tag_name"] = "v2.4.1", ["html_url"] = "https://github.com/x", ["body"] = "- New\r\n\r\n### Install\r\nDownload it",
                ["assets"] = new JsonArray(Asset("XProtectAssistant-2.4.1.msi"), Asset("SHA256SUMS.txt")),
            }.ToJsonString()),
            "SHA256SUMS.txt" => new StringContent(_sums),
            _ => new ByteArrayContent(_msi),
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private JsonNode Asset(string name) => new JsonObject { ["name"] = name, ["browser_download_url"] = _assetBase + name, ["size"] = _msi.Length };

    private AppUpdate Updater(Func<bool>? busy = null, string current = "2.4.0", bool installed = true, Action? install = null) =>
        new(Settings.FromValues(new Dictionary<string, string>(), _dir, _dir), busy ?? (() => false), new Web(Answer))
        {
            Current = current, Installed = installed, BusyWait = TimeSpan.FromMilliseconds(10),
            Install = (f, s, v) => { _installed = (f, s, v); install?.Invoke(); return Task.CompletedTask; },
        };

    [Theory]
    [InlineData("2.4.1", "2.4.0", true)]
    [InlineData("2.10.0", "2.9.9", true)]
    [InlineData("2.4.0", "2.4.0", false)]
    [InlineData("2.3.5", "2.4.0", false)]
    [InlineData("2.4.0", "2.4.0-build.160", true)]     // the release replaces a test build with its number
    [InlineData("2.3.5", "2.4.0-build.160", false)]
    [InlineData("2.4.1-beta", "2.4.0", false)]
    [InlineData("2.4.1", "dev", false)]
    public void KnowsWhichVersionIsNewer(string latest, string current, bool newer) => Assert.Equal(newer, AppUpdate.IsNewer(latest, current));

    [Fact]
    public async Task DownloadsChecksAndInstalls()
    {
        using var u = Updater();
        Assert.Throws<ApiException>(() => u.Start());   // nothing found yet
        await u.CheckAsync();
        var s = u.Status();
        Assert.True((bool)s["available"]!);
        Assert.Equal("- New", (string)s["notes"]!);
        u.Start();
        await u.Wait();
        Assert.Equal("", (string)u.Status()["error"]!);
        Assert.Equal("2.4.1", _installed!.Value.Version);
        Assert.Equal(_msi, File.ReadAllBytes(_installed.Value.File));
        u.Start();   // the user said no to Windows, and tries again: no second download
        await u.Wait();
        Assert.Single(_asked, "XProtectAssistant-2.4.1.msi");
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  XProtectAssistant-2.4.1.msi", "does not match")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  Other.msi", "no checksum")]
    public async Task InstallsNothingWithoutTheRightChecksum(string sums, string why)
    {
        _sums = sums;
        using var u = Updater();
        await u.CheckAsync();
        u.Start();
        await u.Wait();
        Assert.Contains(why, (string)u.Status()["error"]!);
        Assert.Null(_installed);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir), "*.msi*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task OnlyTakesFilesFromThisProjectsReleases()
    {
        _assetBase = "https://example.invalid/";
        using var u = Updater();
        await u.CheckAsync();
        Assert.Contains("somewhere else", (string)u.Status()["error"]!);
        Assert.False((bool)u.Status()["available"]!);
    }

    [Fact]
    public async Task WaitsForARunningScriptAndCanBeStoppedThen()
    {
        var busy = true;
        using var u = Updater(() => Volatile.Read(ref busy));
        await u.CheckAsync();
        u.Start();
        for (var i = 0; i < 500 && (string)u.Status()["state"]! != "waiting"; i++) await Task.Delay(10);
        Assert.Equal("waiting", (string)u.Status()["state"]!);
        Assert.Null(_installed);
        u.Cancel();
        await u.Wait();
        Assert.Null(_installed);
        u.Start();
        Volatile.Write(ref busy, false);
        await u.Wait();
        Assert.NotNull(_installed);
    }

    [Fact]
    public async Task ACopyTheInstallerDidNotMakeCannotUpdate()
    {
        using var u = Updater(installed: false);
        await u.CheckAsync();
        Assert.Equal(409, Assert.Throws<ApiException>(() => u.Start()).Status);
    }

    [Fact]
    public void SaysAfterARestartThatTheUpdateFailedAndTidiesUp()
    {
        var folder = Path.Combine(_dir, "updates");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "result.json"), """{"version":"2.4.1","error":"The installation was cancelled."}""");
        File.WriteAllText(Path.Combine(folder, "XProtectAssistant-2.4.1.msi"), "x");
        using var u = Updater();
        u.ReadLastResult();
        Assert.Equal("The installation was cancelled.", (string)u.Status()["error"]!);
        Assert.Empty(Directory.GetFiles(folder));
    }
}
