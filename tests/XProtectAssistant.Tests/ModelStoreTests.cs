using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

public sealed class ModelStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa-model-test-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, byte[]> _files = new()
    {
        ["genai_config.json"] = Encoding.UTF8.GetBytes("{}"),
        ["model.onnx.data"] = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 31 % 251)).ToArray(),
    };
    private readonly byte[] _zip;
    private readonly string _app, _user, _wanted;

    public ModelStoreTests()
    {
        _app = Path.Combine(_dir, "app");
        _user = Path.Combine(_dir, "user");
        _wanted = Path.Combine(_user, "models", "t2");
        _zip = Zip(_files);
        Directory.CreateDirectory(Path.Combine(_app, "data"));
        Directory.CreateDirectory(_user);
        File.WriteAllText(Path.Combine(_app, "data", "model.json"), new JsonObject
        {
            ["id"] = "t2", ["name"] = "Test model", ["genai"] = "0", ["url"] = "https://example.invalid/m.zip", ["download_size"] = _zip.Length,
            ["files"] = new JsonArray(_files.Select(f => (JsonNode)new JsonObject
            {
                ["name"] = f.Key, ["size"] = f.Value.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(f.Value)),
            }).ToArray()),
        }.ToJsonString());
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static byte[] Zip(Dictionary<string, byte[]> files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create))
            foreach (var (name, bytes) in files) { using var s = z.CreateEntry(name, CompressionLevel.NoCompression).Open(); s.Write(bytes); }
        return ms.ToArray();
    }

    private ModelStore Store(HttpMessageHandler? web = null, Dictionary<string, string>? settings = null) =>
        new(Settings.FromValues(settings ?? new(), _app, _user), web ?? new Web(_ => throw new InvalidOperationException("no download expected")));

    private sealed class Web(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r));
    }

    /// <summary>A body that breaks off after some bytes, as a dropped connection does.</summary>
    private sealed class Broken(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) =>
            Position == Length ? throw new IOException("connection reset") : base.ReadAsync(b, ct);
    }

    private void WriteFolder(string name, Dictionary<string, byte[]> files)
    {
        var d = Path.Combine(_user, "models", name);
        Directory.CreateDirectory(d);
        foreach (var (n, b) in files) File.WriteAllBytes(Path.Combine(d, n), b);
    }

    private static async Task<string> Run(ModelStore m, string? zip = null)
    {
        m.Start(zip);
        await m.Wait();
        return (string)m.Status()["error"]!;
    }

    [Fact]
    public async Task BrokenDownloadGoesOnWhereItStopped()
    {
        var from = new List<long?>();
        using var m = Store(new Web(r =>
        {
            var start = r.Headers.Range?.Ranges.First().From;
            from.Add(start);
            if (start is null)
            {
                var c = new StreamContent(new Broken(_zip[..100_000]));
                c.Headers.ContentLength = _zip.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = c };
            }
            var rest = new ByteArrayContent(_zip[(int)start..]);
            rest.Headers.ContentRange = new ContentRangeHeaderValue(start.Value, _zip.Length - 1, _zip.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = rest };
        }));
        Assert.Contains("interrupted", await Run(m));
        Assert.False(m.UpToDate);
        Assert.Equal("", await Run(m));
        Assert.Equal(new long?[] { null, 100_000 }, from);
        Assert.True(m.UpToDate);
        Assert.Equal(_wanted, m.ModelPath);
        Assert.Equal(_files["model.onnx.data"], File.ReadAllBytes(Path.Combine(_wanted, "model.onnx.data")));
        Assert.Equal(new[] { _wanted }, Directory.GetFileSystemEntries(Path.Combine(_user, "models")));   // nothing left over
    }

    [Fact]
    public async Task ServerWithoutResumeStartsAgain()
    {
        Directory.CreateDirectory(Path.Combine(_user, "models"));
        File.WriteAllBytes(Path.Combine(_user, "models", "t2.zip.part"), new byte[5000]);
        using var m = Store(new Web(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) }));
        Assert.Equal("", await Run(m));
        Assert.True(m.UpToDate);
    }

    [Fact]
    public async Task DamagedOrWrongFileInstallsNothing()
    {
        var bad = new Dictionary<string, byte[]>(_files) { ["model.onnx.data"] = new byte[300_000] };
        using var m = Store(new Web(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip(bad)) }));
        Assert.Contains("damaged", await Run(m));
        Assert.False(m.UpToDate);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_user, "models")));   // the next try starts clean

        var zip = Path.Combine(_dir, "other.zip");
        File.WriteAllBytes(zip, Zip(new() { ["readme.txt"] = new byte[3] }));
        Assert.Contains("not the model", await Run(m, zip));
        Assert.True(File.Exists(zip));   // the user's own file is never deleted
    }

    [Fact]
    public async Task InstallsFromAFileWithoutInternet()
    {
        var zip = Path.Combine(_dir, "m.zip");
        File.WriteAllBytes(zip, _zip);
        using var m = Store();
        var loaded = false;
        m.Installed = () => { loaded = true; return Task.CompletedTask; };
        Assert.Equal("", await Run(m, zip));
        Assert.True(m.UpToDate && loaded && File.Exists(zip));
    }

    [Fact]
    public async Task KeepsTheModelTheInstallerSaved()
    {
        WriteFolder("from-installer", _files);
        using var m = Store();
        Assert.False(m.UpToDate);
        Assert.True(await m.AdoptAsync());
        Assert.True(m.UpToDate);
        Assert.False(Directory.Exists(Path.Combine(_user, "models", "from-installer")));
    }

    [Fact]
    public async Task DropsASavedModelThatIsNotTheRightOne()
    {
        WriteFolder("from-installer", new(_files) { ["model.onnx.data"] = new byte[300_000] });
        using var m = Store();
        Assert.False(await m.AdoptAsync());
        Assert.False(m.UpToDate);
        Assert.False(Directory.Exists(Path.Combine(_user, "models", "from-installer")));
    }

    [Fact]
    public async Task OlderModelWorksUntilTheNewOneIsHere()
    {
        WriteFolder("t1", new(_files) { ["verified.txt"] = new byte[1] });
        WriteFolder("half", _files);   // no marker: not finished, never used
        var old = Path.Combine(_user, "models", "t1");
        using var m = Store(new Web(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) }));
        Assert.Equal(old, m.ModelPath);
        Assert.False(m.UpToDate);
        Assert.True((bool)m.Status()["installed"]!);
        m.RemoveOld();
        Assert.True(Directory.Exists(old));   // still the only one that works
        Assert.Equal("", await Run(m));
        m.RemoveOld();
        Assert.Equal(_wanted, m.ModelPath);
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void OwnModelFolderWins()
    {
        using var m = Store(settings: new() { ["LOCAL_MODEL_PATH"] = _dir });
        Assert.True(m.UpToDate);
        Assert.Equal(_dir, m.ModelPath);
    }

    [Fact]
    public void ShippedDescriptionIsConsistent()
    {
        var spec = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "model.json")))!;
        Assert.EndsWith($"/model-{spec["id"]}/xprotect-assistant-model-{spec["id"]}.zip", (string)spec["url"]!);
    }

    private void OlderModel()
    {
        WriteFolder("t1", new() { ["genai_config.json"] = _files["genai_config.json"], ["verified.txt"] = Encoding.UTF8.GetBytes("t1") });
    }

    private static readonly TimeSpan[] Twice = { TimeSpan.Zero, TimeSpan.Zero };

    private Web Good(Action? asked = null) =>
        new(_ => { asked?.Invoke(); return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) }; });

    [Fact]
    public async Task ANewerModelDownloadsByItselfAndTriesAgain()
    {
        OlderModel();
        var n = 0;
        using var m = Store(new Web(_ => ++n == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                                                  : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) }));
        Assert.True((bool)m.Status()["auto"]!);
        await m.AutoAsync(default, Twice);
        Assert.Equal(2, n);
        Assert.True(m.UpToDate);
        Assert.False(m.Auto);
        m.RemoveOld();
        Assert.Equal(new[] { _wanted }, Directory.GetFileSystemEntries(Path.Combine(_user, "models")));
    }

    [Fact]
    public async Task ADamagedDownloadIsNotFetchedOverAndOver()
    {
        OlderModel();
        var n = 0;
        using var m = Store(new Web(_ => { n++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[500]) }; }));
        await m.AutoAsync(default, Twice);
        Assert.Equal(1, n);
    }

    [Theory]
    [InlineData("AUTO_MODEL_DOWNLOAD", "0")]
    [InlineData("AI_PROVIDER", "anthropic")]
    public async Task NoDownloadByItselfWhenSwitchedOffOrNotNeeded(string setting, string value)
    {
        OlderModel();
        using var m = Store(settings: new() { [setting] = value });
        Assert.False(m.Auto);
        await m.AutoAsync(default, Twice);
    }

    [Fact]
    public async Task APcWithoutAModelIsAskedFirst()
    {
        using var m = Store();
        await m.AutoAsync(default, Twice);
        Assert.False(m.Auto);
    }

    [Fact]
    public async Task StoppingItLastsUntilTheUserStartsIt()
    {
        OlderModel();
        ModelStore? m = null;
        using (m = Store(Good(() => m!.Cancel())))
        {
            await m.AutoAsync(default, Twice);
            Assert.False(m.UpToDate);
        }
        using (m = Store()) Assert.False(m.Auto);   // also after a restart
        using (m = Store(Good())) { Assert.Equal("", await Run(m)); Assert.True(m.UpToDate); }
    }
}
