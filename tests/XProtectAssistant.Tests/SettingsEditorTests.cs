using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>The settings window: what it shows, what it accepts, and what ends up in the settings file.</summary>
[Collection("PowerShell")]
public sealed class SettingsEditorTests : IDisposable
{
    private sealed class Web(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r));
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("xpa-settings").FullName;
    private string FileText => File.ReadAllText(Path.Combine(_dir, ".env"));
    private Settings _s = null!;
    private Assistant _assistant = null!;
    private int _localStarts;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private SettingsEditor Editor(string file = "", Func<HttpRequestMessage, HttpResponseMessage>? web = null)
    {
        File.WriteAllText(Path.Combine(_dir, ".env"), file);
        _s = Settings.Load(_dir, _dir);
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var http = new HttpClient(new Web(web ?? (_ => throw new InvalidOperationException("no request expected"))));
        var llm = new CurrentLlm(_s, http, new ModelStore(_s));
        _assistant = new Assistant(_s, CommandIndex.Load(data), ReportCatalog.Load(data), new PowerShellRunner(_s), llm);
        var phones = new PhoneServer(_s, _assistant, _ => throw new InvalidOperationException(), _dir);
        return new SettingsEditor(_s, http, _assistant, phones, llm) { StartLocalModel = () => Interlocked.Increment(ref _localStarts) };
    }

    private static JsonObject Change(params (string Key, string? Value)[] values)
    {
        var o = new JsonObject();
        foreach (var (k, v) in values) o[k] = v;
        return new JsonObject { ["values"] = o };
    }

    private static JsonObject Item(JsonObject read, string key) => read["items"]!.AsArray().Select(i => i!.AsObject()).Single(i => (string)i["key"]! == key);

    [Fact]
    public async Task ChangesOnlyTheirOwnLineAndWorkAtOnce()
    {
        var e = Editor("# my note\nexport GLANCE_MINUTES=5\nUPDATE_URL=http://mine/latest\nGLANCE_MINUTES=7   # twice\n");
        Assert.Equal("7", (string)Item(e.Read(), "GLANCE_MINUTES")["value"]!);
        await e.SaveAsync(Change(("GLANCE_MINUTES", "0.5"), ("HISTORY_DAYS", "30")));
        Assert.Equal(new[] { "# my note", "export GLANCE_MINUTES=5", "UPDATE_URL=http://mine/latest", "GLANCE_MINUTES=0.5", "HISTORY_DAYS=30" }, FileText.TrimEnd().ReplaceLineEndings("\n").Split('\n'));
        Assert.Equal((0.5, 30, 30), (_s.GlanceMinutes, _s.HistoryDays, _assistant.History.KeepDays));
        Assert.Equal(0.5, Settings.Load(_dir, _dir).GlanceMinutes);
        await e.SaveAsync(Change(("GLANCE_MINUTES", null)));
        Assert.Equal(5, _s.GlanceMinutes);
    }

    [Fact]
    public async Task AValueWithAHashOrQuotesIsReadBackAsItWas()
    {
        var e = Editor();
        foreach (var model in new[] { "a #b", "\"quoted\"", "'x", "plain", "it's" })
        {
            await e.SaveAsync(Change(("OPENAI_MODEL", model)));
            Assert.Equal(model, Settings.Load(_dir, _dir).OpenAiModel);
        }
    }

    [Fact]
    public async Task KeysAreEncryptedAndNeverSentBack()
    {
        var e = Editor("OPENAI_API_KEY=typed-by-hand\n");
        Assert.Equal("typed-by-hand", _s.OpenAiKey);   // still works
        var read = await e.SaveAsync(Change(("AI_PROVIDER", "anthropic"), ("ANTHROPIC_API_KEY", "sk-very-secret")));
        Assert.Equal("sk-very-secret", _s.AnthropicKey);
        Assert.DoesNotContain("sk-very-secret", FileText);
        Assert.DoesNotContain("sk-very-secret", read.ToJsonString());
        Assert.DoesNotContain("typed-by-hand", read.ToJsonString());
        Assert.DoesNotContain("protected:", read.ToJsonString());
        Assert.True((bool)Item(read, "ANTHROPIC_API_KEY")["saved"]!);
        Assert.Equal("anthropic", _assistant.Llm.Name);   // without a restart
        Assert.True(_assistant.Llm.Configured);

        read = await e.SaveAsync(Change(("ANTHROPIC_API_KEY", null)));
        Assert.False((bool)Item(read, "ANTHROPIC_API_KEY")["saved"]!);
        Assert.False(_assistant.Llm.Configured);
    }

    [Fact]
    public void AKeyOfAnotherWindowsUserIsReported()
    {
        var item = Item(Editor("ANTHROPIC_API_KEY=protected:AAAA\n").Read(), "ANTHROPIC_API_KEY");
        Assert.True((bool)item["unreadable"]!);
        Assert.Equal("", _s.AnthropicKey);
    }

    [Fact]
    public async Task ASavedKeyDoesNotGoToAnotherServer()
    {
        var e = Editor("OPENAI_API_KEY=mine\n");
        var refused = await Assert.ThrowsAsync<ApiException>(() => e.SaveAsync(Change(("OPENAI_BASE_URL", "http://other:1234/v1"))));
        Assert.Contains("Enter the key for the new server", refused.Message);
        Assert.Equal("https://api.openai.com/v1", _s.OpenAiBaseUrl);
        await e.SaveAsync(Change(("OPENAI_BASE_URL", "https://api.openai.com/v2")));   // the same server
        await e.SaveAsync(Change(("OPENAI_BASE_URL", "http://other:1234/v1"), ("OPENAI_API_KEY", null)));
        Assert.Equal(("http://other:1234/v1", ""), (_s.OpenAiBaseUrl, _s.OpenAiKey));
    }

    [Theory]
    [InlineData("GLANCE_MINUTES", "-1")]
    [InlineData("GLANCE_MINUTES", "five")]
    [InlineData("HISTORY_DAYS", "0")]
    [InlineData("SCRIPT_TIMEOUT", "1.5")]
    [InlineData("PORT", "8001")]   // the one for phones
    [InlineData("PORT", "70000")]
    [InlineData("AI_PROVIDER", "other")]
    [InlineData("PHONE_ACCESS", "yes")]
    [InlineData("OPENAI_MODEL", "a\nPORT=1")]
    [InlineData("OPENAI_BASE_URL", "file:///c:/x")]
    [InlineData("OPENAI_BASE_URL", "localhost")]
    [InlineData("POWERSHELL_EXE", "C:\\Windows\\System32\\cmd.exe")]
    [InlineData("PHONE_CERTIFICATE", "C:\\not\\there.pfx")]
    [InlineData("HOST", "0.0.0.0")]   // only in the file
    [InlineData("UPDATE_URL", "http://evil")]
    public async Task RefusesWhatCannotWorkAndSavesNothing(string key, string value)
    {
        var e = Editor("# as it was\n");
        var refused = await Assert.ThrowsAsync<ApiException>(() => e.SaveAsync(Change(("UPDATE_CHECK", "0"), (key, value))));
        Assert.Equal(400, refused.Status);
        Assert.Equal("# as it was\n", FileText);
        Assert.True(_s.UpdateCheck);
    }

    [Fact]
    public async Task AnEnvironmentVariableWinsAndCannotBeChangedHere()
    {
        Environment.SetEnvironmentVariable("CONNECT_TIMEOUT", "99");
        try
        {
            var e = Editor("CONNECT_TIMEOUT=45\n");
            var item = Item(e.Read(), "CONNECT_TIMEOUT");
            Assert.Equal(("99", true), ((string)item["value"]!, (bool)item["fixed"]!));
            Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => e.SaveAsync(Change(("CONNECT_TIMEOUT", "50"))))).Status);
        }
        finally { Environment.SetEnvironmentVariable("CONNECT_TIMEOUT", null); }
    }

    [Fact]
    public async Task OnlyAnotherPortNeedsARestart()
    {
        var e = Editor();
        using var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        Assert.Contains("already uses", (await Assert.ThrowsAsync<ApiException>(() => e.SaveAsync(Change(("PORT", port.ToString()))))).Message);
        l.Stop();
        Assert.False((bool)(await e.SaveAsync(Change(("SCRIPT_TIMEOUT", "200"))))["restart"]!);
        Assert.True((bool)(await e.SaveAsync(Change(("PORT", port.ToString()))))["restart"]!);
        Assert.False((bool)(await e.SaveAsync(Change(("PORT", null))))["restart"]!);
    }

    [Fact]
    public async Task SwitchesBackToTheBuiltInModel()
    {
        var e = Editor("AI_PROVIDER=anthropic\n");
        await e.SaveAsync(Change(("ANTHROPIC_MODEL", "x")));
        await e.SaveAsync(Change(("AI_PROVIDER", "local")));
        Assert.Equal("local", _assistant.Llm.Name);
        for (var i = 0; i < 100 && Volatile.Read(ref _localStarts) == 0; i++) await Task.Delay(50);
        Assert.Equal(1, _localStarts);
    }

    [Fact]
    public async Task ChecksTheKeyByListingTheModels()
    {
        var asked = new List<string>();
        var status = HttpStatusCode.OK;
        var e = Editor("AI_PROVIDER=anthropic\nANTHROPIC_API_KEY=k1\nANTHROPIC_MODEL=m2\n", r =>
        {
            asked.Add($"{r.Method} {r.RequestUri} {string.Join("", r.Headers.TryGetValues("x-api-key", out var k) ? k : Array.Empty<string>())}");
            return new HttpResponseMessage(status) { Content = new StringContent(status == HttpStatusCode.OK ? """{"data":[{"id":"m1"},{"id":"m2"}]}""" : """{"error":{"message":"invalid"}}""") };
        });
        var answer = await e.CheckAsync(default);
        Assert.Equal("""{"models":["m1","m2"],"found":true}""", answer.ToJsonString());
        Assert.Equal("GET https://api.anthropic.com/v1/models?limit=1000 k1", asked.Single());
        status = HttpStatusCode.Unauthorized;
        Assert.Equal("The API key was not accepted.", (await Assert.ThrowsAsync<ApiException>(() => e.CheckAsync(default))).Message);
    }

    [Fact]
    public void EverySettingIsExplainedInTheFileToo()
    {
        foreach (var i in SettingsEditor.Items.Where(i => i.Key != "START_WITH_WINDOWS"))
            Assert.Contains($"\n{i.Key}={(i.Kind == "secret" ? "" : i.Default)}", "\n" + Settings.DefaultEnv.ReplaceLineEndings("\n") + "\n");
    }
}
